using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace LiteBrowser
{
    /// <summary>Квадратная кнопка с нотой (отдельное прозрачное окно-сателлит главного окна).</summary>
    public class MusicButtonWindow : Window
    {
        public event Action? Clicked;
        public event Action? Moved;
        public event Action? Resized;
        public event Action<double>? ScaleDragged;

        readonly Border btn, grip;
        readonly System.Windows.Shapes.Path icon;
        readonly ScaleTransform popT = new(1, 1);
        readonly Brush normalBg = new SolidColorBrush(Color.FromArgb(0xB4, 0x12, 0x12, 0x1C));
        readonly Brush hoverBg = new SolidColorBrush(Color.FromArgb(0xD0, 0x24, 0x24, 0x34));
        SearchMode mode = SearchMode.Normal;
        double scale = 1, gripStartY, gripStartScale;

        public MusicButtonWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            ShowActivated = false;
            Title = "Музыка";

            icon = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M9,3 V15 M9,3 L17,1.5 V13 M9,15 A2.5,2.5 0 1 1 4,15 A2.5,2.5 0 1 1 9,15 M17,13 A2.5,2.5 0 1 1 12,13 A2.5,2.5 0 1 1 17,13"),
                Stroke = Brushes.White, StrokeThickness = 1.8,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                Stretch = Stretch.Uniform, Width = 26, Height = 26
            };
            btn = new Border
            {
                Width = 56, Height = 56, CornerRadius = new CornerRadius(16),
                Background = normalBg,
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand, Child = icon
            };
            btn.RenderTransformOrigin = new Point(0.5, 0.5);
            btn.RenderTransform = popT;
            btn.MouseEnter += (_, _) => btn.Background = hoverBg;
            btn.MouseLeave += (_, _) => btn.Background = normalBg;
            btn.MouseLeftButtonDown += Btn_Down;

            var pill = new Border
            {
                Width = 80, Height = 6, CornerRadius = new CornerRadius(3),
                Background = new SolidColorBrush(Color.FromArgb(0xE6, 255, 255, 255)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x88, 0, 0, 0)), BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 5, 0, 0)
            };
            grip = new Border
            {
                Width = 120, Height = 20, Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
                Cursor = Cursors.SizeNS, Visibility = Visibility.Collapsed,
                HorizontalAlignment = HorizontalAlignment.Center, Child = pill
            };
            grip.MouseLeftButtonDown += (_, e) =>
            {
                gripStartY = e.GetPosition(this).Y;
                gripStartScale = scale;
                grip.CaptureMouse();
                e.Handled = true;
            };
            grip.MouseMove += (_, e) =>
            {
                if (!grip.IsMouseCaptured) return;
                double dy = e.GetPosition(this).Y - gripStartY;
                ScaleDragged?.Invoke(Math.Clamp(gripStartScale + dy / 56.0, 0.4, 2.5));
            };
            grip.MouseLeftButtonUp += (_, _) => { grip.ReleaseMouseCapture(); Resized?.Invoke(); };

            var sp = new StackPanel();
            sp.Children.Add(btn);
            sp.Children.Add(grip);
            Content = sp;
        }

        public void SetScale(double s)
        {
            scale = s;
            btn.Width = btn.Height = 56 * s;
            icon.Width = icon.Height = 26 * s;
            btn.CornerRadius = new CornerRadius(16 * s);
        }

        /// <summary>Положение и размер самой кнопки на экране (в DIP) — окно начинается с кнопки.</summary>
        public Rect ButtonRect() => new Rect(Left, Top, btn.ActualWidth, btn.ActualHeight);

        /// <summary>Анимация Agera: кнопка «приседает» при вылете головы (p &lt; 0). Увеличиваться окно кнопки не даёт.</summary>
        public void SetPop(double p)
        {
            double s = Math.Min(1, 1 + p * 0.25);
            popT.ScaleX = popT.ScaleY = s;
        }

        public void SetMode(SearchMode m)
        {
            mode = m;
            grip.Visibility = m == SearchMode.Resize ? Visibility.Visible : Visibility.Collapsed;
            btn.Cursor = m == SearchMode.Move ? Cursors.SizeAll : Cursors.Hand;
        }

        void Btn_Down(object s, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            e.Handled = true;
            if (mode == SearchMode.Move)
            {
                try { DragMove(); } catch { }
                Moved?.Invoke();
            }
            else if (mode == SearchMode.Normal)
            {
                Clicked?.Invoke();
            }
        }
    }
}
