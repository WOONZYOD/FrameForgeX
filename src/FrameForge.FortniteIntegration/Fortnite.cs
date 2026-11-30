using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FrameForge.Core;

namespace FrameForge.FortniteIntegration;

/// <summary>INI-документ с сохранением всех строк, комментариев и порядка. Изменяет только существующие ключи.</summary>
public sealed class IniDocument
{
    private static readonly Regex SectionRx = new(@"^\s*\[(?<n>[^\]]+)\]\s*$", RegexOptions.Compiled);
    private readonly List<string> _lines;
    private readonly string _newline;

    private IniDocument(List<string> lines, string newline) { _lines = lines; _newline = newline; }

    public static IniDocument Parse(string text)
    {
        var nl = text.Contains("\r\n") ? "\r\n" : "\n";
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        return new IniDocument(lines, nl);
    }

    public string ToText() => string.Join(_newline, _lines);

    private IEnumerable<(int Index, string Section, string Key, string Value)> Entries()
    {
        string section = "";
        for (int i = 0; i < _lines.Count; i++)
        {
            var line = _lines[i];
            var m = SectionRx.Match(line);
            if (m.Success) { section = m.Groups["n"].Value; continue; }
            var t = line.TrimStart();
            if (t.Length == 0 || t[0] is ';' or '#') continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            yield return (i, section, line[..eq].Trim(), line[(eq + 1)..].Trim());
        }
    }

    public bool TryGet(string key, out string value, string? section = null)
    {
        foreach (var e in Entries())
            if (e.Key.Equals(key, StringComparison.OrdinalIgnoreCase) && (section is null || e.Section.Equals(section, StringComparison.OrdinalIgnoreCase)))
            { value = e.Value; return true; }
        value = ""; return false;
    }

    /// <summary>Меняет значение первого найденного ключа. Если ключа нет — возвращает false и ничего не добавляет.</summary>
    public bool TrySet(string key, string newValue, string? section = null)
    {
        foreach (var e in Entries())
        {
            if (!e.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
            if (section is not null && !e.Section.Equals(section, StringComparison.OrdinalIgnoreCase)) continue;
            var line = _lines[e.Index];
            int eq = line.IndexOf('=');
            _lines[e.Index] = line[..(eq + 1)] + newValue;
            return true;
        }
        return false;
    }
}

public sealed record FortniteSetting(string Key, string Value, string Meaning);

public sealed record FortniteProfile(string Id, string Name, string Description, string Tradeoffs, IReadOnlyList<FortniteSetting> Settings, bool ControlsFpsLimit);

public static class FortniteProfiles
{
    private static FortniteSetting S(string k, string v, string m) => new(k, v, m);

    private static IReadOnlyList<FortniteSetting> Quality(int view, int shadows, int effects, int post, int textures, int aa, int foliage, int shading, string res3d) => new[]
    {
        S("sg.ResolutionQuality", res3d, "3D-разрешение, %"),
        S("sg.ViewDistanceQuality", view.ToString(CultureInfo.InvariantCulture), "Дальность прорисовки (0=низкая … 3=эпическая)"),
        S("sg.ShadowQuality", shadows.ToString(CultureInfo.InvariantCulture), "Тени"),
        S("sg.EffectsQuality", effects.ToString(CultureInfo.InvariantCulture), "Эффекты"),
        S("sg.PostProcessQuality", post.ToString(CultureInfo.InvariantCulture), "Постобработка"),
        S("sg.TextureQuality", textures.ToString(CultureInfo.InvariantCulture), "Текстуры"),
        S("sg.AntiAliasingQuality", aa.ToString(CultureInfo.InvariantCulture), "Сглаживание"),
        S("sg.FoliageQuality", foliage.ToString(CultureInfo.InvariantCulture), "Растительность"),
        S("sg.ShadingQuality", shading.ToString(CultureInfo.InvariantCulture), "Качество шейдинга"),
        S("bUseVSync", "False", "Вертикальная синхронизация выключена"),
    };

    public static readonly IReadOnlyList<FortniteProfile> All = new[]
    {
        new FortniteProfile("competitive", "Competitive",
            "Максимальная читаемость картинки при низкой нагрузке: тени, эффекты и постобработка выключены, дальность прорисовки высокая.",
            "Заметно проще картинка; теней нет (труднее заметить игрока по тени); высокая дальность прорисовки нагружает CPU сильнее, чем низкая.",
            Quality(3, 0, 0, 0, 1, 0, 0, 0, "100.000000"), true),
        new FortniteProfile("ultralow", "Ultra Low",
            "Все параметры на минимум и 3D-разрешение 75% для слабой нагрузки на GPU.",
            "Картинка размытая, далёкие цели видны хуже. Прирост бывает только если игра упирается в GPU; при упоре в CPU эффект минимален.",
            Quality(0, 0, 0, 0, 0, 0, 0, 0, "75.000000"), true),
        new FortniteProfile("balanced", "Balanced",
            "Средние настройки для баланса качества и стабильности.",
            "Средняя нагрузка; тени и эффекты включены на среднем уровне.",
            Quality(2, 2, 2, 2, 2, 1, 2, 2, "100.000000"), false),
        new FortniteProfile("highfps", "High FPS",
            "Высокая дальность прорисовки и текстуры при выключенных тенях и постобработке.",
            "Текстуры высокого уровня используют больше VRAM (у RTX 4060 — 8 ГБ); тени выключены.",
            Quality(3, 0, 1, 0, 2, 1, 0, 1, "100.000000"), true),
        new FortniteProfile("benchmark", "Benchmark",
            "Фиксированный набор для воспроизводимых сравнений: средние настройки, 3D-разрешение 100%, без лимита FPS.",
            "Для измерений, не для комфортной игры: без лимита FPS возможен перегрев и шум вентиляторов.",
            Quality(2, 2, 2, 2, 2, 1, 2, 2, "100.000000"), true),
    };

    /// <summary>Игровые настройки, которые FrameForge НЕ записывает (в этой версии имена ключей не подтверждены) — их нужно задать в игре.</summary>
    public static readonly IReadOnlyList<string> InGameOnly = new[]
    {
        "Режим рендеринга (DirectX 11/12/Performance)", "NVIDIA Reflex (включить: «Вкл» или «Вкл + Boost»)", "DLSS / апскейлинг",
        "Режим «Производительность» (Performance Mode)", "Многопоточный рендеринг", "Разрешение экрана и режим окна"
    };
}

public sealed record FortnitePlanItem(string Key, string? Current, string Proposed, bool Present, string Meaning)
{
    public bool Changes => Present && !string.Equals(Current, Proposed, StringComparison.OrdinalIgnoreCase);
}

public sealed record FortnitePlan(string ConfigPath, FortniteProfile Profile, IReadOnlyList<FortnitePlanItem> Items, string? Problem)
{
    public int ChangeCount => Items.Count(i => i.Changes);
    public IReadOnlyList<FortnitePlanItem> Missing => Items.Where(i => !i.Present).ToList();
}

public sealed record FortniteBackup(string FilePath, DateTimeOffset CreatedUtc, string Label);

public static class FortniteLocator
{
    public const string GameProcess = "FortniteClient-Win64-Shipping";

    public static string DefaultConfigPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FortniteGame", "Saved", "Config", "WindowsClient", "GameUserSettings.ini");

    public static bool IsGameRunning()
    {
        try { var ps = Process.GetProcessesByName(GameProcess); var r = ps.Length > 0; foreach (var p in ps) p.Dispose(); return r; } catch { return false; }
    }

    /// <summary>Ищет установку Fortnite по манифестам Epic Games Launcher.</summary>
    public static string? FindInstallDirectory(string? programDataDir = null)
    {
        try
        {
            programDataDir ??= Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            var dir = Path.Combine(programDataDir, "Epic", "EpicGamesLauncher", "Data", "Manifests");
            if (!Directory.Exists(dir)) return null;
            foreach (var f in Directory.GetFiles(dir, "*.item"))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(f));
                    var root = doc.RootElement;
                    var app = root.TryGetProperty("AppName", out var a) ? a.GetString() : null;
                    var disp = root.TryGetProperty("DisplayName", out var d) ? d.GetString() : null;
                    if ((string.Equals(app, "Fortnite", StringComparison.OrdinalIgnoreCase) || string.Equals(disp, "Fortnite", StringComparison.OrdinalIgnoreCase))
                        && root.TryGetProperty("InstallLocation", out var loc) && loc.GetString() is { Length: > 0 } s && Directory.Exists(s))
                        return s;
                }
                catch { }
            }
        }
        catch { }
        return null;
    }

    public static string? FindGameExe(string? installDir = null)
    {
        installDir ??= FindInstallDirectory();
        if (installDir is null) return null;
        var exe = Path.Combine(installDir, "FortniteGame", "Binaries", "Win64", GameProcess + ".exe");
        return File.Exists(exe) ? exe : null;
    }
}

/// <summary>Безопасное изменение GameUserSettings.ini: проверка, что игра закрыта; резервная копия; запись; проверка; восстановление.</summary>
public sealed class FortniteSettingsService
{
    private readonly string _configPath;
    private readonly string _backupDir;
    private readonly IFfLog _log;
    private readonly IClock _clock;
    private readonly Func<bool> _isGameRunning;

    public FortniteSettingsService(string configPath, string backupDir, IFfLog log, Func<bool>? isGameRunning = null, IClock? clock = null)
    {
        _configPath = configPath; _backupDir = backupDir; _log = log;
        _isGameRunning = isGameRunning ?? FortniteLocator.IsGameRunning; _clock = clock ?? SystemClock.Instance;
    }

    public string ConfigPath => _configPath;
    public bool ConfigExists => File.Exists(_configPath);

    private static string FormatLike(string? existing, string proposed)
    {
        if (existing is not null && existing.Contains('.') && double.TryParse(proposed, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
            return d.ToString("0.000000", CultureInfo.InvariantCulture);
        return proposed;
    }

    public FortnitePlan Preview(FortniteProfile profile, double? fpsLimit = null)
    {
        if (!File.Exists(_configPath))
            return new(_configPath, profile, Array.Empty<FortnitePlanItem>(), "Файл GameUserSettings.ini не найден. Запустите Fortnite хотя бы один раз.");
        IniDocument doc;
        try { doc = IniDocument.Parse(File.ReadAllText(_configPath)); }
        catch (Exception ex) { return new(_configPath, profile, Array.Empty<FortnitePlanItem>(), "Не удалось прочитать файл: " + ex.Message); }

        var settings = profile.Settings.ToList();
        if (profile.ControlsFpsLimit)
        {
            var limit = profile.Id == "benchmark" ? 0 : fpsLimit;
            if (limit is double l) settings.Add(new FortniteSetting("FrameRateLimit", l.ToString("0.000000", CultureInfo.InvariantCulture), l == 0 ? "Лимит FPS (0 = без лимита)" : "Лимит FPS"));
        }

        var items = settings.Select(s =>
        {
            bool present = doc.TryGet(s.Key, out var cur);
            return new FortnitePlanItem(s.Key, present ? cur : null, present ? FormatLike(cur, s.Value) : s.Value, present, s.Meaning);
        }).ToList();
        return new(_configPath, profile, items, null);
    }

    public OperationResult<FortniteBackup> Apply(FortnitePlan plan, UserConfirmation confirmation)
    {
        if (!confirmation.Confirmed) return OperationResult<FortniteBackup>.Fail("Не подтверждено пользователем.");
        if (plan.Problem is not null) return OperationResult<FortniteBackup>.Fail(plan.Problem);
        if (_isGameRunning()) return OperationResult<FortniteBackup>.Fail("Fortnite запущен. Закройте игру: она перезаписывает файл настроек при выходе.");
        if (plan.ChangeCount == 0) return OperationResult<FortniteBackup>.Ok(null, "Все найденные параметры уже имеют нужные значения.");

        bool wasReadOnly = false;
        FortniteBackup? backup = null;
        try
        {
            Directory.CreateDirectory(_backupDir);
            var ts = _clock.UtcNow;
            var backupPath = Path.Combine(_backupDir, $"GameUserSettings-{ts:yyyyMMdd-HHmmss}-{plan.Profile.Id}.ini");
            File.Copy(_configPath, backupPath, false);
            backup = new FortniteBackup(backupPath, ts, plan.Profile.Name);

            var original = File.ReadAllText(_configPath);
            var doc = IniDocument.Parse(original);
            foreach (var i in plan.Items.Where(x => x.Changes)) doc.TrySet(i.Key, i.Proposed);
            var text = doc.ToText();

            // проверка до записи
            var check = IniDocument.Parse(text);
            foreach (var i in plan.Items.Where(x => x.Changes))
                if (!check.TryGet(i.Key, out var v) || v != i.Proposed) throw new InvalidOperationException("Проверка перед записью не пройдена: " + i.Key);

            var attrs = File.GetAttributes(_configPath);
            wasReadOnly = (attrs & FileAttributes.ReadOnly) != 0;
            if (wasReadOnly) File.SetAttributes(_configPath, attrs & ~FileAttributes.ReadOnly);
            File.WriteAllText(_configPath, text, new UTF8Encoding(false));

            var after = IniDocument.Parse(File.ReadAllText(_configPath));
            foreach (var i in plan.Items.Where(x => x.Changes))
                if (!after.TryGet(i.Key, out var v) || v != i.Proposed) throw new InvalidOperationException("Проверка после записи не пройдена: " + i.Key);

            if (wasReadOnly) File.SetAttributes(_configPath, File.GetAttributes(_configPath) | FileAttributes.ReadOnly);
            _log.Action(new(_clock.UtcNow, "Fortnite", $"Профиль {plan.Profile.Name}",
                string.Join("; ", plan.Items.Where(x => x.Changes).Select(x => $"{x.Key}={x.Current}")),
                string.Join("; ", plan.Items.Where(x => x.Changes).Select(x => $"{x.Key}={x.Proposed}")), "OK", null, $"Восстановить файл из {backupPath}"));
            return OperationResult<FortniteBackup>.Ok(backup, $"Изменено параметров: {plan.ChangeCount}. Резервная копия сохранена.");
        }
        catch (Exception ex)
        {
            if (backup is not null)
            {
                try { File.SetAttributes(_configPath, FileAttributes.Normal); File.Copy(backup.FilePath, _configPath, true); } catch { }
                try { if (wasReadOnly) File.SetAttributes(_configPath, File.GetAttributes(_configPath) | FileAttributes.ReadOnly); } catch { }
            }
            _log.Error("Fortnite", "Не удалось применить профиль; файл восстановлен из копии", ex);
            return OperationResult<FortniteBackup>.Fail("Не удалось применить профиль: " + ex.Message + ". Исходный файл восстановлен.", ex);
        }
    }

    public IReadOnlyList<FortniteBackup> ListBackups()
    {
        if (!Directory.Exists(_backupDir)) return Array.Empty<FortniteBackup>();
        return Directory.GetFiles(_backupDir, "GameUserSettings-*.ini").Select(f => new FortniteBackup(f, File.GetCreationTimeUtc(f), Path.GetFileNameWithoutExtension(f)))
            .OrderByDescending(b => b.CreatedUtc).ToList();
    }

    public OperationResult Restore(FortniteBackup backup, UserConfirmation confirmation)
    {
        if (!confirmation.Confirmed) return OperationResult.Fail("Не подтверждено пользователем.");
        if (_isGameRunning()) return OperationResult.Fail("Fortnite запущен. Закройте игру.");
        if (!File.Exists(backup.FilePath)) return OperationResult.Fail("Файл резервной копии не найден.");
        FileAttributes? originalAttributes = null;
        try
        {
            if (File.Exists(_configPath))
            {
                originalAttributes = File.GetAttributes(_configPath);
                if ((originalAttributes.Value & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(_configPath, originalAttributes.Value & ~FileAttributes.ReadOnly);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(_configPath)!);
            File.Copy(backup.FilePath, _configPath, true);
            if (originalAttributes.HasValue) File.SetAttributes(_configPath, originalAttributes.Value);
            if (!File.ReadAllBytes(_configPath).AsSpan().SequenceEqual(File.ReadAllBytes(backup.FilePath)))
                return OperationResult.Fail("Проверка восстановления не пройдена.");
            _log.Action(new(_clock.UtcNow, "Fortnite", "Восстановление настроек", null, backup.FilePath, "OK, проверено"));
            return OperationResult.Ok("Файл настроек восстановлен и проверен.");
        }
        catch (Exception ex)
        {
            if (originalAttributes.HasValue && File.Exists(_configPath))
            {
                try { File.SetAttributes(_configPath, originalAttributes.Value); } catch { }
            }
            return OperationResult.Fail("Не удалось восстановить: " + ex.Message, ex);
        }
    }
}
