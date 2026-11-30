using System.Text.RegularExpressions;

namespace FrameForge.Core;

public enum AdviceSeverity { Info, Warning }

public sealed record Advice(AdviceSeverity Severity, string Id, string Title, string Detail);

/// <summary>Известные модели CPU: справочные данные для диагностики. Не используется для изменения настроек.</summary>
public sealed record KnownCpu(string Pattern, string Name, int BoostMhz, int L3MB, string Notes);

public static class KnownCpus
{
    public static readonly IReadOnlyList<KnownCpu> All = new[]
    {
        new KnownCpu("5600G", "AMD Ryzen 5 5600G", 4400, 16,
            "Zen 3, 6C/12T, AM4, интегрированная Vega 7, L3 16 МБ (вдвое меньше, чем у 5600X), официально DDR4-3200, PCIe 3.0."),
        new KnownCpu("5700G", "AMD Ryzen 7 5700G", 4600, 16,
            "Zen 3, 8C/16T, AM4, интегрированная Vega 8, L3 16 МБ, официально DDR4-3200, PCIe 3.0."),
    };

    public static KnownCpu? Find(string cpuName) =>
        All.FirstOrDefault(k => cpuName.Contains(k.Pattern, StringComparison.OrdinalIgnoreCase));
}

public static class GpuClassifier
{
    private static readonly Regex Discrete = new(@"(GeForce|NVIDIA|\bRTX\b|\bGTX\b|Radeon\s+RX|Radeon\s+Pro|\bArc\b)", RegexOptions.IgnoreCase);
    public static bool IsDiscrete(string name) => Discrete.IsMatch(name) && !name.Contains("Radeon(TM) Graphics", StringComparison.OrdinalIgnoreCase);
}

public static class NvidiaDriverVersion
{
    /// <summary>Windows-версия драйвера "32.0.15.6636" → пользовательская "566.36".</summary>
    public static string? FromWindowsVersion(string? v)
    {
        if (string.IsNullOrWhiteSpace(v)) return null;
        var p = v.Split('.');
        if (p.Length < 4) return null;
        var s = p[2] + p[3];
        if (s.Length < 5 || !s.All(char.IsDigit)) return null;
        s = s[^5..];
        return $"{s[..3]}.{s[3..]}";
    }
}

/// <summary>Правила диагностики по оборудованию. Только наблюдения и рекомендации, ничего не меняет.</summary>
public static class HardwareAdvisor
{
    public static IReadOnlyList<Advice> Analyze(HardwareSummary hw)
    {
        var list = new List<Advice>();

        var cpu = KnownCpus.Find(hw.CpuName);
        if (cpu is not null)
            list.Add(new(AdviceSeverity.Info, "cpu.profile", $"Распознан процессор: {cpu.Name}", cpu.Notes));

        if (hw.RamModules.Count == 1)
            list.Add(new(AdviceSeverity.Warning, "memory.channels",
                "Установлена одна планка памяти — вероятно, одноканальный режим",
                "Для Ryzen (особенно APU с интегрированной графикой) двухканальная память заметно влияет на средний FPS и 1% Low. " +
                "Проверьте, что установлены две одинаковые планки в правильные слоты."));

        var slow = hw.RamModules.Where(m => m.ConfiguredMhz > 0 && m.SpeedMhz > 0 && m.ConfiguredMhz < m.SpeedMhz).ToList();
        if (slow.Count > 0)
            list.Add(new(AdviceSeverity.Warning, "memory.xmp",
                $"Память работает на {slow[0].ConfiguredMhz} МГц при номинале модуля {slow[0].SpeedMhz} МГц",
                "Вероятно, в BIOS не включён профиль XMP/DOCP/EXPO. Это единственная настройка, которую нельзя изменить из Windows; " +
                "включайте её в BIOS осознанно (может потребоваться проверка стабильности)."));
        else if (cpu is not null && hw.RamModules.Count > 0 && hw.RamModules.All(m => m.ConfiguredMhz > 0 && m.ConfiguredMhz < 3000))
            list.Add(new(AdviceSeverity.Info, "memory.speed",
                $"Частота памяти {hw.RamModules[0].ConfiguredMhz} МГц ниже официальной для {cpu.Name}",
                "Для Zen 3 типично оптимальна DDR4 3200–3600 МГц. Это наблюдение, а не гарантия прироста."));

        if (hw.RamUsableBytes > 0 && hw.RamUsableBytes < 12L * 1024 * 1024 * 1024)
            list.Add(new(AdviceSeverity.Warning, "memory.total", "Менее 12 ГБ доступной ОЗУ",
                "Для современных игр рекомендуется 16 ГБ. При нехватке растёт обращение к файлу подкачки и ухудшаются 1% Low."));

        var discrete = hw.Gpus.Where(g => g.IsDiscrete).ToList();
        var integrated = hw.Gpus.Where(g => !g.IsDiscrete).ToList();
        if (discrete.Count > 0 && integrated.Count > 0)
            list.Add(new(AdviceSeverity.Info, "gpu.multi",
                $"В системе две видеокарты: {discrete[0].Name} и {integrated[0].Name}",
                "Убедитесь, что монитор подключён к выходу дискретной видеокарты, а игре в Параметрах графики Windows назначена «Высокая производительность»."));

        foreach (var g in hw.Gpus)
        {
            if (g.DriverDate is { } d && (hw.CollectedUtc.UtcDateTime - d).TotalDays > 180)
                list.Add(new(AdviceSeverity.Info, "gpu.driver",
                    $"Драйвер {g.Name} старше шести месяцев (от {d:dd.MM.yyyy})",
                    "Свежий драйвер — не гарантия прироста; обновляйте с сайта производителя, читая список исправлений."));
        }

        if (cpu is not null && discrete.Any(g => g.Name.Contains("4060", StringComparison.OrdinalIgnoreCase)))
            list.Add(new(AdviceSeverity.Info, "gpu.pcie",
                "RTX 4060 (PCIe 4.0 x8) на платформе с PCIe 3.0",
                $"{cpu.Name} поддерживает PCIe 3.0, поэтому видеокарта работает как PCIe 3.0 x8. В большинстве игр потери невелики, " +
                "но возможны при нехватке VRAM (когда данные уходят в ОЗУ). Держите настройки текстур в пределах 8 ГБ."));

        foreach (var v in hw.Volumes)
        {
            if (v.SizeBytes > 0 && (v.FreeBytes < 20L * 1024 * 1024 * 1024 || (double)v.FreeBytes / v.SizeBytes < 0.10))
                list.Add(new(AdviceSeverity.Warning, "disk.free." + v.Letter,
                    $"Мало свободного места на {v.Letter} ({StatsMath.Bytes(v.FreeBytes)} из {StatsMath.Bytes(v.SizeBytes)})",
                    "Малый запас места ухудшает работу SSD (сборка мусора) и мешает обновлениям игр."));
        }

        if (hw.Disks.Any(d => d.MediaType.Contains("HDD", StringComparison.OrdinalIgnoreCase)))
            list.Add(new(AdviceSeverity.Info, "disk.hdd", "Обнаружен жёсткий диск (HDD)",
                "Игры на HDD загружаются дольше и дают подвисания при подгрузке ресурсов. Держите Fortnite на SSD."));

        if (hw.VbsRunning == true)
            list.Add(new(AdviceSeverity.Info, "security.vbs", "Включена изоляция ядра на основе виртуализации (VBS)",
                "VBS/целостность памяти — функции безопасности. В отдельных играх они дают небольшие потери FPS, " +
                "но FrameForge их не отключает: это снижение защиты. Решение принимаете вы."));

        if (hw.OsBuild > 0 && hw.OsBuild < 22621)
            list.Add(new(AdviceSeverity.Info, "os.build", $"Сборка Windows {hw.OsBuild}",
                "Часть настроек (например, оптимизация оконных игр) доступна только в Windows 11 22H2 и новее."));

        return list;
    }
}
