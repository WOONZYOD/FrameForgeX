using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;
using FrameForge.App.Infrastructure;
using FrameForge.BackupRestore;
using FrameForge.Cleanup;
using FrameForge.Core;
using FrameForge.Logging;

namespace FrameForge.App.ViewModels;

// ============================ Cleanup ============================
public sealed class CleanupRow : ObservableObject
{
    private bool _selected;
    public CleanupRow(CategoryScan scan) { Scan = scan; _selected = scan.Category.SelectedByDefault && scan.Items.Count > 0; }
    public CategoryScan Scan { get; }
    public string Title => Scan.Category.Title;
    public string Purpose => Scan.Category.Purpose;
    public string Consequences => Scan.Category.Consequences;
    public string SizeText => StatsMath.Bytes(Scan.TotalBytes);
    public int Count => Scan.Items.Count;
    public string Admin => Scan.Category.RequiresAdmin ? "нужны права администратора" : "";
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }
}

public sealed class CleanupViewModel : PageViewModel
{
    private bool _dryRun = true;
    private string _summary = "Сканирование не запускалось.";

    public CleanupViewModel(AppCore core, IDialogService dialogs) : base(core, dialogs)
    {
        ScanCommand = Cmd(ScanAsync);
        DeleteCommand = Cmd(DeleteAsync, () => Rows.Count > 0);
        EmptyBinCommand = Cmd(() => { EmptyBin(); return Task.CompletedTask; });
    }

    public override string Title => "Cleanup";
    public override string Subtitle => "Безопасная очистка временных файлов: сначала показ, затем удаление только после подтверждения";
    public ObservableCollection<CleanupRow> Rows { get; } = new();
    public bool DryRun { get => _dryRun; set => Set(ref _dryRun, value); }
    public string Summary { get => _summary; set => Set(ref _summary, value); }
    public string Note => "Удаляются только файлы внутри известных временных папок. Личные файлы, документы и сохранения игр не затрагиваются. Режим «пробный запуск» ничего не удаляет.";
    public ICommand ScanCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand EmptyBinCommand { get; }

    private async Task ScanAsync()
    {
        Status = "Сканирование…"; Rows.Clear();
        var r = await Task.Run(() => Core.Cleanup.Scan());
        foreach (var c in r.Categories) Rows.Add(new CleanupRow(c));
        var total = r.Categories.Sum(c => c.TotalBytes);
        Summary = $"Найдено {StatsMath.Bytes(total)} в {r.Categories.Sum(c => c.Items.Count)} файлах за {r.Duration.TotalSeconds:0.0} с.";
        var bin = Core.Cleanup.QueryRecycleBin();
        if (bin is { } b) Summary += $" Корзина: {StatsMath.Bytes(b.Bytes)} ({b.Items} объектов).";
        Status = "Готово.";
    }

    private async Task DeleteAsync()
    {
        var chosen = Rows.Where(r => r.IsSelected && r.Count > 0).ToList();
        if (chosen.Count == 0) { Status = "Ничего не выбрано."; return; }
        var items = chosen.SelectMany(r => r.Scan.Items).ToList();
        var bytes = items.Sum(i => i.SizeBytes);
        var text = (DryRun ? "ПРОБНЫЙ ЗАПУСК: файлы НЕ будут удалены, будет только показан результат.\n\n" : "ФАЙЛЫ БУДУТ УДАЛЕНЫ.\n\n") +
                   string.Join("\n", chosen.Select(r => $"• {r.Title}: {r.SizeText}, файлов {r.Count}\n   Последствия: {r.Consequences}")) +
                   $"\n\nИтого: {StatsMath.Bytes(bytes)}, файлов {items.Count}. Файлы, занятые системой или играми, будут пропущены.";
        if (!Dialogs.Confirm(DryRun ? "Пробная очистка" : "Подтверждение очистки", DryRun ? "Выполнить пробный запуск?" : "Удалить выбранные временные файлы?", text,
                DryRun ? "ДА, ПРОБНЫЙ ЗАПУСК" : "ДА, УДАЛИТЬ", "НЕТ, ОТМЕНИТЬ")) { Status = "Отменено пользователем."; return; }
        var res = await Core.Cleanup.DeleteAsync(items, Confirmed, DryRun);
        Summary = (res.DryRun ? "Пробный запуск: было бы удалено " : "Удалено ") + $"{res.Deleted} файлов, освобождено {StatsMath.Bytes(res.FreedBytes)}, пропущено {res.Skipped}.";
        if (res.Errors.Count > 0) Summary += $" Ошибок: {res.Errors.Count} (см. журнал).";
        Status = "Готово.";
        if (!res.DryRun) await ScanAsync();
    }

    private void EmptyBin()
    {
        var q = Core.Cleanup.QueryRecycleBin();
        if (q is null) { Status = "Не удалось определить состояние корзины."; return; }
        if (!Dialogs.Confirm("Очистка корзины", "Очистить корзину?", $"В корзине {q.Value.Items} объектов, {StatsMath.Bytes(q.Value.Bytes)}. Восстановить их после очистки будет нельзя.", "ДА, ОЧИСТИТЬ", "НЕТ, ОТМЕНИТЬ"))
        { Status = "Отменено."; return; }
        var r = Core.Cleanup.EmptyRecycleBin(Confirmed);
        Status = r.Success ? "Корзина очищена." : "Не удалось: " + r.Message;
    }
}

// ============================ Services (только просмотр) ============================
public sealed class ServiceRow
{
    public ServiceRow(ServiceInfo s)
    {
        Info = s;
        Guide = ServiceKnowledge.Find(s.Name);
    }
    public ServiceInfo Info { get; }
    public ServiceGuide? Guide { get; }
    public string Name => Info.Name;
    public string DisplayName => Info.DisplayName;
    public string Status => Info.Status;
    public string StartType => Info.StartType;
    public string Purpose => Guide?.Purpose ?? Info.Description ?? "";
    public string Impact => Guide is null ? "Справочных данных нет — без понимания назначения службу не менять." : Guide.Impact;
    public string Risk => Guide is null ? "неизвестно" : Guide.Risk + (Guide.Critical ? " (КРИТИЧНАЯ)" : "");
}

public sealed class ServicesViewModel : PageViewModel
{
    private string _filter = "";
    private ServiceRow? _selected;
    private List<ServiceRow> _all = new();

    public ServicesViewModel(AppCore core, IDialogService dialogs) : base(core, dialogs)
    {
        RefreshCommand = Cmd(LoadAsync);
    }

    public override string Title => "Services";
    public override string Subtitle => "Просмотр служб Windows и состояния защиты. Службы здесь не отключаются: безопасных универсальных рекомендаций нет";
    public ObservableCollection<ServiceRow> Rows { get; } = new();
    public ObservableCollection<SecurityItem> Security { get; } = new();
    public string Filter { get => _filter; set { if (Set(ref _filter, value)) Apply(); } }
    public ServiceRow? Selected { get => _selected; set => Set(ref _selected, value); }
    public ICommand RefreshCommand { get; }
    public string Note => "FrameForge никогда не отключает Microsoft Defender, брандмауэр, UAC и Windows Update. Для остальных служб приводится справка о назначении и последствиях.";

    public override Task ActivateAsync() => _all.Count == 0 ? LoadAsync() : Task.CompletedTask;

    private async Task LoadAsync()
    {
        Status = "Чтение списка служб…";
        var (list, sec) = await Task.Run(() => (Core.ServiceCatalog.GetServices().Select(s => new ServiceRow(s)).OrderBy(s => s.DisplayName).ToList(),
            SecurityStatusReader.Read(Core.Registry, Core.ServiceCatalog)));
        _all = list;
        Security.Clear(); foreach (var s in sec) Security.Add(s);
        Apply();
        Status = $"Служб: {_all.Count}, запущено: {_all.Count(s => s.Status == "Running")}.";
    }

    private void Apply()
    {
        Rows.Clear();
        var f = Filter.Trim();
        foreach (var r in _all.Where(r => f.Length == 0 || r.Name.Contains(f, StringComparison.OrdinalIgnoreCase) || r.DisplayName.Contains(f, StringComparison.OrdinalIgnoreCase)))
            Rows.Add(r);
    }
}

// ============================ Restore Center ============================
public sealed class RestoreRow
{
    public RestoreRow(ChangeRecord r) { Record = r; }
    public ChangeRecord Record { get; }
    public string When => Record.CreatedUtc.LocalDateTime.ToString("g");
    public string TweakId => Record.TweakId;
    public string Description => Record.Description;
    public string StatusText => Record.Status switch
    {
        ChangeStatus.Applied => "Применено",
        ChangeStatus.RolledBack => "Откачено",
        ChangeStatus.Failed => "Не применено (ошибка)",
        ChangeStatus.RollbackFailed => "Откат не завершён — требуется повтор",
        ChangeStatus.Pending => "Операция прервана — доступен откат",
        _ => "Не применено"
    };
    public string Backup => Record.RegFilePath ?? "в базе истории";
    public string Error => Record.ErrorMessage ?? "";
}

public sealed class RestoreCenterViewModel : PageViewModel
{
    private RestoreRow? _selected;

    public RestoreCenterViewModel(AppCore core, IDialogService dialogs) : base(core, dialogs)
    {
        RefreshCommand = Cmd(() => { Load(); return Task.CompletedTask; });
        RollbackCommand = Cmd(RollbackSelectedAsync, () => Selected is not null && IsRecoverable(Selected.Record.Status));
        RollbackRunCommand = Cmd(RollbackRunAsync, () => Selected?.Record.RunId is not null && Selected is not null && IsRecoverable(Selected.Record.Status));
        RollbackAllCommand = Cmd(RollbackAllAsync, () => Rows.Any(r => IsRecoverable(r.Record.Status)));
        OpenFolderCommand = new RelayCommand(() => OpenFolder(Core.Paths.Backups));
    }

    private static bool IsRecoverable(ChangeStatus status) =>
        status is ChangeStatus.Applied or ChangeStatus.Pending or ChangeStatus.RollbackFailed;

    public override string Title => "Restore Center";
    public override string Subtitle => "История изменений FrameForge и откат: по одному, по группе (профилю) или всё сразу";
    public ObservableCollection<RestoreRow> Rows { get; } = new();
    public RestoreRow? Selected { get => _selected; set => Set(ref _selected, value); }
    public ICommand RefreshCommand { get; }
    public ICommand RollbackCommand { get; }
    public ICommand RollbackRunCommand { get; }
    public ICommand RollbackAllCommand { get; }
    public ICommand OpenFolderCommand { get; }
    public string Note => "Откат восстанавливает значения, сохранённые ПЕРЕД изменением. Копии также лежат в виде .reg-файлов в папке резервных копий.";

    public override Task ActivateAsync() { Load(); return Task.CompletedTask; }

    private void Load()
    {
        Rows.Clear();
        foreach (var r in Core.Tweaks.History()) Rows.Add(new RestoreRow(r));
        Status = $"Записей: {Rows.Count}, требуют отката/проверки: {Rows.Count(r => IsRecoverable(r.Record.Status))}.";
    }

    private async Task RollbackSelectedAsync()
    {
        var rec = Selected!.Record;
        if (!Dialogs.Confirm("Подтверждение отката", $"Откатить «{rec.Description}»?", $"Будут восстановлены значения, сохранённые {rec.CreatedUtc.LocalDateTime:g}.", "ДА, ОТКАТИТЬ", "НЕТ, ОТМЕНИТЬ")) { Status = "Отменено."; return; }
        var r = await Core.Tweaks.RollbackAsync(rec.ChangeId, Confirmed);
        Status = r.Success ? "Откат выполнен." : "Откат не удался: " + r.Message;
        Load();
        if (r.Success && rec.RebootRequired) OfferReboot(true);
    }

    private async Task RollbackRunAsync()
    {
        var rec = Selected!.Record;
        var group = Rows.Where(x => x.Record.RunId == rec.RunId && IsRecoverable(x.Record.Status)).ToList();
        if (!Dialogs.Confirm("Откат группы изменений", $"Откатить {group.Count} изменений одной операции?",
                string.Join("\n", group.Select(g => "• " + g.Description)), "ДА, ОТКАТИТЬ", "НЕТ, ОТМЕНИТЬ")) { Status = "Отменено."; return; }
        var r = await Core.Tweaks.RollbackRunAsync(rec.RunId!, Confirmed);
        Status = r.Success ? "Группа откачена." : "Откат: " + r.Message;
        Load();
        OfferReboot(group.Any(g => g.Record.RebootRequired) && r.Success);
    }

    private async Task RollbackAllAsync()
    {
        var applied = Rows.Where(r => IsRecoverable(r.Record.Status)).ToList();
        if (!Dialogs.Confirm("Откат ВСЕХ изменений", $"Откатить все изменения FrameForge ({applied.Count})?",
                string.Join("\n", applied.Select(a => "• " + a.Description)) + "\n\nВсе настройки вернутся к значениям до первого вмешательства.", "ДА, ОТКАТИТЬ ВСЁ", "НЕТ, ОТМЕНИТЬ")) { Status = "Отменено."; return; }
        var r = await Core.Tweaks.RollbackAllAsync(Confirmed);
        Status = r.Success ? "Все изменения откачены." : "Откат: " + r.Message;
        Load();
        OfferReboot(applied.Any(a => a.Record.RebootRequired) && r.Success);
    }

    private static void OpenFolder(string path)
    {
        try { Directory.CreateDirectory(path); Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true }); } catch { }
    }
}

// ============================ Settings ============================
public sealed class SettingsViewModel : PageViewModel
{
    private string _refresh, _pm, _proc, _ping;
    private bool _suggest, _auto;
    private FrameForge.Benchmark.PresentMonStyle _style;

    public SettingsViewModel(AppCore core, IDialogService dialogs) : base(core, dialogs)
    {
        var s = core.Settings;
        _refresh = s.RefreshIntervalMs.ToString(); _pm = s.PresentMonPath; _proc = s.BenchmarkProcess; _ping = s.PingCount.ToString();
        _suggest = s.AutoSuggest; _auto = s.AutoApplyApproved; _style = s.PresentMonStyle;
        SaveCommand = Cmd(() => { Save(); return Task.CompletedTask; });
        BrowseCommand = new RelayCommand(() => { var p = Dialogs.PickOpenFile("PresentMon (*.exe)|*.exe"); if (p is not null) PresentMonPath = p; });
        OpenDataCommand = new RelayCommand(() => { try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Core.Paths.Root}\"") { UseShellExecute = true }); } catch { } });
    }

    public override string Title => "Settings";
    public override string Subtitle => "Параметры приложения. Всё хранится локально, телеметрии нет";
    public string RefreshMs { get => _refresh; set => Set(ref _refresh, value); }
    public string PresentMonPath { get => _pm; set => Set(ref _pm, value); }
    public string BenchProcess { get => _proc; set => Set(ref _proc, value); }
    public string PingCount { get => _ping; set => Set(ref _ping, value); }
    public bool AutoSuggest { get => _suggest; set => Set(ref _suggest, value); }
    public bool AutoApply { get => _auto; set => Set(ref _auto, value); }
    public FrameForge.Benchmark.PresentMonStyle Style { get => _style; set => Set(ref _style, value); }
    public Array Styles => Enum.GetValues(typeof(FrameForge.Benchmark.PresentMonStyle));
    public string DataFolder => Core.Paths.Root;
    public string AutoNote => "Автоприменение работает только для плана, который вы заранее одобрили в «Игровом режиме», и никогда не применяет настройки, требующие прав администратора.";
    public ICommand SaveCommand { get; }
    public ICommand BrowseCommand { get; }
    public ICommand OpenDataCommand { get; }

    private void Save()
    {
        if (!int.TryParse(RefreshMs, out var ms) || ms < 500 || ms > 10000) { Status = "Интервал обновления — от 500 до 10000 мс."; return; }
        if (!int.TryParse(PingCount, out var pc) || pc < 5 || pc > 100) { Status = "Число ping-запросов — от 5 до 100."; return; }
        var s = Core.Settings;
        s.RefreshIntervalMs = ms; s.PingCount = pc; s.PresentMonPath = PresentMonPath.Trim(); s.BenchmarkProcess = BenchProcess.Trim();
        s.AutoSuggest = AutoSuggest; s.AutoApplyApproved = AutoApply; s.PresentMonStyle = Style;
        Core.SaveSettings();
        Status = "Сохранено. Новый интервал мониторинга применится после перезапуска.";
    }
}

// ============================ Logs ============================
public sealed class LogsViewModel : PageViewModel
{
    private string _level = "Все";

    public LogsViewModel(AppCore core, IDialogService dialogs) : base(core, dialogs)
    {
        RefreshCommand = Cmd(() => { Load(); return Task.CompletedTask; });
        OpenFolderCommand = new RelayCommand(() => { try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Core.Paths.Logs}\"") { UseShellExecute = true }); } catch { } });
    }

    public override string Title => "Logs";
    public override string Subtitle => "Журнал действий и ошибок (хранится локально, пароли и токены вычищаются)";
    public ObservableCollection<LogEntry> Entries { get; } = new();
    public IReadOnlyList<string> Levels { get; } = new[] { "Все", "INFO", "WARN", "ERROR", "ACTION" };
    public string Level { get => _level; set { if (Set(ref _level, value)) Load(); } }
    public ICommand RefreshCommand { get; }
    public ICommand OpenFolderCommand { get; }

    public override Task ActivateAsync() { Load(); return Task.CompletedTask; }

    private void Load()
    {
        Entries.Clear();
        foreach (var e in Core.Log.ReadRecent(500, Level == "Все" ? null : Level)) Entries.Add(e);
        Status = $"Записей: {Entries.Count}.";
    }
}
