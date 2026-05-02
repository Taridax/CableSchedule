using System;
using System.IO;
using System.Reflection;
using Autodesk.Revit.UI;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using СableSchedule;

namespace CableSchedule
{
    public class CableScheduleApp : IExternalApplication
    {
        /// <summary>
        /// Загружает иконку из ресурсов, встроенных в DLL (Embedded Resource).
        ///
        /// Имя ресурса: «CableSchedule.icons.{fileName}»
        /// (пространство имён + папка + имя файла, разделитель — точка).
        ///
        /// Дополнительно принудительно выставляет DPI = 96, чтобы WPF
        /// не масштабировал иконку если PNG сохранён с DPI ≠ 96.
        /// </summary>
        private static BitmapSource LoadIcon(string fileName)
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            string resourceName = asm.GetName().Name + ".icons." + fileName;

            using (Stream stream = asm.GetManifestResourceStream(resourceName))
            {
                if (stream == null)
                    throw new InvalidOperationException(
                        "Ресурс не найден: " + resourceName + "\n" +
                        "Убедитесь что файл добавлен в проект и свойство 'Действие при сборке' = 'Внедрённый ресурс'.");

                var frame = BitmapFrame.Create(stream,
                    BitmapCreateOptions.PreservePixelFormat,
                    BitmapCacheOption.OnLoad);

                // Если DPI уже 96 — возвращаем как есть
                if (Math.Abs(frame.DpiX - 96.0) < 1.0 && Math.Abs(frame.DpiY - 96.0) < 1.0)
                {
                    frame.Freeze();
                    return frame;
                }

                // Копируем пиксели и пересоздаём с DPI = 96
                int w      = frame.PixelWidth;
                int h      = frame.PixelHeight;
                int stride = (w * frame.Format.BitsPerPixel + 7) / 8;
                var pixels = new byte[h * stride];
                frame.CopyPixels(pixels, stride, 0);

                var result = BitmapSource.Create(w, h, 96, 96,
                    frame.Format, frame.Palette, pixels, stride);
                result.Freeze();
                return result;
            }
        }

        public Result OnStartup(UIControlledApplication application)
        {
            string assemblyLocation = Assembly.GetExecutingAssembly().Location;
            string tabName = "Кабельный журнал";

            application.CreateRibbonTab(tabName);

            RibbonPanel panel = application.CreateRibbonPanel(tabName, "Изменение и подключение");

            panel.AddItem(new PushButtonData(nameof(OpenSettings), "Настройки\nплагина",
                assemblyLocation, "СableSchedule.OpenSettings")
            {
                LargeImage = LoadIcon("OpenSettings.png"),
                ToolTip = "Настройка параметров проекта, используемых при формировании журнала цепей."
            });

            panel.AddItem(new PushButtonData(nameof(СhangeCategory), "Замена\nкатегории",
                assemblyLocation, "СableSchedule.СhangeCategory")
            {
                LargeImage = LoadIcon("ChangeCategory.png"),
                ToolTip = "Меняет категорию выбранных элементов на электрооборудование, для дальнейшего подключения в цепь."
            });

            panel.AddItem(new PushButtonData(nameof(ConnectionByLine), "Соединение\nпо линии",
                assemblyLocation, "СableSchedule.ConnectionByLine")
            {
                LargeImage = LoadIcon("ConnectionByLine.png"),
                ToolTip = "Подключает все элементы в последовательную цепь."
            });

            panel.AddItem(new PushButtonData(nameof(RouteByDijkstra), "Проложить\nпо трассе",
                assemblyLocation, "СableSchedule.RouteByDijkstra")
            {
                LargeImage = LoadIcon("RouteByDijkstra.png"),
                ToolTip = "Прокладывает кабель по кабеленесущим системам (алгоритм Дейкстры). " +
                          "Сначала выделите трассу, затем запустите и выберите оборудование."
            });

            panel.AddItem(new PushButtonData(nameof(DeleteCircuits), "Удалить\nцепи",
                assemblyLocation, "СableSchedule.DeleteCircuits")
            {
                LargeImage = LoadIcon("DeleteCircuits.png"),
                ToolTip = "Удаляет все электрические цепи для выбранного оборудования."
            });

            panel.AddItem(new PushButtonData(nameof(MakeCircuitJournal), "Журнал\nцепей",
                assemblyLocation, "СableSchedule.MakeCircuitJournal")
            {
                LargeImage = LoadIcon("MakeCircuitJournal.png"),
                ToolTip = "Формирует журнал электрических цепей и сохраняет в CSV-файл."
            });

            panel.AddItem(new PushButtonData(nameof(ShowCircuitRoute), "Показать\nтрассу",
                assemblyLocation, "СableSchedule.ShowCircuitRoute")
            {
                LargeImage = LoadIcon("ShowCircuitRoute.png"),
                ToolTip = "Временно изолирует в активном виде трассу цепи выбранного прибора. " +
                          "Для сброса: кнопка «очков» в строке вида → «Сбросить временное скрытие/изоляцию»."
            });

            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            return Result.Succeeded;
        }
    }
}
