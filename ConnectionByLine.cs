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
                // Сохраняем предварительно выделенные приборы до выбора линии,
                // так как PickObject сбросит текущее выделение
                List<ElementId> preSelectedIds = uidoc.Selection.GetElementIds()
                    .Select(id => doc.GetElement(id))
                    .Where(e => e.Category?.Id.Value == (int)BuiltInCategory.OST_ElectricalEquipment
                                && !e.Document.IsLinked)
                    .Select(e => e.Id)
                    .ToList();

                ISelectionFilter curveFilter = new CurveElementSelectionFilter();
                Reference pickedRef = uidoc.Selection.PickObject(ObjectType.Element, curveFilter,
                    "Выберите линию (Detail или Model)");
                if (pickedRef == null) return Result.Cancelled;

                CurveElement selectedCurveElement = doc.GetElement(pickedRef) as CurveElement;
                if (selectedCurveElement == null) return Result.Failed;

                List<CurveElement> chainCurves = new List<CurveElement> { selectedCurveElement };
                HashSet<ElementId> visited = new HashSet<ElementId> { selectedCurveElement.Id };

                CurveElement current = selectedCurveElement;
                bool continueChain = true;

                while (continueChain)
                {
                    continueChain = false;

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
                                    for (int nextEnd = 0; nextEnd <= 1; nextEnd++)
                                    {
                                        var nextConnected = nextCurve.GetAdjoinedCurveElements(nextEnd);
                                        if (nextConnected.Contains(current.Id))
                                        {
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

                List<ElementId> equipmentIds;
                if (preSelectedIds.Count > 0)
                {
                    equipmentIds = preSelectedIds;
                }
                else
                {
                    TaskDialog.Show("Выбор элементов", "Выберите приборы для подключения, затем подтвердите выбор");
                    IList<Reference> refs = uidoc.Selection.PickObjects(
                        ObjectType.Element, new ElectricalEquipmentSelectionFilter(),
                        "Выберите электрооборудование для подключения");
                    equipmentIds = refs.Select(r => r.ElementId).ToList();
                }

                // Вычисляем накопленное расстояние от начала цепи до начала каждого отрезка
                var segmentStarts = new List<(Curve curve, double cumulativeDist)>();
                double cumDist = 0;
                foreach (CurveElement curveElem in chainCurves)
                {
                    segmentStarts.Add((curveElem.GeometryCurve, cumDist));
                    cumDist += curveElem.GeometryCurve.Length;
                }

                // Для каждого прибора определяем позицию вдоль цепи через проекцию центра на ближайший отрезок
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
                        // Проецируем центр прибора на плоскость цепи (игнорируем Z)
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

                List<ElementId> ElectricalEquipmentOrdered = devicePositions
                    .OrderBy(d => d.chainDist)
                    .Select(d => d.equipmentId)
                    .ToList();

                using (Transaction tx = new Transaction(doc, "Подключение приборов по линии"))
                {
                    tx.Start();

                    IList<FamilyInstance> equipmentInstances = ElectricalEquipmentOrdered
                        .Select(id => doc.GetElement(id) as FamilyInstance)
                        .Where(fi => fi != null).ToList();

                    for (int i = 0; i < equipmentInstances.Count - 1; i++)
                    {
                        FamilyInstance panel = equipmentInstances[i];
                        FamilyInstance load = equipmentInstances[i + 1];

                        Connector loadConnector = load.MEPModel?.ConnectorManager?.Connectors
                            .Cast<Connector>()
                            .FirstOrDefault(c => c.Domain == Domain.DomainElectrical && c.ConnectorType == ConnectorType.End);

                        if (loadConnector == null)
                        {
                            message = $"Не удалось найти разъём у элемента {load.Id}";
                            return Result.Failed;
                        }

                        // Проверяем, не существует ли уже цепь между этой парой приборов
                        bool alreadyConnected = new FilteredElementCollector(doc)
                            .OfClass(typeof(ElectricalSystem))
                            .Cast<ElectricalSystem>()
                            .Any(s => s.BaseEquipment?.Id == panel.Id &&
                                      s.Elements.Cast<Element>().Any(e => e.Id == load.Id));
                        if (alreadyConnected) continue;

                        ElectricalSystem system = ElectricalSystem.Create(loadConnector, ElectricalSystemType.Data);
                        if (system == null)
                        {
                            message = $"Не удалось создать цепь для элемента {load.Id}";
                            return Result.Failed;
                        }

                        system.SelectPanel(panel);

                        // Получение параметров "Марка" у панели и нагрузки
                        string panelMark = panel.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString() ?? "Без_марки_панели";
                        string loadMark = load.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString() ?? "Без_марки_нагрузки";

                        // Формируем строку и записываем в параметр "Имя нагрузки"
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

        public class CurveElementSelectionFilter : ISelectionFilter
        {
            public bool AllowElement(Element elem) => (elem is DetailCurve || elem is ModelCurve);
            public bool AllowReference(Reference reference, XYZ position) => true;
        }

        private class ElectricalEquipmentSelectionFilter : ISelectionFilter
        {
            public bool AllowElement(Element elem) =>
                elem.Category?.Id.Value == (int)BuiltInCategory.OST_ElectricalEquipment && !elem.Document.IsLinked;
            public bool AllowReference(Reference reference, XYZ position) => true;
        }
    }
}
