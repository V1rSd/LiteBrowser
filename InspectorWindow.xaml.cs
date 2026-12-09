using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace LiteBrowser
{
    /// <summary>
    /// «Код элемента» (F12): своя полупрозрачная панель вместо стандартного DevTools.
    /// Работает через протокол DevTools (CDP) самого WebView2: дерево DOM, выбор элемента кликом по странице,
    /// стили, размеры (box model), вычисленные свойства, атрибуты и HTML с правкой «вживую».
    /// </summary>
    public partial class InspectorWindow : Window
    {
        // ---------- модель узла DOM ----------
        sealed class N
        {
            public int Id, Backend, Type;
            public string Name = "", Value = "";
            public List<(string k, string v)> Attrs = new();
            public List<N> Kids = new();
            public N? Parent;
            public bool Open, ShowAll;
            public string Attr(string key)
            {
                foreach (var a in Attrs) if (a.k == key) return a.v;
                return "";
            }
        }

        // ---------- палитра ----------
        static SolidColorBrush B(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }
        static readonly Brush cTag = B("#8CB4FF"), cId = B("#FFC66D"), cCls = B("#7FD9A8"), cAttr = B("#E6A8FF"),
            cDim = B("#99FFFFFF"), cFaint = B("#66FFFFFF"), cText = B("#E6FFFFFF"), cCmt = B("#6FAE86"),
            cVal = B("#FFD9A0"), cSel = B("#506FA8FF"), cHover = B("#1AFFFFFF"), cAccent = B("#6FA8FF"),
            cTabOn = B("#446FA8FF"), cCard = B("#12FFFFFF");
        static readonly FontFamily Mono = new("Cascadia Mono, Consolas, Courier New");
        static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");

        // подсветка элемента прямо на странице (цвета как в привычных DevTools)
        static readonly object HL = new
        {
            showInfo = true, showStyles = true, showRulers = false, showAccessibilityInfo = false,
            contentColor = new { r = 111, g = 168, b = 220, a = 0.66 },
            paddingColor = new { r = 147, g = 196, b = 125, a = 0.55 },
            borderColor = new { r = 255, g = 229, b = 153, a = 0.66 },
            marginColor = new { r = 246, g = 178, b = 107, a = 0.66 }
        };

        // ---------- состояние ----------
        public event Action? CloseRequested;
        CoreWebView2? core;
        int gen, ticket;
        N? root, sel;
        readonly Dictionary<int, N> byBackend = new();
        readonly HashSet<int> openSet = new();
        readonly Dictionary<N, Border> rowOf = new();
        readonly List<N> visible = new();
        readonly List<(CoreWebView2DevToolsProtocolEventReceiver r, EventHandler<CoreWebView2DevToolsProtocolEventReceivedEventArgs> h)> subs = new();
        readonly DispatcherTimer reloadTimer = new() { Interval = TimeSpan.FromMilliseconds(280) };
        readonly DispatcherTimer toastTimer = new() { Interval = TimeSpan.FromMilliseconds(2200) };
        bool picking, floating, showUA;
        string tab = "styles";
        Rect lastDock = Rect.Empty;
        static double panelW = 420;
        static int opacityIdx = 1;
        static readonly byte[] opacityLevels = { 0x99, 0xBB, 0xDD, 0xF2 };
        List<(string name, string value)> compList = new();

        public InspectorWindow()
        {
            InitializeComponent();
            Width = panelW;
            ApplyOpacity();
            reloadTimer.Tick += async (_, _) => { reloadTimer.Stop(); if (core != null) await LoadTree(); };
            toastTimer.Tick += (_, _) => { toastTimer.Stop(); DefaultStatus(); };
            SetTab("styles");
            DefaultStatus();
            ShowEmpty("Откройте сайт, чтобы посмотреть его код");
        }

        // =====================================================================
        //  Подключение к странице
        // =====================================================================
        public async Task Attach(CoreWebView2? c)
        {
            if (ReferenceEquals(c, core) && root != null) return;
            Detach();
            core = c;
            int g = ++gen;
            if (c == null) { ShowEmpty("Откройте сайт, чтобы посмотреть его код"); return; }
            try { HostText.Text = new Uri(c.Source).Host; } catch { HostText.Text = ""; }
            if (string.IsNullOrEmpty(HostText.Text)) HostText.Text = c.Source ?? "";
            await Cdp("DOM.enable");
            await Cdp("CSS.enable");
            await Cdp("Overlay.enable");
            if (g != gen) return;
            Sub(c, "DOM.documentUpdated", (_, _) => { reloadTimer.Stop(); reloadTimer.Start(); });
            Sub(c, "Overlay.inspectNodeRequested", OnInspectNode);
            Sub(c, "Overlay.inspectModeCanceled", (_, _) => { picking = false; PickBtn.Background = Brushes.Transparent; PickBtn.ClearValue(Border.BackgroundProperty); DefaultStatus(); });
            await LoadTree();
        }

        void Sub(CoreWebView2 c, string ev, EventHandler<CoreWebView2DevToolsProtocolEventReceivedEventArgs> h)
        {
            var r = c.GetDevToolsProtocolEventReceiver(ev);
            r.DevToolsProtocolEventReceived += h;
            subs.Add((r, h));
        }

        void Detach()
        {
            reloadTimer.Stop();
            foreach (var s in subs) s.r.DevToolsProtocolEventReceived -= s.h;
            subs.Clear();
            var c = core;
            if (c != null)
            {
                _ = CdpOn(c, "Overlay.setInspectMode", new { mode = "none", highlightConfig = HL });
                _ = CdpOn(c, "Overlay.hideHighlight");
                _ = CdpOn(c, "Overlay.disable");
                _ = CdpOn(c, "CSS.disable");
                _ = CdpOn(c, "DOM.disable");
            }
            core = null;
            gen++; ticket++;
            picking = false;
            PickBtn.ClearValue(Border.BackgroundProperty);
            root = null; sel = null;
            byBackend.Clear(); rowOf.Clear(); visible.Clear();
        }

        /// <summary>Закрыть панель: снять подсветку, отключиться от страницы, спрятать окно.</summary>
        public void Deactivate()
        {
            Detach();
            Hide();
        }

        public void RequestRefresh() { if (core != null && IsVisible) { reloadTimer.Stop(); reloadTimer.Start(); } }

        // =====================================================================
        //  Протокол DevTools
        // =====================================================================
        Task<JsonElement?> Cdp(string method, object? p = null) => CdpOn(core, method, p);

        static async Task<JsonElement?> CdpOn(CoreWebView2? c, string method, object? p = null)
        {
            if (c == null) return null;
            try
            {
                string json = p == null ? "{}" : JsonSerializer.Serialize(p);
                string res = await c.CallDevToolsProtocolMethodAsync(method, json);
                using var d = JsonDocument.Parse(string.IsNullOrWhiteSpace(res) ? "{}" : res);
                return d.RootElement.Clone();
            }
            catch { return null; }
        }

        static string Str(JsonElement e, string k) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        static int Int(JsonElement e, string k) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;
        static bool Bool(JsonElement e, string k) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;

        // =====================================================================
        //  Дерево DOM
        // =====================================================================
        async Task LoadTree()
        {
            int g = gen;
            var r = await Cdp("DOM.getDocument", new { depth = -1, pierce = true });
            if (g != gen) return;
            if (r == null || !r.Value.TryGetProperty("root", out var rootEl))
            {
                root = null;
                ShowEmpty("Не удалось прочитать страницу.\nПопробуйте обновить дерево (↻).");
                return;
            }
            int keep = sel?.Backend ?? -1;
            root = Parse(rootEl, null);
            byBackend.Clear();
            Index(root);
            if (openSet.Count == 0)
            {
                root.Open = true;
                var html = root.Kids.FirstOrDefault(k => k.Type == 1 && k.Name == "html");
                if (html != null)
                {
                    html.Open = true; openSet.Add(html.Backend);
                    var body = html.Kids.FirstOrDefault(k => k.Type == 1 && k.Name == "body");
                    if (body != null) { body.Open = true; openSet.Add(body.Backend); }
                }
            }
            sel = keep > 0 && byBackend.TryGetValue(keep, out var again) ? again : null;
            RenderTree();
            UpdateCrumbs();
            CountText.Text = byBackend.Values.Count(x => x.Type == 1).ToString("N0", CultureInfo.CurrentCulture) + " элем.";
            _ = LoadDetails();
        }

        N Parse(JsonElement e, N? parent)
        {
            var n = new N { Parent = parent, Id = Int(e, "nodeId"), Backend = Int(e, "backendNodeId"), Type = Int(e, "nodeType") };
            n.Name = Str(e, "localName");
            if (n.Name == "") n.Name = Str(e, "nodeName");
            n.Value = Str(e, "nodeValue");
            n.Open = openSet.Contains(n.Backend);
            if (e.TryGetProperty("attributes", out var at) && at.ValueKind == JsonValueKind.Array)
            {
                var l = at.EnumerateArray().Select(x => x.GetString() ?? "").ToList();
                for (int i = 0; i + 1 < l.Count; i += 2) n.Attrs.Add((l[i], l[i + 1]));
            }
            if (e.TryGetProperty("children", out var ch) && ch.ValueKind == JsonValueKind.Array)
                foreach (var c in ch.EnumerateArray()) n.Kids.Add(Parse(c, n));
            if (e.TryGetProperty("shadowRoots", out var sr) && sr.ValueKind == JsonValueKind.Array)
                foreach (var c in sr.EnumerateArray()) n.Kids.Add(Parse(c, n));
            if (e.TryGetProperty("contentDocument", out var cd) && cd.ValueKind == JsonValueKind.Object)
                n.Kids.Add(Parse(cd, n));
            return n;
        }

        void Index(N n)
        {
            if (n.Backend > 0) byBackend[n.Backend] = n;
            foreach (var k in n.Kids) Index(k);
        }

        static bool Vis(N n) => !(n.Type == 3 && string.IsNullOrWhiteSpace(n.Value));
        static bool HasKids(N n) => n.Kids.Any(Vis);

        void ShowEmpty(string text)
        {
            TreePanel.Children.Clear(); rowOf.Clear(); visible.Clear();
            EmptyText.Text = text;
            EmptyText.Visibility = Visibility.Visible;
            CountText.Text = "";
            Crumbs.Children.Clear();
            ClearDetails();
        }

        void RenderTree()
        {
            TreePanel.Children.Clear(); rowOf.Clear(); visible.Clear();
            if (root == null) { ShowEmpty("Откройте сайт, чтобы посмотреть его код"); return; }
            string q = SearchBox.Text.Trim();
            if (q.Length > 0) { RenderSearch(q); return; }
            EmptyText.Visibility = Visibility.Collapsed;
            foreach (var k in root.Kids) Walk(k, 0);
            UpdateRowStyles();
        }

        void Walk(N n, int depth)
        {
            if (!Vis(n)) return;
            visible.Add(n);
            TreePanel.Children.Add(MakeRow(n, depth, false));
            if (!n.Open) return;
            var kids = n.Kids.Where(Vis).ToList();
            int shown = 0;
            foreach (var k in kids)
            {
                if (!n.ShowAll && shown >= 300) break;
                Walk(k, depth + 1);
                shown++;
            }
            if (kids.Count > shown)
            {
                var more = new TextBlock
                {
                    Text = $"… ещё {kids.Count - shown} — нажмите, чтобы показать",
                    Foreground = cAccent, FontSize = 11.5, Cursor = Cursors.Hand,
                    Margin = new Thickness((depth + 1) * 14 + 24, 3, 0, 5)
                };
                more.MouseLeftButtonDown += (_, e) => { n.ShowAll = true; e.Handled = true; RenderTree(); };
                TreePanel.Children.Add(more);
            }
        }

        void RenderSearch(string q)
        {
            string ql = q.ToLowerInvariant();
            var res = new List<N>();
            void Scan(N n)
            {
                if (res.Count >= 300) return;
                if (Match(n, ql)) res.Add(n);
                foreach (var k in n.Kids) Scan(k);
            }
            if (root != null) Scan(root);
            foreach (var n in res)
            {
                visible.Add(n);
                TreePanel.Children.Add(MakeRow(n, 0, true));
            }
            if (res.Count == 0) { EmptyText.Text = "Ничего не найдено"; EmptyText.Visibility = Visibility.Visible; }
            else EmptyText.Visibility = Visibility.Collapsed;
            StatusText.Text = res.Count >= 300 ? "Показаны первые 300 совпадений" : $"Найдено: {res.Count}";
            UpdateRowStyles();
        }

        static bool Match(N n, string ql)
        {
            if (n.Type == 1)
            {
                string id = n.Attr("id").ToLowerInvariant(), cls = n.Attr("class").ToLowerInvariant();
                if (ql.StartsWith("#")) return ql.Length > 1 && id.Contains(ql.Substring(1));
                if (ql.StartsWith(".")) return ql.Length > 1 && cls.Contains(ql.Substring(1));
                if (n.Name.ToLowerInvariant().Contains(ql) || id.Contains(ql) || cls.Contains(ql)) return true;
                foreach (var a in n.Attrs)
                    if (a.v.ToLowerInvariant().Contains(ql)) return true;
                return false;
            }
            if (n.Type == 3 || n.Type == 8) return n.Value.ToLowerInvariant().Contains(ql);
            return false;
        }

        Border MakeRow(N n, int depth, bool flat)
        {
            var row = new Border
            {
                CornerRadius = new CornerRadius(7), Margin = new Thickness(4, 0.5, 4, 0.5),
                Padding = new Thickness(0, 2.5, 6, 2.5), Background = Brushes.Transparent
            };
            bool kids = !flat && HasKids(n);
            var arrow = new TextBlock
            {
                Width = 18, FontFamily = Icons, FontSize = 9, Foreground = cDim, TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(flat ? 4 : depth * 14 + 2, 0, 0, 0),
                Text = kids ? (n.Open ? "" : "") : ""
            };
            DockPanel.SetDock(arrow, Dock.Left);
            if (kids)
            {
                arrow.Cursor = Cursors.Hand;
                arrow.MouseLeftButtonDown += (_, e) => { e.Handled = true; Toggle(n); };
            }
            var dock = new DockPanel();
            dock.Children.Add(arrow);
            dock.Children.Add(MakeLabel(n));
            row.Child = dock;

            row.MouseEnter += (_, _) => { if (n != sel) row.Background = cHover; HoverHL(n); };
            row.MouseLeave += (_, _) => { if (n != sel) row.Background = Brushes.Transparent; HoverOff(); };
            row.MouseLeftButtonDown += (_, e) =>
            {
                Select(n, false);
                if (e.ClickCount == 2 && kids) Toggle(n);
            };
            rowOf[n] = row;
            return row;
        }

        TextBlock MakeLabel(N n)
        {
            var tb = new TextBlock
            {
                FontFamily = Mono, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            void Add(string t, Brush b) => tb.Inlines.Add(new Run(t) { Foreground = b });
            switch (n.Type)
            {
                case 1:
                    Add(n.Name, cTag);
                    string id = n.Attr("id");
                    if (id != "") Add("  #" + id, cId);
                    var cls = n.Attr("class").Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    foreach (var c in cls.Take(3)) Add("  ." + c, cCls);
                    if (cls.Length > 3) Add("  +" + (cls.Length - 3), cFaint);
                    var only = n.Kids.Where(Vis).ToList();
                    if (only.Count == 1 && only[0].Type == 3)
                        Add("   “" + Trim(only[0].Value, 60) + "”", cFaint);
                    break;
                case 3: Add("“" + Trim(n.Value, 90) + "”", cDim); break;
                case 8: Add("<!-- " + Trim(n.Value, 70) + " -->", cCmt); break;
                case 10: Add("<!DOCTYPE " + n.Name + ">", cFaint); break;
                case 9: Add("#document", cAttr); break;
                case 11: Add("#shadow-root", cAttr); break;
                default: Add(n.Name, cDim); break;
            }
            return tb;
        }

        static string Trim(string s, int max)
        {
            s = Regex.Replace(s ?? "", @"\s+", " ").Trim();
            return s.Length > max ? s.Substring(0, max) + "…" : s;
        }

        void Toggle(N n)
        {
            n.Open = !n.Open;
            if (n.Open) openSet.Add(n.Backend); else openSet.Remove(n.Backend);
            RenderTree();
        }

        void UpdateRowStyles()
        {
            foreach (var kv in rowOf)
                kv.Value.Background = kv.Key == sel ? cSel : (kv.Value.IsMouseOver ? cHover : Brushes.Transparent);
        }

        // ---------- выбор узла ----------
        void Select(N? n, bool reveal)
        {
            if (reveal && n != null)
            {
                for (var p = n.Parent; p != null; p = p.Parent)
                    if (!p.Open) { p.Open = true; openSet.Add(p.Backend); }
                sel = n;
                if (SearchBox.Text.Length > 0) SearchBox.Text = "";   // RenderTree вызовется из Search_Changed
                else RenderTree();
            }
            else
            {
                sel = n;
                UpdateRowStyles();
            }
            if (n != null)
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    if (rowOf.TryGetValue(n, out var rb)) rb.BringIntoView();
                }));
            UpdateCrumbs();
            _ = LoadDetails();
        }

        void UpdateCrumbs()
        {
            Crumbs.Children.Clear();
            bool has = sel != null && sel.Type == 1;
            Actions.IsEnabled = has;
            Actions.Opacity = has ? 1 : 0.4;
            if (sel == null)
            {
                Crumbs.Children.Add(new TextBlock
                {
                    Text = "Элемент не выбран — кликните строку в дереве или нажмите ⌖ и выберите на странице",
                    Foreground = cDim, FontSize = 11.5, TextWrapping = TextWrapping.Wrap
                });
                return;
            }
            var chain = new List<N>();
            for (var p = sel; p != null; p = p.Parent)
                if (p.Type == 1 || p == sel) chain.Insert(0, p);
            bool cut = chain.Count > 5;
            if (cut) chain = chain.Skip(chain.Count - 5).ToList();
            if (cut) Crumbs.Children.Add(new TextBlock { Text = "… ›", Foreground = cFaint, Margin = new Thickness(2, 3, 4, 0) });
            for (int i = 0; i < chain.Count; i++)
            {
                var n = chain[i];
                string t = n.Type == 1 ? n.Name + (n.Attr("id") != "" ? "#" + n.Attr("id") : "") : (n.Type == 3 ? "текст" : n.Name);
                var chip = new Border
                {
                    CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(0, 0, 2, 2),
                    Background = n == sel ? cTabOn : Brushes.Transparent, Cursor = Cursors.Hand,
                    Child = new TextBlock { Text = t, FontFamily = Mono, FontSize = 11.5, Foreground = n == sel ? Brushes.White : cDim }
                };
                var target = n;
                chip.MouseLeftButtonUp += (_, _) => Select(target, true);
                Crumbs.Children.Add(chip);
                if (i < chain.Count - 1)
                    Crumbs.Children.Add(new TextBlock { Text = "›", Foreground = cFaint, Margin = new Thickness(0, 2, 2, 0) });
            }
        }

        // ---------- подсветка на странице ----------
        void HoverHL(N n)
        {
            if (core == null || n.Type != 1 || picking) return;
            _ = Cdp("Overlay.highlightNode", new { highlightConfig = HL, nodeId = n.Id });
        }
        void HoverOff()
        {
            if (core == null || picking) return;
            _ = Cdp("Overlay.hideHighlight");
        }

        // ---------- выбор кликом по странице ----------
        async void Pick_Click(object s, MouseButtonEventArgs e) => await SetPick(!picking);

        async Task SetPick(bool on)
        {
            if (core == null) return;
            picking = on;
            if (on) PickBtn.Background = cTabOn; else PickBtn.ClearValue(Border.BackgroundProperty);
            Status(on ? "Наведите курсор на элемент страницы и кликните по нему" : null);
            await Cdp("Overlay.setInspectMode", new { mode = on ? "searchForNode" : "none", highlightConfig = HL });
            if (!on) await Cdp("Overlay.hideHighlight");
        }

        async void OnInspectNode(object? s, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
        {
            int backend;
            try { using var d = JsonDocument.Parse(e.ParameterObjectAsJson); backend = Int(d.RootElement, "backendNodeId"); }
            catch { return; }
            await SetPick(false);
            if (!byBackend.ContainsKey(backend)) await LoadTree();   // страница успела измениться
            if (byBackend.TryGetValue(backend, out var n))
            {
                Select(n, true);
                Activate();
            }
        }

        // =====================================================================
        //  Вкладки подробностей
        // =====================================================================
        void Tab_Click(object s, MouseButtonEventArgs e)
        {
            if (s is Border b && b.Tag is string t) SetTab(t);
        }

        void SetTab(string t)
        {
            tab = t;
            foreach (var o in TabBar.Children)
            {
                if (o is not Border b) continue;
                bool on = (string)b.Tag == t;
                if (on) b.Background = cTabOn; else b.ClearValue(Border.BackgroundProperty);
                if (b.Child is TextBlock tb) tb.Foreground = on ? Brushes.White : cDim;
            }
            StylesHost.Visibility = t == "styles" ? Visibility.Visible : Visibility.Collapsed;
            BoxHost.Visibility = t == "box" ? Visibility.Visible : Visibility.Collapsed;
            CompHost.Visibility = t == "comp" ? Visibility.Visible : Visibility.Collapsed;
            AttrHost.Visibility = t == "attr" ? Visibility.Visible : Visibility.Collapsed;
            HtmlHost.Visibility = t == "html" ? Visibility.Visible : Visibility.Collapsed;
            _ = LoadDetails();
        }

        void ClearDetails()
        {
            StylesPanel.Children.Clear(); BoxPanel.Children.Clear(); CompPanel.Children.Clear();
            AttrPanel.Children.Clear(); HtmlBox.Text = "";
        }

        async Task LoadDetails()
        {
            int t = ++ticket;
            var n = sel;
            if (core == null || n == null)
            {
                ClearDetails();
                var hint = Note("Выберите элемент: кликните строку в дереве или нажмите значок ⌖ вверху и кликните по странице.");
                switch (tab)
                {
                    case "styles": StylesPanel.Children.Add(hint); break;
                    case "box": BoxPanel.Children.Add(hint); break;
                    case "comp": CompPanel.Children.Add(hint); break;
                    case "attr": AttrPanel.Children.Add(hint); break;
                }
                return;
            }
            try
            {
                switch (tab)
                {
                    case "styles": await FillStyles(n, t); break;
                    case "box": await FillBox(n, t); break;
                    case "comp": await FillComputed(n, t); break;
                    case "attr": FillAttrs(n); break;
                    case "html": await FillHtml(n, t); break;
                }
            }
            catch { }
        }

        TextBlock Note(string text) => new TextBlock
        {
            Text = text, Foreground = cDim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 8, 4, 8), LineHeight = 19
        };

        TextBlock Caption(string text) => new TextBlock
        {
            Text = text, FontSize = 10.5, Foreground = cFaint, FontWeight = FontWeights.SemiBold, Margin = new Thickness(4, 6, 0, 4)
        };

        Border Card(UIElement child, Thickness? pad = null) => new Border
        {
            Background = cCard, CornerRadius = new CornerRadius(10), Padding = pad ?? new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 8), Child = child
        };

        // ---------- Стили ----------
        async Task FillStyles(N n, int t)
        {
            if (n.Type != 1)
            {
                StylesPanel.Children.Clear();
                StylesPanel.Children.Add(Note("Стили есть только у элементов (тегов). Выберите тег, а не текст."));
                return;
            }
            var r = await Cdp("CSS.getMatchedStylesForNode", new { nodeId = n.Id });
            if (t != ticket) return;
            StylesPanel.Children.Clear();

            // 1) собственные стили элемента — можно править
            StylesPanel.Children.Add(Caption("СТИЛЬ ЭЛЕМЕНТА — меняйте и кликните вне поля"));
            string inline = n.Attr("style");
            string orig = FormatDecl(inline);
            var box = new TextBox
            {
                Style = (Style)FindResource("Edit"), Text = orig, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                FontFamily = Mono, FontSize = 12, MinHeight = 34
            };
            var hint = new TextBlock
            {
                Text = "пример:  color: tomato;   font-size: 20px;", Foreground = cFaint, FontFamily = Mono, FontSize = 11.5,
                IsHitTestVisible = false, Margin = new Thickness(10, 8, 0, 0), Visibility = orig == "" ? Visibility.Visible : Visibility.Collapsed
            };
            box.TextChanged += (_, _) => hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            box.LostFocus += async (_, _) =>
            {
                if (box.Text == orig) return;
                string v = Regex.Replace(box.Text, @"\s*[\r\n]+\s*", " ").Trim();
                await SetAttr(n, "style", v);
                orig = box.Text;
                Toast("Стиль применён");
            };
            var host = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            host.Children.Add(box);
            host.Children.Add(hint);
            StylesPanel.Children.Add(host);

            // 2) правила CSS, подходящие элементу (сначала самые «сильные»)
            if (r != null && r.Value.TryGetProperty("matchedCSSRules", out var rules) && rules.ValueKind == JsonValueKind.Array)
            {
                StylesPanel.Children.Add(Caption("ПРАВИЛА CSS ИЗ ПРИМЕНЁННЫХ К ЭЛЕМЕНТУ"));
                int shown = 0;
                foreach (var item in rules.EnumerateArray().Reverse())
                {
                    if (!item.TryGetProperty("rule", out var rule)) continue;
                    string origin = Str(rule, "origin");
                    if (origin == "user-agent" && !showUA) continue;
                    string selector = rule.TryGetProperty("selectorList", out var sl) ? Str(sl, "text") : "";
                    var sp = new StackPanel();
                    var head = new Grid();
                    head.Children.Add(new TextBlock
                    {
                        Text = selector, Foreground = cTag, FontFamily = Mono, FontSize = 12, TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 0, 80, 3)
                    });
                    head.Children.Add(new TextBlock
                    {
                        Text = origin switch { "user-agent" => "браузер", "inspector" => "правка", "injected" => "расширение", _ => "страница" },
                        Foreground = cFaint, FontSize = 10.5, HorizontalAlignment = HorizontalAlignment.Right
                    });
                    sp.Children.Add(head);
                    int props = 0;
                    if (rule.TryGetProperty("style", out var st) && st.TryGetProperty("cssProperties", out var cp) && cp.ValueKind == JsonValueKind.Array)
                        foreach (var p in cp.EnumerateArray())
                        {
                            if (Bool(p, "implicit")) continue;
                            string name = Str(p, "name");
                            if (name == "") continue;
                            sp.Children.Add(Decl(name, Str(p, "value"), Bool(p, "disabled"), Bool(p, "important")));
                            props++;
                        }
                    if (props == 0) continue;
                    StylesPanel.Children.Add(Card(sp));
                    shown++;
                }
                if (shown == 0) StylesPanel.Children.Add(Note("Для этого элемента нет подходящих правил CSS."));
            }

            // переключатель стилей браузера
            var tog = new Border
            {
                CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 0, 8),
                Background = cCard, Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Left,
                Child = new TextBlock { Text = showUA ? "Скрыть стили браузера" : "Показать стили браузера", FontSize = 11.5, Foreground = cDim }
            };
            tog.MouseLeftButtonUp += async (_, _) => { showUA = !showUA; await FillStyles(n, ++ticket); };
            StylesPanel.Children.Add(tog);
        }

        static string FormatDecl(string s)
        {
            var parts = s.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0);
            return string.Join("\n", parts.Select(x => x + ";"));
        }

        TextBlock Decl(string name, string value, bool disabled, bool important)
        {
            var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, FontFamily = Mono, FontSize = 12, Margin = new Thickness(0, 1, 0, 1) };
            tb.Inlines.Add(new Run(name) { Foreground = cAttr });
            tb.Inlines.Add(new Run(": ") { Foreground = cDim });
            var col = FindColor(name, value);
            if (col != null)
            {
                var sw = new Border
                {
                    Width = 11, Height = 11, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(col.Value),
                    BorderBrush = B("#80FFFFFF"), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 5, 0)
                };
                tb.Inlines.Add(new InlineUIContainer(sw) { BaselineAlignment = BaselineAlignment.Center });
            }
            tb.Inlines.Add(new Run(value + (important ? " !important" : "")) { Foreground = cVal });
            tb.Inlines.Add(new Run(";") { Foreground = cDim });
            if (disabled) { tb.TextDecorations = TextDecorations.Strikethrough; tb.Opacity = 0.55; }
            return tb;
        }

        static Color? FindColor(string name, string value)
        {
            try
            {
                var m = Regex.Match(value, @"rgba?\(\s*(\d+)[,\s]+(\d+)[,\s]+(\d+)(?:\s*[,/]\s*([\d.]+)(%?))?\s*\)");
                if (m.Success)
                {
                    double a = 1;
                    if (m.Groups[4].Success)
                    {
                        a = double.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture);
                        if (m.Groups[5].Value == "%") a /= 100;
                    }
                    return Color.FromArgb((byte)Math.Round(Math.Clamp(a, 0, 1) * 255),
                        (byte)Math.Min(255, int.Parse(m.Groups[1].Value)), (byte)Math.Min(255, int.Parse(m.Groups[2].Value)),
                        (byte)Math.Min(255, int.Parse(m.Groups[3].Value)));
                }
                m = Regex.Match(value, @"#([0-9a-fA-F]{8}|[0-9a-fA-F]{6}|[0-9a-fA-F]{3})\b");
                if (m.Success)
                {
                    string h = m.Groups[1].Value;
                    if (h.Length == 3) h = string.Concat(h.Select(ch => new string(ch, 2)));
                    byte rr = Convert.ToByte(h.Substring(0, 2), 16), gg = Convert.ToByte(h.Substring(2, 2), 16), bb = Convert.ToByte(h.Substring(4, 2), 16);
                    byte aa = h.Length == 8 ? Convert.ToByte(h.Substring(6, 2), 16) : (byte)255;
                    return Color.FromArgb(aa, rr, gg, bb);
                }
                if (name.Contains("color") && Regex.IsMatch(value.Trim(), "^[a-zA-Z]+$"))
                {
                    string v = value.Trim().ToLowerInvariant();
                    if (v is "inherit" or "initial" or "unset" or "currentcolor" or "transparent" or "revert") return null;
                    return (Color)ColorConverter.ConvertFromString(v);
                }
            }
            catch { }
            return null;
        }

        // ---------- Размеры (box model) ----------
        async Task FillBox(N n, int t)
        {
            if (n.Type != 1) { BoxPanel.Children.Clear(); BoxPanel.Children.Add(Note("Размеры есть только у элементов (тегов).")); return; }
            var r = await Cdp("DOM.getBoxModel", new { nodeId = n.Id });
            if (t != ticket) return;
            BoxPanel.Children.Clear();
            if (r == null || !r.Value.TryGetProperty("model", out var m))
            {
                BoxPanel.Children.Add(Note("У этого элемента нет размеров на странице (он скрыт или не отображается)."));
                return;
            }
            double[] Q(string k) => m.TryGetProperty(k, out var a) && a.ValueKind == JsonValueKind.Array
                ? a.EnumerateArray().Select(x => x.GetDouble()).ToArray() : new double[8];
            double[] mg = Q("margin"), bd = Q("border"), pd = Q("padding"), ct = Q("content");
            double[] Diff(double[] outer, double[] inner) => new[]
            {
                inner[1] - outer[1],      // сверху
                outer[2] - inner[2],      // справа
                outer[5] - inner[5],      // снизу
                inner[0] - outer[0]       // слева
            };
            double w = m.TryGetProperty("width", out var we) ? we.GetDouble() : ct[2] - ct[0];
            double h = m.TryGetProperty("height", out var he) ? he.GetDouble() : ct[5] - ct[1];
            double cw = ct[2] - ct[0], ch = ct[5] - ct[1];

            var content = new Border
            {
                Background = B("#66A4C2F4"), CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 10, 8, 10),
                Child = new TextBlock { Text = F(cw) + " × " + F(ch), HorizontalAlignment = HorizontalAlignment.Center, FontFamily = Mono, FontSize = 12 }
            };
            var padL = Layer("padding", "#66B6D7A8", Diff(pd, ct), content);
            var bordL = Layer("border", "#66FFE599", Diff(bd, pd), padL);
            var margL = Layer("margin", "#66F6B26B", Diff(mg, bd), bordL);
            margL.Margin = new Thickness(0, 4, 0, 10);
            BoxPanel.Children.Add(margL);

            var info = new StackPanel();
            info.Children.Add(Line("Размер элемента", F(w) + " × " + F(h) + " px"));
            info.Children.Add(Line("Содержимое", F(cw) + " × " + F(ch) + " px"));
            info.Children.Add(Line("Положение на странице", "x " + F(bd[0]) + ",  y " + F(bd[1])));
            BoxPanel.Children.Add(Card(info));
        }

        static string F(double d) => Math.Round(d, 1).ToString("0.##", CultureInfo.InvariantCulture);

        UIElement Line(string k, string v)
        {
            var g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(new TextBlock { Text = k, Foreground = cDim });
            var val = new TextBlock { Text = v, FontFamily = Mono, FontSize = 12, Foreground = cText };
            Grid.SetColumn(val, 1);
            g.Children.Add(val);
            return g;
        }

        Border Layer(string title, string hex, double[] v, UIElement inner)
        {
            TextBlock Num(double d) => new TextBlock
            {
                Text = Math.Abs(d) < 0.05 ? "0" : F(d), FontFamily = Mono, FontSize = 11.5,
                Foreground = Math.Abs(d) < 0.05 ? cFaint : cText, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 1, 5, 1)
            };
            var g = new Grid();
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var cap = new TextBlock { Text = title, FontSize = 10, Foreground = cDim, Margin = new Thickness(2, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            Grid.SetColumnSpan(cap, 3);
            var top = Num(v[0]); Grid.SetColumnSpan(top, 3);
            var left = Num(v[3]); Grid.SetRow(left, 1);
            Grid.SetRow(inner, 1); Grid.SetColumn(inner, 1);
            var right = Num(v[1]); Grid.SetRow(right, 1); Grid.SetColumn(right, 2);
            var bottom = Num(v[2]); Grid.SetRow(bottom, 2); Grid.SetColumnSpan(bottom, 3);
            g.Children.Add(cap); g.Children.Add(top); g.Children.Add(left); g.Children.Add(inner); g.Children.Add(right); g.Children.Add(bottom);
            return new Border
            {
                Background = B(hex), CornerRadius = new CornerRadius(10), Padding = new Thickness(6, 3, 6, 3),
                BorderBrush = B("#33FFFFFF"), BorderThickness = new Thickness(1), Child = g
            };
        }

        // ---------- Вычислено ----------
        static readonly string[] KeyProps =
        {
            "display", "position", "z-index", "width", "height", "margin", "padding", "box-sizing", "overflow-x", "overflow-y",
            "color", "background-color", "background-image", "opacity", "font-family", "font-size", "font-weight", "line-height",
            "text-align", "flex-direction", "justify-content", "align-items", "gap", "border-radius", "cursor", "visibility"
        };

        async Task FillComputed(N n, int t)
        {
            if (n.Type != 1) { CompPanel.Children.Clear(); CompPanel.Children.Add(Note("Вычисленные стили есть только у элементов (тегов).")); return; }
            var r = await Cdp("CSS.getComputedStyleForNode", new { nodeId = n.Id });
            if (t != ticket) return;
            compList = new();
            if (r != null && r.Value.TryGetProperty("computedStyle", out var cs) && cs.ValueKind == JsonValueKind.Array)
                foreach (var p in cs.EnumerateArray()) compList.Add((Str(p, "name"), Str(p, "value")));
            RenderComputed();
        }

        void CompFilter_Changed(object s, TextChangedEventArgs e) => RenderComputed();

        void RenderComputed()
        {
            CompPanel.Children.Clear();
            if (compList.Count == 0) { CompPanel.Children.Add(Note("Нет данных.")); return; }
            string f = CompFilter.Text.Trim().ToLowerInvariant();
            var dict = compList.GroupBy(x => x.name).ToDictionary(g => g.Key, g => g.First().value);
            var rows = new List<(string name, string value)>();
            if (f.Length == 0)
            {
                foreach (var k in KeyProps)
                {
                    if (k == "margin") rows.Add(("margin", string.Join(" ", new[] { "top", "right", "bottom", "left" }.Select(d => dict.GetValueOrDefault("margin-" + d, "0")))));
                    else if (k == "padding") rows.Add(("padding", string.Join(" ", new[] { "top", "right", "bottom", "left" }.Select(d => dict.GetValueOrDefault("padding-" + d, "0")))));
                    else if (k == "border-radius") rows.Add((k, dict.GetValueOrDefault("border-top-left-radius", "0px")));
                    else if (dict.TryGetValue(k, out var v)) rows.Add((k, v));
                }
                CompPanel.Children.Add(Note("Главные свойства. Введите слово в поле выше, чтобы найти любое другое."));
            }
            else
                rows = compList.Where(x => x.name.ToLowerInvariant().Contains(f) || x.value.ToLowerInvariant().Contains(f)).Take(150).ToList();

            if (rows.Count == 0) { CompPanel.Children.Add(Note("Ничего не найдено.")); return; }
            var sp = new StackPanel();
            foreach (var (name, value) in rows)
            {
                var g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.Children.Add(new TextBlock { Text = name, Foreground = cAttr, FontFamily = Mono, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });
                var v = new TextBlock { TextWrapping = TextWrapping.Wrap, FontFamily = Mono, FontSize = 12 };
                var col = FindColor(name, value);
                if (col != null)
                    v.Inlines.Add(new InlineUIContainer(new Border
                    {
                        Width = 11, Height = 11, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(col.Value),
                        BorderBrush = B("#80FFFFFF"), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 5, 0)
                    }) { BaselineAlignment = BaselineAlignment.Center });
                v.Inlines.Add(new Run(value) { Foreground = cVal });
                Grid.SetColumn(v, 1);
                g.Children.Add(v);
                sp.Children.Add(g);
            }
            CompPanel.Children.Add(Card(sp));
        }

        // ---------- Атрибуты ----------
        void FillAttrs(N n)
        {
            AttrPanel.Children.Clear();
            if (n.Type == 3 || n.Type == 8)
            {
                AttrPanel.Children.Add(Caption(n.Type == 3 ? "ТЕКСТ" : "КОММЕНТАРИЙ"));
                string orig = n.Value;
                var tb = new TextBox
                {
                    Style = (Style)FindResource("Edit"), Text = n.Value, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                    MinHeight = 60, FontSize = 12.5
                };
                tb.LostFocus += async (_, _) =>
                {
                    if (tb.Text == orig) return;
                    await Cdp("DOM.setNodeValue", new { nodeId = n.Id, value = tb.Text });
                    n.Value = orig = tb.Text;
                    RenderTree();
                    Toast("Текст изменён");
                };
                AttrPanel.Children.Add(tb);
                return;
            }
            if (n.Type != 1) { AttrPanel.Children.Add(Note("У этого узла нет атрибутов.")); return; }

            AttrPanel.Children.Add(Caption("АТРИБУТЫ — меняйте значение и кликните вне поля"));
            var list = new StackPanel();
            foreach (var a in n.Attrs.ToList())
            {
                string name = a.k, orig = a.v;
                var g = new Grid { Margin = new Thickness(0, 0, 0, 5) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.Children.Add(new TextBlock
                {
                    Text = name, Foreground = cAttr, FontFamily = Mono, FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = name
                });
                var tb = new TextBox { Style = (Style)FindResource("Edit"), Text = a.v, FontFamily = Mono, FontSize = 12, TextWrapping = TextWrapping.Wrap };
                Grid.SetColumn(tb, 1);
                tb.LostFocus += async (_, _) =>
                {
                    if (tb.Text == orig) return;
                    await SetAttr(n, name, tb.Text);
                    orig = tb.Text;
                    Toast("Атрибут «" + name + "» изменён");
                };
                g.Children.Add(tb);
                var del = IconBtn("", "Удалить атрибут");
                Grid.SetColumn(del, 2);
                del.MouseLeftButtonUp += async (_, _) =>
                {
                    await Cdp("DOM.removeAttribute", new { nodeId = n.Id, name });
                    n.Attrs.RemoveAll(x => x.k == name);
                    RenderTree();
                    FillAttrs(n);
                };
                g.Children.Add(del);
                list.Children.Add(g);
            }
            if (n.Attrs.Count == 0) list.Children.Add(new TextBlock { Text = "Атрибутов нет", Foreground = cDim, Margin = new Thickness(2, 2, 0, 4) });
            AttrPanel.Children.Add(list);

            // добавление нового атрибута
            AttrPanel.Children.Add(Caption("ДОБАВИТЬ АТРИБУТ"));
            var add = new Grid();
            add.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
            add.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            add.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var nn = new TextBox { Style = (Style)FindResource("Edit"), FontFamily = Mono, FontSize = 12, ToolTip = "Название (например, title)" };
            var nv = new TextBox { Style = (Style)FindResource("Edit"), FontFamily = Mono, FontSize = 12, Margin = new Thickness(5, 0, 0, 0), ToolTip = "Значение" };
            Grid.SetColumn(nv, 1);
            var ok = IconBtn("", "Добавить");
            Grid.SetColumn(ok, 2);
            async void Commit()
            {
                string k = nn.Text.Trim();
                if (k.Length == 0 || Regex.IsMatch(k, @"[\s""'<>/=]")) { Toast("Название атрибута некорректно"); return; }
                await SetAttr(n, k, nv.Text);
                FillAttrs(n);
                Toast("Атрибут добавлен");
            }
            ok.MouseLeftButtonUp += (_, _) => Commit();
            nv.KeyDown += (_, e) => { if (e.Key == Key.Enter) Commit(); };
            add.Children.Add(nn); add.Children.Add(nv); add.Children.Add(ok);
            AttrPanel.Children.Add(add);
        }

        Border IconBtn(string glyph, string tip)
        {
            var b = new Border
            {
                Width = 28, Height = 28, CornerRadius = new CornerRadius(8), Margin = new Thickness(4, 0, 0, 0), Cursor = Cursors.Hand,
                Background = Brushes.Transparent, ToolTip = tip, VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = glyph, FontFamily = Icons, FontSize = 11, Foreground = cDim, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            b.MouseEnter += (_, _) => b.Background = cHover;
            b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
            return b;
        }

        async Task SetAttr(N n, string name, string value)
        {
            if (value.Length == 0 && name == "style")
                await Cdp("DOM.removeAttribute", new { nodeId = n.Id, name });
            else
                await Cdp("DOM.setAttributeValue", new { nodeId = n.Id, name, value });
            int i = n.Attrs.FindIndex(x => x.k == name);
            if (value.Length == 0 && name == "style") { if (i >= 0) n.Attrs.RemoveAt(i); }
            else if (i >= 0) n.Attrs[i] = (name, value);
            else n.Attrs.Add((name, value));
            RenderTree();
        }

        // ---------- HTML ----------
        async Task FillHtml(N n, int t)
        {
            var r = await Cdp("DOM.getOuterHTML", new { nodeId = n.Id });
            if (t != ticket) return;
            string html = r != null ? Str(r.Value, "outerHTML") : "";
            HtmlBox.Tag = null;
            if (html.Length > 200_000) { html = html.Substring(0, 200_000) + "\n<!-- … обрезано … -->"; HtmlBox.Tag = "big"; }
            HtmlBox.Text = html;
        }

        async void HtmlBtn_Click(object s, MouseButtonEventArgs e)
        {
            if (s is not Border b || b.Tag is not string act) return;
            if (act == "copy") { Copy(HtmlBox.Text, "HTML скопирован"); return; }
            var n = sel;
            if (n == null || core == null) return;
            if ((string?)HtmlBox.Tag == "big") { Toast("Слишком большой элемент — правка отключена"); return; }
            await Cdp("DOM.setOuterHTML", new { nodeId = n.Id, outerHTML = HtmlBox.Text });
            Toast("HTML применён");
            await LoadTree();
        }

        // =====================================================================
        //  Быстрые действия
        // =====================================================================
        async void Action_Click(object s, MouseButtonEventArgs e)
        {
            if (s is not Border b || b.Tag is not string act) return;
            var n = sel;
            if (n == null || n.Type != 1 || core == null) return;
            switch (act)
            {
                case "show":
                    await Cdp("DOM.scrollIntoViewIfNeeded", new { nodeId = n.Id });
                    await Cdp("Overlay.highlightNode", new { highlightConfig = HL, nodeId = n.Id });
                    await Task.Delay(1500);
                    if (!picking) await Cdp("Overlay.hideHighlight");
                    break;
                case "sel": Copy(Selector(n), "Селектор скопирован"); break;
                case "html":
                    var r = await Cdp("DOM.getOuterHTML", new { nodeId = n.Id });
                    Copy(r != null ? Str(r.Value, "outerHTML") : "", "HTML скопирован");
                    break;
                case "del":
                    if (n.Parent == null) return;
                    await Cdp("DOM.removeNode", new { nodeId = n.Id });
                    var p = n.Parent;
                    p.Kids.Remove(n);
                    byBackend.Remove(n.Backend);
                    sel = null;
                    RenderTree();
                    Select(p.Type == 1 ? p : null, false);
                    Toast("Элемент удалён со страницы");
                    break;
            }
        }

        static string Selector(N n)
        {
            var parts = new List<string>();
            for (var c = n; c != null && c.Type == 1; c = c.Parent)
            {
                string id = c.Attr("id");
                if (id != "")
                {
                    parts.Insert(0, Regex.IsMatch(id, @"^[A-Za-z_][\w-]*$") ? c.Name + "#" + id : c.Name + "[id=\"" + id.Replace("\"", "\\\"") + "\"]");
                    break;
                }
                string seg = c.Name;
                var cls = c.Attr("class").Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Where(x => Regex.IsMatch(x, @"^[A-Za-z_][\w-]*$")).Take(2);
                foreach (var k in cls) seg += "." + k;
                if (c.Parent != null)
                {
                    var same = c.Parent.Kids.Where(k => k.Type == 1 && k.Name == c.Name).ToList();
                    if (same.Count > 1) seg += ":nth-of-type(" + (same.IndexOf(c) + 1) + ")";
                }
                parts.Insert(0, seg);
            }
            return string.Join(" > ", parts);
        }

        void Copy(string text, string msg)
        {
            try { Clipboard.SetText(text); Toast(msg); }
            catch { Toast("Не удалось скопировать"); }
        }

        // =====================================================================
        //  Окно: поиск, статус, прозрачность, размещение
        // =====================================================================
        void Search_Changed(object s, TextChangedEventArgs e)
        {
            SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            SearchClear.Visibility = SearchBox.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (root == null) return;
            RenderTree();
            if (SearchBox.Text.Length == 0) { DefaultStatus(); Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { if (sel != null && rowOf.TryGetValue(sel, out var rb)) rb.BringIntoView(); })); }
        }

        void SearchClear_Click(object s, MouseButtonEventArgs e) { SearchBox.Text = ""; SearchBox.Focus(); }

        async void Refresh_Click(object s, MouseButtonEventArgs e)
        {
            if (core == null) return;
            await LoadTree();
            Toast("Дерево обновлено");
        }

        void Close_Click(object s, MouseButtonEventArgs e) => CloseRequested?.Invoke();

        void Opacity_Click(object s, MouseButtonEventArgs e)
        {
            opacityIdx = (opacityIdx + 1) % opacityLevels.Length;
            ApplyOpacity();
            Toast("Прозрачность панели: " + (100 - (int)Math.Round(opacityLevels[opacityIdx] / 2.55)) + "%");
        }

        void ApplyOpacity() => Glass.Background = new SolidColorBrush(Color.FromArgb(opacityLevels[opacityIdx], 0x12, 0x13, 0x1C));

        void DefaultStatus() => Status(null);

        void Status(string? text)
        {
            StatusText.Foreground = cDim;
            StatusText.Text = text ?? "Наведите на строку — элемент подсветится на странице · F12 — закрыть";
        }

        void Toast(string text)
        {
            StatusText.Foreground = cAccent;
            StatusText.Text = text;
            toastTimer.Stop(); toastTimer.Start();
        }

        void Window_PreviewKeyDown(object s, KeyEventArgs e)
        {
            bool inText = Keyboard.FocusedElement is TextBox;
            if (e.Key == Key.F12) { e.Handled = true; CloseRequested?.Invoke(); return; }
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                if (picking) _ = SetPick(false);
                else if (inText) { Keyboard.ClearFocus(); }
                else CloseRequested?.Invoke();
                return;
            }
            if (inText || SearchBox.IsKeyboardFocused) return;
            int i = sel != null ? visible.IndexOf(sel) : -1;
            switch (e.Key)
            {
                case Key.Down: if (visible.Count > 0) Select(visible[Math.Min(visible.Count - 1, i + 1)], false); e.Handled = true; break;
                case Key.Up: if (visible.Count > 0) Select(visible[Math.Max(0, i - 1)], false); e.Handled = true; break;
                case Key.Right: if (sel != null && !sel.Open && HasKids(sel)) { Toggle(sel); } e.Handled = true; break;
                case Key.Left: if (sel != null && sel.Open) Toggle(sel); else if (sel?.Parent != null && sel.Parent.Type != 9) Select(sel.Parent, false); e.Handled = true; break;
            }
        }

        // ---------- размещение: справа от страницы; шапку можно перетащить, двойной клик — вернуть ----------
        public void DockTo(Rect r)
        {
            lastDock = r;
            if (floating || r.IsEmpty) return;
            Width = panelW;
            Height = Math.Max(320, r.Height - 16);
            Left = r.Right - Width - 8;
            Top = r.Top + 8;
        }

        void Header_Down(object s, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            if (e.ClickCount == 2) { floating = false; DockTo(lastDock); return; }
            double l = Left, t = Top;
            try { DragMove(); } catch { }
            if (Math.Abs(Left - l) > 1 || Math.Abs(Top - t) > 1) floating = true;
        }

        void StopDrag(object s, MouseButtonEventArgs e) => e.Handled = true;

        double gripStartW, gripStartX, gripRight;
        void Grip_Down(object s, MouseButtonEventArgs e)
        {
            gripStartW = Width; gripRight = Left + Width;
            gripStartX = PointToScreen(e.GetPosition(this)).X;
            WGrip.CaptureMouse();
            e.Handled = true;
        }
        void Grip_Move(object s, MouseEventArgs e)
        {
            if (!WGrip.IsMouseCaptured) return;
            double scale = 1;
            var src = PresentationSource.FromVisual(this);
            if (src?.CompositionTarget != null) scale = src.CompositionTarget.TransformFromDevice.M11;
            double cur = PointToScreen(Mouse.GetPosition(this)).X;
            double w = Math.Clamp(gripStartW + (gripStartX - cur) * scale, 330, 900);
            Width = panelW = w;
            Left = gripRight - w;
        }
        void Grip_Up(object s, MouseButtonEventArgs e) { WGrip.ReleaseMouseCapture(); }

        public void ShowAnimated()
        {
            Opacity = 0;
            Show();
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170)));
        }
    }
}
