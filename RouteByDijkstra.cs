using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.DB.ExtensibleStorage;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using System;
using System.Collections.Generic;
using System.Linq;

namespace СableSchedule
{
    /// <summary>
    /// Прокладывает маршруты электрических цепей по кабеленесущей трассе.
    ///
    /// Порядок работы:
    /// 1. До запуска команды выделить в Revit элементы трассы (лотки, короба, воздуховоды и фитинги)
    /// 2. Запустить команду — она отфильтрует выделение и оставит только трассовые элементы
    /// 3. Выбрать электрооборудование в интерактивном режиме
    /// 4. Для каждого прибора алгоритм найдёт путь по трассе и запишет маршрут в цепь
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class RouteByDijkstra : IExternalCommand
    {
        private const double DistanceMultiplier = 10.0;

        private static readonly Guid AppGuid = new Guid("c4e2a8f1-5b3d-4e9a-a6f0-1c8d2e4a7b6c");
        private const string SchemaName = "CableScheduleCircuitStorage";

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            Document doc = uidoc.Document;

            try
            {
                // Шаг 1: Фильтруем текущее выделение — оставляем только трассовые элементы
                ICollection<ElementId> selectedIds = uidoc.Selection.GetElementIds();
                var carrierFilter = new CableCarrierFilter();
                var carrierElements = selectedIds
                    .Select(id => doc.GetElement(id))
                    .Where(e => carrierFilter.AllowElement(e))
                    .ToList();

                if (carrierElements.Count == 0)
                {
                    TaskDialog.Show("Прокладка кабеля",
                        "В текущем выделении не найдено элементов трассы.\n\n" +
                        "Выделите лотки, короба или воздуховоды перед запуском команды.");
                    return Result.Cancelled;
                }

                // Шаг 2: Интерактивный выбор электрооборудования
                var equipRefs = uidoc.Selection.PickObjects(
                    ObjectType.Element,
                    new ElectricalEquipmentFilter(),
                    string.Format("Трасса: {0} эл. Выберите электрооборудование", carrierElements.Count));

                var equipIds = new HashSet<ElementId>(equipRefs.Select(r => r.ElementId));

                int routed = 0;
                int skipped = 0;

                foreach (ElementId equipId in equipIds)
                {
                    // Находим все ElectricalSystem, в которых этот прибор является нагрузкой
                    var systems = new FilteredElementCollector(doc)
                        .OfClass(typeof(ElectricalSystem))
                        .Cast<ElectricalSystem>()
                        .Where(s => s.BaseEquipment != null &&
                                    (s as MEPSystem).Elements
                                        .Cast<Element>()
                                        .Any(e => e.Id == equipId))
                        .ToList();

                    foreach (ElectricalSystem system in systems)
                    {
                        try
                        {
                            // Исключаем из трассы элементы, которые являются нагрузками этой цепи
                            var memberIds = new HashSet<ElementId>(
                                (system as MEPSystem).Elements
                                    .Cast<Element>()
                                    .Select(e => e.Id));

                            if (system.BaseEquipment != null)
                                memberIds.Add((system.BaseEquipment as Element).Id);

                            var filteredTrace = carrierElements
                                .Where(e => !memberIds.Contains(e.Id))
                                .ToList();

                            var dejkstra = new Dejkstra(doc, system, filteredTrace, DistanceMultiplier);
                            var rawPath = dejkstra.GetPath();

                            if (rawPath == null || rawPath.Count < 2)
                            {
                                skipped++;
                                continue;
                            }

                            var path = OrderXYZList(rawPath);

                            // Транзакция 1: задаём маршрут цепи.
                            // CircuitPathMode не устанавливается вручную —
                            // SetCircuitPath сам переключает режим на Custom.
                            using (var tx = new Transaction(doc, "Прокладка кабеля по трассе"))
                            {
                                if (tx.Start() == TransactionStatus.Started)
                                {
                                    system.SetCircuitPath(path);
                                    tx.Commit();
                                }
                            }

                            // Транзакция 2: сохраняем метаданные.
                            // Отдельная транзакция — чтобы system.Length уже отражал новый маршрут.
                            using (var tx = new Transaction(doc, "Сохранение данных цепи"))
                            {
                                if (tx.Start() == TransactionStatus.Started)
                                {
                                    SaveMetadata(doc, system, dejkstra);
                                    tx.Commit();
                                }
                            }

                            routed++;
                        }
                        catch
                        {
                            skipped++;
                        }
                    }
                }

                TaskDialog.Show("Прокладка кабеля",
                    string.Format("Проложено цепей: {0}\nПропущено (нет пути): {1}", routed, skipped));

                return Result.Succeeded;
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return Result.Cancelled;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return Result.Failed;
            }
        }

        // ── Нормализация пути ────────────────────────────────────────────────────────

        /// <summary>
        /// Фильтрует слишком близкие точки и добавляет промежуточные для ортогональных переходов.
        /// Если преобладает движение по Z — сначала меняем XY, потом Z.
        /// Если преобладает движение по XY — сначала меняем Z, потом XY.
        /// </summary>
        private static List<XYZ> OrderXYZList(List<XYZ> input, double minLength = 0.01640419947506562)
        {
            var result = new List<XYZ>();
            result.Add(input[0]);

            for (int i = 0; i < input.Count - 1; i++)
            {
                if (input[i].DistanceTo(input[i + 1]) < minLength) continue;

                double dXY = new XYZ(input[i].X, input[i].Y, 0)
                    .DistanceTo(new XYZ(input[i + 1].X, input[i + 1].Y, 0));
                double dZ = Math.Abs(input[i].Z - input[i + 1].Z);

                if (dXY < dZ)
                {
                    if (dXY < minLength)
                        result.Add(new XYZ(input[i + 1].X + minLength, input[i + 1].Y + minLength, input[i].Z));
                    result.Add(new XYZ(input[i + 1].X, input[i + 1].Y, input[i].Z));
                    if (dZ < minLength)
                        result.Add(new XYZ(input[i + 1].X, input[i + 1].Y, input[i + 1].Z + minLength));
                    result.Add(new XYZ(input[i + 1].X, input[i + 1].Y, input[i + 1].Z));
                }
                else
                {
                    if (dZ < minLength)
                        result.Add(new XYZ(input[i].X, input[i].Y, input[i + 1].Z + minLength));
                    result.Add(new XYZ(input[i].X, input[i].Y, input[i + 1].Z));
                    if (dXY < minLength)
                        result.Add(new XYZ(input[i + 1].X + minLength, input[i + 1].Y + minLength, input[i + 1].Z));
                    result.Add(new XYZ(input[i + 1].X, input[i + 1].Y, input[i + 1].Z));
                }
            }

            return result;
        }

        // ── Метаданные (ExtensibleStorage) ──────────────────────────────────────────

        /// <summary>
        /// Сохраняет данные маршрута в ExtensibleStorage на элементе ElectricalSystem.
        /// Схема CableScheduleCircuitStorage хранит длину цепи, элементы трассы и сегменты пути.
        /// </summary>
        private static void SaveMetadata(Document doc, ElectricalSystem circuit, Dejkstra dejkstra)
        {
            Schema schema = null;
            Entity entity = null;
            bool found = false;

            foreach (Guid guid in (circuit as Element).GetEntitySchemaGuids())
            {
                Schema s = Schema.Lookup(guid);
                if (s != null && s.SchemaName == SchemaName)
                {
                    Entity e = (circuit as Element).GetEntity(s);
                    if (e.IsValid()) { schema = s; entity = e; found = true; break; }
                }
            }

            if (!found)
            {
                Guid schemaGuid = Guid.NewGuid();
                var existing = Schema.ListSchemas().Select(s => s.GUID.ToString()).ToList();
                while (existing.Contains(schemaGuid.ToString()))
                    schemaGuid = Guid.NewGuid();

                var builder = new SchemaBuilder(schemaGuid);
                builder.SetReadAccessLevel(AccessLevel.Public);
                builder.SetWriteAccessLevel(AccessLevel.Public);
                builder.SetApplicationGUID(AppGuid);
                builder.SetVendorId("CableSchedule");
                RevitCompat.SetLengthSpec(builder.AddSimpleField("lengthCircuit", typeof(double)));
                builder.AddArrayField("itemInCircuitElement", typeof(ElementId));
                builder.AddArrayField("itemInCircuitHash", typeof(int));
                RevitCompat.SetLengthSpec(builder.AddArrayField("itemInCircuitOrigin", typeof(XYZ)));
                builder.AddArrayField("wayItemInCircuitElement", typeof(ElementId));
                builder.AddArrayField("wayItemInCircuitHash", typeof(int));
                RevitCompat.SetLengthSpec(builder.AddArrayField("wayItemInCircuitOrigin", typeof(XYZ)));
                builder.AddArrayField("segmentWayElement", typeof(ElementId));
                RevitCompat.SetLengthSpec(builder.AddArrayField("segmentWayLength", typeof(double)));
                builder.SetSchemaName(SchemaName);
                schema = builder.Finish();
                entity = new Entity(schema);
            }

            RevitCompat.SetDoubleMm(entity, schema.GetField("lengthCircuit"),
                RevitCompat.ToMillimeters(circuit.Length));
            entity.Set<IList<ElementId>>(schema.GetField("itemInCircuitElement"),
                dejkstra.itemInCircuit.Keys.ToList());
            entity.Set<IList<int>>(schema.GetField("itemInCircuitHash"),
                dejkstra.itemInCircuit.Values.ToList());
            RevitCompat.SetXyzListMm(entity, schema.GetField("itemInCircuitOrigin"),
                (IList<XYZ>)dejkstra.itemInCircuitOrigin);
            entity.Set<IList<ElementId>>(schema.GetField("wayItemInCircuitElement"),
                dejkstra.wayItemInCircuit.Keys.ToList());
            entity.Set<IList<int>>(schema.GetField("wayItemInCircuitHash"),
                dejkstra.wayItemInCircuit.Values.ToList());
            RevitCompat.SetXyzListMm(entity, schema.GetField("wayItemInCircuitOrigin"),
                (IList<XYZ>)dejkstra.wayItemInCircuitOrigin);
            entity.Set<IList<ElementId>>(schema.GetField("segmentWayElement"),
                dejkstra.segmentWayElement);
            RevitCompat.SetDoubleListMm(entity, schema.GetField("segmentWayLength"),
                (IList<double>)dejkstra.segmentWayLength);

            (circuit as Element).SetEntity(entity);

            // Кастомный параметр длины кабеля с запасом 10% (если есть в проекте)
            Parameter lengthParam = (circuit as Element)
                .get_Parameter(new Guid("8d057bb3-6ccd-4655-9165-55526691fe3a"));
            if (lengthParam != null && !lengthParam.IsReadOnly)
                lengthParam.Set(Math.Ceiling(circuit.Length * 25.4 * 12.0 / 1000.0 * 1.1));
        }

        // ── Фильтры выбора ──────────────────────────────────────────────────────────

        private static readonly HashSet<BuiltInCategory> FittingCategories =
            new HashSet<BuiltInCategory>
            {
                BuiltInCategory.OST_CableTrayFitting,
                BuiltInCategory.OST_ConduitFitting,
                BuiltInCategory.OST_DuctFitting,
            };

        /// <summary>Пропускает лотки, короба, воздуховоды и их фитинги.</summary>
        public class CableCarrierFilter : ISelectionFilter
        {
            public bool AllowElement(Element elem)
            {
                if (elem is CableTray || elem is Conduit || elem is Duct)
                    return true;
                if (elem is FamilyInstance && elem.Category != null)
                    return FittingCategories.Contains((BuiltInCategory)RevitCompat.GetCategoryId(elem));
                return false;
            }
            public bool AllowReference(Reference reference, XYZ position) => true;
        }

        /// <summary>Пропускает только электрооборудование текущего документа.</summary>
        private class ElectricalEquipmentFilter : ISelectionFilter
        {
            public bool AllowElement(Element elem) =>
                RevitCompat.GetCategoryId(elem) == (int)BuiltInCategory.OST_ElectricalEquipment
                && !elem.Document.IsLinked;
            public bool AllowReference(Reference reference, XYZ position) => true;
        }
    }
}
