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
    public class CreateConduitFromElectricalSystem : IExternalCommand
    {
        public Result Execute(
            ExternalCommandData commandData,
            ref string message,
            ElementSet elements)
        {
            UIDocument uiDoc = commandData.Application.ActiveUIDocument;
            Document doc = uiDoc.Document;
            Selection selection = uiDoc.Selection;

            // Запрашиваем у пользователя выбор элементов ElectricalEquipment
            IList<Reference> selectedRefs = null;
            try
            {
                selectedRefs = selection.PickObjects(
                    ObjectType.Element,
                    new ElectricalEquipmentSelectionFilter(),
                    "Выберите оборудование Electrical Equipment");
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return Result.Cancelled;
            }

            if (selectedRefs == null || selectedRefs.Count == 0)
            {
                message = "Ничего не выбрано.";
                return Result.Failed;
            }

            using (Transaction trans = new Transaction(doc, "Создать Conduit по цепи"))
            {
                trans.Start();

                // Собираем все цепи в модели один раз
                ICollection<Element> allSystems = new FilteredElementCollector(doc)
                    .OfClass(typeof(ElectricalSystem))
                    .ToElements();

                foreach (Reference reference in selectedRefs)
                {
                    Element element = doc.GetElement(reference);
                    FamilyInstance fi = element as FamilyInstance;
                    if (fi == null)
                        continue;

                    // Найдём все ElectricalSystem, где элемент участвует (нагрузка или панель)
                    List<ElectricalSystem> relatedSystems = new List<ElectricalSystem>();

                    foreach (ElectricalSystem sys in allSystems)
                    {
                        // Проверяем: элемент является нагрузкой?
                        if (sys.Elements.Cast<Element>().Any(e => e.Id == fi.Id))
                        {
                            relatedSystems.Add(sys);
                        }
                        // Проверяем: элемент является панелью (BaseEquipment)?
                        else if (sys.BaseEquipment != null && sys.BaseEquipment.Id == fi.Id)
                        {
                            relatedSystems.Add(sys);
                        }
                    }


                    if (relatedSystems.Count == 0)
                    {
                        TaskDialog.Show("Информация", $"Оборудование {fi.Name} не подключено ни к одной цепи.");
                        continue;
                    }

                    // Для каждой найденной цепи строим Conduit
                    foreach (var foundSystem in relatedSystems)
                    {
                        IList<XYZ> circuitPoints = foundSystem.GetCircuitPath();
                        if (circuitPoints == null || circuitPoints.Count < 2)
                        {
                            TaskDialog.Show("Информация", $"Цепь {foundSystem.Name} не содержит маршрута.");
                            continue;
                        }

                        // Получаем тип Conduit (первый попавшийся)
                        ConduitType conduitType = new FilteredElementCollector(doc)
                            .OfClass(typeof(ConduitType))
                            .Cast<ConduitType>()
                            .FirstOrDefault();
                        if (conduitType == null)
                        {
                            message = "Не найден тип Conduit.";
                            return Result.Failed;
                        }

                        // Определяем уровень по первой точке маршрута
                        Level level = GetLevelAtPoint(doc, circuitPoints[0]);
                        if (level == null)
                        {
                            message = "Не найден уровень для Conduit.";
                            return Result.Failed;
                        }

                        // Строим Conduit по сегментам между точками без соединений на поворотах
                        for (int i = 0; i < circuitPoints.Count - 1; i++)
                        {
                            XYZ start = circuitPoints[i];
                            XYZ end = circuitPoints[i + 1];

                            Conduit.Create(doc, conduitType.Id, start, end, level.Id);
                        }
                    }
                }

                trans.Commit();
            }

            return Result.Succeeded;
        }

        // Вспомогательный метод: Найти ближайший уровень по координате точки
        private Level GetLevelAtPoint(Document doc, XYZ point)
        {
            var levels = new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .OrderBy(l => l.Elevation)
                .ToList();

            foreach (var level in levels)
            {
                if (point.Z >= level.Elevation - 0.1 && point.Z <= level.Elevation + 0.1)
                    return level;
            }

            // Если ничего не найдено — вернуть ближайший уровень
            return levels.FirstOrDefault();
        }

        // Фильтр выбора по Electrical Equipment
        private class ElectricalEquipmentSelectionFilter : ISelectionFilter
        {
            public bool AllowElement(Element elem)
            {
                return elem.Category != null &&
                       elem.Category.Id.IntegerValue == (int)BuiltInCategory.OST_ElectricalEquipment;
            }

            public bool AllowReference(Reference reference, XYZ position)
            {
                return false;
            }
        }
    }
}