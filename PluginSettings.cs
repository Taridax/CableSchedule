using System;
using System.IO;
using System.Xml.Serialization;

namespace СableSchedule
{
    /// <summary>
    /// Настройки плагина «Кабельный журнал».
    /// Сохраняются в XML-файле %AppData%\CableSchedule\settings.xml.
    ///
    /// Каждое публичное свойство — это параметр-маппинг:
    /// имя проектного параметра, из которого читается значение при экспорте.
    /// </summary>
    [XmlRoot("CableScheduleSettings")]
    public class PluginSettings
    {
        private static readonly string SettingsDir =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "CableSchedule");

        private static readonly string SettingsPath =
            Path.Combine(SettingsDir, "settings.xml");

        // ── Параметры-маппинги ───────────────────────────────────────────────

        /// <summary>Параметр электрической цепи с маркой кабеля/провода.</summary>
        public string CableMarkParameter { get; set; } = "ITV_CRC_Тип кабеля";

        // Здесь будут добавляться новые параметры по мере расширения плагина.

        // ── Сохранение / загрузка ────────────────────────────────────────────

        /// <summary>
        /// Загружает настройки из файла.
        /// Если файл отсутствует или повреждён — возвращает настройки по умолчанию.
        /// </summary>
        public static PluginSettings Load()
        {
            try
            {
                if (!File.Exists(SettingsPath))
                    return new PluginSettings();

                var ser = new XmlSerializer(typeof(PluginSettings));
                using (var stream = File.OpenRead(SettingsPath))
                    return (PluginSettings)ser.Deserialize(stream);
            }
            catch
            {
                return new PluginSettings();
            }
        }

        /// <summary>Сохраняет текущие настройки в файл.</summary>
        public void Save()
        {
            Directory.CreateDirectory(SettingsDir);
            var ser = new XmlSerializer(typeof(PluginSettings));
            using (var stream = File.Create(SettingsPath))
                ser.Serialize(stream, this);
        }
    }
}
