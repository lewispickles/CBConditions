using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security;
using System.Text.Json;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;

namespace WidgetMaster.Components.PcStats;

/// <summary>
/// Optional elevated helper that reads CPU temperature, which on most desktops is only reachable through a
/// kernel driver. Uses LibreHardwareMonitor with the signed PawnIO driver, runs from Program Files (admin-only
/// writable) via a logon scheduled task, and writes readings to %LOCALAPPDATA%\WidgetMaster\sensors.json.
/// </summary>
public static class SensorHelper
{
    public const string TaskName = "WidgetMaster Sensors";
    public const string HelperExeName = "WidgetMasterSensors.exe";

    public static string HelperDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WidgetMaster");

    public static string HelperExe => Path.Combine(HelperDir, HelperExeName);

    public static bool IsInstalled => File.Exists(HelperExe);

    public static bool PawnIoInstalled
    {
        get
        {
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO");
                return k != null;
            }
            catch { return false; }
        }
    }

    // ------------------------------------------------------------------ from the (non-elevated) widget

    public enum SetupResult { Ok, Cancelled, NoDriver, Failed }

    /// <summary>Asks for admin once, then installs PawnIO (if needed) + the helper. Runs off the UI thread.</summary>
    public static Task<SetupResult> EnableAsync() => Task.Run(() =>
    {
        var user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
        var dataDir = Path.GetDirectoryName(TempSources.HelperDataFile)!;
        int code = RunElevated($"--install-sensors \"{user}\" \"{dataDir}\"");
        return code switch
        {
            0 => SetupResult.Ok,
            -1 => SetupResult.Cancelled,
            2 => SetupResult.NoDriver,
            _ => SetupResult.Failed,
        };
    });

    public static Task<bool> DisableAsync() => Task.Run(() => RunElevated("--uninstall-sensors") == 0);

    static int RunElevated(string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, args)
            {
                UseShellExecute = true,
                Verb = "runas",
            });
            if (p == null) return 1;
            p.WaitForExit();
            return p.ExitCode;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return -1;   // user said no to the UAC prompt
        }
        catch { return 1; }
    }

    // ------------------------------------------------------------------ elevated: install / uninstall

    /// <returns>0 ok, 2 PawnIO missing, 1 error.</returns>
    public static int Install(string user, string dataDir)
    {
        try
        {
            if (!PawnIoInstalled)
            {
                InstallPawnIo();
                if (!PawnIoInstalled) return 2;
            }

            StopHelper();
            Directory.CreateDirectory(HelperDir);
            File.Copy(Environment.ProcessPath!, HelperExe, overwrite: true);

            var xml = TaskXml(user, HelperExe, $"--sensors \"{dataDir}\"");
            var xmlPath = Path.Combine(Path.GetTempPath(), "WidgetMasterSensorsTask.xml");
            File.WriteAllText(xmlPath, xml, System.Text.Encoding.Unicode);
            int rc = Run("schtasks.exe", $"/Create /TN \"{TaskName}\" /XML \"{xmlPath}\" /F");
            File.Delete(xmlPath);
            if (rc != 0) return 1;
            Run("schtasks.exe", $"/Run /TN \"{TaskName}\"");
            return 0;
        }
        catch { return 1; }
    }

    public static int Uninstall()
    {
        try
        {
            Run("schtasks.exe", $"/Delete /TN \"{TaskName}\" /F");
            StopHelper();
            Thread.Sleep(500);
            if (Directory.Exists(HelperDir)) Directory.Delete(HelperDir, recursive: true);
            try { File.Delete(TempSources.HelperDataFile); } catch { }
            return 0;
        }
        catch { return 1; }
    }

    static void StopHelper()
    {
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(HelperExeName)))
        {
            try { p.Kill(); p.WaitForExit(3000); } catch { }
        }
    }

    static int Run(string exe, string args)
    {
        using var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true })!;
        p.WaitForExit();
        return p.ExitCode;
    }

    /// <summary>
    /// Dev/diagnostic aid (no admin needed): checks the PawnIO download + signature, and what LibreHardwareMonitor
    /// can see from this process. "WidgetMaster.exe --selftest-sensors report.txt"
    /// </summary>
    public static void SelfTest(string reportPath)
    {
        var sb = new System.Text.StringBuilder();
        void Log(string s) => sb.AppendLine(s);
        Log($"PawnIO installed: {PawnIoInstalled}");
        Log($"Helper installed: {IsInstalled}");
        try
        {
            var path = DownloadPawnIo(out var url);
            Log($"Downloaded: {url} ({new FileInfo(path).Length:N0} bytes)");
            Log($"Signature trusted (WinVerifyTrust): {Authenticode.IsTrusted(path)}");
            var bogus = Path.Combine(Path.GetDirectoryName(path)!, "bogus.exe");
            var bytes = File.ReadAllBytes(path);
            bytes[bytes.Length / 2] ^= 0xFF;   // tamper one byte
            File.WriteAllBytes(bogus, bytes);
            Log($"Tampered copy trusted (should be False): {Authenticode.IsTrusted(bogus)}");
            try { Directory.Delete(Path.GetDirectoryName(path)!, true); } catch { }
        }
        catch (Exception ex) { Log("Download/verify failed: " + ex.Message); }

        try
        {
            var computer = new Computer { IsCpuEnabled = true, IsGpuEnabled = true };
            computer.Open();
            foreach (var hw in computer.Hardware)
            {
                hw.Update();
                var temps = hw.Sensors.Where(s => s.SensorType == SensorType.Temperature)
                    .Select(s => $"{s.Name}={(s.Value is float v ? v.ToString("0.0") : "null")}");
                Log($"LHM {hw.HardwareType} '{hw.Name}': {string.Join(", ", temps)}");
            }
            computer.Close();
        }
        catch (Exception ex) { Log("LHM failed: " + ex.Message); }

        Log("Task XML sample:\n" + TaskXml(@"PC\user", HelperExe, "--sensors \"C:\\x\""));
        File.WriteAllText(reportPath, sb.ToString());
    }

    static string DownloadPawnIo(out string url)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("WidgetMaster");
        var json = http.GetStringAsync("https://api.github.com/repos/namazso/PawnIO.Setup/releases/latest").Result;
        using var doc = JsonDocument.Parse(json);
        string? found = null;
        foreach (var a in doc.RootElement.GetProperty("assets").EnumerateArray())
        {
            if (a.GetProperty("name").GetString()?.Equals("PawnIO_setup.exe", StringComparison.OrdinalIgnoreCase) == true)
                found = a.GetProperty("browser_download_url").GetString();
        }
        url = found ?? throw new InvalidOperationException("PawnIO_setup.exe not found in the latest release");
        var dir = Path.Combine(Path.GetTempPath(), "WidgetMaster-pawnio-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "PawnIO_setup.exe");
        File.WriteAllBytes(path, http.GetByteArrayAsync(url).Result);
        return path;
    }

    /// <summary>Downloads the official PawnIO installer from GitHub, checks its signature, runs it (user clicks Install).</summary>
    static void InstallPawnIo()
    {
        var path = DownloadPawnIo(out _);
        if (!Authenticode.IsTrusted(path)) throw new SecurityException("PawnIO installer signature is not valid");
        // Silent install: the only click is the Windows admin prompt (like HWiNFO's).
        using var p = Process.Start(new ProcessStartInfo(path, "-install -silent") { UseShellExecute = false, CreateNoWindow = true })!;
        p.WaitForExit();
        for (int i = 0; i < 30 && !PawnIoInstalled; i++) Thread.Sleep(500);   // service registration can lag slightly
        try { Directory.Delete(Path.GetDirectoryName(path)!, true); } catch { }
    }

    static string TaskXml(string user, string exe, string args)
    {
        static string E(string s) => SecurityElement.Escape(s) ?? "";
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>Reads CPU temperature for Widget Master</Description></RegistrationInfo>
              <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{E(user)}</UserId></LogonTrigger></Triggers>
              <Principals>
                <Principal id="Author"><UserId>{E(user)}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Priority>7</Priority>
              </Settings>
              <Actions Context="Author"><Exec><Command>{E(exe)}</Command><Arguments>{E(args)}</Arguments></Exec></Actions>
            </Task>
            """;
    }

    // ------------------------------------------------------------------ elevated: the helper loop

    public static void RunHelper(string dataDir)
    {
        using var mutex = new Mutex(true, "WidgetMasterSensorsMutex", out bool isNew);
        if (!isNew) return;

        Directory.CreateDirectory(dataDir);
        var file = Path.Combine(dataDir, "sensors.json");
        var tmp = file + ".tmp";

        var computer = new Computer { IsCpuEnabled = true, IsGpuEnabled = true };
        try { computer.Open(); } catch { }

        while (true)
        {
            // Only work while the widget is running.
            if (Process.GetProcessesByName("WidgetMaster").Length == 0)
            {
                Thread.Sleep(5000);
                continue;
            }

            var cpu = new List<(string, double)>();
            var gpu = new List<(string, double)>();
            try
            {
                foreach (var hw in computer.Hardware)
                {
                    bool isCpu = hw.HardwareType == HardwareType.Cpu;
                    bool isGpu = hw.HardwareType is HardwareType.GpuAmd or HardwareType.GpuNvidia or HardwareType.GpuIntel;
                    if (!isCpu && !isGpu) continue;
                    hw.Update();
                    foreach (var s in hw.Sensors)
                    {
                        if (s.SensorType != SensorType.Temperature || s.Value is not float v || v <= 0) continue;
                        (isCpu ? cpu : gpu).Add((s.Name, v));
                    }
                }
            }
            catch { }

            var data = new TempSources.HelperData(
                DateTime.UtcNow,
                TempSources.Pick(cpu, TempSources.CpuPreferred),
                cpu.Count > 0 ? "LibreHardwareMonitor" : null,
                TempSources.Pick(gpu, TempSources.GpuPreferred),
                PawnIoInstalled);

            try
            {
                File.WriteAllText(tmp, JsonSerializer.Serialize(data));
                File.Move(tmp, file, overwrite: true);
            }
            catch { }

            Thread.Sleep(1000);
        }
    }
}

/// <summary>WinVerifyTrust: is the file's Authenticode signature valid and trusted?</summary>
static class Authenticode
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData, pSIPClientData;
        public uint dwUIChoice, fdwRevocationChecks, dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags, dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid action, ref WINTRUST_DATA data);

    static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    public static bool IsTrusted(string path)
    {
        var fi = new WINTRUST_FILE_INFO { cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(), pcwszFilePath = path };
        var pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
        try
        {
            Marshal.StructureToPtr(fi, pFile, false);
            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = 2,            // WTD_UI_NONE
                fdwRevocationChecks = 0,   // WTD_REVOKE_NONE
                dwUnionChoice = 1,         // WTD_CHOICE_FILE
                pFile = pFile,
                dwStateAction = 0,
                dwProvFlags = 0x10,        // WTD_REVOCATION_CHECK_NONE
            };
            return WinVerifyTrust(new IntPtr(-1), GenericVerifyV2, ref data) == 0;
        }
        finally
        {
            Marshal.DestroyStructure<WINTRUST_FILE_INFO>(pFile);
            Marshal.FreeHGlobal(pFile);
        }
    }
}
