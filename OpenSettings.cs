using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.UI;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Interop;

namespace СableSchedule
{
    /// <summary>
    /// Открывает окно настроек плагина «Кабельный журнал».
    /// Вызывается кнопкой с шестерёнкой на ленте Revit.
    /// </summary>
    [Transaction(TransactionMode.ReadOnly)]
    public class OpenSettings : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            Document doc = commandData.Application.ActiveUIDocument.Document;

            // Собираем имена всех параметров, назначенных электрическим цепям.
            // Ограничиваем выборку 50 элементами — для производительности этого достаточно,
            // поскольку параметры схемы одинаковы для всех цепей одного проекта.
            var paramNames = new HashSet<string>();

            var sample = new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_ElectricalCircuit)
                .WhereElementIsNotElementType()
                .Cast<ElectricalSystem>()
                .Take(50)
                .ToList();

            foreach (ElectricalSystem circuit in sample)
            {
                foreach (Parameter param in (circuit as Element).Parameters)
                {
                    string name = param.Definition?.Name;
                    if (!string.IsNullOrWhiteSpace(name))
                        paramNames.Add(name);
                }
            }

            // Загружаем текущие настройки и открываем окно
            PluginSettings settings = PluginSettings.Load();
            var window = new SettingsWindow(settings, paramNames.OrderBy(p => p).ToList());

            // Привязываем окно к главному окну Revit — не даём ему уйти за Revit
            new WindowInteropHelper(window).Owner = commandData.Application.MainWindowHandle;

            if (window.ShowDialog() == true)
                settings.Save();

            return Result.Succeeded;
        }
    }
}
