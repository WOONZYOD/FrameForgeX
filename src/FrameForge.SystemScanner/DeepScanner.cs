using System.Diagnostics;
using FrameForge.Cleanup;
using FrameForge.Core;
using FrameForge.ProcessManager;

namespace FrameForge.SystemScanner;

public sealed record ScanItem(string Name, string? Publisher, string? Version, string? Path, string? State, string? Note, long? SizeBytes, string? Category = null);

public sealed record ScanSection(string Id, string Title, IReadOnlyList<ScanItem> Items, string? Error, TimeSpan Duration);

public sealed record ScanProgress(int Step, int TotalSteps, string Message);

public sealed record ScanReport(DateTimeOffset StartedUtc, TimeSpan Duration, bool Cancelled, IReadOnlyList<ScanSection> Sections)
{
    public int ErrorCount => Sections.Count(s => s.Error is not null);

    public ReportDocument ToDocument(string appVersion)
    {
        var sections = new List<ReportSection>
        {
            new("Итог", new[]
            {
                $"Начало (UTC): {StartedUtc:yyyy-MM-dd HH:mm:ss}",
                $"Длительность: {Duration.TotalSeconds:0.0} с",
                Cancelled ? "Сканирование ОТМЕНЕНО пользователем: отчёт неполный." : "Сканирование завершено.",
                $"Разделов: {Sections.Count}, с ошибками: {ErrorCount}"
            })
        };
        foreach (var s in Sections)
        {
            var lines = new List<string>();
            if (s.Error is not null) lines.Add("ОШИБКА: " + s.Error);
            lines.AddRange(s.Items.Take(2000).Select(i =>
                string.Join(" | ", new[] { i.Name, i.Publisher, i.Version, i.State, i.SizeBytes is long b ? StatsMath.Bytes(b) : null, i.Path, i.Note }.Where(x => !string.IsNullOrEmpty(x)))));
            sections.Add(new($"{s.Title} ({s.Items.Count}, {s.Duration.TotalSeconds:0.0} с)", lines));
        }
        return new("FRAMEFORGE X ULTIMATE — отчёт сканирования системы", DateTimeOffset.UtcNow, appVersion, sections);
    }
}

public interface IScanProvider
{
    string Id { get; }
    string Title { get; }
    ScanSection Scan(CancellationToken ct);
}

/// <summary>Глубокое сканирование: каждый раздел изолирован — сбой одного не прерывает остальные.</summary>
public sealed class DeepScanner
{
    private readonly IReadOnlyList<IScanProvider> _providers;
    private readonly IFfLog _log;

    public DeepScanner(IEnumerable<IScanProvider> providers, IFfLog log) { _providers = providers.ToList(); _log = log; }

    public Task<ScanReport> RunAsync(IProgress<ScanProgress>? progress, CancellationToken ct) => Task.Run(() =>
    {
        var started = DateTimeOffset.UtcNow;
        var sw = Stopwatch.StartNew();
        var sections = new List<ScanSection>();
        bool cancelled = false;
        for (int i = 0; i < _providers.Count; i++)
        {
            if (ct.IsCancellationRequested) { cancelled = true; break; }
            var p = _providers[i];
            progress?.Report(new(i, _providers.Count, p.Title));
            var t = Stopwatch.StartNew();
            try { sections.Add(p.Scan(ct)); }
            catch (OperationCanceledException) { cancelled = true; break; }
            catch (Exception ex)
            {
                _log.Error("Scanner", $"Раздел «{p.Title}» завершился ошибкой", ex);
                sections.Add(new(p.Id, p.Title, Array.Empty<ScanItem>(), ex.Message, t.Elapsed));
            }
        }
        progress?.Report(new(_providers.Count, _providers.Count, cancelled ? "Отменено" : "Готово"));
        _log.Info("Scanner", $"Сканирование {(cancelled ? "отменено" : "завершено")} за {sw.Elapsed.TotalSeconds:0.0} с, разделов: {sections.Count}");
        return new ScanReport(started, sw.Elapsed, cancelled, sections);
    }, ct);
}

// ------------------------- Провайдеры -------------------------

public sealed class InstalledAppsProvider : IScanProvider
{
    private readonly IRegistryStore _reg;
    public InstalledAppsProvider(IRegistryStore reg) { _reg = reg; }
    public string Id => "apps"; public string Title => "Установленные приложения";

    public ScanSection Scan(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var items = new List<ScanItem>();
        var roots = new[]
        {
            (RegHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (RegHive.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
            (RegHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
        };
        foreach (var (hive, root) in roots)
        {
            IReadOnlyList<string> subs;
            try { subs = _reg.GetSubKeyNames(hive, root); } catch { continue; }
            foreach (var s in subs)
            {
                ct.ThrowIfCancellationRequested();
                string? Str(string n) { var v = _reg.GetValue(hive, root + "\\" + s, n); return v is { Kind: RegKind.String or RegKind.ExpandString } ? v.Text : null; }
                var name = Str("DisplayName");
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (_reg.GetValue(hive, root + "\\" + s, "SystemComponent") is { Kind: RegKind.DWord } sc && sc.AsDWord() == 1) continue;
                long? size = _reg.GetValue(hive, root + "\\" + s, "EstimatedSize") is { Kind: RegKind.DWord } es ? es.AsDWord() * 1024L : null;
                items.Add(new ScanItem(name!, Str("Publisher"), Str("DisplayVersion"), Str("InstallLocation"), null, null, size));
            }
        }
        var unique = items.GroupBy(i => (i.Name, i.Version)).Select(g => g.First()).OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
        return new(Id, Title, unique, null, sw.Elapsed);
    }
}

public sealed class ProcessesProvider : IScanProvider
{
    private readonly ProcessSnapshotService _svc;
    private readonly IConnectionSource? _conns;
    public ProcessesProvider(ProcessSnapshotService svc, IConnectionSource? conns = null) { _svc = svc; _conns = conns; }
    public string Id => "processes"; public string Title => "Запущенные процессы";

    public ScanSection Scan(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        _svc.Capture();
        Thread.Sleep(700); // второй снимок нужен для расчёта загрузки CPU
        var procs = _svc.Capture();
        var connCount = new Dictionary<int, int>();
        try { if (_conns is not null) foreach (var c in _conns.GetTcpConnections()) connCount[c.Pid] = connCount.GetValueOrDefault(c.Pid) + 1; } catch { }
        var items = procs.OrderByDescending(p => p.WorkingSetBytes).Select(p =>
        {
            ct.ThrowIfCancellationRequested();
            var d = KillPolicy.Evaluate(p, Environment.ProcessId);
            var note = $"CPU {p.CpuPercent:0.0}%; TCP-соединений: {connCount.GetValueOrDefault(p.Pid)}; закрытие: {(d.Safety == CloseSafety.Protected ? "не предлагается" : d.Safety == CloseSafety.Safe ? "безопасно" : "с предупреждением")}";
            return new ScanItem($"{p.Name} (PID {p.Pid})", null, null, p.Path, p.Category.ToString(), note, p.WorkingSetBytes, p.Category.ToString());
        }).ToList();
        return new(Id, Title, items, null, sw.Elapsed);
    }
}

public sealed class StartupProvider : IScanProvider
{
    private readonly IRegistryStore _reg;
    public StartupProvider(IRegistryStore reg) { _reg = reg; }
    public string Id => "startup"; public string Title => "Автозагрузка";

    public ScanSection Scan(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var entries = StartupInventory.Enumerate(_reg,
            Environment.GetFolderPath(Environment.SpecialFolder.Startup), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup));
        var items = entries.Select(e => new ScanItem(e.Name, null, null, e.Command, e.Enabled ? "Включено" : "Отключено", e.Location, null, e.Source.ToString())).ToList();
        return new(Id, Title, items, null, sw.Elapsed);
    }
}

public sealed class ServicesProvider : IScanProvider
{
    private readonly IServiceCatalog _svc;
    public ServicesProvider(IServiceCatalog svc) { _svc = svc; }
    public string Id => "services"; public string Title => "Службы Windows";

    public ScanSection Scan(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var items = _svc.GetServices().OrderBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase).Select(s =>
        {
            var g = ServiceKnowledge.Find(s.Name);
            return new ScanItem($"{s.DisplayName} ({s.Name})", null, null, s.ImagePath, $"{s.Status}; запуск: {s.StartType}",
                g is null ? null : $"{g.Purpose} Риск: {g.Risk}", null);
        }).ToList();
        return new(Id, Title, items, null, sw.Elapsed);
    }
}

public sealed class ScheduledTasksProvider : IScanProvider
{
    private readonly IScheduledTaskSource _src;
    public ScheduledTasksProvider(IScheduledTaskSource src) { _src = src; }
    public string Id => "tasks"; public string Title => "Запланированные задания";
    public ScanSection Scan(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var items = _src.GetTasks().Select(t => new ScanItem(t.Name, t.Author, null, t.Action, t.Status, t.NextRun is null ? null : "Следующий запуск: " + t.NextRun, null)).ToList();
        return new(Id, Title, items, null, sw.Elapsed);
    }
}

public sealed class DriversProvider : IScanProvider
{
    private readonly IDriverSource _src;
    public DriversProvider(IDriverSource src) { _src = src; }
    public string Id => "drivers"; public string Title => "Драйверы";
    public ScanSection Scan(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var items = _src.GetDrivers().OrderBy(d => d.DeviceClass).ThenBy(d => d.DeviceName)
            .Select(d => new ScanItem(d.DeviceName, d.Provider, d.Version, null, d.IsSigned is bool b ? (b ? "Подписан" : "Не подписан") : null,
                d.Date is { } dt ? "Дата драйвера: " + dt.ToString("dd.MM.yyyy") : null, null, d.DeviceClass)).ToList();
        return new(Id, Title, items, null, sw.Elapsed);
    }
}

public sealed class ConnectionsProvider : IScanProvider
{
    private readonly IConnectionSource _src;
    private readonly ProcessSnapshotService _procs;
    public ConnectionsProvider(IConnectionSource src, ProcessSnapshotService procs) { _src = src; _procs = procs; }
    public string Id => "connections"; public string Title => "Активные сетевые соединения";
    public ScanSection Scan(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var names = _procs.Capture().ToDictionary(p => p.Pid, p => p.Name);
        var items = _src.GetTcpConnections().Where(c => c.State != "Listen")
            .Select(c => new ScanItem($"{names.GetValueOrDefault(c.Pid, "?")} (PID {c.Pid})", null, null, $"{c.LocalAddress}:{c.LocalPort} → {c.RemoteAddress}:{c.RemotePort}", c.State, null, null)).ToList();
        return new(Id, Title, items, null, sw.Elapsed);
    }
}

public sealed class BackgroundAppsProvider : IScanProvider
{
    private readonly ProcessSnapshotService _procs;
    private readonly IRegistryStore _reg;
    public BackgroundAppsProvider(ProcessSnapshotService procs, IRegistryStore reg) { _procs = procs; _reg = reg; }
    public string Id => "background"; public string Title => "Приложения, работающие после закрытия окна";
    public ScanSection Scan(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var startup = StartupInventory.Enumerate(_reg, Environment.GetFolderPath(Environment.SpecialFolder.Startup), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup));
        var procs = _procs.Capture();
        var groups = AppGrouper.Group(procs.Where(p => p.Category is ProcessCategory.UserApplication or ProcessCategory.BackgroundApplication or ProcessCategory.Gaming), startup, Environment.ProcessId);
        var items = groups.Where(g => !g.HasWindow)
            .Select(g => new ScanItem(g.DisplayName, null, null, g.ExePath, "Нет открытого окна", $"процессов: {g.Processes.Count}; автозапуск: {(g.IsAutostart ? "да" : "нет")}", g.TotalWorkingSetBytes, g.Category.ToString())).ToList();
        return new(Id, Title, items, null, sw.Elapsed);
    }
}

public sealed class CleanupCandidatesProvider : IScanProvider
{
    private readonly CleanupEngine _engine;
    public CleanupCandidatesProvider(CleanupEngine engine) { _engine = engine; }
    public string Id => "cleanup"; public string Title => "Временные файлы и кэши (только анализ)";
    public ScanSection Scan(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var scan = _engine.Scan(ct);
        var items = scan.Categories.Select(c => new ScanItem(c.Category.Title, null, null, null, $"{c.Items.Count} файлов", c.Category.Consequences, c.TotalBytes, c.Category.Id)).ToList();
        return new(Id, Title, items, null, sw.Elapsed);
    }
}
