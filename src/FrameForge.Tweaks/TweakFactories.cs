using System.Security.Cryptography;
using System.Text;
using FrameForge.Core;

namespace FrameForge.Tweaks;

/// <summary>Динамические твики: зависят от конкретного файла или записи автозагрузки.</summary>
public static class TweakFactories
{
    public const string GpuPrefKey = @"Software\Microsoft\DirectX\UserGpuPreferences";

    private static string ShortHash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s.ToLowerInvariant())))[..8].ToLowerInvariant();

    /// <summary>Параметры графики Windows: «Высокая производительность» для исполняемого файла игры.</summary>
    public static TweakDefinition GpuPreferenceFor(string exePath, string friendlyName) => new()
    {
        Id = "gpu.preference." + ShortHash(exePath),
        Title = $"Windows Graphics: «Высокая производительность» для {friendlyName}",
        Category = TweakCategory.Gpu,
        Description = "Назначает игре дискретную видеокарту в Параметры → Система → Дисплей → Графика. Особенно важно для процессоров с встроенной графикой (серия G).",
        TechnicalChange = $@"HKCU\{GpuPrefKey}: «{exePath}» = ""GpuPreference=2;""",
        Evidence = EvidenceLevel.Established,
        ExpectedEffect = "Гарантирует, что игра использует дискретную GPU. Если она уже использует её, изменения не будет.",
        Risks = "Минимальные. Если путь к игре изменится, настройка перестанет действовать.",
        Risk = RiskLevel.Low,
        Rights = RequiredRights.User,
        Compatibility = "Windows 10 1803+ / Windows 11",
        Sources = new[] { "Microsoft Support: параметры графики для приложений" },
        Changes = new[] { new RegistryChange(RegHive.CurrentUser, GpuPrefKey, exePath, RegValue.Str("GpuPreference=2;"),
            cur => cur is { Kind: RegKind.String } v && v.Text.Contains("GpuPreference=2", StringComparison.Ordinal)) }
    };

    /// <summary>Флаг «отключено» (первый байт нечётный) — тот же механизм, что у Диспетчера задач. Запись Run не удаляется.</summary>
    public static readonly byte[] DisabledFlag = { 0x03, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };

    public static TweakDefinition DisableStartup(StartupEntry e)
    {
        var (hive, key, admin) = StartupApprovedKeys.For(e.Source);
        return new TweakDefinition
        {
            Id = $"startup.disable.{e.Source}.{ShortHash(e.Name + "|" + e.Command)}",
            Title = $"Отключить автозагрузку: {e.Name}",
            Category = TweakCategory.Performance,
            Description = $"Программа «{e.Name}» перестанет запускаться при входе в Windows. Сама запись и программа не удаляются — тот же механизм, что в Диспетчере задач (вкладка «Автозагрузка»).",
            TechnicalChange = $@"{RegistryPaths.HiveName(hive)}\{key}: «{e.Name}» = 03 00 00 00 …",
            Evidence = EvidenceLevel.Established,
            ExpectedEffect = "Меньше фоновых процессов после входа и меньше занятой памяти. Влияние на FPS зависит от программы.",
            Risks = "Программа не будет запускаться автоматически (синхронизация, обновления, уведомления).",
            Risk = RiskLevel.Low,
            Rights = admin ? RequiredRights.Administrator : RequiredRights.User,
            Sources = new[] { "Механизм StartupApproved, используемый Диспетчером задач Windows" },
            Changes = new[] { new RegistryChange(hive, key, e.Name, RegValue.Binary(DisabledFlag),
                cur => cur is { Kind: RegKind.Binary } v && v.AsBytes().Length > 0 && (v.AsBytes()[0] & 1) == 1) }
        };
    }
}
