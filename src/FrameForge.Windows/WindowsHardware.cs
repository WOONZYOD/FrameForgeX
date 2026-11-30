using System.Management;
using System.Net.NetworkInformation;
using FrameForge.Core;

namespace FrameForge.Windows;

public sealed class WindowsHardwareInfoProvider : IHardwareInfoProvider
{
    private readonly IRegistryStore _reg;
    public WindowsHardwareInfoProvider(IRegistryStore? reg = null) { _reg = reg ?? new WindowsRegistryStore(); }

    private static List<ManagementBaseObject> Q(string query, string? scope = null)
    {
        var list = new List<ManagementBaseObject>();
        using var s = scope is null ? new ManagementObjectSearcher(query) : new ManagementObjectSearcher(scope, query);
        using var col = s.Get();
        foreach (var o in col) list.Add(o);
        return list;
    }

    private static string S(ManagementBaseObject o, string p) => o[p]?.ToString()?.Trim() ?? "";
    private static long L(ManagementBaseObject o, string p) => o[p] is null ? 0 : Convert.ToInt64(o[p]);

    public Task<HardwareSummary> GetAsync(CancellationToken ct) => Task.Run(() =>
    {
        string cpuName = ""; int phys = 0, logi = Environment.ProcessorCount, baseMhz = 0;
        try
        {
            var c = Q("SELECT Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed FROM Win32_Processor").FirstOrDefault();
            if (c is not null) { cpuName = S(c, "Name"); phys = (int)L(c, "NumberOfCores"); logi = (int)L(c, "NumberOfLogicalProcessors"); baseMhz = (int)L(c, "MaxClockSpeed"); }
        }
        catch { }
        ct.ThrowIfCancellationRequested();

        long installed = 0, usable = 0; var modules = new List<RamModule>();
        try
        {
            var cs = Q("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem").FirstOrDefault();
            if (cs is not null) installed = L(cs, "TotalPhysicalMemory");
            var os0 = Q("SELECT TotalVisibleMemorySize FROM Win32_OperatingSystem").FirstOrDefault();
            if (os0 is not null) usable = L(os0, "TotalVisibleMemorySize") * 1024;
            foreach (var m in Q("SELECT DeviceLocator, Capacity, Speed, ConfiguredClockSpeed, Manufacturer, PartNumber, SMBIOSMemoryType FROM Win32_PhysicalMemory"))
                modules.Add(new RamModule(S(m, "DeviceLocator"), L(m, "Capacity"), (int)L(m, "Speed"), (int)L(m, "ConfiguredClockSpeed"), S(m, "Manufacturer"), S(m, "PartNumber"), (int)L(m, "SMBIOSMemoryType")));
        }
        catch { }

        var gpus = new List<GpuInfo>();
        try
        {
            foreach (var g in Q("SELECT Name, DriverVersion, DriverDate, AdapterRAM, CurrentRefreshRate FROM Win32_VideoController"))
            {
                var name = S(g, "Name");
                DateTime? dd = null;
                try { var s = S(g, "DriverDate"); if (s.Length > 0) dd = ManagementDateTimeConverter.ToDateTime(s); } catch { }
                long vram = VramFromRegistry(name) ?? L(g, "AdapterRAM");
                gpus.Add(new GpuInfo(name, S(g, "DriverVersion"), dd, vram, GpuClassifier.IsDiscrete(name), g["CurrentRefreshRate"] is null ? null : (int)L(g, "CurrentRefreshRate")));
            }
        }
        catch { }
        ct.ThrowIfCancellationRequested();

        var disks = new List<DiskInfo>();
        try
        {
            var rel = new Dictionary<string, (int? T, int? W, long? H)>();
            try
            {
                foreach (var r in Q("SELECT DeviceId, Temperature, Wear, PowerOnHours FROM MSFT_StorageReliabilityCounter", @"root\Microsoft\Windows\Storage"))
                    rel[S(r, "DeviceId")] = (r["Temperature"] is null ? null : (int)L(r, "Temperature"), r["Wear"] is null ? null : (int)L(r, "Wear"), r["PowerOnHours"] is null ? null : L(r, "PowerOnHours"));
            }
            catch { }
            foreach (var d in Q("SELECT DeviceId, FriendlyName, MediaType, BusType, HealthStatus, Size FROM MSFT_PhysicalDisk", @"root\Microsoft\Windows\Storage"))
            {
                var media = L(d, "MediaType") switch { 3 => "HDD", 4 => "SSD", 5 => "SCM", _ => "Неизвестно" };
                var bus = L(d, "BusType") switch { 11 => "SATA", 17 => "NVMe", 7 => "USB", 8 => "RAID", 3 => "ATA", _ => null };
                var health = L(d, "HealthStatus") switch { 0 => "Исправен", 1 => "Предупреждение", 2 => "Неисправен", _ => "Неизвестно" };
                rel.TryGetValue(S(d, "DeviceId"), out var rc);
                disks.Add(new DiskInfo(S(d, "FriendlyName"), media, bus, L(d, "Size"), health, rc.T, rc.W, rc.H));
            }
        }
        catch
        {
            try { foreach (var d in Q("SELECT Model, Size FROM Win32_DiskDrive")) disks.Add(new DiskInfo(S(d, "Model"), "Неизвестно", null, L(d, "Size"), null, null, null, null)); } catch { }
        }

        var vols = new List<VolumeInfo>();
        try
        {
            foreach (var dr in DriveInfo.GetDrives().Where(x => x.DriveType == DriveType.Fixed && x.IsReady))
                vols.Add(new VolumeInfo(dr.Name.TrimEnd('\\'), dr.VolumeLabel, dr.TotalSize, dr.AvailableFreeSpace, dr.DriveFormat));
        }
        catch { }

        string osCaption = "", osVer = ""; int build = 0;
        try
        {
            var o = Q("SELECT Caption, Version, BuildNumber FROM Win32_OperatingSystem").FirstOrDefault();
            if (o is not null) { osCaption = S(o, "Caption"); osVer = S(o, "Version"); int.TryParse(S(o, "BuildNumber"), out build); }
        }
        catch { }

        string board = "", bios = ""; bool laptop = false; bool? vbs = null;
        try { var b = Q("SELECT Manufacturer, Product FROM Win32_BaseBoard").FirstOrDefault(); if (b is not null) board = $"{S(b, "Manufacturer")} {S(b, "Product")}".Trim(); } catch { }
        try { var b = Q("SELECT SMBIOSBIOSVersion FROM Win32_BIOS").FirstOrDefault(); if (b is not null) bios = S(b, "SMBIOSBIOSVersion"); } catch { }
        try
        {
            var e = Q("SELECT ChassisTypes FROM Win32_SystemEnclosure").FirstOrDefault();
            if (e?["ChassisTypes"] is ushort[] ct2) laptop = ct2.Any(t => t is 8 or 9 or 10 or 11 or 14 or 30 or 31 or 32);
        }
        catch { }
        try
        {
            var dg = Q("SELECT VirtualizationBasedSecurityStatus FROM Win32_DeviceGuard", @"root\Microsoft\Windows\DeviceGuard").FirstOrDefault();
            if (dg is not null) vbs = L(dg, "VirtualizationBasedSecurityStatus") == 2;
        }
        catch { }

        return new HardwareSummary
        {
            CollectedUtc = DateTimeOffset.UtcNow, CpuName = cpuName, PhysicalCores = phys, LogicalCores = logi, BaseMhz = baseMhz,
            Gpus = gpus, RamInstalledBytes = installed, RamUsableBytes = usable, RamModules = modules, Disks = disks, Volumes = vols,
            NetAdapters = ReadNetAdapters(), OsCaption = osCaption, OsVersion = osVer, OsBuild = build, Motherboard = board, BiosVersion = bios,
            IsLaptop = laptop, VbsRunning = vbs
        };
    }, ct);

    /// <summary>AdapterRAM в WMI — 32-битное и обрезается на 4 ГБ, поэтому объём видеопамяти берётся из реестра драйвера.</summary>
    private long? VramFromRegistry(string gpuName)
    {
        const string cls = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
        try
        {
            foreach (var sub in _reg.GetSubKeyNames(RegHive.LocalMachine, cls).Where(s => s.Length == 4 && s.All(char.IsDigit)))
            {
                var key = cls + "\\" + sub;
                var desc = _reg.GetValue(RegHive.LocalMachine, key, "DriverDesc")?.Text;
                if (!string.Equals(desc, gpuName, StringComparison.OrdinalIgnoreCase)) continue;
                var v = _reg.GetValue(RegHive.LocalMachine, key, "HardwareInformation.qwMemorySize");
                if (v is { Kind: RegKind.QWord }) return (long)v.AsQWord();
                if (v is { Kind: RegKind.Binary } && v.AsBytes().Length == 8) return (long)BitConverter.ToUInt64(v.AsBytes(), 0);
            }
        }
        catch { }
        return null;
    }

    private static IReadOnlyList<NetAdapterInfo> ReadNetAdapters()
    {
        var drivers = new Dictionary<string, (string Ver, string Date)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var d in Q("SELECT DeviceName, DriverVersion, DriverDate FROM Win32_PnPSignedDriver WHERE DeviceClass='NET'"))
            {
                string date = "";
                try { var s = S(d, "DriverDate"); if (s.Length > 0) date = ManagementDateTimeConverter.ToDateTime(s).ToString("dd.MM.yyyy"); } catch { }
                drivers[S(d, "DeviceName")] = (S(d, "DriverVersion"), date);
            }
        }
        catch { }

        var list = new List<NetAdapterInfo>();
        try
        {
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces().Where(x => x.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.Wireless80211))
            {
                var ip = n.GetIPProperties();
                int? mtu = null; try { mtu = ip.GetIPv4Properties()?.Mtu; } catch { }
                drivers.TryGetValue(n.Description, out var drv);
                list.Add(new NetAdapterInfo(n.Name, n.Description, n.Speed, n.OperationalStatus == OperationalStatus.Up ? "Up" : n.OperationalStatus.ToString(),
                    n.NetworkInterfaceType != NetworkInterfaceType.Wireless80211, drv.Ver, drv.Date, mtu,
                    ip.DnsAddresses.Select(a => a.ToString()).ToList(), ip.GatewayAddresses.Select(a => a.Address.ToString()).ToList()));
            }
        }
        catch { }
        return list;
    }
}
