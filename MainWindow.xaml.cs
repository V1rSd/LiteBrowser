using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace LiteBrowser
{
    public record Tile(string Name, string Url);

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

        CoreWebView2Environment? env;
        readonly List<BrowserTab> tabs = new();
        BrowserTab? current;
        List<Tile> tiles = new();

        // ---------- Windows 11: полупрозрачный фон (Acrylic) ----------
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        public MainWindow()
        {
            InitializeComponent();
            LoadTiles();
            RenderTiles();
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
            DwmSetWindowAttribute(hwnd, 20, ref dark, 4);     // тёмная тема
            DwmSetWindowAttribute(hwnd, 38, ref acrylic, 4);  // Acrylic
            DwmSetWindowAttribute(hwnd, 33, ref round, 4);    // скруглённые углы окна
        }

        async void OnLoaded(object sender, RoutedEventArgs e)
        {
            // Один общий движок на все вкладки + экономные флаги
            var opts = new CoreWebView2EnvironmentOptions(
                "--enable-low-end-device-mode --disable-background-networking " +
                "--renderer-process-limit=4 --js-flags=--max-old-space-size=192");
            env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(DataDir, "profile"), opts);
            NewTab();
        }

        // ---------- Вкладки ----------
        BrowserTab NewTab(string? url = null)
        {
            var tab = new BrowserTab();

            tab.TitleText = new TextBlock
            {
                Text = "Новая вкладка",
                Foreground = Brushes.White,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 4, 0)
            };
            var close = new Button
            {
                Content = "✕", FontSize = 10, Width = 22, Height = 22,
                Margin = new Thickness(0, 0, 5, 0),
                Style = (Style)FindResource("SqBtn")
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
            System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(tab.Header, true);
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
                tab.View.Dispose();   // освобождаем память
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
            double avail = Math.Max(120, ActualWidth - 260);
            double w = Math.Clamp(avail / tabs.Count - 4, 60, 170);
            foreach (var t in tabs) t.Header.Width = w;
        }

        void Select(BrowserTab tab)
        {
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
                _ = c.TrySuspendAsync();   // фоновая вкладка «засыпает» и почти не ест ресурсы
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

        // ---------- Плитки сайтов ----------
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

            var add = new Button
            {
                Content = "+", FontSize = 34, Width = 104, Height = 104,
                Margin = new Thickness(8), Style = (Style)FindResource("TileBtn")
            };
            add.Click += (_, _) =>
            {
                var t = AskTile();
                if (t != null) { tiles.Add(t); SaveTiles(); RenderTiles(); }
            };
            TilesPanel.Children.Add(add);
        }

        Button MakeTile(Tile t)
        {
            var letter = new TextBlock
            {
                Text = (t.Name.Length > 0 ? char.ToUpper(t.Name[0]) : '?').ToString(),
                FontSize = 26, Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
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
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center
            });

            var btn = new Button
            {
                Content = panel, Width = 104, Height = 104,
                Margin = new Thickness(8), Style = (Style)FindResource("TileBtn")
            };
            btn.Click += (_, _) => { if (current != null) _ = Navigate(current, t.Url); };

            var menu = new ContextMenu();
            var del = new MenuItem { Header = "Удалить" };
            del.Click += (_, _) => { tiles.Remove(t); SaveTiles(); RenderTiles(); };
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
                Background = new SolidColorBrush(Color.FromRgb(32, 32, 32)),
                Foreground = Brushes.White
            };
            var name = new TextBox { Height = 30, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 12) };
            var url = new TextBox { Height = 30, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 16) };
            var ok = new Button
            {
                Content = "Добавить", Height = 34, IsDefault = true,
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

        // ---------- Обработчики ----------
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
}
