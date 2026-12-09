using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LiteBrowser
{
    public partial class MainWindow
    {
        // =====================================================================
        //  Плитки сайтов и папки
        // =====================================================================
        Tile? openFolder;
        bool tileDragArmed;

        static int IndexOfRef(List<Tile> list, Tile t)
        {
            for (int i = 0; i < list.Count; i++)
                if (ReferenceEquals(list[i], t)) return i;
            return -1;
        }

        static List<Tile> CloneTiles(IEnumerable<Tile> src) =>
            src.Select(x => x.Items == null ? x : x with { Items = CloneTiles(x.Items) }).ToList();

        void CommitTiles()
        {
            if (edit == EditKind.None) SaveTiles();
            RenderTiles();
        }

        void RenderTiles()
        {
            tiles2Dirty = true;   // вторая стартовая страница (разделённый экран) перерисуется при показе
            if (split && StartPage2.Visibility == Visibility.Visible) RenderTiles2();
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
                if (t != null) { tiles.Add(t); CommitTiles(); }
            };
            TilesPanel.Children.Add(add);
        }

        void SetFg(TextBlock tb, bool white)
        {
            if (white) tb.Foreground = Brushes.White;
            else tb.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        }

        FrameworkElement MakeFolderGlyph(int count, bool white)
        {
            var path = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M1,5 Q1,2 4,2 H11 L14,5 H28 Q31,5 31,8 V24 Q31,27 28,27 H4 Q1,27 1,24 Z"),
                StrokeThickness = 1.8, StrokeLineJoin = PenLineJoin.Round,
                Width = 40, Height = 34, Stretch = Stretch.Uniform,
                Fill = new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            if (white) path.Stroke = Brushes.White;
            else path.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Fg");

            var box = new Grid { Width = 44, Height = 44 };
            box.Children.Add(path);
            if (count > 0)
            {
                var n = new TextBlock
                {
                    Text = count.ToString(), FontSize = 12, Margin = new Thickness(0, 6, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                };
                SetFg(n, white);
                box.Children.Add(n);
            }
            return box;
        }

        FrameworkElement MakeSiteIcon(Tile t, bool white)
        {
            var letter = new TextBlock
            {
                Text = (t.Name.Length > 0 ? char.ToUpper(t.Name[0]) : '?').ToString(),
                FontSize = 26,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            SetFg(letter, white);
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
            return box;
        }

        // parent != null — плитка показывается внутри открытой папки
        Button MakeTile(Tile t, Tile? parent = null)
        {
            bool inFolder = parent != null;
            bool isFolder = t.Items != null;
            List<Tile> Owner() => parent?.Items ?? tiles;

            FrameworkElement iconElement;
            if (t.Icon != null && (IsBuiltinIcon(t.Icon) || File.Exists(t.Icon)))
            {
                iconElement = new Border
                {
                    Width = 48, Height = 48, CornerRadius = new CornerRadius(10),
                    Background = IconBrush(t.Icon)
                };
            }
            else if (isFolder) iconElement = MakeFolderGlyph(t.Items!.Count, inFolder);
            else iconElement = MakeSiteIcon(t, inFolder);

            var label = new TextBlock
            {
                Text = t.Name, FontSize = 12,
                Margin = new Thickness(6, 6, 6, 0), MaxWidth = 92,
                TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center
            };
            SetFg(label, inFolder);

            var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            iconElement.HorizontalAlignment = HorizontalAlignment.Center;
            panel.Children.Add(iconElement);
            panel.Children.Add(label);

            var btn = new Button
            {
                Content = panel, Width = 104, Height = 104, Margin = new Thickness(8),
                Style = (Style)FindResource(inFolder ? "PnlBtn" : "TileBtn"), AllowDrop = !inFolder
            };
            if (!inFolder) btn.LayoutTransform = tileT;

            btn.Click += async (_, _) =>
            {
                if (isFolder)
                {
                    if (edit == EditKind.None) await OpenFolder(t);
                    return;
                }
                if (edit != EditKind.None) return;
                if (inFolder) CloseOverlay();
                if (current != null) _ = Navigate(current, t.Url);
            };

            if (!inFolder)
            {
                // перетаскивание: в папку (всегда) и смена мест (в режимах «Размер» и «Позиция»)
                btn.PreviewMouseLeftButtonDown += (_, e) => { tileDragStart = e.GetPosition(null); tileDragArmed = true; };
                btn.PreviewMouseLeftButtonUp += (_, _) => tileDragArmed = false;
                btn.PreviewMouseMove += (_, e) =>
                {
                    if (!tileDragArmed || e.LeftButton != MouseButtonState.Pressed) return;
                    var p = e.GetPosition(null);
                    if (Math.Abs(p.X - tileDragStart.X) > 6 || Math.Abs(p.Y - tileDragStart.Y) > 6)
                    {
                        tileDragArmed = false;
                        DragDrop.DoDragDrop(btn, new DataObject("lbtile", t), DragDropEffects.Move);
                    }
                };
                if (isFolder)
                {
                    btn.DragEnter += (_, e) =>
                    {
                        if (e.Data.GetDataPresent("lbtile")) btn.Background = (Brush)FindResource("BtnPress");
                    };
                    btn.DragLeave += (_, _) => btn.ClearValue(Button.BackgroundProperty);
                }
                btn.Drop += (_, e) =>
                {
                    btn.ClearValue(Button.BackgroundProperty);
                    if (e.Data.GetData("lbtile") is not Tile dragged || ReferenceEquals(dragged, t)) return;
                    e.Handled = true;
                    if (isFolder && dragged.Items == null)
                    {
                        // сайт -> в папку
                        int si = IndexOfRef(tiles, dragged);
                        if (si < 0) return;
                        tiles.RemoveAt(si);
                        t.Items!.Add(dragged);
                        CommitTiles();
                        return;
                    }
                    if (edit == EditKind.None) return;   // менять места можно только в «Размер»/«Позиция»
                    int from = IndexOfRef(tiles, dragged), to = IndexOfRef(tiles, t);
                    if (from < 0 || to < 0) return;
                    tiles.RemoveAt(from);
                    tiles.Insert(to, dragged);
                    CommitTiles();
                };
            }

            // ----- правая кнопка -----
            var menu = new ContextMenu { FontFamily = FontFamily };

            var chIcon = new MenuItem { Header = "Изменить иконку" };
            chIcon.Click += (_, _) =>
            {
                var path = isFolder ? PickFolderIcon(this) : PickIcon(this);
                if (path == null) return;
                var list = Owner();
                int idx = IndexOfRef(list, t);
                if (idx < 0) return;
                list[idx] = t with { Icon = path };
                CommitTiles();
                if (inFolder) RefreshFolderPanel();
            };
            menu.Items.Add(chIcon);

            if (isFolder)
            {
                var rename = new MenuItem { Header = "Изменить название" };
                rename.Click += (_, _) =>
                {
                    var n = AskText("Название папки", "Новое название", t.Name);
                    if (string.IsNullOrWhiteSpace(n)) return;
                    int idx = IndexOfRef(tiles, t);
                    if (idx < 0) return;
                    tiles[idx] = t with { Name = n };
                    CommitTiles();
                };
                menu.Items.Add(rename);
                menu.Items.Add(new Separator());

                var delFolder = new MenuItem { Header = "Удалить папку" };
                delFolder.Click += (_, _) =>
                {
                    // папка исчезает, сайты из неё возвращаются на главную страницу
                    int idx = IndexOfRef(tiles, t);
                    if (idx < 0) return;
                    tiles.RemoveAt(idx);
                    tiles.InsertRange(idx, t.Items!);
                    CommitTiles();
                };
                var delContent = new MenuItem { Header = "Удалить содержимое" };
                delContent.Click += (_, _) =>
                {
                    if (t.Items!.Count > 0 && !ConfirmDelete("Удалить все сайты из папки «" + t.Name + "»?")) return;
                    t.Items.Clear();
                    CommitTiles();
                };
                var delAll = new MenuItem { Header = "Удалить папку и содержимое" };
                delAll.Click += (_, _) =>
                {
                    if (t.Items!.Count > 0 && !ConfirmDelete("Удалить папку «" + t.Name + "» вместе со всеми сайтами?")) return;
                    int idx = IndexOfRef(tiles, t);
                    if (idx < 0) return;
                    tiles.RemoveAt(idx);
                    CommitTiles();
                };
                menu.Items.Add(delFolder);
                menu.Items.Add(delContent);
                menu.Items.Add(delAll);
            }
            else
            {
                if (inFolder)
                {
                    var toMain = new MenuItem { Header = "Перенести на главную страницу" };
                    toMain.Click += (_, _) =>
                    {
                        var items = parent!.Items!;
                        int i = IndexOfRef(items, t);
                        if (i < 0) return;
                        items.RemoveAt(i);
                        int fi = IndexOfRef(tiles, parent);
                        tiles.Insert(fi < 0 ? tiles.Count : fi + 1, t);
                        CommitTiles();
                        RefreshFolderPanel();
                    };
                    menu.Items.Add(toMain);
                }
                var del = new MenuItem { Header = "Удалить" };
                del.Click += (_, _) =>
                {
                    var list = Owner();
                    int i = IndexOfRef(list, t);
                    if (i >= 0) list.RemoveAt(i);
                    CommitTiles();
                    if (inFolder) RefreshFolderPanel();
                };
                menu.Items.Add(del);
            }
            btn.ContextMenu = menu;
            return btn;
        }

        bool ConfirmDelete(string text) =>
            GlassBox.Show(this, text, "Папка", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;

        // ---------- открытая папка ----------
        async Task OpenFolder(Tile folder)
        {
            openFolder = folder;
            RefreshFolderPanel();
            await OpenOverlay(FolderPanel, true);
        }

        void RefreshFolderPanel()
        {
            FolderList.Children.Clear();
            if (openFolder?.Items == null) return;
            FolderTitle.Text = openFolder.Name;
            FolderEmpty.Visibility = openFolder.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var it in openFolder.Items.ToList())
                FolderList.Children.Add(MakeTile(it, openFolder));
        }

        // Встроенная иконка папки «Agera001» (хранится в плитке как служебный id, файл не копируется)
        const string AgeraIconId = "builtin:agera001";
        // Встроенная иконка папки «Creator» (аватарка создателя; файл не копируется и не удаляется при сбросе)
        const string CreatorIconId = "builtin:creator";
        static bool IsBuiltinIcon(string? icon) => icon == AgeraIconId || icon == CreatorIconId;

        static Brush IconBrush(string icon)
        {
            ImageBrush b;
            if (icon == AgeraIconId)
            {
                b = new ImageBrush(AgeraImg("agera001_icon.png")) { Stretch = Stretch.UniformToFill };
                RenderOptions.SetBitmapScalingMode(b, BitmapScalingMode.NearestNeighbor);   // пиксель-арт 16×16 без размытия
            }
            else if (icon == CreatorIconId)
            {
                b = new ImageBrush(AgeraImg("creator_icon.png")) { Stretch = Stretch.UniformToFill };
                RenderOptions.SetBitmapScalingMode(b, BitmapScalingMode.NearestNeighbor);   // пиксель-арт без размытия
            }
            else b = new ImageBrush(LoadImage(icon, 128)) { Stretch = Stretch.UniformToFill };
            return b;
        }

        // Иконка папки: своя картинка или встроенная Agera001
        string? PickFolderIcon(Window owner)
        {
            var w = NewDialog("Иконка папки");
            string? result = null;
            bool custom = false;

            var own = new Button { Content = "Своя картинка…", Height = 40, Style = (Style)FindResource("PnlBtn"), Margin = new Thickness(0, 0, 0, 8) };
            var agBox = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            agBox.Children.Add(new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(6), Background = IconBrush(AgeraIconId), Margin = new Thickness(0, 0, 10, 0) });
            agBox.Children.Add(new TextBlock { Text = "Agera001", VerticalAlignment = VerticalAlignment.Center });
            var ag = new Button { Content = agBox, Height = 46, Style = (Style)FindResource("PnlBtn"), Margin = new Thickness(0, 0, 0, 8) };
            var cancel = new Button { Content = "Отмена", Height = 36, Style = (Style)FindResource("PnlBtn") };

            own.Click += (_, _) => { custom = true; w.Close(); };
            ag.Click += (_, _) => { result = AgeraIconId; w.Close(); };
            cancel.Click += (_, _) => w.Close();

            var sp = new StackPanel();
            sp.Children.Add(own);
            sp.Children.Add(ag);
            sp.Children.Add(cancel);
            w.Content = GlassWrap(w, sp);
            w.ShowDialog();
            return custom ? PickIcon(owner) : result;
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
                    GlassBox.Show(owner,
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
                GlassBox.Show(owner, "Не удалось открыть эту картинку.", "Иконка", MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }
        }

        Window NewDialog(string title)
        {
            var w = new Window
            {
                Title = title, Width = 390, SizeToContent = SizeToContent.Height, Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.None, AllowsTransparency = true,   // стеклянное окно, как панели настроек
                Background = Brushes.Transparent, Foreground = Brushes.White,
                ShowInTaskbar = false,
                FontFamily = FontFamily
            };
            w.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) w.Close(); };
            return w;
        }

        // Оборачивает содержимое диалога в ту же стеклянную панель, что и у настроек (заголовок + линия)
        UIElement GlassWrap(Window w, UIElement content)
        {
            var head = new TextBlock
            {
                Text = w.Title, FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            var headBox = new Border { Background = Brushes.Transparent, Margin = new Thickness(2, 0, 0, 0), Child = head };
            headBox.MouseLeftButtonDown += (_, _) => { try { w.DragMove(); } catch { } };   // окно без рамки двигаем за заголовок
            var line = new Border { Height = 1, Background = new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255)), Margin = new Thickness(0, 14, 0, 16) };
            var sp = new StackPanel();
            sp.Children.Add(headBox);
            sp.Children.Add(line);
            sp.Children.Add(content);
            return new Border { Style = (Style)FindResource("GlassPanel"), Child = sp };
        }

        UniformGrid ButtonsRow(Button left, Button right)
        {
            left.Margin = new Thickness(0, 0, 4, 0);
            right.Margin = new Thickness(4, 0, 0, 0);
            var g = new UniformGrid { Columns = 2, Margin = new Thickness(0, 4, 0, 0) };
            g.Children.Add(left);
            g.Children.Add(right);
            return g;
        }

        // Простое окно с одним полем (переименование папки)
        string? AskText(string title, string label, string initial)
        {
            var w = NewDialog(title);
            var box = new TextBox { Style = (Style)FindResource("InputBox"), Margin = new Thickness(0, 0, 0, 14), Text = initial };
            var cancel = new Button { Content = "Отмена", Height = 36, Style = (Style)FindResource("PnlBtn") };
            var save = new Button { Content = "Сохранить", Height = 36, IsDefault = true, Style = (Style)FindResource("PnlBtn") };
            string? result = null;
            cancel.Click += (_, _) => w.Close();
            save.Click += (_, _) => { result = box.Text.Trim(); w.Close(); };

            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 4) });
            sp.Children.Add(box);
            sp.Children.Add(ButtonsRow(cancel, save));
            w.Content = GlassWrap(w, sp);
            w.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
            w.ShowDialog();
            return result;
        }

        // Панель добавления: вкладки «Сайт» / «Папка», снизу «Отмена» и «Сохранить»
        Tile? AskTile()
        {
            var w = NewDialog("Добавить");
            Brush on = new SolidColorBrush(Color.FromArgb(0x77, 255, 255, 255));
            Brush off = new SolidColorBrush(Color.FromArgb(0x26, 255, 255, 255));

            var siteBtn = new Button { Content = "Сайт", Height = 36, Style = (Style)FindResource("PnlBtn") };
            var folderBtn = new Button { Content = "Папка", Height = 36, Style = (Style)FindResource("PnlBtn") };
            var modes = ButtonsRow(siteBtn, folderBtn);
            modes.Margin = new Thickness(0, 0, 0, 14);

            string? siteIcon = null, folderIcon = null;

            Button MakeIconBtn(Action<string> set, bool folder = false)
            {
                var b = new Button
                {
                    Width = 76, Height = 76, HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(0, 0, 0, 16), Style = (Style)FindResource("PnlBtn"),
                    Content = new TextBlock { Text = "+", FontSize = 34, Foreground = Brushes.White }
                };
                b.Click += (_, _) =>
                {
                    var p = folder ? PickFolderIcon(w) : PickIcon(w);
                    if (p == null) return;
                    set(p);
                    b.Content = new Border
                    {
                        Width = 62, Height = 62, CornerRadius = new CornerRadius(10),
                        Background = IconBrush(p)
                    };
                };
                return b;
            }

            // --- сайт ---
            var name = new TextBox { Style = (Style)FindResource("InputBox"), Margin = new Thickness(0, 0, 0, 12) };
            var url = new TextBox { Style = (Style)FindResource("InputBox"), Margin = new Thickness(0, 0, 0, 12) };
            var siteBox = new StackPanel();
            siteBox.Children.Add(new TextBlock { Text = "Название", Margin = new Thickness(0, 0, 0, 4) });
            siteBox.Children.Add(name);
            siteBox.Children.Add(new TextBlock { Text = "Адрес сайта (например, youtube.com)", Margin = new Thickness(0, 0, 0, 4) });
            siteBox.Children.Add(url);
            siteBox.Children.Add(new TextBlock { Text = "Иконка (квадратная картинка, необязательно)", Margin = new Thickness(0, 0, 0, 4) });
            siteBox.Children.Add(MakeIconBtn(p => siteIcon = p));

            // --- папка ---
            var folderName = new TextBox { Style = (Style)FindResource("InputBox"), Margin = new Thickness(0, 0, 0, 12) };
            var folderBox = new StackPanel();
            folderBox.Children.Add(new TextBlock { Text = "Название папки", Margin = new Thickness(0, 0, 0, 4) });
            folderBox.Children.Add(folderName);
            folderBox.Children.Add(new TextBlock { Text = "Иконка папки (своя квадратная картинка или Agera001, необязательно)", Margin = new Thickness(0, 0, 0, 4) });
            folderBox.Children.Add(MakeIconBtn(p => folderIcon = p, true));

            bool folderMode = false;
            void SetMode(bool folder)
            {
                folderMode = folder;
                siteBox.Visibility = folder ? Visibility.Collapsed : Visibility.Visible;
                folderBox.Visibility = folder ? Visibility.Visible : Visibility.Collapsed;
                siteBtn.Background = folder ? off : on;
                folderBtn.Background = folder ? on : off;
                (folder ? folderName : name).Focus();
            }
            siteBtn.Click += (_, _) => SetMode(false);
            folderBtn.Click += (_, _) => SetMode(true);

            var cancel = new Button { Content = "Отмена", Height = 36, Style = (Style)FindResource("PnlBtn") };
            var save = new Button { Content = "Сохранить", Height = 36, IsDefault = true, Style = (Style)FindResource("PnlBtn") };
            Tile? result = null;
            cancel.Click += (_, _) => w.Close();
            save.Click += (_, _) =>
            {
                if (!folderMode)
                {
                    if (url.Text.Trim().Length == 0) return;
                    string full = Normalize(url.Text);
                    string n = name.Text.Trim();
                    if (n.Length == 0) { try { n = new Uri(full).Host.Replace("www.", ""); } catch { n = "Сайт"; } }
                    result = new Tile(n, full, siteIcon);
                }
                else
                {
                    string fn = folderName.Text.Trim();
                    if (fn.Length == 0) fn = "Папка";
                    result = new Tile(fn, "", folderIcon, new List<Tile>());
                }
                w.Close();
            };

            var sp = new StackPanel();
            sp.Children.Add(modes);
            sp.Children.Add(siteBox);
            sp.Children.Add(folderBox);
            sp.Children.Add(ButtonsRow(cancel, save));
            w.Content = GlassWrap(w, sp);
            SetMode(false);
            w.ShowDialog();
            return result;
        }
    }
}
