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
    public record Tile(string Name, string Url);

    public class AppSettings
    {
        public double TabRowHeight { get; set; } = 40;    // 40..80 (до 2x)
        public double ToolbarHeight { get; set; } = 46;   // 32..84
        public double TileScale { get; set; } = 1;        // 0.5..4
        public string Theme { get; set; } = "default";    // default | beach | sea | custom
        public string? CustomWallpaper { get; set; }

        public AppSettings Clone() => new()
        {
            TabRowHeight = TabRowHeight, ToolbarHeight = ToolbarHeight, TileScale = TileScale,
            Theme = Theme, CustomWallpaper = CustomWallpaper
        };
    }

    public class BrowserTab
    {
        public WebView2? View;
        public Border Header = null!;
        public TextBlock TitleText = null!;
    }

    public partial class MainWindow : Window
    {
        const string SearchUrl = "https://www.google.com/search?q=";

        static readonly string DataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LiteBrowser");
        static readonly string TilesFile = Path.Combine(DataDir, "tiles.json");
        static readonly string SettingsFile = Path.Combine(DataDir, "settings.json");
        static readonly HttpClient http = new();

        CoreWebView2Environment? env;
        WebView2? helper;                       // скрытый WebView, если нужен профиль без открытых сайтов
        readonly List<BrowserTab> tabs = new();
        BrowserTab? current;
        List<Tile> tiles = new();
        List<Tile> tilesBackup = new();

        AppSettings cfg = new();                // сохранённые настройки
        AppSettings work = new();               // редактируемые (предпросмотр)
        bool editMode, overlayOpen, snapshotActive;

        readonly ScaleTransform tabsT = new(1, 1), barT = new(1, 1), tileT = new(1, 1);
        double dragStartY, dragStartVal;
        Point tileDragStart;

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        public MainWindow()
        {
            InitializeComponent();
            TabsRow.LayoutTransform = tabsT;
            BarGrid.LayoutTransform = barT;

            LoadSettings();
            LoadTiles();
            RenderTiles();
            ApplyLayout(cfg);
            ApplyTheme(cfg);

            Loaded += OnLoaded;
            SizeChanged += (_, _) => LayoutTabs();
            StateChanged += (_, _) =>
                RootGrid.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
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
            var opts = new CoreWebView2EnvironmentOptions
            {
                AdditionalBrowserArguments =
                    "--enable-low-end-device-mode --disable-background-networking " +
                    "--renderer-process-limit=4 --js-flags=--max-old-space-size=192",
                AreBrowserExtensionsEnabled = true
            };
            env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(DataDir, "profile"), opts);
            NewTab();
        }

        // =====================================================================
        //  Настройки: размеры
        // =====================================================================
        void LoadSettings()
        {
            try
            {
                if (File.Exists(SettingsFile))
                    cfg = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsFile)) ?? new();
            }
            catch { cfg = new(); }
            cfg.TabRowHeight = Math.Clamp(cfg.TabRowHeight, 40, 80);
            cfg.ToolbarHeight = Math.Clamp(cfg.ToolbarHeight, 32, 84);
            cfg.TileScale = Math.Clamp(cfg.TileScale, 0.5, 4);
        }

        void SaveSettings()
        {
            try
            {
                Directory.CreateDirectory(DataDir);
                File.WriteAllText(SettingsFile, JsonSerializer.Serialize(cfg));
            }
            catch { }
        }

        void ApplyLayout(AppSettings s)
        {
            double st = s.TabRowHeight / 40.0, sb = s.ToolbarHeight / 46.0;
            tabsT.ScaleX = tabsT.ScaleY = st;
            barT.ScaleX = barT.ScaleY = sb;
            tileT.ScaleX = tileT.ScaleY = s.TileScale;

            RowTabs.Height = new GridLength(s.TabRowHeight);
            RowBar.Height = new GridLength(s.ToolbarHeight);
            var chrome = WindowChrome.GetWindowChrome(this);
            if (chrome != null) chrome.CaptionHeight = s.TabRowHeight;

            TilesPanel.MaxWidth = 120 * s.TileScale * 5;
            LayoutTabs();
        }

        // ---- режим «Размер, место» ----
        void EnterEdit()
        {
            if (current?.View != null) NewTab();   // плитки видны только на стартовой странице
            work = cfg.Clone();
            tilesBackup = new List<Tile>(tiles);
            editMode = true;
            EditBar.Visibility = Visibility.Visible;
            TabsHandle.Visibility = BarHandle.Visibility = TilesHandle.Visibility = Visibility.Visible;
        }

        void ExitEdit()
        {
            editMode = false;
            EditBar.Visibility = Visibility.Collapsed;
            TabsHandle.Visibility = BarHandle.Visibility = TilesHandle.Visibility = Visibility.Collapsed;
        }

        void CancelEdit()
        {
            if (!editMode) return;
            ApplyLayout(cfg);
            tiles = new List<Tile>(tilesBackup);
            RenderTiles();
            ExitEdit();
        }

        void EditSave_Click(object s, RoutedEventArgs e)
        {
            cfg = work.Clone();
            SaveSettings();
            SaveTiles();
            ExitEdit();
        }

        void EditCancel_Click(object s, RoutedEventArgs e) => CancelEdit();

        void Handle_Down(object s, MouseButtonEventArgs e)
        {
            dragStartY = e.GetPosition(this).Y;
            dragStartVal = s == TabsHandle ? work.TabRowHeight : s == BarHandle ? work.ToolbarHeight : work.TileScale;
            ((UIElement)s).CaptureMouse();
            e.Handled = true;
        }

        void Handle_Move(object s, MouseEventArgs e)
        {
            if (!((UIElement)s).IsMouseCaptured) return;
            double dy = e.GetPosition(this).Y - dragStartY;
            if (s == TabsHandle) work.TabRowHeight = Math.Clamp(dragStartVal + dy, 40, 80);
            else if (s == BarHandle) work.ToolbarHeight = Math.Clamp(dragStartVal + dy, 32, 84);
            else work.TileScale = Math.Clamp(dragStartVal + dy / 150.0, 0.5, 4);
            ApplyLayout(work);
        }

        void Handle_Up(object s, MouseButtonEventArgs e) => ((UIElement)s).ReleaseMouseCapture();

        // =====================================================================
        //  Панели поверх окна (с «снимком» сайта, т.к. WebView2 всегда поверх WPF)
        // =====================================================================
        async Task OpenOverlay(FrameworkElement panel, bool dim)
        {
            if (!overlayOpen)
            {
                overlayOpen = true;
                var v = current?.View;
                if (v?.CoreWebView2 != null && v.Visibility == Visibility.Visible)
                {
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
                        SnapshotImg.Source = bi;
                        SnapshotImg.Visibility = Visibility.Visible;
                        v.Visibility = Visibility.Collapsed;
                        snapshotActive = true;
                    }
                    catch { }
                }
            }
            SettingsPanel.Visibility = ThemePanel.Visibility = ExtPanel.Visibility = Visibility.Collapsed;
            panel.Visibility = Visibility.Visible;
            Overlay.Background = dim ? new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0))
                                     : new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
            Overlay.Visibility = Visibility.Visible;
        }

        void CloseOverlay()
        {
            if (!overlayOpen) return;
            if (ThemePanel.Visibility == Visibility.Visible) ApplyTheme(cfg);   // отмена предпросмотра темы
            overlayOpen = false;
            Overlay.Visibility = Visibility.Collapsed;
            SettingsPanel.Visibility = ThemePanel.Visibility = ExtPanel.Visibility = Visibility.Collapsed;
            if (snapshotActive)
            {
                snapshotActive = false;
                SnapshotImg.Visibility = Visibility.Collapsed;
                SnapshotImg.Source = null;
                if (current?.View != null) current.View.Visibility = Visibility.Visible;
            }
        }

        void Overlay_Down(object s, MouseButtonEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, Overlay)) CloseOverlay();
        }

        async void Gear_Click(object s, RoutedEventArgs e)
        {
            if (overlayOpen && SettingsPanel.Visibility == Visibility.Visible) { CloseOverlay(); return; }
            if (editMode) CancelEdit();
            await OpenOverlay(SettingsPanel, true);
        }

        void SizeEdit_Click(object s, RoutedEventArgs e)
        {
            CloseOverlay();
            EnterEdit();
        }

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
                    Style = (Style)FindResource("SqBtn"),
                    Background = new SolidColorBrush(selected ? Color.FromArgb(0x66, 255, 255, 255) : Color.FromArgb(0x26, 255, 255, 255))
                };
                btn.Click += (_, _) => PickTheme(id);
                ThemeList.Children.Add(btn);
            }

            Add("default", "Обычная", new LinearGradientBrush(Color.FromArgb(150, 200, 210, 230), Color.FromArgb(60, 120, 130, 150), 90));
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
                    Filter = "Изображения|*.jpg;*.jpeg;*.png;*.bmp|Все файлы|*.*"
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
            switch (s.Theme)
            {
                case "beach": b = Wallpapers.Beach; break;
                case "sea": b = Wallpapers.Sea; break;
                case "custom":
                    try
                    {
                        if (s.CustomWallpaper != null && File.Exists(s.CustomWallpaper))
                        {
                            var bi = new BitmapImage();
                            bi.BeginInit();
                            bi.CacheOption = BitmapCacheOption.OnLoad;
                            bi.DecodePixelWidth = 1920;           // экономим память
                            bi.UriSource = new Uri(s.CustomWallpaper);
                            bi.EndInit();
                            bi.Freeze();
                            b = new ImageBrush(bi) { Stretch = Stretch.UniformToFill };
                        }
                    }
                    catch { }
                    break;
            }
            Wallpaper.Background = b;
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
            if (editMode) CancelEdit();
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
                Style = (Style)FindResource("SqBtn"),
                Background = new SolidColorBrush(x.IsEnabled ? Color.FromArgb(0x99, 60, 170, 90) : Color.FromArgb(0x33, 255, 255, 255))
            };
            toggle.Click += async (_, _) =>
            {
                try { await x.EnableAsync(!x.IsEnabled); } catch (Exception ex) { ExtStatus.Text = ex.Message; }
                await RefreshExtensions();
            };
            Grid.SetColumn(toggle, 1);
            row.Children.Add(toggle);

            var del = new Button { Content = "✕", FontSize = 11, Width = 30, Height = 30, Margin = new Thickness(6, 0, 0, 0), Style = (Style)FindResource("SqBtn") };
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
                string url = "https://clients2.google.com/service/update2/crx?response=redirect&prodversion=130.0.0.0" +
                             "&acceptformat=crx2,crx3&x=id%3D" + id + "%26installsource%3Dondemand%26uc";
                byte[] data = await http.GetByteArrayAsync(url);
                int off = CrxZipOffset(data);

                string dir = Path.Combine(DataDir, "extensions", id);
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                using (var zip = new ZipArchive(new MemoryStream(data, off, data.Length - off)))
                    zip.ExtractToDirectory(dir);
                string meta = Path.Combine(dir, "_metadata");
                if (Directory.Exists(meta)) Directory.Delete(meta, true);

                var p = await GetProfile();
                await p.AddBrowserExtensionAsync(dir);
                ExtStatus.Text = "Готово!";
                ExtLink.Text = "";
                await RefreshExtensions();
            }
            catch (Exception ex) { ExtStatus.Text = "Ошибка: " + ex.Message; }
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
        BrowserTab NewTab(string? url = null)
        {
            var tab = new BrowserTab();

            tab.TitleText = new TextBlock
            {
                Text = "Новая вкладка", Foreground = Brushes.White,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 4, 0)
            };
            var close = new Button
            {
                Width = 22, Height = 22, Margin = new Thickness(0, 0, 5, 0),
                Style = (Style)FindResource("SqBtn"),
                Content = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M0,0 L8,8 M8,0 L0,8"),
                    Stroke = Brushes.White, StrokeThickness = 1.3,
                    StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
                }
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

            tabs.Add(tab);
            TabStrip.Children.Add(tab.Header);
            LayoutTabs();
            Select(tab);

            if (url != null) _ = Navigate(tab, url);
            return tab;
        }

        void CloseTab(BrowserTab tab)
        {
            int i = tabs.IndexOf(tab);
            tabs.Remove(tab);
            TabStrip.Children.Remove(tab.Header);
            if (tab.View != null)
            {
                ViewHost.Children.Remove(tab.View);
                tab.View.Dispose();
            }
            if (tabs.Count == 0) { Close(); return; }
            if (current == tab)
            {
                current = null;
                Select(tabs[Math.Min(i, tabs.Count - 1)]);
            }
            LayoutTabs();
        }

        void LayoutTabs()
        {
            if (tabs.Count == 0) return;
            double avail = Math.Max(120, ActualWidth / tabsT.ScaleX - 290);
            double w = Math.Clamp(avail / tabs.Count - 4, 60, 170);
            foreach (var t in tabs) t.Header.Width = w;
        }

        void Select(BrowserTab tab)
        {
            CloseOverlay();
            if (current != null && current != tab) HideView(current);
            current = tab;
            foreach (var t in tabs)
                t.Header.Background = t == tab
                    ? new SolidColorBrush(Color.FromArgb(0x40, 255, 255, 255))
                    : Brushes.Transparent;
            ShowView(tab);
        }

        void ShowView(BrowserTab tab)
        {
            if (editMode && tab.View != null) CancelEdit();

            if (tab.View == null)
            {
                StartPage.Visibility = Visibility.Visible;
                Omni.Text = "";
            }
            else
            {
                StartPage.Visibility = Visibility.Collapsed;
                tab.View.Visibility = Visibility.Visible;
                var c = tab.View.CoreWebView2;
                if (c != null)
                {
                    if (c.IsSuspended) c.Resume();
                    c.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
                    Omni.Text = tab.View.Source?.ToString() ?? "";
                }
            }
            UpdateNav();
        }

        void HideView(BrowserTab tab)
        {
            if (tab.View == null) return;
            tab.View.Visibility = Visibility.Collapsed;
            var c = tab.View.CoreWebView2;
            if (c == null) return;
            try
            {
                c.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
                _ = c.TrySuspendAsync();
            }
            catch { }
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
            c.Settings.IsPasswordAutosaveEnabled = false;
            c.Settings.IsGeneralAutofillEnabled = false;

            c.SourceChanged += (_, _) => { if (tab == current) Omni.Text = v.Source?.ToString() ?? ""; };
            c.DocumentTitleChanged += (_, _) => tab.TitleText.Text = c.DocumentTitle;
            c.HistoryChanged += (_, _) => { if (tab == current) UpdateNav(); };
            c.NewWindowRequested += (_, e) => { e.Handled = true; NewTab(e.Uri); };
        }

        async Task Navigate(BrowserTab tab, string input)
        {
            string url = Normalize(input);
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
                    tiles = JsonSerializer.Deserialize<List<Tile>>(File.ReadAllText(TilesFile)) ?? new();
                else
                    tiles = new()
                    {
                        new Tile("YouTube", "https://www.youtube.com"),
                        new Tile("Wikipedia", "https://ru.wikipedia.org"),
                        new Tile("GitHub", "https://github.com"),
                    };
            }
            catch { tiles = new(); }
        }

        void SaveTiles()
        {
            try
            {
                Directory.CreateDirectory(DataDir);
                File.WriteAllText(TilesFile, JsonSerializer.Serialize(tiles));
            }
            catch { }
        }

        void RenderTiles()
        {
            TilesPanel.Children.Clear();
            foreach (var t in tiles) TilesPanel.Children.Add(MakeTile(t));

            var plus = new TextBlock { Text = "+", FontSize = 34, Foreground = Brushes.White };
            var add = new Button
            {
                Content = plus, Width = 104, Height = 104, Margin = new Thickness(8),
                Style = (Style)FindResource("TileBtn"), LayoutTransform = tileT
            };
            add.Click += (_, _) =>
            {
                var t = AskTile();
                if (t != null) { tiles.Add(t); if (!editMode) SaveTiles(); RenderTiles(); }
            };
            TilesPanel.Children.Add(add);
        }

        Button MakeTile(Tile t)
        {
            var letter = new TextBlock
            {
                Text = (t.Name.Length > 0 ? char.ToUpper(t.Name[0]) : '?').ToString(),
                FontSize = 26, Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            var icon = new Image { Width = 32, Height = 32 };
            try
            {
                string host = new Uri(Normalize(t.Url)).Host;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = new Uri($"https://www.google.com/s2/favicons?domain={host}&sz=64");
                bmp.EndInit();
                icon.Source = bmp;
                if (!bmp.IsDownloading) letter.Visibility = Visibility.Collapsed;
                bmp.DownloadCompleted += (_, _) => letter.Visibility = Visibility.Collapsed;
            }
            catch { }

            var iconBox = new Grid { Width = 44, Height = 44 };
            iconBox.Children.Add(letter);
            iconBox.Children.Add(icon);

            var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            panel.Children.Add(iconBox);
            panel.Children.Add(new TextBlock
            {
                Text = t.Name, Foreground = Brushes.White, FontSize = 12,
                Margin = new Thickness(6, 6, 6, 0), MaxWidth = 92,
                TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center
            });

            var btn = new Button
            {
                Content = panel, Width = 104, Height = 104, Margin = new Thickness(8),
                Style = (Style)FindResource("TileBtn"), LayoutTransform = tileT, AllowDrop = true
            };
            btn.Click += (_, _) =>
            {
                if (editMode) return;
                if (current != null) _ = Navigate(current, t.Url);
            };

            // перетаскивание для смены мест (в режиме «Размер, место»)
            btn.PreviewMouseLeftButtonDown += (_, e) => tileDragStart = e.GetPosition(null);
            btn.PreviewMouseMove += (_, e) =>
            {
                if (!editMode || e.LeftButton != MouseButtonState.Pressed) return;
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

            var menu = new ContextMenu();
            var del = new MenuItem { Header = "Удалить" };
            del.Click += (_, _) => { tiles.Remove(t); if (!editMode) SaveTiles(); RenderTiles(); };
            menu.Items.Add(del);
            btn.ContextMenu = menu;
            return btn;
        }

        Tile? AskTile()
        {
            var w = new Window
            {
                Title = "Добавить сайт", Width = 340, Height = 250, Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                Background = new SolidColorBrush(Color.FromRgb(32, 32, 32)), Foreground = Brushes.White
            };
            var name = new TextBox { Style = (Style)FindResource("InputBox"), Height = 32, Margin = new Thickness(0, 0, 0, 12) };
            var url = new TextBox { Style = (Style)FindResource("InputBox"), Height = 32, Margin = new Thickness(0, 0, 0, 16) };
            var ok = new Button
            {
                Content = "Добавить", Height = 36, IsDefault = true,
                Style = (Style)FindResource("SqBtn"), Background = new SolidColorBrush(Color.FromRgb(60, 60, 60))
            };

            Tile? result = null;
            ok.Click += (_, _) =>
            {
                if (url.Text.Trim().Length == 0) return;
                string full = Normalize(url.Text);
                string n = name.Text.Trim();
                if (n.Length == 0) { try { n = new Uri(full).Host.Replace("www.", ""); } catch { n = "Сайт"; } }
                result = new Tile(n, full);
                w.Close();
            };

            var sp = new StackPanel { Margin = new Thickness(18) };
            sp.Children.Add(new TextBlock { Text = "Название", Margin = new Thickness(0, 0, 0, 4) });
            sp.Children.Add(name);
            sp.Children.Add(new TextBlock { Text = "Адрес сайта (например, youtube.com)", Margin = new Thickness(0, 0, 0, 4) });
            sp.Children.Add(url);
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

        void Omni_TextChanged(object s, TextChangedEventArgs e) =>
            OmniHint.Visibility = string.IsNullOrEmpty(Omni.Text) ? Visibility.Visible : Visibility.Collapsed;

        void Omni_GotFocus(object s, KeyboardFocusChangedEventArgs e) => Omni.SelectAll();

        void Omni_KeyDown(object s, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && current != null && Omni.Text.Trim().Length > 0)
            {
                _ = Navigate(current, Omni.Text);
                e.Handled = true;
            }
        }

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
                else if (e.Key == Key.L) { Omni.Focus(); e.Handled = true; }
                else if (e.Key == Key.R) { Reload_Click(s, e); e.Handled = true; }
            }
            else if (e.Key == Key.F5) { Reload_Click(s, e); e.Handled = true; }
        }
    }

    // =========================================================================
    //  Встроенные обои, нарисованные кодом (никаких файлов не нужно)
    // =========================================================================
    public static class Wallpapers
    {
        static Brush? sea, beach;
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
