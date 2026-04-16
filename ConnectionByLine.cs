using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using System;
using System.Collections.Generic;
using System.Linq;

namespace СableSchedule
{
    [Transaction(TransactionMode.Manual)]
    public class ConnectionByLine: IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            Document doc = uidoc.Document;

            try
            {
                // Шаг 1. Запрашиваем высоту прокладки у пользователя.
                // Текущее значение из настроек проекта показывается как начальное.
                ElectricalSetting electricalSettings = ElectricalSetting.GetElectricalSettings(doc);
                int currentHeightMm = (int)Math.Round(electricalSettings.CircuitPathOffset * 304.8);
                var dialog = new HeightInputDialog(currentHeightMm);
                if (dialog.ShowDialog() != true) return Result.Cancelled;
                int heightMm = dialog.HeightMm;

                // Шаг 2. Пользователь выбирает один отрезок линии —
                // начало цепи, от которого будет строиться порядок подключения
                ISelectionFilter curveFilter = new CurveElementSelectionFilter();
                Reference pickedRef = uidoc.Selection.PickObject(ObjectType.Element, curveFilter,
                    "Выберите линию (Detail или Model)");
                if (pickedRef == null) return Result.Cancelled;

                CurveElement selectedCurveElement = doc.GetElement(pickedRef) as CurveElement;
                if (selectedCurveElement == null) return Result.Failed;

                // Шаг 3. Строим цепочку связанных отрезков (chainCurves).
                // Начинаем с выбранного отрезка и идём вперёд, пока есть
                // соединённые смежные кривые, которые ещё не посещали.
                // Важно: алгоритм идёт только в одну сторону от выбранного
                // отрезка, поэтому выбирать нужно первый отрезок в цепи.
                List<CurveElement> chainCurves = new List<CurveElement> { selectedCurveElement };
                HashSet<ElementId> visited = new HashSet<ElementId> { selectedCurveElement.Id };

                CurveElement current = selectedCurveElement;
                bool continueChain = true;

                while (continueChain)
                {
                    continueChain = false;

                    // Проверяем оба конца текущего отрезка (0 = начало, 1 = конец)
                    for (int currentEnd = 0; currentEnd <= 1; currentEnd++)
                    {
                        var connectedIds = current.GetAdjoinedCurveElements(currentEnd);
                        foreach (ElementId id in connectedIds)
                        {
                            if (!visited.Contains(id))
                            {
                                Element elem = doc.GetElement(id);
                                if (elem is CurveElement nextCurve && (nextCurve is DetailCurve || nextCurve is ModelCurve))
                                {
                                    // Находим, каким концом следующий отрезок примыкает к текущему
                                    for (int nextEnd = 0; nextEnd <= 1; nextEnd++)
                                    {
                                        var nextConnected = nextCurve.GetAdjoinedCurveElements(nextEnd);
                                        if (nextConnected.Contains(current.Id))
                                        {
                                            // Если оба отрезка соединены одноимёнными концами
                                            // (0→0 или 1→1), направление следующего отрезка
                                            // противоположно нужному — разворачиваем его
                                            if (currentEnd == nextEnd)
                                            {
                                                using (Transaction tx = new Transaction(doc, "Переориентация кривой"))
                                                {
                                                    tx.Start();
                                                    Curve reversed = nextCurve.GeometryCurve.CreateReversed();
                                                    CurveElement newCurve;
                                                    if (nextCurve is DetailCurve)
                                                        newCurve = doc.Create.NewDetailCurve(doc.ActiveView, reversed);
                                                    else
                                                        newCurve = doc.FamilyCreate.NewModelCurve(reversed, nextCurve.SketchPlane);
                                                    doc.Delete(nextCurve.Id);
                                                    nextCurve = newCurve;
                                                    tx.Commit();
                                                }
                                            }

                                            chainCurves.Add(nextCurve);
                                            visited.Add(nextCurve.Id);
                                            current = nextCurve;
                                            continueChain = true;
                                            break;
                                        }
                                    }
                                    if (continueChain) break;
                                }
                            }
                        }
                        if (continueChain) break;
                    }
                }

                // Шаг 4. Пользователь выбирает приборы для подключения
                TaskDialog.Show("Выбор элементов", "Внимание! Выберите приборы для подключения, затем подтвердите выбор");

                IList<Reference> refs = uidoc.Selection.PickObjects(
                    ObjectType.Element, new ElectricalEquipmentSelectionFilter(),
                    "Выберите электрооборудование для подключения");
                List<ElementId> equipmentIds = refs.Select(r => r.ElementId).ToList();

                // Шаг 5. Вычисляем накопленное расстояние от начала цепи
                // до начала каждого отрезка, чтобы потом определять позицию
                // прибора как единое число вдоль всей цепи
                var segmentStarts = new List<(Curve curve, double cumulativeDist)>();
                double cumDist = 0;
                foreach (CurveElement curveElem in chainCurves)
                {
                    segmentStarts.Add((curveElem.GeometryCurve, cumDist));
                    cumDist += curveElem.GeometryCurve.Length;
                }

                // Шаг 6. Для каждого прибора определяем его позицию вдоль цепи.
                // Проецируем центр bounding box прибора на каждый отрезок цепи
                // и берём отрезок с минимальным перпендикулярным расстоянием.
                // Итоговая позиция = накопленное расстояние до отрезка +
                // расстояние от начала отрезка до точки проекции.
                var devicePositions = new List<(ElementId equipmentId, double chainDist)>();
                foreach (ElementId equipmentId in equipmentIds)
                {
                    Element elem = doc.GetElement(equipmentId);
                    BoundingBoxXYZ bbox = elem.get_BoundingBox(doc.ActiveView);
                    if (bbox == null) continue;

                    XYZ center = (bbox.Min + bbox.Max) / 2;

                    double bestPerpDist = double.MaxValue;
                    double bestChainDist = 0;

                    foreach (var (curve, startDist) in segmentStarts)
                    {
                        // Приводим центр к плоскости цепи (Z отрезка),
                        // чтобы проекция работала корректно в плане
                        XYZ centerFlat = new XYZ(center.X, center.Y, curve.GetEndPoint(0).Z);
                        try
                        {
                            IntersectionResult proj = curve.Project(centerFlat);
                            if (proj.Distance < bestPerpDist)
                            {
                                bestPerpDist = proj.Distance;
                                bestChainDist = startDist + curve.GetEndPoint(0).DistanceTo(proj.XYZPoint);
                            }
                        }
                        catch { }
                    }

                    devicePositions.Add((elem.Id, bestChainDist));
                }

                // Шаг 7. Сортируем приборы по позиции вдоль цепи —
                // первый в списке ближайший к началу выбранной линии
                List<ElementId> ElectricalEquipmentOrdered = devicePositions
                    .OrderBy(d => d.chainDist)
                    .Select(d => d.equipmentId)
                    .ToList();

                // Шаг 8. Создаём электрические цепи между соседними приборами:
                // каждый прибор[i] становится панелью для прибора[i+1]
                using (Transaction tx = new Transaction(doc, "Подключение приборов по линии"))
                {
                    tx.Start();

                    // Устанавливаем глобальное смещение траектории цепи в настройках проекта.
                    // Новые ElectricalSystem наследуют это значение автоматически.
                    electricalSettings.CircuitPathOffset = heightMm / 304.8;

                    IList<FamilyInstance> equipmentInstances = ElectricalEquipmentOrdered
                        .Select(id => doc.GetElement(id) as FamilyInstance)
                        .Where(fi => fi != null).ToList();

                    for (int i = 0; i < equipmentInstances.Count - 1; i++)
                    {
                        FamilyInstance panel = equipmentInstances[i];
                        FamilyInstance load = equipmentInstances[i + 1];

                        // Ищем электрический коннектор типа End на нагрузке
                        Connector loadConnector = load.MEPModel?.ConnectorManager?.Connectors
                            .Cast<Connector>()
                            .FirstOrDefault(c => c.Domain == Domain.DomainElectrical && c.ConnectorType == ConnectorType.End);

                        if (loadConnector == null)
                        {
                            message = $"Не удалось найти разъём у элемента {load.Id}";
                            return Result.Failed;
                        }

                        // Удаляем существующие цепи между этой парой перед созданием новой
                        var existingSystems = new FilteredElementCollector(doc)
                            .OfClass(typeof(ElectricalSystem))
                            .Cast<ElectricalSystem>()
                            .Where(s => s.BaseEquipment?.Id == panel.Id &&
                                        s.Elements.Cast<Element>().Any(e => e.Id == load.Id))
                            .Select(s => s.Id)
                            .ToList();
                        foreach (ElementId systemId in existingSystems)
                            doc.Delete(systemId);

                        // Создаём цепь от коннектора нагрузки и назначаем панель
                        ElectricalSystem system = ElectricalSystem.Create(loadConnector, ElectricalSystemType.Data);
                        if (system == null)
                        {
                            message = $"Не удалось создать цепь для элемента {load.Id}";
                            return Result.Failed;
                        }

                        system.SelectPanel(panel);

                        // Записываем имя цепи в формате "МаркаПанели/МаркаНагрузки"
                        string panelMark = panel.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString() ?? "Без_марки_панели";
                        string loadMark = load.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString() ?? "Без_марки_нагрузки";
                        string loadName = $"{panelMark}/{loadMark}";

                        Parameter loadNameParam = system.get_Parameter(BuiltInParameter.RBS_ELEC_CIRCUIT_NAME);
                        if (loadNameParam != null && !loadNameParam.IsReadOnly)
                            loadNameParam.Set(loadName);
                    }

                    tx.Commit();
                }

                TaskDialog.Show("Подключение по линии", "Плагин отработал");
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

        // Фильтр выбора: только Detail Line и Model Line
        public class CurveElementSelectionFilter : ISelectionFilter
        {
            public bool AllowElement(Element elem) => (elem is DetailCurve || elem is ModelCurve);
            public bool AllowReference(Reference reference, XYZ position) => true;
        }

        // Фильтр выбора: только ElectricalEquipment из текущего документа (не из связанных)
        private class ElectricalEquipmentSelectionFilter : ISelectionFilter
        {
            public bool AllowElement(Element elem) =>
                elem.Category?.Id.Value == (int)BuiltInCategory.OST_ElectricalEquipment && !elem.Document.IsLinked;
            public bool AllowReference(Reference reference, XYZ position) => true;
        }
    }
}
