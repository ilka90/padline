using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Padline
{
    // Colours of the interface. Theme.xaml refers to them by name.
    static class Theme
    {
        public static readonly string[] Modes = { "system", "dark", "light" };
        public static readonly string[] Accents = { "teal", "blue", "violet", "pink", "orange" };

        static readonly Dictionary<string, string> dark = new Dictionary<string, string>
        {
            { "Base", "#141617" }, { "Side", "#191C1D" }, { "Raised", "#202425" }, { "TileLine", "#202425" }, { "Hover", "#2A2F31" },
            { "Line", "#32383A" }, { "Track", "#4A5356" }, { "Ink", "#EDF1F0" }, { "Muted", "#A3AEAC" }, { "OnAccent", "#0C1514" }, { "Danger", "#FF8A80" },
            { "teal", "#5CC4B4" }, { "blue", "#7FB2FF" }, { "violet", "#B9A1FF" }, { "pink", "#FF9CC2" }, { "orange", "#FFB066" },
        };
        static readonly Dictionary<string, string> light = new Dictionary<string, string>
        {
            { "Base", "#F5F7F7" }, { "Side", "#EAEEED" }, { "Raised", "#FFFFFF" }, { "TileLine", "#DBE1E0" }, { "Hover", "#E0E6E5" },
            { "Line", "#C9D1CF" }, { "Track", "#9FABA8" }, { "Ink", "#17201E" }, { "Muted", "#505C59" }, { "OnAccent", "#FFFFFF" }, { "Danger", "#A92019" },
            { "teal", "#0A6B5E" }, { "blue", "#1D58B0" }, { "violet", "#6240BD" }, { "pink", "#A62560" }, { "orange", "#8A4300" },
        };

        public static bool IsLight(string mode)
        {
            if (mode != "system") return mode == "light";
            using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                return k != null && Equals(k.GetValue("AppsUseLightTheme"), 1);
        }

        public static Dictionary<string, Color> Colors(bool isLight, string accent)
        {
            var source = isLight ? light : dark;
            var result = new Dictionary<string, Color>();
            foreach (var pair in source)
                if (Array.IndexOf(Accents, pair.Key) < 0) result[pair.Key] = Parse(pair.Value);
            var main = Parse(source[Array.IndexOf(Accents, accent) < 0 ? "teal" : accent]);
            result["Accent"] = main;
            result["AccentHover"] = Mix(main, isLight ? System.Windows.Media.Colors.Black : System.Windows.Media.Colors.White, 0.2);
            return result;
        }

        public static Color Swatch(bool isLight, string accent) { return Parse((isLight ? light : dark)[accent]); }

        public static void Apply(ResourceDictionary target, string mode, string accent)
        {
            foreach (var pair in Colors(IsLight(mode), accent))
            {
                var brush = new SolidColorBrush(pair.Value);
                brush.Freeze();
                target[pair.Key] = brush;
            }
        }

        // WCAG contrast ratio
        public static double Contrast(Color a, Color b)
        {
            double x = Luminance(a), y = Luminance(b);
            return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
        }

        static double Luminance(Color c) { return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B); }
        static double Linear(byte v) { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        static Color Parse(string hex) { return (Color)ColorConverter.ConvertFromString(hex); }
        static Color Mix(Color a, Color b, double part)
        {
            return Color.FromRgb((byte)(a.R + (b.R - a.R) * part), (byte)(a.G + (b.G - a.G) * part), (byte)(a.B + (b.B - a.B) * part));
        }
    }
}
