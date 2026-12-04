using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace LiteBrowser
{
    public record Tile(string Name, string Url, string? Icon = null);

    public class AppSettings
    {
        public double TabScale { get; set; } = 1;          // 1..2
        public double SearchScale { get; set; } = 1;       // 0.7..1.8
        public double TileScale { get; set; } = 1;         // 0.5..4
        public double TilesOffset { get; set; } = 40;      // 0..600
        public double TilesOffsetX { get; set; }           // сдвиг плиток влево/вправо, px
        public string TabPos { get; set; } = "top";        // top | bottom | left | right
        public double? SearchX { get; set; }               // 0..1 (null = по умолчанию)
        public double? SearchY { get; set; }
        public string Theme { get; set; } = "default";     // default | beach | sea | glass | custom
        public string? CustomWallpaper { get; set; }
        public int Transparency { get; set; } = 50;        // 0..100
        public string BgColor { get; set; } = "gray";      // gray | white

        public string SmallBg { get; set; } = "default";    // default | glass | blue | red | black | white | gray
        public int SmallTransparency { get; set; } = 18;    // 0..100
        public bool FingerprintSpoof { get; set; }          // по умолчанию выключено
        public List<string> BundledTried { get; set; } = new();   // предустановленные расширения, которые уже пытались поставить

        public bool SuggestEnabled { get; set; } = true;    // подсказки в поиске (по умолчанию включены)
        public bool AnimTabs { get; set; }                  // устарело: заменено на TabAnim
        public string TabAnim { get; set; } = "";           // none | normal | creator | dissolve (по умолчанию none)
        public bool AnimSuggest { get; set; }
        public bool AnimMusic { get; set; }
        public bool MusicEnabled { get; set; }              // по умолчанию выключено
        public bool MusicOverSites { get; set; }
        public bool MusicOverApps { get; set; }
        public double MusicBtnScale { get; set; } = 1;      // 0.7..2.5
        public double MusicPanelScale { get; set; } = 1;    // 0.6..1.6
        public double? MusicBtnX { get; set; }
        public double? MusicBtnY { get; set; }
        public double? MusicPanelX { get; set; }
        public double? MusicPanelY { get; set; }
        public double MusicVolume { get; set; } = 0.8;
        public bool MusicShuffle { get; set; }
        public bool MusicRepeat { get; set; }

        public string Mode { get; set; } = "perf";          // perf | quality
        public double HistoryScale { get; set; } = 1;       // 0.6..1.5
        public bool TwitchAdded { get; set; }
        public bool PasswordManager { get; set; } = true;   // встроенный менеджер паролей Edge/WebView2
        public DateTime LastExtCheck { get; set; }           // последняя проверка обновлений расширений

        public AppSettings Clone() => (AppSettings)MemberwiseClone();
    }

    public class BrowserTab
    {
        public WebView2? View;
        public Border Header = null!;
        public TextBlock TitleText = null!;
        public string? FpScriptId;
        public string? LastUrl;       // последний адрес (для сохранения вкладок)
        public string? PendingUrl;    // вкладка восстановлена, но ещё не загружена
        public string? AllowedFile;   // file:-адрес, введённый пользователем (остальные file: блокируются)
    }

    public enum EditKind { None, Size, Place }

    public partial class MainWindow : Window
    {
        const string SearchUrl = "https://www.google.com/search?q=";

        static readonly string DataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LiteBrowser");
        static readonly string TilesFile = Path.Combine(DataDir, "tiles.json");
        static readonly string SettingsFile = Path.Combine(DataDir, "settings.json");
        static readonly HttpClient http = new();

        CoreWebView2Environment? env;
        WebView2? helper;
        readonly List<BrowserTab> tabs = new();
        BrowserTab? current;
        List<Tile> tiles = new();
        List<Tile> tilesBackup = new();

        AppSettings cfg = new();
        AppSettings work = new();
        EditKind edit = EditKind.None;
        bool overlayOpen, snapshotActive, transReady;

        readonly SearchWindow search = new();
        readonly ScaleTransform tabsT = new(1, 1), capT = new(1, 1), tileT = new(1, 1);
        readonly SolidColorBrush tint = new(Colors.Transparent);

        Point dragStartPt, tileDragStart;
        double dragStartVal, dragStartValX;
        readonly TranslateTransform tilesShift = new();
        string? pendingPos;

        AppSettings Active => edit != EditKind.None ? work : cfg;

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        public MainWindow()
        {
            InitializeComponent();
            TabBar.LayoutTransform = tabsT;
            CapButtons.LayoutTransform = capT;
            RootGrid.Background = tint;
            HistoryPanel.LayoutTransform = histT;
            HistoryPreview.LayoutTransform = histT;

            LoadSettings();
            LoadHistory();
            LoadTiles();
            RenderTiles();
            ApplyAll(cfg);
            ApplyTheme(cfg);
            ApplyTransparency(cfg);

            search.Submitted += t => { if (current != null) _ = Navigate(current, t); };
            search.ShortcutKey += (s, e) => Window_PreviewKeyDown(s, e);
            search.Moved += () => { if (edit == EditKind.Place) RecordSearchPos(); };
            search.Resized += () => { if (edit == EditKind.Size && work.SearchX != null) RecordSearchPos(); };
            search.ScaleDragged += v => { work.SearchScale = v; search.SetScale(v); };

            ApplyFlags();
            Loaded += OnLoaded;
            Closing += (_, _) =>
            {
                SaveSession();
                SaveSettings();
                SaveHistoryNow();
                music?.SaveState();
            };
            ViewHost.SizeChanged += (_, _) => { if (split) ArrangeViews(); };
            Closed += (_, _) =>
            {
                mBtn?.Close();
                mPanel?.Close();
                music?.Dispose();
                Application.Current.Shutdown();
            };
            SizeChanged += (_, _) => { LayoutTabs(); PositionSearch(); };
            LocationChanged += (_, _) => PositionSearch();
            StateChanged += (_, _) =>
            {
                RootGrid.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
                if (gifTimer != null) gifTimer.IsEnabled = WindowState != WindowState.Minimized;
                PositionSearch();
            };
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var hwnd = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(hwnd).CompositionTarget.BackgroundColor = Colors.Transparent;
            int dark = 1, acrylic = 3, round = 2;
            DwmSetWindowAttribute(hwnd, 20, ref dark, 4);
            DwmSetWindowAttribute(hwnd, 38, ref acrylic, 4);
            DwmSetWindowAttribute(hwnd, 33, ref round, 4);
        }

        async void OnLoaded(object sender, RoutedEventArgs e)
        {
            search.Owner = this;
            search.Show();
            Dispatcher.BeginInvoke(new Action(PositionSearch), System.Windows.Threading.DispatcherPriority.Loaded);

            var opts = new CoreWebView2EnvironmentOptions
            {
                AdditionalBrowserArguments = BrowserArgs(),
                AreBrowserExtensionsEnabled = true
            };
            env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(DataDir, "profile"), opts);
            RestoreSession();
            _ = InstallBundledExtensions();
            StartExtensionUpdates();
            LoadDownloads();
            UpdateMusicVisibility();
        }

        // =====================================================================
        //  Настройки
        // =====================================================================
        void LoadSettings()
        {
            try
            {
                if (File.Exists(SettingsFile))
                    cfg = JsonSerializer.Deserialize<AppSettings>(SecureFile.Read(SettingsFile)) ?? new();
            }
            catch { cfg = new(); }
            cfg.TabScale = Math.Clamp(cfg.TabScale, 1, 2);
            cfg.SearchScale = Math.Clamp(cfg.SearchScale, 0.7, 1.8);
            cfg.TileScale = Math.Clamp(cfg.TileScale, 0.5, 4);
            cfg.TilesOffset = Math.Clamp(cfg.TilesOffset, 0, 600);
            cfg.Transparency = Math.Clamp(cfg.Transparency, 0, 100);
            cfg.SmallTransparency = Math.Clamp(cfg.SmallTransparency, 0, 100);
            cfg.TilesOffsetX = Math.Clamp(cfg.TilesOffsetX, -3000, 3000);
            if (!SmallIds.Contains(cfg.SmallBg)) cfg.SmallBg = "default";
            cfg.BundledTried ??= new();
            cfg.MusicBtnScale = Math.Clamp(cfg.MusicBtnScale, 0.7, 2.5);
            cfg.MusicPanelScale = Math.Clamp(cfg.MusicPanelScale, 0.6, 1.6);
            cfg.MusicVolume = Math.Clamp(cfg.MusicVolume, 0, 1);
            if (cfg.TabPos != "bottom" && cfg.TabPos != "left" && cfg.TabPos != "right") cfg.TabPos = "top";
            if (cfg.BgColor != "white") cfg.BgColor = "gray";
            cfg.HistoryScale = Math.Clamp(cfg.HistoryScale, 0.6, 1.5);
            if (cfg.TabAnim is not ("none" or "normal" or "creator" or "dissolve"))
                cfg.TabAnim = cfg.AnimTabs ? "normal" : "none";   // перенос старой галочки
            if (cfg.Mode != "quality") cfg.Mode = "perf";
        }

        void SaveSettings()
        {
            try
            {
                WriteAtomic(SettingsFile, JsonSerializer.Serialize(cfg));
            }
            catch { }
        }

        void ApplyAll(AppSettings s)
        {
            ApplyPlacement(s);
            ApplyTiles(s);
            search.SetScale(s.SearchScale);
            ApplyHistory(s);
            MusicApply(s);
            PositionSearch();
        }

        // ---------- Расположение вкладок ----------
        void ApplyPlacement(AppSettings s)
        {
            string pos = s.TabPos;
            bool vertical = pos == "left" || pos == "right";

            Panel host = pos switch
            {
                "bottom" => BottomTabHost,
                "left" => LeftTabHost,
                "right" => RightTabHost,
                _ => TopTabHost
            };
            if (!ReferenceEquals(TabBar.Parent, host))
            {
                if (TabBar.Parent is Panel old) old.Children.Remove(TabBar);
                host.Children.Add(TabBar);
            }

            var orient = vertical ? Orientation.Vertical : Orientation.Horizontal;
            TabInner.Orientation = orient;
            TabStrip.Orientation = orient;
            TabBar.Width = vertical ? 190 : double.NaN;
            TabBar.Height = vertical ? double.NaN : 40;
            TabBar.HorizontalAlignment = vertical ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
            TabBar.VerticalAlignment = vertical ? VerticalAlignment.Stretch : (pos == "bottom" ? VerticalAlignment.Bottom : VerticalAlignment.Center);
            TabBar.Margin = pos switch
            {
                "left" => new Thickness(6, 4, 0, 6),
                "right" => new Thickness(0, 4, 6, 6),
                "bottom" => new Thickness(8, 2, 0, 6),
                _ => new Thickness(8, 0, 0, 0)
            };
            TabGrip.Margin = vertical ? new Thickness(0, 0, 0, 6) : new Thickness(0, 0, 6, 0);
            TabGrip.HorizontalAlignment = HorizontalAlignment.Left;
            AddTabBtn.HorizontalAlignment = HorizontalAlignment.Left;
            AddTabBtn.Margin = vertical ? new Thickness(0, 4, 0, 0) : new Thickness(0);

            ApplyTabScale(s);
        }

        void ApplyTabScale(AppSettings s)
        {
            bool top = s.TabPos == "top";
            tabsT.ScaleX = tabsT.ScaleY = s.TabScale;
            capT.ScaleX = capT.ScaleY = top ? s.TabScale : 1;
            double rowH = top ? 40 * s.TabScale : 40;
            RowTabs.Height = new GridLength(rowH);
            var chrome = WindowChrome.GetWindowChrome(this);
            if (chrome != null) chrome.CaptionHeight = rowH;
            LayoutTabs();
            if (edit == EditKind.Size) UpdateTabsHandle();
            PositionSearch();
        }

        void ApplyTiles(AppSettings s)
        {
            tileT.ScaleX = tileT.ScaleY = s.TileScale;
            TilesPanel.MaxWidth = 120 * s.TileScale * 5;
            TilesHost.Margin = new Thickness(0, s.TilesOffset, 0, 30);
            TilesHost.RenderTransform = tilesShift;
            tilesShift.X = s.TilesOffsetX;
        }

        void UpdateTabsHandle()
        {
            string pos = work.TabPos;
            double st = work.TabScale;
            bool v = pos == "left" || pos == "right";
            TabsHandle.Width = v ? 18 : 160;
            TabsHandle.Height = v ? 160 : 18;
            TabsHandlePill.Width = v ? 6 : 80;
            TabsHandlePill.Height = v ? 80 : 6;
            TabsHandle.Cursor = v ? Cursors.SizeWE : Cursors.SizeNS;
            switch (pos)
            {
                case "bottom":
                    TabsHandle.HorizontalAlignment = HorizontalAlignment.Center;
                    TabsHandle.VerticalAlignment = VerticalAlignment.Bottom;
                    TabsHandle.Margin = new Thickness(0, 0, 0, 40 * st + 2);
                    break;
                case "left":
                    TabsHandle.HorizontalAlignment = HorizontalAlignment.Left;
                    TabsHandle.VerticalAlignment = VerticalAlignment.Center;
                    TabsHandle.Margin = new Thickness(190 * st - 6, 0, 0, 0);
                    break;
                case "right":
                    TabsHandle.HorizontalAlignment = HorizontalAlignment.Right;
                    TabsHandle.VerticalAlignment = VerticalAlignment.Center;
                    TabsHandle.Margin = new Thickness(0, 0, 190 * st - 6, 0);
                    break;
                default:
                    TabsHandle.HorizontalAlignment = HorizontalAlignment.Center;
                    TabsHandle.VerticalAlignment = VerticalAlignment.Top;
                    TabsHandle.Margin = new Thickness(0, 40 * st - 14, 0, 0);
                    break;
            }
        }

        // ---------- Режимы «Размер» и «Позиция» ----------
        void EnterEdit(EditKind kind)
        {
            if (split) Unsplit();
            if (current?.View != null) NewTab();   // плитки видны только на стартовой странице
            work = cfg.Clone();
            tilesBackup = new List<Tile>(tiles);
            edit = kind;
            EditBar.Visibility = Visibility.Visible;

            bool size = kind == EditKind.Size, place = kind == EditKind.Place;
            TabsHandle.Visibility = size ? Visibility.Visible : Visibility.Collapsed;
            TilesHandle.Visibility = size ? Visibility.Visible : Visibility.Collapsed;
            TilesMoveHandle.Visibility = place ? Visibility.Visible : Visibility.Collapsed;
            TabGrip.Visibility = place ? Visibility.Visible : Visibility.Collapsed;
            HistoryPreview.Visibility = HistHandle.Visibility = Visibility.Visible;
            ApplyHistory(work);
            search.SetMode(size ? SearchMode.Resize : SearchMode.Move);
            if (size) UpdateTabsHandle();
            LayoutTabs();
            MusicEnterEdit(kind);
        }

        void ExitEdit()
        {
            edit = EditKind.None;
            EditBar.Visibility = Visibility.Collapsed;
            TabsHandle.Visibility = TilesHandle.Visibility = TilesMoveHandle.Visibility = TabGrip.Visibility = Visibility.Collapsed;
            HideZones();
            HistoryPreview.Visibility = HistHandle.Visibility = Visibility.Collapsed;
            search.SetMode(SearchMode.Normal);
            LayoutTabs();
            MusicExitEdit();
        }

        void CancelEdit()
        {
            if (edit == EditKind.None) return;
            ExitEdit();
            ApplyAll(cfg);
            tiles = new List<Tile>(tilesBackup);
            RenderTiles();
        }

        void EditSave_Click(object s, RoutedEventArgs e)
        {
            cfg = work.Clone();
            SaveSettings();
            SaveTiles();
            ExitEdit();
        }

        void EditCancel_Click(object s, RoutedEventArgs e) => CancelEdit();

        // Ручки: вкладки / размер плиток / смещение плиток
        void Handle_Down(object s, MouseButtonEventArgs e)
        {
            dragStartPt = e.GetPosition(RootGrid);
            dragStartVal = s == TabsHandle ? work.TabScale : s == TilesHandle ? work.TileScale
                         : s == HistHandle ? work.HistoryScale : work.TilesOffset;
            dragStartValX = work.TilesOffsetX;
            ((UIElement)s).CaptureMouse();
            e.Handled = true;
        }

        void Handle_Move(object s, MouseEventArgs e)
        {
            if (!((UIElement)s).IsMouseCaptured) return;
            var p = e.GetPosition(RootGrid);
            double dx = p.X - dragStartPt.X, dy = p.Y - dragStartPt.Y;

            if (s == TabsHandle)
            {
                string pos = work.TabPos;
                double delta = pos == "top" ? dy : pos == "bottom" ? -dy : pos == "left" ? dx : -dx;
                double basePx = (pos == "left" || pos == "right") ? 190 : 40;
                work.TabScale = Math.Clamp(dragStartVal + delta / basePx, 1, 2);
                ApplyTabScale(work);
            }
            else if (s == TilesHandle)
            {
                work.TileScale = Math.Clamp(dragStartVal + dy / 150.0, 0.5, 4);
                ApplyTiles(work);
            }
            else if (s == HistHandle)
            {
                work.HistoryScale = Math.Clamp(dragStartVal + dy / 300.0, 0.6, 1.5);
                ApplyHistory(work);
            }
            else
            {
                work.TilesOffset = Math.Clamp(dragStartVal + dy, 0, 600);
                double lim = Math.Max(0, ViewHost.ActualWidth / 2 - 60);
                work.TilesOffsetX = Math.Clamp(dragStartValX + dx, -lim, lim);
                ApplyTiles(work);
            }
        }

        void Handle_Up(object s, MouseButtonEventArgs e) => ((UIElement)s).ReleaseMouseCapture();

        // Ручка переноса вкладок
        void Grip_Down(object s, MouseButtonEventArgs e)
        {
            pendingPos = work.TabPos;
            TabGrip.CaptureMouse();
            e.Handled = true;
        }

        void Grip_Move(object s, MouseEventArgs e)
        {
            if (!TabGrip.IsMouseCaptured) return;
            var p = e.GetPosition(RootGrid);
            double W = RootGrid.ActualWidth, H = RootGrid.ActualHeight;
            double dt = p.Y, db = H - p.Y, dl = p.X, dr = W - p.X;
            double m = Math.Min(Math.Min(dt, db), Math.Min(dl, dr));
            pendingPos = m == dt ? "top" : m == db ? "bottom" : m == dl ? "left" : "right";
            ZoneTop.Visibility = pendingPos == "top" ? Visibility.Visible : Visibility.Collapsed;
            ZoneBottom.Visibility = pendingPos == "bottom" ? Visibility.Visible : Visibility.Collapsed;
            ZoneLeft.Visibility = pendingPos == "left" ? Visibility.Visible : Visibility.Collapsed;
            ZoneRight.Visibility = pendingPos == "right" ? Visibility.Visible : Visibility.Collapsed;
        }

        void Grip_Up(object s, MouseButtonEventArgs e)
        {
            TabGrip.ReleaseMouseCapture();
            HideZones();
            if (pendingPos != null && pendingPos != work.TabPos)
            {
                work.TabPos = pendingPos;
                ApplyPlacement(work);
            }
        }

        void HideZones() =>
            ZoneTop.Visibility = ZoneBottom.Visibility = ZoneLeft.Visibility = ZoneRight.Visibility = Visibility.Collapsed;

        // ---------- Окно поиска ----------
        Point GetOrigin()
        {
            var src = PresentationSource.FromVisual(RootGrid);
            if (src?.CompositionTarget == null) return new Point(Left, Top);
            return src.CompositionTarget.TransformFromDevice.Transform(RootGrid.PointToScreen(new Point(0, 0)));
        }

        void PositionSearchCore()
        {
            if (!IsLoaded || !search.IsVisible) return;
            var o = GetOrigin();
            double W = RootGrid.ActualWidth, H = RootGrid.ActualHeight;
            if (W < 10 || H < 10) return;
            var s = Active;

            double pw = Math.Clamp(W * 0.5, 260, 640);
            pw = Math.Min(pw, Math.Max(120, W - 20));
            search.SetWidth(pw);
            search.UpdateLayout();
            double w = search.ActualWidth, h = search.LayoutHeight;

            double x, y;
            if (s.SearchX == null || s.SearchY == null)
            {
                x = (W - w) / 2;
                y = RowTabs.ActualHeight + 4;
            }
            else
            {
                x = s.SearchX.Value * Math.Max(0, W - w);
                y = s.SearchY.Value * Math.Max(0, H - h);
            }
            x = Math.Clamp(x, 0, Math.Max(0, W - w));
            y = Math.Clamp(y, 0, Math.Max(0, H - h));
            search.Left = o.X + x;
            search.Top = o.Y + y;
        }

        void RecordSearchPos()
        {
            var o = GetOrigin();
            double W = RootGrid.ActualWidth, H = RootGrid.ActualHeight;
            double w = search.ActualWidth, h = search.LayoutHeight;
            double x = search.Left - o.X, y = search.Top - o.Y;
            work.SearchX = W - w > 0 ? Math.Clamp(x / (W - w), 0, 1) : 0.5;
            work.SearchY = H - h > 0 ? Math.Clamp(y / (H - h), 0, 1) : 0;
            PositionSearch();
        }

        // =====================================================================
        //  Прозрачность и тон интерфейса
        // =====================================================================
        void ApplyTransparency(AppSettings s)
        {
            double a = 1 - s.Transparency / 100.0;                 // 0 — прозрачно, 1 — сплошной
            if (Wallpaper.Background != null)
            {
                // выбрана тема: вместо белого/серого цвета показываем обои, а ползунок меняет их прозрачность
                tint.Color = Colors.Transparent;
                Wallpaper.Opacity = a;
                SetTone(false);
                ApplySmall(s);
                return;
            }
            Wallpaper.Opacity = 1;
            Color c = s.BgColor == "white" ? Color.FromRgb(255, 255, 255) : Color.FromRgb(90, 90, 90);
            tint.Color = Color.FromArgb((byte)Math.Round(a * 255), c.R, c.G, c.B);
            SetTone(s.BgColor == "white" && a > 0.45);              // светлый фон — тёмные значки и текст
            ApplySmall(s);
        }

        void SetTone(bool light)
        {
            globalLight = light;
            FillTone(Application.Current.Resources, light);
        }

        static void FillTone(ResourceDictionary r, bool light)
        {
            static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);
            r["Fg"] = new SolidColorBrush(light ? C("#FF1A1A1A") : Colors.White);
            r["FgDim"] = new SolidColorBrush(light ? C("#99000000") : C("#99FFFFFF"));
            r["BtnBg"] = new SolidColorBrush(light ? C("#1A000000") : C("#26FFFFFF"));
            r["BtnHover"] = new SolidColorBrush(light ? C("#33000000") : C("#44FFFFFF"));
            r["BtnPress"] = new SolidColorBrush(light ? C("#4D000000") : C("#66FFFFFF"));
            r["TabSel"] = new SolidColorBrush(light ? C("#2E000000") : C("#40FFFFFF"));
        }

        async void Trans_Click(object s, RoutedEventArgs e)
        {
            transReady = false;
            TransSlider.Value = cfg.Transparency;
            TransValue.Text = cfg.Transparency + "%";
            SmallTransSlider.Value = cfg.SmallTransparency;
            SmallTransValue.Text = cfg.SmallTransparency + "%";
            HighlightBg();
            transReady = true;
            await OpenOverlay(TransPanel, false);
        }

        void TransSlider_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!transReady) return;
            cfg.Transparency = (int)Math.Round(TransSlider.Value);
            TransValue.Text = cfg.Transparency + "%";
            ApplyTransparency(cfg);
        }

        void BgWhite_Click(object s, RoutedEventArgs e) { cfg.BgColor = "white"; HighlightBg(); ApplyTransparency(cfg); }
        void BgGray_Click(object s, RoutedEventArgs e) { cfg.BgColor = "gray"; HighlightBg(); ApplyTransparency(cfg); }

        void HighlightBg()
        {
            var on = new SolidColorBrush(Color.FromArgb(0x77, 255, 255, 255));
            var off = new SolidColorBrush(Color.FromArgb(0x26, 255, 255, 255));
            WhiteBtn.Background = cfg.BgColor == "white" ? on : off;
            GrayBtn.Background = cfg.BgColor == "gray" ? on : off;
        }

        // =====================================================================
        //  Панели поверх окна (со «снимком» сайта: WebView2 всегда выше WPF)
        // =====================================================================
        async Task OpenOverlay(FrameworkElement panel, bool dim)
        {
            if (!overlayOpen)
            {
                overlayOpen = true;
                var shown = ShownTabs();
                var imgs = new[] { SnapshotImg, SnapshotImg2 };
                for (int i = 0; i < shown.Count && i < 2; i++)
                {
                    var v = shown[i].View;
                    if (v?.CoreWebView2 == null || v.Visibility != Visibility.Visible) continue;
                    try
                    {
                        using var ms = new MemoryStream();
                        await v.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms);
                        ms.Position = 0;
                        var bi = new BitmapImage();
                        bi.BeginInit();
                        bi.CacheOption = BitmapCacheOption.OnLoad;
                        bi.StreamSource = ms;
                        bi.EndInit();
                        bi.Freeze();
                        var (h, w) = SlotFor(i);
                        imgs[i].Source = bi;
                        imgs[i].HorizontalAlignment = h == HorizontalAlignment.Stretch ? HorizontalAlignment.Stretch : h;
                        imgs[i].Width = w;
                        imgs[i].Visibility = Visibility.Visible;
                        v.Visibility = Visibility.Collapsed;
                        snapHidden.Add(v);
                        snapshotActive = true;
                    }
                    catch { }
                }
            }
            HideAllPanels();
            panel.Visibility = Visibility.Visible;
            Overlay.Background = dim ? new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0))
                                     : new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
            Overlay.Visibility = Visibility.Visible;
        }

        void CloseOverlay()
        {
            if (!overlayOpen) return;
            if (ThemePanel.Visibility == Visibility.Visible) ApplyTheme(cfg);   // отмена предпросмотра темы
            if (TransPanel.Visibility == Visibility.Visible) SaveSettings();    // прозрачность сохраняется сама
            overlayOpen = false;
            Overlay.Visibility = Visibility.Collapsed;
            HideAllPanels();
            if (snapshotActive)
            {
                snapshotActive = false;
                SnapshotImg.Visibility = SnapshotImg2.Visibility = Visibility.Collapsed;
                SnapshotImg.Source = SnapshotImg2.Source = null;
                snapHidden.Clear();
                ArrangeViews();
            }
        }

        void Overlay_Down(object s, MouseButtonEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, Overlay)) CloseOverlay();
        }

        async void Gear_Click(object s, RoutedEventArgs e)
        {
            if (overlayOpen && SettingsPanel.Visibility == Visibility.Visible) { CloseOverlay(); return; }
            if (edit != EditKind.None) CancelEdit();
            await OpenOverlay(SettingsPanel, true);
        }

        void SizeEdit_Click(object s, RoutedEventArgs e) { CloseOverlay(); EnterEdit(EditKind.Size); }
        void PlaceEdit_Click(object s, RoutedEventArgs e) { CloseOverlay(); EnterEdit(EditKind.Place); }

        // =====================================================================
        //  Тема
        // =====================================================================
        async void Theme_Click(object s, RoutedEventArgs e)
        {
            work = cfg.Clone();
            BuildThemeCards();
            await OpenOverlay(ThemePanel, true);
        }

        void ThemeCancel_Click(object s, RoutedEventArgs e) => CloseOverlay();

        void ThemeSave_Click(object s, RoutedEventArgs e)
        {
            try
            {
                if (work.Theme == "custom" && work.CustomWallpaper != null)
                {
                    Directory.CreateDirectory(DataDir);
                    string dest = Path.Combine(DataDir, "wallpaper" + Path.GetExtension(work.CustomWallpaper));
                    if (!string.Equals(work.CustomWallpaper, dest, StringComparison.OrdinalIgnoreCase))
                        File.Copy(work.CustomWallpaper, dest, true);
                    work.CustomWallpaper = dest;
                }
            }
            catch { }
            cfg.Theme = work.Theme;
            cfg.CustomWallpaper = work.CustomWallpaper;
            SaveSettings();
            ThemePanel.Visibility = Visibility.Collapsed;   // чтобы CloseOverlay не откатил тему
            CloseOverlay();
        }

        void BuildThemeCards()
        {
            ThemeList.Children.Clear();

            void Add(string id, string label, Brush swatch, UIElement? inner = null)
            {
                bool selected = work.Theme == id;
                var sw = new Border { Width = 56, Height = 40, CornerRadius = new CornerRadius(8), Background = swatch, Child = inner };
                var sp = new StackPanel();
                sp.Children.Add(sw);
                sp.Children.Add(new TextBlock
                {
                    Text = label, FontSize = 12, Foreground = Brushes.White,
                    Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Center
                });
                var btn = new Button
                {
                    Content = sp, Width = 84, Height = 84, Margin = new Thickness(5),
                    Style = (Style)FindResource("PnlBtn"),
                    Background = new SolidColorBrush(selected ? Color.FromArgb(0x66, 255, 255, 255) : Color.FromArgb(0x26, 255, 255, 255))
                };
                btn.Click += (_, _) => PickTheme(id);
                ThemeList.Children.Add(btn);
            }

            Add("default", "Обычная", new LinearGradientBrush(Color.FromArgb(150, 200, 210, 230), Color.FromArgb(60, 120, 130, 150), 90));
            Add("glass", "Стекло", Wallpapers.Glass);
            Add("beach", "Пляж", Wallpapers.Beach);
            Add("sea", "Море", Wallpapers.Sea);
            Add("custom", work.Theme == "custom" ? "Своя" : "Свою",
                new SolidColorBrush(Color.FromArgb(50, 255, 255, 255)),
                new TextBlock { Text = "+", FontSize = 24, Foreground = Brushes.White,
                                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        }

        void PickTheme(string id)
        {
            if (id == "custom")
            {
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "Выберите обои",
                    Filter = "Обои и живые обои (GIF)|*.jpg;*.jpeg;*.png;*.bmp;*.gif|Все файлы|*.*"
                };
                if (dlg.ShowDialog() != true) return;
                work.CustomWallpaper = dlg.FileName;
            }
            work.Theme = id;
            ApplyTheme(work);
            BuildThemeCards();
        }

        void ApplyTheme(AppSettings s)
        {
            Brush? b = null;
            StopGif();
            bool glass = s.Theme == "glass";
            WallpaperNoise.Background = glass ? Wallpapers.Noise : null;
            WallpaperNoise.Visibility = glass ? Visibility.Visible : Visibility.Collapsed;
            switch (s.Theme)
            {
                case "glass": b = Wallpapers.Glass; break;
                case "beach": b = Wallpapers.Beach; break;
                case "sea": b = Wallpapers.Sea; break;
                case "custom":
                    try
                    {
                        if (s.CustomWallpaper != null && File.Exists(s.CustomWallpaper) &&
                            string.Equals(Path.GetExtension(s.CustomWallpaper), ".gif", StringComparison.OrdinalIgnoreCase))
                        {
                            if (StartGif(s.CustomWallpaper)) { b = Brushes.Transparent; break; }
                        }
                        if (s.CustomWallpaper != null && File.Exists(s.CustomWallpaper))
                            b = new ImageBrush(LoadImage(s.CustomWallpaper, 1920)) { Stretch = Stretch.UniformToFill };
                    }
                    catch { }
                    break;
            }
            Wallpaper.Background = b;
            ApplyTransparency(s);
        }

        static BitmapImage LoadImage(string path, int decodeWidth)
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.DecodePixelWidth = decodeWidth;
            bi.UriSource = new Uri(path);
            bi.EndInit();
            bi.Freeze();
            return bi;
        }

        // =====================================================================
        //  Расширения
        // =====================================================================
        async Task<CoreWebView2Profile> GetProfile()
        {
            foreach (var t in tabs)
            {
                var c = t.View?.CoreWebView2;
                if (c != null) return c.Profile;
            }
            if (helper == null)
            {
                helper = new WebView2 { Visibility = Visibility.Collapsed };
                ViewHost.Children.Add(helper);
                await helper.EnsureCoreWebView2Async(env);
            }
            return helper.CoreWebView2.Profile;
        }

        async void Ext_Click(object s, RoutedEventArgs e)
        {
            if (overlayOpen && ExtPanel.Visibility == Visibility.Visible) { CloseOverlay(); return; }
            if (edit != EditKind.None) CancelEdit();
            await OpenOverlay(ExtPanel, false);
            await RefreshExtensions();
        }

        async Task RefreshExtensions()
        {
            ExtList.Children.Clear();
            try
            {
                var p = await GetProfile();
                var list = await p.GetBrowserExtensionsAsync();
                if (list.Count == 0)
                {
                    ExtList.Children.Add(new TextBlock { Text = "Пока ничего не установлено", Foreground = new SolidColorBrush(Color.FromArgb(0xAA, 255, 255, 255)) });
                    return;
                }
                foreach (var x in list) ExtList.Children.Add(MakeExtRow(x));
            }
            catch (Exception ex) { ExtStatus.Text = "Не удалось получить список: " + ex.Message; }
        }

        UIElement MakeExtRow(CoreWebView2BrowserExtension x)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            row.Children.Add(new TextBlock
            {
                Text = x.Name, VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0)
            });

            var toggle = new Button
            {
                Content = x.IsEnabled ? "Вкл" : "Выкл", Width = 54, Height = 30,
                Style = (Style)FindResource("PnlBtn"),
                Background = new SolidColorBrush(x.IsEnabled ? Color.FromArgb(0x99, 60, 170, 90) : Color.FromArgb(0x33, 255, 255, 255))
            };
            toggle.Click += async (_, _) =>
            {
                try { await x.EnableAsync(!x.IsEnabled); } catch (Exception ex) { ExtStatus.Text = ex.Message; }
                await RefreshExtensions();
            };
            Grid.SetColumn(toggle, 1);
            row.Children.Add(toggle);

            var del = new Button { Content = "✕", FontSize = 11, Width = 30, Height = 30, Margin = new Thickness(6, 0, 0, 0), Style = (Style)FindResource("PnlBtn") };
            del.Click += async (_, _) =>
            {
                try { await x.RemoveAsync(); } catch (Exception ex) { ExtStatus.Text = ex.Message; }
                await RefreshExtensions();
            };
            Grid.SetColumn(del, 2);
            row.Children.Add(del);
            return row;
        }

        async void ExtAdd_Click(object s, RoutedEventArgs e)
        {
            var matches = Regex.Matches(ExtLink.Text, @"\b[a-p]{32}\b");
            if (matches.Count == 0)
            {
                ExtStatus.Text = "Вставьте ссылку на страницу расширения из Chrome Web Store.";
                return;
            }
            string id = matches[matches.Count - 1].Value;
            ExtStatus.Text = "Скачиваю...";
            try
            {
                await InstallCrx(id);
                ExtStatus.Text = lastCrxVerified ? "Готово! SHA-256 проверен."
                                                 : "Готово. Сервер не прислал SHA-256, сумма не проверена.";
                ExtLink.Text = "";
                await RefreshExtensions();
            }
            catch (Exception ex) { ExtStatus.Text = "Ошибка: " + ex.Message; }
        }

        // Скачивает расширение из Chrome Web Store, распаковывает и подключает к профилю
        async Task InstallCrx(string id)
        {
            byte[] data;
            var info = await QueryCrx(id, "0.0.0.0");
            if (info != null) data = await FetchCrx(info);   // с проверкой SHA-256
            else
            {
                lastCrxVerified = false;
                string url = "https://clients2.google.com/service/update2/crx?response=redirect&prodversion=130.0.0.0" +
                             "&acceptformat=crx2,crx3&x=id%3D" + id + "%26installsource%3Dondemand%26uc";
                data = await http.GetByteArrayAsync(url);
            }
            await InstallCrxData(id, data);
        }

        static int CrxZipOffset(byte[] d)
        {
            if (d.Length < 16 || d[0] != 'C' || d[1] != 'r' || d[2] != '2' || d[3] != '4')
                throw new InvalidDataException("Это не файл расширения");
            uint ver = BitConverter.ToUInt32(d, 4);
            if (ver == 3) return 12 + (int)BitConverter.ToUInt32(d, 8);
            if (ver == 2) return 16 + (int)BitConverter.ToUInt32(d, 8) + (int)BitConverter.ToUInt32(d, 12);
            throw new InvalidDataException("Неизвестная версия CRX");
        }

        async void ExtFolder_Click(object s, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Папка с распакованным расширением" };
            if (dlg.ShowDialog() != true) return;
            if (!ConfirmLocalExtension(dlg.FolderName)) { ExtStatus.Text = "Установка отменена."; return; }
            try
            {
                var p = await GetProfile();
                await p.AddBrowserExtensionAsync(dlg.FolderName);
                ExtStatus.Text = "Готово!";
                await RefreshExtensions();
            }
            catch (Exception ex) { ExtStatus.Text = "Ошибка: " + ex.Message; }
        }

        void ExtStore_Click(object s, RoutedEventArgs e)
        {
            CloseOverlay();
            NewTab("https://chromewebstore.google.com/");
        }

        // =====================================================================
        //  Вкладки
        // =====================================================================
        BrowserTab CreateTab()
        {
            var tab = new BrowserTab();

            tab.TitleText = new TextBlock
            {
                Text = "Новая вкладка",
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 4, 0)
            };
            tab.TitleText.SetResourceReference(TextBlock.ForegroundProperty, "Fg");

            var xIcon = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M0,0 L8,8 M8,0 L0,8"), StrokeThickness = 1.3,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
            };
            xIcon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Fg");
            var close = new Button
            {
                Width = 22, Height = 22, Margin = new Thickness(0, 0, 5, 0),
                Style = (Style)FindResource("SqBtn"), Content = xIcon
            };
            close.Click += (_, _) => CloseTab(tab);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(tab.TitleText);
            Grid.SetColumn(close, 1);
            grid.Children.Add(close);

            tab.Header = new Border
            {
                Height = 32, Width = 170, CornerRadius = new CornerRadius(10),
                Margin = new Thickness(0, 0, 4, 0), Background = Brushes.Transparent,
                Child = grid, Cursor = Cursors.Hand
            };
            WindowChrome.SetIsHitTestVisibleInChrome(tab.Header, true);
            tab.Header.MouseLeftButtonDown += (_, _) => Select(tab);
            tab.Header.MouseDown += (_, ev) => { if (ev.ChangedButton == MouseButton.Middle) CloseTab(tab); };

            HookTabDrag(tab);

            tabs.Add(tab);
            TabStrip.Children.Add(tab.Header);
            if (!restoring) TabIn(tab.Header);
            LayoutTabs();
            return tab;
        }

        BrowserTab NewTab(string? url = null)
        {
            var tab = CreateTab();
            Select(tab);
            if (url != null) _ = Navigate(tab, url);
            return tab;
        }

        void CloseTab(BrowserTab tab)
        {
            int i = tabs.IndexOf(tab);
            if (i < 0) return;
            bool wasCurrent = current == tab;
            tabs.Remove(tab);
            RemoveHeader(tab.Header);
            if (tab.View != null)
            {
                ViewHost.Children.Remove(tab.View);
                tab.View.Dispose();
            }
            if (tabs.Count == 0) { Close(); return; }

            BrowserTab? target = null;
            if (split)
            {
                int p = Array.IndexOf(panes, tab);
                if (p >= 0)
                {
                    var spare = tabs.FirstOrDefault(t => Array.IndexOf(panes, t) < 0);
                    if (spare != null)
                    {
                        panes[p] = spare;
                        if (wasCurrent) target = spare;
                    }
                    else
                    {
                        var other = panes[1 - p]!;
                        split = false;
                        panes[0] = panes[1] = null;
                        UpdateSplitButton();
                        if (wasCurrent) target = other; else current = other;
                    }
                }
            }
            if (wasCurrent)
            {
                target ??= tabs[Math.Min(i, tabs.Count - 1)];
                current = null;
                Select(target);
            }
            RefreshTabSel();
            ArrangeViews();
            LayoutTabs();
            SaveSessionSoon();
        }

        void LayoutTabs()
        {
            if (tabs.Count == 0) return;
            string pos = Active.TabPos;
            bool vertical = pos == "left" || pos == "right";
            double scale = Math.Max(1, tabsT.ScaleX);

            double w = 170;
            if (!vertical)
            {
                double reserved = pos == "top" ? 330 : 120;
                double avail = Math.Max(120, ActualWidth / scale - reserved);
                w = Math.Clamp(avail / tabs.Count - 4, cfg.Mode == "quality" ? 30 : 60, 170);
            }

            foreach (var t in tabs)
            {
                t.Header.Height = 32;
                if (vertical)
                {
                    t.Header.Width = double.NaN;
                    t.Header.HorizontalAlignment = HorizontalAlignment.Stretch;
                    t.Header.Margin = new Thickness(0, 0, 0, 4);
                }
                else
                {
                    t.Header.Width = w;
                    t.Header.HorizontalAlignment = HorizontalAlignment.Left;
                    t.Header.Margin = new Thickness(0, 0, 4, 0);
                }
            }
        }

        void Select(BrowserTab tab)
        {
            CloseOverlay();
            if (split)
            {
                int p = Array.IndexOf(panes, tab);
                if (p >= 0) activePane = p;
                else panes[activePane] = tab;
            }
            current = tab;
            RefreshTabSel();
            ShowView(tab);
            SaveSessionSoon();
        }

        void ShowView(BrowserTab tab)
        {
            ArrangeViews();
            SyncSearch();
            UpdateNav();
            UpdateMusicVisibility();
        }

        async Task EnsureView(BrowserTab tab)
        {
            if (tab.View != null) return;
            var v = new WebView2 { Visibility = Visibility.Collapsed };
            tab.View = v;
            ViewHost.Children.Add(v);
            await v.EnsureCoreWebView2Async(env);

            var c = v.CoreWebView2;
            c.Settings.IsStatusBarEnabled = false;
            ApplyPasswordSettings(c);
            c.DownloadStarting += (_, e) => OnDownloadStarting(e);
            c.NavigationStarting += (_, a) => CheckNavigation(tab, a);

            v.GotFocus += (_, _) => Dispatcher.BeginInvoke(new Action(() => ViewFocused(tab)));
            c.SourceChanged += (_, _) =>
            {
                tab.LastUrl = c.Source;
                if (tab == current) search.Text = v.Source?.ToString() ?? "";
                SaveSessionSoon();
            };
            c.NavigationCompleted += (_, a) =>
            {
                if (a.IsSuccess) AddHistory(c.Source, c.DocumentTitle);
            };
            c.DocumentTitleChanged += (_, _) =>
            {
                tab.TitleText.Text = c.DocumentTitle;
                UpdateHistoryTitle(c.Source, c.DocumentTitle);
                SaveSessionSoon();
            };
            c.HistoryChanged += (_, _) => { if (tab == current) UpdateNav(); };
            c.NewWindowRequested += (_, e) => { e.Handled = true; NewTab(e.Uri); };
            await ApplyFingerprint(tab);
            ArrangeViews();
        }

        async Task Navigate(BrowserTab tab, string input)
        {
            string url = Normalize(input);
            tab.PendingUrl = null;
            tab.LastUrl = url;
            tab.AllowedFile = url.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ? url : null;
            await EnsureView(tab);
            tab.View!.CoreWebView2.Navigate(url);
            if (tab == current) ShowView(tab);
        }

        static string Normalize(string s)
        {
            s = s.Trim();
            if (s.Length == 0) return "about:blank";
            if (Uri.TryCreate(s, UriKind.Absolute, out var u) &&
                (u.Scheme == "http" || u.Scheme == "https" || u.Scheme == "file" || u.Scheme == "about"))
                return s;
            if (!s.Contains(' ') && (s.Contains('.') || s.StartsWith("localhost")))
                return "https://" + s;
            return SearchUrl + Uri.EscapeDataString(s);
        }

        void UpdateNav()
        {
            var c = current?.View?.CoreWebView2;
            BackBtn.IsEnabled = c?.CanGoBack ?? false;
            FwdBtn.IsEnabled = c?.CanGoForward ?? false;
        }

        // =====================================================================
        //  Плитки сайтов
        // =====================================================================
        void LoadTiles()
        {
            try
            {
                if (File.Exists(TilesFile))
                    tiles = JsonSerializer.Deserialize<List<Tile>>(SecureFile.Read(TilesFile)) ?? new();
                else
                    tiles = new()
                    {
                        new Tile("YouTube", "https://www.youtube.com"),
                        new Tile("Wikipedia", "https://ru.wikipedia.org"),
                        new Tile("GitHub", "https://github.com"),
                        new Tile("Twitch", "https://www.twitch.tv"),
                    };
            }
            catch { tiles = new(); }

            // Twitch добавляется один раз (если пользователь его удалит — он не вернётся)
            if (!cfg.TwitchAdded)
            {
                cfg.TwitchAdded = true;
                if (!tiles.Any(x => x.Url.Contains("twitch.tv", StringComparison.OrdinalIgnoreCase)))
                    tiles.Add(new Tile("Twitch", "https://www.twitch.tv"));
                SaveSettings();
                SaveTiles();
            }
        }

        void SaveTiles()
        {
            try
            {
                Directory.CreateDirectory(DataDir);
                SecureFile.Write(TilesFile, JsonSerializer.Serialize(tiles));
            }
            catch { }
        }

        void RenderTiles()
        {
            TilesPanel.Children.Clear();
            foreach (var t in tiles) TilesPanel.Children.Add(MakeTile(t));

            var plus = new TextBlock { Text = "+", FontSize = 34 };
            plus.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
            var add = new Button
            {
                Content = plus, Width = 104, Height = 104, Margin = new Thickness(8),
                Style = (Style)FindResource("TileBtn"), LayoutTransform = tileT
            };
            add.Click += (_, _) =>
            {
                var t = AskTile();
                if (t != null) { tiles.Add(t); if (edit == EditKind.None) SaveTiles(); RenderTiles(); }
            };
            TilesPanel.Children.Add(add);
        }

        Button MakeTile(Tile t)
        {
            FrameworkElement iconElement;
            TextBlock? letter = null;

            if (t.Icon != null && File.Exists(t.Icon))
            {
                // своя иконка (квадратная картинка)
                iconElement = new Border
                {
                    Width = 48, Height = 48, CornerRadius = new CornerRadius(10),
                    Background = new ImageBrush(LoadImage(t.Icon, 128)) { Stretch = Stretch.UniformToFill }
                };
            }
            else
            {
                letter = new TextBlock
                {
                    Text = (t.Name.Length > 0 ? char.ToUpper(t.Name[0]) : '?').ToString(),
                    FontSize = 26,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                };
                letter.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
                var icon = new Image { Width = 32, Height = 32 };
                try
                {
                    string host = new Uri(Normalize(t.Url)).Host;
                    string cached = FaviconPath(host);
                    if (File.Exists(cached))
                    {
                        icon.Source = LoadImage(cached, 64);   // значок уже сохранён на диске
                        letter.Visibility = Visibility.Collapsed;
                    }
                    else _ = FetchFavicon(host, icon, letter);
                }
                catch { }
                var box = new Grid { Width = 44, Height = 44 };
                box.Children.Add(letter);
                box.Children.Add(icon);
                iconElement = box;
            }

            var label = new TextBlock
            {
                Text = t.Name, FontSize = 12,
                Margin = new Thickness(6, 6, 6, 0), MaxWidth = 92,
                TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Fg");

            var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            iconElement.HorizontalAlignment = HorizontalAlignment.Center;
            panel.Children.Add(iconElement);
            panel.Children.Add(label);

            var btn = new Button
            {
                Content = panel, Width = 104, Height = 104, Margin = new Thickness(8),
                Style = (Style)FindResource("TileBtn"), LayoutTransform = tileT, AllowDrop = true
            };
            btn.Click += (_, _) =>
            {
                if (edit != EditKind.None) return;
                if (current != null) _ = Navigate(current, t.Url);
            };

            // перетаскивание для смены мест (в режимах «Размер» и «Позиция»)
            btn.PreviewMouseLeftButtonDown += (_, e) => tileDragStart = e.GetPosition(null);
            btn.PreviewMouseMove += (_, e) =>
            {
                if (edit == EditKind.None || e.LeftButton != MouseButtonState.Pressed) return;
                var p = e.GetPosition(null);
                if (Math.Abs(p.X - tileDragStart.X) > 6 || Math.Abs(p.Y - tileDragStart.Y) > 6)
                    DragDrop.DoDragDrop(btn, new DataObject("lbtile", t), DragDropEffects.Move);
            };
            btn.Drop += (_, e) =>
            {
                if (e.Data.GetData("lbtile") is Tile dragged && !ReferenceEquals(dragged, t))
                {
                    int from = tiles.IndexOf(dragged), to = tiles.IndexOf(t);
                    if (from < 0 || to < 0) return;
                    tiles.RemoveAt(from);
                    tiles.Insert(to, dragged);
                    RenderTiles();
                }
            };

            // правая кнопка: изменить иконку / удалить
            var menu = new ContextMenu();
            var chIcon = new MenuItem { Header = "Изменить иконку" };
            chIcon.Click += (_, _) =>
            {
                var path = PickIcon(this);
                if (path == null) return;
                int idx = tiles.IndexOf(t);
                if (idx < 0) return;
                tiles[idx] = t with { Icon = path };
                if (edit == EditKind.None) SaveTiles();
                RenderTiles();
            };
            var del = new MenuItem { Header = "Удалить" };
            del.Click += (_, _) => { tiles.Remove(t); if (edit == EditKind.None) SaveTiles(); RenderTiles(); };
            menu.Items.Add(chIcon);
            menu.Items.Add(del);
            btn.ContextMenu = menu;
            return btn;
        }

        // Выбор квадратной картинки через проводник
        string? PickIcon(Window owner)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Выберите картинку для иконки",
                Filter = "Изображения|*.png;*.jpg;*.jpeg;*.bmp|Все файлы|*.*"
            };
            if (dlg.ShowDialog() != true) return null;
            try
            {
                var f = BitmapFrame.Create(new Uri(dlg.FileName), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                if (f.PixelWidth != f.PixelHeight)
                {
                    MessageBox.Show(owner,
                        $"Нужна квадратная картинка: ширина и высота в пикселях должны быть одинаковыми (сейчас {f.PixelWidth}×{f.PixelHeight}).",
                        "Иконка", MessageBoxButton.OK, MessageBoxImage.Information);
                    return null;
                }
                string dir = Path.Combine(DataDir, "icons");
                Directory.CreateDirectory(dir);
                string dest = Path.Combine(dir, Guid.NewGuid().ToString("N") + Path.GetExtension(dlg.FileName));
                File.Copy(dlg.FileName, dest, true);
                return dest;
            }
            catch
            {
                MessageBox.Show(owner, "Не удалось открыть эту картинку.", "Иконка", MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }
        }

        Tile? AskTile()
        {
            var w = new Window
            {
                Title = "Добавить сайт", Width = 340, Height = 410, Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                Background = new SolidColorBrush(Color.FromRgb(32, 32, 32)), Foreground = Brushes.White
            };
            var name = new TextBox { Style = (Style)FindResource("InputBox"), Height = 32, Margin = new Thickness(0, 0, 0, 12) };
            var url = new TextBox { Style = (Style)FindResource("InputBox"), Height = 32, Margin = new Thickness(0, 0, 0, 12) };

            string? icon = null;
            var iconBtn = new Button
            {
                Width = 76, Height = 76, HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 16), Style = (Style)FindResource("PnlBtn"),
                Content = new TextBlock { Text = "+", FontSize = 34, Foreground = Brushes.White }
            };
            iconBtn.Click += (_, _) =>
            {
                var p = PickIcon(w);
                if (p == null) return;
                icon = p;
                iconBtn.Content = new Border
                {
                    Width = 62, Height = 62, CornerRadius = new CornerRadius(10),
                    Background = new ImageBrush(LoadImage(p, 128)) { Stretch = Stretch.UniformToFill }
                };
            };

            var ok = new Button
            {
                Content = "Добавить", Height = 36, IsDefault = true,
                Style = (Style)FindResource("PnlBtn"), Background = new SolidColorBrush(Color.FromRgb(60, 60, 60))
            };

            Tile? result = null;
            ok.Click += (_, _) =>
            {
                if (url.Text.Trim().Length == 0) return;
                string full = Normalize(url.Text);
                string n = name.Text.Trim();
                if (n.Length == 0) { try { n = new Uri(full).Host.Replace("www.", ""); } catch { n = "Сайт"; } }
                result = new Tile(n, full, icon);
                w.Close();
            };

            var sp = new StackPanel { Margin = new Thickness(18) };
            sp.Children.Add(new TextBlock { Text = "Название", Margin = new Thickness(0, 0, 0, 4) });
            sp.Children.Add(name);
            sp.Children.Add(new TextBlock { Text = "Адрес сайта (например, youtube.com)", Margin = new Thickness(0, 0, 0, 4) });
            sp.Children.Add(url);
            sp.Children.Add(new TextBlock { Text = "Иконка (квадратная картинка, необязательно)", Margin = new Thickness(0, 0, 0, 4) });
            sp.Children.Add(iconBtn);
            sp.Children.Add(ok);
            w.Content = sp;
            w.Loaded += (_, _) => name.Focus();
            w.ShowDialog();
            return result;
        }

        // =====================================================================
        //  Прочие обработчики
        // =====================================================================
        void NewTab_Click(object s, RoutedEventArgs e) => NewTab();
        void Min_Click(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        void Max_Click(object s, RoutedEventArgs e) =>
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        void Close_Click(object s, RoutedEventArgs e) => Close();

        void Back_Click(object s, RoutedEventArgs e) { if (current?.View?.CoreWebView2?.CanGoBack == true) current.View.CoreWebView2.GoBack(); }
        void Fwd_Click(object s, RoutedEventArgs e) { if (current?.View?.CoreWebView2?.CanGoForward == true) current.View.CoreWebView2.GoForward(); }
        void Reload_Click(object s, RoutedEventArgs e) => current?.View?.CoreWebView2?.Reload();

        void Window_PreviewKeyDown(object s, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (overlayOpen) CloseOverlay(); else CancelEdit();
                return;
            }
            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (e.Key == Key.T) { NewTab(); e.Handled = true; }
                else if (e.Key == Key.W && current != null) { CloseTab(current); e.Handled = true; }
                else if (e.Key == Key.L) { search.FocusBox(); e.Handled = true; }
                else if (e.Key == Key.R) { Reload_Click(s, e); e.Handled = true; }
            }
            else if (e.Key == Key.F5) { Reload_Click(s, e); e.Handled = true; }
        }
    }

    // =========================================================================
    //  Встроенные обои, нарисованные кодом (файлы не нужны)
    // =========================================================================
    public static class Wallpapers
    {
        static Brush? sea, beach, glass, noise;
        public static Brush Glass => glass ??= MakeGlass();
        public static Brush Noise => noise ??= MakeNoise();
        public static Brush Sea => sea ??= MakeSea();
        public static Brush Beach => beach ??= MakeBeach();

        static LinearGradientBrush Grad(Color a, Color b)
        {
            var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            g.GradientStops.Add(new GradientStop(a, 0));
            g.GradientStops.Add(new GradientStop(b, 1));
            return g;
        }

        static Drawing Band(double y, double h, Brush b) =>
            new GeometryDrawing(b, null, new RectangleGeometry(new System.Windows.Rect(0, y, 1600, h)));

        static Drawing Wave(double y, double amp, Color c)
        {
            var sg = new StreamGeometry();
            using (var ctx = sg.Open())
            {
                ctx.BeginFigure(new Point(0, y), true, true);
                for (int x = 0; x < 1600; x += 200)
                    ctx.BezierTo(new Point(x + 50, y - amp), new Point(x + 150, y + amp), new Point(x + 200, y), true, false);
                ctx.LineTo(new Point(1600, 900), true, false);
                ctx.LineTo(new Point(0, 900), true, false);
            }
            sg.Freeze();
            return new GeometryDrawing(new SolidColorBrush(c), null, sg);
        }

        static Brush Wrap(DrawingGroup g)
        {
            var b = new DrawingBrush(g)
            {
                Stretch = Stretch.UniformToFill,
                Viewbox = new System.Windows.Rect(0, 0, 1600, 900),
                ViewboxUnits = BrushMappingMode.Absolute
            };
            b.Freeze();
            return b;
        }

        static Drawing Sheen(System.Windows.Point[] pts, byte alpha)
        {
            var sg = new StreamGeometry();
            using (var ctx = sg.Open())
            {
                ctx.BeginFigure(pts[0], true, true);
                for (int i = 1; i < pts.Length; i++) ctx.LineTo(pts[i], true, false);
            }
            sg.Freeze();
            var br = new LinearGradientBrush(Color.FromArgb(alpha, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 0);
            return new GeometryDrawing(br, null, sg);
        }

        // Матовое стекло: приглушённый сине-серый градиент, мягкие блики; зерно добавляется отдельным слоем
        static Brush MakeGlass()
        {
            var g = new DrawingGroup();
            g.Children.Add(Band(0, 900, Grad(Color.FromArgb(0xD0, 178, 192, 212), Color.FromArgb(0xD0, 108, 124, 148))));
            g.Children.Add(Sheen(new[] { new Point(0, 0), new Point(760, 0), new Point(330, 900), new Point(0, 900) }, 0x34));
            g.Children.Add(Sheen(new[] { new Point(1100, 0), new Point(1600, 0), new Point(1600, 900), new Point(840, 900) }, 0x22));
            return Wrap(g);
        }

        static Brush MakeNoise()
        {
            const int n = 128;
            var px = new byte[n * n * 4];
            var rnd = new Random(7);
            for (int i = 0; i < n * n; i++)
            {
                int v = rnd.Next(0, 256), a = rnd.Next(10, 34);
                byte pm = (byte)(v * a / 255);
                px[i * 4] = pm; px[i * 4 + 1] = pm; px[i * 4 + 2] = pm; px[i * 4 + 3] = (byte)a;
            }
            var bmp = System.Windows.Media.Imaging.BitmapSource.Create(n, n, 96, 96, PixelFormats.Pbgra32, null, px, n * 4);
            bmp.Freeze();
            var b = new ImageBrush(bmp)
            {
                TileMode = TileMode.Tile, Stretch = Stretch.Fill,
                ViewportUnits = BrushMappingMode.Absolute, Viewport = new System.Windows.Rect(0, 0, n, n)
            };
            b.Freeze();
            return b;
        }

        static Brush MakeSea()
        {
            var g = new DrawingGroup();
            g.Children.Add(Band(0, 900, Grad(Color.FromRgb(6, 40, 74), Color.FromRgb(27, 143, 181))));
            double[] ys = { 260, 380, 500, 620, 740 };
            for (int i = 0; i < ys.Length; i++)
                g.Children.Add(Wave(ys[i], 26 + i * 4, Color.FromArgb((byte)(38 + i * 6), 120, 220, 240)));
            return Wrap(g);
        }

        static Brush MakeBeach()
        {
            var g = new DrawingGroup();
            g.Children.Add(Band(0, 560, Grad(Color.FromRgb(110, 193, 228), Color.FromRgb(251, 227, 176))));
            g.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(255, 244, 200)), null,
                new EllipseGeometry(new Point(1250, 250), 95, 95)));
            g.Children.Add(Band(520, 220, Grad(Color.FromRgb(31, 163, 199), Color.FromRgb(92, 200, 221))));
            g.Children.Add(Wave(690, 16, Color.FromArgb(190, 255, 255, 255)));
            g.Children.Add(Wave(710, 22, Color.FromRgb(241, 213, 154)));
            g.Children.Add(Band(780, 120, new SolidColorBrush(Color.FromRgb(235, 201, 135))));
            return Wrap(g);
        }
    }
}
