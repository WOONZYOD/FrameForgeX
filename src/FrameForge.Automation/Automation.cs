using System.Text.Json;
using FrameForge.Core;
using FrameForge.HardwareMonitoring;
using FrameForge.ProcessManager;
using FrameForge.Tweaks;

namespace FrameForge.Automation;

/// <summary>Межпроцессная защита от повторного запуска сценария (эксклюзивная блокировка файла).</summary>
public sealed class SingleRunGuard
{
    private readonly string _lockFile;
    private FileStream? _held;
    private readonly object _gate = new();
    public SingleRunGuard(string lockFile) { _lockFile = lockFile; Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(lockFile))!); }

    public bool TryEnter()
    {
        lock (_gate)
        {
            if (_held is not null) return false;
            try { _held = new FileStream(_lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); return true; }
            catch (IOException) { return false; }
        }
    }

    public void Exit() { lock (_gate) { _held?.Dispose(); _held = null; } }
    public bool IsHeld { get { lock (_gate) return _held is not null; } }
}

/// <summary>Определяет запуск и завершение игры. Опрос редкий (по умолчанию раз в 3 с).</summary>
public sealed class GameWatcher : IDisposable
{
    private readonly Func<bool> _isRunning;
    private readonly IFfLog _log;
    private CancellationTokenSource? _cts;
    private bool _last;

    public GameWatcher(Func<bool> isRunning, IFfLog log) { _isRunning = isRunning; _log = log; }
    public event Action? GameStarted;
    public event Action? GameExited;
    public bool IsGameRunning => _last;

    /// <summary>Один шаг опроса (используется таймером и тестами).</summary>
    public void Tick()
    {
        bool now;
        try { now = _isRunning(); } catch { return; }
        if (now == _last) return;
        _last = now;
        _log.Info("Automation", now ? "Обнаружен запуск игры" : "Игра закрыта");
        try { (now ? GameStarted : GameExited)?.Invoke(); } catch (Exception ex) { _log.Error("Automation", "Ошибка обработчика события игры", ex); }
    }

    public void Start(TimeSpan? interval = null)
    {
        if (_cts is not null) return;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        var iv = interval ?? TimeSpan.FromSeconds(3);
        Task.Run(async () =>
        {
            using var t = new PeriodicTimer(iv);
            try { while (await t.WaitForNextTickAsync(ct).ConfigureAwait(false)) Tick(); } catch (OperationCanceledException) { }
        }, ct);
    }

    public void Stop() { _cts?.Cancel(); _cts?.Dispose(); _cts = null; }
    public void Dispose() => Stop();
}

public sealed record ApprovedPlan(DateTimeOffset ApprovedUtc, string[] TweakIds, string[] AppGroupIds, bool AutoApply);

/// <summary>Хранит заранее одобренный пользователем план. Без него автоматика только предлагает, но ничего не меняет.</summary>
public sealed class ApprovedPlanStore
{
    private readonly string _file;
    public ApprovedPlanStore(string sessionsDir) { Directory.CreateDirectory(sessionsDir); _file = Path.Combine(sessionsDir, "approved-plan.json"); }
    public void Save(ApprovedPlan p) => File.WriteAllText(_file, JsonSerializer.Serialize(p, new JsonSerializerOptions { WriteIndented = true }));
    public ApprovedPlan? Load() { try { return File.Exists(_file) ? JsonSerializer.Deserialize<ApprovedPlan>(File.ReadAllText(_file)) : null; } catch { return null; } }
    public void Clear() { try { if (File.Exists(_file)) File.Delete(_file); } catch { } }
}

public sealed record GamingPlan(IReadOnlyList<TweakDefinition> Tweaks, IReadOnlyList<AppGroup> AppsToClose, bool RelaunchAppsAfter, bool RestoreTweaksAfter, bool ForceClose);

public sealed record GamingSession(string SessionId, DateTimeOffset StartedUtc, string? TweakRunId, IReadOnlyList<ClosedApp> ClosedApps,
    IReadOnlyList<string> Log, long? RamUsedBeforeBytes, bool MonitoringStartedByUs, bool RebootRequired);

public sealed class GamingModeOrchestrator
{
    private readonly TweakEngine _tweaks;
    private readonly ProcessCloser _closer;
    private readonly ClosedAppsStore _closedStore;
    private readonly MonitoringService _monitoring;
    private readonly IProcessLauncher _launcher;
    private readonly SingleRunGuard _guard;
    private readonly IFfLog _log;
    private readonly IClock _clock;

    public GamingModeOrchestrator(TweakEngine tweaks, ProcessCloser closer, ClosedAppsStore closedStore, MonitoringService monitoring,
        IProcessLauncher launcher, SingleRunGuard guard, IFfLog log, IClock? clock = null)
    {
        _tweaks = tweaks; _closer = closer; _closedStore = closedStore; _monitoring = monitoring; _launcher = launcher; _guard = guard; _log = log;
        _clock = clock ?? SystemClock.Instance;
    }

    public bool IsActive => _guard.IsHeld;

    /// <summary>Текст для окна подтверждения: что именно будет изменено/закрыто.</summary>
    public IReadOnlyList<string> Describe(GamingPlan plan)
    {
        var l = new List<string>();
        l.Add($"Настроек Windows к применению: {plan.Tweaks.Count}");
        foreach (var t in plan.Tweaks) l.Add($"  • {t.Title} [{(t.Rights == RequiredRights.Administrator ? "нужны права администратора" : "без прав администратора")}{(t.RequiresReboot ? ", нужна перезагрузка" : "")}]");
        l.Add($"Приложений к закрытию: {plan.AppsToClose.Count}{(plan.ForceClose ? " (принудительно, если не закроются сами)" : " (мягкое закрытие)")}");
        foreach (var a in plan.AppsToClose) l.Add($"  • {a.DisplayName}: {a.WhatHappensOnClose}");
        l.Add(plan.RestoreTweaksAfter ? "После игры настройки будут возвращены." : "После игры настройки НЕ будут возвращены автоматически (откат вручную в Центре восстановления).");
        l.Add(plan.RelaunchAppsAfter ? "После игры закрытые приложения будут запущены снова." : "Закрытые приложения не будут запущены автоматически.");
        l.Add("Перезагрузка автоматически выполняться не будет.");
        return l;
    }

    public async Task<OperationResult<GamingSession>> StartAsync(GamingPlan plan, UserConfirmation confirmation, bool createRestorePoint,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (!confirmation.Confirmed) return OperationResult<GamingSession>.Fail("Не подтверждено пользователем.");
        if (!_guard.TryEnter()) return OperationResult<GamingSession>.Fail("Игровой режим уже выполняется (в этом или другом экземпляре FrameForge).");

        var steps = new List<string>();
        try
        {
            progress?.Report("Замер состояния до игры…");
            var before = _monitoring.CollectOnce();
            steps.Add("Снят замер до игры.");

            string? runId = null; bool reboot = false;
            if (plan.Tweaks.Count > 0)
            {
                var res = await _tweaks.ApplyManyAsync(plan.Tweaks, confirmation, createRestorePoint, progress, ct).ConfigureAwait(false);
                runId = res.RunId; reboot = res.RebootRequired;
                foreach (var (id, r) in res.Items) steps.Add($"{(r.Success ? "OK" : "ОШИБКА")}: {id} — {r.Message}");
            }

            var closed = new List<ClosedApp>();
            if (plan.AppsToClose.Count > 0)
            {
                progress?.Report("Закрытие выбранных приложений…");
                var rep = await _closer.CloseAsync(plan.AppsToClose, new CloseOptions(plan.ForceClose, TimeSpan.FromSeconds(6)), confirmation, ct).ConfigureAwait(false);
                closed.AddRange(rep.ClosedApps);
                foreach (var g in rep.Groups) steps.Add($"Закрытие «{g.GroupName}»: закрыто {g.Closed}, осталось {g.StillRunning}, пропущено {g.Skipped}" + (g.Note is null ? "" : " — " + g.Note));
                if (closed.Count > 0) _closedStore.Save(closed);
            }

            bool startedMon = false;
            if (!_monitoring.IsRunning) { _monitoring.Start(TimeSpan.FromSeconds(1)); startedMon = true; steps.Add("Мониторинг запущен."); }

            var session = new GamingSession(Guid.NewGuid().ToString("N"), _clock.UtcNow, runId, closed, steps, before.RamUsedBytes, startedMon, reboot);
            _log.Action(new(_clock.UtcNow, "GamingMode", "Старт игрового режима", null, string.Join(" | ", steps), "OK", null, "Завершение игрового режима / Центр восстановления"));
            return OperationResult<GamingSession>.Ok(session, "Игровой режим активен.");
        }
        catch (OperationCanceledException)
        {
            _guard.Exit();
            return OperationResult<GamingSession>.Fail("Отменено. Уже внесённые изменения можно откатить в Центре восстановления.");
        }
        catch (Exception ex)
        {
            _guard.Exit();
            _log.Error("GamingMode", "Ошибка старта игрового режима", ex);
            return OperationResult<GamingSession>.Fail("Ошибка: " + ex.Message, ex);
        }
    }

    public async Task<OperationResult<ReportDocument>> EndAsync(GamingSession session, GamingPlan plan, UserConfirmation confirmation, CancellationToken ct = default)
    {
        var lines = new List<ReportSection>();
        try
        {
            var slice = _monitoring.History.Where(s => s.Time >= session.StartedUtc).ToList();
            var after = _monitoring.CollectOnce();
            if (session.MonitoringStartedByUs) _monitoring.Stop();

            var restore = new List<string>();
            if (plan.RestoreTweaksAfter && session.TweakRunId is not null)
            {
                var r = await _tweaks.RollbackRunAsync(session.TweakRunId, confirmation, ct).ConfigureAwait(false);
                restore.Add("Откат настроек: " + r.Message);
            }
            else restore.Add("Откат настроек не выполнялся.");

            if (plan.RelaunchAppsAfter && session.ClosedApps.Count > 0)
                foreach (var (app, res) in Relauncher.Relaunch(session.ClosedApps, _launcher, _log)) restore.Add($"Запуск «{app.Name}»: {res.Message}");

            var summary = SessionSummary.From(slice);
            var mem = new List<string>
            {
                $"ОЗУ до игры: {(session.RamUsedBeforeBytes is long b ? StatsMath.Bytes(b) : "не измерено")}",
                $"ОЗУ после игры: {(after.RamUsedBytes is long a ? StatsMath.Bytes(a) : "не измерено")}",
            };
            lines.Add(new ReportSection("Действия при старте", session.Log));
            lines.Add(new ReportSection("Мониторинг сессии", summary.ToLines().ToList()));
            lines.Add(new ReportSection("Память до и после", mem));
            lines.Add(new ReportSection("Восстановление", restore));
            lines.Add(new ReportSection("Примечание", new[] { "Отчёт описывает измеренную нагрузку. FPS здесь не измеряется: используйте раздел «FPS Benchmark»." }));

            var doc = new ReportDocument("FRAMEFORGE X ULTIMATE — отчёт игровой сессии", _clock.UtcNow, "1.0.0", lines);
            _log.Action(new(_clock.UtcNow, "GamingMode", "Завершение игрового режима", null, string.Join(" | ", restore), "OK"));
            return OperationResult<ReportDocument>.Ok(doc, "Игровой режим завершён.");
        }
        catch (Exception ex)
        {
            _log.Error("GamingMode", "Ошибка завершения игрового режима", ex);
            return OperationResult<ReportDocument>.Fail("Ошибка завершения: " + ex.Message, ex);
        }
        finally { _guard.Exit(); }
    }
}
