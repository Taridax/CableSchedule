using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.DB.ExtensibleStorage;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.UI;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace СableSchedule
{
    /// <summary>
    /// Формирует журнал электрических цепей и сохраняет в CSV-файл.
    ///
    /// Столбцы:
    ///   1. № п/п
    ///   2. Обозначение кабеля — «Марка_от - Марка_куда»
    ///   3. Начало — уровень, имя MEP-пространства, номер пространства, марка панели
    ///   4. Конец  — уровень, имя MEP-пространства, номер пространства, марка нагрузки
    ///   5. Марка кабеля, провода — из настраиваемого параметра (по умолчанию ITV_CRC_Тип кабеля)
    ///   6. Количество кусков кабеля — всегда 1
    ///   7. Длина, м — по каждому типу КНС через «; »
    ///   8. Код способа прокладки — [0] гофра / [1] лоток / [2] короб
    ///   9. Общая длина, м — сумма столбца 7
    ///
    /// Данные маршрута читаются из ExtensibleStorage (сохраняет RouteByDijkstra).
    /// Если данные отсутствуют или устарели — используется длина цепи из Revit.
    /// </summary>
    [Transaction(TransactionMode.ReadOnly)]
    public class MakeCircuitJournal : IExternalCommand
    {
        // Имя схемы должно совпадать с тем что записывает RouteByDijkstra
        private const string SchemaName = "CableScheduleCircuitStorage";

        private static readonly string[] Headers =
        {
            "№ п/п",
            "Обозначение кабеля, провода",
            "Начало",
            "Конец",
            "Марка кабеля, провода",
            "Количество кусков кабеля",
            "Длина, м",
            "Код способа прокладки (см. примечание)",
            "Общая длина, м"
        };

        // Фиксированные коды КНС (порядок важен — он отражается в столбце 8)
        private static readonly string[] KnsNames =
        {
            "Гофра (кондуит)",    // [0] OST_Conduit / OST_ConduitFitting
            "Лоток (кабельный)",  // [1] OST_CableTray / OST_CableTrayFitting
            "Короб (воздуховод)"  // [2] OST_DuctCurves / OST_DuctFitting
        };

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            Document doc = commandData.Application.ActiveUIDocument.Document;

            // Загружаем настройки плагина (имя параметра марки кабеля)
            PluginSettings settings = PluginSettings.Load();

            // Собираем ElectricalSystem
            IEnumerable<ElectricalSystem> query = new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_ElectricalCircuit)
                .WhereElementIsNotElementType()
                .Cast<ElectricalSystem>();

            // В workshared-проекте — только текущий рабочий набор
            if (doc.IsWorkshared)
            {
                WorksetId active = doc.GetWorksetTable().GetActiveWorksetId();
                query = query.Where(c => (c as Element).WorksetId.IntegerValue == active.IntegerValue);
            }

            var circuits = query.Where(c => c.BaseEquipment != null).ToList();

            if (circuits.Count == 0)
            {
                TaskDialog.Show("Журнал цепей", "Нет электрических цепей для экспорта.");
                return Result.Succeeded;
            }

            // Кэшируем все MEP-пространства для поиска по точке расположения оборудования
            List<Space> spaces = new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_MEPSpaces)
                .WhereElementIsNotElementType()
                .Cast<Space>()
                .ToList();

            var rows = new List<List<string>>();

            foreach (ElectricalSystem circuit in circuits)
            {
                SortedDictionary<int, Element> loads = GetSortedLoads(circuit);
                if (loads.Count == 0) continue;

                // Каждая цепь должна иметь ровно 1 нагрузку (обеспечивается ConnectionByLine).
                // Берём первую нагрузку.
                Element panel = circuit.BaseEquipment as Element;
                Element load  = loads.Values.First();

                // Пытаемся прочитать сохранённые данные маршрута
                Entity routeEntity = GetRouteEntity(circuit);
                bool hasValidRoute = routeEntity != null && CircuitIsValid(circuit, routeEntity, loads);

                List<ElementId> segElements = null;
                List<double>    segLengths  = null;

                if (hasValidRoute)
                {
                    segElements = routeEntity.Get<IList<ElementId>>("segmentWayElement").ToList();
                    segLengths  = RevitCompat.GetDoubleListMm(routeEntity, "segmentWayLength").ToList();
                }

                var row = new List<string>();

                // Столбец 2: «Марка панели - Марка нагрузки»
                string panelMark = GetMark(panel);
                string loadMark  = GetMark(load);
                row.Add(string.Format("{0} - {1}", panelMark, loadMark));

                // Столбец 3: Начало — «Имя пространства, Уровень, Марка» панели
                row.Add(BuildLocation(spaces, doc, panel));

                // Столбец 4: Конец — «Имя пространства, Уровень, Марка» нагрузки
                row.Add(BuildLocation(spaces, doc, load));

                // Столбец 5: Марка кабеля из настраиваемого параметра
                row.Add(GetCableMark(circuit, settings.CableMarkParameter));

                // Столбец 6: Количество кусков — всегда 1
                row.Add("1");

                if (hasValidRoute)
                {
                    // Суммируем длины по трём фиксированным категориям КНС (мм):
                    //   knsMm[0] = гофра (OST_Conduit)
                    //   knsMm[1] = лоток (OST_CableTray)
                    //   knsMm[2] = короб (OST_DuctCurves)
                    var knsMm = new double[3];

                    int segIndex = 0;
                    while (segIndex < segElements.Count &&
                           segElements[segIndex] != load.Id)
                    {
                        double    len   = segLengths[segIndex];
                        ElementId segId = segElements[segIndex];
                        segIndex++;

                        if (len > 0)
                        {
                            int kns = GetKnsCategory(doc, segId);
                            if (kns >= 0)
                                knsMm[kns] += len;
                        }
                    }

                    // Столбец 7: длины ненулевых категорий через «; »
                    // Столбец 8: соответствующие коды через «; »
                    var lengthParts = new List<string>();
                    var codeParts   = new List<string>();
                    for (int k = 0; k < 3; k++)
                    {
                        if (knsMm[k] > 0)
                        {
                            lengthParts.Add(Math.Round(knsMm[k] / 1000.0, 1).ToString("F1"));
                            codeParts.Add(string.Format("[{0}]", k));
                        }
                    }

                    row.Add(string.Join("; ", lengthParts)); // Столбец 7
                    row.Add(string.Join("; ", codeParts));   // Столбец 8

                    // Столбец 9: сумма всех КНС-длин
                    double totalMm = knsMm.Sum();
                    row.Add(Math.Round(totalMm / 1000.0, 1).ToString("F1"));
                }
                else
                {
                    // Маршрут не сохранён или устарел — используем длину цепи из Revit
                    double lengthM = Math.Round(
                        RevitCompat.ToMeters(circuit.Length), 1);
                    string lengthStr = lengthM.ToString("F1");
                    row.Add(lengthStr); // Столбец 7 — общая длина без разбивки по типу
                    row.Add("—");       // Столбец 8 — тип прокладки неизвестен
                    row.Add(lengthStr); // Столбец 9
                }

                rows.Add(row);
            }

            if (rows.Count == 0)
            {
                TaskDialog.Show("Журнал цепей", "Нет данных для экспорта.");
                return Result.Succeeded;
            }

            // Сортируем по столбцу 2 (обозначение кабеля)
            rows = rows.OrderBy(r => r[0], StringComparer.CurrentCultureIgnoreCase).ToList();

            // Диалог сохранения
            var dlg = new SaveFileDialog
            {
                Title    = "Сохранить журнал цепей",
                Filter   = "CSV файл (*.csv)|*.csv",
                FileName = "Журнал_цепей.csv"
            };

            if (dlg.ShowDialog() != true)
                return Result.Cancelled;

            WriteCsv(dlg.FileName, rows);

            TaskDialog.Show("Журнал цепей", string.Format(
                "Экспортировано строк: {0}\nСохранено: {1}", rows.Count, dlg.FileName));

            return Result.Succeeded;
        }

        // ── Вспомогательные методы ───────────────────────────────────────────────────

        /// <summary>
        /// Формирует строку местоположения элемента:
        /// «Имя пространства, Уровень, Марка».
        /// Отсутствующие части пропускаются.
        /// </summary>
        private static string BuildLocation(IEnumerable<Space> spaces, Document doc, Element elem)
        {
            if (elem == null) return "";

            var parts = new List<string>();

            // Уровень элемента
            if (elem.LevelId != null && elem.LevelId != ElementId.InvalidElementId)
            {
                Element level = doc.GetElement(elem.LevelId);
                if (level != null) parts.Add(level.Name);
            }

            // MEP-пространство: имя и номер
            Space space = GetSpace(spaces, elem);
            string spaceName   = space?.get_Parameter(BuiltInParameter.ROOM_NAME)?.AsString() ?? "";
            string spaceNumber = space?.Number ?? "";

            if (!string.IsNullOrEmpty(spaceName))  parts.Add(spaceName);
            if (!string.IsNullOrEmpty(spaceNumber)) parts.Add(spaceNumber);

            // Марка элемента
            string mark = GetMark(elem);
            if (!string.IsNullOrEmpty(mark)) parts.Add(mark);

            return string.Join(", ", parts);
        }

        /// <summary>
        /// Возвращает MEP-пространство, содержащее точку расположения элемента, или null.
        /// </summary>
        private static Space GetSpace(IEnumerable<Space> spaces, Element elem)
        {
            XYZ pt = (elem?.Location as LocationPoint)?.Point;
            if (pt == null) return null;

            return spaces.FirstOrDefault(s =>
            {
                try { return s.IsPointInSpace(pt); }
                catch { return false; }
            });
        }

        /// <summary>
        /// Возвращает значение параметра ALL_MODEL_MARK либо имя элемента.
        /// </summary>
        private static string GetMark(Element elem)
        {
            if (elem == null) return "?";
            return elem.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString()
                   ?? elem.Name
                   ?? "?";
        }

        /// <summary>
        /// Читает марку кабеля из параметра цепи с заданным именем.
        /// Если параметр отсутствует — возвращает пустую строку (не ошибку).
        ///
        /// Используем AsValueString() как универсальный метод: он работает
        /// для любого типа хранения (String, Integer, Double, ElementId),
        /// тогда как AsString() возвращает null для не-строковых параметров.
        /// </summary>
        private static string GetCableMark(ElectricalSystem circuit, string paramName)
        {
            if (string.IsNullOrWhiteSpace(paramName)) return "";

            Parameter param = (circuit as Element).LookupParameter(paramName);
            if (param == null) return "";

            // StorageType.String — возвращаем значение напрямую
            if (param.StorageType == StorageType.String)
                return param.AsString() ?? "";

            // Все остальные типы — AsValueString() даёт строковое представление
            return param.AsValueString() ?? "";
        }

        /// <summary>
        /// Определяет к какой КНС-категории относится элемент трассы:
        ///   0 — гофра  (OST_Conduit / OST_ConduitFitting)
        ///   1 — лоток  (OST_CableTray / OST_CableTrayFitting)
        ///   2 — короб  (OST_DuctCurves / OST_DuctFitting)
        ///  -1 — не является КНС (по конструкциям, другой тип)
        /// </summary>
        private static int GetKnsCategory(Document doc, ElementId segId)
        {
            if (segId == null || segId == ElementId.InvalidElementId) return -1;

            Element elem = doc.GetElement(segId);
            int cat = RevitCompat.GetCategoryId(elem);

            if (cat == (int)BuiltInCategory.OST_Conduit ||
                cat == (int)BuiltInCategory.OST_ConduitFitting)
                return 0;

            if (cat == (int)BuiltInCategory.OST_CableTray ||
                cat == (int)BuiltInCategory.OST_CableTrayFitting)
                return 1;

            if (cat == (int)BuiltInCategory.OST_DuctCurves ||
                cat == (int)BuiltInCategory.OST_DuctFitting)
                return 2;

            return -1;
        }

        /// <summary>
        /// Ищет Entity с данными маршрута на элементе ElectricalSystem.
        /// </summary>
        private static Entity GetRouteEntity(ElectricalSystem circuit)
        {
            foreach (Guid guid in (circuit as Element).GetEntitySchemaGuids())
            {
                Schema schema = Schema.Lookup(guid);
                if (schema != null && schema.SchemaName == SchemaName)
                {
                    Entity entity = (circuit as Element).GetEntity(schema);
                    if (entity.IsValid()) return entity;
                }
            }
            return null;
        }

        /// <summary>
        /// Проверяет актуальность сохранённого маршрута:
        /// длина цепи не изменилась (±1 мм) и нагрузки не сдвинулись/заменены.
        /// </summary>
        private static bool CircuitIsValid(
            ElectricalSystem circuit,
            Entity routeEntity,
            SortedDictionary<int, Element> loads)
        {
            try
            {
                double storedMm  = RevitCompat.GetDoubleMm(routeEntity, "lengthCircuit");
                double currentMm = RevitCompat.ToMillimeters(circuit.Length);
                if (Math.Abs(storedMm - currentMm) > 1.0) return false;

                var storedHashes  = routeEntity.Get<IList<int>>("itemInCircuitHash").ToList();
                var storedOrigins = RevitCompat.GetXyzListMm(routeEntity, "itemInCircuitOrigin").ToList();
                if (loads.Count != storedHashes.Count) return false;

                int i = 0;
                foreach (Element load in loads.Values)
                {
                    if (load.UniqueId.GetHashCode() != storedHashes[i]) return false;
                    XYZ pt = (load.Location as LocationPoint)?.Point;
                    if (pt == null || !pt.IsAlmostEqualTo(storedOrigins[i])) return false;
                    i++;
                }
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// Возвращает нагрузки цепи, отсортированные по id коннектора —
        /// порядок совпадает с тем в котором Dejkstra строила маршрут.
        /// </summary>
        private static SortedDictionary<int, Element> GetSortedLoads(ElectricalSystem circuit)
        {
            var result = new SortedDictionary<int, Element>();
            foreach (Connector c in (circuit as MEPSystem).ConnectorManager.Connectors)
            {
                foreach (Connector r in c.AllRefs)
                {
                    if (r.Owner.Id != (circuit.BaseEquipment as Element).Id)
                        result[c.Id] = r.Owner;
                }
            }
            return result;
        }

        // ── CSV-запись ───────────────────────────────────────────────────────────────

        private static void WriteCsv(string filePath, List<List<string>> rows)
        {
            // UTF-8 BOM — Excel автоматически открывает в правильной кодировке
            using (var writer = new StreamWriter(filePath, false, new UTF8Encoding(true)))
            {
                // Заголовки
                writer.WriteLine(ToCsvLine(Headers));

                // Строки данных
                int num = 1;
                foreach (var row in rows)
                {
                    var fullRow = new List<string> { num++.ToString() };
                    fullRow.AddRange(row);
                    writer.WriteLine(ToCsvLine(fullRow));
                }

                // Фиксированная легенда кодов способов прокладки
                writer.WriteLine();
                writer.WriteLine("Примечание — коды способов прокладки:");
                for (int k = 0; k < KnsNames.Length; k++)
                    writer.WriteLine(ToCsvLine(new[] { string.Format("[{0}]", k), KnsNames[k] }));
            }
        }

        private static string ToCsvLine(IEnumerable<string> cells) =>
            string.Join(";", cells.Select(EscapeCsv));

        private static string EscapeCsv(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            if (value.Contains(';') || value.Contains('"') ||
                value.Contains('\n') || value.Contains('\r'))
                return '"' + value.Replace("\"", "\"\"") + '"';
            return value;
        }
    }
}
