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

                Dictionary<ElementId, ElementId> arcToElementMap = new Dictionary<ElementId, ElementId>();
                List<ElementId> ElectricalEquipmentOrdered = new List<ElementId>();

                TaskDialog.Show("Выбор элементов", "Внимание! Выберите приборы для подключения, затем подтвердите выбор");

                IList<Reference> selectedElectricalEquipmentRefs = uidoc.Selection.PickObjects(
                    ObjectType.Element, new ElectricalEquipmentSelectionFilter(),
                    "Выберите электрооборудование для подключения");

                using (Transaction tx = new Transaction(doc, "Создание дуг для выбранных элементов"))
                {
                    tx.Start();

                    foreach (Reference reference in selectedElectricalEquipmentRefs)
                    {
                        Element elem = doc.GetElement(reference);
                        BoundingBoxXYZ bbox = elem.get_BoundingBox(doc.ActiveView);
                        if (bbox == null) continue;

                        XYZ center = (bbox.Min + bbox.Max) / 2;
                        double radius = bbox.Min.DistanceTo(bbox.Max) / 2;

                        Plane plane = Plane.CreateByNormalAndOrigin(XYZ.BasisZ, center);
                        Arc arc = Arc.Create(plane, radius, 0, 2 * Math.PI);
                        DetailCurve detailArc = doc.Create.NewDetailCurve(doc.ActiveView, arc);
                        arcToElementMap.Add(detailArc.Id, elem.Id);
                    }

                    Dictionary<ElementId, ElementId> remainingArcs = new Dictionary<ElementId, ElementId>(arcToElementMap);

                    foreach (CurveElement curveElem in chainCurves)
                    {
                        Curve chainCurve = curveElem.GeometryCurve;
                        XYZ startPoint = chainCurve.GetEndPoint(0);

                        var intersections = new List<(ElementId arcId, ElementId equipmentId, XYZ point, double distance)>();

                        foreach (var kvp in remainingArcs)
                        {
                            Curve arcCurve = (doc.GetElement(kvp.Key) as CurveElement)?.GeometryCurve;
                            if (arcCurve == null) continue;

                            arcCurve.Intersect(chainCurve, out IntersectionResultArray results);
                            if (results != null && results.Size > 0)
                            {
                                for (int i = 0; i < results.Size; i++)
                                {
                                    XYZ point = results.get_Item(i).XYZPoint;
                                    double distance = startPoint.DistanceTo(point);
                                    intersections.Add((kvp.Key, kvp.Value, point, distance));
                                }
                            }
                        }

                        foreach (var item in intersections.OrderBy(i => i.distance))
                        {
                            if (!ElectricalEquipmentOrdered.Contains(item.equipmentId))
                            {
                                ElectricalEquipmentOrdered.Add(item.equipmentId);
                                remainingArcs.Remove(item.arcId);
                            }
                        }
                    }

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


                    foreach (ElementId arcId in arcToElementMap.Keys.ToList())
                    {
                        try { if (doc.GetElement(arcId) != null) doc.Delete(arcId); }
                        catch { }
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
