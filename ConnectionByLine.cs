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

                // Шаг 2а. Проверяем что выбранный отрезок является началом цепи,
                // а не серединой. Для этого смотрим у какого конца нет соединения.
                //
                // Возможные ситуации:
                //   endpoint 0 свободен, endpoint 1 подключён → направление верное, идём дальше
                //   endpoint 1 свободен, endpoint 0 подключён → разворачиваем отрезок
                //   оба конца свободны                        → одиночный отрезок, ок
                //   оба конца подключены                      → это середина цепи, ошибка
                {
                    bool end0Connected = selectedCurveElement.GetAdjoinedCurveElements(0).Count > 0;
                    bool end1Connected = selectedCurveElement.GetAdjoinedCurveElements(1).Count > 0;

                    if (end0Connected && end1Connected)
                    {
                        TaskDialog.Show("Неправильный отрезок",
                            "Оба конца выбранного отрезка подключены к другим отрезкам.\n\n" +
                            "Выберите первый отрезок цепи — тот у которого один конец свободен.");
                        return Result.Cancelled;
                    }

                    if (!end0Connected && end1Connected)
                    {
                        // Свободный конец уже index 0 — направление верное, ничего не делаем
                    }
                    else if (end0Connected && !end1Connected)
                    {
                        // Свободный конец имеет index 1 — разворачиваем отрезок
                        // чтобы свободный конец стал index 0 (началом цепи)
                        using (Transaction tx = new Transaction(doc, "Переориентация начального отрезка"))
                        {
                            tx.Start();
                            Curve reversed = selectedCurveElement.GeometryCurve.CreateReversed();
                            CurveElement newCurve;
                            if (selectedCurveElement is DetailCurve)
                                newCurve = doc.Create.NewDetailCurve(doc.ActiveView, reversed);
                            else
                                newCurve = doc.FamilyCreate.NewModelCurve(
                                    reversed, selectedCurveElement.SketchPlane);
                            doc.Delete(selectedCurveElement.Id);
                            selectedCurveElement = newCurve;
                            tx.Commit();
                        }
                    }
                    // Если оба конца свободны — одиночный отрезок, направление оставляем как есть
                }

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

                // Шаг 6. Для каждого прибора проверяем пересечение цепи с его BBox
                // методом слоёв (Slab method), затем определяем позицию вдоль цепи.
                // Приборы у которых ни один сегмент цепи не проходит через BBox — игнорируются.
                var devicePositions = new List<(ElementId equipmentId, double chainDist)>();
                foreach (ElementId equipmentId in equipmentIds)
                {
                    Element elem = doc.GetElement(equipmentId);
                    // BBox в активном виде включает аннотацию прибора
                    BoundingBoxXYZ bbox = elem.get_BoundingBox(doc.ActiveView);
                    if (bbox == null) continue;

                    bool intersects = false;
                    double bestChainDist = 0;

                    foreach (var (curve, startDist) in segmentStarts)
                    {
                        XYZ p = curve.GetEndPoint(0);
                        XYZ q = curve.GetEndPoint(1);

                        if (SegmentIntersectsBBox(p, q, bbox))
                        {
                            // Сегмент пересекает BBox — определяем позицию прибора
                            // вдоль цепи как проекцию центра BBox на этот сегмент
                            XYZ center = (bbox.Min + bbox.Max) / 2;
                            XYZ centerFlat = new XYZ(center.X, center.Y, p.Z);
                            try
                            {
                                IntersectionResult proj = curve.Project(centerFlat);
                                bestChainDist = startDist + p.DistanceTo(proj.XYZPoint);
                            }
                            catch { bestChainDist = startDist; }
                            intersects = true;
                            break;
                        }
                    }

                    // Добавляем прибор только если линия реально пересекла его BBox
                    if (intersects)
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

        // ── Метод слоёв (Slab method) ────────────────────────────────────────────────
        //
        // Проверяет пересекает ли отрезок P→Q прямоугольник BBox в плане (XY).
        //
        // Идея: BBox — это пересечение двух «слоёв»:
        //   слой X: полоса между minX и maxX
        //   слой Y: полоса между minY и maxY
        //
        // Отрезок задаётся параметрически: point(t) = P + t*(Q-P), где t ∈ [0, 1].
        //   t=0 → точка P (начало отрезка)
        //   t=1 → точка Q (конец отрезка)
        //
        // Для каждого слоя находим интервал t в котором отрезок находится внутри слоя:
        //   tEnter = момент входа в слой
        //   tExit  = момент выхода из слоя
        //
        // Пересечение с BBox есть если интервалы обоих слоёв перекрываются
        // и это перекрытие попадает в [0, 1] (то есть на сам отрезок, не на продолжение).
        //
        private static bool SegmentIntersectsBBox(XYZ p, XYZ q, BoundingBoxXYZ bbox)
        {
            double minX = Math.Min(bbox.Min.X, bbox.Max.X);
            double maxX = Math.Max(bbox.Min.X, bbox.Max.X);
            double minY = Math.Min(bbox.Min.Y, bbox.Max.Y);
            double maxY = Math.Max(bbox.Min.Y, bbox.Max.Y);

            // tEnter — последний момент входа во все слои одновременно
            // tExit  — первый момент выхода из любого слоя
            // Пересечение есть пока tEnter <= tExit
            double tEnter = 0.0;
            double tExit  = 1.0;

            // --- Слой X ---
            double dX = q.X - p.X;
            if (Math.Abs(dX) < 1e-9)
            {
                // Отрезок параллелен оси Y — проверяем просто попадает ли X в диапазон
                if (p.X < minX || p.X > maxX) return false;
                // Иначе слой X покрывается полностью, t не ограничивается
            }
            else
            {
                // Находим t для левой и правой границы слоя X:
                // point(t).X = minX  →  t = (minX - P.X) / (Q.X - P.X)
                double t1 = (minX - p.X) / dX;
                double t2 = (maxX - p.X) / dX;
                // t1 должен быть входом (меньшее), t2 — выходом (большее)
                if (t1 > t2) { double tmp = t1; t1 = t2; t2 = tmp; }
                tEnter = Math.Max(tEnter, t1);
                tExit  = Math.Min(tExit,  t2);
                if (tEnter > tExit) return false; // слои уже не пересекаются
            }

            // --- Слой Y ---
            double dY = q.Y - p.Y;
            if (Math.Abs(dY) < 1e-9)
            {
                // Отрезок параллелен оси X — проверяем просто попадает ли Y в диапазон
                if (p.Y < minY || p.Y > maxY) return false;
            }
            else
            {
                // Находим t для нижней и верхней границы слоя Y
                double t1 = (minY - p.Y) / dY;
                double t2 = (maxY - p.Y) / dY;
                if (t1 > t2) { double tmp = t1; t1 = t2; t2 = tmp; }
                tEnter = Math.Max(tEnter, t1);
                tExit  = Math.Min(tExit,  t2);
                if (tEnter > tExit) return false; // слои не пересекаются
            }

            // Оба слоя перекрываются и перекрытие попадает на отрезок [0, 1]
            return true;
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
                RevitCompat.GetCategoryId(elem) == (int)BuiltInCategory.OST_ElectricalEquipment && !elem.Document.IsLinked;
            public bool AllowReference(Reference reference, XYZ position) => true;
        }
    }
}
