using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Linq;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using System.Windows.Media.Imaging;

namespace LiteBrowser
{
    public partial class MusicPanelWindow : Window
    {
        public event Action? HideRequested;
        public event Action? Moved;
        public event Action? Resized;
        public event Action? OptionsChanged;
        public event Action<double>? ScaleDragged;
        public event Action<double>? VolumeCommitted;

        MusicEngine? eng;
        readonly ScaleTransform scaleT = new(1, 1);
        readonly TranslateTransform shiftT = new(0, 0);
        bool hiding;
        readonly Dictionary<string, BitmapImage> thumbs = new();
        double scale = 1, gripStartY, gripStartScale;
        bool moveAnywhere;

        static readonly Brush On = new SolidColorBrush(Color.FromArgb(0x44, 255, 255, 255));

        public MusicPanelWindow()
        {
            InitializeComponent();
            Root.LayoutTransform = scaleT;
            Root.RenderTransform = shiftT;

            Progress.Changed += f => { if (eng != null && eng.Dur > 0) TimeLeft.Text = Fmt(eng.Dur * f); };
            Progress.Committed += f => { if (eng != null) _ = eng.Seek(f); };
            VolumeSlider.Changed += v => { if (eng != null) _ = eng.SetVolume(v); };
            VolumeSlider.Committed += v => VolumeCommitted?.Invoke(v);

            // в режиме «Место» панель можно тащить за любое место
            Root.PreviewMouseLeftButtonDown += (_, e) =>
            {
                if (!moveAnywhere || e.ChangedButton != MouseButton.Left) return;
                e.Handled = true;
                try { DragMove(); } catch { }
                Moved?.Invoke();
            };
        }

        public void Bind(MusicEngine e)
        {
            eng = e;
            e.Changed += Refresh;
            e.Ticked += UpdateProgress;
            VolumeSlider.Value = e.Volume;
            Refresh();
        }

        // ---------- плавное появление / скрытие ----------
        public bool IsHiding => hiding;

        public void ResetVisual()
        {
            AgeraReset();
            hiding = false;
            elevStamp++;
            BeginAnimation(OpacityProperty, null);
            Opacity = 1;
            shiftT.BeginAnimation(TranslateTransform.XProperty, null);
            shiftT.X = 0;
            // после Elevation возвращаем обычное состояние корня
            Root.BeginAnimation(OpacityProperty, null);
            Root.Opacity = 1;
            Root.Effect = null;
            Root.RenderTransformOrigin = new Point(0, 0);
            Root.RenderTransform = shiftT;
        }

        // =====================================================================
        //  Agera: блоки панели собираются из взрыва в центре / сжимаются в него.
        //  Сами вспышки, голова и частицы рисуются в AgeraMusicFx (отдельное прозрачное окно поверх).
        // =====================================================================
        FrameworkElement[]? agBlocks;
        readonly Point[] agOff = new Point[7];
        Brush? rootBg, rootBd;
        bool agOn;
        readonly ScaleTransform beatT = new(1, 1);
        Point thumbRoot;
        bool beatOn;

        public double PanelScale => scale;

        /// <summary>Прямоугольник самой панели на экране (в DIP), без учёта ручки размера.</summary>
        public Rect RootRect() => new Rect(Left, Top, Root.ActualWidth * scale, Root.ActualHeight * scale);

        /// <summary>Центр обложки на экране (в DIP).</summary>
        public Point ThumbCenter()
        {
            // во время Agera-анимации у обложки свои трансформации — берём центр, запомненный при подготовке
            var c = agOn ? thumbRoot : Thumb.TranslatePoint(new Point(Thumb.ActualWidth / 2, Thumb.ActualHeight / 2), Root);
            return new Point(Left + c.X * scale, Top + c.Y * scale);
        }

        static double Back(double k)
        {
            const double c = 1.7;
            return 1 + (c + 1) * Math.Pow(k - 1, 3) + c * Math.Pow(k - 1, 2);
        }

        static double Cl01(double v) => Math.Min(1, Math.Max(0, v));

        /// <summary>
        /// Подготовка к Agera-анимации. show = false — всё скрыто (открытие), true — всё на месте (закрытие).
        /// Фон Root временно заменяется фоном-пластиной, чтобы он мог сжиматься отдельно от блоков.
        /// </summary>
        public void AgeraPrepare(bool show)
        {
            ResetVisual();
            agBlocks ??= new FrameworkElement[] { Thumb, TitleBox, AgList, AgProg, AgCtl, AgBot, AgFoot };
            rootBg = Root.Background;
            rootBd = Root.BorderBrush;
            UpdateLayout();

            var c = new Point(Root.ActualWidth / 2, Root.ActualHeight / 2);
            for (int i = 0; i < agBlocks.Length; i++)
            {
                var b = agBlocks[i];
                var p = b.TranslatePoint(new Point(b.ActualWidth / 2, b.ActualHeight / 2), Root);
                agOff[i] = new Point(c.X - p.X, c.Y - p.Y);
                if (i == 0) thumbRoot = p;
                var g = new TransformGroup();
                g.Children.Add(new ScaleTransform(1, 1));
                g.Children.Add(new TranslateTransform());
                b.RenderTransformOrigin = new Point(0.5, 0.5);
                b.RenderTransform = g;
            }

            Root.Background = null;
            Root.BorderBrush = null;
            AgPlate.RenderTransform = new ScaleTransform(1, 1);
            AgPlate.Visibility = Visibility.Visible;
            agOn = true;

            for (int i = 0; i < agBlocks.Length; i++) AgeraApply(i, show ? 1 : 0, false);
            AgeraPlate(show ? 1 : 0);
        }

        /// <summary>Блок i на прогрессе p (0..1); ov — с «пружинкой» (открытие).</summary>
        public void AgeraApply(int i, double p, bool ov)
        {
            if (!agOn || agBlocks == null) return;
            var b = agBlocks[i];
            if (p <= 0.001) { b.Visibility = Visibility.Hidden; return; }
            double e = ov ? Back(Cl01(p)) : p;
            b.Visibility = Visibility.Visible;
            b.Opacity = Cl01(p * 1.6);
            if (b.RenderTransform is TransformGroup g && g.Children.Count == 2)
            {
                var sc = (ScaleTransform)g.Children[0];
                var tr = (TranslateTransform)g.Children[1];
                sc.ScaleX = sc.ScaleY = Math.Max(0.02, 0.2 + 0.8 * e);
                tr.X = agOff[i].X * (1 - e);
                tr.Y = agOff[i].Y * (1 - e);
            }
        }

        /// <summary>Фон панели: p = 0 — нет, 1 — полный размер.</summary>
        public void AgeraPlate(double p)
        {
            if (!agOn) return;
            AgPlate.Opacity = Cl01(p * 1.5);
            if (AgPlate.RenderTransform is ScaleTransform s)
            {
                double e = 1 - Math.Pow(1 - Cl01(p), 3);
                s.ScaleX = s.ScaleY = Math.Max(0.02, 0.2 + 0.8 * e);
            }
        }

        /// <summary>Дрожь панели перед взрывом.</summary>
        public void AgeraShake(double x, double y)
        {
            shiftT.BeginAnimation(TranslateTransform.XProperty, null);
            shiftT.X = x; shiftT.Y = y;
        }

        /// <summary>Пульс обложки в такт (1 — обычный размер).</summary>
        public void AgeraBeat(double s)
        {
            if (agOn) return;
            if (s <= 1.0001 && !beatOn) return;
            beatOn = s > 1.0001;
            Thumb.RenderTransformOrigin = new Point(0.5, 0.5);
            if (beatOn) { beatT.ScaleX = beatT.ScaleY = s; Thumb.RenderTransform = beatT; }
            else Thumb.RenderTransform = Transform.Identity;
        }

        /// <summary>Возвращает панель в обычное состояние (фон Root, блоки на месте).</summary>
        public void AgeraReset()
        {
            if (beatOn) { beatOn = false; Thumb.RenderTransform = Transform.Identity; }
            if (!agOn) return;
            agOn = false;
            if (agBlocks != null)
                foreach (var b in agBlocks)
                {
                    b.RenderTransform = Transform.Identity;
                    b.Visibility = Visibility.Visible;
                    b.Opacity = 1;
                }
            Root.Background = rootBg;
            Root.BorderBrush = rootBd;
            AgPlate.Visibility = Visibility.Collapsed;
            AgPlate.RenderTransform = Transform.Identity;
            AgPlate.Opacity = 1;
            shiftT.X = 0; shiftT.Y = 0;
        }

        // ---------- Elevation: панель музыки «поднимается» над интерфейсом (как вкладки Elevation) ----------
        int elevStamp;

        public void PrepareElev()
        {
            ResetVisual();
            Root.Opacity = 0;
        }

        public void ElevIn() { hiding = false; ElevRun(false, null); }

        public void ElevOut(Action done)
        {
            if (hiding) return;
            hiding = true;
            ElevRun(true, done);
        }

        static DoubleAnimationUsingKeyFrames Kf(int ms, bool rev, params (double t, double v)[] pts)
        {
            var a = new DoubleAnimationUsingKeyFrames { Duration = new Duration(TimeSpan.FromMilliseconds(ms)) };
            var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
            var seq = rev ? pts.Select(p => (1 - p.t, p.v)).Reverse() : pts;
            foreach (var (t, v) in seq)
                a.KeyFrames.Add(new EasingDoubleKeyFrame(v, KeyTime.FromPercent(Math.Clamp(t, 0, 1)), ease));
            return a;
        }

        void ElevRun(bool rev, Action? done)
        {
            int st = ++elevStamp;
            int ms = rev ? 300 : 480;
            BeginAnimation(OpacityProperty, null);
            Opacity = 1;
            var sc = new ScaleTransform(1, 1);
            var tr = new TranslateTransform();
            var g = new TransformGroup();
            g.Children.Add(sc);
            g.Children.Add(tr);
            var sh = new DropShadowEffect { Color = Colors.Black, Direction = 270, BlurRadius = 0, ShadowDepth = 0, Opacity = 0 };
            Root.RenderTransformOrigin = new Point(0.5, 0.5);
            Root.RenderTransform = g;
            Root.Effect = sh;

            tr.BeginAnimation(TranslateTransform.YProperty, Kf(ms, rev, (0, 14), (0.55, -5), (1, 0)));
            sc.BeginAnimation(ScaleTransform.ScaleXProperty, Kf(ms, rev, (0, 0.9), (0.55, 1.05), (1, 1)));
            sc.BeginAnimation(ScaleTransform.ScaleYProperty, Kf(ms, rev, (0, 0.9), (0.55, 1.05), (1, 1)));
            sh.BeginAnimation(DropShadowEffect.BlurRadiusProperty, Kf(ms, rev, (0, 0), (0.55, 18), (1, 0)));
            sh.BeginAnimation(DropShadowEffect.ShadowDepthProperty, Kf(ms, rev, (0, 0), (0.55, 10), (1, 0)));
            sh.BeginAnimation(DropShadowEffect.OpacityProperty, Kf(ms, rev, (0, 0), (0.55, 0.7), (1, 0)));
            Root.BeginAnimation(OpacityProperty, Kf(ms, rev, (0, 0), (0.4, 1), (1, 1)));

            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms + 30) };
            t.Tick += (_, _) =>
            {
                t.Stop();
                if (st != elevStamp) return;     // анимацию перебили
                if (rev)
                {
                    hiding = false;
                    done?.Invoke();
                    // состояние сбрасывается при следующем показе (PrepareElev / ResetVisual)
                }
                else
                {
                    Root.BeginAnimation(OpacityProperty, null);
                    Root.Opacity = 1;
                    Root.Effect = null;
                    Root.RenderTransformOrigin = new Point(0, 0);
                    Root.RenderTransform = shiftT;
                }
            };
            t.Start();
        }

        public void PrepareIn()
        {
            ResetVisual();
            hiding = false;
            BeginAnimation(OpacityProperty, null);
            Opacity = 0;
            shiftT.BeginAnimation(TranslateTransform.XProperty, null);
            shiftT.X = 24;
        }

        public void AnimateIn()
        {
            hiding = false;
            elevStamp++;
            var d = TimeSpan.FromMilliseconds(230);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            BeginAnimation(OpacityProperty, new DoubleAnimation(Opacity, 1, d) { EasingFunction = ease });
            shiftT.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(shiftT.X, 0, d) { EasingFunction = ease });
        }

        public void AnimateOut(Action done)
        {
            if (hiding) return;
            hiding = true;
            var d = TimeSpan.FromMilliseconds(190);
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
            var fade = new DoubleAnimation(Opacity, 0, d) { EasingFunction = ease };
            fade.Completed += (_, _) =>
            {
                if (!hiding) return;
                hiding = false;
                done();
            };
            BeginAnimation(OpacityProperty, fade);
            shiftT.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(shiftT.X, 24, d) { EasingFunction = ease });
        }

        public void SetScale(double s)
        {
            scale = s;
            scaleT.ScaleX = scaleT.ScaleY = s;
        }

        public void SetEditSize(bool on) => SizeGrip.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        public void SetMoveAnywhere(bool on) => moveAnywhere = on;

        // ---------- отрисовка ----------
        static string Fmt(double sec)
        {
            if (sec < 0 || double.IsNaN(sec)) sec = 0;
            var t = TimeSpan.FromSeconds(Math.Floor(sec));
            return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
        }

        BitmapImage? GetThumb(string? url)
        {
            if (string.IsNullOrEmpty(url)) return null;
            try
            {
                if (!thumbs.TryGetValue(url, out var b))
                {
                    b = new BitmapImage();
                    b.BeginInit();
                    b.UriSource = new Uri(url);
                    b.DecodePixelWidth = 200;
                    b.EndInit();
                    thumbs[url] = b;
                }
                return b;
            }
            catch { return null; }
        }

        void Refresh()
        {
            if (eng == null) return;
            MusicItem? cur = eng.Index >= 0 && eng.Index < eng.Items.Count ? eng.Items[eng.Index] : null;

            TitleText.Text = cur?.Title ?? "Нет музыки";
            DurText.Text = !string.IsNullOrEmpty(eng.Status) ? eng.Status
                         : cur == null ? "Добавьте ссылку внизу"
                         : cur.Duration > 0 ? Fmt(cur.Duration) : "—";

            var tb = GetThumb(cur?.Thumb);
            Thumb.Background = tb != null ? new ImageBrush(tb) { Stretch = Stretch.UniformToFill } : null;
            ThumbIcon.Visibility = tb != null ? Visibility.Collapsed : Visibility.Visible;

            PlayIcon.Visibility = eng.Playing ? Visibility.Collapsed : Visibility.Visible;
            PauseIcon.Visibility = eng.Playing ? Visibility.Visible : Visibility.Collapsed;
            ShuffleBtn.Background = eng.Shuffle ? On : Brushes.Transparent;
            RepeatBtn.Background = eng.Repeat ? On : Brushes.Transparent;

            ListPanel.Children.Clear();
            if (eng.Items.Count == 0)
            {
                ListPanel.Children.Add(new TextBlock
                {
                    Text = "Список пуст. Вставьте ссылку и нажмите «+».",
                    Foreground = new SolidColorBrush(Color.FromArgb(0xAA, 255, 255, 255)),
                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10)
                });
            }
            else
            {
                for (int i = 0; i < eng.Items.Count; i++) ListPanel.Children.Add(MakeRow(i, eng.Items[i]));
            }
            UpdateProgress();
        }

        void UpdateProgress()
        {
            if (eng == null) return;
            bool loaded = eng.Index >= 0;
            if (!Progress.IsDragging)
            {
                Progress.Value = eng.Dur > 0 ? eng.Pos / eng.Dur : 0;
                TimeLeft.Text = Fmt(eng.Pos);
            }
            TimeRight.Text = eng.Dur > 0 ? "-" + Fmt(Math.Max(0, eng.Dur - eng.Pos)) : (loaded ? "" : "");
        }

        FrameworkElement MakeRow(int i, MusicItem it)
        {
            bool active = i == eng!.Index;

            var thumb = new Border
            {
                Width = 76, Height = 56, CornerRadius = new CornerRadius(12), Margin = new Thickness(6, 4, 12, 4),
                Background = new SolidColorBrush(Color.FromArgb(0x33, 255, 255, 255))
            };
            var tb = GetThumb(it.Thumb);
            if (tb != null) thumb.Background = new ImageBrush(tb) { Stretch = Stretch.UniformToFill };

            var title = new TextBlock { Text = it.Title, FontSize = 16, TextTrimming = TextTrimming.CharacterEllipsis };
            var dur = new TextBlock
            {
                Text = it.Duration > 0 ? Fmt(it.Duration) : "—", FontSize = 14,
                Foreground = new SolidColorBrush(Color.FromArgb(0xAA, 255, 255, 255))
            };
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            texts.Children.Add(title);
            texts.Children.Add(dur);

            var dots = new Button
            {
                Width = 36, Height = 44, Style = (Style)FindResource("IconBtn"), Margin = new Thickness(0, 0, 4, 0),
                Content = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M0,0 L0,0.1 M0,6 L0,6.1 M0,12 L0,12.1"),
                    Stroke = Brushes.White, StrokeThickness = 3,
                    StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
                }
            };
            var cm = new ContextMenu();
            var del = new MenuItem { Header = "Удалить" };
            del.Click += (_, _) => { if (eng != null) _ = eng.Remove(it); };
            cm.Items.Add(del);
            dots.Click += (_, _) => { cm.PlacementTarget = dots; cm.IsOpen = true; };

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(thumb);
            Grid.SetColumn(texts, 1); g.Children.Add(texts);
            Grid.SetColumn(dots, 2); g.Children.Add(dots);

            var row = new Border
            {
                CornerRadius = new CornerRadius(16), Margin = new Thickness(0, 0, 0, 4), Child = g, Cursor = Cursors.Hand,
                Background = active ? new SolidColorBrush(Color.FromArgb(0x26, 255, 255, 255)) : Brushes.Transparent,
                BorderBrush = active ? new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)) : Brushes.Transparent,
                BorderThickness = new Thickness(1)
            };
            row.MouseLeftButtonDown += (_, _) => { if (eng != null) _ = eng.PlayIndex(i); };
            return row;
        }

        // ---------- кнопки ----------
        void Shuffle_Click(object s, RoutedEventArgs e)
        {
            if (eng == null) return;
            eng.Shuffle = !eng.Shuffle;
            Refresh();
            OptionsChanged?.Invoke();
        }

        void Repeat_Click(object s, RoutedEventArgs e)
        {
            if (eng == null) return;
            eng.Repeat = !eng.Repeat;
            Refresh();
            OptionsChanged?.Invoke();
        }

        void Prev_Click(object s, RoutedEventArgs e) { if (eng != null) _ = eng.Prev(); }
        void Next_Click(object s, RoutedEventArgs e) { if (eng != null) _ = eng.Next(); }
        void Play_Click(object s, RoutedEventArgs e) { if (eng != null) _ = eng.Toggle(); }

        void Link_Changed(object s, TextChangedEventArgs e) =>
            LinkHint.Visibility = string.IsNullOrEmpty(LinkBox.Text) ? Visibility.Visible : Visibility.Collapsed;

        void Link_KeyDown(object s, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { e.Handled = true; Add_Click(s, e); }
        }

        async void Add_Click(object s, RoutedEventArgs e)
        {
            if (eng == null) return;
            string url = LinkBox.Text.Trim();
            if (url.Length == 0) return;
            eng.Status = "Добавляю...";
            Refresh();
            string? err = await eng.Add(url);
            if (err != null) { eng.Status = err; }
            else { eng.Status = ""; LinkBox.Text = ""; }
            Refresh();
        }

        // ---------- перенос / скрытие / размер ----------
        void Grip_Down(object s, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            e.Handled = true;
            try { DragMove(); } catch { }
            Moved?.Invoke();
        }

        void Hide_Click(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            HideRequested?.Invoke();
        }

        void Size_Down(object s, MouseButtonEventArgs e)
        {
            gripStartY = e.GetPosition(this).Y;
            gripStartScale = scale;
            SizeGrip.CaptureMouse();
            e.Handled = true;
        }

        void Size_Move(object s, MouseEventArgs e)
        {
            if (!SizeGrip.IsMouseCaptured) return;
            double dy = e.GetPosition(this).Y - gripStartY;
            ScaleDragged?.Invoke(Math.Clamp(gripStartScale + dy / 700.0, 0.6, 1.6));
        }

        void Size_Up(object s, MouseButtonEventArgs e)
        {
            SizeGrip.ReleaseMouseCapture();
            Resized?.Invoke();
        }
    }
}
