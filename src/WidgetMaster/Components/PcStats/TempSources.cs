using System.IO;
using System.IO.MemoryMappedFiles;
using System.Management;
using System.Text;
using System.Text.Json;

namespace WidgetMaster.Components.PcStats;

public record TempReading(double Celsius, string Source);

/// <summary>
/// CPU/GPU temperatures from whatever is available, best first:
///  1. Widget Master's own sensor helper (LibreHardwareMonitor + PawnIO, runs elevated)
///  2. LibreHardwareMonitor / OpenHardwareMonitor apps (WMI)
///  3. HWiNFO (shared memory)
/// </summary>
public static class TempSources
{
    // ---------------- 1. our helper ----------------

    public static string HelperDataFile =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WidgetMaster", "sensors.json");

    public record HelperData(DateTime TimeUtc, double? CpuTemp, string? CpuSensor, double? GpuTemp, bool DriverOk);

    public static HelperData? ReadHelper()
    {
        try
        {
            var f = new FileInfo(HelperDataFile);
            if (!f.Exists || DateTime.UtcNow - f.LastWriteTimeUtc > TimeSpan.FromSeconds(15)) return null;
            using var fs = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonSerializer.Deserialize<HelperData>(fs);
        }
        catch { return null; }
    }

    // ---------------- 2. LHM / OHM WMI ----------------

    static DateTime _wmiNextProbe = DateTime.MinValue;
    static string? _wmiNamespace;

    public static (TempReading? cpu, TempReading? gpu) ReadMonitorApps()
    {
        if (_wmiNamespace == null)
        {
            if (DateTime.UtcNow < _wmiNextProbe) return (null, null);
            _wmiNextProbe = DateTime.UtcNow.AddSeconds(30);
            foreach (var ns in new[] { @"root\LibreHardwareMonitor", @"root\OpenHardwareMonitor" })
            {
                try
                {
                    using var s = new ManagementObjectSearcher(ns, "SELECT Name FROM Sensor WHERE SensorType='Temperature'");
                    if (s.Get().Count > 0) { _wmiNamespace = ns; break; }
                }
                catch { }
            }
            if (_wmiNamespace == null) return (null, null);
        }

        try
        {
            var cpu = new List<(string name, double v)>();
            var gpu = new List<(string name, double v)>();
            using var s = new ManagementObjectSearcher(_wmiNamespace, "SELECT Name, Value, Identifier FROM Sensor WHERE SensorType='Temperature'");
            foreach (ManagementObject o in s.Get())
            {
                var id = o["Identifier"]?.ToString() ?? "";
                var name = o["Name"]?.ToString() ?? "";
                if (o["Value"] is not float f || f <= 0) continue;
                if (id.Contains("cpu/", StringComparison.OrdinalIgnoreCase)) cpu.Add((name, f));
                else if (id.Contains("/gpu", StringComparison.OrdinalIgnoreCase)) gpu.Add((name, f));
            }
            string label = _wmiNamespace.EndsWith("LibreHardwareMonitor") ? "LibreHardwareMonitor" : "OpenHardwareMonitor";
            return (Pick(cpu, CpuPreferred) is double c ? new(c, label) : null,
                    Pick(gpu, GpuPreferred) is double g ? new(g, label) : null);
        }
        catch
        {
            _wmiNamespace = null;   // app closed: probe again later
            return (null, null);
        }
    }

    // ---------------- 3. HWiNFO shared memory ----------------

    static DateTime _hwinfoNextProbe = DateTime.MinValue;

    public static (TempReading? cpu, TempReading? gpu) ReadHwinfo()
    {
        if (DateTime.UtcNow < _hwinfoNextProbe) return (null, null);
        try
        {
            using var mmf = MemoryMappedFile.OpenExisting("Global\\HWiNFO_SENS_SM2", MemoryMappedFileRights.Read);
            using var a = mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            uint offReading = a.ReadUInt32(32), sizeReading = a.ReadUInt32(36), numReading = a.ReadUInt32(40);
            var cpu = new List<(string, double)>();
            var gpu = new List<(string, double)>();
            var buf = new byte[128];
            for (uint i = 0; i < numReading && i < 4096; i++)
            {
                long p = offReading + (long)i * sizeReading;
                if (a.ReadUInt32(p) != 1) continue;               // 1 = temperature
                a.ReadArray(p + 12, buf, 0, 128);                 // szLabelOrig
                var label = Encoding.UTF8.GetString(buf).Split('\0')[0];
                double v = a.ReadDouble(p + 12 + 128 + 128 + 16);
                if (v <= 0) continue;
                if (label.StartsWith("CPU", StringComparison.OrdinalIgnoreCase) || label.StartsWith("Core", StringComparison.OrdinalIgnoreCase))
                    cpu.Add((label, v));
                else if (label.StartsWith("GPU", StringComparison.OrdinalIgnoreCase))
                    gpu.Add((label, v));
            }
            return (Pick(cpu, CpuPreferred) is double c ? new(c, "HWiNFO") : null,
                    Pick(gpu, GpuPreferred) is double g ? new(g, "HWiNFO") : null);
        }
        catch
        {
            _hwinfoNextProbe = DateTime.UtcNow.AddSeconds(30);   // not running / shared memory off
            return (null, null);
        }
    }

    // ---------------- helpers ----------------

    public static readonly string[] CpuPreferred =
    {
        "Core (Tctl/Tdie)", "CPU (Tctl/Tdie)", "CPU Package", "Package", "Tctl/Tdie", "Tctl", "Tdie",
        "Core Max", "CPU Die (average)", "Core Average", "CPU",
    };

    public static readonly string[] GpuPreferred =
    {
        "GPU Core", "GPU Temperature", "GPU Edge", "GPU",
    };

    public static double? Pick(List<(string name, double v)> sensors, string[] preferred)
    {
        if (sensors.Count == 0) return null;
        foreach (var p in preferred)
        {
            var hit = sensors.FirstOrDefault(s => s.name.Equals(p, StringComparison.OrdinalIgnoreCase));
            if (hit.name != null) return hit.v;
        }
        foreach (var p in preferred)
        {
            var hit = sensors.FirstOrDefault(s => s.name.Contains(p, StringComparison.OrdinalIgnoreCase));
            if (hit.name != null) return hit.v;
        }
        return sensors.Max(s => s.v);
    }
}
