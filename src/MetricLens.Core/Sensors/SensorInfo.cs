using System;
using System.Collections.Generic;
using MetricLens.Data;

namespace MetricLens
{
    // One sensor the collector can read. Id is LibreHardwareMonitor's identifier ("/amdcpu/0/temperature/2"),
    // which stays the same from boot to boot, or /derived/... for values MetricLens computes.
    public sealed class SensorInfo
    {
        public const string DerivedPrefix = "/derived/";

        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Hardware { get; set; } = "";
        public string HardwareType { get; set; } = "";
        public string Type { get; set; } = "";
        public string Unit { get; set; } = "";
        // The last reading, for the sensor list in the viewer (NaN is written as null).
        public double? Value { get; set; }

        public SeriesInfo ToSeries()
        {
            return new SeriesInfo { Id = Id, Name = Name, Hardware = Hardware, Type = Type, Unit = Unit };
        }
    }

    // Every sensor the collector found, written to %ProgramData%\MetricLens\sensors.json so the viewer can list them
    // (the viewer never opens the hardware itself).
    public sealed class SensorCatalog
    {
        public DateTime Updated { get; set; }
        public List<SensorInfo> Sensors { get; set; } = new List<SensorInfo>();

        public static SensorCatalog Load() { return Json.Read<SensorCatalog>(Paths.Catalog); }
    }
}
