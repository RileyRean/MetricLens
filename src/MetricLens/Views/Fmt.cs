using System;
using System.Globalization;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows;

namespace MetricLens.Viewer
{
    // How values and differences are written in the table and the cursor tooltip: a fixed number of decimals per kind of
    // sensor, so a column of numbers lines up, and differences with an arrow (direction in the arrow, never in a colour:
    // a higher temperature is bad, a higher clock is good).
    public static class Fmt
    {
        public static int Decimals(string type)
        {
            switch (type)
            {
                case "Temperature": case "Power": case "Data": case "FrameRate": return 1;
                case "FrameTime": return 2;
                case "Voltage": return 3;
                case "Current": return 2;
                case "Clock": case "Load": case "Control": case "Level": case "Fan": case "Frequency": case "Humidity": return 0;
                default: return -1;
            }
        }

        public static string Value(double v, string type)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return "–";
            int d = Decimals(type);
            return d < 0 ? Ui.Num(v) : v.ToString("F" + d, CultureInfo.CurrentCulture);
        }

        // "▲ 3.6", "▼ 0.5", "= 0" (equal at the shown precision).
        public static string Delta(double d, string type)
        {
            if (double.IsNaN(d) || double.IsInfinity(d)) return "";
            string mag = Value(Math.Abs(d), type);
            double shown;
            if (double.TryParse(mag, NumberStyles.Float, CultureInfo.CurrentCulture, out shown) && shown == 0) return "= 0";
            return (d > 0 ? "▲ " : "▼ ") + mag;
        }

        // "+5.4%" of the base, or "" when the base is about zero.
        public static string Percent(double d, double baseValue)
        {
            if (double.IsNaN(d) || double.IsNaN(baseValue) || Math.Abs(baseValue) < 1e-9) return "";
            double p = d / Math.Abs(baseValue) * 100;
            return (p >= 0 ? "+" : "−") + Math.Abs(p).ToString("0.#", CultureInfo.CurrentCulture) + "%";
        }

        // A run summary's headline as tile text: the average, and "peak 98" below.
        public static string Avg(MetricLens.Data.Headline h) { return Value(h.Stats.Avg, h.Type); }
        public static string Peak(MetricLens.Data.Headline h) { return "peak " + Value(h.Stats.Max, h.Type) + (h.Unit.Length > 0 ? " " + h.Unit : ""); }

        // Digits of equal width, so numbers line up in columns.
        public static T Tabular<T>(T t) where T : DependencyObject
        {
            Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
            return t;
        }
    }
}
