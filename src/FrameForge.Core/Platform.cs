namespace FrameForge.Core;

// ---- Абстракции платформенных служб. Реализации для Windows — в FrameForge.Windows. ----

public interface IElevation { bool IsAdministrator { get; } }

public sealed class FixedElevation : IElevation
{
    public FixedElevation(bool isAdmin) { IsAdministrator = isAdmin; }
    public bool IsAdministrator { get; }
}

public sealed record PowerScheme(string Guid, string Name, bool IsActive);

public interface IPowerPlanService
{
    string? GetActiveSchemeGuid();
    IReadOnlyList<PowerScheme> List();
    OperationResult SetActive(string guid);
}

public interface IRestorePointService
{
    Task<OperationResult> CreateAsync(string description, CancellationToken ct);
}

public sealed record ServiceInfo(
    string Name, string DisplayName, string Status, string StartType, string? Description,
    IReadOnlyList<string> DependsOn, IReadOnlyList<string> Dependents, string? ImagePath, bool CanStop);

public interface IServiceCatalog { IReadOnlyList<ServiceInfo> GetServices(); }

public interface IRecycleBinService
{
    (long Bytes, long Items)? Query();
    OperationResult Empty();
}

public sealed record SignatureInfo(SignatureState State, string? Publisher)
{
    public static readonly SignatureInfo Unknown = new(SignatureState.Unknown, null);
}

public interface ISignatureVerifier { SignatureInfo Verify(string path); }

public sealed record ScheduledTaskInfo(string Name, string Status, string? NextRun, string? Author, string? Action);
public interface IScheduledTaskSource { IReadOnlyList<ScheduledTaskInfo> GetTasks(); }

public sealed record DriverInfo(string DeviceName, string? DeviceClass, string? Version, DateTime? Date, string? Provider, bool? IsSigned);
public interface IDriverSource { IReadOnlyList<DriverInfo> GetDrivers(); }

public sealed record TcpConnectionInfo(string LocalAddress, int LocalPort, string RemoteAddress, int RemotePort, string State, int Pid);
public interface IConnectionSource { IReadOnlyList<TcpConnectionInfo> GetTcpConnections(); }

public interface IHardwareInfoProvider { Task<HardwareSummary> GetAsync(CancellationToken ct); }

public enum StartupSource { RunHkcu, RunHklm, RunHklm32, FolderUser, FolderCommon }

public sealed record StartupEntry(string Name, string Command, StartupSource Source, bool Enabled, string Location);

// ---- Описание оборудования ----

public sealed record GpuInfo(string Name, string? DriverVersion, DateTime? DriverDate, long VramBytes, bool IsDiscrete, int? CurrentRefreshRate);

public sealed record RamModule(string? Slot, long CapacityBytes, int SpeedMhz, int ConfiguredMhz, string? Manufacturer, string? PartNumber, int SmbiosType);

public sealed record DiskInfo(string Model, string MediaType, string? BusType, long SizeBytes, string? HealthStatus,
    int? TemperatureC, int? WearPercent, long? PowerOnHours);

public sealed record VolumeInfo(string Letter, string? Label, long SizeBytes, long FreeBytes, string FileSystem);

public sealed record NetAdapterInfo(string Name, string Description, long SpeedBps, string Status, bool IsEthernet,
    string? DriverVersion, string? DriverDate, int? Mtu, IReadOnlyList<string> DnsServers, IReadOnlyList<string> Gateways);

public sealed record HardwareSummary
{
    public DateTimeOffset CollectedUtc { get; init; } = DateTimeOffset.UtcNow;
    public string CpuName { get; init; } = "";
    public int PhysicalCores { get; init; }
    public int LogicalCores { get; init; }
    public int BaseMhz { get; init; }
    public IReadOnlyList<GpuInfo> Gpus { get; init; } = Array.Empty<GpuInfo>();
    public long RamInstalledBytes { get; init; }
    public long RamUsableBytes { get; init; }
    public IReadOnlyList<RamModule> RamModules { get; init; } = Array.Empty<RamModule>();
    public IReadOnlyList<DiskInfo> Disks { get; init; } = Array.Empty<DiskInfo>();
    public IReadOnlyList<VolumeInfo> Volumes { get; init; } = Array.Empty<VolumeInfo>();
    public IReadOnlyList<NetAdapterInfo> NetAdapters { get; init; } = Array.Empty<NetAdapterInfo>();
    public string OsCaption { get; init; } = "";
    public string OsVersion { get; init; } = "";
    public int OsBuild { get; init; }
    public string Motherboard { get; init; } = "";
    public string BiosVersion { get; init; } = "";
    public bool IsLaptop { get; init; }
    public bool? VbsRunning { get; init; }
}
