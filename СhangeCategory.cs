using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;


namespace СableSchedule
{
    [Transaction(TransactionMode.Manual)]
    public class СhangeCategory : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                var uiApplication = commandData.Application;
                var uiDoc = uiApplication.ActiveUIDocument;
                var doc = uiDoc.Document;
                var selection = uiDoc.Selection;

                // Пользователь выбирает несколько семейств.
                IList<Reference> selectedRefs = selection.PickObjects(ObjectType.Element,
                    "Выберите экземпляры семейств для изменения категории");

                // Список для хранения выбранных семейств.
                var families = new List<Family>();

                foreach (var selectedRef in selectedRefs)
                {
                    var familyInstance = doc.GetElement(selectedRef.ElementId) as FamilyInstance;
                    if (familyInstance == null)
                    {
                        TaskDialog.Show("Ошибка", "Один из выбранных элементов не является экземпляром семейства.");
                        continue;
                    }

                    var family = familyInstance.Symbol?.Family;
                    if (family == null)
                    {
                        TaskDialog.Show("Ошибка", "Не удалось получить семейство из выбранного элемента.");
                        continue;
                    }

                    families.Add(family);
                }

                if (families.Count == 0)
                {
                    TaskDialog.Show("Ошибка", "Не выбрано ни одного корректного семейства.");
                    return Result.Failed;
                }

                // Обработка каждого семейства.
                foreach (var family in families.Distinct())
                {
                    SetFamilyCategory(doc, family, commandData.Application);
                }
                
                TaskDialog.Show("Изменение категорий", "Плагин отработал");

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

        private void SetFamilyCategory(Document doc, Family family, UIApplication uiApp)
        {
            Document familyDoc = doc.EditFamily(family);
            if (familyDoc == null)
            {
                TaskDialog.Show("Ошибка", "Не удалось открыть документ семейства для редактирования.");
                return;
            }

            var ownerFamily = familyDoc.OwnerFamily;
            var currentCategory = ownerFamily.FamilyCategory;
            var categoryType = currentCategory.CategoryType;
            var panelTypeParameter = familyDoc.OwnerFamily.get_Parameter(BuiltInParameter.FAMILY_CONTENT_PART_TYPE);

            var categoryCollector = familyDoc.Settings.Categories
                .Cast<Category>()
                .Where(cat => cat.CategoryType == categoryType)
                .OrderBy(cat => cat.Name)
                .ToList();

            if (!categoryCollector.Any())
            {
                TaskDialog.Show("Ошибка", "Нет доступных категорий для изменения.");
                familyDoc.Close(false);
                return;
            }

            BuiltInCategory newBuiltInCategory = BuiltInCategory.OST_ElectricalEquipment;
            panelTypeParameter.Set((int)PartType.OtherPanel);

            Category newCategory = Category.GetCategory(familyDoc, new ElementId((long)newBuiltInCategory));
            if (newCategory == null)
            {
                TaskDialog.Show("Ошибка", "Новая категория не найдена в документе семейства.");
                familyDoc.Close(false);
                return;
            }

            using (Transaction t = new Transaction(familyDoc, "Изменить категорию и классификацию коннекторов"))
            {
                t.Start();
                ownerFamily.FamilyCategory = newCategory;

                // 🔧 ДОБАВЛЕННЫЙ КОД: изменение классификации коннекторов
                var connectorElements = new FilteredElementCollector(familyDoc)
                    .OfClass(typeof(ConnectorElement))
                    .Cast<ConnectorElement>()
                    .ToList();


                foreach (var connector in connectorElements)
                {
                    try
                    {
                        if (connector.Domain == Domain.DomainElectrical)
                        {
                            connector.SystemClassification = MEPSystemClassification.DataCircuit;
                        }
                    }
                    catch (Exception ex)
                    {
                        TaskDialog.Show("Ошибка",
                            $"Ошибка при установке классификации на элемент {connector.Id}: {ex.Message}");
                    }
                }


                t.Commit();
            }

            familyDoc.LoadFamily(doc, new FamilyLoadOptions());
            familyDoc.Close(false);
        }

        private class FamilyLoadOptions : IFamilyLoadOptions
        {
            public bool OnFamilyFound(bool familyInUse, out bool overwriteParameterValues)
            {
                overwriteParameterValues = false;
                return true;
            }

            public bool OnSharedFamilyFound(Family sharedFamily, bool familyInUse, out FamilySource source,
                out bool overwriteParameterValues)
            {
                source = FamilySource.Family;
                overwriteParameterValues = false;
                return true;
            }
        }
    }

}
