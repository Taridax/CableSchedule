using System;
using System.IO;
using System.Reflection;
using Autodesk.Revit.UI;
using Autodesk.Revit.ApplicationServices;
using System.Windows.Media.Imaging;
using СableSchedule;

namespace CableSchedule
{
   
        public class CableScheduleApp : IExternalApplication
        {
            public  Result OnStartup(UIControlledApplication application)
            {
                string assemblyLocation = Assembly.GetExecutingAssembly().Location,
                    iconsDirectoryPath = Path.GetDirectoryName(assemblyLocation) + @"\icons\";

                string tabName = "Кабельный журнал";

                
                    application.CreateRibbonTab(tabName);

                    {
                        RibbonPanel panel = application.CreateRibbonPanel(tabName, "Изменение и подключение");

                        panel.AddItem(new PushButtonData(nameof(СhangeCategory), "Замена\nкатегории", assemblyLocation,
                            "СableSchedule.СhangeCategory")
                        {
                            LargeImage = new BitmapImage(new Uri(iconsDirectoryPath + "1.png")),
                            ToolTip =
                                "Меняет категорию выбранных элементов на электрооборудование, для дальнешего подключения в цепь."
                        });

                        panel.AddItem(new PushButtonData(nameof(ConnectionByLine), "Соединение\nпо линии",
                            assemblyLocation,
                            "СableSchedule.ConnectionByLine")
                        {
                            LargeImage = new BitmapImage(new Uri(iconsDirectoryPath + "2.png")),
                            ToolTip = "Подключает все элемементы в последовательную цепь"
                        });

                        panel.AddItem(new PushButtonData(nameof(CreateConduitFromElectricalSystem), "Построить\nкороба",
                            assemblyLocation, "СableSchedule.CreateConduitFromElectricalSystem")
                        {
                            LargeImage = new BitmapImage(new Uri(iconsDirectoryPath + "3.png")),
                            ToolTip = "Отисовка кабельных коробов по траектории цепей"
                        });

                        panel.AddItem(new PushButtonData(nameof(RouteByDijkstra), "Проложить\nпо трассе",
                            assemblyLocation, "СableSchedule.RouteByDijkstra")
                        {
                            LargeImage = new BitmapImage(new Uri(iconsDirectoryPath + "4.png")),
                            ToolTip = "Прокладывает кабель по кабеленесущим системам (алгоритм Дейкстры)"
                        });
                    }
            

                return Result.Succeeded;

            }

            public Result OnShutdown(UIControlledApplication application)
            {
                return Result.Succeeded;
            }
        }
    }

