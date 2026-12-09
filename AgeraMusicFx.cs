using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LiteBrowser
{
    /// <summary>Поверхность, на которой рисуются голова, след и частицы (по кадрам, через DrawingContext).</summary>
    sealed class AgeraFxSurface : FrameworkElement
    {
        public Action<DrawingContext>? Painter;

        public AgeraFxSurface()
        {
            IsHitTestVisible = false;
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);   // пиксельная голова
        }

        protected override void OnRender(DrawingContext dc) => Painter?.Invoke(dc);
    }

    /// <summary>Прозрачное окно поверх кнопки и плеера: пропускает клики, не забирает фокус.</summary>
    sealed class AgeraFxWindow : Window
    {
        public readonly AgeraFxSurface Surface = new();
        bool styled;

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
        static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        public AgeraFxWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            ShowActivated = false;
            Focusable = false;
            IsHitTestVisible = false;
            Title = "Agera";
            Content = Surface;
        }

        public IntPtr Handle => new WindowInteropHelper(this).EnsureHandle();

        /// <summary>Клики проходят сквозь окно (WS_EX_TRANSPARENT), оно не активируется и не видно в Alt+Tab.</summary>
        public void PrepareStyle()
        {
            if (styled) return;
            styled = true;
            var h = Handle;
            int ex = GetWindowLong(h, -20);
            SetWindowLong(h, -20, ex | 0x00000020 | 0x00000080 | 0x08000000);
        }
    }

    /// <summary>
    /// Анимация музыки «Agera» (по файлу MusicAgera001.html), скорость ×1,7.
    /// Открытие: из кнопки с нотой вылетает голова, крутится, оставляет пиксельный след и взрывается в центре
    /// будущей панели; из взрыва разворачиваются блоки плеера.
    /// Закрытие: панель сжимается к центру, дрожит и взрывается; из взрыва появляется голова, крутится и улетает
    /// в кнопку, где вспыхивают буквы Agera001.
    /// Пока музыка играет: обложка пульсирует в такт, вокруг неё расходятся квадратные волны, поднимаются ноты.
    /// Блоки панели двигает MusicPanelWindow (AgeraApply / AgeraPlate), всё остальное рисуется здесь в отдельном окне.
    /// </summary>
    sealed class AgeraMusicFx
    {
        public const double Speed = 1.7;

        enum M { Off, In, Open, Out, Burst }

        sealed class Pt
        {
            public int K;                       // 0 — квадрат, 1 — нота, 2 — буква
            public double X, Y, VX, VY, G, A, Life, S, R, VR, W;
            public Brush? C;
            public char Ch;
            public FormattedText? Txt;
        }

        static readonly Random Rng = new();
        static readonly Brush[] HC = Mk("#a95a52", "#c46a62", "#3fb6ff", "#ffffff", "#1b4a8a", "#2b2740");
        static readonly Brush[] PC = Mk("#ffffff", "#3fb6ff", "#1b1b2b", "#2b2740", "#c46a62", "#1b4a8a");
        static readonly Brush[] NC = Mk("#3fb6ff", "#ffd23f", "#ffffff", "#ff9d00");
        static readonly Brush Blue = MainWindow.Solid("#3fb6ff");
        static readonly Brush Shade = MainWindow.Solid("#1b4a8a");
        static readonly string[] NT = { "\u266A", "\u266B", "\u2669", "\u266C" };
        static readonly Typeface NoteFace = new(new FontFamily("Segoe UI Symbol"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        static readonly Dictionary<char, Geometry> GlyphGeo = new();
        static BitmapImage? headImg;
        static Brush? flashBrush;

        static Brush[] Mk(params string[] hex)
        {
            var r = new Brush[hex.Length];
            for (int i = 0; i < hex.Length; i++) r[i] = MainWindow.Solid(hex[i]);
            return r;
        }

        static Brush FlashBrush()
        {
            if (flashBrush != null) return flashBrush;
            var b = new RadialGradientBrush();
            b.GradientStops.Add(new GradientStop(Color.FromArgb(255, 255, 255, 255), 0));
            b.GradientStops.Add(new GradientStop(Color.FromArgb(120, 255, 255, 255), 0.55));
            b.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 1));
            b.Freeze();
            return flashBrush = b;
        }

        static Geometry Glyph(char c)
        {
            if (GlyphGeo.TryGetValue(c, out var g)) return g;
            var gg = new GeometryGroup();
            if (MainWindow.AgeraFont.TryGetValue(c, out var rows))
                for (int j = 0; j < rows.Length; j++)
                    for (int i = 0; i < rows[j].Length; i++)
                        if (rows[j][i] == '1') gg.Children.Add(new RectangleGeometry(new Rect(i, j, 1.06, 1.06)));
            gg.Freeze();
            GlyphGeo[c] = gg;
            return gg;
        }

        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

        // ------------------------------------------------------------------
        readonly MusicButtonWindow btn;
        readonly MusicPanelWindow panel;
        readonly Func<bool> playing;
        readonly AgeraFxWindow win = new();
        readonly Stopwatch sw = new();
        readonly List<Pt> parts = new();

        M mode;
        bool attached, landed, hit, boomed, pendingOut, headVis;
        Action? hidePanel;
        double T, last, flash, pop, trailAcc, nAcc, bt, ringK = -1;
        double ox, oy, k = 1;                    // начало окна на экране и масштаб (по размеру плеера)
        double bx, by, hx, hy, cx, cy, btnW = 28;   // центр кнопки, центр панели, контрольная точка кривой полёта
        Point thumb;
        double headX, headY, headS = 1, headA;

        public AgeraMusicFx(MusicButtonWindow b, MusicPanelWindow p, Func<bool> isPlaying)
        {
            btn = b; panel = p; playing = isPlaying;
            win.Surface.Painter = Paint;
        }

        /// <summary>Окно эффектов (для режимов «поверх приложений» / «спутник главного окна»).</summary>
        public Window Win => win;

        /// <summary>Идёт закрытие (или оно ждёт конца открытия).</summary>
        public bool Closing => mode == M.Out || pendingOut;

        // ------------------------------------------------------------------
        static double Cl(double v, double a = 0, double b = 1) => Math.Min(b, Math.Max(a, v));
        static double Eo(double q) => 1 - Math.Pow(1 - q, 3);

        // ------------------------------------------------------------------
        //  Управление
        // ------------------------------------------------------------------
        /// <summary>Открытие. Панель уже подготовлена (AgeraPrepare(false)), показана и стоит на месте.</summary>
        public void In()
        {
            parts.Clear();
            trailAcc = nAcc = bt = flash = pop = 0;
            if (!Measure()) { Stop(); panel.AgeraReset(); return; }
            mode = M.In; T = 0; landed = hit = boomed = pendingOut = false;
            hidePanel = null;
            headVis = true; pop = -0.6; ringK = -1;
            SetHead(bx, by, 0.6, 0);
            ApplyBounds(true);
            Begin();
        }

        /// <summary>Закрытие. hide вызывается в момент взрыва панели — тогда окно плеера уже можно скрыть.</summary>
        public void Out(Action hide)
        {
            hidePanel = hide;
            if (mode == M.In) { pendingOut = true; return; }   // закроем сразу, как только панель откроется
            if (mode == M.Out) return;
            BeginOut();
        }

        /// <summary>Плеер попросили открыть снова, пока он закрывается.</summary>
        public void Reopen()
        {
            if (mode == M.In) { pendingOut = false; hidePanel = null; return; }
            if (mode == M.Out) { panel.AgeraPrepare(false); In(); }
        }

        /// <summary>Остановить всё сразу и вернуть панель в обычный вид.</summary>
        public void Cancel()
        {
            if (mode == M.Off && !pendingOut) return;
            hidePanel = null;
            Stop();
            panel.AgeraReset();
        }

        /// <summary>Поднять окно эффектов над плеером и кнопкой (после их активации).</summary>
        public void Raise()
        {
            if (!win.IsVisible) return;
            IntPtr f = win.Handle;
            foreach (Window w in new Window[] { panel, btn })
            {
                if (!w.IsVisible) continue;
                var h = new WindowInteropHelper(w).Handle;
                if (h != IntPtr.Zero) SetWindowPos(h, f, 0, 0, 0, 0, 0x13);   // NOSIZE | NOMOVE | NOACTIVATE: окно уходит под эффекты
            }
        }

        void BeginOut()
        {
            if (!Measure())
            {
                Stop();
                panel.AgeraReset();
                var h = hidePanel; hidePanel = null; h?.Invoke();
                return;
            }
            panel.AgeraPrepare(true);
            parts.Clear();
            trailAcc = nAcc = bt = flash = pop = 0;
            mode = M.Out; T = 0; hit = boomed = false;
            headVis = false; ringK = -1;
            ApplyBounds(true);
            Begin();
        }

        void Begin()
        {
            if (!attached) { attached = true; CompositionTarget.Rendering += OnRender; }
            sw.Restart();
            last = 0;
            ShowWin();
        }

        void Stop()
        {
            if (attached) { CompositionTarget.Rendering -= OnRender; attached = false; }
            mode = M.Off; pendingOut = false; headVis = false;
            parts.Clear();
            flash = pop = 0; ringK = -1;
            btn.SetPop(0);
            panel.AgeraBeat(1);
            HideWin();
        }

        void ShowWin()
        {
            if (win.IsVisible) return;
            win.PrepareStyle();
            win.Show();
            Raise();
        }

        void HideWin()
        {
            if (win.IsVisible) win.Hide();
        }

        // ------------------------------------------------------------------
        //  Геометрия
        // ------------------------------------------------------------------
        bool Measure()
        {
            var br = btn.ButtonRect();
            var pr = panel.RootRect();
            if (double.IsNaN(br.X) || double.IsNaN(br.Y) || double.IsNaN(pr.X) || double.IsNaN(pr.Y) || pr.Width < 50 || br.Width < 4)
                return false;
            bx = br.X + br.Width / 2; by = br.Y + br.Height / 2; btnW = br.Width;
            hx = pr.X + pr.Width / 2; hy = pr.Y + pr.Height / 2;
            k = Cl(panel.PanelScale, 0.6, 1.6);
            thumb = panel.ThumbCenter();

            // Контрольная точка кривой — та же форма дуги, что в исходной сцене (кнопка справа сверху, панель ниже слева):
            // C = B + 0.5567·d + 0.6075·n, где d = H - B, n = d, повёрнутый на 90°
            double dx = hx - bx, dy = hy - by;
            cx = bx + 0.5567 * dx + 0.6075 * (-dy);
            cy = by + 0.5567 * dy + 0.6075 * dx;
            return true;
        }

        void RefreshPanelGeom()
        {
            var pr = panel.RootRect();
            if (double.IsNaN(pr.X) || double.IsNaN(pr.Y)) return;
            hx = pr.X + pr.Width / 2; hy = pr.Y + pr.Height / 2;
            k = Cl(panel.PanelScale, 0.6, 1.6);
            thumb = panel.ThumbCenter();
        }

        // Окно эффектов: вокруг панели (и кнопки — пока идёт открытие / закрытие) с запасом под разлетающиеся частицы
        void ApplyBounds(bool wide)
        {
            var r = panel.RootRect();
            if (double.IsNaN(r.X) || double.IsNaN(r.Y)) return;
            if (wide) r.Union(btn.ButtonRect());
            double m = (wide ? 230 : 150) * k;
            r.Inflate(m, m);
            ox = r.X; oy = r.Y;
            if (win.Left != r.X) win.Left = r.X;
            if (win.Top != r.Y) win.Top = r.Y;
            if (win.Width != r.Width) win.Width = r.Width;
            if (win.Height != r.Height) win.Height = r.Height;
        }

        (double x, double y) Bez(double u)
        {
            double v = 1 - u;
            return (v * v * bx + 2 * v * u * cx + u * u * hx, v * v * by + 2 * v * u * cy + u * u * hy);
        }

        void SetHead(double x, double y, double s, double a)
        {
            headX = x; headY = y; headS = s; headA = a;
        }

        // ------------------------------------------------------------------
        //  Кадр
        // ------------------------------------------------------------------
        void OnRender(object? s, EventArgs e)
        {
            double el = sw.Elapsed.TotalMilliseconds;
            double real = Math.Min(50, Math.Max(0.5, el - last));
            last = el;
            Step(real * Speed);   // время сцены идёт в 1,7 раза быстрее
        }

        void Step(double d)
        {
            T += d;
            bool need = true;
            switch (mode)
            {
                case M.In: StepIn(d); break;
                case M.Open: need = StepOpen(d); break;
                case M.Out: StepOut(d); break;
            }
            if (mode == M.Off) return;

            flash = Math.Max(0, flash - d / 220);
            pop += (0 - pop) * Math.Min(1, d / 90);
            if (Math.Abs(pop) < 0.01) pop = 0;
            btn.SetPop(pop);
            Upd(d);

            if (mode == M.Burst && parts.Count == 0 && flash <= 0 && pop == 0) { Stop(); return; }

            if (mode == M.Open)
            {
                if (need) { ApplyBounds(false); ShowWin(); }
                else HideWin();
            }
            if (win.IsVisible) win.Surface.InvalidateVisual();
        }

        void StepIn(double d)
        {
            if (T < 520)
            {
                double u = Eo(T / 520);
                var (x, y) = Bez(u);
                SetHead(x, y, 0.6 + 0.4 * u, -720 * u);
                Trail(x, y, d);
                return;
            }
            if (!landed)
            {
                // голова взорвалась в центре будущей панели
                landed = true; headVis = false;
                flash = 0.7;
                Sqs(hx, hy, 60, 320, 50);
                Glyphs(hx, hy);
                for (int i = 0; i < 6; i++) Note(hx, hy, true);
            }
            double t = T - 520;
            for (int i = 0; i < 7; i++) panel.AgeraApply(i, Cl((t - i * 45) / 440), true);
            panel.AgeraPlate(Cl(t / 450));
            if (t > 6 * 45 + 440) FinishIn();
        }

        void FinishIn()
        {
            panel.AgeraReset();
            mode = M.Open; T = 0; bt = 0; nAcc = 0;
            RefreshPanelGeom();
            for (int i = 0; i < 5; i++) Note(thumb.X + 30 * k, thumb.Y - 30 * k, true);
            if (pendingOut) { pendingOut = false; BeginOut(); }
        }

        // «Игра»: обложка пульсирует, расходятся квадратные волны, поднимаются ноты
        bool StepOpen(double d)
        {
            RefreshPanelGeom();
            bool pl = playing();
            bt += d;
            if (pl)
            {
                double kk = (bt % 500) / 500;
                panel.AgeraBeat(1 + 0.05 * Math.Exp(-kk * 5));
                ringK = kk;
                nAcc += d;
                if (nAcc > 600)
                {
                    nAcc = 0;
                    Note(thumb.X + (20 + Rng.NextDouble() * 60) * k, thumb.Y - 40 * k, false);
                }
            }
            else
            {
                panel.AgeraBeat(1);
                ringK = -1;
            }
            return pl || parts.Count > 0 || flash > 0 || pop != 0;
        }

        void StepOut(double d)
        {
            const double cT = 6 * 55 + 360;
            if (T < cT)
            {
                // панель сжимается к центру и дрожит
                double q = T / cT, s = 1 - 0.85 * q * q;
                for (int i = 0; i < 7; i++) panel.AgeraApply(i, s, false);
                panel.AgeraPlate(s);
                panel.AgeraShake(Math.Sin(T * 0.16) * 4 * q, Math.Cos(T * 0.19) * 3 * q);
                return;
            }
            if (!boomed)
            {
                boomed = true;
                for (int i = 0; i < 7; i++) panel.AgeraApply(i, 0, false);
                panel.AgeraPlate(0);
                panel.AgeraShake(0, 0);
                flash = 0.8;
                for (int i = 0; i < 110; i++)
                {
                    double x = hx + (Rng.NextDouble() - 0.5) * 440 * k, y = hy + (Rng.NextDouble() - 0.5) * 640 * k;
                    double a = Math.Atan2(y - hy, x - hx), v = (120 + Rng.NextDouble() * 260) * k;
                    parts.Add(new Pt
                    {
                        K = 0, X = x, Y = y, VX = Math.Cos(a) * v, VY = Math.Sin(a) * v - 30 * k, G = 220 * k,
                        Life = 600 + Rng.NextDouble() * 500, S = (4 + Rng.NextDouble() * 10) * k, C = PC[i % 6]
                    });
                }
                for (int i = 0; i < 8; i++)
                    Note(hx + (Rng.NextDouble() - 0.5) * 200 * k, hy + (Rng.NextDouble() - 0.5) * 300 * k, true);
                headVis = true;
                var h = hidePanel; hidePanel = null; h?.Invoke();   // окно плеера больше не нужно
                if (mode == M.Off) return;
            }

            double t = T - cT;
            if (t < 140)
            {
                double e = Eo(t / 140);
                SetHead(hx, hy, e, -360 * (1 - e));
                return;
            }
            double w = Cl((t - 140) / 560), u = 1 - w * w;
            var (px, py) = Bez(u);
            SetHead(px, py, 0.6 + 0.4 * u, 720 * w * w);
            Trail(px, py, d);
            if (w >= 1 && !hit)
            {
                // голова влетела в кнопку: вспышка Agera001
                hit = true; headVis = false;
                pop = 1;
                Sqs(bx, by, 34, 260, 20);
                Glyphs(bx, by);
                for (int i = 0; i < 5; i++) Note(bx, by, true);
                mode = M.Burst;
            }
        }

        // ------------------------------------------------------------------
        //  Частицы
        // ------------------------------------------------------------------
        void Upd(double d)
        {
            double s = d / 1000;
            for (int i = parts.Count - 1; i >= 0; i--)
            {
                var p = parts[i];
                p.A += d;
                if (p.A >= p.Life) { parts.RemoveAt(i); continue; }
                p.VY += p.G * s;
                p.X += p.VX * s + (p.W != 0 ? Math.Sin(p.A / 180 + p.W) * 18 * k * s : 0);
                p.Y += p.VY * s;
                p.R += p.VR * s;
            }
        }

        // след головы: два квадратика на каждый кадр исходной анимации (~28 мс сцены)
        void Trail(double x, double y, double d)
        {
            trailAcc += d;
            while (trailAcc >= 14)
            {
                trailAcc -= 14;
                for (int i = 0; i < 2; i++)
                    parts.Add(new Pt
                    {
                        K = 0,
                        X = x + (Rng.NextDouble() - 0.5) * 14 * k, Y = y + (Rng.NextDouble() - 0.5) * 14 * k,
                        VX = (Rng.NextDouble() - 0.5) * 40 * k, VY = (Rng.NextDouble() - 0.5) * 40 * k,
                        Life = 400 + Rng.NextDouble() * 300, S = (3 + Rng.NextDouble() * 5) * k, C = HC[Rng.Next(6)]
                    });
            }
        }

        void Sqs(double x, double y, int n, double v, double r)
        {
            for (int i = 0; i < n; i++)
            {
                double a = Rng.NextDouble() * Math.PI * 2, sp = v * (0.3 + Rng.NextDouble()) * k;
                parts.Add(new Pt
                {
                    K = 0,
                    X = x + (Rng.NextDouble() - 0.5) * r * k, Y = y + (Rng.NextDouble() - 0.5) * r * k,
                    VX = Math.Cos(a) * sp, VY = Math.Sin(a) * sp - 30 * k, G = 260 * k,
                    Life = 500 + Rng.NextDouble() * 400, S = (3 + Rng.NextDouble() * 6) * k, C = HC[i % 6]
                });
            }
        }

        void Glyphs(double x, double y)
        {
            var ch = "Agera001".ToCharArray();
            for (int i = ch.Length - 1; i > 0; i--)
            {
                int j = Rng.Next(i + 1);
                (ch[i], ch[j]) = (ch[j], ch[i]);
            }
            double b0 = Rng.NextDouble() * Math.PI * 2;
            for (int i = 0; i < ch.Length; i++)
            {
                double a = b0 + i / 8.0 * Math.PI * 2 + (Rng.NextDouble() - 0.5) * 0.5;
                double v = (110 + Rng.NextDouble() * 120) * k;
                parts.Add(new Pt
                {
                    K = 2, Ch = ch[i], X = x, Y = y, VX = Math.Cos(a) * v, VY = Math.Sin(a) * v, G = 200 * k,
                    Life = 1100, S = 3.4 * k, VR = (Rng.NextDouble() - 0.5) * 8
                });
            }
        }

        void Note(double x, double y, bool burst)
        {
            double a = -Math.PI / 2 + (Rng.NextDouble() - 0.5) * (burst ? 3 : 1);
            double v = (burst ? 90 + Rng.NextDouble() * 130 : 30 + Rng.NextDouble() * 30) * k;
            double sz = (16 + Rng.NextDouble() * 8) * k;
            var br = NC[Rng.Next(NC.Length)];
            parts.Add(new Pt
            {
                K = 1, X = x, Y = y, VX = Math.Cos(a) * v, VY = Math.Sin(a) * v,
                G = (burst ? 180 : -8) * k, Life = burst ? 1000 : 1800, S = sz,
                W = 0.1 + Rng.NextDouble() * 6, VR = (Rng.NextDouble() - 0.5) * 3, C = br,
                Txt = new FormattedText(NT[Rng.Next(NT.Length)], CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                                        NoteFace, sz, br, 1.0)
            });
        }

        // ------------------------------------------------------------------
        //  Рисование
        // ------------------------------------------------------------------
        void Paint(DrawingContext dc)
        {
            dc.PushTransform(new TranslateTransform(-ox, -oy));

            // голова (под частицами, как в исходнике)
            if (headVis && headS > 0.02)
            {
                headImg ??= MainWindow.AgeraImg("agera_panel_head.png");
                double hs = 92 * k * headS;
                dc.PushTransform(new TranslateTransform(headX, headY));
                dc.PushTransform(new RotateTransform(headA));
                dc.DrawImage(headImg, new Rect(-hs / 2, -hs / 2, hs, hs));
                dc.Pop();
                dc.Pop();
            }

            // квадратная волна вокруг обложки
            if (mode == M.Open && ringK >= 0)
            {
                double sz = (108 + ringK * 70) * k;
                dc.PushOpacity(Cl((1 - ringK) * 0.8));
                dc.DrawRectangle(null, new Pen(Blue, 3 * k), new Rect(thumb.X - sz / 2, thumb.Y - sz / 2, sz, sz));
                dc.Pop();
            }

            // «хлопок» кнопки, когда голова в неё влетела (сама кнопка не может вырасти — окно по её размеру)
            if (pop > 0.02)
            {
                double g = 1 - pop, sz = btnW * (1 + g * 0.9) + 4;
                dc.PushOpacity(Cl(pop * 0.9));
                dc.DrawRoundedRectangle(null, new Pen(Blue, 2), new Rect(bx - sz / 2, by - sz / 2, sz, sz), 10 * (sz / btnW), 10 * (sz / btnW));
                dc.Pop();
            }

            foreach (var p in parts)
            {
                double al = 1 - p.A / p.Life;
                double a = p.K == 0 ? al : Math.Min(1, al * 2);
                if (a <= 0) continue;
                dc.PushOpacity(a);
                if (p.K == 0)
                {
                    dc.DrawRectangle(p.C, null, new Rect(p.X - p.S / 2, p.Y - p.S / 2, p.S, p.S));
                }
                else if (p.K == 1 && p.Txt != null)
                {
                    dc.PushTransform(new TranslateTransform(p.X, p.Y));
                    dc.PushTransform(new RotateTransform(p.R * 57.29578));
                    dc.DrawText(p.Txt, new Point(-p.Txt.Width / 2, -p.Txt.Height / 2));
                    dc.Pop();
                    dc.Pop();
                }
                else if (p.K == 2)
                {
                    var geo = Glyph(p.Ch);
                    var m = Matrix.Identity;
                    m.Translate(-3, -4.5);
                    m.Scale(p.S, p.S);
                    m.Rotate(p.R * 57.29578);
                    m.Translate(p.X, p.Y);
                    dc.PushTransform(new MatrixTransform(m));
                    dc.PushTransform(new TranslateTransform(0.6, 0.6));
                    dc.DrawGeometry(Shade, null, geo);
                    dc.Pop();
                    dc.DrawGeometry(Blue, null, geo);
                    dc.Pop();
                }
                dc.Pop();
            }

            // вспышка взрыва
            if (flash > 0.01)
            {
                dc.PushOpacity(Cl(flash * 0.6));
                dc.DrawEllipse(FlashBrush(), null, new Point(hx, hy), 320 * k, 320 * k);
                dc.Pop();
            }

            dc.Pop();
        }
    }
}
