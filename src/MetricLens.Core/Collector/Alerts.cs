using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MetricLens.Data;

namespace MetricLens
{
    // A condition the collector watches at every poll: "CPU temperature above 95 °C for 10 s". When it has held for
    // Seconds, the collector writes "alert: <text>" into the session (and a running capture) and lists it in state.json, so
    // the viewer's tray icon can show a notification. It fires again only after CooldownSeconds, and only while the
    // condition still holds (or holds again). Saved in settings.json (CollectorSettings.Alerts).
    public sealed class AlertRule
    {
        public string Name { get; set; } = "";
        public bool Enabled { get; set; } = true;
        // A shortcut (AlertTargets: cpu.temp, gpu.temp, gpu.hotspot, cpu.power, gpu.power, whea) or a series id
        // ("/amdcpu/0/temperature/2"). Only recorded sensors can be watched.
        public string Sensor { get; set; } = AlertTargets.CpuTemp;
        // false: fires above the threshold; true: below it.
        public bool Below { get; set; }
        public double Threshold { get; set; } = 95;
        public int Seconds { get; set; } = 10;
        public int CooldownSeconds { get; set; } = 300;

        public AlertRule() { }

        public AlertRule(string sensor, bool below, double threshold, int seconds, bool enabled = true)
        {
            Sensor = sensor;
            Below = below;
            Threshold = threshold;
            Seconds = seconds;
            Enabled = enabled;
        }

        public bool IsWhea { get { return string.Equals(Sensor, AlertTargets.Whea, StringComparison.OrdinalIgnoreCase); } }

        // The rule in words, for the event text and the settings list: "CPU temperature above 95 °C for 10 s".
        public string Describe(string unit = null, string sensorName = null)
        {
            if (Name.Length > 0) return Name;
            if (IsWhea) return "Hardware error (WHEA)";
            string what = sensorName ?? AlertTargets.Label(Sensor);
            if (unit == null) unit = AlertTargets.UnitOf(Sensor);
            string t = Threshold.ToString("0.##", CultureInfo.InvariantCulture) + (unit.Length > 0 ? " " + unit : "");
            return what + (Below ? " below " : " above ") + t + (Seconds > 0 ? " for " + Seconds + " s" : "");
        }

        public AlertRule Normalize()
        {
            Name = (Name ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (Name.Length > 80) Name = Name.Substring(0, 80);
            Sensor = (Sensor ?? "").Trim();
            if (Sensor.Length == 0) Sensor = AlertTargets.CpuTemp;
            if (Sensor.Length > 300) Sensor = Sensor.Substring(0, 300);
            if (double.IsNaN(Threshold) || double.IsInfinity(Threshold)) Threshold = 0;
            Seconds = Seconds < 0 ? 0 : Seconds > 3600 ? 3600 : Seconds;
            CooldownSeconds = CooldownSeconds < 0 ? 0 : CooldownSeconds > 86400 ? 86400 : CooldownSeconds;
            return this;
        }

        // Identifies a rule across settings reloads (its cooldown carries over).
        internal string Key { get { return Sensor + "|" + Below + "|" + Threshold.ToString("R", CultureInfo.InvariantCulture) + "|" + Seconds; } }
    }

    // Category shortcuts for alert rules, so one rule works on any PC (the series ids differ between CPUs and GPUs).
    public static class AlertTargets
    {
        public const string CpuTemp = "cpu.temp", GpuTemp = "gpu.temp", GpuHotSpot = "gpu.hotspot", CpuPower = "cpu.power", GpuPower = "gpu.power", Whea = "whea";
        public static readonly string[] Shortcuts = { CpuTemp, GpuTemp, GpuHotSpot, CpuPower, GpuPower, Whea };

        public static bool IsShortcut(string sensor) { return Shortcuts.Contains(sensor ?? "", StringComparer.OrdinalIgnoreCase); }

        public static string Label(string sensor)
        {
            switch ((sensor ?? "").ToLowerInvariant())
            {
                case CpuTemp: return "CPU temperature";
                case GpuTemp: return "GPU temperature";
                case GpuHotSpot: return "GPU hot spot";
                case CpuPower: return "CPU power";
                case GpuPower: return "GPU power";
                case Whea: return "Hardware error (WHEA)";
                default: return sensor ?? "";
            }
        }

        public static string UnitOf(string sensor)
        {
            switch ((sensor ?? "").ToLowerInvariant())
            {
                case CpuTemp: case GpuTemp: case GpuHotSpot: return "°C";
                case CpuPower: case GpuPower: return "W";
                default: return "";
            }
        }

        // The columns a rule watches: for a shortcut one sensor per device of that kind (the same choice of names as
        // RunSummary's headline numbers), for a series id that column. Empty when the PC has no such recorded sensor.
        public static int[] Columns(string sensor, IList<SensorInfo> cols)
        {
            var list = new List<int>();
            string s = (sensor ?? "").ToLowerInvariant();
            if (!IsShortcut(s))
            {
                for (int i = 0; i < cols.Count; i++)
                    if (string.Equals(cols[i].Id, sensor, StringComparison.OrdinalIgnoreCase)) { list.Add(i); break; }
                return list.ToArray();
            }
            string category, type, words;
            switch (s)
            {
                case CpuTemp: category = Units.Cpu; type = "Temperature"; words = "package|tctl|tdie|cpu"; break;
                case CpuPower: category = Units.Cpu; type = "Power"; words = "package|cpu"; break;
                case GpuTemp: category = Units.Gpu; type = "Temperature"; words = "gpu core|core|gpu"; break;
                case GpuHotSpot: category = Units.Gpu; type = "Temperature"; words = "hot spot|hotspot|junction"; break;
                case GpuPower: category = Units.Gpu; type = "Power"; words = "package|board|gpu power|gpu"; break;
                default: return list.ToArray();
            }
            var byHw = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            var order = new List<string>();
            for (int i = 0; i < cols.Count; i++)
            {
                var c = cols[i];
                if (!string.Equals(c.Type, type, StringComparison.OrdinalIgnoreCase) || Units.Category(c.ToSeries()) != category) continue;
                bool hot = Has(c.Name, "hot spot") || Has(c.Name, "hotspot") || Has(c.Name, "junction");
                // The GPU temperature is the core's, never the hot spot's (that has its own shortcut).
                if (s == GpuTemp && hot) continue;
                if (s == GpuHotSpot && !hot) continue;
                string hw = c.Hardware ?? "";
                List<int> l;
                if (!byHw.TryGetValue(hw, out l)) { byHw[hw] = l = new List<int>(); order.Add(hw); }
                l.Add(i);
            }
            foreach (var hw in order)
            {
                var cand = byHw[hw];
                // Derived values first, then the first name with a preferred word (in the order listed), then the first.
                var derived = cand.Where(i => (cols[i].Id ?? "").StartsWith(SensorInfo.DerivedPrefix, StringComparison.OrdinalIgnoreCase)).ToList();
                if (derived.Count > 0) cand = derived;
                int pick = -1;
                foreach (var w in words.Split('|'))
                {
                    pick = cand.FirstOrDefault(i => Has(cols[i].Name, w), -1);
                    if (pick >= 0) break;
                }
                list.Add(pick >= 0 ? pick : cand[0]);
            }
            return list.ToArray();
        }

        static bool Has(string name, string word) { return (name ?? "").IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0; }
    }
}

namespace MetricLens.Collector
{
    // Checks the alert rules at every poll. Bind (when the rules or the columns change) does all the looking up;
    // Evaluate only walks arrays, so the per-poll path stays free of allocations. Times are the engine's steady clock.
    public sealed class AlertEvaluator
    {
        sealed class Slot
        {
            public AlertRule Rule;
            public int[] Cols;
            public string Unit = "";
            public string Label = "";
            // Steady time since when the condition holds (Ticks; -1: it does not), and of the last alert.
            public long Since = -1;
            public long Fired = long.MinValue;
            public float Value;
        }

        Slot[] _slots = new Slot[0];
        readonly List<int> _fired = new List<int>();
        int _sensorRules;

        // The rules that watch a sensor that is not recorded (shown in the log once per Bind).
        public readonly List<string> Unbound = new List<string>();
        public int Count { get { return _slots.Length; } }

        public void Bind(IList<AlertRule> rules, IList<SensorInfo> cols)
        {
            var old = new Dictionary<string, long>();
            foreach (var s in _slots) old[s.Rule.Key] = s.Fired;
            var list = new List<Slot>();
            Unbound.Clear();
            foreach (var r in rules ?? new List<AlertRule>())
            {
                if (r == null || !r.Enabled) continue;
                var slot = new Slot { Rule = r, Cols = r.IsWhea ? new int[0] : AlertTargets.Columns(r.Sensor, cols) };
                if (!r.IsWhea && slot.Cols.Length == 0) { Unbound.Add(r.Describe()); continue; }
                if (slot.Cols.Length > 0)
                {
                    var c = cols[slot.Cols[0]];
                    slot.Unit = c.Unit ?? "";
                    slot.Label = AlertTargets.IsShortcut(r.Sensor) ? AlertTargets.Label(r.Sensor) : (c.Hardware.Length > 0 ? c.Hardware + " " : "") + c.Name;
                }
                long f;
                if (old.TryGetValue(r.Key, out f)) slot.Fired = f;
                list.Add(slot);
            }
            // Sensor rules first, so Evaluate can stop at the WHEA ones.
            _slots = list.Where(x => !x.Rule.IsWhea).Concat(list.Where(x => x.Rule.IsWhea)).ToArray();
            _sensorRules = list.Count(x => !x.Rule.IsWhea);
            _fired.Clear();
            if (_fired.Capacity < _slots.Length) _fired.Capacity = _slots.Length;
        }

        // Checks one poll's values. Returns how many rules fired; Fired(i) gives each one's index for Text.
        public int Evaluate(float[] row, DateTime now)
        {
            _fired.Clear();
            long t = now.Ticks;
            for (int k = 0; k < _sensorRules; k++)
            {
                var s = _slots[k];
                var r = s.Rule;
                // Above: the highest of the watched sensors (one per device); below: the lowest. Gaps (NaN) are skipped;
                // with no value at all the condition is unknown, and the time it held starts again.
                float v = float.NaN;
                var cols = s.Cols;
                for (int j = 0; j < cols.Length; j++)
                {
                    int c = cols[j];
                    if (c >= row.Length) continue;
                    float x = row[c];
                    if (float.IsNaN(x)) continue;
                    if (float.IsNaN(v) || (r.Below ? x < v : x > v)) v = x;
                }
                bool hit = !float.IsNaN(v) && (r.Below ? v < r.Threshold : v > r.Threshold);
                if (!hit) { s.Since = -1; continue; }
                if (s.Since < 0) s.Since = t;
                if (t - s.Since < r.Seconds * TimeSpan.TicksPerSecond) continue;
                if (s.Fired != long.MinValue && t - s.Fired < r.CooldownSeconds * TimeSpan.TicksPerSecond) continue;
                s.Fired = t;
                s.Value = v;
                _fired.Add(k);
            }
            return _fired.Count;
        }

        public int Fired(int i) { return _fired[i]; }

        // A WHEA error came in: the "any hardware error" rules that are not cooling down fire. Returns how many.
        public int Whea(DateTime now)
        {
            _fired.Clear();
            long t = now.Ticks;
            for (int k = _sensorRules; k < _slots.Length; k++)
            {
                var s = _slots[k];
                if (s.Fired != long.MinValue && t - s.Fired < s.Rule.CooldownSeconds * TimeSpan.TicksPerSecond) continue;
                s.Fired = t;
                _fired.Add(k);
            }
            return _fired.Count;
        }

        // The event text of a fired rule: "alert: CPU temperature above 95 °C for 10 s (97.2 °C)".
        public string Text(int slot, string whea = null)
        {
            var s = _slots[slot];
            string text;
            if (s.Rule.IsWhea) text = s.Rule.Describe() + (string.IsNullOrEmpty(whea) ? "" : ": " + whea);
            else
            {
                text = s.Rule.Describe(s.Unit, s.Label);
                text += " (" + s.Value.ToString("0.#", CultureInfo.InvariantCulture) + (s.Unit.Length > 0 ? " " + s.Unit : "") + ")";
            }
            text = "alert: " + text;
            return text.Length > 200 ? text.Substring(0, 200) : text;
        }
    }
}
