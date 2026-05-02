using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace СableSchedule
{
    /// <summary>
    /// Окно настроек плагина «Кабельный журнал».
    ///
    /// Структура окна:
    ///   Секция «Настройка параметров цепей»:
    ///     Марка кабеля, провода:  [комбобокс с фильтрацией]
    ///
    /// Комбобокс позволяет как выбрать параметр из выпадающего списка,
    /// так и начать вводить имя — список фильтруется по введённому тексту.
    /// </summary>
    internal sealed class SettingsWindow : Window
    {
        private readonly PluginSettings _settings;
        private readonly ICollectionView _view;

        private readonly ComboBox _cableMarkCombo;

        // Буфер последнего текста — чтобы не сбрасывать курсор при каждом нажатии
        private string _lastFilterText = "";

        public SettingsWindow(PluginSettings settings, List<string> allParams)
        {
            _settings = settings;

            // Отсортированный список всех параметров
            var sorted = allParams.OrderBy(p => p, StringComparer.CurrentCultureIgnoreCase).ToList();
            _view = CollectionViewSource.GetDefaultView(sorted);

            // ── Корневой контейнер ───────────────────────────────────────────
            var root = new Grid { Margin = new Thickness(14) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // заголовок
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) }); // отступ
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // параметры
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(14) }); // отступ
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // кнопки

            // ── Заголовок секции ─────────────────────────────────────────────
            var header = new TextBlock
            {
                Text = "Настройка параметров цепей",
                FontWeight = FontWeights.SemiBold,
                FontSize = 13
            };
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            // ── Строка параметра ─────────────────────────────────────────────
            var paramGrid = new Grid();
            paramGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
            paramGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var lbl = new Label
            {
                Content = "Марка кабеля, провода:",
                VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(0, 0, 8, 0)
            };
            Grid.SetColumn(lbl, 0);
            paramGrid.Children.Add(lbl);

            _cableMarkCombo = new ComboBox
            {
                IsEditable = true,
                IsTextSearchEnabled = false,
                StaysOpenOnEdit = true,
                ItemsSource = _view,
                Text = _settings.CableMarkParameter,
                VerticalAlignment = VerticalAlignment.Center
            };
            _cableMarkCombo.KeyUp += OnKeyUp;

            Grid.SetColumn(_cableMarkCombo, 1);
            paramGrid.Children.Add(_cableMarkCombo);

            Grid.SetRow(paramGrid, 2);
            root.Children.Add(paramGrid);

            // ── Кнопки ───────────────────────────────────────────────────────
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            var saveBtn = new Button
            {
                Content = "Сохранить",
                Width = 100,
                Margin = new Thickness(0, 0, 8, 0),
                IsDefault = true
            };
            saveBtn.Click += (s, e) =>
            {
                _settings.CableMarkParameter = _cableMarkCombo.Text;
                DialogResult = true;
            };

            var cancelBtn = new Button
            {
                Content = "Отмена",
                Width = 80,
                IsCancel = true
            };

            buttons.Children.Add(saveBtn);
            buttons.Children.Add(cancelBtn);
            Grid.SetRow(buttons, 4);
            root.Children.Add(buttons);

            // ── Свойства окна ─────────────────────────────────────────────────
            Title = "Настройки плагина — Кабельный журнал";
            Width = 530;
            Height = 160;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Content = root;
        }

        // ── Фильтрация списка при вводе текста ───────────────────────────────

        private void OnKeyUp(object sender, KeyEventArgs e)
        {
            // Навигационные клавиши не должны сбрасывать фильтр
            if (e.Key == Key.Down || e.Key == Key.Up ||
                e.Key == Key.Enter || e.Key == Key.Escape)
                return;

            string text = _cableMarkCombo.Text;
            if (text == _lastFilterText) return;
            _lastFilterText = text;

            // Применяем фильтр: оставляем строки, содержащие введённый текст
            _view.Filter = string.IsNullOrEmpty(text)
                ? (Predicate<object>)null
                : item => ((string)item).IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;

            // Восстанавливаем текст и показываем выпадающий список
            _cableMarkCombo.Text = text;
            _cableMarkCombo.IsDropDownOpen = _view.Cast<object>().Any();
        }
    }
}
