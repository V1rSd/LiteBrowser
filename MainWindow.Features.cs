using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace LiteBrowser
{
    public partial class MainWindow
    {
        // =====================================================================
        //  Малые обои и малая прозрачность (строка поиска, подсказки, панель вкладок)
        // =====================================================================
        bool globalLight;

        static readonly string[] SmallIds = { "default", "glass", "blue", "red", "black", "white", "gray" };
        static readonly string[] SmallNames = { "Дефолтная", "Стекло", "Голубой", "Красный", "Чёрный", "Белый", "Серый" };

        static byte A(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);

        static Color SmallColor(string id) => id switch
        {
            "blue" => Color.FromRgb(58, 150, 220),
            "red" => Color.FromRgb(200, 50, 50),
            "black" => Color.FromRgb(16, 16, 16),
            "white" => Color.FromRgb(250, 250, 250),
            "gray" => Color.FromRgb(110, 110, 110),
            _ => Colors.Transparent
        };

        Brush SmallBrush(string id, double a, bool sug)
        {
            if (id == "glass")
            {
                var g = new LinearGradientBrush(Color.FromArgb(A(a), 120, 138, 162), Color.FromArgb(A(a), 88, 104, 128), 90);
                g.Freeze();
                return g;
            }
            Color c = id == "default"
                ? (globalLight ? (sug ? Color.FromRgb(255, 255, 255) : Color.FromRgb(244, 244, 244))
                               : (sug ? Color.FromRgb(58, 58, 58) : Color.FromRgb(38, 38, 38)))
                : SmallColor(id);
            double aa = sug ? Math.Min(1, a + 0.04) : a;
            var b = new SolidColorBrush(Color.FromArgb(A(aa), c.R, c.G, c.B));
            b.Freeze();
            return b;
        }

        void ApplySmall(AppSettings s)
        {
            string id = s.SmallBg;
            double a = 1 - s.SmallTransparency / 100.0;
            var pill = SmallBrush(id, a, false);
            var sug = SmallBrush(id, a, true);
            var res = Application.Current.Resources;
            res["PillBg"] = pill;
            res["SugBg"] = sug;

            bool def = id == "default";
            foreach (var r in new[] { TabBar.Resources, search.Resources })
            {
                r.Clear();
                if (!def) FillTone(r, id == "white");   // текст и значки подстраиваются под цвет малых обоев
            }

            TabBar.Background = def ? null : pill;
            TabBar.Padding = def ? new Thickness(0) : new Thickness(4);

            bool glass = id == "glass";
            TabNoise.Background = glass ? Wallpapers.Noise : null;
            TabNoise.Opacity = a;
            TabNoise.Visibility = glass ? Visibility.Visible : Visibility.Collapsed;
            search.SetNoise(glass ? Wallpapers.Noise : null, a);

            RefreshTabSel();
        }

        void RefreshTabSel()
        {
            if (TabBar.TryFindResource("TabSel") is not Brush sel) return;
            var other = TabBar.TryFindResource("BtnBg") as Brush ?? Brushes.Transparent;
            foreach (var t in tabs)
                t.Header.Background = t == current ? sel
                    : (split && Array.IndexOf(panes, t) >= 0 ? other : Brushes.Transparent);
            RefreshPaneBars();
        }

        void SmallTransSlider_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!transReady) return;
            cfg.SmallTransparency = (int)Math.Round(SmallTransSlider.Value);
            SmallTransValue.Text = cfg.SmallTransparency + "%";
            ApplySmall(cfg);
        }

        async void SmallWall_Click(object s, RoutedEventArgs e)
        {
            BuildSmallCards();
            await OpenOverlay(SmallPanel, true);
        }

        void BuildSmallCards()
        {
            SmallList.Children.Clear();
            for (int i = 0; i < SmallIds.Length; i++)
            {
                string id = SmallIds[i];
                bool selected = cfg.SmallBg == id;
                Brush swatch = id == "default"
                    ? new LinearGradientBrush(Color.FromArgb(200, 38, 38, 38), Color.FromArgb(200, 58, 58, 58), 90)
                    : SmallBrush(id, 1, false);

                var sp = new StackPanel();
                sp.Children.Add(new Border { Width = 56, Height = 40, CornerRadius = new CornerRadius(8), Background = swatch,
                                             BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 255, 255, 255)), BorderThickness = new Thickness(1) });
                sp.Children.Add(new TextBlock
                {
                    Text = SmallNames[i], FontSize = 12, Foreground = Brushes.White,
                    Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Center
                });
                var btn = new Button
                {
                    Content = sp, Width = 84, Height = 84, Margin = new Thickness(5),
                    Style = (Style)FindResource("PnlBtn"),
                    Background = new SolidColorBrush(selected ? Color.FromArgb(0x66, 255, 255, 255) : Color.FromArgb(0x26, 255, 255, 255))
                };
                btn.Click += (_, _) =>
                {
                    cfg.SmallBg = id;
                    SaveSettings();
                    ApplySmall(cfg);
                    BuildSmallCards();
                };
                SmallList.Children.Add(btn);
            }
        }

        // =====================================================================
        //  Данные: Fingerprint Spoofing
        // =====================================================================
        readonly int fpSeed = Random.Shared.Next();
        static string? fpScript;

        string FpScript()
        {
            if (fpScript == null)
            {
                using var st = typeof(MainWindow).Assembly.GetManifestResourceStream("fingerprint.js")!;
                using var rd = new StreamReader(st);
                fpScript = rd.ReadToEnd();
            }
            return fpScript.Replace("__SEED__", fpSeed.ToString());
        }

        async Task ApplyFingerprint(BrowserTab tab)
        {
            var c = tab.View?.CoreWebView2;
            if (c == null) return;
            try
            {
                if (tab.FpScriptId != null)
                {
                    c.RemoveScriptToExecuteOnDocumentCreated(tab.FpScriptId);
                    tab.FpScriptId = null;
                }
                if (cfg.FingerprintSpoof)
                    tab.FpScriptId = await c.AddScriptToExecuteOnDocumentCreatedAsync(FpScript());
            }
            catch { }
        }

        async void DataSet_Click(object s, RoutedEventArgs e)
        {
            RefreshDataSettings();
            await OpenOverlay(DataPanel, true);
        }

        void RefreshDataSettings()
        {
            TickFp.Visibility = cfg.FingerprintSpoof ? Visibility.Visible : Visibility.Collapsed;
            TickPw.Visibility = cfg.PasswordManager ? Visibility.Visible : Visibility.Collapsed;
        }

        async void FpToggle_Click(object s, RoutedEventArgs e)
        {
            cfg.FingerprintSpoof = !cfg.FingerprintSpoof;
            SaveSettings();
            RefreshDataSettings();
            foreach (var t in tabs.ToList()) await ApplyFingerprint(t);   // действует на страницы, загружаемые дальше
        }

        // =====================================================================
        //  Предустановленные расширения (реклама и трекеры)
        // =====================================================================
        static readonly string[] BundledExt =
        {
            "ddkjiahejlhfcafbddmgiahcphecmpfh",   // uBlock Origin Lite — реклама и трекеры
            "pkehgijcmpdhfbdbbnkijodmdjhbjlgp"    // Privacy Badger — трекеры
        };

        async Task InstallBundledExtensions()
        {
            foreach (var id in BundledExt)
            {
                if (cfg.BundledTried.Contains(id)) continue;
                try
                {
                    await InstallCrx(id);
                    cfg.BundledTried.Add(id);
                    SaveSettings();
                }
                catch { }   // нет сети — повторим при следующем запуске
            }
        }

        // =====================================================================
        //  Живые обои (GIF): кадры собираются вручную и переключаются таймером
        // =====================================================================
        sealed class GifAnim
        {
            public readonly List<BitmapSource> Frames = new();
            public readonly List<int> Delays = new();
        }

        DispatcherTimer? gifTimer;
        GifAnim? gif;
        int gifIdx;

        bool StartGif(string path)
        {
            StopGif();
            GifAnim? g;
            try { g = LoadGif(path); } catch { g = null; }
            if (g == null || g.Frames.Count == 0) return false;

            gif = g;
            gifIdx = 0;
            WallpaperImg.Source = g.Frames[0];
            WallpaperImg.Visibility = Visibility.Visible;
            if (g.Frames.Count > 1)
            {
                gifTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(g.Delays[0]) };
                gifTimer.Tick += (_, _) =>
                {
                    if (gif == null) return;
                    gifIdx = (gifIdx + 1) % gif.Frames.Count;
                    WallpaperImg.Source = gif.Frames[gifIdx];
                    gifTimer!.Interval = TimeSpan.FromMilliseconds(gif.Delays[gifIdx]);
                };
                gifTimer.IsEnabled = WindowState != WindowState.Minimized;
            }
            return true;
        }

        void StopGif()
        {
            if (gifTimer != null) { gifTimer.Stop(); gifTimer = null; }
            gif = null;
            WallpaperImg.Source = null;
            WallpaperImg.Visibility = Visibility.Collapsed;
        }

        static int Q(BitmapMetadata? m, string q, int def)
        {
            if (m == null) return def;
            try
            {
                var o = m.GetQuery(q);
                return o == null ? def : Convert.ToInt32(o);
            }
            catch { return def; }
        }

        static GifAnim? LoadGif(string path)
        {
            var dec = new GifBitmapDecoder(new Uri(path), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            int n = dec.Frames.Count;
            if (n == 0) return null;

            int w = dec.Frames[0].PixelWidth, h = dec.Frames[0].PixelHeight;
            if (dec.Metadata is BitmapMetadata dm)
            {
                w = Q(dm, "/logscrdesc/Width", w);
                h = Q(dm, "/logscrdesc/Height", h);
            }
            if (w <= 0 || h <= 0) return null;

            // ограничиваем размер и память: браузер должен оставаться лёгким
            double sc = Math.Min(1.0, 1280.0 / w);
            sc = Math.Min(sc, Math.Sqrt(250e6 / ((double)n * 4 * w * h)));
            int sw = Math.Max(1, (int)(w * sc)), sh = Math.Max(1, (int)(h * sc));
            var full = new System.Windows.Rect(0, 0, sw, sh);

            var res = new GifAnim();
            BitmapSource? baseFrame = null;
            for (int i = 0; i < n; i++)
            {
                var fr = dec.Frames[i];
                var md = fr.Metadata as BitmapMetadata;
                int L = Q(md, "/imgdesc/Left", 0), T = Q(md, "/imgdesc/Top", 0);
                int W = Q(md, "/imgdesc/Width", fr.PixelWidth), Hh = Q(md, "/imgdesc/Height", fr.PixelHeight);
                int disp = Q(md, "/grctlext/Disposal", 0);
                int ms = Q(md, "/grctlext/Delay", 10) * 10;
                if (ms <= 20) ms = 100;

                var rect = new System.Windows.Rect(L * sc, T * sc, W * sc, Hh * sc);
                var dv = new DrawingVisual();
                using (var ctx = dv.RenderOpen())
                {
                    if (baseFrame != null) ctx.DrawImage(baseFrame, full);
                    ctx.DrawImage(fr, rect);
                }
                var rtb = new RenderTargetBitmap(sw, sh, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(dv);
                rtb.Freeze();
                res.Frames.Add(rtb);
                res.Delays.Add(ms);

                if (disp == 2)   // очистить область кадра
                {
                    var dv2 = new DrawingVisual();
                    using (var c2 = dv2.RenderOpen())
                    {
                        c2.PushClip(Geometry.Combine(new RectangleGeometry(full), new RectangleGeometry(rect),
                                                     GeometryCombineMode.Exclude, null));
                        c2.DrawImage(rtb, full);
                        c2.Pop();
                    }
                    var r2 = new RenderTargetBitmap(sw, sh, 96, 96, PixelFormats.Pbgra32);
                    r2.Render(dv2);
                    r2.Freeze();
                    baseFrame = r2;
                }
                else if (disp != 3) baseFrame = rtb;   // 3 — вернуть предыдущее: основа не меняется
            }
            return res;
        }
    }
}
