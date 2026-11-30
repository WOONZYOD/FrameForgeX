using System.Diagnostics;
using System.Text.Json;
using FrameForge.Core;

namespace FrameForge.ProcessManager;

public interface IProcessControl
{
    /// <summary>Проверяет, что под этим PID по-прежнему тот же процесс (защита от повторного использования PID).</summary>
    bool IsSameProcess(int pid, DateTime? startTime);
    bool RequestClose(int pid);
    bool Kill(int pid);
    bool WaitForExit(int pid, TimeSpan timeout);
    bool IsRunning(int pid);
}

public sealed class SystemProcessControl : IProcessControl
{
    public bool IsSameProcess(int pid, DateTime? startTime)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            // Без времени старта нельзя надёжно отличить исходный PID от нового процесса,
            // которому Windows могла повторно выдать тот же PID. В таком случае не закрываем.
            if (startTime is null) return false;
            return p.StartTime.ToUniversalTime().Ticks == startTime.Value.ToUniversalTime().Ticks;
        }
        catch { return false; }
    }

    public bool RequestClose(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.CloseMainWindow(); } catch { return false; }
    }

    public bool Kill(int pid)
    {
        try { using var p = Process.GetProcessById(pid); p.Kill(false); return true; } catch { return false; }
    }

    public bool WaitForExit(int pid, TimeSpan timeout)
    {
        try { using var p = Process.GetProcessById(pid); return p.WaitForExit((int)Math.Max(0, timeout.TotalMilliseconds)); }
        catch { return true; } // процесса уже нет
    }

    public bool IsRunning(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; } catch { return false; }
    }
}

public sealed record ClosedApp(string Name, string ExePath, DateTimeOffset ClosedUtc);

public sealed record CloseOptions(bool Force, TimeSpan Grace);

public sealed record GroupCloseResult(string GroupName, int Closed, int StillRunning, int Skipped, string? Note);

public sealed record CloseReport(IReadOnlyList<GroupCloseResult> Groups, IReadOnlyList<ClosedApp> ClosedApps);

/// <summary>
/// Закрывает пользовательские приложения. Сначала вежливо (CloseMainWindow), принудительное завершение — только по явной опции.
/// Для каждого процесса политика KillPolicy перепроверяется непосредственно перед закрытием.
/// </summary>
public sealed class ProcessCloser
{
    private readonly IProcessControl _control;
    private readonly IFfLog _log;
    private readonly IClock _clock;
    private readonly int _ownPid;

    public ProcessCloser(IProcessControl control, IFfLog log, IClock? clock = null, int? ownPid = null)
    {
        _control = control; _log = log; _clock = clock ?? SystemClock.Instance; _ownPid = ownPid ?? Environment.ProcessId;
    }

    public Task<CloseReport> CloseAsync(IEnumerable<AppGroup> groups, CloseOptions options, UserConfirmation confirmation, CancellationToken ct = default)
    {
        var list = groups.ToList();
        return Task.Run(() => CloseCore(list, options, confirmation, ct), ct);
    }

    private CloseReport CloseCore(List<AppGroup> groups, CloseOptions options, UserConfirmation confirmation, CancellationToken ct)
    {
        var results = new List<GroupCloseResult>();
        var closedApps = new List<ClosedApp>();
        if (!confirmation.Confirmed)
        {
            results.AddRange(groups.Select(g => new GroupCloseResult(g.DisplayName, 0, 0, g.Processes.Count, "Не подтверждено пользователем.")));
            return new(results, closedApps);
        }

        foreach (var g in groups)
        {
            ct.ThrowIfCancellationRequested();
            var targets = new List<ProcessInfo>();
            int skipped = 0;
            foreach (var p in g.Processes)
            {
                var d = KillPolicy.Evaluate(p, _ownPid);
                if (d.Safety == CloseSafety.Protected || !_control.IsSameProcess(p.Pid, p.StartTime)) { skipped++; continue; }
                targets.Add(p);
            }

            foreach (var t in targets) _control.RequestClose(t.Pid);

            var deadline = _clock.UtcNow + options.Grace;
            foreach (var t in targets)
            {
                var left = deadline - _clock.UtcNow;
                if (left > TimeSpan.Zero) _control.WaitForExit(t.Pid, left);
            }

            var alive = targets.Where(t => _control.IsRunning(t.Pid) && _control.IsSameProcess(t.Pid, t.StartTime)).ToList();
            if (options.Force && alive.Count > 0)
            {
                foreach (var t in alive) _control.Kill(t.Pid);
                foreach (var t in alive) _control.WaitForExit(t.Pid, TimeSpan.FromSeconds(2));
                alive = alive.Where(t => _control.IsRunning(t.Pid) && _control.IsSameProcess(t.Pid, t.StartTime)).ToList();
            }

            int closed = targets.Count - alive.Count;
            string? note = alive.Count > 0 && !options.Force
                ? "Часть процессов не закрылась мягко (приложение может сворачиваться в трей). Можно повторить с принудительным завершением."
                : null;
            results.Add(new(g.DisplayName, closed, alive.Count, skipped, note));
            if (closed > 0 && !string.IsNullOrEmpty(g.ExePath))
                closedApps.Add(new ClosedApp(g.DisplayName, g.ExePath!, _clock.UtcNow));

            _log.Action(new(_clock.UtcNow, "ProcessManager", $"Закрытие «{g.DisplayName}»", $"{g.Processes.Count} процессов", $"закрыто {closed}, осталось {alive.Count}, пропущено {skipped}",
                alive.Count == 0 ? "OK" : "частично", null, "Повторный запуск из списка закрытых приложений"));
        }
        return new(results, closedApps);
    }
}

public sealed class ClosedAppsStore
{
    private readonly string _file;
    public ClosedAppsStore(string sessionsDir) { Directory.CreateDirectory(sessionsDir); _file = Path.Combine(sessionsDir, "closed-apps.json"); }

    public void Save(IEnumerable<ClosedApp> apps)
    {
        var merged = Load().Concat(apps).GroupBy(a => a.ExePath, StringComparer.OrdinalIgnoreCase).Select(g => g.Last()).ToList();
        File.WriteAllText(_file, JsonSerializer.Serialize(merged, new JsonSerializerOptions { WriteIndented = true }));
    }

    public IReadOnlyList<ClosedApp> Load()
    {
        try { return File.Exists(_file) ? JsonSerializer.Deserialize<List<ClosedApp>>(File.ReadAllText(_file)) ?? new() : new(); }
        catch { return new List<ClosedApp>(); }
    }

    public void Clear() { try { if (File.Exists(_file)) File.Delete(_file); } catch { } }
}

public interface IProcessLauncher { bool Launch(string exePath); }

public sealed class ShellProcessLauncher : IProcessLauncher
{
    public bool Launch(string exePath)
    {
        try { Process.Start(new ProcessStartInfo(exePath) { UseShellExecute = true })?.Dispose(); return true; } catch { return false; }
    }
}

public static class Relauncher
{
    public static IReadOnlyList<(ClosedApp App, OperationResult Result)> Relaunch(IEnumerable<ClosedApp> apps, IProcessLauncher launcher, IFfLog log)
    {
        var list = new List<(ClosedApp, OperationResult)>();
        foreach (var a in apps)
        {
            OperationResult r;
            if (a.ExePath.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase))
                r = OperationResult.Fail("Приложение из Microsoft Store: запустите его вручную.");
            else if (!File.Exists(a.ExePath))
                r = OperationResult.Fail("Файл не найден: " + a.ExePath);
            else
                r = launcher.Launch(a.ExePath) ? OperationResult.Ok("Запущено.") : OperationResult.Fail("Не удалось запустить.");
            log.Info("ProcessManager", $"Повторный запуск «{a.Name}»: {r.Message}");
            list.Add((a, r));
        }
        return list;
    }
}

public static class StartupInventory
{
    private static readonly (RegHive Hive, string Key, StartupSource Source)[] RunKeys =
    {
        (RegHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run", StartupSource.RunHkcu),
        (RegHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", StartupSource.RunHklm),
        (RegHive.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", StartupSource.RunHklm32),
    };

    public static IReadOnlyList<StartupEntry> Enumerate(IRegistryStore reg, string? userStartupFolder, string? commonStartupFolder)
    {
        var list = new List<StartupEntry>();
        foreach (var (hive, key, source) in RunKeys)
        {
            IReadOnlyList<string> names;
            try { names = reg.GetValueNames(hive, key); } catch { continue; }
            var (aHive, aKey, _) = StartupApprovedKeys.For(source);
            foreach (var n in names)
            {
                if (n.Length == 0) continue;
                var v = reg.GetValue(hive, key, n);
                if (v is null || v.Kind is not (RegKind.String or RegKind.ExpandString)) continue;
                RegValue? approved = null;
                try { approved = reg.GetValue(aHive, aKey, n); } catch { }
                list.Add(new StartupEntry(n, v.Text, source, StartupApprovedKeys.IsEnabled(approved), $"{RegistryPaths.HiveName(hive)}\\{key}"));
            }
        }

        void Folder(string? dir, StartupSource source)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            var (aHive, aKey, _) = StartupApprovedKeys.For(source);
            foreach (var f in Directory.GetFiles(dir))
            {
                var name = Path.GetFileName(f);
                if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                RegValue? approved = null;
                try { approved = reg.GetValue(aHive, aKey, name); } catch { }
                list.Add(new StartupEntry(name, f, source, StartupApprovedKeys.IsEnabled(approved), dir));
            }
        }
        Folder(userStartupFolder, StartupSource.FolderUser);
        Folder(commonStartupFolder, StartupSource.FolderCommon);
        return list;
    }
}
