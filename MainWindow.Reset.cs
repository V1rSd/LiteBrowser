using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace LiteBrowser
{
    public partial class MainWindow
    {
        // =====================================================================
        //  Настройки -> Сброс
        // =====================================================================
        async void ResetMenu_Click(object s, RoutedEventArgs e)
        {
            ResetStatus.Text = "";
            await OpenOverlay(ResetPanel, true);
        }

        bool ConfirmReset(string text) =>
            GlassBox.Show(this, text + "\nОтменить это нельзя.", "Сброс",
                            MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;

        static void TryDeleteDir(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }

        static void TryDeleteFile(string file)
        {
            try { if (File.Exists(file)) File.Delete(file); } catch { }
        }

        static List<Tile> StripIcons(IEnumerable<Tile> src) =>
            src.Select(t => t with { Icon = t.Icon == CreatorIconId ? t.Icon : null, Items = t.Items == null ? null : StripIcons(t.Items) }).ToList();

        // Плитки по умолчанию (первая установка и полный сброс): 4 сайта + папка «Creator»
        static List<Tile> DefaultTiles() => new()
        {
            new Tile("YouTube", "https://www.youtube.com"),
            new Tile("Wikipedia", "https://ru.wikipedia.org"),
            new Tile("GitHub", "https://github.com"),
            new Tile("Twitch", "https://www.twitch.tv"),
            CreatorFolder(),
        };

        static Tile CreatorFolder() => new Tile("Creator", "", CreatorIconId, new List<Tile>
        {
            new Tile("LiteBrowser", "https://github.com/V1rSd/LiteBrowser"),
            new Tile("YouTube", "https://youtube.com/@v1rus_da?si=auuflzeU7N7JHqp0"),
        });

        // Применяет текущий cfg ко всему интерфейсу
        void ApplyEverything()
        {
            ApplyAll(cfg);
            ApplyFont();          // заодно перерисовывает плитки
            ApplyTheme(cfg);      // внутри — ApplyTransparency / ApplySmall
            ApplyFlags();
            LayoutTabs();
            PositionSearch();
            SaveSettings();
        }

        // ---------------------------------------------------------------------
        //  Сброс кастомизации
        // ---------------------------------------------------------------------
        void ResetCustomizationCore()
        {
            // размер и позиция
            cfg.TabScale = 1; cfg.SearchScale = 1; cfg.TileScale = 1;
            cfg.TilesOffset = 40; cfg.TilesOffsetX = 0;
            cfg.TabPos = "top";
            cfg.SearchX = cfg.SearchY = null;
            cfg.HistoryScale = 1;
            cfg.MusicBtnScale = new AppSettings().MusicBtnScale; cfg.MusicPanelScale = 1;
            cfg.MusicBtnX = cfg.MusicBtnY = cfg.MusicPanelX = cfg.MusicPanelY = null;

            // обои, малые обои, прозрачность
            cfg.Theme = "default"; cfg.CustomWallpaper = null; cfg.BgColor = "gray";
            cfg.Transparency = 50;
            cfg.SmallBg = "default"; cfg.SmallTransparency = 18;

            // анимации
            cfg.TabAnim = "none"; cfg.AnimTabs = false; cfg.AnimSuggest = false; cfg.AnimMusic = false; cfg.AnimPanels = false;
            cfg.PanelAnim = cfg.MusicAnim = cfg.SugAnim = "none";

            // шрифт
            cfg.FontMode = "default"; cfg.FontFile = null;

            // значки сайтов и папок — обычные
            tiles = StripIcons(tiles);
            openFolder = null;
            SaveTiles();

            ApplyEverything();

            // файлы, которые больше не нужны
            try
            {
                foreach (var f in Directory.GetFiles(DataDir, "wallpaper.*")) TryDeleteFile(f);
            }
            catch { }
            TryDeleteDir(Path.Combine(DataDir, "icons"));
            TryDeleteDir(FontsDir);
        }

        async void ResetCustom_Click(object s, RoutedEventArgs e)
        {
            try
            {
                ResetCustomizationCore();
                ResetStatus.Text = "Кастомизация сброшена.";
            }
            catch (Exception ex) { ResetStatus.Text = "Ошибка: " + ex.Message; }
            await Task.CompletedTask;
        }

        // ---------------------------------------------------------------------
        //  Сброс данных
        // ---------------------------------------------------------------------
        async Task ResetDataCore(bool defaultTiles)
        {
            // аккаунты (куки, localStorage и т.п.), пароли, автозаполнение, кэш, история движка
            try
            {
                var p = await GetProfile();
                await p.ClearBrowsingDataAsync();
            }
            catch { }

            // история посещений и поиска
            history.Clear();
            SaveHistoryNow();

            // история загрузок (идущие сейчас загрузки не трогаем)
            downloads.RemoveAll(d => d.State != "progress" && d.State != "scanning");
            SaveDownloads();
            RenderDownloadsIfOpen();

            // плитки сайтов и папки
            tiles = defaultTiles ? DefaultTiles() : new List<Tile>();
            openFolder = null;
            cfg.TwitchAdded = true;   // чтобы Twitch не вернулся сам
            SaveTiles();
            SaveSettings();
            RenderTiles();

            TryDeleteDir(Path.Combine(DataDir, "icons"));
            TryDeleteDir(Path.Combine(DataDir, "favicons"));
        }

        async void ResetData_Click(object s, RoutedEventArgs e)
        {
            if (!ConfirmReset("Будут удалены аккаунты (входы на сайтах), пароли, история посещений, история загрузок, плитки сайтов на главной странице и папки.")) return;
            ResetStatus.Text = "Сбрасываю данные…";
            try
            {
                await ResetDataCore(false);
                ResetStatus.Text = "Данные удалены.";
            }
            catch (Exception ex) { ResetStatus.Text = "Ошибка: " + ex.Message; }
        }

        // ---------------------------------------------------------------------
        //  Полный сброс
        // ---------------------------------------------------------------------
        async void ResetFull_Click(object s, RoutedEventArgs e)
        {
            if (!ConfirmReset("Браузер станет таким же, каким был при первом запуске: удалятся все данные, вкладки и плейлист, а все настройки вернутся к значениям по умолчанию.")) return;
            ResetStatus.Text = "Выполняю полный сброс…";
            try
            {
                // 1. все данные
                await ResetDataCore(true);

                // 2. все настройки — как при первом запуске
                var keepBundled = cfg.BundledTried;
                var keepCheck = cfg.LastExtCheck;
                cfg = new AppSettings { TwitchAdded = true, BundledTried = keepBundled, LastExtCheck = keepCheck };
                ResetCustomizationCore();   // применяет cfg ко всему интерфейсу и чистит файлы

                // 3. плейлист и состояние плеера
                if (music != null)
                {
                    foreach (var it in music.Items.ToList()) { try { await music.Remove(it); } catch { } }
                    music.Index = -1;
                }
                TryDeleteFile(Path.Combine(DataDir, "music.json"));
                TryDeleteFile(Path.Combine(DataDir, "music-state.json"));
                UpdateMusicVisibility();

                // 4. настройки движка страниц
                foreach (var t in tabs.ToList())
                {
                    if (t.View?.CoreWebView2 != null) ApplyPasswordSettings(t.View.CoreWebView2);
                    await ApplyFingerprint(t);
                }

                // 5. вкладки: одна чистая вкладка
                var old = tabs.ToList();
                NewTab();
                foreach (var t in old) CloseTab(t);
                TryDeleteFile(SessionFile);
                SaveSessionSoon();

                CloseOverlay();
            }
            catch (Exception ex) { ResetStatus.Text = "Ошибка: " + ex.Message; }
        }
    }
}
