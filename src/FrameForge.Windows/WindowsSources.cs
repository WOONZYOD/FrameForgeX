using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using FrameForge.Core;
using FrameForge.HardwareMonitoring;
using FrameForge.ProcessManager;

namespace FrameForge.Windows;

// ---------------- Метрики ----------------

public sealed class CpuMetricSource : IMetricSource
{
    private int _physicalCores;
    private int _baseMhz;
    private PerformanceCounter? _total, _perf;
    private List<PerformanceCounter>? _logical;
    private bool _primed;

    public CpuMetricSource(int physicalCores = 0, int baseMhz = 0) { _physicalCores = physicalCores; _baseMhz = baseMhz; }

    /// <summary>Параметры CPU становятся известны после сканирования оборудования.</summary>
    public void Configure(int physicalCores, int baseMhz) { _physicalCores = physicalCores; _baseMhz = baseMhz; }
    public string Name => "CPU (счётчики Windows)";

    private void Init()
    {
        if (_total is not null) return;
        const string cat = "Processor Information";
        string counter = "% Processor Utility";
        var instances = new PerformanceCounterCategory(cat).GetInstanceNames();
        if (!new PerformanceCounterCategory(cat).CounterExists(counter)) counter = "% Processor Time";
        _total = new PerformanceCounter(cat, counter, "_Total", true);
        var logical = instances.Where(i => Regex.IsMatch(i, @"^\d+,\d+$"))
            .Select(i => { var p = i.Split(','); return (G: int.Parse(p[0]), I: int.Parse(p[1]), Name: i); })
            .OrderBy(x => x.G).ThenBy(x => x.I).Select(x => x.Name).ToList();
        _logical = logical.Select(i => new PerformanceCounter(cat, counter, i, true)).ToList();
        try { _perf = new PerformanceCounter(cat, "% Processor Performance", "_Total", true); } catch { }
    }

    public void Collect(MonitorSample s)
    {
        Init();
        var total = _total!.NextValue();
        var logical = _logical!.Select(c => (double)Math.Clamp(c.NextValue(), 0, 100)).ToArray();
        double? perf = _perf?.NextValue();
        if (!_primed) { _primed = true; return; } // первое чтение счётчиков всегда 0
        s.CpuTotalPct = Math.Clamp(total, 0, 100);
        s.CpuLogicalPct = logical;
        // Ядра: предполагается, что SMT-потоки идут парами (0/1, 2/3…) — так Windows нумерует потоки на Ryzen.
        if (_physicalCores > 0 && logical.Length == _physicalCores * 2)
            s.CpuCorePct = Enumerable.Range(0, _physicalCores).Select(i => (logical[2 * i] + logical[2 * i + 1]) / 2).ToArray();
        else s.CpuCorePct = logical;
        if (perf is double p && _baseMhz > 0) s.CpuMhz = p / 100.0 * _baseMhz; // оценка: % производительности × базовая частота
    }
}

public sealed class MemoryMetricSource : IMetricSource
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength; public uint dwMemoryLoad; public ulong ullTotalPhys; public ulong ullAvailPhys;
        public ulong ullTotalPageFile; public ulong ullAvailPageFile; public ulong ullTotalVirtual; public ulong ullAvailVirtual; public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PERFORMANCE_INFORMATION
    {
        public uint cb; public UIntPtr CommitTotal; public UIntPtr CommitLimit; public UIntPtr CommitPeak; public UIntPtr PhysicalTotal;
        public UIntPtr PhysicalAvailable; public UIntPtr SystemCache; public UIntPtr KernelTotal; public UIntPtr KernelPaged;
        public UIntPtr KernelNonpaged; public UIntPtr PageSize; public uint HandleCount; public uint ProcessCount; public uint ThreadCount;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
    [DllImport("psapi.dll", SetLastError = true)] private static extern bool GetPerformanceInfo(out PERFORMANCE_INFORMATION pi, uint size);

    public string Name => "Память (Windows API)";

    public void Collect(MonitorSample s)
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref m)) { s.RamTotalBytes = (long)m.ullTotalPhys; s.RamUsedBytes = (long)(m.ullTotalPhys - m.ullAvailPhys); }
        if (GetPerformanceInfo(out var pi, (uint)Marshal.SizeOf<PERFORMANCE_INFORMATION>()))
        {
            var page = (long)pi.PageSize;
            s.CommitUsedBytes = (long)pi.CommitTotal * page; s.CommitLimitBytes = (long)pi.CommitLimit * page;
        }
    }
}

public sealed class DiskNetMetricSource : IMetricSource
{
    private PerformanceCounter? _read, _write;
    private List<PerformanceCounter>? _rx, _tx;
    public string Name => "Диск и сеть (счётчики Windows)";

    private void Init()
    {
        if (_read is not null) return;
        _read = new PerformanceCounter("PhysicalDisk", "Disk Read Bytes/sec", "_Total", true);
        _write = new PerformanceCounter("PhysicalDisk", "Disk Write Bytes/sec", "_Total", true);
        var inst = new PerformanceCounterCategory("Network Interface").GetInstanceNames()
            .Where(i => !Regex.IsMatch(i, "isatap|teredo|loopback|pseudo", RegexOptions.IgnoreCase)).ToList();
        _rx = inst.Select(i => new PerformanceCounter("Network Interface", "Bytes Received/sec", i, true)).ToList();
        _tx = inst.Select(i => new PerformanceCounter("Network Interface", "Bytes Sent/sec", i, true)).ToList();
    }

    public void Collect(MonitorSample s)
    {
        Init();
        s.DiskReadBps = _read!.NextValue(); s.DiskWriteBps = _write!.NextValue();
        s.NetRxBps = _rx!.Sum(c => (double)c.NextValue()); s.NetTxBps = _tx!.Sum(c => (double)c.NextValue());
    }
}

/// <summary>Температура из ACPI-зоны. Это НЕ температура ядер CPU: Windows не даёт её без драйвера оборудования. Опрос — не чаще раза в 5 с.</summary>
public sealed class AcpiThermalSource : IMetricSource
{
    private DateTime _last = DateTime.MinValue; private double? _cached;
    public string Name => "ACPI-зона (WMI)";

    public void Collect(MonitorSample s)
    {
        if ((DateTime.UtcNow - _last).TotalSeconds >= 5)
        {
            _last = DateTime.UtcNow; _cached = null;
            using var q = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
            foreach (var o in q.Get())
            {
                var t = Convert.ToDouble(o["CurrentTemperature"], CultureInfo.InvariantCulture) / 10.0 - 273.15;
                if (t is > 0 and < 120) { _cached = t; break; }
            }
        }
        if (_cached is double c) { s.CpuTempC = c; s.CpuTempSource = "ACPI-зона материнской платы (не температура ядер CPU)"; }
    }
}

/// <summary>Загрузка GPU по процессам из счётчиков «GPU Engine». Опрашивается по запросу, а не постоянно.</summary>
public static class GpuEngineReader
{
    public static IReadOnlyDictionary<int, double> ReadPerProcess()
    {
        var result = new Dictionary<int, double>();
        try
        {
            var cat = new PerformanceCounterCategory("GPU Engine");
            var names = cat.GetInstanceNames().Where(n => n.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase)).ToList();
            var counters = names.Select(n => new PerformanceCounter("GPU Engine", "Utilization Percentage", n, true)).ToList();
            foreach (var c in counters) c.NextValue();
            Thread.Sleep(500);
            for (int i = 0; i < counters.Count; i++)
            {
                var m = Regex.Match(names[i], @"pid_(\d+)_");
                if (!m.Success) continue;
                var pid = int.Parse(m.Groups[1].Value);
                result[pid] = result.GetValueOrDefault(pid) + counters[i].NextValue();
                counters[i].Dispose();
            }
        }
        catch { }
        return result.ToDictionary(k => k.Key, k => Math.Min(100, k.Value));
    }
}

// ---------------- Процессы, соединения, подпись ----------------

public static class WindowsProcessHelpers
{
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool QueryFullProcessImageName(IntPtr h, uint flags, StringBuilder sb, ref int size);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32 pe);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32 pe);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32
    {
        public uint dwSize; public uint cntUsage; public uint th32ProcessID; public IntPtr th32DefaultHeapID; public uint th32ModuleID;
        public uint cntThreads; public uint th32ParentProcessID; public int pcPriClassBase; public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    public static string? ImagePath(int pid)
    {
        var h = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (h == IntPtr.Zero) return null;
        try { var sb = new StringBuilder(1024); int size = sb.Capacity; return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null; }
        finally { CloseHandle(h); }
    }

    public static IReadOnlyDictionary<int, int> ParentMap()
    {
        var map = new Dictionary<int, int>();
        var snap = CreateToolhelp32Snapshot(0x2, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return map;
        try
        {
            var pe = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
            if (Process32FirstW(snap, ref pe))
                do { map[(int)pe.th32ProcessID] = (int)pe.th32ParentProcessID; } while (Process32NextW(snap, ref pe));
        }
        finally { CloseHandle(snap); }
        return map;
    }

    public static IProcessSource CreateSource() => new DotNetProcessSource(ImagePath, ParentMap);
}

public sealed class WindowsConnectionSource : IConnectionSource
{
    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr pTcpTable, ref int pdwSize, bool bOrder, int ulAf, int tableClass, uint reserved);

    [StructLayout(LayoutKind.Sequential)]
    private struct MIB_TCPROW_OWNER_PID { public uint state; public uint localAddr; public uint localPort; public uint remoteAddr; public uint remotePort; public uint owningPid; }

    private static readonly string[] States = { "?", "Closed", "Listen", "SynSent", "SynRcvd", "Established", "FinWait1", "FinWait2", "CloseWait", "Closing", "LastAck", "TimeWait", "DeleteTcb" };
    private static int Port(uint p) => (int)(((p & 0xFF) << 8) | ((p >> 8) & 0xFF));

    public IReadOnlyList<TcpConnectionInfo> GetTcpConnections()
    {
        var list = new List<TcpConnectionInfo>();
        int size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, true, 2, 5, 0);
        for (int attempt = 0; attempt < 5; attempt++)
        {
            var buf = Marshal.AllocHGlobal(size);
            try
            {
                var rc = GetExtendedTcpTable(buf, ref size, true, 2, 5, 0);
                if (rc == 122) continue; // буфер мал, size обновлён
                if (rc != 0) return list;
                int n = Marshal.ReadInt32(buf);
                var rowSize = Marshal.SizeOf<MIB_TCPROW_OWNER_PID>();
                for (int i = 0; i < n; i++)
                {
                    var row = Marshal.PtrToStructure<MIB_TCPROW_OWNER_PID>(buf + 4 + i * rowSize);
                    list.Add(new TcpConnectionInfo(new IPAddress(BitConverter.GetBytes(row.localAddr)).ToString(), Port(row.localPort),
                        new IPAddress(BitConverter.GetBytes(row.remoteAddr)).ToString(), Port(row.remotePort),
                        row.state < States.Length ? States[row.state] : row.state.ToString(), (int)row.owningPid));
                }
                return list;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        return list;
    }
}

/// <summary>Проверка Authenticode (WinVerifyTrust, без сетевых запросов отзыва). Файлы Windows подписаны каталогами и могут отображаться как «без встроенной подписи».</summary>
public sealed class AuthenticodeVerifier : ISignatureVerifier
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO { public uint cbStruct; [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath; public IntPtr hFile; public IntPtr pgKnownSubject; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct; public IntPtr pPolicyCallbackData; public IntPtr pSIPClientData; public uint dwUIChoice; public uint fdwRevocationChecks;
        public uint dwUnionChoice; public IntPtr pFile; public uint dwStateAction; public IntPtr hWVTStateData; public IntPtr pwszURLReference;
        public uint dwProvFlags; public uint dwUIContext; public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    private static extern uint WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WINTRUST_DATA data);

    private static Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    public SignatureInfo Verify(string path)
    {
        if (!File.Exists(path)) return SignatureInfo.Unknown;
        var fi = new WINTRUST_FILE_INFO { cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(), pcwszFilePath = path };
        var pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
        try
        {
            Marshal.StructureToPtr(fi, pFile, false);
            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(), dwUIChoice = 2, fdwRevocationChecks = 0, dwUnionChoice = 1,
                pFile = pFile, dwStateAction = 1, dwProvFlags = 0x1000
            };
            var rc = WinVerifyTrust(IntPtr.Zero, ref GenericVerifyV2, ref data);
            data.dwStateAction = 2;
            WinVerifyTrust(IntPtr.Zero, ref GenericVerifyV2, ref data);

            var state = rc == 0 ? SignatureState.Signed : rc == 0x800B0100 ? SignatureState.Unsigned : SignatureState.Invalid;
            string? publisher = null;
            if (state != SignatureState.Unsigned)
            {
                try
                {
#pragma warning disable SYSLIB0057
                    using var c = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
                    publisher = c.GetNameInfo(X509NameType.SimpleName, false);
                }
                catch { }
            }
            return new SignatureInfo(state, publisher);
        }
        catch { return SignatureInfo.Unknown; }
        finally { Marshal.DestroyStructure<WINTRUST_FILE_INFO>(pFile); Marshal.FreeHGlobal(pFile); }
    }
}

// ---------------- Задания и драйверы ----------------

public sealed class SchtasksSource : IScheduledTaskSource
{
    private static List<string> Csv(string line)
    {
        var r = new List<string>(); var sb = new StringBuilder(); bool q = false;
        foreach (var ch in line)
        {
            if (ch == '"') q = !q; else if (ch == ',' && !q) { r.Add(sb.ToString()); sb.Clear(); } else sb.Append(ch);
        }
        r.Add(sb.ToString()); return r;
    }

    public IReadOnlyList<ScheduledTaskInfo> GetTasks()
    {
        var (code, output) = Exec.Run("schtasks", "/query /fo csv /v /nh", 60000);
        var map = new Dictionary<string, ScheduledTaskInfo>(StringComparer.OrdinalIgnoreCase);
        if (code != 0) return map.Values.ToList();
        foreach (var line in output.Split('\n'))
        {
            var f = Csv(line.TrimEnd('\r'));
            if (f.Count < 9) continue;
            var name = f[1];
            if (name.StartsWith(@"\Microsoft\Windows", StringComparison.OrdinalIgnoreCase)) continue; // служебные задания Windows не показываются
            map.TryAdd(name, new ScheduledTaskInfo(name, f[3], f[2], f[7], f[8]));
        }
        return map.Values.OrderBy(t => t.Name).ToList();
    }
}

public sealed class WmiDriverSource : IDriverSource
{
    public IReadOnlyList<DriverInfo> GetDrivers()
    {
        var list = new List<DriverInfo>();
        using var s = new ManagementObjectSearcher("SELECT DeviceName, DeviceClass, DriverVersion, DriverDate, DriverProviderName, IsSigned FROM Win32_PnPSignedDriver WHERE DeviceName IS NOT NULL");
        foreach (var o in s.Get())
        {
            DateTime? d = null;
            try { var ds = o["DriverDate"]?.ToString(); if (!string.IsNullOrEmpty(ds)) d = ManagementDateTimeConverter.ToDateTime(ds); } catch { }
            list.Add(new DriverInfo(o["DeviceName"]?.ToString() ?? "", o["DeviceClass"]?.ToString(), o["DriverVersion"]?.ToString(), d, o["DriverProviderName"]?.ToString(), o["IsSigned"] as bool?));
            if (list.Count >= 2000) break;
        }
        return list;
    }
}
