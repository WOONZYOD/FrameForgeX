using System.Text.Json;
using FrameForge.Automation;
using FrameForge.Benchmark;
using FrameForge.BackupRestore;
using FrameForge.Cleanup;
using FrameForge.Core;
using FrameForge.FortniteIntegration;
using FrameForge.HardwareMonitoring;
using FrameForge.Logging;
using FrameForge.ProcessManager;
using FrameForge.SystemScanner;
using FrameForge.Tweaks;
using FrameForge.Windows;

namespace FrameForge.App.Infrastructure;

public sealed class AppSettings
{
    public int RefreshIntervalMs { get; set; } = 1000;
    public string PresentMonPath { get; set; } = "";
    public PresentMonStyle PresentMonStyle { get; set; } = PresentMonStyle.V2DoubleDash;
    public string BenchmarkProcess { get; set; } = FortniteLocator.GameProcess;
    public bool AutoSuggest { get; set; } = true;
    public bool AutoApplyApproved { get; set; } = false;
    public int PingCount { get; set; } = 20;
}

public static class SettingsStore
{
    private static readonly JsonSerializerOptions Opt = new() { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    public static AppSettings Load(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Opt) ?? new() : new(); }
        catch { return new AppSettings(); }
    }

    public static void Save(string path, AppSettings s) => File.WriteAllText(path, JsonSerializer.Serialize(s, Opt));
}

/// <summary>Корень композиции: все сервисы создаются один раз. Приложение работает локально, телеметрии нет.</summary>
public sealed class AppCore : IDisposable
{
    public const string Version = "1.0.0";

    public required AppPaths Paths { get; init; }
    public required AppSettings Settings { get; init; }
    public required JsonlFileLog Log { get; init; }
    public required IRegistryStore Registry { get; init; }
    public required IElevation Elevation { get; init; }
    public required IPowerPlanService Power { get; init; }
    public required ChangeHistoryStore History { get; init; }
    public required TweakEngine Tweaks { get; init; }
    public required IHardwareInfoProvider HardwareProvider { get; init; }
    public required CpuMetricSource CpuSource { get; init; }
    public required MonitoringService Monitoring { get; init; }
    public required ProcessSnapshotService Processes { get; init; }
    public required ProcessCloser Closer { get; init; }
    public required ClosedAppsStore ClosedStore { get; init; }
    public required CleanupEngine Cleanup { get; init; }
    public required IConnectionSource Connections { get; init; }
    public required IServiceCatalog ServiceCatalog { get; init; }
    public required DeepScanner Scanner { get; init; }
    public required FortniteSettingsService Fortnite { get; init; }
    public required BenchmarkStore Benchmarks { get; init; }
    public required GameWatcher Watcher { get; init; }
    public required GamingModeOrchestrator Gaming { get; init; }
    public required ApprovedPlanStore ApprovedPlans { get; init; }

    public HardwareSummary? Hardware { get; private set; }
    public event Action? HardwareUpdated;
    private Task<HardwareSummary>? _hwTask;

    public string? FortniteExe => FortniteLocator.FindGameExe();

    public static AppCore Create()
    {
        var paths = AppPaths.Default(); paths.EnsureCreated();
        var settings = SettingsStore.Load(paths.SettingsFile);
        var log = new JsonlFileLog(paths.Logs);
        var reg = new WindowsRegistryStore();
        var elev = new WindowsElevation();
        var power = new WindowsPowerPlanService();
        var history = new ChangeHistoryStore(paths.Database);
        var tweaks = new TweakEngine(reg, power, elev, history, log, null, new WindowsRestorePointService(), paths.Backups);

        var cpuSource = new CpuMetricSource();
        var monitoring = new MonitoringService(new IMetricSource[] { cpuSource, new MemoryMetricSource(), new DiskNetMetricSource(), new AcpiThermalSource(), new NvidiaSmiSource(1000) }, log);

        var procSvc = new ProcessSnapshotService(WindowsProcessHelpers.CreateSource(), null, new AuthenticodeVerifier());
        var closer = new ProcessCloser(new SystemProcessControl(), log);
        var closedStore = new ClosedAppsStore(paths.Sessions);
        var cleanup = new CleanupEngine(CleanupCatalog.CreateDefault(), log, null, new WindowsRecycleBin());
        var conns = new WindowsConnectionSource();
        var services = new WindowsServiceCatalog();

        var scanner = new DeepScanner(new IScanProvider[]
        {
            new InstalledAppsProvider(reg), new ProcessesProvider(procSvc, conns), new BackgroundAppsProvider(procSvc, reg), new StartupProvider(reg),
            new ServicesProvider(services), new ScheduledTasksProvider(new SchtasksSource()), new DriversProvider(new WmiDriverSource()),
            new ConnectionsProvider(conns, procSvc), new CleanupCandidatesProvider(cleanup)
        }, log);

        var fortnite = new FortniteSettingsService(FortniteLocator.DefaultConfigPath(), paths.FortniteBackups, log);
        var watcher = new GameWatcher(FortniteLocator.IsGameRunning, log);
        var gaming = new GamingModeOrchestrator(tweaks, closer, closedStore, monitoring, new ShellProcessLauncher(),
            new SingleRunGuard(Path.Combine(paths.Sessions, "gaming-mode.lock")), log);

        log.Info("App", $"FrameForge {Version} запущен. Администратор: {elev.IsAdministrator}");
        return new AppCore
        {
            Paths = paths, Settings = settings, Log = log, Registry = reg, Elevation = elev, Power = power, History = history, Tweaks = tweaks,
            HardwareProvider = new WindowsHardwareInfoProvider(reg), CpuSource = cpuSource, Monitoring = monitoring, Processes = procSvc,
            Closer = closer, ClosedStore = closedStore, Cleanup = cleanup, Connections = conns, ServiceCatalog = services, Scanner = scanner,
            Fortnite = fortnite, Benchmarks = new BenchmarkStore(paths.Benchmarks), Watcher = watcher, Gaming = gaming,
            ApprovedPlans = new ApprovedPlanStore(paths.Sessions)
        };
    }

    public Task<HardwareSummary> EnsureHardwareAsync(bool refresh = false)
    {
        if (refresh || _hwTask is null)
        {
            _hwTask = Task.Run(async () =>
            {
                var hw = await HardwareProvider.GetAsync(CancellationToken.None);
                Hardware = hw;
                CpuSource.Configure(hw.PhysicalCores, hw.BaseMhz);
                UI.Post(() => HardwareUpdated?.Invoke());
                return hw;
            });
        }
        return _hwTask;
    }

    public void SaveSettings() => SettingsStore.Save(Paths.SettingsFile, Settings);

    public void Dispose()
    {
        try { Watcher.Dispose(); Monitoring.Dispose(); } catch { }
    }
}
