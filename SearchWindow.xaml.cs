using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace LiteBrowser
{
    public enum SearchMode { Normal, Resize, Move }

    /// <summary>
    /// Панель поиска — отдельное маленькое окно-«сателлит» главного окна.
    /// Благодаря этому её можно поставить в любое место, даже поверх сайта.
    /// Подсказки появляются прямо под строкой.
    /// </summary>
    public partial class SearchWindow : Window
    {
        public event Action<string>? Submitted;
        public event Action? Moved;
        public event Action? Resized;
        public event Action<double>? ScaleDragged;
        public event KeyEventHandler? ShortcutKey;

        static readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(5) };

        public bool SuggestEnabled { get; set; } = true;
        public bool AnimateSuggest { get; set; }

        SearchMode mode = SearchMode.Normal;
        double scale = 1, gripStartY, gripStartScale;

        readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(180) };
        CancellationTokenSource? cts;
        List<string> sugs = new();
        readonly List<Border> sugRows = new();
        int sel = -1;
        bool suppress, sugHiding;

        public SearchWindow()
        {
            InitializeComponent();
            PreviewKeyDown += (s, e) => ShortcutKey?.Invoke(s, e);
            debounce.Tick += async (_, _) => { debounce.Stop(); await LoadSuggestions(); };
            Box.LostKeyboardFocus += (_, _) => HideSug();
        }

        public string Text
        {
            get => Box.Text;
            set
            {
                suppress = true;
                Box.Text = value;
                suppress = false;
                HideSug(true);
            }
        }

        // высота без подсказок (чтобы окно не «прыгало» при их появлении)
        public double LayoutHeight => Pill.ActualHeight + (Grip.Visibility == Visibility.Visible ? Grip.ActualHeight : 0);

        public void FocusBox()
        {
            Activate();
            Box.Focus();
            Keyboard.Focus(Box);
            Box.SelectAll();
        }

        public void SetNoise(Brush? noise, double opacity)
        {
            GlassNoise.Background = noise;
            GlassNoise.Opacity = opacity;
            GlassNoise.Visibility = noise == null ? Visibility.Collapsed : Visibility.Visible;
        }

        public void SetWidth(double w)
        {
            Pill.Width = w;
            Sug.Width = w;
        }

        public void SetScale(double s)
        {
            scale = s;
            Pill.MinHeight = 38 * s;   // растёт вместе со шрифтом: текст не обрезается сверху/снизу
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
            if (m != SearchMode.Normal) HideSug(true);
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

        // ---------- подсказки ----------
        void Box_TextChanged(object s, TextChangedEventArgs e)
        {
            Hint.Visibility = string.IsNullOrEmpty(Box.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (suppress) return;

            if (!SuggestEnabled || mode != SearchMode.Normal || !Box.IsKeyboardFocusWithin
                || string.IsNullOrWhiteSpace(Box.Text))
            {
                HideSug();
                return;
            }
            debounce.Stop();
            debounce.Start();
        }

        async Task LoadSuggestions()
        {
            string q = Box.Text.Trim();
            if (q.Length == 0 || !SuggestEnabled) { HideSug(); return; }

            cts?.Cancel();
            cts = new CancellationTokenSource();
            var token = cts.Token;
            try
            {
                string json = await http.GetStringAsync(
                    "https://suggestqueries.google.com/complete/search?client=firefox&hl=ru&q=" + Uri.EscapeDataString(q), token);
                if (token.IsCancellationRequested || Box.Text.Trim() != q || !Box.IsKeyboardFocusWithin) return;

                using var d = JsonDocument.Parse(json);
                var list = new List<string>();
                foreach (var el in d.RootElement[1].EnumerateArray())
                {
                    var t = el.GetString();
                    if (!string.IsNullOrWhiteSpace(t)) list.Add(t!);
                    if (list.Count >= 7) break;
                }
                ShowSug(list);
            }
            catch { }
        }

        void ShowSug(List<string> list)
        {
            if (list.Count == 0) { HideSug(); return; }
            sugs = list;
            sel = -1;
            SugList.Children.Clear();
            sugRows.Clear();

            foreach (var text in list)
            {
                var tb = new TextBlock { Text = text, FontSize = 14 * scale, TextTrimming = TextTrimming.CharacterEllipsis };
                tb.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
                var row = new Border
                {
                    CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 7, 12, 7),
                    Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = tb
                };
                string t = text;
                row.MouseEnter += (_, _) => Select(sugRows.IndexOf(row));
                row.MouseLeftButtonDown += (_, e) => { e.Handled = true; Pick(t); };
                sugRows.Add(row);
                SugList.Children.Add(row);
            }

            bool wasVisible = Sug.Visibility == Visibility.Visible && !sugHiding;
            double from = sugHiding ? Sug.Opacity : 0;
            sugHiding = false;
            Sug.Visibility = Visibility.Visible;
            if (AnimateSuggest)
            {
                if (!wasVisible)
                    Sug.BeginAnimation(OpacityProperty, new DoubleAnimation(from, 1, TimeSpan.FromMilliseconds(170)));
            }
            else
            {
                Sug.BeginAnimation(OpacityProperty, null);
                Sug.Opacity = 1;
            }
        }

        void Select(int i)
        {
            sel = i;
            for (int k = 0; k < sugRows.Count; k++)
            {
                if (k == i) sugRows[k].SetResourceReference(Border.BackgroundProperty, "BtnHover");
                else sugRows[k].Background = Brushes.Transparent;
            }
        }

        void Pick(string text)
        {
            HideSug();
            suppress = true;
            Box.Text = text;
            suppress = false;
            Submitted?.Invoke(text);
        }

        void HideSug(bool immediate = false)
        {
            debounce.Stop();
            cts?.Cancel();
            if (Sug.Visibility != Visibility.Visible) return;

            if (AnimateSuggest && !immediate)
            {
                sugHiding = true;
                var a = new DoubleAnimation(Sug.Opacity, 0, TimeSpan.FromMilliseconds(150));
                a.Completed += (_, _) =>
                {
                    if (!sugHiding) return;
                    sugHiding = false;
                    Sug.BeginAnimation(OpacityProperty, null);
                    Sug.Opacity = 1;
                    Sug.Visibility = Visibility.Collapsed;
                };
                Sug.BeginAnimation(OpacityProperty, a);
            }
            else
            {
                sugHiding = false;
                Sug.BeginAnimation(OpacityProperty, null);
                Sug.Opacity = 1;
                Sug.Visibility = Visibility.Collapsed;
            }
        }

        void Box_GotFocus(object s, KeyboardFocusChangedEventArgs e) => Box.SelectAll();

        void Box_KeyDown(object s, KeyEventArgs e)
        {
            if ((e.Key == Key.Down || e.Key == Key.Up) && Sug.Visibility == Visibility.Visible && sugs.Count > 0)
            {
                int n = sugs.Count;
                int i = e.Key == Key.Down ? (sel + 1) % n : (sel <= 0 ? n - 1 : sel - 1);
                Select(i);
                suppress = true;
                Box.Text = sugs[i];
                Box.CaretIndex = Box.Text.Length;
                suppress = false;
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape) { HideSug(); return; }
            if (e.Key == Key.Enter && Box.Text.Trim().Length > 0)
            {
                HideSug();
                Submitted?.Invoke(Box.Text);
                e.Handled = true;
            }
        }

        // ---------- ручка размера ----------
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
            double dy = e.GetPosition(this).Y - gripStartY;
            ScaleDragged?.Invoke(Math.Clamp(gripStartScale + dy / 38.0, 0.7, 1.8));
        }

        void Grip_Up(object s, MouseButtonEventArgs e)
        {
            Grip.ReleaseMouseCapture();
            Resized?.Invoke();
        }
    }
}
