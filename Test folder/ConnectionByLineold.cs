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
    public class ConnectionByLineold : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            Document doc = uidoc.Document;


            try
            {
                // Фильтр выбора: только DetailCurve и ModelCurve
                ISelectionFilter curveFilter = new CurveElementSelectionFilter();

                // Выбор начального элемента линии
                Reference pickedRef = uidoc.Selection.PickObject(ObjectType.Element, curveFilter,
                    "Выберите линию (Detail или Model)");
                if (pickedRef == null) return Result.Cancelled;




                Element selectedElement = doc.GetElement(pickedRef);
                CurveElement selectedCurveElement = selectedElement as CurveElement;
                if (selectedCurveElement == null) return Result.Failed;



                // Множество для хранения обработанных элементов
                HashSet<ElementId> visited = new HashSet<ElementId>();
                Queue<CurveElement> queue = new Queue<CurveElement>();
                queue.Enqueue(selectedCurveElement);
                visited.Add(selectedCurveElement.Id);

                // Словарь для хранения соответствий между дугами и исходными элементами
                Dictionary<ElementId, ElementId> arcToElementMap = new Dictionary<ElementId, ElementId>();

                // Список для хранения упорядоченных ID электрооборудования
                List<ElementId> ElectricalEquipmentOrdered = new List<ElementId>();



                //Обявление о выборе элементов 
                String attention = "Внимание! Выберите приборы для подключения, затем подтвердите выбор";
                TaskDialog.Show("Выбор элементов", attention);

                //Выбор элементов для подключения, толко электрооборудование
                IList<Reference> selectedElectricalEquipmentRefs = uidoc.Selection.PickObjects(ObjectType.Element,
                    new ElectricalEquipmentSelectionFilter(), "Выберите электрооборудование для подключения");


                using (Transaction tx = new Transaction(doc, "Создание дуг для выбранных элементов"))
                {
                    tx.Start();

                    //Шаг 1: Отрисовка кружочков и запись в словарь
                    foreach (Reference reference in selectedElectricalEquipmentRefs)
                    {
                        Element elem = doc.GetElement(reference);
                        BoundingBoxXYZ bbox = elem.get_BoundingBox(doc.ActiveView);
                        if (bbox == null) continue;

                        XYZ min = bbox.Min;
                        XYZ max = bbox.Max;
                        XYZ center = (min + max) / 2;
                        double radius = min.DistanceTo(max) / 2;

                        // Создание плоскости для дуги
                        Plane plane = Plane.CreateByNormalAndOrigin(XYZ.BasisZ, center);

                        // Определение начального и конечного углов
                        double startAngle = 0;
                        double endAngle = 2 * Math.PI;

                        // Создание дуги
                        Arc arc = Arc.Create(plane, radius, startAngle, endAngle);

                        // Добавление дуги в документ
                        DetailCurve detailArc = doc.Create.NewDetailCurve(doc.ActiveView, arc);

                        // Добавление в словарь
                        arcToElementMap.Add(detailArc.Id, elem.Id);
                    }

                    while (queue.Count > 0)
                    {
                        CurveElement current = queue.Dequeue();

                        // Проверяем оба конца кривой: 0 - начало, 1 - конец
                        for (int end = 0; end <= 1; end++)
                        {
                            ISet<ElementId> connectedIds = current.GetAdjoinedCurveElements(end);
                            foreach (ElementId id in connectedIds)
                            {
                                if (!visited.Contains(id))
                                {
                                    Element elem = doc.GetElement(id);
                                    if (elem is CurveElement ce && (ce is DetailCurve || ce is ModelCurve))
                                    {
                                        queue.Enqueue(ce);
                                        visited.Add(id);
                                    }
                                }
                            }
                        }
                    }

                    // Извлекаем кривые и сортируем по возрастанию ID
                    //List<Curve> curves = visited
                    //    .Select(id => doc.GetElement(id) as CurveElement)
                    //    .Where(ce => ce != null)
                    //    .Select(ce => ce.GeometryCurve)
                    //    .ToList();

                    List<ElementId> sortedChainCurvesIds = visited.OrderBy(id => id.Value).ToList();

                    //// Формируем строку с ID
                    //string idListCurves = string.Join("\n", sortedChainCurvesIds.Select(id => id.Value.ToString()));

                    //// Выводим список кривых ID в диалоговом окне
                    //TaskDialog.Show("Список ID кривых", idListCurves);

                    // Кастим IList<Reference> в List <ElementId>

                    List<ElementId> electricalElementIds = selectedElectricalEquipmentRefs
                        .Select(r => r.ElementId)
                        .ToList();

                    //string electricalElementIdsString = string.Join("\n", electricalElementIds.Select(id => id.Value.ToString()));

                    //// Выводим список элементов цепи ID в диалоговом окне
                    //TaskDialog.Show("Список ID элементов подключения", electricalElementIdsString);


                    // Копия словаря для отслеживания необработанных дуг
                    Dictionary<ElementId, ElementId> remainingArcs =
                        new Dictionary<ElementId, ElementId>(arcToElementMap);

                    //поиск пересечений 

                    foreach (ElementId curveId in sortedChainCurvesIds)
                    {
                        CurveElement chainCurveElement = doc.GetElement(curveId) as CurveElement;
                        if (chainCurveElement == null) continue;

                        Curve chainCurve = chainCurveElement.GeometryCurve;

                        // Берём только начальную точку текущего отрезка
                        XYZ startPoint = chainCurve.GetEndPoint(0);

                        List<(ElementId arcId, ElementId equipmentId, XYZ intersectionPoint, double distance)>
                            intersections = new List<(ElementId, ElementId, XYZ, double)>();

                        // Проверка пересечений с оставшимися дугами
                        foreach (var kvp in remainingArcs)
                        {
                            ElementId arcId = kvp.Key;
                            ElementId equipmentId = kvp.Value;

                            CurveElement arcElement = doc.GetElement(arcId) as CurveElement;
                            if (arcElement == null) continue;

                            Curve arcCurve = arcElement.GeometryCurve;

                            // Проверка пересечения
                            IntersectionResultArray results;
                            SetComparisonResult result = chainCurve.Intersect(arcCurve, out results);

                            if (result == SetComparisonResult.Overlap && results != null && results.Size > 0)
                            {
                                // Инициализируем переменные для поиска ближайшей точки
                                XYZ nearestPoint = null;
                                double minDistance = double.MaxValue;

                                // Перебираем все точки пересечения
                                for (int i = 0; i < results.Size; i++)
                                {
                                    XYZ point = results.get_Item(i).XYZPoint;
                                    double distance = startPoint.DistanceTo(point);

                                    if (distance < minDistance)
                                    {
                                        minDistance = distance;
                                        nearestPoint = point;
                                    }
                                }

                                // Если найдено пересечение — сохраняем
                                if (nearestPoint != null)
                                {
                                    intersections.Add((arcId, equipmentId, nearestPoint, minDistance));
                                }
                            }

                        }

                        // Сортировка пересечений по расстоянию от начальной точки текущей кривой
                        var sortedIntersections = intersections.OrderBy(i => i.distance).ToList();

                        // Добавляем оборудование в список по порядку близости и удаляем дугу из учета
                        foreach (var item in sortedIntersections)
                        {
                            if (!ElectricalEquipmentOrdered.Contains(item.equipmentId))
                            {
                                ElectricalEquipmentOrdered.Add(item.equipmentId);
                                remainingArcs.Remove(item.arcId);
                            }
                        }
                    }



                    // Шаг 2: Создание цепей по списку
                    for (int i = 0;
                         i < ElectricalEquipmentOrdered.Count - 1;
                         i++) // Обрабатываем до предпоследнего элемента
                    {

                        ElectricalSystemType systemType = ElectricalSystemType.Data;


                        // Приводим ElementID 
                        IList<FamilyInstance> equipmentInstances = new List<FamilyInstance>();

                        foreach (ElementId id in ElectricalEquipmentOrdered)
                        {
                            Element element = doc.GetElement(id);
                            if (element is FamilyInstance fi)
                            {
                                equipmentInstances.Add(fi);
                            }
                        }

                        FamilyInstance panel = equipmentInstances[i];
                        FamilyInstance load = equipmentInstances[i + 1];

                        // Получение разъёма подключаемого элемента
                        ConnectorSet loadConnectors = load.MEPModel?.ConnectorManager?.Connectors;
                        Connector loadConnector = null;

                        foreach (Connector c in loadConnectors)
                        {
                            if (c.Domain == Domain.DomainElectrical && c.ConnectorType == ConnectorType.End)
                            {
                                loadConnector = c;
                                break;
                            }
                        }

                        if (loadConnector == null)
                        {
                            message = $"Не удалось найти подходящий разъём у элемента с ID {load.Id}.";
                            return Result.Failed;
                        }

                        // Создание цепи
                        ElectricalSystem electricalSystem = ElectricalSystem.Create(loadConnector, systemType);

                        if (electricalSystem == null)
                        {
                            message = $"Не удалось создать цепь для элемента с ID {load.Id}.";
                            return Result.Failed;
                        }

                        // Установка панели
                        electricalSystem.SelectPanel(panel);

                        // Нумерация цепей
                        Parameter circuitNameParam =
                            electricalSystem.get_Parameter(BuiltInParameter.RBS_ELEC_CIRCUIT_NAME);
                        if (circuitNameParam != null && !circuitNameParam.IsReadOnly)
                        {
                            circuitNameParam.Set($"Цепь {i + 1}");
                        }


                        foreach (ElementId arcId in arcToElementMap.Keys)
                        {
                            try
                            {
                                if (doc.GetElement(arcId) != null)
                                {
                                    doc.Delete(arcId);
                                }
                            }
                            catch (Exception ex)
                            {
                                // Логируем, но не блокируем процесс
                                TaskDialog.Show("Предупреждение",
                                    $"Возможно, элемент с ID {arcId.Value} уже удалён или связан с другим объектом.\n\n{ex.Message}");
                            }
                        }


                    }

                    tx.Commit();
                }


                // Вывод результатов
                string final = "Плагин отработал";
                TaskDialog.Show("Упорядоченное электрооборудование", final);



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


        // Фильтр выбора: только DetailCurve и ModelCurve
        public class CurveElementSelectionFilter : ISelectionFilter
        {
            public bool AllowElement(Element elem)
            {
                return (elem is DetailCurve || elem is ModelCurve);
            }

            public bool AllowReference(Reference reference, XYZ position)
            {
                return true;
            }
        }

        //Фильтр выбора: только OST_ElectricalEquipment
        private class ElectricalEquipmentSelectionFilter : ISelectionFilter
        {
            public bool AllowElement(Element elem)
            {
                return elem.Category != null &&
                       elem.Category.Id.Value == (int)BuiltInCategory.OST_ElectricalEquipment &&
                       elem.Document.IsLinked == false;
            }

            public bool AllowReference(Reference reference, XYZ position) => true;
        }

    }

}