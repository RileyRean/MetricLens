using System;
using System.Collections.Generic;
using System.Globalization;

namespace MetricLens
{
    // The viewer's light theme as a translation of its dark colours: every colour the viewer uses (Ui.Br("#...") in code,
    // '#...' in App.xaml) is written as its dark value, and the light theme swaps each for the value here. One table for
    // code and styles, so a colour cannot be light in one place and dark in another. Colours not listed are the same in
    // both themes (the close button's red, the collector's state colours). Plain data (no WPF) so the tests can
    // check contrast and that every colour in the viewer's sources has a light value.
    public static class ThemeColors
    {
        // The light card and page backgrounds the contrast checks use.
        public const string LightSurface = "#FFFFFF", LightPage = "#F1F2F4";
        // The dark ones (RogControl's greys).
        public const string DarkSurface = "#2D3137", DarkPage = "#24272C";

        // Dark series colours (Ui.Slots) and their light-background steps: the same hues, darker, each at least 3:1
        // against the light card (WCAG 2.x non-text contrast for chart lines), checked by ThemeTests.
        public static readonly string[] DarkSlots = { "#338CED", "#E76624", "#00A888", "#D28E05", "#E24D8B", "#0AAC23", "#9887EF", "#EB6263" };
        public static readonly string[] LightSlots = { "#1F6FD1", "#C8501A", "#00866C", "#A86F00", "#C7336F", "#138A2A", "#6F5BD6", "#C94446" };

        // Colours that stay as they are in the light theme (listed so the source check knows they were thought about).
        public static readonly HashSet<string> Same = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "#E81123", "#B50E1C",                                       // close button
            // The colour of the collector's state (Home, the left rail, the tray panel) and the dark text and buttons on it.
            "#3FAE86", "#E0912A", "#9AA3B0", "#111315", "#F1F2F4", "#26111315", "#40111315", "#99111315", "#BF111315", "#D9111315"
        };

        // Dark value -> light value.
        public static readonly Dictionary<string, string> Light = Build();

        static Dictionary<string, string> Build()
        {
            var m = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                // text (and the light fill of the main button, whose own text is #16181B)
                { "#F0F1F3", "#1C1F23" }, { "#C8CED6", "#3F444C" }, { "#B2B9C3", "#565D67" }, { "#98A2B0", "#6E7681" }, { "#8A93A1", "#7C8490" },
                { "#16181B", "#FFFFFF" }, { "#DDE0E5", "#3A3F47" },
                // status (also text): darker steps that read on white
                { "#5CC49C", "#1B7A57" }, { "#F0C064", "#8A5300" }, { "#F6A599", "#B3372B" }, { "#F08A7C", "#C4493B" },
                { "#26FF6E6E", "#2EE53935" }, { "#22FFB74D", "#33FFA726" },
                // surfaces: card, page, the left rail and insets, boxes to fill in and pop-ups
                { "#2D3137", "#FFFFFF" }, { "#24272C", "#F1F2F4" }, { "#1D2024", "#E6E9ED" }, { "#1B1E22", "#FFFFFF" }, { "#F01B1E22", "#F8FFFFFF" },
                // hover, chosen and pressed
                { "#2A2E34", "#ECEEF1" }, { "#343941", "#DDE1E6" }, { "#3A4049", "#D3D8DF" }, { "#4A515C", "#C3C9D2" },
                { "#4A3A3C", "#FBE9E7" }, { "#6B4644", "#F3CFCA" }, { "#30F0F1F3", "#301C1F23" }, { "#66F0C064", "#66F0B429" },
                // lines, and the borders of controls
                { "#434953", "#D5D8DE" }, { "#6B7380", "#858C97" },
                // caption buttons: a dark veil instead of a light one
                { "#33FFFFFF", "#1A000000" }, { "#22FFFFFF", "#26000000" },
            };
            for (int i = 0; i < DarkSlots.Length; i++) m[DarkSlots[i]] = LightSlots[i];
            return m;
        }

        // The colour for the theme: the light value of a dark colour, or the colour itself.
        public static string Map(string hex, bool light)
        {
            string l;
            return light && hex != null && Light.TryGetValue(hex, out l) ? l : hex;
        }

        // WCAG 2.x contrast ratio of two opaque colours (#RRGGBB or #AARRGGBB; alpha is ignored).
        public static double Contrast(string a, string b)
        {
            double la = Luminance(a), lb = Luminance(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        public static double Luminance(string hex)
        {
            string h = hex.TrimStart('#');
            if (h.Length == 8) h = h.Substring(2);
            if (h.Length != 6) throw new FormatException("Not a colour: " + hex);
            double r = Channel(h, 0), g = Channel(h, 2), bl = Channel(h, 4);
            return 0.2126 * r + 0.7152 * g + 0.0722 * bl;
        }

        static double Channel(string h, int at)
        {
            double c = int.Parse(h.Substring(at, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
    }
}
