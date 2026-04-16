using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace СableSchedule
{
    public class HeightInputDialog : Window
    {
        private readonly TextBox _textBox;

        public int HeightMm { get; private set; }

        public HeightInputDialog(int currentHeightMm = 0)
        {
            Title = "Высота прокладки";
            Width = 280;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;

            var root = new StackPanel { Margin = new Thickness(12) };

            root.Children.Add(new TextBlock
            {
                Text = "Высота прокладки, мм:",
                Margin = new Thickness(0, 0, 0, 4)
            });

            _textBox = new TextBox
            {
                Margin = new Thickness(0, 0, 0, 12),
                Padding = new Thickness(4),
                Text = currentHeightMm.ToString()
            };
            _textBox.Loaded += (s, e) =>
            {
                _textBox.SelectAll();
                _textBox.Focus();
            };
            _textBox.PreviewTextInput += OnPreviewTextInput;
            DataObject.AddPastingHandler(_textBox, OnPaste);
            _textBox.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) Confirm();
                if (e.Key == Key.Escape) DialogResult = false;
            };
            root.Children.Add(_textBox);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            var okBtn = new Button
            {
                Content = "ОК",
                Width = 80,
                Margin = new Thickness(0, 0, 8, 0),
                IsDefault = true
            };
            okBtn.Click += (s, e) => Confirm();

            var cancelBtn = new Button
            {
                Content = "Отмена",
                Width = 80,
                IsCancel = true
            };
            cancelBtn.Click += (s, e) => DialogResult = false;

            buttons.Children.Add(okBtn);
            buttons.Children.Add(cancelBtn);
            root.Children.Add(buttons);

            Content = root;
        }

        private void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            e.Handled = !IsValidInput(_textBox.Text, _textBox.SelectionStart, e.Text);
        }

        private void OnPaste(object sender, DataObjectPastingEventArgs e)
        {
            if (e.DataObject.GetDataPresent(typeof(string)))
            {
                string pasted = (string)e.DataObject.GetData(typeof(string));
                if (!IsValidInput(_textBox.Text, _textBox.SelectionStart, pasted))
                    e.CancelCommand();
            }
            else
            {
                e.CancelCommand();
            }
        }

        // Проверяет, даст ли вставка символов в позицию корректное целое число
        private static bool IsValidInput(string current, int caretPos, string insertion)
        {
            string result = current.Substring(0, caretPos) + insertion + current.Substring(caretPos);
            if (result == "-") return true;
            return int.TryParse(result, out _);
        }

        private void Confirm()
        {
            if (int.TryParse(_textBox.Text, out int value))
            {
                HeightMm = value;
                DialogResult = true;
            }
            else
            {
                _textBox.BorderBrush = Brushes.Red;
                _textBox.Focus();
            }
        }
    }
}
