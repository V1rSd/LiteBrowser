using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace LiteBrowser
{
    // Новые стили анимации вкладок: grow | portal | elevation | liquid | sweep | smoke
    public partial class MainWindow
    {
        static readonly string[] NewTabFx = { "grow", "portal", "elevation", "liquid", "sweep", "smoke", "agera" };

        // «Версия» анимации заголовка: если вкладку закрыли, пока шла анимация появления,
        // отложенные действия старой анимации ничего не трогают
        readonly Dictionary<Border, int> fxStamp = new();

        int FxStampNext(Border h)
        {
            fxStamp.TryGetValue(h, out var v);
            fxStamp[h] = ++v;
            return v;
        }

        bool FxAlive(Border h, int s) => fxStamp.TryGetValue(h, out var v) && v == s;

        static readonly IEasingFunction FxSine = MakeSine();
        static IEasingFunction MakeSine()
        {
            var e = new SineEase { EasingMode = EasingMode.EaseInOut };
            e.Freeze();
            return e;
        }

        static void FxAfter(int ms, Action a)
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Math.Max(1, ms)) };
            t.Tick += (_, _) =>
            {
                t.Stop();
                try { a(); } catch { }
            };
            t.Start();
        }

        // Анимация по ключевым точкам (время 0..1, значение). rev = true — та же анимация, проигранная задом наперёд
        static DoubleAnimationUsingKeyFrames Kf(int ms, bool rev, params (double t, double v)[] pts)
        {
            var a = new DoubleAnimationUsingKeyFrames { Duration = new Duration(TimeSpan.FromMilliseconds(ms)) };
            IEnumerable<(double t, double v)> seq = rev ? pts.Select(p => (1 - p.t, p.v)).Reverse() : pts;
            foreach (var (t, v) in seq)
                a.KeyFrames.Add(new EasingDoubleKeyFrame(v, KeyTime.FromPercent(Math.Clamp(t, 0, 1)), FxSine));
            return a;
        }

        // Заголовок целиком возвращается в обычное состояние
        void FxReset(Border h)
        {
            h.BeginAnimation(UIElement.OpacityProperty, null);
            h.Opacity = 1;
            h.Effect = null;
            h.RenderTransform = Transform.Identity;
            h.OpacityMask = null;
            h.Clip = null;
            h.IsHitTestVisible = true;
        }

        void FxRemoveHeader(Border h)
        {
            fxStamp.Remove(h);
            TabStrip.Children.Remove(h);
            LayoutTabs();
        }

        // Положение вкладки в RootGrid без учёта её собственной анимации (RenderTransform)
        bool LayoutRect(Border h, out Point tl, out Point br)
        {
            tl = br = default;
            if (!h.IsLoaded || h.ActualWidth < 4 || h.ActualHeight < 4) return false;
            try
            {
                if (VisualTreeHelper.GetParent(h) is not FrameworkElement parent) return false;
                var off = VisualTreeHelper.GetOffset(h);
                tl = parent.TranslatePoint(new Point(off.X, off.Y), RootGrid);
                br = parent.TranslatePoint(new Point(off.X + h.ActualWidth, off.Y + h.ActualHeight), RootGrid);
                return br.X > tl.X && br.Y > tl.Y;
            }
            catch { return false; }
        }

        T FxAdd<T>(List<UIElement> list, T el, double left, double top) where T : UIElement
        {
            el.IsHitTestVisible = false;
            Canvas.SetLeft(el, left);
            Canvas.SetTop(el, top);
            FxLayer.Children.Add(el);
            list.Add(el);
            return el;
        }

        void FxClear(List<UIElement> list)
        {
            foreach (var e in list) FxLayer.Children.Remove(e);
            list.Clear();
        }

        // =====================================================================
        //  Вход / выход
        // =====================================================================
        void NewTabIn(Border h)
        {
            switch (cfg.TabAnim)
            {
                case "grow": GrowIn(h); break;
                case "portal": PortalRun(h, false); break;
                case "elevation": ElevRun(h, false); break;
                case "liquid": LiquidIn(h); break;
                case "sweep": SweepRun(h, false); break;
                case "smoke": SmokeRun(h, false); break;
                case "agera": AgeraIn(h); break;
            }
        }

        void NewTabOut(Border h)
        {
            switch (cfg.TabAnim)
            {
                case "grow": GrowOut(h); break;
                case "portal": PortalRun(h, true); break;
                case "elevation": ElevRun(h, true); break;
                case "liquid": LiquidOut(h); break;
                case "sweep": SweepRun(h, true); break;
                case "smoke": SmokeRun(h, true); break;
                case "agera": AgeraOut(h); break;
            }
        }

        // =====================================================================
        //  Рост: из ничего растёт до обычного размера, слегка «пружинит»; уходит уменьшаясь
        // =====================================================================
        void GrowIn(Border h)
        {
            int s = FxStampNext(h);
            const int ms = 400;
            var st = new ScaleTransform(0, 0);
            h.RenderTransformOrigin = new Point(0.5, 0.5);
            h.RenderTransform = st;
            h.Opacity = 0;

            var sc = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(ms) };
            sc.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0)));
            sc.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(0.58), new CubicEase { EasingMode = EasingMode.EaseOut }));
            sc.KeyFrames.Add(new EasingDoubleKeyFrame(0.91, KeyTime.FromPercent(0.80), FxSine));   // чуть уменьшается
            sc.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(1), FxSine));          // и обратно
            st.BeginAnimation(ScaleTransform.ScaleXProperty, sc);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, sc);
            h.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));

            FxAfter(ms + 30, () => { if (FxAlive(h, s)) FxReset(h); });
        }

        void GrowOut(Border h)
        {
            int s = FxStampNext(h);
            const int ms = 200;
            h.IsHitTestVisible = false;
            var st = new ScaleTransform(1, 1);
            h.RenderTransformOrigin = new Point(0.5, 0.5);
            h.RenderTransform = st;
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
            var d = TimeSpan.FromMilliseconds(ms);
            st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, 0, d) { EasingFunction = ease });
            st.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, 0, d) { EasingFunction = ease });
            h.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(h.Opacity, 0, d) { EasingFunction = ease });
            FxAfter(ms + 20, () => { if (FxAlive(h, s)) FxRemoveHeader(h); });
        }

        // =====================================================================
        //  Портал: из точки в центре с лёгким свечением и размытием; выход — то же наоборот
        // =====================================================================
        void PortalRun(Border h, bool rev)
        {
            int s = FxStampNext(h);
            const int ms = 480;
            var st = new ScaleTransform(1, 1);
            var blur = new BlurEffect { Radius = 0 };
            h.RenderTransformOrigin = new Point(0.5, 0.5);
            h.RenderTransform = st;
            h.Effect = blur;
            if (rev) h.IsHitTestVisible = false; else h.Opacity = 0;

            st.BeginAnimation(ScaleTransform.ScaleXProperty, Kf(ms, rev, (0, 0.03), (0.65, 1), (1, 1)));
            st.BeginAnimation(ScaleTransform.ScaleYProperty, Kf(ms, rev, (0, 0.03), (0.30, 0.06), (1, 1)));
            blur.BeginAnimation(BlurEffect.RadiusProperty, Kf(ms, rev, (0, 16), (1, 0)));
            h.BeginAnimation(UIElement.OpacityProperty, Kf(ms, rev, (0, 0), (0.35, 1), (1, 1)));

            var glow = new List<UIElement>();
            void Glow()
            {
                if (!FxAlive(h, s) || !LayoutRect(h, out var tl, out var br)) return;
                double w = br.X - tl.X, hg = br.Y - tl.Y;
                double gw = w * 1.5, gh = Math.Max(hg * 3, 64);
                var fill = new RadialGradientBrush();
                fill.GradientStops.Add(new GradientStop(Color.FromArgb(0xE0, 0xD8, 0xEC, 0xFF), 0));
                fill.GradientStops.Add(new GradientStop(Color.FromArgb(0x80, 0x7F, 0xB4, 0xFF), 0.45));
                fill.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0x7F, 0xB4, 0xFF), 1));
                var e = new Ellipse { Width = gw, Height = gh, Fill = fill, Opacity = 0, RenderTransformOrigin = new Point(0.5, 0.5) };
                var gs = new ScaleTransform(0.1, 0.1);
                e.RenderTransform = gs;
                FxAdd(glow, e, (tl.X + br.X) / 2 - gw / 2, (tl.Y + br.Y) / 2 - gh / 2);
                e.BeginAnimation(UIElement.OpacityProperty, Kf(ms, rev, (0, 0), (0.4, 0.95), (1, 0)));
                gs.BeginAnimation(ScaleTransform.ScaleXProperty, Kf(ms, rev, (0, 0.1), (1, 1)));
                gs.BeginAnimation(ScaleTransform.ScaleYProperty, Kf(ms, rev, (0, 0.1), (1, 1)));
            }
            if (rev) Glow(); else h.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(Glow));

            FxAfter(ms + 40, () =>
            {
                FxClear(glow);
                if (!FxAlive(h, s)) return;
                if (rev) FxRemoveHeader(h); else FxReset(h);
            });
        }

        // =====================================================================
        //  Elevation: вкладка поднимается над интерфейсом (тень, «парение»); выход — наоборот
        // =====================================================================
        void ElevRun(Border h, bool rev)
        {
            int s = FxStampNext(h);
            const int ms = 480;
            var sc = new ScaleTransform(1, 1);
            var tr = new TranslateTransform();
            var g = new TransformGroup();
            g.Children.Add(sc);
            g.Children.Add(tr);
            var sh = new DropShadowEffect { Color = Colors.Black, Direction = 270, BlurRadius = 0, ShadowDepth = 0, Opacity = 0 };
            h.RenderTransformOrigin = new Point(0.5, 0.5);
            h.RenderTransform = g;
            h.Effect = sh;
            h.Background = new SolidColorBrush(TabFxColor(h));   // чтобы у «парящей» вкладки была видна тень целиком
            if (rev) h.IsHitTestVisible = false; else h.Opacity = 0;

            tr.BeginAnimation(TranslateTransform.YProperty, Kf(ms, rev, (0, 14), (0.55, -5), (1, 0)));
            sc.BeginAnimation(ScaleTransform.ScaleXProperty, Kf(ms, rev, (0, 0.9), (0.55, 1.05), (1, 1)));
            sc.BeginAnimation(ScaleTransform.ScaleYProperty, Kf(ms, rev, (0, 0.9), (0.55, 1.05), (1, 1)));
            sh.BeginAnimation(DropShadowEffect.BlurRadiusProperty, Kf(ms, rev, (0, 0), (0.55, 18), (1, 0)));
            sh.BeginAnimation(DropShadowEffect.ShadowDepthProperty, Kf(ms, rev, (0, 0), (0.55, 10), (1, 0)));
            sh.BeginAnimation(DropShadowEffect.OpacityProperty, Kf(ms, rev, (0, 0), (0.55, 0.7), (1, 0)));
            h.BeginAnimation(UIElement.OpacityProperty, Kf(ms, rev, (0, 0), (0.4, 1), (1, 1)));

            FxAfter(ms + 40, () =>
            {
                if (!FxAlive(h, s)) return;
                if (rev) { FxRemoveHeader(h); return; }
                FxReset(h);
                RefreshTabSel();   // вернуть настоящий фон вкладки
            });
        }

        // =====================================================================
        //  Light Sweep: яркий блик открывает вкладку / тёмный блик закрывает её
        // =====================================================================
        void SweepRun(Border h, bool rev)
        {
            int s = FxStampNext(h);
            const int ms = 560;
            var tt = new TranslateTransform(-0.75, 0);
            var mask = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0), RelativeTransform = tt };
            var solid = Color.FromArgb(0xFF, 0, 0, 0);
            var none = Color.FromArgb(0x00, 0, 0, 0);
            if (!rev)
            {
                mask.GradientStops.Add(new GradientStop(solid, 0));
                mask.GradientStops.Add(new GradientStop(solid, 0.55));
                mask.GradientStops.Add(new GradientStop(none, 0.75));
                mask.GradientStops.Add(new GradientStop(none, 1));
            }
            else
            {
                h.IsHitTestVisible = false;
                mask.GradientStops.Add(new GradientStop(none, 0));
                mask.GradientStops.Add(new GradientStop(none, 0.55));
                mask.GradientStops.Add(new GradientStop(solid, 0.75));
                mask.GradientStops.Add(new GradientStop(solid, 1));
            }
            h.OpacityMask = mask;

            var fx = new List<UIElement>();
            void Go()
            {
                if (!FxAlive(h, s)) return;
                tt.BeginAnimation(TranslateTransform.XProperty,
                    new DoubleAnimation(-0.75, 0.75, TimeSpan.FromMilliseconds(ms)) { EasingFunction = FxSine });

                if (LayoutRect(h, out var tl, out var br))
                {
                    double w = br.X - tl.X, hg = br.Y - tl.Y;
                    var box = new Canvas { Width = w, Height = hg, Clip = new RectangleGeometry(new Rect(0, 0, w, hg), hg * 0.31, hg * 0.31) };
                    FxAdd(fx, box, tl.X, tl.Y);

                    double gw = Math.Max(24, w * 0.38);
                    var fill = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
                    Color mid = rev ? Color.FromArgb(0xB8, 0, 0, 0) : Color.FromArgb(0xE0, 0xFF, 0xFF, 0xFF);
                    Color edge = Color.FromArgb(0, mid.R, mid.G, mid.B);
                    fill.GradientStops.Add(new GradientStop(edge, 0));
                    fill.GradientStops.Add(new GradientStop(mid, 0.5));
                    fill.GradientStops.Add(new GradientStop(edge, 1));
                    var bar = new Rectangle
                    {
                        Width = gw, Height = hg * 1.7, Fill = fill, IsHitTestVisible = false,
                        RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new SkewTransform(-22, 0)
                    };
                    Canvas.SetTop(bar, -hg * 0.35);
                    box.Children.Add(bar);
                    // центр блика совпадает с краем маски: x = (0.65 + X) * w
                    bar.BeginAnimation(Canvas.LeftProperty,
                        new DoubleAnimation(-0.1 * w - gw / 2, 1.4 * w - gw / 2, TimeSpan.FromMilliseconds(ms)) { EasingFunction = FxSine });
                }
            }
            if (rev) Go(); else h.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(Go));

            FxAfter(ms + 80, () =>
            {
                FxClear(fx);
                if (!FxAlive(h, s)) return;
                if (rev) FxRemoveHeader(h); else FxReset(h);
            });
        }

        // =====================================================================
        //  Дым: полупрозрачное облако обволакивает вкладку; выход — то же наоборот
        // =====================================================================
        void SmokeRun(Border h, bool rev)
        {
            int s = FxStampNext(h);
            const int ms = 680;
            var blur = new BlurEffect { Radius = 0 };
            h.Effect = blur;
            if (rev) h.IsHitTestVisible = false; else h.Opacity = 0;
            h.BeginAnimation(UIElement.OpacityProperty, Kf(ms, rev, (0, 0), (0.55, 1), (1, 1)));
            blur.BeginAnimation(BlurEffect.RadiusProperty, Kf(ms, rev, (0, 9), (0.7, 0), (1, 0)));

            var puffs = new List<UIElement>();
            void Puffs()
            {
                if (!FxAlive(h, s) || !LayoutRect(h, out var tl, out var br)) return;
                double w = br.X - tl.X, hg = br.Y - tl.Y;
                for (int i = 0; i < 9; i++)
                {
                    double pw = Math.Max(34, w * (0.40 + fxRng.NextDouble() * 0.40));
                    double ph = Math.Max(30, pw * (0.65 + fxRng.NextDouble() * 0.2));
                    double cx = tl.X + w * (0.08 + fxRng.NextDouble() * 0.84);
                    double cy = tl.Y + hg * (0.25 + fxRng.NextDouble() * 0.6);
                    byte g = (byte)(190 + fxRng.Next(0, 50));
                    var fill = new RadialGradientBrush();
                    fill.GradientStops.Add(new GradientStop(Color.FromArgb(0xA8, g, g, (byte)Math.Min(255, g + 8)), 0));
                    fill.GradientStops.Add(new GradientStop(Color.FromArgb(0x55, g, g, (byte)Math.Min(255, g + 8)), 0.55));
                    fill.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, g, g, g), 1));
                    var e = new Ellipse { Width = pw, Height = ph, Fill = fill, Opacity = 0, RenderTransformOrigin = new Point(0.5, 0.5) };
                    var sc = new ScaleTransform(1, 1);
                    var tr = new TranslateTransform();
                    var grp = new TransformGroup();
                    grp.Children.Add(sc);
                    grp.Children.Add(tr);
                    e.RenderTransform = grp;
                    FxAdd(puffs, e, cx - pw / 2, cy - ph / 2);

                    double peak = 0.2 + fxRng.NextDouble() * 0.2;
                    double rise = -(16 + fxRng.NextDouble() * 18), drift = (fxRng.NextDouble() - 0.5) * 34;
                    e.BeginAnimation(UIElement.OpacityProperty, Kf(ms, rev, (0, 0), (peak, 0.9), (1, 0)));
                    sc.BeginAnimation(ScaleTransform.ScaleXProperty, Kf(ms, rev, (0, 0.5), (1, 1.7)));
                    sc.BeginAnimation(ScaleTransform.ScaleYProperty, Kf(ms, rev, (0, 0.5), (1, 1.7)));
                    tr.BeginAnimation(TranslateTransform.YProperty, Kf(ms, rev, (0, 0), (1, rise)));
                    tr.BeginAnimation(TranslateTransform.XProperty, Kf(ms, rev, (0, 0), (1, drift)));
                }
            }
            if (rev) Puffs(); else h.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(Puffs));

            FxAfter(ms + 40, () =>
            {
                FxClear(puffs);
                if (!FxAlive(h, s)) return;
                if (rev) FxRemoveHeader(h); else FxReset(h);
            });
        }

        // =====================================================================
        //  Жидкость: капли стекают на место вкладки / вкладка «взрывается» брызгами
        // =====================================================================
        static readonly Brush WaterDrop = MakeWaterDrop();
        static Brush MakeWaterDrop()
        {
            var b = new RadialGradientBrush { GradientOrigin = new Point(0.35, 0.3), Center = new Point(0.5, 0.5) };
            b.GradientStops.Add(new GradientStop(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF), 0));
            b.GradientStops.Add(new GradientStop(Color.FromArgb(0xB8, 0x9A, 0xD4, 0xFF), 0.38));
            b.GradientStops.Add(new GradientStop(Color.FromArgb(0xA0, 0x2F, 0x86, 0xE0), 1));
            b.Freeze();
            return b;
        }

        static Brush MakeWaterFill()
        {
            var b = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            b.GradientStops.Add(new GradientStop(Color.FromArgb(0x88, 0x9A, 0xD4, 0xFF), 0));
            b.GradientStops.Add(new GradientStop(Color.FromArgb(0x70, 0x2F, 0x86, 0xE0), 1));
            b.Freeze();
            return b;
        }

        static Brush RingBrush(byte a)
        {
            var b = new SolidColorBrush(Color.FromArgb(a, 0xC8, 0xE6, 0xFF));
            b.Freeze();
            return b;
        }

        void LiquidIn(Border h)
        {
            int s = FxStampNext(h);
            const int total = 820;
            h.Opacity = 0;

            var fx = new List<UIElement>();
            void Go()
            {
                if (!FxAlive(h, s)) return;
                if (!LayoutRect(h, out var tl, out var br))
                {
                    h.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
                    FxAfter(260, () => { if (FxAlive(h, s)) FxReset(h); });
                    return;
                }
                double w = br.X - tl.X, hg = br.Y - tl.Y;
                var drop = TimeSpan.FromMilliseconds(300);
                var fall = new QuadraticEase { EasingMode = EasingMode.EaseIn };

                // капли
                int n = 7;
                for (int i = 0; i < n; i++)
                {
                    double x = tl.X + 8 + fxRng.NextDouble() * Math.Max(1, w - 16);
                    double dw = 6 + fxRng.NextDouble() * 4, dh = dw * 1.5;
                    double y0 = tl.Y - 30 - fxRng.NextDouble() * 26;
                    double y1 = tl.Y + hg * (0.25 + fxRng.NextDouble() * 0.5) - dh / 2;
                    var delay = TimeSpan.FromMilliseconds(fxRng.Next(0, 280));
                    var e = new Ellipse { Width = dw, Height = dh, Fill = WaterDrop, Opacity = 0, RenderTransformOrigin = new Point(0.5, 1) };
                    var sc = new ScaleTransform(1, 1);
                    e.RenderTransform = sc;
                    FxAdd(fx, e, x - dw / 2, y0);
                    e.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(y0, y1, drop) { BeginTime = delay, EasingFunction = fall });
                    // удар: капля расплющивается и пропадает
                    var hit = delay + drop;
                    sc.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, 2.2, TimeSpan.FromMilliseconds(120)) { BeginTime = hit });
                    sc.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, 0.15, TimeSpan.FromMilliseconds(120)) { BeginTime = hit });
                    var op = new DoubleAnimationUsingKeyFrames { Duration = hit + TimeSpan.FromMilliseconds(120) };
                    op.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                    op.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(delay)));
                    op.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(delay + TimeSpan.FromMilliseconds(70))));
                    op.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(hit)));
                    op.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(hit + TimeSpan.FromMilliseconds(120))));
                    e.BeginAnimation(UIElement.OpacityProperty, op);

                    // круги на воде
                    double rw = 30, rh = 12;
                    var ring = new Ellipse
                    {
                        Width = rw, Height = rh, Stroke = RingBrush(0xCC), StrokeThickness = 1.4, Opacity = 0,
                        RenderTransformOrigin = new Point(0.5, 0.5)
                    };
                    var rs = new ScaleTransform(0.2, 0.2);
                    ring.RenderTransform = rs;
                    FxAdd(fx, ring, x - rw / 2, y1 + dh - rh / 2);
                    var rd = TimeSpan.FromMilliseconds(360);
                    ring.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimationUsingKeyFrames
                    {
                        BeginTime = hit,
                        Duration = rd,
                        KeyFrames =
                        {
                            new LinearDoubleKeyFrame(0.9, KeyTime.FromPercent(0)),
                            new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1))
                        }
                    });
                    rs.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.2, 1.5, rd) { BeginTime = hit });
                    rs.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.2, 1.5, rd) { BeginTime = hit });
                }

                // вода «заполняет» вкладку, затем проступает сама вкладка
                var fill = new Rectangle
                {
                    Width = w, Height = hg, RadiusX = hg * 0.31, RadiusY = hg * 0.31, Fill = MakeWaterFill(),
                    Opacity = 0, RenderTransformOrigin = new Point(0.5, 1)
                };
                var fs = new ScaleTransform(1, 0.05);
                fill.RenderTransform = fs;
                FxAdd(fx, fill, tl.X, tl.Y);
                fs.BeginAnimation(ScaleTransform.ScaleYProperty, Kf(total, false, (0, 0.05), (0.2, 0.05), (0.7, 1), (1, 1)));
                fill.BeginAnimation(UIElement.OpacityProperty, Kf(total, false, (0, 0), (0.25, 0), (0.6, 0.85), (1, 0)));
                h.BeginAnimation(UIElement.OpacityProperty, Kf(total, false, (0, 0), (0.55, 0), (0.95, 1), (1, 1)));

                FxAfter(total + 60, () =>
                {
                    FxClear(fx);
                    if (FxAlive(h, s)) FxReset(h);
                });
            }
            h.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(Go));
        }

        void LiquidOut(Border h)
        {
            FxStampNext(h);
            if (!LayoutRect(h, out var tl, out var br))
            {
                FxRemoveHeader(h);
                return;
            }
            fxStamp.Remove(h);
            TabStrip.Children.Remove(h);   // вкладка исчезает мгновенно, вместо неё — брызги (как у Creator)

            double w = br.X - tl.X, hg = br.Y - tl.Y;
            double cx = (tl.X + br.X) / 2, cy = (tl.Y + br.Y) / 2;
            var fx = new List<UIElement>();
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

            // вспышка воды
            var flash = new Rectangle
            {
                Width = w, Height = hg, RadiusX = hg * 0.31, RadiusY = hg * 0.31, Fill = MakeWaterFill(),
                RenderTransformOrigin = new Point(0.5, 0.5)
            };
            var fs = new ScaleTransform(1, 1);
            flash.RenderTransform = fs;
            FxAdd(fx, flash, tl.X, tl.Y);
            var fd = TimeSpan.FromMilliseconds(300);
            fs.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, 1.3, fd) { EasingFunction = ease });
            fs.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, 1.9, fd) { EasingFunction = ease });
            flash.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0, fd));

            // ударная волна
            var ring = new Ellipse
            {
                Width = w, Height = Math.Max(hg * 1.6, 40), Stroke = RingBrush(0xE0), StrokeThickness = 2.4,
                RenderTransformOrigin = new Point(0.5, 0.5)
            };
            var rs = new ScaleTransform(0.35, 0.35);
            ring.RenderTransform = rs;
            FxAdd(fx, ring, cx - ring.Width / 2, cy - ring.Height / 2);
            var rd = TimeSpan.FromMilliseconds(420);
            rs.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.35, 1.9, rd) { EasingFunction = ease });
            rs.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.35, 1.9, rd) { EasingFunction = ease });
            ring.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0, rd));

            // брызги: капли разлетаются по дуге, большие — «плюхи» воды
            int maxMs = 0;
            for (int i = 0; i < 22; i++)
            {
                bool big = i < 5;
                double dw = big ? 12 + fxRng.NextDouble() * 10 : 4 + fxRng.NextDouble() * 6;
                double dh = big ? dw * 0.8 : dw * 1.25;
                double sx = tl.X + fxRng.NextDouble() * w - dw / 2, sy = tl.Y + fxRng.NextDouble() * hg - dh / 2;
                double ang = fxRng.NextDouble() * Math.PI * 2, dist = 36 + fxRng.NextDouble() * 80;
                double dx = Math.Cos(ang) * dist, dy = Math.Sin(ang) * dist * 0.8 - 14;
                int dur = 420 + fxRng.Next(0, 240);
                maxMs = Math.Max(maxMs, dur);

                var e = new Ellipse { Width = dw, Height = dh, Fill = WaterDrop, RenderTransformOrigin = new Point(0.5, 0.5) };
                var sc = new ScaleTransform(1, 1);
                var tr = new TranslateTransform();
                var g = new TransformGroup();
                g.Children.Add(sc);
                g.Children.Add(tr);
                e.RenderTransform = g;
                FxAdd(fx, e, sx, sy);
                var d = TimeSpan.FromMilliseconds(dur);
                tr.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, dx, d) { EasingFunction = ease });
                // по вертикали: вверх-в сторону, затем вниз (гравитация)
                var yk = new DoubleAnimationUsingKeyFrames { Duration = d };
                yk.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0)));
                yk.KeyFrames.Add(new EasingDoubleKeyFrame(dy, KeyTime.FromPercent(0.45), ease));
                yk.KeyFrames.Add(new EasingDoubleKeyFrame(dy + 38 + fxRng.NextDouble() * 24, KeyTime.FromPercent(1),
                    new QuadraticEase { EasingMode = EasingMode.EaseIn }));
                tr.BeginAnimation(TranslateTransform.YProperty, yk);
                sc.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, big ? 1.5 : 0.35, d));
                sc.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, big ? 0.3 : 0.35, d));
                e.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0, d) { BeginTime = TimeSpan.FromMilliseconds(dur * 0.35) });
            }

            FxAfter(Math.Max(maxMs, 420) + 100, () => FxClear(fx));
        }
    }
}
