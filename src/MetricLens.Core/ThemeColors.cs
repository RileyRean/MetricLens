using System;
using System.Collections.Generic;
using System.Globalization;

namespace MetricLens
{
    // The viewer's light theme as a translation of its dark colours: every colour the viewer uses (Ui.Br("#...") in code,
    // '#...' in App.xaml) is written as its dark value, and the light theme swaps each for the value here. One table for
    // code and styles, so a colour cannot be light in one place and dark in another. Colours not listed are the same in
    // both themes (the accent, the close button's red, white text on the accent). Plain data (no WPF) so the tests can
    // check contrast and that every colour in the viewer's sources has a light value.
    public static class ThemeColors
    {
        // The light card and page backgrounds the contrast checks use.
        public const string LightSurface = "#FFFFFF", LightPage = "#F4F4F6";

        // Dark series colours (Ui.Slots) and their light-background steps: the same hues, darker, each at least 3:1
        // against the light card (WCAG 2.x non-text contrast for chart lines), checked by ThemeTests.
        public static readonly string[] DarkSlots = { "#338CED", "#E76624", "#00A888", "#D28E05", "#E24D8B", "#0AAC23", "#9887EF", "#EB6263" };
        public static readonly string[] LightSlots = { "#1F6FD1", "#C8501A", "#00866C", "#A86F00", "#C7336F", "#138A2A", "#6F5BD6", "#C94446" };

        // Colours that stay as they are in the light theme (listed so the source check knows they were thought about).
        public static readonly HashSet<string> Same = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "#3A5FCD", "#4A6FE0", "#2F4FB0", "#303A5FCD", "#663A5FCD", // accent, its hover and press, selection, search glow
            "#FFFFFF", "#E81123", "#B50E1C", "#E22E3A"                  // text on the accent, close button, menu bar
        };

        // Dark value -> light value.
        public static readonly Dictionary<string, string> Light = Build();

        static Dictionary<string, string> Build()
        {
            var m = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                // text
                { "#E6E6E6", "#1F1F23" }, { "#F0F0F0", "#1F1F23" }, { "#DDDDDD", "#2A2A30" }, { "#D8D8D8", "#2A2A30" },
                { "#F4F4F6", "#1F1F23" }, { "#C4C4CA", "#4A4B53" }, { "#C8C8C8", "#55565E" }, { "#A8A8A8", "#5C5D66" }, { "#9C9C9C", "#6E6F78" }, { "#8A8A8A", "#7F7F86" },
                { "#7A7A7A", "#9A9BA3" }, { "#555555", "#B8B9C0" },
                // status (also text): darker steps that read on white
                { "#7BD88F", "#1E8A3C" }, { "#FFB74D", "#9A4F00" }, { "#FF6E6E", "#C62828" },
                { "#26FF6E6E", "#2EE53935" }, { "#22FFB74D", "#33FFA726" },
                // surfaces
                { "#242424", "#FFFFFF" }, { "#1B1B1F", "#F4F4F6" }, { "#1E1F24", "#F6F6F8" }, { "#141414", "#ECECEF" },
                { "#14141A", "#FFFFFF" }, { "#2B2B2B", "#FFFFFF" }, { "#2B2B2F", "#FFFFFF" }, { "#1F2129", "#E6E8EE" },
                { "#F02B2B2F", "#F8FFFFFF" },
                // hover and selection backgrounds
                { "#353535", "#ECEDF1" }, { "#262626", "#ECEDF1" }, { "#26262B", "#E4E5EA" }, { "#2C2E36", "#E6E8EE" },
                { "#262A36", "#E3E9F8" }, { "#2A2B31", "#F0F1F4" }, { "#33363F", "#E6E8EE" }, { "#454A5A", "#D7DBE6" },
                { "#3A3C46", "#D3D6DF" },
                // lines and borders
                { "#2E2F36", "#DCDDE2" }, { "#34353C", "#D9DAE0" }, { "#373737", "#DADBE0" }, { "#383838", "#CFD0D6" },
                { "#3A3B42", "#C9CAD0" }, { "#2C2D33", "#E6E7EB" }, { "#3A3D48", "#C4C6CE" }, { "#454545", "#C4C6CE" }, { "#707070", "#85868E" },
                { "#4A4C57", "#B9BCC6" }, { "#4A4B55", "#C4C6CE" },
                // see-through bars over the dotted backdrop (title bar, menu, toolbars, status bar)
                { "#B3141416", "#CCF7F7F9" }, { "#C0141416", "#D9F7F7F9" }, { "#B30E0E10", "#CCF0F0F3" }, { "#A6121214", "#B3F4F4F6" },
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
