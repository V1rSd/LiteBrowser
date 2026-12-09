using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace LiteBrowser
{
    /// <summary>
    /// Стеклянная замена стандартному белому MessageBox: та же панель, что у настроек
    /// (полупрозрачный фон, скруглённые края), кнопки в стиле PnlBtn.
    /// Сигнатура совпадает с MessageBox.Show, поэтому используется как прямая замена.
    /// </summary>
    public static class GlassBox
    {
        public static MessageBoxResult Show(Window? owner, string text, string title,
            MessageBoxButton buttons = MessageBoxButton.OK,
            MessageBoxImage image = MessageBoxImage.None,
            MessageBoxResult defaultResult = MessageBoxResult.None)
        {
            var w = new Window
            {
                Title = title, WindowStyle = WindowStyle.None, AllowsTransparency = true,
                Background = Brushes.Transparent, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.WidthAndHeight, Foreground = Brushes.White, FontSize = 14,
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };
            if (owner != null && owner.IsLoaded && owner.IsVisible)
            {
                w.Owner = owner;
                w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                w.FontFamily = owner.FontFamily;
            }

            var res = Application.Current.Resources;
            var result = MessageBoxResult.None;

            // ----- заголовок: значок + название -----
            string glyph = image switch
            {
                MessageBoxImage.Warning => "",
                MessageBoxImage.Error => "",
                MessageBoxImage.Question => "",
                _ => ""
            };
            var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 0, 0), Background = Brushes.Transparent };
            head.Children.Add(new TextBlock
            {
                Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 26,
                Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0)
            });
            head.Children.Add(new TextBlock
            {
                Text = title, FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White,
                VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 340
            });
            head.MouseLeftButtonDown += (_, e) => { try { w.DragMove(); } catch { } };

            var line = new Border { Height = 1, Background = new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255)), Margin = new Thickness(0, 14, 0, 16) };

            var msg = new TextBlock
            {
                Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.White,
                FontSize = 14, MaxWidth = 400, MinWidth = 300, Margin = new Thickness(2, 0, 2, 20)
            };

            // ----- кнопки -----
            var kinds = buttons switch
            {
                MessageBoxButton.OKCancel => new List<MessageBoxResult> { MessageBoxResult.OK, MessageBoxResult.Cancel },
                MessageBoxButton.YesNo => new List<MessageBoxResult> { MessageBoxResult.Yes, MessageBoxResult.No },
                MessageBoxButton.YesNoCancel => new List<MessageBoxResult> { MessageBoxResult.Yes, MessageBoxResult.No, MessageBoxResult.Cancel },
                _ => new List<MessageBoxResult> { MessageBoxResult.OK }
            };
            string Caption(MessageBoxResult r) => r switch
            {
                MessageBoxResult.Yes => "Да",
                MessageBoxResult.No => "Нет",
                MessageBoxResult.Cancel => "Отмена",
                _ => "OK"
            };
            // что вернуть при Esc / закрытии окна
            MessageBoxResult escape = kinds.Contains(MessageBoxResult.Cancel) ? MessageBoxResult.Cancel
                                    : kinds.Contains(MessageBoxResult.No) ? MessageBoxResult.No
                                    : MessageBoxResult.OK;
            if (defaultResult == MessageBoxResult.None || !kinds.Contains(defaultResult)) defaultResult = kinds[0];

            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            Button? defBtn = null;
            foreach (var k in kinds)
            {
                var kk = k;
                var b = new Button
                {
                    Content = Caption(k), MinWidth = 110, Height = 40, Margin = new Thickness(10, 0, 0, 0),
                    Style = (Style)res["PnlBtn"], IsDefault = k == defaultResult
                };
                b.Click += (_, _) => { result = kk; w.Close(); };
                if (k == defaultResult) defBtn = b;
                row.Children.Add(b);
            }

            var sp = new StackPanel();
            sp.Children.Add(head);
            sp.Children.Add(line);
            sp.Children.Add(msg);
            sp.Children.Add(row);

            var panel = new Border { Style = (Style)res["GlassPanel"], Child = sp };
            w.Content = panel;

            w.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape) { result = escape; w.Close(); }
            };
            w.Loaded += (_, _) => defBtn?.Focus();

            w.ShowDialog();
            return result == MessageBoxResult.None ? escape : result;
        }
    }
}
