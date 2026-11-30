using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using FrameForge.App.Infrastructure;
using FrameForge.Benchmark;
using FrameForge.Core;
using FrameForge.FortniteIntegration;
using FrameForge.HardwareMonitoring;
using FrameForge.NetworkDiagnostics;

namespace FrameForge.App.ViewModels;

// ============================ Network Lab ============================
public sealed class NetworkLabViewModel : TweakListViewModel
{
    private string _host = "1.1.1.1";
    private string _mtuText = "";
    private string _summary = "Проверки не запускались.";

    public NetworkLabViewModel(AppCore core, IDialogService dialogs) : base(core, dialogs, TweakCategory.Network)
    {
        PingCommand = Cmd(PingAsync);
        TraceCommand = Cmd(TraceAsync);
        DnsCommand = Cmd(DnsAsync);
        MtuCommand = Cmd(MtuAsync);
    }

    public override string Title => "Network Lab";
    public override string Subtitle => "Ping, jitter, потери, traceroute, DNS, MTU. Измеряется канал до выбранных узлов, а не серверы Fortnite";
    public string Host { get => _host; set => Set(ref _host, value); }
    public string MtuText { get => _mtuText; set => Set(ref _mtuText, value); }
    public string Summary { get => _summary; set => Set(ref _summary, value); }
    public ObservableCollection<PingStats> PingResults { get; } = new();
    public ObservableCollection<TraceHop> Hops { get; } = new();
    public ObservableCollection<DnsResult> DnsResults { get; } = new();
    public ObservableCollection<string> Lines { get; } = new();
    public ICommand PingCommand { get; }
    public ICommand TraceCommand { get; }
    public ICommand DnsCommand { get; }
    public ICommand MtuCommand { get; }

    public override Task ActivateAsync()
    {
        Lines.Clear();
        var hw = Core.Hardware;
        if (hw is not null)
            foreach (var a in hw.NetAdapters.Where(a => a.Status == "Up"))
                Lines.Add($"{a.Name}: {(a.IsEthernet ? "Ethernet" : "Wi-Fi/другое")}, {a.SpeedBps / 1_000_000} Мбит/с, MTU {a.Mtu?.ToString() ?? "н/д"}, DNS: {string.Join(", ", a.DnsServers)}, драйвер {a.DriverVersion ?? "н/д"}");
        var s = Core.Monitoring.Latest;
        if (s?.NetRxBps is double rx && s.NetTxBps is double tx) Lines.Add($"Трафик сейчас: ↓ {rx * 8 / 1e6:0.0} Мбит/с, ↑ {tx * 8 / 1e6:0.0} Мбит/с");
        return base.ActivateAsync();
    }

    private async Task PingAsync()
    {
        PingResults.Clear();
        var local = LocalNetwork.Detect();
        var targets = LocalNetwork.DefaultTargets(local).ToList();
        if (!string.IsNullOrWhiteSpace(Host) && targets.All(t => t.Host != Host.Trim())) targets.Add(new(Host.Trim(), TargetRole.Custom, "Пользовательский узел"));
        var count = Math.Clamp(Core.Settings.PingCount, 5, 100);
        foreach (var t in targets)
        {
            Status = $"Ping {t.Label} ({t.Host})…";
            PingResults.Add(await PingTester.RunAsync(t, count, 1000, 200));
        }
        Summary = Interpret();
        Status = "Готово.";
    }

    private string Interpret()
    {
        var router = PingResults.FirstOrDefault(p => p.Role == TargetRole.Router);
        var ext = PingResults.Where(p => p.Role == TargetRole.External && p.AvgMs.HasValue).ToList();
        var notes = new List<string>();
        if (router is { LossPercent: > 0 }) notes.Add($"Потери до роутера {router.LossPercent:0}% — проблема, вероятно, в локальной сети (Wi-Fi, кабель, роутер).");
        if (router?.AvgMs is double r && r > 10) notes.Add($"Ping до роутера {r:0.#} мс выше обычного для кабеля — проверьте Wi-Fi/нагрузку на сеть.");
        if (router?.JitterMs is double j && j > 5) notes.Add($"Jitter до роутера {j:0.#} мс — возможна конкуренция за канал.");
        if (ext.Count > 0 && router?.AvgMs is double rr && ext.Average(e => e.AvgMs!.Value) - rr > 60) notes.Add("Основная задержка набирается за пределами роутера (у провайдера или маршрута).");
        if (notes.Count == 0) notes.Add("Явных проблем по этим узлам не видно. Ping до игровых серверов Fortnite может отличаться.");
        return string.Join(" ", notes);
    }

    private async Task TraceAsync()
    {
        Hops.Clear(); Status = "Traceroute…";
        foreach (var h in await Traceroute.RunAsync(Host.Trim())) Hops.Add(h);
        Status = $"Traceroute завершён: {Hops.Count} прыжков.";
    }

    private async Task DnsAsync()
    {
        DnsResults.Clear(); Status = "Сравнение DNS-серверов…";
        var local = LocalNetwork.Detect();
        foreach (var d in local.DnsServers.Take(2)) DnsResults.Add(await DnsBenchmark.RunAsync(d, "DNS адаптера", LocalNetwork.DnsBenchDomains));
        foreach (var s in LocalNetwork.DnsBenchServers) DnsResults.Add(await DnsBenchmark.RunAsync(s, "Публичный", LocalNetwork.DnsBenchDomains));
        Status = "Готово. DNS влияет на загрузку страниц и вход в игру, но не на ping в матче. Смена DNS здесь не выполняется автоматически.";
    }

    private async Task MtuAsync()
    {
        Status = "Определение MTU пути…";
        var r = await MtuProbe.RunAsync(Host.Trim());
        MtuText = r.PathMtu is int m ? $"MTU пути до {r.Host}: {m} (макс. payload {r.MaxPayload}). {r.Note}" : $"Не удалось определить: {r.Note}";
        Status = "Готово.";
    }
}

// ============================ Fortnite Lab ============================
public sealed class FortniteLabViewModel : PageViewModel
{
    private FortniteProfile? _profile;
    private FortnitePlan? _plan;
    private FortniteBackup? _backup;
    private string _fpsLimit = "";
    private string _info = "";

    public FortniteLabViewModel(AppCore core, IDialogService dialogs) : base(core, dialogs)
    {
        PreviewCommand = Cmd(() => { Preview(); return Task.CompletedTask; }, () => SelectedProfile is not null);
        ApplyCommand = Cmd(() => { Apply(); return Task.CompletedTask; }, () => _plan is { ChangeCount: > 0 });
        RestoreCommand = Cmd(() => { Restore(); return Task.CompletedTask; }, () => SelectedBackup is not null);
        SelectedProfile = Profiles.FirstOrDefault();
    }

    public override string Title => "Fortnite Lab";
    public override string Subtitle => "Профили GameUserSettings.ini: изменяются только существующие ключи, с резервной копией и откатом";
    public IReadOnlyList<FortniteProfile> Profiles => FortniteProfiles.All.Concat(new[] { PotatoMaximumFpsProfile.Create() }).ToArray();
    public ObservableCollection<FortnitePlanItem> PlanItems { get; } = new();
    public ObservableCollection<FortniteBackup> Backups { get; } = new();
    public string FpsLimit { get => _fpsLimit; set => Set(ref _fpsLimit, value); }
    public string Info { get => _info; set => Set(ref _info, value); }
    public FortniteProfile? SelectedProfile { get => _profile; set { if (Set(ref _profile, value)) { _plan = null; PlanItems.Clear(); } } }
    public FortniteBackup? SelectedBackup { get => _backup; set => Set(ref _backup, value); }
    public string InGameNote => "Эти параметры меняются только в самой игре: " + string.Join(", ", FortniteProfiles.InGameOnly) + ".";
    public ICommand PreviewCommand { get; }
    public ICommand ApplyCommand { get; }
    public ICommand RestoreCommand { get; }

    public override Task ActivateAsync()
    {
        var s = Core.Fortnite;
        Info = s.ConfigExists
            ? $"Файл настроек: {s.ConfigPath}" + (FortniteLocator.IsGameRunning() ? "\nИгра запущена — для применения её нужно закрыть." : "")
            : $"Файл настроек не найден: {s.ConfigPath}. Запустите Fortnite хотя бы раз, затем вернитесь сюда.";
        ReloadBackups();
        return Task.CompletedTask;
    }

    private void ReloadBackups()
    {
        Backups.Clear();
        foreach (var b in Core.Fortnite.ListBackups().OrderByDescending(b => b.CreatedUtc)) Backups.Add(b);
    }

    private void Preview()
    {
        double? limit = null;
        if (!string.IsNullOrWhiteSpace(FpsLimit))
        {
            if (!double.TryParse(FpsLimit.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || v < 0) { Status = "Лимит FPS должен быть числом (0 — без лимита)."; return; }
            limit = v;
        }
        _plan = Core.Fortnite.Preview(SelectedProfile!, limit);
        PlanItems.Clear();
        foreach (var i in _plan.Items) PlanItems.Add(i);
        Status = _plan.Problem is { } p ? p : $"Будет изменено ключей: {_plan.ChangeCount}. Отсутствующих в файле (не будут созданы): {_plan.Missing.Count}.";
    }

    private void Apply()
    {
        if (_plan is null) return;
        if (FortniteLocator.IsGameRunning()) { Status = "Закройте Fortnite перед применением: запущенная игра перезапишет файл."; return; }
        var details = $"ФАЙЛ: {_plan.ConfigPath}\nПРОФИЛЬ: {_plan.Profile.Name}\n{_plan.Profile.Tradeoffs}\n\nИЗМЕНЕНИЯ:\n" +
                      string.Join("\n", _plan.Items.Where(i => i.Changes).Select(i => $"• {i.Key}: {i.Current} → {i.Proposed}  ({i.Meaning})")) +
                      (_plan.Missing.Count > 0 ? "\n\nНЕ НАЙДЕНЫ в файле (не создаются): " + string.Join(", ", _plan.Missing.Select(m => m.Key)) : "") +
                      "\n\nРЕЗЕРВНАЯ КОПИЯ файла будет создана перед записью. Откат — кнопка «Восстановить» ниже.";
        if (!Dialogs.Confirm("Подтверждение изменения настроек Fortnite", "Применить профиль к GameUserSettings.ini?", details)) { Status = "Отменено пользователем."; return; }
        var r = Core.Fortnite.Apply(_plan, Confirmed);
        Status = r.Success ? "Применено. Копия: " + r.Value?.FilePath : "Не применено: " + r.Message;
        ReloadBackups();
    }

    private void Restore()
    {
        var b = SelectedBackup; if (b is null) return;
        if (FortniteLocator.IsGameRunning()) { Status = "Закройте Fortnite перед восстановлением."; return; }
        if (!Dialogs.Confirm("Подтверждение восстановления", "Восстановить файл настроек из копии?", $"Копия: {b.Label}\nСоздана: {b.CreatedUtc.LocalDateTime:g}\nТекущий файл будет заменён.", "ДА, ВОССТАНОВИТЬ", "НЕТ, ОТМЕНИТЬ"))
        { Status = "Отменено пользователем."; return; }
        var r = Core.Fortnite.Restore(b, Confirmed);
        Status = r.Success ? "Файл восстановлен из копии." : "Не удалось восстановить: " + r.Message;
        ReloadBackups();
    }
}

// ============================ Benchmark ============================
public sealed class BenchmarkViewModel : PageViewModel
{
    private CancellationTokenSource? _cts;
    private string _label = "Замер 1", _scene = "", _resolution = "", _render = "", _fpsLimit = "", _profileName = "", _duration = "60";
    private string _result = "Замеров ещё нет.", _compareText = "";
    private BenchmarkRun? _a, _b;

    public BenchmarkViewModel(AppCore core, IDialogService dialogs) : base(core, dialogs)
    {
        RunCommand = Cmd(RunAsync);
        CancelCommand = new RelayCommand(() => _cts?.Cancel());
        ImportCommand = Cmd(() => { Import(); return Task.CompletedTask; });
        CompareCommand = Cmd(() => { Compare(); return Task.CompletedTask; }, () => SelectedA is not null && SelectedB is not null);
        DeleteCommand = Cmd(() => { Delete(); return Task.CompletedTask; }, () => SelectedA is not null);
    }

    public override string Title => "Benchmark";
    public override string Subtitle => "Запись кадров через PresentMon: AVG, 1% / 0.1% Low, frametime, статтеры, сравнение до/после";
    public string Label { get => _label; set => Set(ref _label, value); }
    public string Scene { get => _scene; set => Set(ref _scene, value); }
    public string Resolution { get => _resolution; set => Set(ref _resolution, value); }
    public string RenderMode { get => _render; set => Set(ref _render, value); }
    public string FpsLimit { get => _fpsLimit; set => Set(ref _fpsLimit, value); }
    public string ProfileName { get => _profileName; set => Set(ref _profileName, value); }
    public string DurationSec { get => _duration; set => Set(ref _duration, value); }
    public string ResultText { get => _result; set => Set(ref _result, value); }
    public string CompareText { get => _compareText; set => Set(ref _compareText, value); }
    public ObservableCollection<BenchmarkRun> Runs { get; } = new();
    public ObservableCollection<MetricDelta> Deltas { get; } = new();
    public BenchmarkRun? SelectedA { get => _a; set => Set(ref _a, value); }
    public BenchmarkRun? SelectedB { get => _b; set => Set(ref _b, value); }
    public string Hint => "Условия замеров должны совпадать (одна сцена, разрешение, режим, лимит FPS). Разница меньше " + BenchmarkComparison.NoisePercent + "% считается шумом. Нужен PresentMon: путь указывается в «Настройках».";
    public ICommand RunCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand ImportCommand { get; }
    public ICommand CompareCommand { get; }
    public ICommand DeleteCommand { get; }

    public override Task ActivateAsync() { Reload(); return Task.CompletedTask; }

    private void Reload()
    {
        Runs.Clear();
        foreach (var r in Core.Benchmarks.List().OrderByDescending(r => r.At)) Runs.Add(r);
    }

    private BenchmarkConditions Conditions(int seconds) => new(Scene.Trim(), Resolution.Trim(), RenderMode.Trim(), FpsLimit.Trim(), ProfileName.Trim(), seconds);

    private async Task RunAsync()
    {
        if (!int.TryParse(DurationSec, out var seconds) || seconds < 10 || seconds > 600) { Status = "Длительность — от 10 до 600 секунд."; return; }
        var exe = Core.Settings.PresentMonPath;
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe)) { Status = "Укажите путь к PresentMon в разделе «Настройки». Без него кадры записать нельзя — значения не выдумываются."; return; }
        var proc = Core.Settings.BenchmarkProcess;
        if (!Dialogs.Confirm("Запуск записи кадров", "Запустить PresentMon и записать кадры?",
                $"Процесс: {proc}\nДлительность: {seconds} с\nPresentMon: {exe}\n\nЗапустите игру и сцену для замера СЕЙЧАС. Запись только читает данные презентации кадров, настройки системы не меняются. CSV сохраняется локально.",
                "ДА, НАЧАТЬ ЗАПИСЬ", "НЕТ, ОТМЕНИТЬ")) { Status = "Отменено."; return; }

        var id = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var csv = Path.Combine(Core.Paths.Benchmarks, $"frames-{id}.csv");
        _cts = new CancellationTokenSource();
        var started = DateTimeOffset.Now;
        Status = $"Идёт запись ({seconds} с)…";
        var run = await PresentMonRunner.RunAsync(exe, Core.Settings.PresentMonStyle, proc, csv, seconds, _cts.Token);
        if (!run.Success) { Status = "PresentMon: " + run.Message; return; }
        Finish(id, csv, seconds, started, includeLiveMonitoring: true);
    }

    private void Import()
    {
        var path = Dialogs.PickOpenFile("CSV PresentMon (*.csv)|*.csv");
        if (path is null) return;
        var seconds = int.TryParse(DurationSec, out var s) ? s : 0;
        Finish(DateTime.Now.ToString("yyyyMMdd-HHmmss"), path, seconds, DateTimeOffset.Now, includeLiveMonitoring: false);
    }

    private void Finish(string id, string csv, int seconds, DateTimeOffset started, bool includeLiveMonitoring)
    {
        var parsed = PresentMonCsv.ParseFile(csv, Core.Settings.BenchmarkProcess);
        if (!parsed.Success || parsed.Value is null) { Status = "CSV не прочитан: " + parsed.Message; return; }
        var stats = FrameAnalyzer.Analyze(parsed.Value);
        if (stats is null) { Status = "Слишком мало кадров для анализа."; return; }
        var ended = DateTimeOffset.Now;
        var window = includeLiveMonitoring
            ? Core.Monitoring.History.Where(x => x.Time >= started && x.Time <= ended).ToList()
            : new List<MonitorSample>();
        ResourceUsage? res = null;
        if (window.Count > 0)
        {
            var sum = SessionSummary.From(window);
            res = new ResourceUsage(sum.CpuAvg, sum.GpuAvg, sum.RamUsedAvg is long m ? m / 1048576.0 : null, sum.VramUsedPeakMb);
        }
        var runRec = new BenchmarkRun(id, Label, DateTimeOffset.Now, Conditions(seconds), stats, res, csv);
        Core.Benchmarks.Save(runRec);
        ResultText = $"{Label}: кадров {stats.Frames}, средний FPS {stats.AvgFps:0.0}, 1% Low {stats.Low1Fps:0.0}, 0.1% Low {stats.Low01Fps:0.0}, медиана frametime {stats.MedianFrameTimeMs:0.00} мс, " +
                     $"P99 {stats.P99FrameTimeMs:0.00} мс, ровность (среднее |Δ|) {stats.PacingMeanAbsDiffMs:0.00} мс, статтеров {stats.StutterCount}.";
        Status = "Замер сохранён.";
        Reload();
    }

    private void Compare()
    {
        Deltas.Clear();
        var r = BenchmarkComparison.Compare(SelectedA, SelectedB);
        foreach (var m in r.Metrics) Deltas.Add(m);
        CompareText = r.Warnings.Count == 0 ? "Условия замеров совпадают." : "ВНИМАНИЕ: " + string.Join(" ", r.Warnings);
        Status = "Сравнение: A = «до», B = «после». Результат относится только к этим двум замерам.";
    }

    private void Delete()
    {
        if (SelectedA is null) return;
        if (!Dialogs.Confirm("Удаление замера", $"Удалить замер «{SelectedA.Label}»?", "Файл результата будет удалён безвозвратно. CSV с кадрами останется на диске.", "ДА, УДАЛИТЬ", "НЕТ, ОТМЕНИТЬ")) return;
        Core.Benchmarks.Delete(SelectedA.Id);
        Reload();
    }
}
