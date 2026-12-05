using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace LiteBrowser
{
    /// <summary>Присоединяемые свойства для строк меню (значок и стрелка справа) и набор векторных значков.</summary>
    public static class Ui
    {
        public static readonly DependencyProperty IconProperty =
            DependencyProperty.RegisterAttached("Icon", typeof(Geometry), typeof(Ui), new PropertyMetadata(null));
        public static Geometry? GetIcon(DependencyObject o) => (Geometry?)o.GetValue(IconProperty);
        public static void SetIcon(DependencyObject o, Geometry? v) => o.SetValue(IconProperty, v);

        public static readonly DependencyProperty TrailProperty =
            DependencyProperty.RegisterAttached("Trail", typeof(Geometry), typeof(Ui), new PropertyMetadata(null));
        public static Geometry? GetTrail(DependencyObject o) => (Geometry?)o.GetValue(TrailProperty);
        public static void SetTrail(DependencyObject o, Geometry? v) => o.SetValue(TrailProperty, v);

        public static readonly DependencyProperty GlyphProperty =
            DependencyProperty.RegisterAttached("Glyph", typeof(string), typeof(Ui), new PropertyMetadata(""));
        public static string GetGlyph(DependencyObject o) => (string)o.GetValue(GlyphProperty);
        public static void SetGlyph(DependencyObject o, string v) => o.SetValue(GlyphProperty, v);

        static readonly Dictionary<string, string> data = new()
        {
            ["palette"] = "M10,2 C5,2 2,5.5 2,9.5 C2,14 6,18 10.5,18 C12,18 12.5,16.8 11.8,15.8 C11,14.6 11.8,13.5 13.2,13.5 H15 C16.7,13.5 18,12.2 18,10.5 C18,5.8 14.5,2 10,2 Z M6,8.5 L6,8.6 M9.5,5.5 L9.5,5.6 M13.5,7 L13.5,7.1",
            ["music"] = "M9,3 V15 M9,3 L17,1.5 V13 M9,15 A2.5,2.5 0 1 1 4,15 A2.5,2.5 0 1 1 9,15 M17,13 A2.5,2.5 0 1 1 12,13 A2.5,2.5 0 1 1 17,13",
            ["search"] = "M8.5,2 A6.5,6.5 0 1 1 8.5,15 A6.5,6.5 0 1 1 8.5,2 M13.5,13.5 L18,18",
            ["db"] = "M3,5 C3,3.3 6,2 10,2 C14,2 17,3.3 17,5 C17,6.7 14,8 10,8 C6,8 3,6.7 3,5 Z M3,5 V15 C3,16.7 6,18 10,18 C14,18 17,16.7 17,15 V5 M3,10 C3,11.7 6,13 10,13 C14,13 17,11.7 17,10",
            ["sliders"] = "M2,5 H18 M2,10 H18 M2,15 H18 M6,3 V7 M13,8 V12 M8,13 V17",
            ["resize"] = "M2,7 V3 Q2,2 3,2 H7 M13,2 H17 Q18,2 18,3 V7 M18,13 V17 Q18,18 17,18 H13 M7,18 H3 Q2,18 2,17 V13",
            ["cross"] = "M10,5 A5,5 0 1 1 10,15 A5,5 0 1 1 10,5 M10,1 V5 M10,15 V19 M1,10 H5 M15,10 H19",
            ["image"] = "M3,3 H17 Q18,3 18,4 V16 Q18,17 17,17 H3 Q2,17 2,16 V4 Q2,3 3,3 Z M2,14 L7,9 L11,13 L14,10 L18,14 M13,6.5 L13,6.6",
            ["eye"] = "M1,10 C4,5 7,4 10,4 C13,4 16,5 19,10 C16,15 13,16 10,16 C7,16 4,15 1,10 Z M10,7 A3,3 0 1 1 10,13 A3,3 0 1 1 10,7",
            ["play"] = "M5,3 L16,10 L5,17 Z",
            ["clap"] = "M2,7 H18 V17 H2 Z M2,7 L4,3 H8 L6,7 M9,7 L11,3 H15 L13,7 M8.5,10.5 L12.5,12.5 L8.5,14.5 Z",
            ["layers"] = "M10,2 L18,6 L10,10 L2,6 Z M2,10 L10,14 L18,10 M2,14 L10,18 L18,14",
            ["chat"] = "M3,3 H17 Q18,3 18,4 V12 Q18,13 17,13 H9 L5,17 V13 H3 Q2,13 2,12 V4 Q2,3 3,3 Z M6,7 H14 M6,10 H11",
            ["ban"] = "M10,2 A8,8 0 1 1 10,18 A8,8 0 1 1 10,2 M4.5,4.5 L15.5,15.5",
            ["repeat"] = "M3,9 V8 Q3,5 6,5 H15 M12,2 L15,5 L12,8 M17,11 V12 Q17,15 14,15 H5 M8,12 L5,15 L8,18",
            ["star"] = "M10,2 L12.3,7.2 L18,7.8 L13.7,11.6 L15,17.2 L10,14.3 L5,17.2 L6.3,11.6 L2,7.8 L7.7,7.2 Z",
            ["expand"] = "M2,7 V2 H7 M2,2 L7,7 M13,2 H18 V7 M18,2 L13,7 M18,13 V18 H13 M18,18 L13,13 M7,18 H2 V13 M2,18 L7,13",
            ["window"] = "M2,4 Q2,3 3,3 H17 Q18,3 18,4 V16 Q18,17 17,17 H3 Q2,17 2,16 Z M2,7 H18 M5,5 L5,5.1 M7.5,5 L7.5,5.1",
            ["grid"] = "M3,3 H8 V8 H3 Z M12,3 H17 V8 H12 Z M3,12 H8 V17 H3 Z M12,12 H17 V17 H12 Z",
            ["plus"] = "M10,3 V17 M3,10 H17",
            ["folder"] = "M2,5 Q2,4 3,4 H8 L10,6 H17 Q18,6 18,7 V15 Q18,16 17,16 H3 Q2,16 2,15 Z",
            ["bag"] = "M4,7 H16 L17,17 H3 Z M7,7 V5 A3,3 0 0 1 13,5 V7",
            ["font"] = "M3,17 L10,3 L17,17 M5.5,12 H14.5",
            ["bolt"] = "M11,2 L4,11 H10 L9,18 L16,8 H10 Z",
            ["spark"] = "M10,2 L12,8 L18,10 L12,12 L10,18 L8,12 L2,10 L8,8 Z",
            ["clock"] = "M10,2 A8,8 0 1 1 10,18 A8,8 0 1 1 10,2 M10,6 V10 L13,12",
            ["download"] = "M10,2 V12 M6,8 L10,12 L14,8 M3,15 V17 H17 V15",
            ["shield"] = "M10,2 L17,5 V10 C17,14 14,17 10,18 C6,17 3,14 3,10 V5 Z",
            ["key"] = "M7,13 A4,4 0 1 1 7,5 A4,4 0 1 1 7,13 M10,9 H18 M15,9 V12 M18,9 V11.5",
            ["trash"] = "M3,5 H17 M7,5 V3 H13 V5 M5,5 L6,17 H14 L15,5 M8.5,8 V14 M11.5,8 V14",
            ["file"] = "M5,2 H12 L16,6 V18 H5 Z M12,2 V6 H16",
            ["paste"] = "M7,3 H15 V13 H7 Z M5,6 V16 H13",
            ["check"] = "M1,7 L6,12 L15,2",
            ["chev"] = "M0,0 L6,6 L0,12",
            ["down"] = "M0,0 L7,7 L14,0",
            ["x"] = "M0,0 L9,9 M9,0 L0,9",
        };

        /// <summary>Значок для кода: Ui.Icon("clock").</summary>
        public static Geometry Icon(string key)
        {
            var g = Geometry.Parse(data[key]);
            g.Freeze();
            return g;
        }

        /// <summary>Готовый значок-Path для строк, создаваемых кодом.</summary>
        public static System.Windows.Shapes.Path IconPath(string key, double size = 20, double thickness = 1.7)
        {
            return new System.Windows.Shapes.Path
            {
                Data = Icon(key), Stroke = new SolidColorBrush(Color.FromArgb(0xE6, 255, 255, 255)),
                StrokeThickness = thickness, StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                Stretch = Stretch.Uniform, Width = size, Height = size,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
        }
    }
}
