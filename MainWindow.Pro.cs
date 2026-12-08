using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Wpf;

namespace LiteBrowser
{
    public class HistoryEntry
    {
        public string Url { get; set; } = "";
        public string Title { get; set; } = "";
        public DateTime Time { get; set; }
    }

    public class SavedTab
    {
        public string Url { get; set; } = "";
        public string Title { get; set; } = "";
    }

    public class SessionData
    {
        public List<SavedTab> Tabs { get; set; } = new();
        public int Selected { get; set; }
        public bool Split { get; set; }
        public int Pane0 { get; set; }
        public int Pane1 { get; set; }
        public int ActivePane { get; set; }
    }

    public partial class MainWindow
    {
        // режим, с которым запущен браузер (флаги движка меняются только при запуске)
        string launchMode = "perf";

        bool split;
        int activePane;
        readonly BrowserTab?[] panes = new BrowserTab?[2];
        readonly ScaleTransform histT = new(1, 1);
        readonly List<HistoryEntry> history = new();
        DispatcherTimer? histTimer, sessTimer;
        bool restoring;
        readonly List<WebView2> snapHidden = new();
        int startPane, start2Pane = 1;      // в какой половине сейчас показана первая / вторая стартовая страница
        bool tiles2Dirty = true;            // плитки второй стартовой страницы нужно перерисовать

        static string HistoryFile => Path.Combine(DataDir, "history.json");
        static string SessionFile => Path.Combine(DataDir, "session.json");

        static void WriteAtomic(string path, string text)
        {
            SecureFile.Write(path, text);
        }

        string BrowserArgs()
        {
            launchMode = cfg.Mode;
            if (launchMode == "quality")
                return "--disable-background-timer-throttling --disable-renderer-backgrounding " +
                       "--disable-backgrounding-occluded-windows --js-flags=--max-old-space-size=4096 " +
                       "--autoplay-policy=no-user-gesture-required";
            return "--enable-low-end-device-mode --disable-background-networking " +
                   "--renderer-process-limit=4 --js-flags=--max-old-space-size=192 --autoplay-policy=no-user-gesture-required";
        }

        // =====================================================================
        //  Раскладка страниц: одна вкладка или две половины
        // =====================================================================
        List<BrowserTab> ShownTabs()
        {
            var l = new List<BrowserTab>();
            if (split)
            {
                if (panes[0] != null) l.Add(panes[0]!);
                if (panes[1] != null) l.Add(panes[1]!);
            }
            else if (current != null) l.Add(current);
            return l;
        }

        (HorizontalAlignment h, double w) SlotFor(int index)
        {
            if (!split) return (HorizontalAlignment.Stretch, double.NaN);
            double half = Math.Max(50, (ViewHost.ActualWidth - 6) / 2);
            return (index == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right, half);
        }

        void ArrangeViews()
        {
            var shown = ShownTabs();
            if (edit != EditKind.None && shown.Any(t => t.View != null)) CancelEdit();

            bool startShown = false, start2Shown = false;
            for (int i = 0; i < shown.Count; i++)
            {
                var t = shown[i];
                var (h, w) = SlotFor(i);
                if (t.View == null)
                {
                    if (t.PendingUrl != null)
                    {
                        string u = t.PendingUrl;
                        t.PendingUrl = null;
                        _ = Navigate(t, u);
                    }
                    else if (!startShown)
                    {
                        StartPage.HorizontalAlignment = h;
                        StartPage.Width = w;
                        StartPage.Visibility = Visibility.Visible;
                        startPane = i;
                        startShown = true;
                    }
                    else if (split && !start2Shown)
                    {
                        // обе половины пустые: у каждой своя стартовая страница
                        if (tiles2Dirty) RenderTiles2();
                        StartPage2.HorizontalAlignment = h;
                        StartPage2.Width = w;
                        StartPage2.Visibility = Visibility.Visible;
                        start2Pane = i;
                        start2Shown = true;
                    }
                }
                else ShowSlot(t.View, h, w);
            }
            if (!startShown) StartPage.Visibility = Visibility.Collapsed;
            if (!start2Shown) StartPage2.Visibility = Visibility.Collapsed;

            foreach (var t in tabs)
                if (t.View != null && !shown.Contains(t)) Park(t);

            SplitDivider.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
            RefreshPaneBars();
        }

        void ShowSlot(WebView2 v, HorizontalAlignment h, double w)
        {
            v.HorizontalAlignment = h;
            v.VerticalAlignment = VerticalAlignment.Stretch;
            v.Width = w;
            v.Height = double.NaN;
            v.IsHitTestVisible = true;
            v.Visibility = snapHidden.Contains(v) ? Visibility.Collapsed : Visibility.Visible;
            var c = v.CoreWebView2;
            if (c == null) return;
            try
            {
                if (c.IsSuspended) c.Resume();
                c.MemoryUsageTargetLevel = Microsoft.Web.WebView2.Core.CoreWebView2MemoryUsageTargetLevel.Normal;
            }
            catch { }
        }

        // Фоновая вкладка. «Качество»: страница остаётся «видимой» (крошечной 2×2), не усыпляется
        // и продолжает работать (видео, музыка, чаты). «Производительность»: скрыта и усыплена.
        void Park(BrowserTab t)
        {
            var v = t.View;
            if (v == null) return;
            var c = v.CoreWebView2;
            if (cfg.Mode == "quality")
            {
                v.HorizontalAlignment = HorizontalAlignment.Left;
                v.VerticalAlignment = VerticalAlignment.Bottom;
                v.Width = 2;
                v.Height = 2;
                v.IsHitTestVisible = false;
                v.Visibility = Visibility.Visible;
                if (c != null)
                {
                    try
                    {
                        if (c.IsSuspended) c.Resume();
                        c.MemoryUsageTargetLevel = Microsoft.Web.WebView2.Core.CoreWebView2MemoryUsageTargetLevel.Normal;
                    }
                    catch { }
                }
            }
            else
            {
                v.Visibility = Visibility.Collapsed;
                v.Width = double.NaN;
                v.Height = double.NaN;
                v.HorizontalAlignment = HorizontalAlignment.Stretch;
                v.VerticalAlignment = VerticalAlignment.Stretch;
                if (c != null)
                {
                    try
                    {
                        c.MemoryUsageTargetLevel = Microsoft.Web.WebView2.Core.CoreWebView2MemoryUsageTargetLevel.Low;
                        _ = c.TrySuspendAsync();
                    }
                    catch { }
                }
            }
        }

        void SyncSearch()
        {
            if (current?.View == null) { search.Text = ""; return; }
            search.Text = current.View.CoreWebView2?.Source ?? "";
        }

        // ---------- кнопка «Разделить / Объединить» ----------
        void Split_Click(object s, RoutedEventArgs e)
        {
            if (edit != EditKind.None) CancelEdit();
            CloseOverlay();
            if (split) Unsplit(); else StartSplit();
        }

        void StartSplit()
        {
            if (current == null || split) return;
            int ci = tabs.IndexOf(current);
            var other = tabs.FirstOrDefault(t => t != current && tabs.IndexOf(t) > ci)
                        ?? tabs.FirstOrDefault(t => t != current)
                        ?? CreateTab();
            panes[0] = current;
            panes[1] = other;
            activePane = 0;
            split = true;
            Select(current);
            UpdateSplitButton();
        }

        void Unsplit()
        {
            if (!split) return;
            var keep = current ?? panes[0];
            split = false;
            panes[0] = panes[1] = null;
            UpdateSplitButton();
            if (keep != null) Select(keep);
        }

        void UpdateSplitButton()
        {
            SplitIcon.Data = Geometry.Parse(split ? "M8,0 V14" : "M5,0 V14 M11,0 V14");
            SplitBtn.ToolTip = split ? "Объединить" : "Разделить";
        }

        void ViewFocused(BrowserTab tab)
        {
            if (!split) return;
            int p = Array.IndexOf(panes, tab);
            if (p >= 0 && p != activePane) Select(tab);
        }

        // =====================================================================
        //  Разделённый экран: у каждой половины своя полоса вкладок и своя стартовая страница.
        //  «Активная» половина — та, куда идут адресная строка, плитки, история и новые вкладки.
        // =====================================================================
        void ActivatePane(int p)
        {
            if (!split || p < 0 || p > 1) return;
            var t = panes[p];
            if (t == null) return;
            if (p == activePane && current == t) return;
            Select(t);
        }

        void StartPage_Down(object s, MouseButtonEventArgs e) => ActivatePane(startPane);
        void StartPage2_Down(object s, MouseButtonEventArgs e) => ActivatePane(start2Pane);

        void PaneBar_Down(object s, MouseButtonEventArgs e)
        {
            if (s is FrameworkElement fe && fe.Tag is string tag && int.TryParse(tag, out int p)) ActivatePane(p);
        }

        void PaneAdd_Click(object s, RoutedEventArgs e)
        {
            if (!split || s is not FrameworkElement fe || fe.Tag is not string tag || !int.TryParse(tag, out int p)) return;
            activePane = Math.Clamp(p, 0, 1);
            NewTab();   // Select() ставит новую вкладку в активную половину
        }

        // Назначает вкладку половине экрана; если она уже открыта во второй половине — половины меняются местами
        void AssignPane(int pane, BrowserTab tab)
        {
            if (!split) { Select(tab); return; }
            pane = Math.Clamp(pane, 0, 1);
            int other = 1 - pane;
            if (panes[pane] != tab)
            {
                if (panes[other] == tab) panes[other] = panes[pane];
                panes[pane] = tab;
            }
            activePane = pane;
            Select(tab);
        }

        void RenderTiles2()
        {
            tiles2Dirty = false;
            TilesPanel2.Children.Clear();
            foreach (var t in tiles) TilesPanel2.Children.Add(MakeTile(t));
        }

        void RefreshPaneBars()
        {
            if (!split)
            {
                PaneBar.Visibility = Visibility.Collapsed;
                return;
            }
            PaneBar.Visibility = Visibility.Visible;

            // цвета берём у основной полосы вкладок: она подстраивается под малые обои
            Brush Res(string key, Brush fallback) => TabBar.TryFindResource(key) as Brush ?? fallback;
            Brush fg = Res("Fg", Brushes.White), dim = Res("FgDim", Brushes.Gray);
            Brush sel = Res("TabSel", Brushes.DimGray), btnBg = Res("BtnBg", Brushes.Transparent);
            Brush barBg = TabBar.Background ?? btnBg;
            Brush accent = fg.Clone();
            accent.Opacity = 0.55;

            double total = CenterHost.ActualWidth > 0 ? CenterHost.ActualWidth : ActualWidth;
            double half = Math.Max(120, (total - 6) / 2);

            for (int p = 0; p < 2; p++)
            {
                var bar = p == 0 ? PaneBar0 : PaneBar1;
                var strip = p == 0 ? PaneTabs0 : PaneTabs1;
                bar.Background = barBg;
                bar.BorderBrush = p == activePane ? accent : Brushes.Transparent;

                strip.Children.Clear();
                double avail = half - 48;
                double w = Math.Clamp(avail / Math.Max(1, tabs.Count) - 3, 30, 150);
                foreach (var t in tabs)
                {
                    bool selected = panes[p] == t;
                    bool inOther = panes[1 - p] == t;
                    strip.Children.Add(MakePaneChip(t, p, w, selected, inOther, fg, dim, sel));
                }
            }
        }

        Border MakePaneChip(BrowserTab t, int pane, double w, bool selected, bool inOther, Brush fg, Brush dim, Brush sel)
        {
            var title = new TextBlock
            {
                FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(8, 0, 4, 0),
                Foreground = selected || !inOther ? fg : dim
            };
            title.SetBinding(TextBlock.TextProperty,
                new System.Windows.Data.Binding("Text") { Source = t.TitleText });

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.Children.Add(title);

            if (selected && w >= 60)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var x = new Button
                {
                    Width = 20, Height = 20, Margin = new Thickness(0, 0, 4, 0), Style = (Style)FindResource("SqBtn"),
                    Content = new System.Windows.Shapes.Path
                    {
                        Data = Geometry.Parse("M0,0 L7,7 M7,0 L0,7"), Stroke = fg, StrokeThickness = 1.2,
                        StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
                    }
                };
                x.Click += (_, ev) => { ev.Handled = true; CloseTab(t); };
                Grid.SetColumn(x, 1);
                grid.Children.Add(x);
            }

            var chip = new Border
            {
                Width = w, Height = 28, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 3, 0),
                Background = selected ? sel : Brushes.Transparent, Cursor = Cursors.Hand, Child = grid,
                ToolTip = t.TitleText.Text
            };
            chip.MouseLeftButtonDown += (_, ev) => { ev.Handled = true; AssignPane(pane, t); };
            chip.MouseDown += (_, ev) =>
            {
                if (ev.ChangedButton == MouseButton.Middle) { ev.Handled = true; CloseTab(t); }
            };
            return chip;
        }

        // =====================================================================
        //  Режим: Производительность / Качество
        // =====================================================================
        async void Mode_Click(object s, RoutedEventArgs e)
        {
            RefreshModePanel();
            await OpenOverlay(ModePanel, true);
        }

        void RefreshModePanel()
        {
            Brush on = new SolidColorBrush(Color.FromArgb(0xAA, 255, 255, 255));
            ModePerfFrame.BorderBrush = cfg.Mode == "perf" ? on : Brushes.Transparent;
            ModeQualFrame.BorderBrush = cfg.Mode == "quality" ? on : Brushes.Transparent;
            ModeHint.Visibility = cfg.Mode != launchMode ? Visibility.Visible : Visibility.Collapsed;
        }

        void ModePerf_Click(object s, RoutedEventArgs e) => SetMode("perf");
        void ModeQual_Click(object s, RoutedEventArgs e) => SetMode("quality");

        void SetMode(string m)
        {
            if (cfg.Mode == m) return;
            cfg.Mode = m;
            SaveSettings();
            RefreshModePanel();
            LayoutTabs();
            ArrangeViews();
            if (m == "quality") _ = LoadPendingInBackground();
        }

        async Task LoadPendingInBackground()
        {
            foreach (var t in tabs.ToList())
            {
                if (t.PendingUrl == null || !tabs.Contains(t)) continue;
                string u = t.PendingUrl;
                t.PendingUrl = null;
                await Navigate(t, u);
                await Task.Delay(300);
            }
        }

        // =====================================================================
        //  Перестановка вкладок мышью
        // =====================================================================
        BrowserTab? dragTab;
        Point tabDragStart;
        bool tabDragging;

        void HookTabDrag(BrowserTab tab)
        {
            tab.Header.MouseLeftButtonDown += (_, e) =>
            {
                dragTab = tab;
                tabDragging = false;
                tabDragStart = e.GetPosition(TabStrip);
            };
            tab.Header.MouseMove += (_, e) => TabDragMove(tab, e);
            tab.Header.MouseLeftButtonUp += (_, _) => TabDragEnd(tab);
        }

        void TabDragMove(BrowserTab tab, MouseEventArgs e)
        {
            if (dragTab != tab) return;
            if (e.LeftButton != MouseButtonState.Pressed) { TabDragEnd(tab); return; }

            bool vert = Active.TabPos == "left" || Active.TabPos == "right";
            var p = e.GetPosition(TabStrip);
            double pos = vert ? p.Y : p.X;

            if (!tabDragging)
            {
                double d = vert ? p.Y - tabDragStart.Y : p.X - tabDragStart.X;
                if (Math.Abs(d) < 8) return;
                tabDragging = true;
                tab.Header.CaptureMouse();
                tab.Header.Opacity = 0.75;
            }

            int from = tabs.IndexOf(tab), to = from;
            for (int i = 0; i < tabs.Count; i++)
            {
                var h = tabs[i].Header;
                var tl = h.TranslatePoint(new Point(0, 0), TabStrip);
                double start = vert ? tl.Y : tl.X;
                double size = vert ? h.ActualHeight : h.ActualWidth;
                if (pos >= start && pos < start + size + 4) { to = i; break; }
            }
            if (to == from || to < 0) return;

            tabs.RemoveAt(from);
            tabs.Insert(to, tab);
            TabStrip.Children.Remove(tab.Header);
            int idx = TabStrip.Children.IndexOf(tabs[to == tabs.Count - 1 ? to - 1 : to + 1].Header);
            if (to == tabs.Count - 1) idx++;
            TabStrip.Children.Insert(Math.Clamp(idx, 0, TabStrip.Children.Count), tab.Header);
        }

        void TabDragEnd(BrowserTab tab)
        {
            if (dragTab != tab) return;
            dragTab = null;
            if (tabDragging)
            {
                tabDragging = false;
                tab.Header.ReleaseMouseCapture();
                tab.Header.Opacity = 1;
                SaveSessionSoon();
            }
        }

        // =====================================================================
        //  История посещений
        // =====================================================================
        void LoadHistory()
        {
            try
            {
                if (!File.Exists(HistoryFile)) return;
                var l = JsonSerializer.Deserialize<List<HistoryEntry>>(SecureFile.Read(HistoryFile));
                if (l != null) history.AddRange(l);
            }
            catch { }
        }

        void QueueHistorySave()
        {
            if (histTimer == null)
            {
                histTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                histTimer.Tick += (_, _) => { histTimer.Stop(); SaveHistoryNow(); };
            }
            histTimer.Stop();
            histTimer.Start();
        }

        void SaveHistoryNow()
        {
            try { WriteAtomic(HistoryFile, JsonSerializer.Serialize(history)); } catch { }
        }

        void AddHistory(string? url, string? title)
        {
            if (string.IsNullOrEmpty(url)) return;
            if (!url.StartsWith("http://") && !url.StartsWith("https://")) return;
            title ??= "";
            var last = history.Count > 0 ? history[^1] : null;
            if (last != null && last.Url == url && (DateTime.Now - last.Time).TotalSeconds < 30)
            {
                if (title.Length > 0) last.Title = title;
                QueueHistorySave();
                return;
            }
            history.Add(new HistoryEntry { Url = url, Title = title, Time = DateTime.Now });
            if (history.Count > 3000) history.RemoveRange(0, history.Count - 3000);
            QueueHistorySave();
        }

        void UpdateHistoryTitle(string? url, string? title)
        {
            if (string.IsNullOrEmpty(url) || string.IsNullOrWhiteSpace(title)) return;
            for (int i = history.Count - 1; i >= 0 && i >= history.Count - 20; i--)
            {
                if (history[i].Url != url) continue;
                history[i].Title = title;
                QueueHistorySave();
                return;
            }
        }

        async void History_Click(object s, RoutedEventArgs e)
        {
            if (overlayOpen && HistoryPanel.Visibility == Visibility.Visible) { CloseOverlay(); return; }
            if (edit != EditKind.None) CancelEdit();
            RenderHistory();
            await OpenOverlay(HistoryPanel, true);
        }

        // Корзина в углу панели: очистить всю историю посещений
        void HistClear_Click(object s, RoutedEventArgs e)
        {
            history.Clear();
            histTimer?.Stop();
            SaveHistoryNow();
            RenderHistory();
        }

        void RenderHistory()
        {
            HistList.Children.Clear();
            if (history.Count == 0)
            {
                HistList.Children.Add(new TextBlock
                {
                    Text = "Вы ещё не посещали сайты",
                    Foreground = new SolidColorBrush(Color.FromArgb(0xAA, 255, 255, 255)),
                    Margin = new Thickness(6, 8, 6, 8)
                });
                return;
            }

            var ru = new CultureInfo("ru-RU");
            DateTime today = DateTime.Today;
            DateTime? curDay = null;
            foreach (var h in Enumerable.Reverse(history).Take(1000))
            {
                var day = h.Time.Date;
                if (curDay != day)
                {
                    curDay = day;
                    // день закончился — над его сайтами пишем число, месяц и год
                    if (day != today)
                        HistList.Children.Add(new TextBlock
                        {
                            Text = day.ToString("d MMMM yyyy", ru),
                            FontSize = 13, FontWeight = FontWeights.SemiBold,
                            Foreground = new SolidColorBrush(Color.FromArgb(0xBB, 255, 255, 255)),
                            Margin = new Thickness(6, 12, 0, 6)
                        });
                }
                HistList.Children.Add(MakeHistRow(h));
            }
        }

        UIElement MakeHistRow(HistoryEntry h)
        {
            string host = "";
            try { host = new Uri(h.Url).Host.Replace("www.", ""); } catch { }
            string title = string.IsNullOrWhiteSpace(h.Title) ? (host.Length > 0 ? host : h.Url) : h.Title.Trim();

            var name = new TextBlock
            {
                Text = title, FontSize = 14, VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 10, 0)
            };
            var time = new TextBlock
            {
                Text = h.Time.ToString("HH:mm"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromArgb(0xAA, 255, 255, 255))
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var ico = Ui.IconPath("clock", 18);
            ico.Margin = new Thickness(0, 0, 12, 0);
            grid.Children.Add(ico);
            Grid.SetColumn(name, 1);
            grid.Children.Add(name);
            Grid.SetColumn(time, 2);
            grid.Children.Add(time);

            var normal = (Brush)FindResource("RowBrush");
            var hover = new SolidColorBrush(Color.FromArgb(0x55, 255, 255, 255));
            var row = new Border
            {
                Height = 46, CornerRadius = new CornerRadius(18), Margin = new Thickness(0, 0, 0, 6),
                Padding = new Thickness(16, 0, 16, 0), Background = normal, Child = grid,
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x2E, 255, 255, 255)), BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand, ToolTip = h.Url
            };
            row.MouseEnter += (_, _) => row.Background = hover;
            row.MouseLeave += (_, _) => row.Background = normal;
            row.MouseLeftButtonUp += (_, _) =>
            {
                CloseOverlay();
                if (current != null) _ = Navigate(current, h.Url);
            };

            // правая кнопка -> «Удалить» (убирает этот сайт из истории)
            var menu = new ContextMenu { FontFamily = FontFamily };
            var del = new MenuItem { Header = "Удалить" };
            del.Click += (_, _) =>
            {
                history.Remove(h);
                histTimer?.Stop();
                SaveHistoryNow();
                RenderHistory();
            };
            menu.Items.Add(del);
            row.ContextMenu = menu;
            return row;
        }

        void ApplyHistory(AppSettings s)
        {
            histT.ScaleX = histT.ScaleY = s.HistoryScale;
            double half = 240 * s.HistoryScale + 16;
            HistHandle.Margin = new Thickness(0, half * 2, 0, 0);
        }

        // =====================================================================
        //  Сохранение вкладок
        // =====================================================================
        void SaveSessionSoon()
        {
            if (restoring) return;
            if (sessTimer == null)
            {
                sessTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
                sessTimer.Tick += (_, _) => { sessTimer.Stop(); SaveSession(); };
            }
            sessTimer.Stop();
            sessTimer.Start();
        }

        void SaveSession()
        {
            if (restoring) return;
            try
            {
                var d = new SessionData();
                foreach (var t in tabs)
                    d.Tabs.Add(new SavedTab { Url = t.LastUrl ?? "", Title = t.TitleText.Text });
                d.Selected = Math.Max(0, current == null ? 0 : tabs.IndexOf(current));
                d.Split = split && panes[0] != null && panes[1] != null;
                if (d.Split)
                {
                    d.Pane0 = tabs.IndexOf(panes[0]!);
                    d.Pane1 = tabs.IndexOf(panes[1]!);
                    d.ActivePane = activePane;
                    if (d.Pane0 < 0 || d.Pane1 < 0) d.Split = false;
                }
                WriteAtomic(SessionFile, JsonSerializer.Serialize(d));
            }
            catch { }
        }

        void RestoreSession()
        {
            SessionData? d = null;
            try
            {
                if (File.Exists(SessionFile))
                    d = JsonSerializer.Deserialize<SessionData>(SecureFile.Read(SessionFile));
            }
            catch { }

            if (d == null || d.Tabs.Count == 0) { NewTab(); return; }

            restoring = true;
            try
            {
                foreach (var st in d.Tabs.Take(300))
                {
                    var t = CreateTab();
                    if (!string.IsNullOrWhiteSpace(st.Url))
                    {
                        t.PendingUrl = st.Url;
                        t.LastUrl = st.Url;
                        if (st.Title.Length > 0) t.TitleText.Text = st.Title;
                    }
                }
                int sel = Math.Clamp(d.Selected, 0, tabs.Count - 1);
                if (d.Split && d.Pane0 != d.Pane1 &&
                    d.Pane0 >= 0 && d.Pane0 < tabs.Count && d.Pane1 >= 0 && d.Pane1 < tabs.Count)
                {
                    split = true;
                    panes[0] = tabs[d.Pane0];
                    panes[1] = tabs[d.Pane1];
                    activePane = Math.Clamp(d.ActivePane, 0, 1);
                    sel = activePane == 0 ? d.Pane0 : d.Pane1;
                }
                Select(tabs[sel]);
            }
            finally { restoring = false; }

            UpdateSplitButton();
            if (cfg.Mode == "quality") _ = LoadPendingInBackground();
            SaveSessionSoon();
        }

        // =====================================================================
        //  Значки сайтов на стартовой странице: кэш на диске
        // =====================================================================
        static string FaviconPath(string host)
        {
            var bad = Path.GetInvalidFileNameChars();
            string safe = new string(host.Select(ch => bad.Contains(ch) ? '_' : ch).ToArray());
            return Path.Combine(DataDir, "favicons", safe + ".png");
        }

        async Task FetchFavicon(string host, Image icon, TextBlock letter)
        {
            try
            {
                string path = FaviconPath(host);
                byte[] data = await http.GetByteArrayAsync($"https://www.google.com/s2/favicons?domain={host}&sz=64");
                if (data.Length < 100) return;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllBytesAsync(path, data);
                icon.Source = LoadImage(path, 64);
                letter.Visibility = Visibility.Collapsed;
            }
            catch { }
        }
    }
}
