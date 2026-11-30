using System.Diagnostics;
using FrameForge.Core;

namespace FrameForge.ProcessManager;

public sealed record RawProcess(int Pid, string Name, string? Path, DateTime? StartTime, TimeSpan CpuTime,
    long WorkingSetBytes, long PrivateBytes, bool HasMainWindow, string? WindowTitle, int? ParentPid, int ThreadCount);

public interface IProcessSource { IReadOnlyList<RawProcess> Enumerate(); }

public sealed class ProcessInfo
{
    public int Pid { get; init; }
    public string Name { get; init; } = "";
    public string? Path { get; init; }
    public int? ParentPid { get; init; }
    public DateTime? StartTime { get; init; }
    public double CpuPercent { get; set; }
    public long WorkingSetBytes { get; init; }
    public long PrivateBytes { get; init; }
    public bool HasWindow { get; init; }
    public string? WindowTitle { get; init; }
    public int ThreadCount { get; init; }
    public ProcessCategory Category { get; set; }
    public KnownApp? Known { get; set; }
    public SignatureInfo Signature { get; set; } = SignatureInfo.Unknown;
    public List<int> ChildPids { get; } = new();
}

/// <summary>Источник процессов на базе System.Diagnostics. Путь можно получить быстрее через pathResolver.</summary>
public sealed class DotNetProcessSource : IProcessSource
{
    private readonly Func<int, string?>? _pathResolver;
    private readonly Func<IReadOnlyDictionary<int, int>>? _parentResolver;

    public DotNetProcessSource(Func<int, string?>? pathResolver = null, Func<IReadOnlyDictionary<int, int>>? parentResolver = null)
    {
        _pathResolver = pathResolver; _parentResolver = parentResolver;
    }

    public IReadOnlyList<RawProcess> Enumerate()
    {
        var result = new List<RawProcess>();
        IReadOnlyDictionary<int, int>? parents = null;
        try { parents = _parentResolver?.Invoke(); } catch { }

        foreach (var p in Process.GetProcesses())
        {
            try
            {
                string? path = null;
                try { path = _pathResolver is not null ? _pathResolver(p.Id) : p.MainModule?.FileName; } catch { }
                DateTime? start = null; try { start = p.StartTime; } catch { }
                TimeSpan cpu = TimeSpan.Zero; try { cpu = p.TotalProcessorTime; } catch { }
                bool win = false; string? title = null;
                try { win = p.MainWindowHandle != IntPtr.Zero; if (win) title = p.MainWindowTitle; } catch { }
                int threads = 0; try { threads = p.Threads.Count; } catch { }
                int? parent = parents is not null && parents.TryGetValue(p.Id, out var pp) ? pp : null;
                result.Add(new RawProcess(p.Id, p.ProcessName, path, start, cpu, p.WorkingSet64, p.PrivateMemorySize64, win, title, parent, threads));
            }
            catch { /* процесс завершился во время перечисления */ }
            finally { p.Dispose(); }
        }
        return result;
    }
}

public static class ProcessClassifier
{
    private static readonly HashSet<string> SystemNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "idle", "system idle process", "registry", "smss", "csrss", "wininit", "services", "lsass", "lsm", "winlogon", "svchost",
        "dwm", "fontdrvhost", "explorer", "sihost", "taskhostw", "ctfmon", "runtimebroker", "searchhost", "searchindexer", "searchapp",
        "startmenuexperiencehost", "shellexperiencehost", "textinputhost", "dllhost", "conhost", "audiodg", "spoolsv", "wudfhost",
        "applicationframehost", "lockapp", "backgroundtaskhost", "wmiprvse", "msdtc", "taskmgr", "systemsettings", "useroobebroker",
        "smartscreen", "memory compression", "secure system", "vmmem", "dashost", "wlanext", "unsecapp", "wmiapsrv", "crossdeviceservice"
    };

    private static readonly string[] SecurityPrefixes =
    {
        "msmpeng", "nissrv", "securityhealth", "mpdefendercoreservice", "sgrmbroker", "mpcmdrun", "avp", "avgui", "avgsvc", "avast", "mbam",
        "ekrn", "egui", "bdagent", "vsserv", "mcshield", "norton", "nis", "kaspersky", "drweb", "spideragent", "360"
    };

    private static readonly string[] DriverPrefixes =
    {
        "nvcontainer", "nvdisplay", "nvidia", "nvbackend", "nvtray", "radeonsoftware", "amdrssrcext", "amdrsserv", "amdow", "cncmd",
        "atieclxx", "atiesrxx", "rtkaud", "realtek", "igfx", "intelcphecisvc", "dptf", "audiodg"
    };

    public static (ProcessCategory Category, KnownApp? Known) Classify(string processName, string? path, bool hasWindow, string? windowsDir = null)
    {
        var known = KnownApps.Match(processName, path);
        if (known is not null) return (known.Category, known);

        var n = KnownApps.Normalize(processName);
        windowsDir ??= Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        if (SystemNames.Contains(n)) return (ProcessCategory.WindowsSystem, null);
        if (!string.IsNullOrEmpty(windowsDir) && path is not null && path.StartsWith(windowsDir, StringComparison.OrdinalIgnoreCase))
            return (ProcessCategory.WindowsSystem, null);
        if (SecurityPrefixes.Any(p => n.StartsWith(p, StringComparison.Ordinal))) return (ProcessCategory.Security, null);
        if (DriverPrefixes.Any(p => n.StartsWith(p, StringComparison.Ordinal))) return (ProcessCategory.Driver, null);

        if (path is null) return (ProcessCategory.Unknown, null);
        bool userArea = path.Contains(@"\Program Files", StringComparison.OrdinalIgnoreCase)
                        || path.Contains(@"\AppData\", StringComparison.OrdinalIgnoreCase);
        if (userArea) return (hasWindow ? ProcessCategory.UserApplication : ProcessCategory.BackgroundApplication, null);
        return (ProcessCategory.Unknown, null);
    }
}

public sealed record CloseDecision(CloseSafety Safety, string Reason);

public static class KillPolicy
{
    public static CloseDecision Evaluate(ProcessInfo p, int ownPid)
    {
        if (p.Pid == ownPid || p.Name.StartsWith("FrameForge", StringComparison.OrdinalIgnoreCase))
            return new(CloseSafety.Protected, "Это процесс FrameForge.");
        switch (p.Category)
        {
            case ProcessCategory.WindowsSystem: return new(CloseSafety.Protected, "Системный процесс Windows.");
            case ProcessCategory.Driver: return new(CloseSafety.Protected, "Компонент драйвера или оборудования.");
            case ProcessCategory.Security: return new(CloseSafety.Protected, "Компонент защиты (антивирус/античит).");
        }
        if (p.Known is not null)
            return new(p.Known.DefaultSafety, p.Known.OnClose);
        if (p.Category == ProcessCategory.UserApplication)
            return new(CloseSafety.SafeWithWarning, "Программа не из справочника FrameForge. Несохранённые данные могут быть потеряны.");
        return new(CloseSafety.Protected, "Назначение процесса достоверно не определено: доступен только анализ, завершение не предлагается.");
    }
}

public sealed class AppGroup
{
    public string Id { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public ProcessCategory Category { get; init; }
    public string? ExePath { get; init; }
    public List<ProcessInfo> Processes { get; } = new();
    public long TotalWorkingSetBytes => Processes.Sum(p => p.WorkingSetBytes);
    public double TotalCpuPercent => Processes.Sum(p => p.CpuPercent);
    public bool HasWindow => Processes.Any(p => p.HasWindow);
    public bool IsAutostart { get; set; }
    public int ConnectionCount { get; set; }
    public CloseSafety Safety { get; set; }
    public string WhatHappensOnClose { get; set; } = "";
    public bool IsClosable => Safety != CloseSafety.Protected;
}

public static class AppGrouper
{
    public static IReadOnlyList<AppGroup> Group(IEnumerable<ProcessInfo> processes, IReadOnlyList<StartupEntry> startup, int ownPid)
    {
        var groups = new Dictionary<string, AppGroup>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in processes)
        {
            var key = p.Known is not null ? "known:" + p.Known.Id : $"{p.Category}:{p.Path ?? p.Name}";
            if (!groups.TryGetValue(key, out var g))
            {
                g = new AppGroup
                {
                    Id = key,
                    DisplayName = p.Known?.DisplayName ?? p.Name,
                    Category = p.Category,
                    ExePath = p.Path
                };
                groups[key] = g;
            }
            g.Processes.Add(p);
        }

        foreach (var g in groups.Values)
        {
            CloseDecision? strictest = null;
            foreach (var p in g.Processes)
            {
                var d = KillPolicy.Evaluate(p, ownPid);
                if (strictest is null || d.Safety > strictest.Safety) strictest = d;
            }
            g.Safety = strictest?.Safety ?? CloseSafety.Protected;
            g.WhatHappensOnClose = strictest?.Reason ?? "";
            var exePath = g.ExePath ?? g.Processes.Select(p => p.Path).FirstOrDefault(x => x is not null);
            var exeName = exePath is null ? null : System.IO.Path.GetFileName(exePath);
            g.IsAutostart = exeName is not null && startup.Any(s => s.Enabled && s.Command.Contains(exeName, StringComparison.OrdinalIgnoreCase));
        }
        return groups.Values.OrderByDescending(g => g.TotalWorkingSetBytes).ToList();
    }
}

public sealed class ProcessSnapshotService
{
    private readonly IProcessSource _source;
    private readonly IClock _clock;
    private readonly ISignatureVerifier? _signatures;
    private readonly int _logicalCores;
    private Dictionary<(int, long), (TimeSpan Cpu, DateTimeOffset At)> _prev = new();
    private readonly Dictionary<string, SignatureInfo> _sigCache = new(StringComparer.OrdinalIgnoreCase);

    public ProcessSnapshotService(IProcessSource source, IClock? clock = null, ISignatureVerifier? signatures = null, int? logicalCores = null)
    {
        _source = source; _clock = clock ?? SystemClock.Instance; _signatures = signatures;
        _logicalCores = Math.Max(1, logicalCores ?? Environment.ProcessorCount);
    }

    /// <summary>Снимок процессов. Загрузка CPU считается по разнице с предыдущим снимком (первый снимок даёт 0%).</summary>
    public IReadOnlyList<ProcessInfo> Capture()
    {
        var now = _clock.UtcNow;
        var raws = _source.Enumerate();
        var next = new Dictionary<(int, long), (TimeSpan, DateTimeOffset)>();
        var list = new List<ProcessInfo>(raws.Count);

        foreach (var r in raws)
        {
            var key = (r.Pid, r.StartTime?.Ticks ?? 0);
            double cpu = 0;
            if (_prev.TryGetValue(key, out var old))
            {
                var wall = (now - old.At).TotalSeconds;
                if (wall > 0.05) cpu = Math.Clamp((r.CpuTime - old.Cpu).TotalSeconds / (wall * _logicalCores) * 100.0, 0, 100);
            }
            next[key] = (r.CpuTime, now);

            var (cat, known) = ProcessClassifier.Classify(r.Name, r.Path, r.HasMainWindow);
            list.Add(new ProcessInfo
            {
                Pid = r.Pid, Name = r.Name, Path = r.Path, ParentPid = r.ParentPid, StartTime = r.StartTime,
                CpuPercent = cpu, WorkingSetBytes = r.WorkingSetBytes, PrivateBytes = r.PrivateBytes,
                HasWindow = r.HasMainWindow, WindowTitle = r.WindowTitle, ThreadCount = r.ThreadCount,
                Category = cat, Known = known
            });
        }
        _prev = next;

        var byPid = list.ToDictionary(p => p.Pid);
        foreach (var p in list)
            if (p.ParentPid is int pp && byPid.TryGetValue(pp, out var parent) && parent.Pid != p.Pid) parent.ChildPids.Add(p.Pid);
        return list;
    }

    /// <summary>Подпись проверяется по запросу (операция медленная) и кэшируется по пути.</summary>
    public SignatureInfo GetSignature(string? path)
    {
        if (string.IsNullOrEmpty(path) || _signatures is null) return SignatureInfo.Unknown;
        if (_sigCache.TryGetValue(path, out var s)) return s;
        try { s = _signatures.Verify(path); } catch { s = SignatureInfo.Unknown; }
        _sigCache[path] = s;
        return s;
    }
}
