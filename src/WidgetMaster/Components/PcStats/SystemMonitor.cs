using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace WidgetMaster.Components.PcStats;

public record GpuInfo(string Name, long Luid, ulong DedicatedBytes);

/// <summary>
/// Driver-free system stats that work on any Windows 10/11 PC without admin rights:
/// CPU usage (PDH, same counter as Task Manager), GPU usage (PDH "GPU Engine", vendor-agnostic),
/// RAM (GlobalMemoryStatusEx), GPU temperature (D3DKMT adapter perf data, as shown by Task Manager),
/// and the ACPI thermal zone (only a rough CPU temperature on some PCs, mostly laptops).
/// </summary>
public sealed class SystemMonitor : IDisposable
{
    IntPtr _query;
    IntPtr _cpuCounter, _gpuCounter, _thermalCounter;
    bool _thermalHighPrecision;

    public string CpuName { get; } = ReadCpuName();
    public GpuInfo? Gpu { get; }

    public SystemMonitor()
    {
        Gpu = PickMainGpu();

        if (Pdh.PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0) { _query = IntPtr.Zero; return; }

        // "% Processor Utility" matches Task Manager on Windows 10+; older systems fall back.
        if (Pdh.PdhAddEnglishCounterW(_query, @"\Processor Information(_Total)\% Processor Utility", IntPtr.Zero, out _cpuCounter) != 0)
            Pdh.PdhAddEnglishCounterW(_query, @"\Processor(_Total)\% Processor Time", IntPtr.Zero, out _cpuCounter);

        Pdh.PdhAddEnglishCounterW(_query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out _gpuCounter);

        if (Pdh.PdhAddEnglishCounterW(_query, @"\Thermal Zone Information(*)\High Precision Temperature", IntPtr.Zero, out _thermalCounter) == 0)
            _thermalHighPrecision = true;
        else
            Pdh.PdhAddEnglishCounterW(_query, @"\Thermal Zone Information(*)\Temperature", IntPtr.Zero, out _thermalCounter);

        Pdh.PdhCollectQueryData(_query);   // rate counters need a first sample
    }

    public void Collect()
    {
        if (_query != IntPtr.Zero) Pdh.PdhCollectQueryData(_query);
    }

    public double? CpuUsage()
    {
        var v = Pdh.ReadArray(_cpuCounter);
        return v.Count > 0 ? Math.Clamp(v[0].Value, 0, 100) : null;
    }

    static readonly Regex EngineRx = new(@"luid_0x([0-9a-fA-F]+)_0x([0-9a-fA-F]+)_phys_(\d+)_eng_(\d+)", RegexOptions.Compiled);

    /// <summary>GPU usage like Task Manager: busiest engine (3D, compute, video…) of the main GPU.</summary>
    public double? GpuUsage()
    {
        if (_gpuCounter == IntPtr.Zero) return null;
        var items = Pdh.ReadArray(_gpuCounter);
        if (items.Count == 0) return Gpu != null ? 0 : null;

        var perEngine = new Dictionary<(long luid, string eng), double>();
        foreach (var (name, value) in items)
        {
            var m = EngineRx.Match(name);
            if (!m.Success) continue;
            long luid = (Convert.ToInt64(m.Groups[1].Value, 16) << 32) | Convert.ToInt64(m.Groups[2].Value, 16);
            var key = (luid, m.Groups[3].Value + "_" + m.Groups[4].Value);
            perEngine[key] = perEngine.GetValueOrDefault(key) + value;
        }
        if (perEngine.Count == 0) return 0;

        var relevant = Gpu != null ? perEngine.Where(kv => kv.Key.luid == Gpu.Luid).ToList() : perEngine.ToList();
        if (relevant.Count == 0) relevant = perEngine.ToList();
        return Math.Clamp(relevant.Max(kv => kv.Value), 0, 100);
    }

    /// <summary>ACPI thermal zone (°C). Only returned when the value looks like a real CPU reading.</summary>
    public double? AcpiTemp()
    {
        var items = Pdh.ReadArray(_thermalCounter);
        if (items.Count == 0) return null;
        double kelvin = items.Max(i => i.Value) / (_thermalHighPrecision ? 10.0 : 1.0);
        double c = kelvin - 273.15;
        // Many desktops expose a fake/static zone (e.g. 16.9 °C or 27.8 °C): ignore implausible values.
        return c is > 30 and < 110 ? c : null;
    }

    public (ulong used, ulong total)? Memory()
    {
        var ms = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref ms)) return null;
        return (ms.ullTotalPhys - ms.ullAvailPhys, ms.ullTotalPhys);
    }

    /// <summary>GPU temperature from the Windows graphics kernel (WDDM 2.4+), no admin or vendor SDK needed.</summary>
    public double? GpuTemp() => Gpu == null ? null : D3dkmt.Temperature(Gpu.Luid);

    public void Dispose()
    {
        if (_query != IntPtr.Zero) Pdh.PdhCloseQuery(_query);
        _query = IntPtr.Zero;
    }

    // ------------------------------------------------------------------ names

    static string ReadCpuName()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            return ShortenCpu(key?.GetValue("ProcessorNameString") as string ?? "CPU");
        }
        catch { return "CPU"; }
    }

    public static string ShortenCpu(string name)
    {
        var s = Regex.Replace(name, @"\((R|TM|tm|r)\)", "");
        s = Regex.Replace(s, @"\b\d+-Core\b|\bProcessor\b|\bCPU\b|with Radeon.*$|@.*$", "", RegexOptions.IgnoreCase);
        return Regex.Replace(s, @"\s+", " ").Trim();
    }

    public static string ShortenGpu(string name)
    {
        var s = Regex.Replace(name, @"\((R|TM|tm|r)\)", "");
        s = Regex.Replace(s, @"^(AMD|NVIDIA|Intel)\s+", "", RegexOptions.IgnoreCase);
        return Regex.Replace(s, @"\s+", " ").Trim();
    }

    /// <summary>The GPU with the most dedicated memory (the discrete card on hybrid systems).</summary>
    static GpuInfo? PickMainGpu()
    {
        try
        {
            var list = Dxgi.Adapters();
            var best = list.OrderByDescending(a => a.DedicatedBytes).FirstOrDefault();
            return best == null ? null : best with { Name = ShortenGpu(best.Name) };
        }
        catch { return null; }
    }

    // ------------------------------------------------------------------ interop

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
}

static class Pdh
{
    const uint PDH_FMT_DOUBLE = 0x00000200, PDH_FMT_NOCAP100 = 0x00008000;
    const uint PDH_MORE_DATA = 0x800007D2;

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    public static extern uint PdhOpenQueryW(string? source, IntPtr user, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    public static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);

    [DllImport("pdh.dll")]
    public static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, out uint count, IntPtr buffer);

    [DllImport("pdh.dll")]
    public static extern uint PdhCloseQuery(IntPtr query);

    /// <summary>All instances of a (possibly wildcard) counter. Each item is { name ptr, status, double } = 24 bytes on x64.</summary>
    public static List<(string Name, double Value)> ReadArray(IntPtr counter)
    {
        var result = new List<(string, double)>();
        if (counter == IntPtr.Zero) return result;
        uint size = 0;
        uint rc = PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out uint count, IntPtr.Zero);
        if (rc != PDH_MORE_DATA || size == 0) return result;
        var buf = Marshal.AllocHGlobal((int)size);
        try
        {
            rc = PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out count, buf);
            if (rc != 0) return result;
            int itemSize = IntPtr.Size + 8 + 8;
            for (int i = 0; i < count; i++)
            {
                var p = buf + i * itemSize;
                var name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(p)) ?? "";
                uint status = (uint)Marshal.ReadInt32(p + IntPtr.Size);
                if (status != 0 && status != 1) continue;   // PDH_CSTATUS_VALID_DATA / NEW_DATA
                double value = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(p + IntPtr.Size + 8));
                result.Add((name, value));
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return result;
    }
}

static class Dxgi
{
    [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDXGIFactory1
    {
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
        void EnumAdapters(); void MakeWindowAssociation(); void GetWindowAssociation(); void CreateSwapChain(); void CreateSoftwareAdapter();
        [PreserveSig] int EnumAdapters1(uint index, out IDXGIAdapter1 adapter);
    }

    [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDXGIAdapter1
    {
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
        void EnumOutputs(); void GetDesc(); void CheckInterfaceSupport();
        [PreserveSig] int GetDesc1(out DXGI_ADAPTER_DESC1 desc);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DXGI_ADAPTER_DESC1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }

    [DllImport("dxgi.dll")]
    static extern int CreateDXGIFactory1(ref Guid riid, out IDXGIFactory1 factory);

    public static List<GpuInfo> Adapters()
    {
        var list = new List<GpuInfo>();
        var iid = typeof(IDXGIFactory1).GUID;
        if (CreateDXGIFactory1(ref iid, out var factory) != 0) return list;
        try
        {
            for (uint i = 0; factory.EnumAdapters1(i, out var adapter) == 0; i++)
            {
                try
                {
                    if (adapter.GetDesc1(out var d) != 0) continue;
                    if ((d.Flags & 2) != 0) continue;          // software adapter (Microsoft Basic Render Driver)
                    if (d.VendorId == 0x1414) continue;        // Microsoft
                    long luid = ((long)d.LuidHigh << 32) | d.LuidLow;
                    list.Add(new GpuInfo(d.Description.Trim(), luid, d.DedicatedVideoMemory));
                }
                finally { Marshal.ReleaseComObject(adapter); }
            }
        }
        finally { Marshal.ReleaseComObject(factory); }
        return list;
    }
}

static class D3dkmt
{
    const int KMTQAITYPE_ADAPTERPERFDATA = 62;

    [StructLayout(LayoutKind.Sequential)]
    struct OPENADAPTERFROMLUID { public uint LuidLow; public int LuidHigh; public uint hAdapter; }

    [StructLayout(LayoutKind.Sequential)]
    struct CLOSEADAPTER { public uint hAdapter; }

    [StructLayout(LayoutKind.Sequential)]
    struct QUERYADAPTERINFO { public uint hAdapter; public int Type; public IntPtr pPrivateDriverData; public uint PrivateDriverDataSize; }

    [StructLayout(LayoutKind.Sequential)]
    struct ADAPTER_PERFDATA
    {
        public uint PhysicalAdapterIndex;
        public ulong MemoryFrequency, MaxMemoryFrequency, MaxMemoryFrequencyOC, MemoryBandwidth, PCIEBandwidth;
        public uint FanRPM, Power, Temperature;   // Temperature: deci-Celsius
        public byte PowerStateOverride;
    }

    [DllImport("gdi32.dll")] static extern int D3DKMTOpenAdapterFromLuid(ref OPENADAPTERFROMLUID p);
    [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(ref CLOSEADAPTER p);
    [DllImport("gdi32.dll")] static extern int D3DKMTQueryAdapterInfo(ref QUERYADAPTERINFO p);

    public static double? Temperature(long luid)
    {
        var open = new OPENADAPTERFROMLUID { LuidLow = (uint)(luid & 0xFFFFFFFF), LuidHigh = (int)(luid >> 32) };
        if (D3DKMTOpenAdapterFromLuid(ref open) != 0) return null;
        try
        {
            var perf = new ADAPTER_PERFDATA();
            int size = Marshal.SizeOf<ADAPTER_PERFDATA>();
            var buf = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(perf, buf, false);
                var q = new QUERYADAPTERINFO { hAdapter = open.hAdapter, Type = KMTQAITYPE_ADAPTERPERFDATA, pPrivateDriverData = buf, PrivateDriverDataSize = (uint)size };
                if (D3DKMTQueryAdapterInfo(ref q) != 0) return null;
                perf = Marshal.PtrToStructure<ADAPTER_PERFDATA>(buf);
                double c = perf.Temperature / 10.0;
                return c is > 5 and < 125 ? c : null;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        finally
        {
            var close = new CLOSEADAPTER { hAdapter = open.hAdapter };
            D3DKMTCloseAdapter(ref close);
        }
    }
}
