using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using System;
using System.Collections.Generic;
using System.Linq;

namespace СableSchedule
{
    /// <summary>
    /// Команда прокладки кабеля по кабеленесущим системам с использованием алгоритма Дейкстры.
    ///
    /// Порядок работы:
    /// 1. Пользователь выбирает электрооборудование
    /// 2. Пользователь выбирает элементы кабеленесущей трассы (лотки, короба, воздуховоды)
    /// 3. Для каждой пары приборов из ElectricalSystem алгоритм ищет кратчайший путь
    /// 4. Создаются участки кабеля (Conduit) от приборов до трассы («последняя миля»)
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class RouteByDijkstra : IExternalCommand
    {
        // 1.5 метра в футах (внутренние единицы Revit: 1 фут = 304.8 мм)
        private const double ProximityRadius = 1.5 / 0.3048;

        // Минимальная длина создаваемого участка кабеля (~30 мм).
        // Отрезки короче этого значения Revit не принимает.
        private const double MinSegmentLength = 0.1;

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            Document doc = uidoc.Document;

            try
            {
                // Шаг 1: Выбор электрооборудования
                TaskDialog.Show("Шаг 1 из 2", "Выберите электрооборудование для прокладки кабеля");
                var equipRefs = uidoc.Selection.PickObjects(
                    ObjectType.Element,
                    new ElectricalEquipmentFilter(),
                    "Выберите электрооборудование");

                var equipIds = equipRefs.Select(r => r.ElementId).ToHashSet();

                // Шаг 2: Выбор элементов кабеленесущей трассы
                TaskDialog.Show("Шаг 2 из 2", "Выберите элементы кабельной трассы: лотки, короба, воздуховоды и их фитинги");
                var carrierRefs = uidoc.Selection.PickObjects(
                    ObjectType.Element,
                    new CableCarrierFilter(),
                    "Выберите элементы кабельной трассы");

                var carrierElements = carrierRefs.Select(r => doc.GetElement(r)).ToList();

                // Шаг 3: Строим граф из выбранных кабеленесущих элементов.
                // Узлы — коннекторы элементов, рёбра — сами элементы.
                var graph = new MepGraph();
                graph.BuildFromElements(carrierElements);

                // Шаг 4: Находим уровень для создания Conduit
                Level level = GetNearestLevel(doc, carrierElements);
                if (level == null)
                {
                    message = "Не найден уровень Revit";
                    return Result.Failed;
                }

                // Шаг 5: Находим тип кабелепровода (Conduit) для «последней мили»
                ConduitType conduitType = new FilteredElementCollector(doc)
                    .OfClass(typeof(ConduitType))
                    .Cast<ConduitType>()
                    .FirstOrDefault();
                if (conduitType == null)
                {
                    message = "В проекте нет ни одного типа Conduit";
                    return Result.Failed;
                }

                int routed = 0;
                int skipped = 0;

                using (Transaction tx = new Transaction(doc, "Прокладка кабеля по трассе"))
                {
                    tx.Start();

                    // Перебираем все выбранные приборы
                    foreach (var equipId in equipIds)
                    {
                        var equipment = doc.GetElement(equipId) as FamilyInstance;
                        if (equipment == null) continue;

                        // Находим ElectricalSystem где этот прибор является нагрузкой
                        var systems = new FilteredElementCollector(doc)
                            .OfClass(typeof(ElectricalSystem))
                            .Cast<ElectricalSystem>()
                            .Where(s => s.BaseEquipment != null &&
                                        s.Elements.Cast<Element>().Any(e => e.Id == equipId))
                            .ToList();

                        foreach (var system in systems)
                        {
                            var panel = system.BaseEquipment as FamilyInstance;
                            if (panel == null) continue;

                            XYZ equipPt = GetElementCenter(equipment, doc);
                            XYZ panelPt = GetElementCenter(panel, doc);

                            // Запускаем Дейкстру: ищем кратчайший путь через трассу
                            var path = DijkstraSolver.FindPath(graph, panelPt, equipPt, ProximityRadius);

                            if (path == null || path.Count < 2)
                            {
                                skipped++;
                                continue;
                            }

                            // Создаём участок «последней мили» от панели до точки входа в трассу
                            TryCreateConduit(doc, conduitType.Id, level.Id,
                                path[0], path[1], MinSegmentLength);

                            // Создаём участок «последней мили» от точки выхода трассы до прибора
                            TryCreateConduit(doc, conduitType.Id, level.Id,
                                path[path.Count - 2], path[path.Count - 1], MinSegmentLength);

                            routed++;
                        }
                    }

                    tx.Commit();
                }

                TaskDialog.Show("Прокладка кабеля",
                    $"Проложено цепей: {routed}\nПропущено (нет пути): {skipped}");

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

        /// <summary>
        /// Создаёт участок Conduit если его длина больше минимально допустимой.
        /// </summary>
        private static void TryCreateConduit(
            Document doc, ElementId conduitTypeId, ElementId levelId,
            XYZ from, XYZ to, double minLength)
        {
            if (from.DistanceTo(to) < minLength) return;
            try
            {
                Conduit.Create(doc, conduitTypeId, from, to, levelId);
            }
            catch { }
        }

        /// <summary>
        /// Возвращает центр bounding box элемента.
        /// </summary>
        private static XYZ GetElementCenter(Element elem, Document doc)
        {
            var bbox = elem.get_BoundingBox(null) ?? elem.get_BoundingBox(doc.ActiveView);
            return bbox != null ? (bbox.Min + bbox.Max) / 2 : XYZ.Zero;
        }

        /// <summary>
        /// Возвращает уровень, ближайший к средней высоте кабеленесущих элементов.
        /// </summary>
        private static Level GetNearestLevel(Document doc, IList<Element> carriers)
        {
            if (carriers.Count == 0)
                return new FilteredElementCollector(doc)
                    .OfClass(typeof(Level))
                    .Cast<Level>()
                    .OrderBy(l => l.Elevation)
                    .FirstOrDefault();

            double avgZ = carriers
                .Select(e => e.get_BoundingBox(null))
                .Where(b => b != null)
                .Select(b => (b.Min.Z + b.Max.Z) / 2)
                .DefaultIfEmpty(0)
                .Average();

            return new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .OrderBy(l => Math.Abs(l.Elevation - avgZ))
                .FirstOrDefault();
        }

        // Фильтр: только кабеленесущие элементы и их фитинги.
        // Линейные участки — типизированные классы (CableTray, Conduit, Duct).
        // Фитинги в Revit API — это FamilyInstance, проверяем по категории.
        public class CableCarrierFilter : ISelectionFilter
        {
            private static readonly HashSet<BuiltInCategory> _fittingCategories =
                new HashSet<BuiltInCategory>
                {
                    BuiltInCategory.OST_CableTrayFitting,
                    BuiltInCategory.OST_ConduitFitting,
                    BuiltInCategory.OST_DuctFitting,
                };

            public bool AllowElement(Element elem)
            {
                if (elem is CableTray || elem is Conduit || elem is Duct)
                    return true;

                if (elem is FamilyInstance && elem.Category != null)
                    return _fittingCategories.Contains((BuiltInCategory)elem.Category.Id.Value);

                return false;
            }

            public bool AllowReference(Reference reference, XYZ position) => true;
        }

        // Фильтр: только электрооборудование текущего документа
        private class ElectricalEquipmentFilter : ISelectionFilter
        {
            public bool AllowElement(Element elem) =>
                elem.Category?.Id.Value == (int)BuiltInCategory.OST_ElectricalEquipment
                && !elem.Document.IsLinked;

            public bool AllowReference(Reference reference, XYZ position) => true;
        }
    }
}
