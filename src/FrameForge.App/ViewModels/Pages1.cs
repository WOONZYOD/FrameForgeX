using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using FrameForge.App.Infrastructure;
using FrameForge.Automation;
using FrameForge.Core;
using FrameForge.HardwareMonitoring;
using FrameForge.Logging;
using FrameForge.NetworkDiagnostics;
using FrameForge.ProcessManager;
using FrameForge.SystemScanner;
using FrameForge.Tweaks;

namespace FrameForge.App.ViewModels;

// ============================ Dashboard ============================
public sealed class DashboardViewModel : PageViewModel
{
    private readonly Queue<double> _cpuHist = new(), _gpuHist = new();
    private string _cpuName = "Сбор данных…", _gpuName = "", _ramText = "", _diskText = "", _netText = "", _cpuText = "н/д", _gpuText = "н/д",
        _cpuTemp = "н/д", _gpuTemp = "н/д", _ping = "Не измерялся. Нажмите «Проверить ping».", _profileState = "";
    private double _cpu, _gpu, _ramPct;
    private IReadOnlyList<double> _cpuSeries = Array.Empty<double>(), _gpuSeries = Array.Empty<double>();

    public DashboardViewModel(AppCore core, IDialogService dialogs) : base(core, dialogs)
    {
        core.HardwareUpdated += ShowHardware;
        core.Monitoring.SampleCollected += s => UI.Post(() => OnSample(s));
        RefreshCommand = Cmd(async () => { Status = "Сбор данных об оборудовании…"; await Core.EnsureHardwareAsync(true); Status = "Данные обновлены."; });
        PingCommand = Cmd(PingAsync);
    }

    public override string Title => "Dashboard";
    public override string Subtitle => "Состояние ПК в реальном времени";
    public string CpuName { get => _cpuName; set => Set(ref _cpuName, value); }
    public string GpuName { get => _gpuName; set => Set(ref _gpuName, value); }
    public string RamText { get => _ramText; set => Set(ref _ramText, value); }
    public string DiskText { get => _diskText; set => Set(ref _diskText, value); }
    public string NetText { get => _netText; set => Set(ref _netText, value); }
    public string CpuText { get => _cpuText; set => Set(ref _cpuText, value); }
    public string GpuText { get => _gpuText; set => Set(ref _gpuText, value); }
    public string CpuTemp { get => _cpuTemp; set => Set(ref _cpuTemp, value); }
    public string GpuTemp { get => _gpuTemp; set => Set(ref _gpuTemp, value); }
    public string PingText { get => _ping; set => Set(ref _ping, value); }
    public string ProfileState { get => _profileState; set => Set(ref _profileState, value); }
    public double Cpu { get => _cpu; set => Set(ref _cpu, value); }
    public double Gpu { get => _gpu; set => Set(ref _gpu, value); }
    public double RamPercent { get => _ramPct; set => Set(ref _ramPct, value); }
    public IReadOnlyList<double> CpuSeries { get => _cpuSeries; set => Set(ref _cpuSeries, value); }
    public IReadOnlyList<double> GpuSeries { get => _gpuSeries; set => Set(ref _gpuSeries, value); }
    public ObservableCollection<string> Advice { get; } = new();
    public ICommand RefreshCommand { get; }
    public ICommand PingCommand { get; }

    public override async Task ActivateAsync()
    {
        UpdateProfileState();
        if (Core.Hardware is null) { await Core.EnsureHardwareAsync(); }
        ShowHardware();
    }

    private void UpdateProfileState()
    {
        try
        {
            var applied = Core.Tweaks.History().Count(h => h.Status == BackupRestore.ChangeStatus.Applied);
            ProfileState = applied == 0 ? "Изменений FrameForge в системе нет" : $"Применено изменений FrameForge: {applied} (откат — в Центре восстановления)";
            if (Core.Gaming.IsActive) ProfileState += "; игровой режим АКТИВЕН";
        }
        catch (Exception ex) { ProfileState = "История недоступна: " + ex.Message; }
    }

    private void ShowHardware()
    {
        var hw = Core.Hardware; if (hw is null) return;
        CpuName = $"{hw.CpuName} — {hw.PhysicalCores} ядер / {hw.LogicalCores} потоков";
        GpuName = string.Join("; ", hw.Gpus.Select(g => $"{g.Name} ({StatsMath.Bytes(g.VramBytes)})"));
        RamText = $"Установлено {StatsMath.Bytes(hw.RamInstalledBytes)}, доступно Windows {StatsMath.Bytes(hw.RamUsableBytes)}";
        DiskText = string.Join("; ", hw.Volumes.Select(v => $"{v.Letter} свободно {StatsMath.Bytes(v.FreeBytes)} из {StatsMath.Bytes(v.SizeBytes)}"));
        var eth = hw.NetAdapters.FirstOrDefault(a => a.Status == "Up" && a.IsEthernet) ?? hw.NetAdapters.FirstOrDefault(a => a.Status == "Up");
        NetText = eth is null ? "Нет активного подключения" : $"{eth.Name}: {(eth.IsEthernet ? "Ethernet" : "Wi-Fi")}, {eth.SpeedBps / 1_000_000} Мбит/с, MTU {eth.Mtu?.ToString() ?? "н/д"}";
        Advice.Clear();
        foreach (var a in HardwareAdvisor.Analyze(hw)) Advice.Add($"{(a.Severity == AdviceSeverity.Warning ? "⚠ " : "ℹ ")}{a.Title}");
        UpdateProfileState();
    }

    private void OnSample(MonitorSample s)
    {
        if (s.CpuTotalPct is double c) { Cpu = c; CpuText = $"{c:0} %" + (s.CpuMhz is double f ? $", ≈{f:0} МГц" : ""); Push(_cpuHist, c); CpuSeries = _cpuHist.ToArray(); }
        if (s.GpuUtilPct is double g) { Gpu = g; GpuText = $"{g:0} %" + (s.GpuMemUsedMb is double m && s.GpuMemTotalMb is double t ? $", VRAM {m:0}/{t:0} МБ" : ""); Push(_gpuHist, g); GpuSeries = _gpuHist.ToArray(); }
        else if (GpuText == "н/д") GpuText = "н/д (nvidia-smi недоступен)";
        CpuTemp = s.CpuTempC is double ct ? $"{ct:0} °C — {s.CpuTempSource}" : "н/д (Windows не отдаёт температуру ядер CPU без драйвера оборудования)";
        GpuTemp = s.GpuTempC is double gt ? $"{gt:0} °C" : "н/д";
        if (s.RamUsedBytes is long u && s.RamTotalBytes is long tot && tot > 0) RamPercent = u * 100.0 / tot;
    }

    private static void Push(Queue<double> q, double v) { q.Enqueue(v); while (q.Count > 120) q.Dequeue(); }

    private async Task PingAsync()
    {
        var local = LocalNetwork.Detect();
        var targets = new List<PingTarget>();
        if (local.GatewayAddress is not null) targets.Add(new(local.GatewayAddress, TargetRole.Router, "Локальный роутер"));
        targets.Add(new("1.1.1.1", TargetRole.External, "Внешний узел 1.1.1.1"));
        var lines = new List<string>();
        foreach (var t in targets)
        {
            var r = await PingTester.RunAsync(t, 5, 1000, 150);
            lines.Add($"{t.Label} ({t.Host}): " + (r.AvgMs is double a ? $"{a:0.#} мс" : "нет ответа") + $", потери {r.LossPercent:0}%");
        }
        PingText = string.Join("   |   ", lines) + $"   [{DateTime.Now:HH:mm:ss}; это НЕ ping до серверов Fortnite]";
    }
}

// ============================ System Scanner ============================
public sealed class ScannerViewModel : PageViewModel
{
    private CancellationTokenSource? _cts;
    private ScanReport? _report;
    private ScanSection? _section;
    private double _progress;
    private string _progressText = "";

    public ScannerViewModel(AppCore core, IDialogService dialogs) : base(core, dialogs)
    {
        RunCommand = Cmd(RunAsync);
        CancelCommand = new RelayCommand(() => _cts?.Cancel());
        ExportTxtCommand = new RelayCommand(() => Export(ReportFormat.Txt));
        ExportJsonCommand = new RelayCommand(() => Export(ReportFormat.Json));
    }

    public override string Title => "System Scanner";
    public override string Subtitle => "Глубокое сканирование: приложения, процессы, службы, автозагрузка, задания, драйверы, соединения";
    public ObservableCollection<ScanSection> Sections { get; } = new();
    public ObservableCollection<ScanItem> Items { get; } = new();
    public double Progress { get => _progress; set => Set(ref _progress, value); }
    public string ProgressText { get => _progressText; set => Set(ref _progressText, value); }
    public ScanSection? SelectedSection
    {
        get => _section;
        set { if (Set(ref _section, value)) { Items.Clear(); if (value is not null) foreach (var i in value.Items.Take(5000)) Items.Add(i); } }
    }
    public ICommand RunCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand ExportTxtCommand { get; }
    public ICommand ExportJsonCommand { get; }

    private async Task RunAsync()
    {
        _cts = new CancellationTokenSource();
        Sections.Clear(); Items.Clear(); Progress = 0; Status = "Сканирование…";
        var progress = new Progress<ScanProgress>(p => { Progress = 100.0 * p.Step / Math.Max(1, p.TotalSteps); ProgressText = p.Message; });
        _report = await Core.Scanner.RunAsync(progress, _cts.Token);
        foreach (var s in _report.Sections) Sections.Add(s);
        SelectedSection = Sections.FirstOrDefault();
        Status = _report.Cancelled
            ? $"Сканирование отменено. Получено разделов: {Sections.Count} (отчёт неполный)."
            : $"Готово за {_report.Duration.TotalSeconds:0.0} с. Разделов: {Sections.Count}, с ошибками: {_report.ErrorCount}.";
    }

    private void Export(ReportFormat fmt)
    {
        if (_report is null) { Status = "Сначала выполните сканирование."; return; }
        var path = ReportExporter.Save(_report.ToDocument(AppCore.Version), Core.Paths.Reports, "scan", fmt);
        Status = "Отчёт сохранён: " + path;
    }
}

// ============================ Background Killer ============================
public sealed class AppGroupRow : ObservableObject
{
    private bool _selected;
    public AppGroupRow(AppGroup g) { Group = g; }
    public AppGroup Group { get; }
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }
    public bool CanSelect => Group.IsClosable;
    public string Name => Group.DisplayName;
    public string CategoryText => Group.Category switch
    {
        ProcessCategory.WindowsSystem => "Windows System", ProcessCategory.Driver => "Driver", ProcessCategory.Security => "Security",
        ProcessCategory.Gaming => "Gaming", ProcessCategory.UserApplication => "User Application",
        ProcessCategory.BackgroundApplication => "Background Application", _ => "Unknown"
    };
    public int ProcessCount => Group.Processes.Count;
    public string MemoryText => StatsMath.Bytes(Group.TotalWorkingSetBytes);
    public string CpuText => Group.TotalCpuPercent.ToString("0.0", CultureInfo.InvariantCulture) + " %";
    public string NetText => Group.ConnectionCount + " TCP";
    public string AutostartText => Group.IsAutostart ? "Да" : "Нет";
    public string WindowText => Group.HasWindow ? "Окно открыто" : "Фоновый";
    public string SafetyText => Group.Safety switch { CloseSafety.Safe => "Безопасно", CloseSafety.SafeWithWarning => "С предупреждением", _ => "Не закрывается" };
    public string WhatHappens => Group.WhatHappensOnClose;
}

public sealed class StartupRow
{
    public StartupRow(StartupEntry e) { Entry = e; }
    public StartupEntry Entry { get; }
    public string Name => Entry.Name;
    public string Command => Entry.Command;
    public string SourceText => Entry.Location;
    public string StateText => Entry.Enabled ? "Включено" : "Отключено";
}

public sealed class BackgroundKillerViewModel : PageViewModel
{
    private bool _showSystem, _force;
    private StartupRow? _startup;

    public BackgroundKillerViewModel(AppCore core, IDialogService dialogs) : base(core, dialogs)
    {
        RefreshCommand = Cmd(RefreshAsync);
        CloseCommand = Cmd(CloseSelectedAsync);
        DisableStartupCommand = Cmd(DisableStartupAsync);
        RelaunchCommand = Cmd(RelaunchAsync);
    }

    public override string Title => "Background Killer";
    public override string Subtitle => "Пользовательские фоновые приложения. Системные процессы, драйверы, антивирус и компоненты игры не закрываются.";
    public ObservableCollection<AppGroupRow> Rows { get; } = new();
    public ObservableCollection<StartupRow> StartupRows { get; } = new();
    public ObservableCollection<string> ClosedList { get; } = new();
    public bool ShowSystem { get => _showSystem; set { if (Set(ref _showSystem, value)) _ = RefreshAsyncSafe(); } }
    public bool ForceClose { get => _force; set => Set(ref _force, value); }
    public StartupRow? SelectedStartup { get => _startup; set => Set(ref _startup, value); }
    public ICommand RefreshCommand { get; }
    public ICommand CloseCommand { get; }
    public ICommand DisableStartupCommand { get; }
    public ICommand RelaunchCommand { get; }

    public override Task ActivateAsync() => RefreshAsyncSafe();

    private async Task RefreshAsyncSafe()
    {
        try { IsBusy = true; await RefreshAsync(); } catch (Exception ex) { Status = "Ошибка: " + ex.Message; Core.Log.Error(Title, "Ошибка обновления", ex); } finally { IsBusy = false; }
    }

    private async Task RefreshAsync()
    {
        Status = "Сканирование процессов…";
        var (groups, startup) = await Task.Run(async () =>
        {
            Core.Processes.Capture();
            await Task.Delay(900);
            var procs = Core.Processes.Capture();
            var startupEntries = StartupInventory.Enumerate(Core.Registry,
                Environment.GetFolderPath(Environment.SpecialFolder.Startup), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup));
            var counts = new Dictionary<int, int>();
            try { foreach (var c in Core.Connections.GetTcpConnections()) counts[c.Pid] = counts.GetValueOrDefault(c.Pid) + 1; } catch { }
            var g = AppGrouper.Group(procs, startupEntries, Environment.ProcessId);
            foreach (var x in g) x.ConnectionCount = x.Processes.Sum(p => counts.GetValueOrDefault(p.Pid));
            return (g, startupEntries);
        });
        Rows.Clear();
        foreach (var g in groups.Where(g => ShowSystem || g.Category != ProcessCategory.WindowsSystem)) Rows.Add(new AppGroupRow(g));
        StartupRows.Clear();
        foreach (var s in startup) StartupRows.Add(new StartupRow(s));
        ClosedList.Clear();
        foreach (var c in Core.ClosedStore.Load()) ClosedList.Add($"{c.Name} — закрыто {c.ClosedUtc.LocalDateTime:g}");
        Status = $"Групп приложений: {Rows.Count}; элементов автозагрузки: {StartupRows.Count}.";
    }

    private async Task CloseSelectedAsync()
    {
        var sel = Rows.Where(r => r.IsSelected && r.Group.IsClosable).Select(r => r.Group).ToList();
        if (sel.Count == 0) { Status = "Отметьте закрываемые приложения галочками."; return; }
        var details = string.Join("\n\n", sel.Select(g => $"• {g.DisplayName} — {g.Processes.Count} проц., {StatsMath.Bytes(g.TotalWorkingSetBytes)}\n  Что произойдёт: {g.WhatHappensOnClose}"))
            + $"\n\nРежим: {(ForceClose ? "ПРИНУДИТЕЛЬНО, если приложение не закроется само (возможна потеря несохранённых данных)" : "мягкое закрытие (как кнопка «Закрыть»; приложения в трее могут остаться)")}."
            + "\nСписок закрытых приложений будет сохранён, чтобы их можно было запустить снова.";
        if (!Dialogs.Confirm("Закрыть приложения", $"Закрыть выбранные приложения ({sel.Count})?", details, "ДА, ЗАКРЫТЬ", "НЕТ, ОТМЕНИТЬ")) { Status = "Отменено."; return; }
        Status = "Закрытие…";
        var rep = await Core.Closer.CloseAsync(sel, new CloseOptions(ForceClose, TimeSpan.FromSeconds(6)), Confirmed);
        if (rep.ClosedApps.Count > 0) Core.ClosedStore.Save(rep.ClosedApps);
        Status = string.Join("; ", rep.Groups.Select(g => $"{g.GroupName}: закрыто {g.Closed}" + (g.StillRunning > 0 ? $", осталось {g.StillRunning}" : "") + (g.Note is null ? "" : $" ({g.Note})")));
        await RefreshAsync();
    }

    private async Task DisableStartupAsync()
    {
        var row = SelectedStartup;
        if (row is null) { Status = "Выберите элемент автозагрузки в таблице."; return; }
        if (!row.Entry.Enabled) { Status = "Элемент уже отключён."; return; }
        var def = TweakFactories.DisableStartup(row.Entry);
        var ev = Core.Tweaks.Evaluate(def);
        if (!Dialogs.Confirm("Отключить автозагрузку", "Вы действительно хотите применить эту настройку?", ConfirmTexts.ForTweak(def, ev))) { Status = "Отменено."; return; }
        var r = await Core.Tweaks.ApplyAsync(def, Confirmed);
        Status = r.Message;
        await RefreshAsync();
    }

    private async Task RelaunchAsync()
    {
        var apps = Core.ClosedStore.Load();
        if (apps.Count == 0) { Status = "Нет сохранённого списка закрытых приложений."; return; }
        if (!Dialogs.Confirm("Запустить приложения снова", $"Запустить закрытые ранее приложения ({apps.Count})?", string.Join("\n", apps.Select(a => "• " + a.Name + "\n  " + a.ExePath)), "ДА, ЗАПУСТИТЬ", "НЕТ, ОТМЕНИТЬ")) return;
        var res = await Task.Run(() => Relauncher.Relaunch(apps, new ShellProcessLauncher(), Core.Log));
        Core.ClosedStore.Clear();
        Status = string.Join("; ", res.Select(r => $"{r.App.Name}: {r.Result.Message}"));
        await RefreshAsync();
    }
}

// ============================ Gaming Mode ============================
public sealed class GamingModeViewModel : PageViewModel
{
    private TweakProfile _profile = TweakProfiles.All[1];
    private bool _includeApps = true, _restore = true, _relaunch = true, _force, _active;
    private GamingSession? _session;
    private GamingPlan? _plan;
    private string _planText = "";

    public GamingModeViewModel(AppCore core, IDialogService dialogs) : base(core, dialogs)
    {
        ScanCommand = Cmd(ScanAsync);
        PreviewCommand = Cmd(async () => { await Task.Yield(); PlanText = string.Join("\n", Core.Gaming.Describe(BuildPlan())); });
        StartCommand = Cmd(StartAsync, () => !_active);
        EndCommand = Cmd(EndAsync, () => _active);
        ApproveCommand = Cmd(ApproveAsync);
    }

    public override string Title => "Gaming Mode";
    public override string Subtitle => "Extreme Gaming Mode: вы видите и подтверждаете каждое изменение; после игры всё возвращается";
    public IReadOnlyList<TweakProfile> Profiles => TweakProfiles.All;
    public TweakProfile SelectedProfile { get => _profile; set => Set(ref _profile, value); }
    public bool IncludeApps { get => _includeApps; set => Set(ref _includeApps, value); }
    public bool RestoreAfter { get => _restore; set => Set(ref _restore, value); }
    public bool RelaunchAfter { get => _relaunch; set => Set(ref _relaunch, value); }
    public bool ForceClose { get => _force; set => Set(ref _force, value); }
    public bool IsActive { get => _active; private set { Set(ref _active, value); Raise(nameof(StateText)); } }
    public string StateText => IsActive ? "ИГРОВОЙ РЕЖИМ АКТИВЕН" : "Игровой режим не запущен";
    public string PlanText { get => _planText; set => Set(ref _planText, value); }
    public ObservableCollection<AppGroupRow> Candidates { get; } = new();
    public ObservableCollection<string> SessionLog { get; } = new();
    public ICommand ScanCommand { get; }
    public ICommand PreviewCommand { get; }
    public ICommand StartCommand { get; }
    public ICommand EndCommand { get; }
    public ICommand ApproveCommand { get; }

    public override Task ActivateAsync() => Candidates.Count == 0 ? ScanSafe() : Task.CompletedTask;
    private async Task ScanSafe() { try { IsBusy = true; await ScanAsync(); } catch (Exception ex) { Status = "Ошибка: " + ex.Message; } finally { IsBusy = false; } }

    private async Task<List<AppGroup>> FindCandidatesAsync()
    {
        return await Task.Run(async () =>
        {
            Core.Processes.Capture(); await Task.Delay(900);
            var procs = Core.Processes.Capture();
            var startup = StartupInventory.Enumerate(Core.Registry, Environment.GetFolderPath(Environment.SpecialFolder.Startup), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup));
            return AppGrouper.Group(procs, startup, Environment.ProcessId)
                .Where(g => g.IsClosable && g.Category is ProcessCategory.UserApplication or ProcessCategory.BackgroundApplication or ProcessCategory.Gaming)
                .ToList();
        });
    }

    private async Task ScanAsync()
    {
        Status = "Поиск приложений, создающих заметную нагрузку…";
        var groups = await FindCandidatesAsync();
        Candidates.Clear();
        foreach (var g in groups)
        {
            var heavy = g.TotalWorkingSetBytes > 200L * 1024 * 1024 || g.TotalCpuPercent > 3;
            Candidates.Add(new AppGroupRow(g) { IsSelected = heavy });
        }
        Status = $"Закрываемых приложений найдено: {Candidates.Count}. Отмечены те, что используют >200 МБ ОЗУ или >3% CPU.";
    }

    private GamingPlan BuildPlan()
    {
        var tweaks = SelectedProfile.TweakIds.Select(TweakCatalog.Find).Where(t => t is not null).Select(t => t!).ToList();
        var exe = Core.FortniteExe;
        if (exe is not null) tweaks.Add(TweakFactories.GpuPreferenceFor(exe, "Fortnite"));
        var apps = IncludeApps ? Candidates.Where(c => c.IsSelected).Select(c => c.Group).ToList() : new List<AppGroup>();
        return new GamingPlan(tweaks, apps, RelaunchAfter, RestoreAfter, ForceClose);
    }

    private async Task StartAsync()
    {
        var plan = BuildPlan();
        if (!Dialogs.Confirm("Запустить игровой режим", "Вы действительно хотите применить эти изменения?", string.Join("\n", Core.Gaming.Describe(plan)))) { Status = "Отменено."; return; }
        SessionLog.Clear();
        var progress = new Progress<string>(m => Status = m);
        var r = await Core.Gaming.StartAsync(plan, Confirmed, Core.Elevation.IsAdministrator, progress);
        Status = r.Message;
        if (r.Success && r.Value is not null)
        {
            _session = r.Value; _plan = plan; IsActive = true;
            foreach (var l in r.Value.Log) SessionLog.Add(l);
            OfferReboot(r.Value.RebootRequired);
        }
    }

    public async Task StartApprovedAsync(ApprovedPlan approved)
    {
        try
        {
            var tweaks = approved.TweakIds.Select(TweakCatalog.Find).Where(t => t is not null && t.Rights == RequiredRights.User).Select(t => t!).ToList();
            var groups = (await FindCandidatesAsync()).Where(g => approved.AppGroupIds.Contains(g.Id)).ToList();
            var plan = new GamingPlan(tweaks, groups, true, true, false);
            var r = await Core.Gaming.StartAsync(plan, new UserConfirmation(true, "pre-approved:" + approved.ApprovedUtc.ToString("o")), false, null);
            Status = r.Message;
            if (r.Success && r.Value is not null) { _session = r.Value; _plan = plan; IsActive = true; SessionLog.Clear(); foreach (var l in r.Value.Log) SessionLog.Add(l); }
        }
        catch (Exception ex) { Core.Log.Error("Automation", "Ошибка применения одобренного плана", ex); Status = "Ошибка: " + ex.Message; }
    }

    private async Task EndAsync()
    {
        if (_session is null || _plan is null) return;
        if (!Dialogs.Confirm("Завершить игровой режим", "Завершить игровой режим и выполнить восстановление?", string.Join("\n", Core.Gaming.Describe(_plan)), "ДА, ЗАВЕРШИТЬ", "НЕТ, ОТМЕНИТЬ")) return;
        var r = await Core.Gaming.EndAsync(_session, _plan, Confirmed);
        Status = r.Message;
        if (r.Success && r.Value is not null)
        {
            var txt = ReportExporter.Save(r.Value, Core.Paths.Reports, "gaming-session", ReportFormat.Txt);
            ReportExporter.Save(r.Value, Core.Paths.Reports, "gaming-session", ReportFormat.Json);
            SessionLog.Clear(); foreach (var s in r.Value.Sections) foreach (var l in s.Lines) SessionLog.Add(l);
            Status = "Игровой режим завершён. Отчёт: " + txt;
            _session = null; _plan = null; IsActive = false;
        }
    }

    private async Task ApproveAsync()
    {
        var plan = BuildPlan();
        var safe = plan.Tweaks.Where(t => t.Rights == RequiredRights.User && t.Kind != TweakKind.Inspect).ToList();
        var text = "Автоматика сможет при запуске Fortnite применять этот план БЕЗ повторного вопроса:\n" +
                   string.Join("\n", safe.Select(t => "• " + t.Title)) + "\n" + string.Join("\n", plan.AppsToClose.Select(a => "• закрыть: " + a.DisplayName)) +
                   "\n\nНастройки, требующие прав администратора, автоматически НЕ применяются. Отключить можно в «Настройках».";
        if (!Dialogs.Confirm("Одобрить план для автоматики", "Разрешить автоматическое применение этого плана?", text, "ДА, РАЗРЕШИТЬ", "НЕТ, ОТМЕНИТЬ")) return;
        Core.ApprovedPlans.Save(new ApprovedPlan(DateTimeOffset.Now, safe.Select(t => t.Id).ToArray(), plan.AppsToClose.Select(a => a.Id).ToArray(), true));
        Core.Settings.AutoApplyApproved = true; Core.SaveSettings();
        Status = "План одобрен для автоматики. Отключение: Настройки → «Автоприменение одобренного плана».";
        await Task.CompletedTask;
    }
}
