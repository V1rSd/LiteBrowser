using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Web.WebView2.Core;

namespace LiteBrowser
{
    public class DownloadItem
    {
        public string Name { get; set; } = "";
        public string FilePath { get; set; } = "";
        public string State { get; set; } = "progress";   // progress | scanning | done | threat | cancelled | failed
        public string Note { get; set; } = "";             // результат проверки Defender
        public long Total;
        public long Received;
        public CoreWebView2DownloadOperation? Op;
    }

    public partial class MainWindow
    {
        // =====================================================================
        //  Общее
        // =====================================================================
        void PositionSearch()
        {
            PositionSearchCore();
            PositionMusic();
        }

        void HideAllPanels()
        {
            SettingsPanel.Visibility = CustomPanel.Visibility = MusicSetPanel.Visibility =
                ThemePanel.Visibility = ExtPanel.Visibility = TransPanel.Visibility =
                DownloadPanel.Visibility = SearchSetPanel.Visibility = AnimPanel.Visibility =
                SmallPanel.Visibility = DataPanel.Visibility = ModePanel.Visibility =
                HistoryPanel.Visibility = TabAnimPanel.Visibility = FolderPanel.Visibility =
                FontPanel.Visibility = ResetPanel.Visibility = PresetPanel.Visibility = Visibility.Collapsed;
        }

        async void Custom_Click(object s, RoutedEventArgs e) => await OpenOverlay(CustomPanel, true);

        // =====================================================================
        //  Музыка: окна, видимость, позиции
        // =====================================================================
        MusicEngine? music;
        MusicButtonWindow? mBtn;
        MusicPanelWindow? mPanel;
        AgeraMusicFx? agFx;          // анимация музыки «Agera»
        bool mPanelOpen;

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
        const int GWLP_HWNDPARENT = -8;

        void EnsureMusic()
        {
            if (mBtn != null) return;

            music = new MusicEngine(DataDir, RootGrid, () => env);
            music.Load();
            music.Volume = cfg.MusicVolume;
            music.Shuffle = cfg.MusicShuffle;
            music.Repeat = cfg.MusicRepeat;
            music.OpenExternal = it => NewTab(it.Url);
            music.FadeEnabled = cfg.MusicAnim != "none";

            mBtn = new MusicButtonWindow();
            mPanel = new MusicPanelWindow();
            mBtn.FontFamily = FontFamily;
            mPanel.FontFamily = FontFamily;
            mPanel.Bind(music);
            agFx = new AgeraMusicFx(mBtn, mPanel, () => music?.Playing == true);
            mBtn.Activated += (_, _) => agFx?.Raise();
            mPanel.Activated += (_, _) => agFx?.Raise();
            mBtn.SetScale(cfg.MusicBtnScale);
            mPanel.SetScale(cfg.MusicPanelScale);

            mBtn.Clicked += () => { mPanelOpen = !mPanelOpen; UpdateMusicVisibility(); };
            mPanel.HideRequested += () => { mPanelOpen = false; UpdateMusicVisibility(); };

            mBtn.Moved += () => RecordMusicPos(true);
            mPanel.Moved += () => RecordMusicPos(false);

            mBtn.ScaleDragged += v => { work.MusicBtnScale = v; mBtn!.SetScale(v); };
            mPanel.ScaleDragged += v => { work.MusicPanelScale = v; mPanel!.SetScale(v); };
            mBtn.Resized += () => { if (work.MusicBtnX != null) RecordMusicPos(true); };
            mPanel.Resized += () => { if (work.MusicPanelX != null) RecordMusicPos(false); };

            mPanel.VolumeCommitted += v =>
            {
                cfg.MusicVolume = v;
                if (edit != EditKind.None) work.MusicVolume = v;
                SaveSettings();
            };
            mPanel.OptionsChanged += () =>
            {
                cfg.MusicShuffle = music!.Shuffle;
                cfg.MusicRepeat = music.Repeat;
                SaveSettings();
            };

            ApplyMusicWindowMode();

            // Прогреваем скрытый плеер в фоне, когда браузер уже запущен (не мешает старту)
            Dispatcher.BeginInvoke(new Action(() => music?.Warm()),
                System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }

        // «Поверх других приложений»: окна без владельца + Topmost; иначе — спутники главного окна
        void ApplyMusicWindowMode()
        {
            if (mBtn == null || mPanel == null) return;
            bool apps = cfg.MusicOverApps;
            var main = new WindowInteropHelper(this).Handle;
            var wins = agFx != null ? new Window[] { mBtn, mPanel, agFx.Win } : new Window[] { mBtn, mPanel };
            foreach (Window w in wins)
            {
                var h = new WindowInteropHelper(w).EnsureHandle();
                SetWindowLongPtr(h, GWLP_HWNDPARENT, apps ? IntPtr.Zero : main);
                w.Topmost = apps;
            }
        }

        void UpdateMusicVisibility()
        {
            if (!IsLoaded) return;

            if (!cfg.MusicEnabled)
            {
                agFx?.Cancel();
                if (mBtn != null)
                {
                    mBtn.Hide();
                    mPanel!.ResetVisual();
                    mPanel.Hide();
                    if (music != null) _ = music.Pause();
                }
                return;
            }

            EnsureMusic();
            bool onSite = ShownTabs().Any(t => t.View != null);
            bool visible = edit != EditKind.None || !onSite || cfg.MusicOverSites || cfg.MusicOverApps;
            bool showPanel = visible && (mPanelOpen || edit != EditKind.None);

            if (visible) { if (!mBtn!.IsVisible) mBtn.Show(); } else mBtn!.Hide();
            string anim = cfg.MusicAnim;   // none | normal | elevation | agera
            // Agera: не в режиме правки и только пока кнопка видна (иначе голове некуда лететь)
            bool ag = anim == "agera" && edit == EditKind.None && visible && agFx != null;
            if (!ag) agFx?.Cancel();
            if (showPanel)
            {
                if (!mPanel!.IsVisible)
                {
                    if (ag)
                    {
                        mPanel.Show();
                        mPanel.AgeraPrepare(false);   // все блоки скрыты — голова вылетит из кнопки и «взорвёт» их
                        PositionMusic();
                        agFx!.In();
                    }
                    else if (anim == "elevation") { mPanel.PrepareElev(); mPanel.Show(); mPanel.ElevIn(); }
                    else if (anim == "normal") { mPanel.PrepareIn(); mPanel.Show(); mPanel.AnimateIn(); }
                    else { mPanel.ResetVisual(); mPanel.Show(); }
                }
                else if (ag && agFx!.Closing) agFx.Reopen();   // закрытие отменено
                else if (mPanel.IsHiding)   // скрытие отменено
                {
                    if (anim == "elevation") mPanel.ElevIn(); else mPanel.AnimateIn();
                }
            }
            else if (mPanel!.IsVisible)
            {
                if (ag) agFx!.Out(() => mPanel.Hide());
                else if (anim == "elevation") mPanel.ElevOut(() => mPanel.Hide());
                else if (anim == "normal") mPanel.AnimateOut(() => mPanel.Hide());
                else { mPanel.ResetVisual(); mPanel.Hide(); }
            }

            Dispatcher.BeginInvoke(new Action(PositionMusic), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        void MusicApply(AppSettings s)
        {
            mBtn?.SetScale(s.MusicBtnScale);
            mPanel?.SetScale(s.MusicPanelScale);
        }

        void MusicEnterEdit(EditKind kind)
        {
            if (!cfg.MusicEnabled) return;
            UpdateMusicVisibility();
            mBtn?.SetMode(kind == EditKind.Size ? SearchMode.Resize : SearchMode.Move);
            mPanel?.SetEditSize(kind == EditKind.Size);
            mPanel?.SetMoveAnywhere(kind == EditKind.Place);
        }

        void MusicExitEdit()
        {
            mBtn?.SetMode(SearchMode.Normal);
            mPanel?.SetEditSize(false);
            mPanel?.SetMoveAnywhere(false);
            UpdateMusicVisibility();
        }

        void PositionMusic()
        {
            if (!IsLoaded || mBtn == null || mPanel == null) return;
            var o = GetOrigin();
            double W = RootGrid.ActualWidth, H = RootGrid.ActualHeight;
            if (W < 10 || H < 10) return;
            var s = Active;

            // Плеер по умолчанию появляется там же, где и раньше: у правого края, по центру по высоте
            double bx = W - 56 - 12;
            if (mBtn.IsVisible)
            {
                mBtn.UpdateLayout();
                double bw = mBtn.ActualWidth, bh = mBtn.ActualHeight;
                double x, y;
                bool custom = s.MusicBtnX != null && s.MusicBtnY != null;
                if (custom) { x = s.MusicBtnX!.Value * Math.Max(0, W - bw); y = s.MusicBtnY!.Value * Math.Max(0, H - bh); }
                else if (!ExtBtnSlot(o, bw, bh, out x, out y)) { x = W - bw - 12; y = (H - bh) / 2; }
                x = Math.Clamp(x, 0, Math.Max(0, W - bw));
                y = Math.Clamp(y, 0, Math.Max(0, H - bh));
                mBtn.Left = o.X + x;
                mBtn.Top = o.Y + y;
                if (custom) bx = x;   // панель, как и раньше, стоит слева от кнопки, если кнопку перенесли
            }

            if (mPanel.IsVisible)
            {
                mPanel.UpdateLayout();
                double pw = mPanel.ActualWidth, ph = mPanel.ActualHeight;
                double x, y;
                if (s.MusicPanelX == null || s.MusicPanelY == null) { x = bx - pw - 14; y = (H - ph) / 2; }
                else { x = s.MusicPanelX.Value * Math.Max(0, W - pw); y = s.MusicPanelY.Value * Math.Max(0, H - ph); }
                x = Math.Clamp(x, 0, Math.Max(0, W - pw));
                y = Math.Clamp(y, 0, Math.Max(0, H - ph));
                mPanel.Left = o.X + x;
                mPanel.Top = o.Y + y;
            }
        }

        // Кнопка музыки по умолчанию: слева от кнопки «Расширения», в её ряд, того же размера
        bool ExtBtnSlot(Point o, double bw, double bh, out double x, out double y)
        {
            x = y = 0;
            if (ExtBtn == null || !ExtBtn.IsVisible || ExtBtn.ActualWidth < 4) return false;
            var src = PresentationSource.FromVisual(ExtBtn);
            if (src?.CompositionTarget == null) return false;
            var tl = src.CompositionTarget.TransformFromDevice.Transform(ExtBtn.PointToScreen(new Point(0, 0)));
            x = tl.X - 6 - bw - o.X;                                 // 6 = 3 + 3: поля соседних кнопок в ряду
            y = tl.Y + (ExtBtn.ActualHeight - bh) / 2 - o.Y;
            return true;
        }

        void RecordMusicPos(bool isBtn)
        {
            Window w = isBtn ? mBtn! : mPanel!;
            var o = GetOrigin();
            double W = RootGrid.ActualWidth, H = RootGrid.ActualHeight;
            double ww = w.ActualWidth, wh = w.ActualHeight;
            double fx = W - ww > 0 ? Math.Clamp((w.Left - o.X) / (W - ww), 0, 1) : 0.5;
            double fy = H - wh > 0 ? Math.Clamp((w.Top - o.Y) / (H - wh), 0, 1) : 0;
            var s = edit != EditKind.None ? work : cfg;
            if (isBtn) { s.MusicBtnX = fx; s.MusicBtnY = fy; }
            else { s.MusicPanelX = fx; s.MusicPanelY = fy; }
            if (edit == EditKind.None) SaveSettings();
            PositionMusic();
        }

        // ---------- вкладка настроек «Музыка» ----------
        async void MusicSet_Click(object s, RoutedEventArgs e)
        {
            RefreshMusicSettings();
            await OpenOverlay(MusicSetPanel, true);
        }

        void RefreshMusicSettings()
        {
            TickMusic.Visibility = cfg.MusicEnabled ? Visibility.Visible : Visibility.Collapsed;
            TickSites.Visibility = cfg.MusicOverSites ? Visibility.Visible : Visibility.Collapsed;
            TickApps.Visibility = cfg.MusicOverApps ? Visibility.Visible : Visibility.Collapsed;
        }

        void MusicToggle_Click(object s, RoutedEventArgs e)
        {
            cfg.MusicEnabled = !cfg.MusicEnabled;
            if (!cfg.MusicEnabled) mPanelOpen = false;
            SaveSettings();
            RefreshMusicSettings();
            UpdateMusicVisibility();
        }

        void MusicSites_Click(object s, RoutedEventArgs e)
        {
            cfg.MusicOverSites = !cfg.MusicOverSites;
            SaveSettings();
            RefreshMusicSettings();
            UpdateMusicVisibility();
        }

        void MusicApps_Click(object s, RoutedEventArgs e)
        {
            cfg.MusicOverApps = !cfg.MusicOverApps;
            SaveSettings();
            RefreshMusicSettings();
            ApplyMusicWindowMode();
            UpdateMusicVisibility();
        }

        // =====================================================================
        //  Настройки: Поиск и Анимации
        // =====================================================================
        void ApplyFlags()
        {
            search.SuggestEnabled = cfg.SuggestEnabled;
            search.SuggestAnim = cfg.SugAnim;
            if (music != null) music.FadeEnabled = cfg.MusicAnim != "none";
            if (cfg.MusicAnim != "agera") agFx?.Cancel();
        }

        async void SearchSet_Click(object s, RoutedEventArgs e)
        {
            RefreshSearchSettings();
            await OpenOverlay(SearchSetPanel, true);
        }

        void RefreshSearchSettings() =>
            TickSug.Visibility = cfg.SuggestEnabled ? Visibility.Visible : Visibility.Collapsed;

        void SugToggle_Click(object s, RoutedEventArgs e)
        {
            cfg.SuggestEnabled = !cfg.SuggestEnabled;
            SaveSettings();
            RefreshSearchSettings();
            ApplyFlags();
        }

        async void Anim_Click(object s, RoutedEventArgs e) => await OpenOverlay(AnimPanel, true);

        // ---------- плавные вкладки ----------
        void AnimateTabIn(Border h)
        {
            var st = new ScaleTransform(0.8, 0.8);
            h.RenderTransformOrigin = new Point(0.5, 0.5);
            h.RenderTransform = st;
            h.Opacity = 0;
            var d = TimeSpan.FromMilliseconds(200);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            h.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, d) { EasingFunction = ease });
            st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.8, 1, d) { EasingFunction = ease });
            st.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.8, 1, d) { EasingFunction = ease });
        }

        void RemoveHeader(Border h)
        {
            if (cfg.TabAnim != "normal")
            {
                if (!TabOut(h)) TabStrip.Children.Remove(h);   // «Creator» и «Рассеивание» убирают заголовок сами
                return;
            }

            h.IsHitTestVisible = false;
            var st = h.RenderTransform as ScaleTransform ?? new ScaleTransform(1, 1);
            h.RenderTransformOrigin = new Point(0.5, 0.5);
            h.RenderTransform = st;
            var d = TimeSpan.FromMilliseconds(160);
            var fade = new DoubleAnimation(h.Opacity, 0, d);
            fade.Completed += (_, _) => { TabStrip.Children.Remove(h); LayoutTabs(); };
            h.BeginAnimation(UIElement.OpacityProperty, fade);
            st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(st.ScaleX, 0.8, d));
            st.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(st.ScaleY, 0.8, d));
        }

        // =====================================================================
        //  Загрузки
        // =====================================================================
        readonly List<DownloadItem> downloads = new();
        static string DownloadsFile => Path.Combine(DataDir, "downloads.json");
        DateTime lastDlRender = DateTime.MinValue;

        void LoadDownloads()
        {
            try
            {
                if (!File.Exists(DownloadsFile)) return;
                var l = JsonSerializer.Deserialize<List<DownloadItem>>(SecureFile.Read(DownloadsFile));
                if (l != null) downloads.AddRange(l.Where(d => d.State == "done"));
            }
            catch { }
        }

        void SaveDownloads()
        {
            try
            {
                Directory.CreateDirectory(DataDir);
                SecureFile.Write(DownloadsFile, JsonSerializer.Serialize(downloads.Where(d => d.State == "done").ToList()));
            }
            catch { }
        }

        void OnDownloadStarting(CoreWebView2DownloadStartingEventArgs e)
        {
            e.Handled = true;   // стандартное окно загрузки скрыто, вместо него — наше меню
            var op = e.DownloadOperation;
            var it = new DownloadItem
            {
                Name = System.IO.Path.GetFileName(e.ResultFilePath),
                FilePath = e.ResultFilePath,
                Op = op
            };
            try { it.Total = Convert.ToInt64(op.TotalBytesToReceive ?? 0); } catch { }
            downloads.Insert(0, it);

            op.BytesReceivedChanged += (_, _) =>
            {
                it.Received = Convert.ToInt64(op.BytesReceived);
                try { it.Total = Convert.ToInt64(op.TotalBytesToReceive ?? 0); } catch { }
                if ((DateTime.UtcNow - lastDlRender).TotalMilliseconds > 350) RenderDownloadsIfOpen();
            };
            op.StateChanged += (_, _) =>
            {
                if (op.State == CoreWebView2DownloadState.Completed)
                {
                    it.State = "scanning";
                    it.FilePath = op.ResultFilePath;
                    it.Name = System.IO.Path.GetFileName(op.ResultFilePath);
                    it.Op = null;
                    _ = ScanDownload(it);
                }
                else if (op.State == CoreWebView2DownloadState.Interrupted)
                {
                    it.State = op.InterruptReason == CoreWebView2DownloadInterruptReason.UserCanceled ? "cancelled" : "failed";
                    it.Op = null;
                }
                SaveDownloads();
                RenderDownloadsIfOpen();
            };
            RenderDownloadsIfOpen();
        }

        void RenderDownloadsIfOpen()
        {
            lastDlRender = DateTime.UtcNow;
            if (DownloadPanel.Visibility == Visibility.Visible) RenderDownloads();
        }

        async void Dl_Click(object s, RoutedEventArgs e)
        {
            if (overlayOpen && DownloadPanel.Visibility == Visibility.Visible) { CloseOverlay(); return; }
            if (edit != EditKind.None) CancelEdit();
            RenderDownloads();
            await OpenOverlay(DownloadPanel, false);
        }

        void DlClear_Click(object s, RoutedEventArgs e)
        {
            downloads.RemoveAll(d => d.State != "progress" && d.State != "scanning");
            SaveDownloads();
            RenderDownloads();
        }

        void DlSearchBtn_Click(object s, RoutedEventArgs e)
        {
            if (DlSearch.Visibility == Visibility.Visible)
            {
                DlSearch.Text = "";
                DlSearch.Visibility = Visibility.Collapsed;
            }
            else
            {
                DlSearch.Visibility = Visibility.Visible;
                DlSearch.Focus();
            }
            RenderDownloads();
        }

        void DlSearch_Changed(object s, TextChangedEventArgs e)
        {
            if (DlList != null) RenderDownloads();
        }

        static string Mb(long bytes) =>
            bytes >= 1024L * 1024 * 1024 ? $"{bytes / 1024.0 / 1024 / 1024:0.0} ГБ"
          : bytes >= 1024 * 1024 ? $"{bytes / 1024.0 / 1024:0.0} МБ"
          : $"{Math.Max(1, bytes / 1024)} КБ";

        void RenderDownloads()
        {
            if (DlList == null) return;
            DlList.Children.Clear();
            string q = DlSearch.Visibility == Visibility.Visible ? DlSearch.Text.Trim() : "";
            var list = downloads
                .Where(d => q.Length == 0 || d.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase))
                .ToList();

            if (list.Count == 0)
            {
                DlList.Children.Add(new TextBlock
                {
                    Text = q.Length > 0 ? "Ничего не найдено" : "Загрузок пока нет",
                    Foreground = new SolidColorBrush(Color.FromArgb(0xAA, 255, 255, 255)),
                    Margin = new Thickness(6, 8, 6, 8)
                });
                return;
            }
            foreach (var d in list) DlList.Children.Add(MakeDlRow(d));
        }

        UIElement MakeDlRow(DownloadItem d)
        {
            string status = d.State switch
            {
                "done" => d.Note.Length > 0 ? "Готово  ·  " + d.Note : "Готово",
                "scanning" => "Проверка Defender…",
                "threat" => "⚠ " + d.Note,
                "cancelled" => "Отменено",
                "failed" => "Ошибка загрузки",
                _ => d.Total > 0
                    ? $"{(int)(100.0 * d.Received / d.Total)}%  ·  {Mb(d.Received)} из {Mb(d.Total)}"
                    : Mb(d.Received)
            };

            var name = new TextBlock { Text = d.Name, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis };
            var st = new TextBlock
            {
                Text = status, FontSize = 12, Margin = new Thickness(0, 2, 0, 0),
                Foreground = new SolidColorBrush(Color.FromArgb(0xAA, 255, 255, 255))
            };
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            texts.Children.Add(name);
            texts.Children.Add(st);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var fileIcon = Ui.IconPath("file", 20);
            fileIcon.Margin = new Thickness(2, 0, 12, 0);
            grid.Children.Add(fileIcon);
            Grid.SetColumn(texts, 1);
            grid.Children.Add(texts);

            Button? act = null;
            if (d.State == "progress")
            {
                act = new Button
                {
                    Width = 34, Height = 34, Style = (Style)FindResource("PnlBtn"), ToolTip = "Отменить",
                    Content = new System.Windows.Shapes.Path
                    {
                        Data = Geometry.Parse("M0,0 L9,9 M9,0 L0,9"), Stroke = Brushes.White, StrokeThickness = 1.6,
                        StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
                    }
                };
                act.Click += (_, _) => { try { d.Op?.Cancel(); } catch { } };
            }
            else if (d.State == "done")
            {
                act = new Button
                {
                    Width = 34, Height = 34, Style = (Style)FindResource("PnlBtn"), ToolTip = "Показать в папке",
                    Content = new System.Windows.Shapes.Path
                    {
                        Data = Geometry.Parse("M1,3 H6 L8,5 H15 V13 H1 Z"), Stroke = Brushes.White, StrokeThickness = 1.5,
                        StrokeLineJoin = PenLineJoin.Round
                    }
                };
                act.Click += (_, _) => OpenInExplorer(d.FilePath);
            }
            if (act != null) { Grid.SetColumn(act, 2); grid.Children.Add(act); }

            return new Border
            {
                CornerRadius = new CornerRadius(18), Margin = new Thickness(0, 0, 0, 8),
                Padding = new Thickness(14, 8, 8, 8), Child = grid,
                Background = (Brush)FindResource("RowBrush"),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x2E, 255, 255, 255)), BorderThickness = new Thickness(1)
            };
        }

        static void OpenInExplorer(string path)
        {
            try
            {
                if (File.Exists(path))
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
                else
                {
                    string? dir = System.IO.Path.GetDirectoryName(path);
                    if (dir != null && Directory.Exists(dir))
                        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
                }
            }
            catch { }
        }
    }
}
