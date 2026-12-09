using System.Windows;
using System.Windows.Controls;
using System.Threading.Tasks;

namespace LiteBrowser
{
    public partial class MainWindow
    {
        // =====================================================================
        //  Тема: готовые наборы «обои + малые обои + прозрачность + анимации»
        //  Кастомизация -> Тема -> Обычная / Стекло / Agera Park
        // =====================================================================
        async void PresetMenu_Click(object s, RoutedEventArgs e) => await OpenOverlay(PresetPanel, true);

        void PresetPick_Click(object s, RoutedEventArgs e)
        {
            if (s is not Button b || b.Tag is not string id) return;
            ApplyPreset(id);
            CloseOverlay();
        }

        void ApplyPreset(string id)
        {
            var def = new AppSettings();   // значения по умолчанию (прозрачность обоев и малых обоев)
            string panels = "normal", music = "normal", sug = "normal";   // панели, музыка, подсказки

            switch (id)
            {
                case "glass":
                    cfg.Theme = "glass";            // стеклянные обои
                    cfg.SmallBg = "glass";          // стеклянные малые обои
                    cfg.TabAnim = "elevation";      // анимация вкладок Elevation
                    panels = music = sug = "elevation";   // панели, музыка, подсказки — тоже Elevation
                    break;

                case "agera":
                    cfg.Theme = "agerapark";        // обои Agera Park
                    cfg.SmallBg = "blue";           // малые обои «Голубой»
                    cfg.TabAnim = "agera";          // анимация вкладок Agera
                    sug = "agera";                  // анимация подсказок Agera
                    panels = "agera";               // анимация панелей Agera
                    music = "agera";                // анимация музыки Agera (x1.7)
                    break;

                default: // normal
                    cfg.Theme = "default";          // обычные полупрозрачные обои
                    cfg.SmallBg = "default";        // обычные полупрозрачные малые обои
                    cfg.TabAnim = "normal";         // анимация вкладок «Обычная»
                    break;
            }

            // у всех тем: прозрачность по умолчанию
            cfg.Transparency = def.Transparency;
            cfg.SmallTransparency = def.SmallTransparency;
            cfg.AnimTabs = false;                   // устаревшая галочка не должна перебивать TabAnim
            cfg.PanelAnim = panels; cfg.MusicAnim = music; cfg.SugAnim = sug;
            cfg.AnimPanels = cfg.AnimMusic = cfg.AnimSuggest = true;   // старые галочки (для совместимости)

            ApplyTheme(cfg);                        // обои + прозрачность + малые обои
            ApplyFlags();                           // подсказки и музыка
            SaveSettings();
        }
    }
}
