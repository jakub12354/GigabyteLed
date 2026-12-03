using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace GigabyteLed.Configurator
{
    /// Nazwy, kolory i małe pomocnicze funkcje interfejsu.
    static class Ui
    {
        // polskie nazwy efektów; oryginalne nazwy z GCC w podpowiedziach (EffectTips)
        public static readonly Dictionary<string, string> EffectLabels = new()
        {
            ["static"] = "Statyczny", ["breathing"] = "Pulsowanie", ["wave"] = "Tęczowa fala", ["neon"] = "Cykl kolorów",
            ["sunset"] = "RGB", ["sunsetbreathing"] = "RGB – pulsowanie", ["sunsetneon"] = "RGB – fala", ["custom"] = "Własne RGB",
        };

        public static readonly Dictionary<string, string> EffectTips = new()
        {
            ["static"] = "GCC: Static", ["breathing"] = "GCC: Pulse", ["wave"] = "GCC: Rainbow Wave", ["neon"] = "GCC: Cycle",
            ["sunset"] = "GCC: RGB", ["sunsetbreathing"] = "GCC: RGB Pulse", ["sunsetneon"] = "GCC: RGB Wave", ["custom"] = "GCC: Custom",
        };

        // które ustawienia mają sens dla danego efektu
        static readonly HashSet<string> NoColor = new() { "wave", "neon", "sunset", "sunsetbreathing", "sunsetneon", "custom" };
        static readonly HashSet<string> NoSpeed = new() { "static", "custom" };
        static readonly HashSet<string> WithDirection = new() { "wave" };

        public static bool UsesColor(string e) => !NoColor.Contains(e);
        public static bool UsesSpeed(string e) => !NoSpeed.Contains(e);
        public static bool UsesDirection(string e) => WithDirection.Contains(e);

        // kolory palety firmware (indeks = kod koloru)
        public static readonly (int code, string label, Color color)[] Palette =
        {
            (1, "Czerwony", Color.FromRgb(0xFF, 0x2E, 0x2E)), (2, "Zielony", Color.FromRgb(0x2E, 0xE0, 0x5A)),
            (3, "Żółty", Color.FromRgb(0xFF, 0xE0, 0x2E)), (4, "Niebieski", Color.FromRgb(0x2E, 0x6B, 0xFF)),
            (5, "Pomarańczowy", Color.FromRgb(0xFF, 0x8A, 0x00)), (6, "Fioletowy", Color.FromRgb(0xA8, 0x3A, 0xFF)),
            (7, "Biały", Colors.White), (8, "Losowy", Colors.Transparent),
        };

        // kierunki fali (kody firmware: 1 góra, 2 dół, 3 lewo, 4 prawo)
        public static readonly (int code, string label)[] Directions =
        {
            (3, "← Lewo"), (4, "Prawo →"), (1, "↑ Góra"), (2, "↓ Dół"),
        };

        public static Brush Rainbow()
        {
            var g = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
            string[] stops = { "#FF2E2E", "#FF8A00", "#FFE02E", "#2EE05A", "#2EC8FF", "#2E6BFF", "#A83AFF", "#FF2E9A" };
            for (int i = 0; i < stops.Length; i++)
                g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(stops[i]), i / (double)(stops.Length - 1)));
            g.Freeze();
            return g;
        }

        public static Brush PaletteBrush(int code)
        {
            if (code == 8) return Rainbow();
            foreach (var p in Palette)
                if (p.code == code) return new SolidColorBrush(p.color);
            return Brushes.Black;
        }

        public static Color ToColor(Rgb c) => Color.FromRgb(c.R, c.G, c.B);
        public static Rgb ToRgb(Color c) => new Rgb(c.R, c.G, c.B);

        public static TextBlock Label(string text) => new TextBlock { Text = text, Style = (Style)Application.Current.Resources["SectionLabel"] };

        public static Brush Res(string key) => (Brush)Application.Current.Resources[key];

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        /// Ciemny pasek tytułu okna (Windows 10 20H1+ / 11).
        public static void UseDarkTitleBar(Window w)
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            int on = 1;
            DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
        }
    }
}
