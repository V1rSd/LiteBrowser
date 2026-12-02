using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace LiteBrowser
{
    public enum SearchMode { Normal, Resize, Move }

    /// <summary>
    /// Панель поиска — отдельное маленькое окно-«сателлит» главного окна.
    /// Благодаря этому её можно поставить в любое место, даже поверх сайта.
    /// </summary>
    public partial class SearchWindow : Window
    {
        public event Action<string>? Submitted;
        public event Action? Moved;                 // закончили перетаскивание
        public event Action? Resized;               // закончили менять размер
        public event Action<double>? ScaleDragged;  // новый масштаб во время растягивания
        public event KeyEventHandler? ShortcutKey;  // Ctrl+T, Ctrl+W и т.д.

        SearchMode mode = SearchMode.Normal;
        double scale = 1, gripStartY, gripStartScale;

        public SearchWindow()
        {
            InitializeComponent();
            PreviewKeyDown += (s, e) => ShortcutKey?.Invoke(s, e);
        }

        public string Text
        {
            get => Box.Text;
            set => Box.Text = value;
        }

        public void FocusBox()
        {
            Activate();
            Box.Focus();
            Keyboard.Focus(Box);
            Box.SelectAll();
        }

        public void SetWidth(double w) => Pill.Width = w;

        public void SetScale(double s)
        {
            scale = s;
            Pill.Height = 38 * s;
            Box.FontSize = 14 * s;
            Hint.FontSize = 14 * s;
        }

        public void SetMode(SearchMode m)
        {
            mode = m;
            Box.IsHitTestVisible = m == SearchMode.Normal;
            Grip.Visibility = m == SearchMode.Resize ? Visibility.Visible : Visibility.Collapsed;
            if (m == SearchMode.Move) Pill.Cursor = Cursors.SizeAll;
            else Pill.ClearValue(CursorProperty);
        }

        void Pill_Down(object s, MouseButtonEventArgs e)
        {
            if (mode == SearchMode.Move && e.ChangedButton == MouseButton.Left)
            {
                e.Handled = true;
                try { DragMove(); } catch { }
                Moved?.Invoke();
            }
        }

        void Box_TextChanged(object s, TextChangedEventArgs e) =>
            Hint.Visibility = string.IsNullOrEmpty(Box.Text) ? Visibility.Visible : Visibility.Collapsed;

        void Box_GotFocus(object s, KeyboardFocusChangedEventArgs e) => Box.SelectAll();

        void Box_KeyDown(object s, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && Box.Text.Trim().Length > 0)
            {
                Submitted?.Invoke(Box.Text);
                e.Handled = true;
            }
        }

        void Grip_Down(object s, MouseButtonEventArgs e)
        {
            gripStartY = e.GetPosition(this).Y;
            gripStartScale = scale;
            Grip.CaptureMouse();
            e.Handled = true;
        }

        void Grip_Move(object s, MouseEventArgs e)
        {
            if (!Grip.IsMouseCaptured) return;
            double dy = e.GetPosition(this).Y - gripStartY;      // верхний край окна не двигается
            ScaleDragged?.Invoke(Math.Clamp(gripStartScale + dy / 38.0, 0.7, 1.8));
        }

        void Grip_Up(object s, MouseButtonEventArgs e)
        {
            Grip.ReleaseMouseCapture();
            Resized?.Invoke();
        }
    }
}
