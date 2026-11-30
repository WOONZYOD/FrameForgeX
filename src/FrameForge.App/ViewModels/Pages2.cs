using System.Collections.ObjectModel;
using System.Windows.Input;
using FrameForge.App.Infrastructure;
using FrameForge.BackupRestore;
using FrameForge.Core;
using FrameForge.HardwareMonitoring;
using FrameForge.Tweaks;

namespace FrameForge.App.ViewModels;

/// <summary>Строка списка настроек: определение + текущее состояние в системе.</summary>
public sealed class TweakRow : ObservableObject
{
    private TweakState _state;
    private string _current = "", _proposed = "";
    private bool _hasUndo;

    public TweakRow(TweakDefinition def, ICommand apply, ICommand rollback) { Def = def; ApplyCommand = apply; RollbackCommand = rollback; }

    public TweakDefinition Def { get; }
    public ICommand ApplyCommand { get; }
    public ICommand RollbackCommand { get; }
    public string Id => Def.Id;
    public string Title => Def.Title;
    public string Description => Def.Description;
    public string Risks => Def.Risks;
    public string Evidence => Def.Evidence.ToString();
    public string Risk => Def.Risk.ToString();
    public string Rights => Def.Rights == RequiredRights.Administrator ? "Нужны права администратора" : "Права администратора не нужны";
    public string Reboot => Def.RequiresReboot ? "Нужна перезагрузка" : "";
    public string Technical => Def.TechnicalChange;
    public string ExpectedEffect => Def.ExpectedEffect;
    public bool CanApply => Def.IsApplicable;
    public string Sources => Def.Sources.Length == 0 ? "" : string.Join("; ", Def.Sources);

    public TweakState State { get => _state; set { if (Set(ref _state, value)) Raise(nameof(StateText)); } }
    public string Current { get => _current; set => Set(ref _current, value); }
    public string Proposed { get => _proposed; set => Set(ref _proposed, value); }
    public bool HasUndo { get => _hasUndo; set => Set(ref _hasUndo, value); }

    public string StateText => State switch
    {
        TweakState.Applied => "Применено",
        TweakState.NotApplied => "Не применено",
        TweakState.Partial => "Применено частично",
        TweakState.NotApplicable => "Не применимо на этом ПК",
        _ => "Неизвестно"
    };
}

/// <summary>Базовая страница со списком проверенных настроек выбранных категорий. Каждое изменение — только после подтверждения.</summary>
public abstract class TweakListViewModel : PageViewModel
{
    private readonly TweakCategory[]? _categories;
    private TweakRow? _selected;
    private TweakProfile? _profile;

    protected TweakListViewModel(AppCore core, IDialogService dialogs, params TweakCategory[] categories) : base(core, dialogs)
    {
        _categories = categories.Length == 0 ? null : categories;
        RefreshCommand = Cmd(() => { Reload(); return Task.CompletedTask; });
        ApplyProfileCommand = Cmd(ApplyProfileAsync, () => SelectedProfile is not null);
        SelectedProfile = Profiles.FirstOrDefault();
    }

    public ObservableCollection<TweakRow> Rows { get; } = new();
    public IReadOnlyList<TweakProfile> Profiles => TweakProfiles.All;
    public TweakProfile? SelectedProfile { get => _profile; set => Set(ref _profile, value); }
    public TweakRow? Selected { get => _selected; set => Set(ref _selected, value); }
    public ICommand RefreshCommand { get; }
    public ICommand ApplyProfileCommand { get; }
    public string AdminNote => Core.Elevation.IsAdministrator ? "" : "Приложение запущено без прав администратора: настройки, требующие их, будут отклонены с понятным сообщением.";

    public override Task ActivateAsync() { Reload(); return Task.CompletedTask; }

    protected void Reload()
    {
        var hw = Core.Hardware;
        var applied = Core.Tweaks.History().Where(h => h.Status == ChangeStatus.Applied).Select(h => h.TweakId).ToHashSet();
        if (Rows.Count == 0)
        {
            foreach (var d in TweakCatalog.All.Where(t => _categories is null || _categories.Contains(t.Category)))
            {
                var def = d;
                TweakRow? row = null;
                var apply = Cmd(() => ApplyOneAsync(row!), () => def.IsApplicable, true);
                var undo = Cmd(() => RollbackOneAsync(row!), null, true);
                row = new TweakRow(def, apply, undo);
                Rows.Add(row);
            }
        }
        foreach (var r in Rows)
        {
            try
            {
                var ev = Core.Tweaks.Evaluate(r.Def, hw);
                r.State = ev.State; r.Current = ev.Inspection is { } i ? $"{ev.Current}. {i.Recommendation}" : ev.Current; r.Proposed = ev.Proposed;
            }
            catch (Exception ex) { r.State = TweakState.Unknown; r.Current = "Не удалось проверить: " + ex.Message; }
            r.HasUndo = applied.Contains(r.Id);
        }
        Status = $"Настроек: {Rows.Count}. Применено вами: {Rows.Count(r => r.HasUndo)}.";
    }

    private async Task ApplyOneAsync(TweakRow row)
    {
        var d = row.Def;
        var ev = Core.Tweaks.Evaluate(d, Core.Hardware);
        if (ev.State == TweakState.NotApplicable) { Status = "Настройка неприменима на этом ПК: " + ev.Current; return; }
        if (ev.State == TweakState.Applied) { Status = "Уже применено — изменений не требуется."; return; }
        if (d.Rights == RequiredRights.Administrator && !Core.Elevation.IsAdministrator)
        { Status = "Нужны права администратора. Нажмите «Перезапустить как администратор» вверху окна."; return; }
        if (!Dialogs.Confirm("Подтверждение изменения", $"Применить настройку «{d.Title}»?", ConfirmTexts.ForTweak(d, ev))) { Status = "Отменено пользователем."; return; }

        Status = "Применение…";
        var r = await Core.Tweaks.ApplyAsync(d, Confirmed);
        Status = r.Success ? $"Применено и проверено: {d.Title}." : "Не применено: " + r.Message;
        Reload();
        if (r.Success && r.Value is { RebootRequired: true }) OfferReboot(true);
    }

    private async Task RollbackOneAsync(TweakRow row)
    {
        var rec = Core.Tweaks.History().FirstOrDefault(h => h.TweakId == row.Id && h.Status == ChangeStatus.Applied);
        if (rec is null) { Status = "Для этой настройки нет применённых изменений."; return; }
        if (!Dialogs.Confirm("Подтверждение отката", $"Откатить «{row.Title}» к прежнему значению?",
                $"Будут восстановлены значения, сохранённые {rec.CreatedUtc.LocalDateTime:g}.\nРезервная копия: {rec.RegFilePath ?? "в базе истории"}.", "ДА, ОТКАТИТЬ", "НЕТ, ОТМЕНИТЬ"))
        { Status = "Отменено пользователем."; return; }
        var r = await Core.Tweaks.RollbackAsync(rec.ChangeId, Confirmed);
        Status = r.Success ? "Откат выполнен: " + row.Title : "Откат не удался: " + r.Message;
        Reload();
        if (r.Success && rec.RebootRequired) OfferReboot(true);
    }

    private async Task ApplyProfileAsync()
    {
        var p = SelectedProfile; if (p is null) return;
        var defs = p.TweakIds.Select(TweakCatalog.Find).Where(d => d is { IsApplicable: true }).Select(d => d!).ToList();
        var todo = new List<TweakDefinition>(); var skipped = new List<string>();
        foreach (var d in defs)
        {
            var ev = Core.Tweaks.Evaluate(d, Core.Hardware);
            if (ev.State is TweakState.Applied or TweakState.NotApplicable) skipped.Add($"{d.Title} — {ev.State}");
            else if (d.Rights == RequiredRights.Administrator && !Core.Elevation.IsAdministrator) skipped.Add($"{d.Title} — нужны права администратора");
            else todo.Add(d);
        }
        if (todo.Count == 0) { Status = "В профиле нечего применять: " + string.Join("; ", skipped); return; }
        var text = $"ПРОФИЛЬ: {p.Name}\n{p.Description}\n\nБУДУТ ПРИМЕНЕНЫ ({todo.Count}):\n" + string.Join("\n", todo.Select(d => $"• {d.Title} [{d.Id}]  риск: {d.Risk}")) +
                   (skipped.Count > 0 ? "\n\nПРОПУЩЕНЫ:\n" + string.Join("\n", skipped.Select(s => "• " + s)) : "") +
                   "\n\nПеред изменениями будет сделана резервная копия каждого значения и (при наличии прав) точка восстановления. Откат — по каждой настройке или одним действием в «Центре восстановления».";
        if (!Dialogs.Confirm("Подтверждение профиля", $"Применить профиль «{p.Name}»?", text)) { Status = "Отменено пользователем."; return; }
        var progress = new Progress<string>(m => Status = m);
        var res = await Core.Tweaks.ApplyManyAsync(todo, Confirmed, true, progress);
        var ok = res.Items.Count(i => i.Result.Success);
        Status = $"Профиль «{p.Name}»: успешно {ok} из {res.Items.Count}." + (res.RestorePointMessage is { } m2 ? " Точка восстановления: " + m2 : "");
        Reload();
        OfferReboot(res.RebootRequired);
    }
}

// ============================ Tweaks ============================
public sealed class TweaksViewModel : TweakListViewModel
{
    public TweaksViewModel(AppCore core, IDialogService dialogs) : base(core, dialogs) { }
    public override string Title => "Tweaks Center";
    public override string Subtitle => "Каталог проверенных настроек: описание, риск, доказательность, применение и откат";
}

// ============================ CPU Lab ============================
public sealed class CpuLabViewModel : TweakListViewModel
{
    public CpuLabViewModel(AppCore core, IDialogService dialogs) : base(core, dialogs, TweakCategory.Cpu) { }
    public override string Title => "CPU Lab";
    public override string Subtitle => "Загрузка ядер, частота, схема питания, рекомендации";
    public ObservableCollection<string> Lines { get; } = new();

    public override Task ActivateAsync()
    {
        var hw = Core.Hardware;
        Lines.Clear();
        if (hw is not null)
        {
            Lines.Add($"Процессор: {hw.CpuName}, {hw.PhysicalCores} ядер / {hw.LogicalCores} потоков, базовая частота {hw.BaseMhz} МГц");
            var known = KnownCpus.Find(hw.CpuName);
            if (known is not null) Lines.Add($"Справочно: макс. boost ≈{known.BoostMhz} МГц, L3 {known.L3MB} МБ. {known.Notes}");
        }
        var s = Core.Monitoring.Latest;
        if (s?.CpuTotalPct is double c) Lines.Add($"Загрузка сейчас: {c:0}%" + (s.CpuMhz is double f ? $", частота ≈{f:0} МГц" : ""));
        Lines.Add(s?.CpuTempC is double t ? $"Температура: {t:0} °C ({s.CpuTempSource})" : "Температура ядер CPU: н/д (Windows не отдаёт её без драйвера оборудования; ACPI-значение не равно температуре кристалла).");
        var active = Core.Power.GetActiveSchemeGuid();
        var name = Core.Power.List().FirstOrDefault(p => string.Equals(p.Guid, active, StringComparison.OrdinalIgnoreCase))?.Name;
        Lines.Add("Активная схема питания: " + (name ?? active ?? "не определена"));
        return base.ActivateAsync();
    }
}

// ============================ GPU Lab ============================
public sealed class GpuLabViewModel : TweakListViewModel
{
    public GpuLabViewModel(AppCore core, IDialogService dialogs) : base(core, dialogs, TweakCategory.Gpu) { }
    public override string Title => "GPU Lab";
    public override string Subtitle => "Видеокарта, драйвер, VRAM, температура; HAGS и приоритет GPU";
    public ObservableCollection<string> Lines { get; } = new();

    public override Task ActivateAsync()
    {
        Lines.Clear();
        var hw = Core.Hardware;
        if (hw is not null)
            foreach (var g in hw.Gpus)
                Lines.Add($"{g.Name}: VRAM {StatsMath.Bytes(g.VramBytes)}, драйвер {g.DriverVersion ?? "н/д"} ({g.DriverDate?.ToString("yyyy-MM-dd") ?? "дата н/д"}), {(g.IsDiscrete ? "дискретная" : "встроенная")}" +
                          (g.CurrentRefreshRate is int hz ? $", {hz} Гц" : ""));
        var s = Core.Monitoring.Latest;
        if (s?.GpuUtilPct is double u)
            Lines.Add($"Сейчас: загрузка {u:0}%, VRAM {s.GpuMemUsedMb:0}/{s.GpuMemTotalMb:0} МБ, температура {s.GpuTempC?.ToString("0") ?? "н/д"} °C, ядро {s.GpuClockMhz?.ToString("0") ?? "н/д"} МГц, мощность {s.GpuPowerW?.ToString("0") ?? "н/д"} Вт");
        else Lines.Add("Живые показатели GPU недоступны (нужен nvidia-smi из драйвера NVIDIA).");
        var hist = Core.Monitoring.History;
        if (hist.Count > 0) Lines.Add("Оценка (эвристика): " + BottleneckAnalyzer.Analyze(hist).Explanation);
        return base.ActivateAsync();
    }
}

// ============================ Memory Lab ============================
public sealed class MemoryLabViewModel : TweakListViewModel
{
    public MemoryLabViewModel(AppCore core, IDialogService dialogs) : base(core, dialogs, TweakCategory.Memory) { }
    public override string Title => "Memory Lab";
    public override string Subtitle => "Модули ОЗУ, скорость, XMP/EXPO, подкачка, признаки утечки";
    public ObservableCollection<string> Lines { get; } = new();

    public override Task ActivateAsync()
    {
        Lines.Clear();
        var hw = Core.Hardware;
        if (hw is not null)
        {
            Lines.Add($"Установлено {StatsMath.Bytes(hw.RamInstalledBytes)}, доступно Windows {StatsMath.Bytes(hw.RamUsableBytes)}");
            foreach (var m in hw.RamModules)
                Lines.Add($"Слот {m.Slot ?? "?"}: {StatsMath.Bytes(m.CapacityBytes)}, {m.ConfiguredMhz} из {m.SpeedMhz} МГц, {m.Manufacturer ?? "н/д"} {m.PartNumber ?? ""}".TrimEnd());
            foreach (var a in HardwareAdvisor.Analyze(hw).Where(a => a.Id.StartsWith("memory", StringComparison.Ordinal)))
                Lines.Add((a.Severity == AdviceSeverity.Warning ? "⚠ " : "ℹ ") + a.Title + " — " + a.Detail);
        }
        var s = Core.Monitoring.Latest;
        if (s?.RamUsedBytes is long u && s.RamTotalBytes is long t) Lines.Add($"Использование сейчас: {StatsMath.Bytes(u)} из {StatsMath.Bytes(t)}");
        if (s?.CommitUsedBytes is long cu && s.CommitLimitBytes is long cl) Lines.Add($"Выделено (commit): {StatsMath.Bytes(cu)} из {StatsMath.Bytes(cl)}");
        var series = Core.Monitoring.History.Where(x => x.RamUsedBytes.HasValue).Select(x => (x.Time, (double)x.RamUsedBytes!.Value)).ToList();
        Lines.Add("Тренд использования ОЗУ: " + LeakDetector.Analyze(series).Explanation);
        return base.ActivateAsync();
    }
}

// ============================ Storage Lab ============================
public sealed class StorageLabViewModel : TweakListViewModel
{
    private string _speed = "Тест не запускался.";

    public StorageLabViewModel(AppCore core, IDialogService dialogs) : base(core, dialogs, TweakCategory.Storage)
    {
        SpeedTestCommand = Cmd(SpeedTestAsync);
    }

    public override string Title => "Storage Lab";
    public override string Subtitle => "Диски, свободное место, S.M.A.R.T.-статус, тест скорости";
    public ObservableCollection<string> Lines { get; } = new();
    public ObservableCollection<string> Volumes { get; } = new();
    public string SpeedText { get => _speed; set => Set(ref _speed, value); }
    public ICommand SpeedTestCommand { get; }

    public override Task ActivateAsync()
    {
        Lines.Clear(); Volumes.Clear();
        var hw = Core.Hardware;
        if (hw is not null)
        {
            foreach (var d in hw.Disks)
                Lines.Add($"{d.Model}: {d.MediaType}{(d.BusType is null ? "" : "/" + d.BusType)}, {StatsMath.Bytes(d.SizeBytes)}, состояние {d.HealthStatus ?? "н/д"}" +
                          (d.TemperatureC is int t ? $", {t} °C" : "") + (d.WearPercent is int w ? $", износ {w}%" : "") + (d.PowerOnHours is long h ? $", наработка {h} ч" : ""));
            foreach (var v in hw.Volumes)
                Volumes.Add($"{v.Letter} {v.Label}: свободно {StatsMath.Bytes(v.FreeBytes)} из {StatsMath.Bytes(v.SizeBytes)} ({v.FileSystem}), занято {(v.SizeBytes > 0 ? 100.0 * (v.SizeBytes - v.FreeBytes) / v.SizeBytes : 0):0}%");
        }
        return base.ActivateAsync();
    }

    private async Task SpeedTestAsync()
    {
        var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "FrameForgeSpeedTest");
        if (!Dialogs.Confirm("Тест скорости диска",
                "Запустить тест скорости записи и чтения?",
                $"Будет создан временный файл 256 МБ в папке:\n{dir}\nПосле теста он будет удалён. Тест нагружает диск на несколько секунд. Результат — оценка последовательной скорости, не FPS.",
                "ДА, ЗАПУСТИТЬ", "НЕТ, ОТМЕНИТЬ")) { Status = "Отменено."; return; }
        Status = "Тест выполняется…";
        var r = await DiskSpeedTester.RunAsync(dir, 256);
        SpeedText = $"Запись ≈{r.WriteMBps:0} МБ/с, чтение ≈{r.ReadMBps:0} МБ/с ({r.Path}, {r.Duration.TotalSeconds:0.0} с). {r.Caveat}";
        Status = "Тест завершён.";
    }
}
