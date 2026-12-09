using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace LiteBrowser
{
    /// <summary>
    /// Анимация панелей «Agera» (по файлу PanelAgera001.html).
    /// Открытие: слева влетает голова с элитрами и фейерверком, за ней приезжает панель и садится в центр;
    /// голова и фейерверк остаются сидеть над панелью.
    /// Закрытие: голова и фейерверк летят к правому краю, панель уезжает вправо, они сталкиваются и взрываются буквами Agera001.
    /// Все времена и траектории взяты из исходной анимации (сцена 520×330, панель 200×226 в точке 160,84).
    /// </summary>
    sealed class AgeraPanelFx
    {
        // ключевые точки траекторий: [время мс, x, y] в координатах сцены
        static readonly double[][] HA = { new[] { 0.0, -60, 150 }, new[] { 150.0, 50, 128 }, new[] { 310.0, 190, 95 }, new[] { 450.0, 350, 50 }, new[] { 550.0, 305, 55 }, new[] { 650.0, 260, 64 }, new[] { 750.0, 260, 64 } };
        static readonly double[][] HC = { new[] { 0.0, 260, 64 }, new[] { 100.0, 300, 45 }, new[] { 275.0, 390, 70 }, new[] { 450.0, 470, 110 }, new[] { 525.0, 470, 110 } };
        static readonly double[][] FC = { new[] { 0.0, 306, 64 }, new[] { 90.0, 325, 20 }, new[] { 190.0, 345, -25 }, new[] { 280.0, 395, 10 }, new[] { 370.0, 450, 70 }, new[] { 450.0, 470, 110 }, new[] { 525.0, 470, 110 } };
        const double THold = 750, TCl = 1150, TBoom = 1600, TEnd = TBoom + 450, TOutStart = TCl - 100;
        const double PX = 160, PW = 200, PH = 226, PY = 84;

        // Анимация быстрее исходной в 1,5 раза (и открытие, и закрытие)
        public const double Speed = 1.5;
        // Сколько реально длится закрытие, мс (используется для отложенного скрытия слоя панелей)
        public const double OutMs = (TEnd - TOutStart) / Speed;

        readonly Canvas cv;
        FrameworkElement? panel;
        TranslateTransform? ptr;
        readonly Stopwatch sw = new();
        static readonly Random rnd = new();

        Image head = null!, ely = null!, fw = null!;
        RotateTransform headRot = new(), fwRot = new(), elyRot = new();
        ScaleTransform elyScale = new();
        TranslateTransform elyShift = new();

        int mode;                 // 0 — нет, 1 — открытие, 2 — закрытие
        bool attached, boomed;
        double offset, last, maxHX, ang, fang;
        double cx, pTop, fx = 1, fy = 1, uk = 1;   // отображение сцены на реальную панель
        double fxo = 1, exitPx;                    // закрытие: масштаб по X вправо от панели и путь панели за край окна

        sealed class Tr { public Rectangle E = null!; public double X, Y, VX, VY, Age, Life, Z; }
        readonly List<Tr> trail = new();
        Rectangle? flash;
        Ellipse? fire;
        ScaleTransform? fireS;
        readonly List<(Rectangle e, double a, double v, double z)> sq = new();
        readonly List<(Canvas e, RotateTransform rt, double a, double v, double rs)> gl = new();

        public AgeraPanelFx(Canvas cv) { this.cv = cv; }

        public bool Active => mode != 0;

        // ------------------------------------------------------------------
        static double Cl(double v, double a = 0, double b = 1) => Math.Min(b, Math.Max(a, v));
        static double Eo(double k) => 1 - Math.Pow(1 - k, 3);
        static double Eio(double k) => k < 0.5 ? 4 * k * k * k : 1 - Math.Pow(-2 * k + 2, 3) / 2;

        // сплайн Катмулла–Рома через ключевые точки (как path() в исходнике)
        static (double x, double y) Spline(double[][] P, double T)
        {
            T = Cl(T, P[0][0], P[P.Length - 1][0]);
            int i = 0;
            while (i < P.Length - 2 && T > P[i + 1][0]) i++;
            var a = i > 0 ? P[i - 1] : P[i];
            var b = P[i];
            var d = P[i + 1];
            var e = i + 2 < P.Length ? P[i + 2] : P[i + 1];
            double u = (T - b[0]) / (d[0] - b[0]), u2 = u * u, u3 = u2 * u;
            double F(int n) => 0.5 * ((2 * b[n]) + (-a[n] + d[n]) * u + (2 * a[n] - 5 * b[n] + 4 * d[n] - e[n]) * u2 + (-a[n] + 3 * b[n] - 3 * d[n] + e[n]) * u3);
            return (F(1), F(2));
        }

        static (double x, double y) HeadPos(double T) =>
            T < THold ? Spline(HA, T) : T < TCl ? (260, 64) : Spline(HC, Math.Min(T - TCl, 525));

        static (double x, double y)? RocketPos(double T)
        {
            if (T < 650) { var h = HeadPos(T); return (h.x + 46, h.y + 48 - 48 * Cl(T / 625)); }
            if (T < TCl) return (306, 64);
            if (T < TBoom) return Spline(FC, T - TCl);
            return null;
        }

        static (double vx, double vy) Vel(Func<double, (double x, double y)?> f, double T)
        {
            var a = f(T); var b = f(Math.Max(0, T - 16));
            return a.HasValue && b.HasValue ? ((a.Value.x - b.Value.x) / 0.016, (a.Value.y - b.Value.y) / 0.016) : (0, 0);
        }

        static double Turn(double cur, double vx, double vy, double dt)
        {
            double sp = Math.Sqrt(vx * vx + vy * vy);
            double t = sp < 40 ? 0 : Math.Atan2(vx, -vy) * 57.2958;
            double d = ((t - cur + 540) % 360) - 180;
            return cur + d * Math.Min(1, dt * 20);
        }

        // сцена -> реальные координаты слоя
        // при закрытии всё, что правее панели, растягивается так, чтобы точка взрыва (x = 470) была у правого края окна
        double X(double x) => cx + (x - 260) * (mode == 2 && x > 260 ? fxo : fx);
        double Y(double y) => pTop + (y - PY) * fy;

        // ------------------------------------------------------------------
        public void In(FrameworkElement p)
        {
            Cancel();
            if (!Setup(p)) return;
            mode = 1; boomed = false;
            offset = 0; last = 0; maxHX = -60; ang = fang = 0;
            sw.Restart();
            Attach();
            Frame(0, 0.016);
        }

        public void Out()
        {
            if (panel == null || mode == 0) return;
            if (mode == 2) return;
            Measure();                       // положение панели могло измениться
            mode = 2; boomed = false;
            offset = TOutStart; last = 0;
            maxHX = 999;
            sw.Restart();
            Attach();
        }

        public void Cancel()
        {
            Detach();
            if (panel != null)
            {
                panel.SizeChanged -= OnPanelSize;
                if (ptr != null) ptr.X = 0;
            }
            cv.Children.Clear();
            trail.Clear(); sq.Clear(); gl.Clear();
            flash = null; fire = null;
            panel = null; ptr = null;
            mode = 0;
        }

        bool Setup(FrameworkElement p)
        {
            try
            {
                panel = p;
                ptr = p.RenderTransform as TranslateTransform ?? new TranslateTransform();
                p.RenderTransform = ptr;
                p.RenderTransformOrigin = new Point(0, 0);
                ptr.X = 0;
                Measure();
                if (panel.ActualWidth < 10) { panel = null; return false; }

                head = new Image { Source = MainWindow.AgeraImg("agera_panel_head.png") };
                ely = new Image { Source = MainWindow.AgeraImg("agera_panel_ely.png") };
                fw = new Image { Source = MainWindow.AgeraImg("agera_panel_fw.png") };
                RenderOptions.SetBitmapScalingMode(ely, BitmapScalingMode.NearestNeighbor);
                RenderOptions.SetBitmapScalingMode(fw, BitmapScalingMode.NearestNeighbor);
                head.Width = head.Height = 44 * uk;
                ely.Width = ely.Height = 56 * uk;
                fw.Width = fw.Height = 40 * uk;
                head.RenderTransformOrigin = fw.RenderTransformOrigin = new Point(0.5, 0.5);
                head.RenderTransform = headRot = new RotateTransform(0);
                fw.RenderTransform = fwRot = new RotateTransform(0);
                var g = new TransformGroup();
                g.Children.Add(elyScale = new ScaleTransform(1, 1, 28 * uk, 28 * uk));
                g.Children.Add(elyShift = new TranslateTransform(0, 22 * uk));
                g.Children.Add(elyRot = new RotateTransform(0, 28 * uk, 28 * uk));
                ely.RenderTransform = g;
                ely.Opacity = 0;
                cv.Children.Add(ely);
                cv.Children.Add(head);
                cv.Children.Add(fw);
                panel.SizeChanged += OnPanelSize;
                return true;
            }
            catch { Cancel(); return false; }
        }

        // положение и размеры панели -> масштаб отображения сцены
        void Measure()
        {
            if (panel == null || ptr == null) return;
            double save = ptr.X;
            ptr.X = 0;
            cv.UpdateLayout();
            var tl = panel.TranslatePoint(new Point(0, 0), cv);
            ptr.X = save;
            double wp = panel.ActualWidth, hp = panel.ActualHeight;
            cx = tl.X + wp / 2;
            pTop = tl.Y;
            double ow = Math.Max(300, cv.ActualWidth);
            fx = Math.Max(0.8, Math.Min(wp / PW, (ow / 2 - 40) / 210));
            fy = Math.Max(0.8, hp / PH);
            uk = Math.Clamp(Math.Min(fx, fy) * 0.6, 0.9, 1.5);

            double full = Math.Max(cv.ActualWidth, cx + wp / 2);
            // взрыв — у правого края окна (в исходной сцене он в 50 единицах от края)
            fxo = Math.Max(fx, (full - 50 * uk - cx) / 210);
            // панель целиком уезжает за правый край окна (там и пропадает)
            exitPx = Math.Max(0, full - (cx - wp / 2)) + 40;
        }

        void OnPanelSize(object? s, SizeChangedEventArgs e)
        {
            // панель изменила размер, пока всё стоит на месте: голова и фейерверк переезжают
            if (mode == 1 && !attached) { Measure(); SetRest(); }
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

        void Place(UIElement e, double x, double y, double size)
        {
            Canvas.SetLeft(e, x - size / 2);
            Canvas.SetTop(e, y - size / 2);
        }

        // состояние «панель открыта»: голова и фейерверк сидят над панелью
        void SetRest()
        {
            if (panel == null || ptr == null) return;
            ptr.X = 0;
            double hy = Math.Max(Y(64), 14);
            Place(head, X(260), hy, 44 * uk); headRot.Angle = 0;
            Place(fw, X(306), hy, 40 * uk); fwRot.Angle = 0;
            ely.Opacity = 0;
            Canvas.SetLeft(ely, X(260) - 28 * uk); Canvas.SetTop(ely, hy - 28 * uk);
        }

        void OnRender(object? s, EventArgs e)
        {
            if (panel == null) { Detach(); return; }
            double el = sw.Elapsed.TotalMilliseconds;
            double dt = Math.Min(0.05, Math.Max(0.001, (el - last) / 1000)) * Speed;   // время сцены идёт в 1,5 раза быстрее
            last = el;
            double T = offset + el * Speed;

            if (mode == 1 && T >= THold)
            {
                // панель села: дальше всё стоит на месте до закрытия
                Measure(); SetRest();
                Detach();
                return;
            }
            if (mode == 2 && T >= TEnd) { cv.Children.Clear(); Detach(); mode = 0; return; }
            Frame(T, dt);
        }

        // ------------------------------------------------------------------
        void Frame(double T, double dt)
        {
            if (panel == null || ptr == null) return;
            bool live = T < TBoom;
            var h = HeadPos(T);

            // панель: тянется за головой, затем уезжает вправо
            double PL = PX;
            bool leaving = T >= TCl;
            if (T < THold)
            {
                maxHX = Math.Max(maxHX, h.x);
                double b = Math.Min(PX, maxHX - 215);
                PL = b + (PX - b) * Eio(Cl((T - 450) / 300));
            }
            else if (T < TCl) PL = PX;
            // закрытие: панель уезжает вправо за пределы окна (за браузер) и там пропадает
            ptr.X = leaving ? exitPx * Eio(Cl((T - TCl - 50) / 400)) : (PL - PX) * fx;

            // след фейерверка
            var f = RocketPos(T);
            var fv = Vel(RocketPos, T);
            if (f.HasValue && f.Value.y > -45 && live && Math.Sqrt(fv.vx * fv.vx + fv.vy * fv.vy) > 25)
            {
                string[] gc = { "#9a9a9a", "#777777", "#bdbdbd" };
                int n = (int)Math.Round(dt * 110);
                for (int i = 0; i < n; i++)
                {
                    var r = new Rectangle { Fill = MainWindow.Solid(gc[i % 3]) };
                    double z = 2.5 + rnd.NextDouble() * 3.5;
                    r.Width = r.Height = z * uk;
                    cv.Children.Insert(0, r);
                    trail.Add(new Tr
                    {
                        E = r, X = f.Value.x + (rnd.NextDouble() - 0.5) * 5, Y = f.Value.y + 14,
                        VX = (rnd.NextDouble() - 0.5) * 30, VY = 15 + rnd.NextDouble() * 50,
                        Life = 0.45 + rnd.NextDouble() * 0.4, Z = z
                    });
                }
            }
            for (int i = trail.Count - 1; i >= 0; i--)
            {
                var p = trail[i];
                p.Age += dt; p.X += p.VX * dt; p.Y += p.VY * dt;
                if (p.Age >= p.Life) { cv.Children.Remove(p.E); trail.RemoveAt(i); continue; }
                p.E.Opacity = 1 - p.Age / p.Life;
                Canvas.SetLeft(p.E, X(p.X) - p.Z * uk / 2);
                Canvas.SetTop(p.E, Y(p.Y) - p.Z * uk / 2);
            }

            if (live)
            {
                var hv = Vel(t => HeadPos(t), T);
                double sp = Math.Sqrt(hv.vx * hv.vx + hv.vy * hv.vy);
                double ax = mode == 2 && hv.vx > 0 ? fxo / fx : 1;   // поворот головы по реальной траектории
                ang = Turn(ang, hv.vx * ax, hv.vy, dt);
                double hx = X(h.x), hy = Y(h.y);

                // элитры позади головы
                double ea = Cl((sp - 30) / 120);
                ely.Opacity = ea > 0.02 ? ea : 0;
                elyScale.ScaleX = 0.7 + 0.3 * Math.Sin(T / 70);
                elyRot.Angle = ang;
                Canvas.SetLeft(ely, hx - 28 * uk); Canvas.SetTop(ely, hy - 28 * uk);

                headRot.Angle = ang;
                Place(head, hx, hy, 44 * uk);

                if (f.HasValue && f.Value.y > -45)
                {
                    fang = Turn(fang, fv.vx * (mode == 2 && fv.vx > 0 ? fxo / fx : 1), fv.vy, dt);
                    fw.Opacity = Cl(T < TCl ? 1 : (T - TCl) / 80);
                    fwRot.Angle = fang;
                    Place(fw, X(f.Value.x), Y(f.Value.y), 40 * uk);
                }
                else fw.Opacity = 0;
            }
            else
            {
                if (!boomed)
                {
                    boomed = true;
                    head.Visibility = fw.Visibility = ely.Visibility = Visibility.Collapsed;
                    SpawnBoom();
                }
                UpdateBoom(T - TBoom);
            }
        }

        // ------------------------------------------------------------------
        //  Взрыв у правого края
        // ------------------------------------------------------------------
        void SpawnBoom()
        {
            string[] cols = { "#ff9d00", "#ffd23f", "#e8461b", "#a55a5a", "#c46464", "#84444f", "#2b2740", "#ffffff" };
            flash = new Rectangle { Width = Math.Max(1, cv.ActualWidth), Height = Math.Max(1, cv.ActualHeight), Fill = Brushes.White, Opacity = 0.4 };
            cv.Children.Add(flash);

            double r = 75 * uk;
            fire = new Ellipse { Width = r * 2, Height = r * 2, Fill = MainWindow.AgeraFire(), RenderTransformOrigin = new Point(0.5, 0.5) };
            fire.RenderTransform = fireS = new ScaleTransform(0.05, 0.05);
            cv.Children.Add(fire);

            for (int i = 0; i < 46; i++)
            {
                double z = 3 + rnd.NextDouble() * 6;
                var q = new Rectangle { Width = z * uk, Height = z * uk, Fill = MainWindow.Solid(cols[i % 8]) };
                cv.Children.Add(q);
                sq.Add((q, rnd.NextDouble() * Math.PI * 2, 70 + rnd.NextDouble() * 280, z));
            }

            var chars = "Agera001".OrderBy(_ => rnd.NextDouble()).ToList();
            double b0 = rnd.NextDouble() * Math.PI * 2;
            Brush fg = MainWindow.Solid("#3fb6ff"), sh = MainWindow.Solid("#1b4a8a");
            for (int i = 0; i < chars.Count; i++)
            {
                var g = MainWindow.AgeraGlyph(chars[i], 3.4 * uk, fg, sh);
                var rt = new RotateTransform(0);
                g.RenderTransform = rt;
                cv.Children.Add(g);
                gl.Add((g, rt, b0 + (double)i / 8 * Math.PI * 2 + (rnd.NextDouble() - 0.5) * 0.5, 110 + rnd.NextDouble() * 120, (rnd.NextDouble() - 0.5) * 8));
            }
        }

        void UpdateBoom(double e)
        {
            double bx = X(470), by = Y(110);

            if (flash != null) flash.Opacity = e < 90 ? 0.4 * (1 - e / 90) : 0;

            if (fire != null && fireS != null)
            {
                if (e < 175)
                {
                    double fs = 0.05 + 0.95 * Eo(Cl(e / 100));
                    fireS.ScaleX = fireS.ScaleY = fs;
                    fire.Opacity = 1 - e / 175;
                    Canvas.SetLeft(fire, bx - fire.Width / 2); Canvas.SetTop(fire, by - fire.Height / 2);
                }
                else fire.Opacity = 0;
            }

            double ps = Cl(e / 250);
            foreach (var s in sq)
            {
                if (ps >= 1) { s.e.Opacity = 0; continue; }
                double d = 0.9 * ps;
                s.e.Opacity = 1 - ps;
                Canvas.SetLeft(s.e, bx + Math.Cos(s.a) * s.v * d * uk - s.z * uk / 2);
                Canvas.SetTop(s.e, by + (Math.Sin(s.a) * s.v * d + 260 * d * d) * uk - s.z * uk / 2);
            }

            double pg = Cl(e / 400);
            foreach (var g in gl)
            {
                if (pg >= 1) { g.e.Opacity = 0; continue; }
                double d = 1.5 * pg;
                g.e.Opacity = pg < 0.6 ? 1 : 1 - (pg - 0.6) / 0.4;
                g.rt.Angle = g.rs * d * 57.2958;
                Canvas.SetLeft(g.e, bx + Math.Cos(g.a) * g.v * d * uk - g.e.Width / 2);
                Canvas.SetTop(g.e, by + (Math.Sin(g.a) * g.v * d + 200 * d * d) * uk - g.e.Height / 2);
            }
        }
    }
}
