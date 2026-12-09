using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace LiteBrowser
{
    public partial class MainWindow
    {
        // Стили анимации вкладок: none | normal | creator | dissolve
        static readonly Random fxRng = new();

        // =====================================================================
        //  Меню выбора
        // =====================================================================
        // Одно и то же меню для «Вкладки» (много стилей), «Подсказки», «Музыка» и «Панели» (Без анимации / Обычная)
        string animTarget = "tabs";   // tabs | sug | music | panels

        async Task ShowAnimMenu(string target, string title)
        {
            animTarget = target;
            TabAnimTitle.Text = title;
            bool full = target == "tabs";
            foreach (var f in new[] { TaFrameCreator, TaFrameDissolve, TaFrameGrow, TaFramePortal, TaFrameLiquid, TaFrameSweep, TaFrameSmoke })
                f.Visibility = full ? Visibility.Visible : Visibility.Collapsed;
            // Elevation — у вкладок, панелей, музыки и подсказок; Agera — у вкладок, подсказок, панелей и музыки
            TaFrameElevation.Visibility = full || target == "panels" || target == "music" || target == "sug" ? Visibility.Visible : Visibility.Collapsed;
            TaFrameAgera.Visibility = full || target == "sug" || target == "panels" || target == "music" ? Visibility.Visible : Visibility.Collapsed;
            TaFrameNormal.Margin = new Thickness(0, 0, 0, 10);
            TaFrameElevation.Margin = new Thickness(0, 0, 0, TaFrameAgera.Visibility == Visibility.Visible ? 10 : 0);
            RefreshTabAnimPanel();
            await OpenOverlay(TabAnimPanel, true);
        }

        async void TabAnimMenu_Click(object s, RoutedEventArgs e) => await ShowAnimMenu("tabs", "Анимация вкладок");
        async void AnimSugMenu_Click(object s, RoutedEventArgs e) => await ShowAnimMenu("sug", "Анимация подсказок");
        async void AnimMusicMenu_Click(object s, RoutedEventArgs e) => await ShowAnimMenu("music", "Анимация музыки");
        async void AnimPanelsMenu_Click(object s, RoutedEventArgs e) => await ShowAnimMenu("panels", "Анимация панелей");

        // «Обычная» анимация панелей: из центра, из микроскопической точки до полного размера
        void PanelIn(FrameworkElement p)
        {
            ResetPanelFx(p);
            if (cfg.PanelAnim == "elevation") { ElevPanel(p, false); return; }
            if (cfg.PanelAnim == "agera")
            {
                // панель прячется за левым краем до запуска анимации (она стартует, когда слой панелей уже показан)
                p.RenderTransform = new TranslateTransform(-6000, 0);
                return;
            }
            if (cfg.PanelAnim != "normal") return;

            const double start = 0.01;
            var st = new ScaleTransform(start, start);
            p.RenderTransformOrigin = new Point(0.5, 0.5);
            p.RenderTransform = st;

            var d = TimeSpan.FromMilliseconds(520);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var ax = new DoubleAnimation(start, 1, d) { EasingFunction = ease };
            ax.Completed += (_, _) =>
            {
                // если за это время панель успели открыть заново — не трогаем чужую анимацию
                if (ReferenceEquals(p.RenderTransform, st)) p.RenderTransform = Transform.Identity;
            };
            st.BeginAnimation(ScaleTransform.ScaleXProperty, ax);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(start, 1, d) { EasingFunction = ease });
        }

        // ---------------------------------------------------------------------
        //  Elevation для панелей: панель поднимается над интерфейсом (тень, «парение»); закрытие — наоборот.
        //  Те же ключевые точки, что у вкладок Elevation.
        // ---------------------------------------------------------------------
        int panelStamp;

        static void ResetPanelFx(FrameworkElement p)
        {
            p.BeginAnimation(UIElement.OpacityProperty, null);
            p.Opacity = 1;
            p.Effect = null;
            p.RenderTransform = Transform.Identity;
            p.RenderTransformOrigin = new Point(0.5, 0.5);
        }

        void ElevPanel(FrameworkElement p, bool rev)
        {
            int ms = rev ? 300 : 480;
            var sc = new ScaleTransform(1, 1);
            var tr = new TranslateTransform();
            var g = new TransformGroup();
            g.Children.Add(sc);
            g.Children.Add(tr);
            var sh = new DropShadowEffect { Color = Colors.Black, Direction = 270, BlurRadius = 0, ShadowDepth = 0, Opacity = 0 };
            p.RenderTransformOrigin = new Point(0.5, 0.5);
            p.RenderTransform = g;
            p.Effect = sh;

            tr.BeginAnimation(TranslateTransform.YProperty, Kf(ms, rev, (0, 14), (0.55, -5), (1, 0)));
            sc.BeginAnimation(ScaleTransform.ScaleXProperty, Kf(ms, rev, (0, 0.9), (0.55, 1.05), (1, 1)));
            sc.BeginAnimation(ScaleTransform.ScaleYProperty, Kf(ms, rev, (0, 0.9), (0.55, 1.05), (1, 1)));
            sh.BeginAnimation(DropShadowEffect.BlurRadiusProperty, Kf(ms, rev, (0, 0), (0.55, 18), (1, 0)));
            sh.BeginAnimation(DropShadowEffect.ShadowDepthProperty, Kf(ms, rev, (0, 0), (0.55, 10), (1, 0)));
            sh.BeginAnimation(DropShadowEffect.OpacityProperty, Kf(ms, rev, (0, 0), (0.55, 0.7), (1, 0)));
            p.BeginAnimation(UIElement.OpacityProperty, Kf(ms, rev, (0, 0), (0.4, 1), (1, 1)));

            if (!rev)
            {
                int st = ++panelStamp;
                FxAfter(ms + 40, () =>
                {
                    // панель успели закрыть / открыть другую — не трогаем
                    if (st != panelStamp || p.Visibility != Visibility.Visible) return;
                    ResetPanelFx(p);
                });
            }
        }

        void TabAnimPick_Click(object s, RoutedEventArgs e)
        {
            if (s is not Button b || b.Tag is not string mode) return;
            switch (animTarget)
            {
                case "sug": cfg.SugAnim = mode; cfg.AnimSuggest = mode != "none"; break;
                case "music": cfg.MusicAnim = mode; cfg.AnimMusic = mode != "none"; break;
                case "panels": cfg.PanelAnim = mode; cfg.AnimPanels = mode != "none"; break;
                default: cfg.TabAnim = mode; break;
            }
            SaveSettings();
            ApplyFlags();
            RefreshTabAnimPanel();
        }

        void RefreshTabAnimPanel()
        {
            string cur = animTarget switch
            {
                "sug" => cfg.SugAnim,
                "music" => cfg.MusicAnim,
                "panels" => cfg.PanelAnim,
                _ => cfg.TabAnim
            };
            Brush on = new SolidColorBrush(Color.FromArgb(0xAA, 255, 255, 255));
            TaFrameNone.BorderBrush = cur == "none" ? on : Brushes.Transparent;
            TaFrameNormal.BorderBrush = cur == "normal" ? on : Brushes.Transparent;
            TaFrameCreator.BorderBrush = cur == "creator" ? on : Brushes.Transparent;
            TaFrameDissolve.BorderBrush = cur == "dissolve" ? on : Brushes.Transparent;
            TaFrameGrow.BorderBrush = cur == "grow" ? on : Brushes.Transparent;
            TaFramePortal.BorderBrush = cur == "portal" ? on : Brushes.Transparent;
            TaFrameElevation.BorderBrush = cur == "elevation" ? on : Brushes.Transparent;
            TaFrameLiquid.BorderBrush = cur == "liquid" ? on : Brushes.Transparent;
            TaFrameSweep.BorderBrush = cur == "sweep" ? on : Brushes.Transparent;
            TaFrameSmoke.BorderBrush = cur == "smoke" ? on : Brushes.Transparent;
            TaFrameAgera.BorderBrush = cur == "agera" ? on : Brushes.Transparent;
        }

        // =====================================================================
        //  Появление / исчезновение вкладки
        // =====================================================================
        void TabIn(Border h)
        {
            switch (cfg.TabAnim)
            {
                case "normal": AnimateTabIn(h); break;
                case "creator": CreatorIn(h); break;
                case "dissolve": DissolveIn(h); break;
                default: if (Array.IndexOf(NewTabFx, cfg.TabAnim) >= 0) NewTabIn(h); break;
            }
        }

        // true — анимация сама удалит заголовок; false — удалить сразу
        bool TabOut(Border h)
        {
            switch (cfg.TabAnim)
            {
                case "creator": CreatorOut(h); return true;
                case "dissolve": DissolveOut(h); return true;
                default:
                    if (Array.IndexOf(NewTabFx, cfg.TabAnim) >= 0) { NewTabOut(h); return true; }
                    return false;
            }
        }

        Color TabFxColor(Border h)
        {
            Color c;
            if (h.Background is SolidColorBrush b && b.Color.A > 8) c = b.Color;
            else if (TabBar.TryFindResource("BtnBg") is SolidColorBrush bb) c = bb.Color;
            else c = Color.FromArgb(0x40, 255, 255, 255);
            if (c.A < 0x50) c.A = 0x50;   // чтобы квадратики были заметны
            return c;
        }

        bool TabRect(Border h, out Point tl, out Point br)
        {
            tl = br = default;
            if (!h.IsLoaded || h.ActualWidth < 4 || h.ActualHeight < 4) return false;
            try
            {
                tl = h.TranslatePoint(new Point(0, 0), RootGrid);
                br = h.TranslatePoint(new Point(h.ActualWidth, h.ActualHeight), RootGrid);
                return br.X > tl.X && br.Y > tl.Y;
            }
            catch { return false; }
        }

        System.Windows.Shapes.Rectangle FxSquare(Brush fill, double x, double y, double w, double hgt)
        {
            var r = new System.Windows.Shapes.Rectangle
            {
                Width = w + 0.6, Height = hgt + 0.6, Fill = fill, IsHitTestVisible = false,
                RenderTransformOrigin = new Point(0.5, 0.5)
            };
            Canvas.SetLeft(r, x);
            Canvas.SetTop(r, y);
            FxLayer.Children.Add(r);
            return r;
        }

        // ---------------------------------------------------------------------
        //  Creator: сборка из 100 квадратиков / разлёт 10 квадратиков
        // ---------------------------------------------------------------------
        void CreatorIn(Border h)
        {
            h.Opacity = 0;
            h.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => CreatorInRun(h)));
        }

        async void CreatorInRun(Border h)
        {
            var rects = new List<System.Windows.Shapes.Rectangle>();
            try
            {
                if (!TabRect(h, out var tl, out var br)) { h.Opacity = 1; return; }

                var brush = new SolidColorBrush(TabFxColor(h));
                brush.Freeze();
                const int cols = 25, rows = 4;   // 25 × 4 = 100 квадратиков
                double cw = (br.X - tl.X) / cols, ch = (br.Y - tl.Y) / rows;
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                var dur = TimeSpan.FromMilliseconds(150);

                for (int r = 0; r < rows; r++)
                    for (int c = 0; c < cols; c++)
                    {
                        double fx = tl.X + c * cw, fy = tl.Y + r * ch;
                        double ang = fxRng.NextDouble() * Math.PI * 2, dist = 30 + fxRng.NextDouble() * 50;
                        double sx = fx + Math.Cos(ang) * dist, sy = fy + Math.Sin(ang) * dist;
                        var sq = FxSquare(brush, sx, sy, cw, ch);
                        sq.Opacity = 0;
                        rects.Add(sq);
                        var delay = TimeSpan.FromMilliseconds(fxRng.Next(0, 170));
                        sq.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(sx, fx, dur) { BeginTime = delay, EasingFunction = ease });
                        sq.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(sy, fy, dur) { BeginTime = delay, EasingFunction = ease });
                        sq.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(70)) { BeginTime = delay });
                    }

                await Task.Delay(330);

                // сама вкладка проявляется, квадратики растворяются
                var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120));
                fade.Completed += (_, _) =>
                {
                    h.BeginAnimation(UIElement.OpacityProperty, null);
                    h.Opacity = 1;
                };
                h.BeginAnimation(UIElement.OpacityProperty, fade);
                foreach (var sq in rects)
                    sq.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(120)));
                await Task.Delay(140);
            }
            catch { h.BeginAnimation(UIElement.OpacityProperty, null); h.Opacity = 1; }
            finally { foreach (var sq in rects) FxLayer.Children.Remove(sq); }
        }

        void CreatorOut(Border h)
        {
            if (!TabRect(h, out var tl, out var br)) { TabStrip.Children.Remove(h); return; }

            var brush = new SolidColorBrush(TabFxColor(h));
            brush.Freeze();
            TabStrip.Children.Remove(h);   // вкладка исчезает мгновенно, вместо неё — квадратики

            const int cols = 5, rows = 2;  // 5 × 2 = 10 квадратиков
            double cw = (br.X - tl.X) / cols, ch = (br.Y - tl.Y) / rows;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var rects = new List<System.Windows.Shapes.Rectangle>();

            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols; c++)
                {
                    double fx = tl.X + c * cw, fy = tl.Y + r * ch;
                    double ang = fxRng.NextDouble() * Math.PI * 2, dist = 50 + fxRng.NextDouble() * 80;
                    double tx = fx + Math.Cos(ang) * dist, ty = fy + Math.Sin(ang) * dist;
                    var dur = TimeSpan.FromMilliseconds(380 + fxRng.Next(0, 160));
                    var sq = FxSquare(brush, fx, fy, cw, ch);
                    sq.RenderTransform = new ScaleTransform(1, 1);
                    rects.Add(sq);
                    sq.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(fx, tx, dur) { EasingFunction = ease });
                    sq.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(fy, ty, dur) { EasingFunction = ease });
                    sq.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0, dur));
                    var st = (ScaleTransform)sq.RenderTransform;
                    st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, 0.3, dur));
                    st.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, 0.3, dur));
                }

            var cleanup = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(620) };
            cleanup.Tick += (_, _) =>
            {
                cleanup.Stop();
                foreach (var sq in rects) FxLayer.Children.Remove(sq);
            };
            cleanup.Start();
        }

        // ---------------------------------------------------------------------
        //  Рассеивание: размытие + проявление и обратно
        //  (в WPF нет направленного motion blur, поэтому гауссово размытие + лёгкое растяжение по горизонтали)
        // ---------------------------------------------------------------------
        void DissolveIn(Border h)
        {
            var blur = new BlurEffect { Radius = 14 };
            var st = new ScaleTransform(1.12, 1);
            h.RenderTransformOrigin = new Point(0.5, 0.5);
            h.RenderTransform = st;
            h.Effect = blur;
            h.Opacity = 0;

            var d = TimeSpan.FromMilliseconds(320);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            blur.BeginAnimation(BlurEffect.RadiusProperty, new DoubleAnimation(14, 0, d) { EasingFunction = ease });
            st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.12, 1, d) { EasingFunction = ease });
            var fade = new DoubleAnimation(0, 1, d) { EasingFunction = ease };
            fade.Completed += (_, _) =>
            {
                h.BeginAnimation(UIElement.OpacityProperty, null);
                h.Opacity = 1;
                h.Effect = null;
                h.RenderTransform = Transform.Identity;
            };
            h.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        void DissolveOut(Border h)
        {
            h.IsHitTestVisible = false;
            var blur = new BlurEffect { Radius = 0 };
            var st = new ScaleTransform(1, 1);
            h.RenderTransformOrigin = new Point(0.5, 0.5);
            h.RenderTransform = st;
            h.Effect = blur;

            var d = TimeSpan.FromMilliseconds(280);
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
            blur.BeginAnimation(BlurEffect.RadiusProperty, new DoubleAnimation(0, 16, d) { EasingFunction = ease });
            st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, 1.12, d) { EasingFunction = ease });
            var fade = new DoubleAnimation(h.Opacity, 0, d) { EasingFunction = ease };
            fade.Completed += (_, _) => { TabStrip.Children.Remove(h); LayoutTabs(); };
            h.BeginAnimation(UIElement.OpacityProperty, fade);
        }
    }
}
