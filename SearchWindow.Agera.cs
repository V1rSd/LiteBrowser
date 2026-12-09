using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace LiteBrowser
{
    /// <summary>
    /// Анимация подсказок «Agera» (по файлу PodskazkiAgera001.html).
    /// Появление: сверху падают голова, огниво и динамит, строки подсказок открываются вслед за головой.
    /// Исчезновение: голова наклоняется, огниво поджигает динамит, он мигает и взрывается —
    /// подсказки разлетаются квадратиками, летят буквы Agera001.
    /// Спрайты и частицы рисуются в отдельном прозрачном окне, через которое проходят клики,
    /// поэтому могут вылетать за границы окна поиска.
    /// </summary>
    sealed class AgeraSuggestFx
    {
        const double MX = 480, MY = 220, MB = 520;     // поля окна эффектов вокруг панели подсказок
        const double InEnd = 1100;                     // конец появления, мс
        const double OutStart = 2000, Boom = 3000, FxEnd = 4500;   // как в исходной анимации

        readonly Window owner;
        readonly FrameworkElement panel;
        static readonly Random rnd = new();

        Window? win;
        Canvas? cv;
        Image head = null!, flint = null!, tnt = null!;
        Rectangle blink = null!;
        RotateTransform headRot = new(), flintRot = new();
        readonly Stopwatch sw = new();
        double offset, W, H, u, hs, fl;
        bool ending, boomed, attached;
        Action? onBoom;

        sealed class P
        {
            public char K;             // s — искра, q — квадрат, c — буква, f — огонь
            public UIElement E = null!;
            public double A, V, Z, X, Y, Rot, Tm;
            public ScaleTransform? S;
            public RotateTransform? R;
        }
        readonly List<P> parts = new();

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] static extern int SetWindowLong(IntPtr h, int i, int v);

        public AgeraSuggestFx(Window owner, FrameworkElement panel)
        {
            this.owner = owner;
            this.panel = panel;
        }

        static double Cl(double v, double a = 0, double b = 1) => Math.Min(b, Math.Max(a, v));
        static double Eo(double k) => 1 - Math.Pow(1 - k, 3);

        // ------------------------------------------------------------------
        public void Begin(double rowH)
        {
            Cancel();
            ending = boomed = false;
            if (!Open(rowH)) return;
            offset = 0;
            sw.Restart();
            panel.Clip = new RectangleGeometry(new Rect(0, 0, W, 0));
            Attach();
            FrameIn(0);
        }

        /// <summary>Запускает исчезновение; boom вызывается в момент взрыва (там прячут панель).</summary>
        public void End(Action boom)
        {
            if (ending) return;
            if (win == null) { boom(); return; }
            ending = true;
            boomed = false;
            onBoom = boom;
            W = panel.ActualWidth; H = panel.ActualHeight;
            offset = OutStart;
            sw.Restart();
            panel.Clip = null;
            SetRest();
            Attach();
        }

        public void Cancel()
        {
            Detach();
            panel.Clip = null;
            if (win != null)
            {
                try { win.Close(); } catch { }
                win = null;
            }
            cv = null;
            parts.Clear();
            ending = false;
        }

        /// <summary>Панель подсказок изменила размер: сидящие под ней спрайты переезжают.</summary>
        public void Relayout()
        {
            if (win == null || ending) return;
            W = panel.ActualWidth; H = panel.ActualHeight;
            win.Width = W + 2 * MX;
            win.Height = MY + H + MB;
            if (!attached) SetRest();
        }

        // ------------------------------------------------------------------
        bool Open(double rowH)
        {
            try
            {
                if (!owner.IsVisible) return false;
                panel.UpdateLayout();
                W = panel.ActualWidth; H = panel.ActualHeight;
                if (W < 10 || H < 10) return false;
                u = Math.Max(0.6, rowH / 40.0);
                hs = 40 * u; fl = 20 * u;

                var src = PresentationSource.FromVisual(panel);
                if (src?.CompositionTarget == null) return false;
                Point d = src.CompositionTarget.TransformFromDevice.Transform(panel.PointToScreen(new Point(0, 0)));

                win = new Window
                {
                    WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
                    ShowInTaskbar = false, ShowActivated = false, ResizeMode = ResizeMode.NoResize, Focusable = false,
                    Owner = owner, Topmost = owner.Topmost,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = d.X - MX, Top = d.Y - MY, Width = W + 2 * MX, Height = MY + H + MB
                };
                cv = new Canvas { IsHitTestVisible = false };
                win.Content = cv;
                win.SourceInitialized += (_, _) =>
                {
                    // сквозное для кликов, без активации, не в списке окон: 0x20 | 0x80 | 0x08000000
                    var h = new WindowInteropHelper(win).Handle;
                    SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x20 | 0x80 | 0x08000000);
                };

                head = new Image { Source = MainWindow.AgeraImg("agera_sug_head.png"), Width = hs, Height = hs, RenderTransformOrigin = new Point(0.5, 1) };
                head.RenderTransform = headRot = new RotateTransform(0);
                flint = new Image { Source = MainWindow.AgeraImg("agera_sug_flint.png"), Width = fl, Height = fl, RenderTransformOrigin = new Point(0.5, 0.5) };
                RenderOptions.SetBitmapScalingMode(flint, BitmapScalingMode.NearestNeighbor);
                flint.RenderTransform = flintRot = new RotateTransform(0);
                tnt = new Image { Source = MainWindow.AgeraImg("agera_sug_tnt.png"), Width = fl, Height = fl };
                blink = new Rectangle { Width = fl, Height = fl, Fill = Brushes.White, Opacity = 0 };
                foreach (UIElement e in new UIElement[] { tnt, blink, flint, head }) cv.Children.Add(e);

                win.Show();
                return true;
            }
            catch
            {
                Cancel();
                return false;
            }
        }

        void Attach()
        {
            if (attached) return;
            attached = true;
            CompositionTarget.Rendering += OnRender;
        }

        void Detach()
        {
            if (!attached) return;
            attached = false;
            CompositionTarget.Rendering -= OnRender;
        }

        void Put(UIElement e, double x, double y)
        {
            Canvas.SetLeft(e, x + MX);
            Canvas.SetTop(e, y + MY);
        }

        double HeadX => W / 2 - hs / 2;
        double HeadY => H + 8 * u;

        void SetRest()
        {
            Put(head, HeadX, HeadY);
            Put(flint, HeadX - 24 * u, HeadY + 20 * u);
            Put(tnt, HeadX + 44 * u, HeadY + 20 * u);
            Put(blink, HeadX + 44 * u, HeadY + 20 * u);
            headRot.Angle = 0; flintRot.Angle = 0;
            blink.Opacity = 0;
        }

        void OnRender(object? s, EventArgs e)
        {
            if (win == null) { Detach(); return; }
            double T = offset + sw.Elapsed.TotalMilliseconds;
            if (!ending)
            {
                if (T >= InEnd)
                {
                    panel.Clip = null;
                    SetRest();
                    Detach();      // спрайты стоят под панелью до исчезновения
                    return;
                }
                FrameIn(T);
            }
            else FrameOut(T);
        }

        // ------------------------------------------------------------------
        //  Появление
        // ------------------------------------------------------------------
        double Fall(double T, double d, double y0, double y1)
        {
            double p = Cl((T - d) / 800);
            double y = y0 + (y1 - y0) * p * p;
            if (T - d > 800) y -= 8 * u * Math.Sin(Math.PI * Cl((T - d - 800) / 160));   // маленький подскок
            return y;
        }

        void FrameIn(double T)
        {
            double y0 = -(hs + 60 * u);
            double hy = Fall(T, 0, y0, HeadY);
            Put(head, HeadX, hy);
            Put(flint, HeadX - 24 * u, Fall(T, 30, y0, HeadY + 20 * u));
            double ty = Fall(T, 60, y0, HeadY + 20 * u);
            Put(tnt, HeadX + 44 * u, ty);
            Put(blink, HeadX + 44 * u, ty);
            // строки открываются вслед за головой
            double vis = Cl(hy + hs, 0, H);
            panel.Clip = vis >= H ? null : new RectangleGeometry(new Rect(0, 0, W, vis));
        }

        // ------------------------------------------------------------------
        //  Исчезновение
        // ------------------------------------------------------------------
        void FrameOut(double T)
        {
            if (T < Boom)
            {
                headRot.CenterX = hs / 2; headRot.CenterY = hs;
                headRot.Angle = 14 * Eo(Cl((T - OutStart) / 250));

                double fx = -24, fy = 20, fr = 0;
                if (T >= 2250)
                {
                    double hp = Cl((T - 2250) / 300);
                    fx = -24 + (36 + 24) * Eo(hp);
                    fy = 20 + (-4 - 20) * Eo(hp) - 46 * Math.Sin(Math.PI * hp);
                    fr = -30 * hp;
                    if (T >= 2550) fr = -30 - 60 * Math.Abs(Math.Sin(Cl((T - 2550) / 250) * Math.PI * 2));
                }
                flintRot.CenterX = fl / 2; flintRot.CenterY = fl / 2;
                flintRot.Angle = fr;
                Put(flint, HeadX + fx * u, HeadY + fy * u);

                // мигание динамита перед взрывом
                blink.Opacity = T >= 2750 && (int)((T - 2750) / 50) % 2 == 0 ? 0.75 : 0;

                // искры от огнива
                if (T >= 2580 && parts.Count == 0) SpawnSparks();
                UpdateParts(T);
                return;
            }

            if (!boomed)
            {
                boomed = true;
                head.Visibility = flint.Visibility = tnt.Visibility = blink.Visibility = Visibility.Collapsed;
                foreach (var q in parts) cv!.Children.Remove(q.E);
                parts.Clear();
                onBoom?.Invoke();       // панель подсказок исчезает
                SpawnExplosion();
            }
            UpdateParts(T);
            if (T >= Boom + 1500)
            {
                Cancel();
            }
        }

        void SpawnSparks()
        {
            for (int i = 0; i < 16; i++)
            {
                var r = new Rectangle { Width = 3 * u, Height = 3 * u, Fill = i % 2 == 0 ? Brushes.White : MainWindow.Solid("#ffd23f"), Opacity = 0 };
                cv!.Children.Add(r);
                parts.Add(new P
                {
                    K = 's', E = r, Tm = 2580 + i * 16,
                    A = -Math.PI / 2 + (rnd.NextDouble() - 0.2) * 2.4, V = 60 + rnd.NextDouble() * 110
                });
            }
        }

        void SpawnExplosion()
        {
            double cx = HeadX + 54 * u, cy = HeadY + 30 * u;   // центр динамита
            string[] cols = { "#ff9d00", "#ffd23f", "#e8461b", "#2f323b", "#888888", "#ffffff" };

            // вспышка по области подсказок
            var flash = new Rectangle { Width = W + 80, Height = H + 140 * u + 80, Fill = Brushes.White, Opacity = 0.4 };
            cv!.Children.Add(flash);
            Put(flash, -40, -40);
            parts.Add(new P { K = 'w', E = flash });

            // огненный шар
            double fr = 240 * u;
            var fire = new Ellipse { Width = fr, Height = fr, Fill = MainWindow.AgeraFire(), RenderTransformOrigin = new Point(0.5, 0.5) };
            var fs = new ScaleTransform(0.05, 0.05);
            fire.RenderTransform = fs;
            cv.Children.Add(fire);
            Put(fire, cx - fr / 2, cy - fr / 2);
            parts.Add(new P { K = 'f', E = fire, S = fs });

            // квадратики из динамита
            for (int i = 0; i < 44; i++)
            {
                double z = (4 + rnd.NextDouble() * 7) * u;
                AddSq(cx, cy, z, MainWindow.Solid(cols[i % 6]), 80 + rnd.NextDouble() * 300);
            }
            // квадратики — обломки подсказок
            for (int i = 0; i < 30; i++)
            {
                double z = (5 + rnd.NextDouble() * 9) * u;
                AddSq(10 + rnd.NextDouble() * Math.Max(1, W - 20), rnd.NextDouble() * H, z,
                      MainWindow.Solid(i % 2 == 0 ? "#555555" : "#3a3a3a"), 40 + rnd.NextDouble() * 180);
            }
            // буквы Agera001
            string word = "Agera001";
            Brush fg = MainWindow.Solid("#5aa0ff"), sh = MainWindow.Solid("#1b3a6b");
            for (int i = 0; i < word.Length; i++)
            {
                var g = MainWindow.AgeraGlyph(word[i], 1.8 * u, fg, sh);
                var rt = new RotateTransform(0);
                g.RenderTransform = rt;
                cv.Children.Add(g);
                parts.Add(new P
                {
                    K = 'c', E = g, R = rt, X = cx, Y = cy, Z = g.Width,
                    A = -Math.PI * (0.12 + 0.76 * (i + rnd.NextDouble() * 0.6) / word.Length),
                    V = 150 + rnd.NextDouble() * 230, Rot = (rnd.NextDouble() - 0.5) * 540
                });
                Canvas.SetTop(g, 0);
            }
        }

        void AddSq(double x, double y, double z, Brush b, double v)
        {
            var r = new Rectangle { Width = z, Height = z, Fill = b, RenderTransformOrigin = new Point(0.5, 0.5) };
            var sc = new ScaleTransform(1, 1);
            r.RenderTransform = sc;
            cv!.Children.Add(r);
            parts.Add(new P { K = 'q', E = r, S = sc, X = x, Y = y, Z = z, A = rnd.NextDouble() * Math.PI * 2, V = v });
        }

        void UpdateParts(double T)
        {
            double d, k = u;
            foreach (var p in parts)
            {
                var e = p.E;
                switch (p.K)
                {
                    case 's':   // искры (от верхней части динамита)
                        d = (T - p.Tm) / 1000;
                        if (d < 0 || d > 0.25) { e.Opacity = 0; break; }
                        Put(e, HeadX + (51 + Math.Cos(p.A) * p.V * d) * k, HeadY + (20 + Math.Sin(p.A) * p.V * d + 200 * d * d) * k);
                        e.Opacity = 1 - d / 0.25;
                        break;

                    case 'w':   // вспышка
                        e.Opacity = Math.Max(0, 0.4 * (1 - (T - Boom) / 220));
                        break;

                    case 'f':   // огонь
                    {
                        double t2 = T - Boom;
                        if (t2 < 0 || t2 > 450) { e.Opacity = 0; break; }
                        double sc = 0.05 + 0.95 * Eo(Cl(t2 / 260));
                        p.S!.ScaleX = p.S.ScaleY = sc;
                        e.Opacity = 1 - t2 / 450;
                        break;
                    }

                    case 'q':   // квадратики
                        d = (T - Boom) / 1000;
                        if (d < 0 || d > 0.9) { e.Opacity = 0; break; }
                        Put(e, p.X + Math.Cos(p.A) * p.V * d * k - p.Z / 2, p.Y + Math.Sin(p.A) * p.V * d * k + 260 * d * d * k - p.Z / 2);
                        e.Opacity = 1 - d / 0.9;
                        p.S!.ScaleX = p.S.ScaleY = 1 - 0.4 * d / 0.9;
                        break;

                    case 'c':   // буквы
                    {
                        d = (T - Boom) / 1000;
                        if (d < 0 || d > 1.4) { e.Opacity = 0; break; }
                        var g = (Canvas)e;
                        Put(e, p.X + Math.Cos(p.A) * p.V * d * k - g.Width / 2, p.Y + Math.Sin(p.A) * p.V * d * k + 260 * d * d * k - g.Height / 2);
                        e.Opacity = d < 1 ? 1 : 1 - (d - 1) / 0.4;
                        p.R!.Angle = p.Rot * d;
                        break;
                    }
                }
            }
        }
    }
}
