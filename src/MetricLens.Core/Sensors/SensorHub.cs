using System;
using System.Collections.Generic;
using System.Linq;
using MetricLens.Data;
using LibreHardwareMonitor.Hardware;

namespace MetricLens
{
    // What the collector needs from the hardware (SensorHub, or a fake in the tests).
    public interface ISensorSource : IDisposable
    {
        List<SensorInfo> All { get; }
        void Select(IList<SensorInfo> columns);
        void Read(IList<SensorInfo> columns, float[] into);
        List<SensorInfo> Snapshot();
        bool HasCpuTemperature();
    }

    // Reads the hardware through LibreHardwareMonitor (the same library RogControl uses). It needs administrator rights;
    // CPU temperatures and clocks also need the PawnIO driver (winget install namazso.PawnIO).
    // Only hardware that owns a recorded sensor is updated at each poll.
    public sealed class SensorHub : ISensorSource
    {
        public const string ClockAvgId = SensorInfo.DerivedPrefix + "cpu/clock/average";
        public const string ClockMaxId = SensorInfo.DerivedPrefix + "cpu/clock/fastest";

        readonly Computer _pc;
        readonly Dictionary<string, ISensor> _byId = new Dictionary<string, ISensor>(StringComparer.OrdinalIgnoreCase);
        readonly List<ISensor> _coreClocks = new List<ISensor>();
        IHardware _cpu;
        List<IHardware> _toUpdate = new List<IHardware>();
        bool _updateCpu;
        // The columns of the last Select with their sensors looked up once, so a poll does no lookups by id.
        IList<SensorInfo> _selected;
        ISensor[] _selSensors = new ISensor[0];
        string[] _selIds = new string[0];
        // Per hardware of _toUpdate: whether its last update failed; and per column, its hardware's place there (or -1).
        // LibreHardwareMonitor keeps the last values after a failed update, which must not be recorded as new ones.
        bool[] _failed = new bool[0];
        int[] _selHw = new int[0];

        public List<SensorInfo> All { get; private set; } = new List<SensorInfo>();

        public SensorHub(CollectorSettings s)
        {
            _pc = new Computer
            {
                IsCpuEnabled = s.Cpu,
                IsGpuEnabled = s.Gpu,
                IsMemoryEnabled = s.Memory,
                IsBatteryEnabled = s.Battery,
                IsMotherboardEnabled = s.Motherboard,
                IsStorageEnabled = s.Storage,
                IsNetworkEnabled = s.Network,
                IsControllerEnabled = s.Controller,
                IsPsuEnabled = s.Psu
            };
            _pc.Open();
            UpdateAll();
            Enumerate();
        }

        static IEnumerable<IHardware> Walk(IEnumerable<IHardware> list)
        {
            foreach (var h in list)
            {
                yield return h;
                foreach (var sub in Walk(h.SubHardware)) yield return sub;
            }
        }

        void UpdateAll()
        {
            foreach (var h in Walk(_pc.Hardware))
                try { h.Update(); } catch (Exception ex) { Log.Warn("Reading " + h.Name + " failed: " + ex.Message); }
        }

        // Lists every sensor again (hardware can appear later, for example a GPU that woke up). Ids stay the same.
        public List<SensorInfo> Enumerate()
        {
            var list = new List<SensorInfo>();
            _byId.Clear();
            _coreClocks.Clear();
            _cpu = null;
            foreach (var h in Walk(_pc.Hardware))
            {
                // Packet-capture, firewall and QoS layers of a network adapter are listed as adapters of their own.
                if (h.HardwareType == HardwareType.Network && Units.IsFilterAdapter(h.Name)) continue;
                if (h.HardwareType == HardwareType.Cpu && _cpu == null) _cpu = h;
                foreach (var s in h.Sensors)
                {
                    string id = s.Identifier.ToString();
                    if (_byId.ContainsKey(id)) continue;
                    _byId[id] = s;
                    string type = s.SensorType.ToString();
                    list.Add(new SensorInfo
                    {
                        Id = id,
                        Name = s.Name ?? id,
                        Hardware = h.Name ?? "",
                        HardwareType = h.HardwareType.ToString(),
                        Type = type,
                        Unit = Units.ForType(type),
                        Value = Val(s.Value)
                    });
                    if (h.HardwareType == HardwareType.Cpu && s.SensorType == SensorType.Clock && IsCoreClock(s.Name))
                        _coreClocks.Add(s);
                }
            }
            if (_coreClocks.Count > 0)
            {
                string cpu = _cpu != null ? _cpu.Name : "CPU";
                list.Add(new SensorInfo { Id = ClockAvgId, Name = "Core clock (average)", Hardware = cpu, HardwareType = "Cpu", Type = "Clock", Unit = "MHz", Value = Val(Average()) });
                list.Add(new SensorInfo { Id = ClockMaxId, Name = "Core clock (fastest)", Hardware = cpu, HardwareType = "Cpu", Type = "Clock", Unit = "MHz", Value = Val(Fastest()) });
            }
            All = list;
            return list;
        }

        // "Core #3" (AMD), "CPU Core #3" (Intel), "P-Core #3" and "E-Core #3" (Intel with two kinds of cores) are core
        // clocks; "Core #3 (Effective)", "Bus Speed" and averages are not.
        internal static bool IsCoreClock(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.IndexOf("Core #", StringComparison.OrdinalIgnoreCase) >= 0
                && name.IndexOf("Effective", StringComparison.OrdinalIgnoreCase) < 0
                && name.IndexOf("Average", StringComparison.OrdinalIgnoreCase) < 0;
        }

        static double? Val(float? v) { return v.HasValue && !float.IsNaN(v.Value) && !float.IsInfinity(v.Value) ? (double?)Math.Round(v.Value, 3) : null; }

        float? Average()
        {
            double sum = 0; int n = 0;
            foreach (var s in _coreClocks) if (s.Value.HasValue && s.Value.Value > 0) { sum += s.Value.Value; n++; }
            return n > 0 ? (float?)(sum / n) : null;
        }

        float? Fastest()
        {
            float? m = null;
            foreach (var s in _coreClocks) if (s.Value.HasValue && s.Value.Value > 0 && (!m.HasValue || s.Value.Value > m.Value)) m = s.Value;
            return m;
        }

        // Sets which sensors Read returns; only their hardware is updated from now on.
        public void Select(IList<SensorInfo> columns)
        {
            var hw = new List<IHardware>();
            _updateCpu = false;
            foreach (var c in columns)
            {
                if (c.Id.StartsWith(SensorInfo.DerivedPrefix, StringComparison.OrdinalIgnoreCase)) { _updateCpu = true; continue; }
                ISensor s;
                if (_byId.TryGetValue(c.Id, out s) && !hw.Contains(s.Hardware)) hw.Add(s.Hardware);
            }
            if (_updateCpu && _cpu != null && !hw.Contains(_cpu)) hw.Add(_cpu);
            _toUpdate = hw;
            _failed = new bool[hw.Count];
            var sensors = new ISensor[columns.Count];
            var ids = new string[columns.Count];
            var places = new int[columns.Count];
            for (int i = 0; i < columns.Count; i++)
            {
                ids[i] = columns[i].Id;
                ISensor s;
                if (_byId.TryGetValue(ids[i], out s)) sensors[i] = s;
                places[i] = hw.IndexOf(s != null ? s.Hardware : _cpu);
            }
            _selHw = places;
            _selSensors = sensors;
            _selIds = ids;
            _selected = columns;
        }

        public void Read(IList<SensorInfo> columns, float[] into)
        {
            for (int h = 0; h < _toUpdate.Count; h++)
                try { _toUpdate[h].Update(); _failed[h] = false; } catch { _failed[h] = true; }
            bool cached = ReferenceEquals(columns, _selected) && _selIds.Length == columns.Count;
            for (int i = 0; i < columns.Count && i < into.Length; i++)
            {
                string id = cached ? _selIds[i] : columns[i].Id;
                float? v = null;
                ISensor s;
                if (cached && _selHw[i] >= 0 && _failed[_selHw[i]]) v = null;
                else if (cached && _selSensors[i] != null) v = _selSensors[i].Value;
                else if (id == ClockAvgId) v = Average();
                else if (id == ClockMaxId) v = Fastest();
                else if (!cached && _byId.TryGetValue(id, out s)) v = s.Value;
                into[i] = v.HasValue ? v.Value : float.NaN;
            }
        }

        // Fresh values for the catalog (every sensor, not only the recorded ones).
        public List<SensorInfo> Snapshot()
        {
            UpdateAll();
            return Enumerate();
        }

        public bool HasCpuTemperature()
        {
            return All.Any(s => s.HardwareType == "Cpu" && s.Type == "Temperature" && s.Value.HasValue);
        }

        public void Dispose()
        {
            try { _pc.Close(); } catch { }
        }
    }
}
