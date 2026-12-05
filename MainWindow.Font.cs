using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LiteBrowser
{
    public partial class MainWindow
    {
        // =====================================================================
        //  Кастомизация: Шрифт (Default / Custom)
        // =====================================================================
        // Свойство, а не static readonly: порядок инициализации статических полей между файлами partial-класса не определён,
        // и поле могло вычисляться раньше DataDir (DataDir == null -> ошибка запуска).
        static string FontsDir => Path.Combine(DataDir, "fonts");

        async void Font_Click(object s, RoutedEventArgs e)
        {
            RefreshFontPanel();
            await OpenOverlay(FontPanel, true);
        }

        void RefreshFontPanel()
        {
            Brush on = new SolidColorBrush(Color.FromArgb(0xAA, 255, 255, 255));
            bool custom = cfg.FontMode == "custom" && cfg.FontFile != null;
            FontFrameDefault.BorderBrush = custom ? Brushes.Transparent : on;
            FontFrameCustom.BorderBrush = custom ? on : Brushes.Transparent;
            FontStatus.Text = custom
                ? "Свой шрифт: " + Path.GetFileName(cfg.FontFile)
                : "Нажмите Custom и выберите файл шрифта: .ttf, .otf, .woff, .woff2, .eot";
        }

        void FontDefault_Click(object s, RoutedEventArgs e)
        {
            cfg.FontMode = "default";
            cfg.FontFile = null;
            SaveSettings();
            ApplyFont();
            RefreshFontPanel();
        }

        void FontCustom_Click(object s, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Выберите файл шрифта",
                Filter = "Шрифты|*.ttf;*.otf;*.woff;*.woff2;*.eot;*.svg|Все файлы|*.*"
            };
            if (dlg.ShowDialog() != true) return;

            string? newDir = null;
            try
            {
                var (data, ext) = FontConvert.ToSfnt(File.ReadAllBytes(dlg.FileName), Path.GetExtension(dlg.FileName));
                newDir = Path.Combine(FontsDir, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(newDir);
                string file = Path.Combine(newDir, "font" + ext);
                File.WriteAllBytes(file, data);

                if (LoadFontFamily(file) == null) throw new InvalidDataException("Не удалось прочитать шрифт.");

                cfg.FontMode = "custom";
                cfg.FontFile = file;
                SaveSettings();
                ApplyFont();
                RefreshFontPanel();
                CleanOldFonts(newDir);
            }
            catch (Exception ex)
            {
                try { if (newDir != null) Directory.Delete(newDir, true); } catch { }
                MessageBox.Show(this, "Не удалось применить шрифт.\n\n" + ex.Message, "Шрифт",
                                MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        static FontFamily? LoadFontFamily(string file)
        {
            _ = new GlyphTypeface(new Uri(file));   // бросит исключение, если файл — не шрифт
            string dir = Path.GetDirectoryName(file)!.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            return Fonts.GetFontFamilies(new Uri(dir)).FirstOrDefault();
        }

        static void CleanOldFonts(string keep)
        {
            try
            {
                foreach (var d in Directory.GetDirectories(FontsDir))
                    if (!string.Equals(d, keep, StringComparison.OrdinalIgnoreCase))
                        try { Directory.Delete(d, true); } catch { }
            }
            catch { }
        }

        // Применяет выбранный шрифт ко всему интерфейсу (все окна браузера)
        void ApplyFont()
        {
            FontFamily? ff = null;
            if (cfg.FontMode == "custom" && cfg.FontFile != null && File.Exists(cfg.FontFile))
            {
                try { ff = LoadFontFamily(cfg.FontFile); } catch { ff = null; }
            }

            foreach (Window? w in new Window?[] { this, search, mBtn, mPanel })
            {
                if (w == null) continue;
                if (ff == null) w.ClearValue(Control.FontFamilyProperty);
                else w.FontFamily = ff;
            }
            RenderTiles();   // контекстные меню плиток создаются заново с нужным шрифтом
            PositionSearch();
        }
    }
}
