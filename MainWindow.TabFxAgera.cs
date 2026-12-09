using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace LiteBrowser
{
    // Анимация вкладок «Agera001»:
    //  появление — вкладка открывается, вспыхивает, проступает надпись Agera001 и выскакивает голова;
    //  закрытие — на вкладку падает динамит, вместе с головой мигает и взрывается: квадратики и буквы разлетаются.
    public partial class MainWindow
    {
        static BitmapImage? agHead, agHead2, agTnt;

        internal static BitmapImage AgeraImg(string name)
        {
            var bi = new BitmapImage(new Uri("pack://application:,,,/Assets/" + name, UriKind.Absolute));
            bi.Freeze();
            return bi;
        }

        internal static readonly Dictionary<char, string[]> AgeraFont = new()
        {
            ['A'] = new[] { "01110", "10001", "10001", "11111", "10001", "10001", "10001" },
            ['g'] = new[] { "00000", "01111", "10001", "10001", "10001", "01111", "00001", "01110" },
            ['e'] = new[] { "00000", "00000", "01110", "10001", "11111", "10000", "01110" },
            ['r'] = new[] { "00000", "00000", "10110", "11001", "10000", "10000", "10000" },
            ['a'] = new[] { "00000", "00000", "01110", "00001", "01111", "10001", "01111" },
            ['0'] = new[] { "01110", "10001", "10011", "10101", "11001", "10001", "01110" },
            ['1'] = new[] { "00100", "01100", "00100", "00100", "00100", "00100", "01110" },
        };

        internal static Brush Solid(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }

        // Пиксельная буква 5×8 клеток размером s: тень + основной цвет
        internal static Canvas AgeraGlyph(char q, double s, Brush fg, Brush sh)
        {
            var cv = new Canvas { Width = 5 * s + s, Height = 8 * s + s, RenderTransformOrigin = new Point(0.5, 0.5) };
            if (!AgeraFont.TryGetValue(q, out var rows)) return cv;
            foreach (var (off, br) in new[] { (s * 0.6, sh), (0.0, fg) })
            {
                var gg = new GeometryGroup();
                for (int j = 0; j < rows.Length; j++)
                    for (int i = 0; i < rows[j].Length; i++)
                        if (rows[j][i] == '1') gg.Children.Add(new RectangleGeometry(new Rect(i * s + off, j * s + off, s + 0.4, s + 0.4)));
                cv.Children.Add(new Path { Data = gg, Fill = br, IsHitTestVisible = false });
            }
            return cv;
        }

        // Слово «Agera001» с разрядкой, как в исходной анимации (шаг буквы 10 клеток)
        static Canvas AgeraWord(double s)
        {
            var cv = new Canvas { Width = 76 * s, Height = 9 * s, RenderTransformOrigin = new Point(0.5, 0.5) };
            var fg = Solid("#3fb6ff"); var sh = Solid("#1b4a8a");
            int i = 0;
            foreach (char q in "Agera001")
            {
                var g = AgeraGlyph(q, s, fg, sh);
                Canvas.SetLeft(g, i * 10 * s);
                cv.Children.Add(g);
                i++;
            }
            return cv;
        }

        static Brush AgeraGlow(byte a)
        {
            var b = new RadialGradientBrush();
            b.GradientStops.Add(new GradientStop(Color.FromArgb(a, 255, 255, 255), 0));
            b.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(a / 2), 255, 255, 255), 0.6));
            b.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 1));
            b.Freeze();
            return b;
        }

        internal static Brush AgeraFire()
        {
            var b = new RadialGradientBrush();
            b.GradientStops.Add(new GradientStop(Color.FromRgb(0xFF, 0xF6, 0xA0), 0));
            b.GradientStops.Add(new GradientStop(Color.FromRgb(0xFF, 0x9D, 0x00), 0.5));
            b.GradientStops.Add(new GradientStop(Color.FromArgb(0, 200, 40, 0), 1));
            b.Freeze();
            return b;
        }

        // Движение с гравитацией: x = vx*d, y = vy*d + g*d², d — «время исходной анимации» в секундах
        static void AgeraFly(TranslateTransform tr, double vx, double vy, double g, double dMax, int ms)
        {
            var d = TimeSpan.FromMilliseconds(ms);
            tr.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, vx * dMax, d));
            var yk = new DoubleAnimationUsingKeyFrames { Duration = d };
            const int n = 8;
            for (int i = 0; i <= n; i++)
            {
                double k = (double)i / n, t = k * dMax;
                yk.KeyFrames.Add(new LinearDoubleKeyFrame(vy * t + g * t * t, KeyTime.FromPercent(k)));
            }
            tr.BeginAnimation(TranslateTransform.YProperty, yk);
        }

        static DoubleAnimationUsingKeyFrames Lin(int ms, params (double t, double v)[] pts)
        {
            var a = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(ms) };
            foreach (var (t, v) in pts) a.KeyFrames.Add(new LinearDoubleKeyFrame(v, KeyTime.FromPercent(Math.Clamp(t, 0, 1))));
            return a;
        }

        // ---------------------------------------------------------------------
        //  Появление
        // ---------------------------------------------------------------------
        void AgeraIn(Border h)
        {
            int s = FxStampNext(h);
            const int total = 1100;
            h.Opacity = 0;

            void Go()
            {
                if (!FxAlive(h, s)) return;
                if (!LayoutRect(h, out var tl, out var br))
                {
                    h.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
                    FxAfter(260, () => { if (FxAlive(h, s)) FxReset(h); });
                    return;
                }
                agHead ??= AgeraImg("agera_head.png");
                double w = br.X - tl.X, hg = br.Y - tl.Y;
                double cx = (tl.X + br.X) / 2, cy = (tl.Y + br.Y) / 2;
                var fx = new List<UIElement>();

                // вкладка «открывается» слева направо
                var clip = new RectangleGeometry(new Rect(0, 0, 0.01, hg + 4));
                h.Clip = clip;
                h.Opacity = 1;
                clip.BeginAnimation(RectangleGeometry.RectProperty,
                    new RectAnimation(new Rect(0, 0, 0.01, hg + 4), new Rect(-4, -4, w + 8, hg + 8), TimeSpan.FromMilliseconds(220))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

                // белая вспышка с сиянием
                var flash = new Rectangle
                {
                    Width = w, Height = hg, RadiusX = hg * 0.31, RadiusY = hg * 0.31, Fill = Brushes.White, Opacity = 0,
                    Effect = new DropShadowEffect { Color = Colors.White, BlurRadius = 30, ShadowDepth = 0, Opacity = 0.9 }
                };
                FxAdd(fx, flash, tl.X, tl.Y);
                flash.BeginAnimation(UIElement.OpacityProperty, Lin(total, (0, 0), (0.06, 0), (0.12, 1), (0.60, 1), (1, 0)));

                // надпись Agera001
                double u = Math.Min(w * 0.82 / 76, hg * 0.5 / 9);
                var word = AgeraWord(u);
                var ws = new ScaleTransform(1, 1);
                word.RenderTransform = ws;
                word.Opacity = 0;
                FxAdd(fx, word, cx - word.Width / 2, cy - word.Height / 2);
                word.BeginAnimation(UIElement.OpacityProperty, Lin(total, (0, 0), (0.1, 0), (0.15, 1), (0.60, 1), (1, 0)));
                var wk = Lin(total, (0, 1), (0.1, 1), (0.40, 0.55), (0.75, 1), (1, 1));
                ws.BeginAnimation(ScaleTransform.ScaleXProperty, wk);
                ws.BeginAnimation(ScaleTransform.ScaleYProperty, wk.Clone());

                // голова выскакивает и уходит
                double hs = hg * 1.25;
                var head = new Image { Source = agHead, Width = hs, Height = hs, RenderTransformOrigin = new Point(0.5, 0.5) };
                var hsc = new ScaleTransform(0, 0);
                head.RenderTransform = hsc;
                FxAdd(fx, head, cx - hs / 2, cy - hs / 2);
                var hk = Lin(total, (0, 0), (0.10, 0), (0.22, 0.62), (0.45, 1.0), (0.78, 0.0), (1, 0));
                hsc.BeginAnimation(ScaleTransform.ScaleXProperty, hk);
                hsc.BeginAnimation(ScaleTransform.ScaleYProperty, hk.Clone());

                FxAfter(total + 60, () =>
                {
                    FxClear(fx);
                    if (FxAlive(h, s)) FxReset(h);
                });
            }
            h.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(Go));
        }

        // ---------------------------------------------------------------------
        //  Закрытие: падает динамит и взрывается
        // ---------------------------------------------------------------------
        void AgeraOut(Border h)
        {
            int s = FxStampNext(h);
            if (!LayoutRect(h, out var tl, out var br))
            {
                FxRemoveHeader(h);
                return;
            }
            agHead2 ??= AgeraImg("agera_head2.png");
            agTnt ??= AgeraImg("agera_tnt.png");

            double w = br.X - tl.X, hg = br.Y - tl.Y;
            double cx = (tl.X + br.X) / 2, cy = (tl.Y + br.Y) / 2;
            double k = Math.Max(0.6, hg / 56.0);
            const int pre = 560;
            var fx = new List<UIElement>();

            h.IsHitTestVisible = false;

            // сияние и голова, выезжающая снизу
            double gs = hg * 1.1;
            var glow = new Ellipse { Width = gs * 2.4, Height = gs * 2.4, Fill = AgeraGlow(0xF2), Opacity = 0 };
            FxAdd(fx, glow, cx - gs * 1.2, cy - gs * 1.2);
            glow.BeginAnimation(UIElement.OpacityProperty, Lin(pre, (0, 0), (0.35, 1), (1, 1)));

            var head = new Image { Source = agHead2, Width = gs, Height = gs, Opacity = 0 };
            FxAdd(fx, head, cx - gs / 2, cy + hg);
            head.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(cy + hg, cy - gs / 2, TimeSpan.FromMilliseconds(380))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            head.BeginAnimation(UIElement.OpacityProperty, Lin(pre, (0, 0), (0.1, 1), (1, 1)));

            // динамит падает сверху
            double ts = hg * 1.15;
            var tnt = new Image { Source = agTnt, Width = ts, Height = ts, RenderTransformOrigin = new Point(0.5, 0.5) };
            RenderOptions.SetBitmapScalingMode(tnt, BitmapScalingMode.NearestNeighbor);
            var rot = new RotateTransform(0);
            tnt.RenderTransform = rot;
            FxAdd(fx, tnt, cx - ts / 2, tl.Y - hg * 1.6);
            tnt.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(tl.Y - hg * 1.6, cy - ts / 2, TimeSpan.FromMilliseconds(pre))
            { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } });
            rot.BeginAnimation(RotateTransform.AngleProperty, Lin(pre, (0, 0), (0.25, 6), (0.5, -5), (0.75, 3), (1, 0)));

            // мигание перед взрывом
            var blink = new Rectangle { Width = ts, Height = ts, Fill = Brushes.White, Opacity = 0 };
            FxAdd(fx, blink, cx - ts / 2, cy - ts / 2);
            var bk = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(pre) };
            double[] bt = { 0, 0.80, 0.84, 0.88, 0.92, 0.96, 1 };
            double[] bv = { 0, 0, 0.8, 0, 0.8, 0, 0.8 };
            for (int i = 0; i < bt.Length; i++) bk.KeyFrames.Add(new DiscreteDoubleKeyFrame(bv[i], KeyTime.FromPercent(bt[i])));
            blink.BeginAnimation(UIElement.OpacityProperty, bk);

            FxAfter(pre, () =>
            {
                // взрыв: вкладка и динамит исчезают, летят квадратики и буквы
                fxStamp.Remove(h);
                TabStrip.Children.Remove(h);
                LayoutTabs();
                FxClear(fx);
                AgeraBoom(cx, cy, w, hg, k);
            });
        }

        void AgeraBoom(double cx, double cy, double w, double hg, double k)
        {
            var fx = new List<UIElement>();
            var rnd = fxRng;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

            // вспышка по всему окну
            var scr = new Rectangle { Width = Math.Max(1, RootGrid.ActualWidth), Height = Math.Max(1, RootGrid.ActualHeight), Fill = Brushes.White, Opacity = 0.4 };
            FxAdd(fx, scr, 0, 0);
            scr.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.4, 0, TimeSpan.FromMilliseconds(220)));

            // огненный шар
            double r = Math.Max(w * 0.5, hg * 1.8);
            var fire = new Ellipse { Width = r * 2, Height = r * 2, Fill = AgeraFire(), RenderTransformOrigin = new Point(0.5, 0.5) };
            var fs = new ScaleTransform(0.05, 0.05);
            fire.RenderTransform = fs;
            FxAdd(fx, fire, cx - r, cy - r);
            var fd = TimeSpan.FromMilliseconds(260);
            fs.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.05, 1, fd) { EasingFunction = ease });
            fs.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.05, 1, fd) { EasingFunction = ease });
            fire.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(450)));

            // квадратики
            string[] cols = { "#ff9d00", "#ffd23f", "#e8461b", "#2f323b", "#888888", "#ffffff" };
            const int sqMs = 620;
            for (int i = 0; i < 46; i++)
            {
                double ang = rnd.NextDouble() * Math.PI * 2, v = (80 + rnd.NextDouble() * 320) * k * 0.85;
                double z = (4 + rnd.NextDouble() * 7) * k;
                var rc = new Rectangle { Width = z, Height = z, Fill = Solid(cols[i % cols.Length]), RenderTransformOrigin = new Point(0.5, 0.5) };
                var sc = new ScaleTransform(1, 1); var tr = new TranslateTransform();
                var g = new TransformGroup(); g.Children.Add(sc); g.Children.Add(tr);
                rc.RenderTransform = g;
                FxAdd(fx, rc, cx - z / 2, cy - z / 2);
                AgeraFly(tr, Math.Cos(ang) * v, Math.Sin(ang) * v, 260 * k, 0.9, sqMs);
                sc.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, 0.6, TimeSpan.FromMilliseconds(sqMs)));
                sc.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, 0.6, TimeSpan.FromMilliseconds(sqMs)));
                rc.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(sqMs)));
            }

            // буквы A g e r a 0 0 1
            var chars = "Agera001".OrderBy(_ => rnd.NextDouble()).ToArray();
            double b0 = rnd.NextDouble() * Math.PI * 2;
            const int glMs = 1000;
            var wh = Solid("#ffffff"); var sh = Solid("#3b3b3b");
            for (int i = 0; i < chars.Length; i++)
            {
                double ang = b0 + (double)i / chars.Length * Math.PI * 2 + (rnd.NextDouble() - 0.5) * 0.5;
                double v = (110 + rnd.NextDouble() * 120) * 1.6 * k * 0.85, rs = (rnd.NextDouble() - 0.5) * 8;
                double gz = 4 * k;
                var gl = AgeraGlyph(chars[i], gz, wh, sh);
                var rt = new RotateTransform(0); var tr = new TranslateTransform();
                var g = new TransformGroup(); g.Children.Add(rt); g.Children.Add(tr);
                gl.RenderTransform = g;
                FxAdd(fx, gl, cx - gl.Width / 2, cy - gl.Height / 2);
                AgeraFly(tr, Math.Cos(ang) * v, Math.Sin(ang) * v, 200 * k, 1.5, glMs);
                rt.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, rs * 1.5 * 57.3, TimeSpan.FromMilliseconds(glMs)));
                gl.BeginAnimation(UIElement.OpacityProperty, Lin(glMs, (0, 1), (0.6, 1), (1, 0)));
            }

            FxAfter(glMs + 100, () => FxClear(fx));
        }
    }
}
