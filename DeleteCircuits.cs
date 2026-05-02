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
    /// <summary>
    /// Удаляет все электрические цепи (ElectricalSystem), связанные с выбранным оборудованием.
    /// Ищет цепи, в которых прибор является нагрузкой ИЛИ базовым оборудованием (панелью).
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class DeleteCircuits : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            Document doc = uidoc.Document;

            try
            {
                // Выбор электрооборудования
                var equipRefs = uidoc.Selection.PickObjects(
                    ObjectType.Element,
                    new ElectricalEquipmentFilter(),
                    "Выберите электрооборудование для удаления цепей");

                var equipIds = new HashSet<ElementId>(equipRefs.Select(r => r.ElementId));

                // Ищем все цепи, в которых выбранное оборудование является нагрузкой или панелью
                var circuitsToDelete = new FilteredElementCollector(doc)
                    .OfClass(typeof(ElectricalSystem))
                    .Cast<ElectricalSystem>()
                    .Where(s =>
                    {
                        // Прибор является панелью этой цепи
                        if (s.BaseEquipment != null &&
                            equipIds.Contains((s.BaseEquipment as Element).Id))
                            return true;

                        // Прибор является нагрузкой этой цепи
                        return (s as MEPSystem).Elements
                            .Cast<Element>()
                            .Any(e => equipIds.Contains(e.Id));
                    })
                    .ToList();

                if (circuitsToDelete.Count == 0)
                {
                    TaskDialog.Show("Удаление цепей",
                        "У выбранного оборудования не найдено электрических цепей.");
                    return Result.Succeeded;
                }

                // Запрашиваем подтверждение
                TaskDialogResult confirm = TaskDialog.Show(
                    "Удаление цепей",
                    string.Format("Будет удалено цепей: {0}\n\nПродолжить?", circuitsToDelete.Count),
                    TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No);

                if (confirm != TaskDialogResult.Yes)
                    return Result.Cancelled;

                // Удаляем цепи
                int deleted = 0;
                int failed = 0;

                using (var tx = new Transaction(doc, "Удаление электрических цепей"))
                {
                    tx.Start();
                    foreach (ElectricalSystem circuit in circuitsToDelete)
                    {
                        try
                        {
                            doc.Delete(circuit.Id);
                            deleted++;
                        }
                        catch
                        {
                            failed++;
                        }
                    }
                    tx.Commit();
                }

                string resultMsg = string.Format("Удалено цепей: {0}", deleted);
                if (failed > 0)
                    resultMsg += string.Format("\nНе удалось удалить: {0}", failed);

                TaskDialog.Show("Удаление цепей", resultMsg);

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

        private class ElectricalEquipmentFilter : ISelectionFilter
        {
            public bool AllowElement(Element elem) =>
                RevitCompat.GetCategoryId(elem) == (int)BuiltInCategory.OST_ElectricalEquipment
                && !elem.Document.IsLinked;

            public bool AllowReference(Reference reference, XYZ position) => true;
        }
    }
}
