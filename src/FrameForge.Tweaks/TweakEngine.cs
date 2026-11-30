using System.Text;
using FrameForge.BackupRestore;
using FrameForge.Core;

namespace FrameForge.Tweaks;

/// <summary>
/// Применяет и откатывает изменения. Гарантии:
/// 1) без UserConfirmation.Confirmed ничего не меняется;
/// 2) исходное состояние записывается в историю ДО изменения;
/// 3) результат проверяется чтением обратно; при сбое уже внесённые изменения откатываются;
/// 4) каждое действие попадает в журнал.
/// </summary>
public sealed class TweakEngine
{
    private readonly IRegistryStore _reg;
    private readonly IPowerPlanService _power;
    private readonly IElevation _elevation;
    private readonly ChangeHistoryStore _history;
    private readonly IFfLog _log;
    private readonly IClock _clock;
    private readonly IRestorePointService? _restorePoints;
    private readonly string? _backupDir;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public TweakEngine(IRegistryStore reg, IPowerPlanService power, IElevation elevation, ChangeHistoryStore history,
        IFfLog log, IClock? clock = null, IRestorePointService? restorePoints = null, string? backupDir = null)
    {
        _reg = reg; _power = power; _elevation = elevation; _history = history; _log = log;
        _clock = clock ?? SystemClock.Instance; _restorePoints = restorePoints; _backupDir = backupDir;
    }

    public bool IsAdministrator => _elevation.IsAdministrator;

    // ---------- Оценка состояния (только чтение, права администратора не нужны) ----------

    public TweakEvaluation Evaluate(TweakDefinition d, HardwareSummary? hw = null)
    {
        if (d.Kind == TweakKind.Inspect)
        {
            InspectionResult r;
            try { r = d.Inspect?.Invoke(new TweakContext(_reg, _power, hw)) ?? new(InspectionLevel.Unknown, "н/д", ""); }
            catch (Exception ex) { r = new(InspectionLevel.Unknown, "Ошибка проверки: " + ex.Message, ""); }
            return new(TweakState.NotApplicable, r.Current, r.Recommendation, r);
        }

        if (d.Kind == TweakKind.PowerPlan)
        {
            var active = _power.GetActiveSchemeGuid();
            var applied = string.Equals(active, d.PowerSchemeGuid, StringComparison.OrdinalIgnoreCase);
            return new(applied ? TweakState.Applied : TweakState.NotApplied,
                $"Активная схема: {active ?? "неизвестно"}", $"Схема: {d.PowerSchemeGuid}", null);
        }

        int ok = 0;
        var cur = new StringBuilder(); var prop = new StringBuilder();
        foreach (var c in d.Changes)
        {
            RegValue? v = null;
            try { v = _reg.GetValue(c.Hive, c.SubKey, c.Name); } catch { }
            if (c.IsSatisfiedBy(v)) ok++;
            cur.AppendLine($"{RegistryPaths.Describe(c.Hive, c.SubKey, c.Name)} = {(v is null ? "<нет значения>" : v.Display())}");
            prop.AppendLine($"{RegistryPaths.Describe(c.Hive, c.SubKey, c.Name)} = {c.NewValue.Display()}");
        }
        var state = d.Changes.Count == 0 ? TweakState.Unknown
            : ok == d.Changes.Count ? TweakState.Applied
            : ok == 0 ? TweakState.NotApplied : TweakState.Partial;
        return new(state, cur.ToString().TrimEnd(), prop.ToString().TrimEnd(), null);
    }

    // ---------- Применение ----------

    public async Task<OperationResult<ChangeRecord>> ApplyAsync(TweakDefinition d, UserConfirmation confirmation,
        string? runId = null, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { return await Task.Run(() => ApplyCore(d, confirmation, runId), ct).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    private OperationResult<ChangeRecord> ApplyCore(TweakDefinition d, UserConfirmation confirmation, string? runId)
    {
        if (!confirmation.Confirmed)
            return OperationResult<ChangeRecord>.Fail("Действие не подтверждено пользователем.");
        if (d.Kind == TweakKind.Inspect)
            return OperationResult<ChangeRecord>.Fail("Это диагностическая запись: она ничего не изменяет.");
        if (d.Rights == RequiredRights.Administrator && !_elevation.IsAdministrator)
            return OperationResult<ChangeRecord>.Fail("Для этой настройки нужны права администратора. Перезапустите FrameForge от имени администратора.");

        var before = Evaluate(d);
        if (before.State == TweakState.Applied)
            return OperationResult<ChangeRecord>.Ok(null, "Настройка уже применена, изменений не требуется.");

        var snaps = d.Changes.Select(c => new RegistrySnapshot(c.Hive, c.SubKey, c.Name, _reg.GetValue(c.Hive, c.SubKey, c.Name))).ToList();
        string? prevPlan = d.Kind == TweakKind.PowerPlan ? _power.GetActiveSchemeGuid() : null;

        var rec = new ChangeRecord
        {
            ChangeId = Guid.NewGuid().ToString("N"),
            TweakId = d.Id,
            Description = d.Title,
            RunId = runId,
            CreatedUtc = _clock.UtcNow,
            Status = ChangeStatus.Pending,
            Registry = snaps,
            PreviousPowerScheme = prevPlan,
            AppliedPowerScheme = d.PowerSchemeGuid,
            RebootRequired = d.RequiresReboot
        };

        try
        {
            if (_backupDir is not null && snaps.Count > 0)
            {
                Directory.CreateDirectory(_backupDir);
                var path = Path.Combine(_backupDir, $"{rec.CreatedUtc:yyyyMMdd-HHmmss}_{Sanitize(d.Id)}_{rec.ChangeId[..8]}.reg");
                File.WriteAllText(path, RegFileExporter.Export(snaps), Encoding.Unicode);
                rec = rec with { RegFilePath = path };
            }
            _history.Save(rec); // резервная копия записана ДО изменения
        }
        catch (Exception ex)
        {
            _log.Error("Tweaks", $"Не удалось сохранить резервную копию для {d.Id}; изменение не выполнено", ex);
            return OperationResult<ChangeRecord>.Fail("Не удалось создать резервную копию, изменение не выполнено: " + ex.Message, ex);
        }

        var oldText = DescribeSnapshots(snaps, prevPlan);
        try
        {
            foreach (var c in d.Changes)
            {
                _reg.SetValue(c.Hive, c.SubKey, c.Name, c.NewValue);
                var back = _reg.GetValue(c.Hive, c.SubKey, c.Name);
                if (!c.IsSatisfiedBy(back))
                    throw new InvalidOperationException($"Проверка не пройдена: {RegistryPaths.Describe(c.Hive, c.SubKey, c.Name)}");
            }
            if (d.Kind == TweakKind.PowerPlan)
            {
                var r = _power.SetActive(d.PowerSchemeGuid ?? "");
                if (!r.Success) throw new InvalidOperationException(r.Message);
                if (!string.Equals(_power.GetActiveSchemeGuid(), d.PowerSchemeGuid, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Проверка не пройдена: схема питания не переключилась.");
            }
        }
        catch (Exception ex)
        {
            var restoreErrors = RestoreSnapshots(rec);
            var failureStatus = restoreErrors.Count > 0 ? ChangeStatus.RollbackFailed : ChangeStatus.Failed;
            var failureMessage = restoreErrors.Count > 0
                ? ex.Message + " | Ошибки автоматического отката: " + string.Join("; ", restoreErrors)
                : ex.Message;
            rec = rec with { Status = failureStatus, ErrorMessage = failureMessage };
            TrySave(rec);
            _log.Action(new(_clock.UtcNow, "Tweaks", $"Применение {d.Id}", oldText, null,
                restoreErrors.Count > 0 ? "ОШИБКА, автоматический откат НЕ завершён" : "ОШИБКА, выполнен откат", failureMessage,
                restoreErrors.Count > 0 ? "Требуется повторный откат в Центре восстановления" : "Откат выполнен автоматически", rec.ChangeId));
            var userMessage = restoreErrors.Count > 0
                ? $"Не удалось применить «{d.Title}»: {ex.Message}. Автоматический откат завершился не полностью: {string.Join("; ", restoreErrors)}. Повторите откат в Центре восстановления."
                : $"Не удалось применить «{d.Title}»: {ex.Message}. Внесённые изменения отменены.";
            return OperationResult<ChangeRecord>.Fail(userMessage, ex);
        }

        rec = rec with { Status = ChangeStatus.Applied };
        TrySave(rec);
        var newText = string.Join("; ", d.Changes.Select(c => $"{RegistryPaths.Describe(c.Hive, c.SubKey, c.Name)}={c.NewValue.Display()}")
            .Concat(d.Kind == TweakKind.PowerPlan ? new[] { $"Схема питания={d.PowerSchemeGuid}" } : Array.Empty<string>()));
        _log.Action(new(_clock.UtcNow, "Tweaks", $"Применено {d.Id}", oldText, newText, "OK", null,
            $"Откат по записи {rec.ChangeId} (Центр восстановления)", rec.ChangeId));
        return OperationResult<ChangeRecord>.Ok(rec, d.RequiresReboot
            ? "Применено. Для вступления изменений в силу требуется перезагрузка."
            : "Применено и проверено.");
    }

    public async Task<ProfileApplyResult> ApplyManyAsync(IReadOnlyList<TweakDefinition> defs, UserConfirmation confirmation,
        bool createRestorePoint, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var runId = Guid.NewGuid().ToString("N");
        var items = new List<(string, OperationResult)>();
        string? rpMessage = null;
        if (!confirmation.Confirmed)
        {
            foreach (var d in defs) items.Add((d.Id, OperationResult.Fail("Не подтверждено пользователем.")));
            return new(runId, items, false, null);
        }

        if (createRestorePoint && _restorePoints is not null && defs.Any(d => d.Rights == RequiredRights.Administrator || d.Risk >= RiskLevel.Medium))
        {
            progress?.Report("Создание точки восстановления Windows…");
            var rp = await _restorePoints.CreateAsync("FrameForge: перед применением профиля", ct).ConfigureAwait(false);
            rpMessage = rp.Message;
            _log.Info("Restore", "Точка восстановления: " + rp.Message);
        }

        bool reboot = false;
        foreach (var d in defs)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report($"Применение: {d.Title}");
            var r = await ApplyAsync(d, confirmation, runId, ct).ConfigureAwait(false);
            items.Add((d.Id, r.Success ? OperationResult.Ok(r.Message) : OperationResult.Fail(r.Message, r.Error)));
            if (r.Success && r.Value is { RebootRequired: true }) reboot = true;
        }
        return new(runId, items, reboot, rpMessage);
    }

    // ---------- Откат ----------

    public async Task<OperationResult> RollbackAsync(string changeId, UserConfirmation confirmation, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { return await Task.Run(() => RollbackCore(changeId, confirmation), ct).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    private OperationResult RollbackCore(string changeId, UserConfirmation confirmation)
    {
        if (!confirmation.Confirmed) return OperationResult.Fail("Откат не подтверждён пользователем.");
        var rec = _history.Get(changeId);
        if (rec is null) return OperationResult.Fail("Запись об изменении не найдена.");
        if (rec.Status is ChangeStatus.RolledBack) return OperationResult.Ok("Изменение уже откачено.");
        if ((rec.Status is ChangeStatus.Pending or ChangeStatus.Failed) && rec.Registry.Count == 0 && rec.PreviousPowerScheme is null)
            return OperationResult.Fail("Нечего откатывать.");
        if (rec.Registry.Any(s => s.Hive == RegHive.LocalMachine) && !_elevation.IsAdministrator)
            return OperationResult.Fail("Для отката нужны права администратора.");

        var errors = RestoreSnapshots(rec);
        var status = errors.Count == 0 ? ChangeStatus.RolledBack : ChangeStatus.RollbackFailed;
        TrySave(rec with { Status = status, RolledBackUtc = _clock.UtcNow, ErrorMessage = errors.Count == 0 ? null : string.Join("; ", errors) });
        _log.Action(new(_clock.UtcNow, "Restore", $"Откат {rec.TweakId}", null, DescribeSnapshots(rec.Registry, rec.PreviousPowerScheme),
            errors.Count == 0 ? "OK, проверено" : "ОШИБКА", errors.Count == 0 ? null : string.Join("; ", errors), null, rec.ChangeId));
        return errors.Count == 0
            ? OperationResult.Ok("Исходное состояние восстановлено и проверено.")
            : OperationResult.Fail("Откат выполнен не полностью: " + string.Join("; ", errors));
    }

    public async Task<OperationResult> RollbackRunAsync(string runId, UserConfirmation confirmation, CancellationToken ct = default)
    {
        var recs = _history.ListByRun(runId).Where(r => r.Status is ChangeStatus.Applied or ChangeStatus.Pending or ChangeStatus.RollbackFailed)
            .OrderByDescending(r => r.CreatedUtc).ToList();
        if (recs.Count == 0) return OperationResult.Ok("Нет применённых изменений для отката.");
        var errors = new List<string>();
        foreach (var r in recs)
        {
            var res = await RollbackAsync(r.ChangeId, confirmation, ct).ConfigureAwait(false);
            if (!res.Success) errors.Add($"{r.TweakId}: {res.Message}");
        }
        return errors.Count == 0 ? OperationResult.Ok($"Откачено изменений: {recs.Count}.") : OperationResult.Fail(string.Join(" | ", errors));
    }

    public async Task<OperationResult> RollbackAllAsync(UserConfirmation confirmation, CancellationToken ct = default)
    {
        var recs = _history.List().Where(r => r.Status is ChangeStatus.Applied or ChangeStatus.Pending or ChangeStatus.RollbackFailed)
            .OrderByDescending(r => r.CreatedUtc).ToList();
        if (recs.Count == 0) return OperationResult.Ok("Нет применённых изменений.");
        var errors = new List<string>();
        foreach (var r in recs)
        {
            var res = await RollbackAsync(r.ChangeId, confirmation, ct).ConfigureAwait(false);
            if (!res.Success) errors.Add($"{r.TweakId}: {res.Message}");
        }
        return errors.Count == 0 ? OperationResult.Ok($"Откачено изменений: {recs.Count}.") : OperationResult.Fail(string.Join(" | ", errors));
    }

    public IReadOnlyList<ChangeRecord> History() => _history.List();

    // ---------- Внутреннее ----------

    private List<string> RestoreSnapshots(ChangeRecord rec)
    {
        var errors = new List<string>();
        foreach (var s in Enumerable.Reverse(rec.Registry))
        {
            try
            {
                if (s.Previous is null) _reg.DeleteValue(s.Hive, s.SubKey, s.Name);
                else _reg.SetValue(s.Hive, s.SubKey, s.Name, s.Previous);
                var now = _reg.GetValue(s.Hive, s.SubKey, s.Name);
                if (!Equals(now, s.Previous))
                    errors.Add($"не восстановлено: {RegistryPaths.Describe(s.Hive, s.SubKey, s.Name)}");
            }
            catch (Exception ex) { errors.Add($"{RegistryPaths.Describe(s.Hive, s.SubKey, s.Name)}: {ex.Message}"); }
        }
        if (rec.PreviousPowerScheme is not null)
        {
            try
            {
                var r = _power.SetActive(rec.PreviousPowerScheme);
                if (!r.Success) errors.Add("схема питания: " + r.Message);
                else if (!string.Equals(_power.GetActiveSchemeGuid(), rec.PreviousPowerScheme, StringComparison.OrdinalIgnoreCase))
                    errors.Add("схема питания не восстановлена");
            }
            catch (Exception ex) { errors.Add("схема питания: " + ex.Message); }
        }
        return errors;
    }

    private static string DescribeSnapshots(IEnumerable<RegistrySnapshot> snaps, string? plan)
    {
        var parts = snaps.Select(s => $"{RegistryPaths.Describe(s.Hive, s.SubKey, s.Name)}={(s.Previous is null ? "<нет значения>" : s.Previous.Display())}").ToList();
        if (plan is not null) parts.Add($"Схема питания={plan}");
        return string.Join("; ", parts);
    }

    private void TrySave(ChangeRecord r)
    {
        try { _history.Save(r); } catch (Exception ex) { _log.Error("Tweaks", "Не удалось обновить историю изменений", ex); }
    }

    private static string Sanitize(string s) => new string(s.Select(ch => char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_' ? ch : '_').ToArray());
}
