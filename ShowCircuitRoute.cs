using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.DB.ExtensibleStorage;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using System;
using System.Collections.Generic;
using System.Linq;

namespace СableSchedule
{
    /// <summary>
    /// Временно изолирует в активном виде трассу цепи, в которой
    /// выбранный прибор участвует как нагрузка.
    ///
    /// Использует View.IsolateElementsTemporary — стандартный механизм Revit.
    /// Для сброса: нажмите значок «очков» в строке вида → «Сбросить временное скрытие/изоляцию».
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class ShowCircuitRoute : IExternalCommand
    {
        private const string SchemaName = "CableScheduleCircuitStorage";

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            Document   doc   = uidoc.Document;

            try
            {
                // Шаг 1. Пользователь выбирает электрооборудование
                Reference pickedRef = uidoc.Selection.PickObject(
                    ObjectType.Element,
                    new ElectricalEquipmentFilter(),
                    "Выберите прибор для показа трассы его цепи");

                Element equipment = doc.GetElement(pickedRef);

                // Шаг 2. Ищем цепи, где выбранный прибор является нагрузкой
                // (не панелью — BaseEquipment)
                var circuits = new FilteredElementCollector(doc)
                    .OfCategory(BuiltInCategory.OST_ElectricalCircuit)
                    .WhereElementIsNotElementType()
                    .Cast<ElectricalSystem>()
                    .Where(s =>
                        s.BaseEquipment != null &&
                        (s.BaseEquipment as Element).Id != equipment.Id &&
                        (s as MEPSystem).Elements.Cast<Element>()
                            .Any(e => e.Id == equipment.Id))
                    .ToList();

                if (circuits.Count == 0)
                {
                    TaskDialog.Show("Показ трассы",
                        "Выбранный прибор не является нагрузкой ни в одной цепи.");
                    return Result.Succeeded;
                }

                // Если прибор входит в несколько цепей — берём первую.
                // (В нормальной схеме цепь ровно одна.)
                ElectricalSystem circuit = circuits.First();

                // Шаг 3. Читаем данные маршрута из ExtensibleStorage
                Entity routeEntity = GetRouteEntity(circuit);

                if (routeEntity == null)
                {
                    TaskDialog.Show("Показ трассы",
                        "Данные маршрута не найдены.\n\n" +
                        "Сначала проложите трассу командой «Проложить по трассе».");
                    return Result.Succeeded;
                }

                // Шаг 4. Собираем ElementId реальных сегментов КНС.
                // Пропускаем маркеры (len = -1.0) и «по конструкциям» (InvalidElementId).
                var segIds = CollectSegmentIds(doc, routeEntity);

                // Добавляем панель и нагрузку, чтобы они тоже были видны
                var isolateSet = new HashSet<ElementId>(segIds);
                isolateSet.Add((circuit.BaseEquipment as Element).Id);
                isolateSet.Add(equipment.Id);

                if (isolateSet.Count == 0)
                {
                    TaskDialog.Show("Показ трассы",
                        "Маршрут не содержит элементов кабеленесущей системы.\n\n" +
                        "Цепь проложена «по конструкциям» без КНС — нечего изолировать.");
                    return Result.Succeeded;
                }

                // Шаг 5. Временная изоляция в активном виде
                using (var tx = new Transaction(doc, "Показ трассы цепи"))
                {
                    tx.Start();
                    try
                    {
                        doc.ActiveView.IsolateElementsTemporary(isolateSet.ToList());
                    }
                    catch (Exception ex)
                    {
                        tx.RollBack();
                        TaskDialog.Show("Показ трассы",
                            "Не удалось применить изоляцию в текущем виде:\n" + ex.Message);
                        return Result.Failed;
                    }
                    tx.Commit();
                }

                // Шаг 6. Зуммируем на изолированные элементы
                ZoomToElements(uidoc, doc, isolateSet);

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

        // ── Вспомогательные методы ───────────────────────────────────────────────────

        /// <summary>
        /// Возвращает ElementId всех реальных элементов трассы из сохранённого маршрута.
        /// Пропускает маркеры нагрузок (len = -1.0) и сегменты «по конструкциям» (InvalidElementId).
        /// Дубликаты исключаются: один лоток может встречаться несколько раз если маршрут
        /// проходит через него более одного раза.
        /// </summary>
        private static List<ElementId> CollectSegmentIds(Document doc, Entity routeEntity)
        {
            var segElements = routeEntity.Get<IList<ElementId>>("segmentWayElement").ToList();
            var segLengths  = RevitCompat.GetDoubleListMm(routeEntity, "segmentWayLength").ToList();

            var result = new HashSet<ElementId>();

            for (int i = 0; i < segElements.Count; i++)
            {
                ElementId segId = segElements[i];
                double    len   = segLengths[i];

                // Пропускаем маркеры (len ≤ 0) и сегменты без физического элемента
                if (len <= 0 || segId == ElementId.InvalidElementId) continue;

                // Проверяем, что элемент ещё существует в проекте
                if (doc.GetElement(segId) != null)
                    result.Add(segId);
            }

            return result.ToList();
        }

        /// <summary>
        /// Ищет Entity с данными маршрута на элементе ElectricalSystem.
        /// </summary>
        private static Entity GetRouteEntity(ElectricalSystem circuit)
        {
            foreach (Guid guid in (circuit as Element).GetEntitySchemaGuids())
            {
                Schema schema = Schema.Lookup(guid);
                if (schema?.SchemaName == SchemaName)
                {
                    Entity entity = (circuit as Element).GetEntity(schema);
                    if (entity.IsValid()) return entity;
                }
            }
            return null;
        }

        /// <summary>
        /// Вычисляет общий bounding box набора элементов и зумирует на него в активном виде.
        /// Отступ в 1 фут (~300 мм) добавляется со всех сторон для читаемости.
        /// </summary>
        private static void ZoomToElements(
            UIDocument uidoc, Document doc, IEnumerable<ElementId> ids)
        {
            XYZ min = null;
            XYZ max = null;

            foreach (ElementId id in ids)
            {
                BoundingBoxXYZ box = doc.GetElement(id)?.get_BoundingBox(null);
                if (box == null) continue;

                if (min == null)
                {
                    min = box.Min;
                    max = box.Max;
                }
                else
                {
                    min = new XYZ(
                        Math.Min(min.X, box.Min.X),
                        Math.Min(min.Y, box.Min.Y),
                        Math.Min(min.Z, box.Min.Z));
                    max = new XYZ(
                        Math.Max(max.X, box.Max.X),
                        Math.Max(max.Y, box.Max.Y),
                        Math.Max(max.Z, box.Max.Z));
                }
            }

            if (min == null) return;

            // Отступ ~300 мм (1 фут в единицах Revit) для читаемости
            var pad = new XYZ(1, 1, 1);

            UIView uiView = uidoc.GetOpenUIViews()
                .FirstOrDefault(v => v.ViewId == doc.ActiveView.Id);

            uiView?.ZoomAndCenterRectangle(min - pad, max + pad);
        }

        // ── Фильтр выбора ────────────────────────────────────────────────────────────

        private sealed class ElectricalEquipmentFilter : ISelectionFilter
        {
            public bool AllowElement(Element elem) =>
                RevitCompat.GetCategoryId(elem) == (int)BuiltInCategory.OST_ElectricalEquipment &&
                !elem.Document.IsLinked;

            public bool AllowReference(Reference reference, XYZ position) => true;
        }
    }
}
