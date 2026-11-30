using FrameForge.Core;

namespace FrameForge.Cleanup;

public sealed record CleanupCategory(
    string Id, string Title, string Purpose, string Consequences, bool SelectedByDefault, bool RequiresAdmin,
    IReadOnlyList<string> Roots, Func<FileInfo, DateTime, bool> Filter, bool Recursive = true);

public sealed record CleanupItem(string Path, long SizeBytes, DateTime LastWriteUtc, string CategoryId);

public sealed record CategoryScan(CleanupCategory Category, IReadOnlyList<CleanupItem> Items)
{
    public long TotalBytes => Items.Sum(i => i.SizeBytes);
}

public sealed record CleanupScanResult(IReadOnlyList<CategoryScan> Categories, TimeSpan Duration);

public sealed record CleanupDeleteResult(int Deleted, int Skipped, long FreedBytes, IReadOnlyList<string> Errors, bool DryRun);

/// <summary>
/// Безопасное правило путей: удалять можно только файлы ВНУТРИ разрешённых корневых каталогов категории,
/// не следуя по ссылкам (junction/symlink) и никогда не удаляя корни дисков и профильные каталоги.
/// </summary>
public static class CleanupSafety
{
    private static readonly StringComparison Cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static string Full(string p) => Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    public static bool IsDangerousRoot(string root)
    {
        var r = Full(root);
        if (string.IsNullOrWhiteSpace(r)) return true;
        var pathRoot = Path.GetPathRoot(r)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(r, pathRoot, Cmp) || r.Length <= 3) return true;

        var forbidden = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        };
        return forbidden.Where(f => !string.IsNullOrEmpty(f)).Any(f => string.Equals(Full(f), r, Cmp));
    }

    public static bool IsInside(string root, string path)
    {
        var r = Full(root) + Path.DirectorySeparatorChar;
        var p = Full(path);
        return p.StartsWith(r, Cmp);
    }

    /// <summary>Проверяет корень, сам файл и каждый родительский каталог: ни один не должен быть junction/symlink.</summary>
    public static bool IsPathSafe(string root, string path)
    {
        if (IsDangerousRoot(root) || !IsInside(root, path)) return false;
        var fullRoot = Full(root);
        var fullPath = Full(path);
        if (IsReparsePoint(fullPath)) return false;

        // Проверяем также родителей корня: сам Temp-каталог может находиться под junction.
        var ancestor = fullRoot;
        while (ancestor is not null)
        {
            if (IsReparsePoint(ancestor)) return false;
            var parent = Path.GetDirectoryName(ancestor);
            if (string.IsNullOrEmpty(parent) || string.Equals(Full(parent), Full(ancestor), Cmp)) break;
            ancestor = parent;
        }

        var current = Path.GetDirectoryName(fullPath);
        while (current is not null)
        {
            if (IsReparsePoint(current)) return false;
            if (string.Equals(Full(current), fullRoot, Cmp)) return true;
            if (!IsInside(fullRoot, current)) return false;
            current = Path.GetDirectoryName(current);
        }
        return false;
    }

    public static bool IsReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; } catch { return true; }
    }
}

public sealed class CleanupEngine
{
    private readonly IReadOnlyList<CleanupCategory> _categories;
    private readonly IFfLog _log;
    private readonly IClock _clock;
    private readonly IRecycleBinService? _recycleBin;

    public CleanupEngine(IReadOnlyList<CleanupCategory> categories, IFfLog log, IClock? clock = null, IRecycleBinService? recycleBin = null)
    {
        _categories = categories; _log = log; _clock = clock ?? SystemClock.Instance; _recycleBin = recycleBin;
    }

    public IReadOnlyList<CleanupCategory> Categories => _categories;

    public CleanupScanResult Scan(CancellationToken ct = default)
    {
        var started = DateTime.UtcNow;
        var list = new List<CategoryScan>();
        foreach (var cat in _categories)
        {
            ct.ThrowIfCancellationRequested();
            var items = new List<CleanupItem>();
            foreach (var root in cat.Roots)
            {
                if (CleanupSafety.IsDangerousRoot(root) || !Directory.Exists(root) || CleanupSafety.IsReparsePoint(root)) continue;
                try { Walk(root, cat, items, ct); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { _log.Warn("Cleanup", $"Пропущен каталог {root}: {ex.Message}"); }
            }
            list.Add(new CategoryScan(cat, items));
        }
        return new CleanupScanResult(list, DateTime.UtcNow - started);
    }

    private void Walk(string root, CleanupCategory cat, List<CleanupItem> output, CancellationToken ct)
    {
        var stack = new Stack<string>();
        stack.Push(root);
        var now = _clock.UtcNow.UtcDateTime;
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir))
                {
                    try
                    {
                        if (CleanupSafety.IsReparsePoint(f)) continue;
                        var fi = new FileInfo(f);
                        if (!cat.Filter(fi, now)) continue;
                        output.Add(new CleanupItem(f, fi.Length, fi.LastWriteTimeUtc, cat.Id));
                    }
                    catch { }
                }
            }
            catch { /* ошибка перечисления одной папки не должна прерывать всю категорию */ }
            if (!cat.Recursive) continue;
            try
            {
                foreach (var d in Directory.EnumerateDirectories(dir))
                {
                    try { if (!CleanupSafety.IsReparsePoint(d)) stack.Push(d); } catch { }
                }
            }
            catch { }
        }
    }

    /// <summary>Удаляет ТОЛЬКО перечисленные элементы, повторно проверяя безопасность каждого пути.</summary>
    public Task<CleanupDeleteResult> DeleteAsync(IEnumerable<CleanupItem> items, UserConfirmation confirmation, bool dryRun, CancellationToken ct = default)
    {
        var list = items.ToList();
        return Task.Run(() => DeleteCore(list, confirmation, dryRun, ct), ct);
    }

    private CleanupDeleteResult DeleteCore(List<CleanupItem> items, UserConfirmation confirmation, bool dryRun, CancellationToken ct)
    {
        if (!confirmation.Confirmed) return new(0, items.Count, 0, new[] { "Не подтверждено пользователем." }, dryRun);

        var cats = _categories.ToDictionary(c => c.Id);
        int deleted = 0, skipped = 0; long freed = 0;
        var errors = new List<string>();
        foreach (var it in items)
        {
            ct.ThrowIfCancellationRequested();
            if (!cats.TryGetValue(it.CategoryId, out var cat)) { skipped++; errors.Add($"Неизвестная категория: {it.Path}"); continue; }
            bool safePath = cat.Roots.Any(r => CleanupSafety.IsPathSafe(r, it.Path));
            if (!safePath) { skipped++; errors.Add($"Путь вне безопасного каталога или содержит junction/symlink, пропущено: {it.Path}"); continue; }
            if (!File.Exists(it.Path)) { skipped++; continue; }
            try
            {
                if (!dryRun) File.Delete(it.Path);
                deleted++; freed += it.SizeBytes;
            }
            catch (Exception ex) { skipped++; errors.Add($"{it.Path}: {ex.Message}"); } // файл занят программой — нормально
        }

        _log.Action(new(_clock.UtcNow, "Cleanup", dryRun ? "Очистка (пробный прогон)" : "Очистка", $"{items.Count} элементов",
            $"удалено {deleted}, освобождено {StatsMath.Bytes(freed)}, пропущено {skipped}", errors.Count == 0 ? "OK" : "частично",
            errors.Count == 0 ? null : $"{errors.Count} предупреждений", "Удалённые файлы не восстанавливаются; кэши пересоздаются приложениями"));
        return new(deleted, skipped, freed, errors, dryRun);
    }

    public (long Bytes, long Items)? QueryRecycleBin() => _recycleBin?.Query();

    public OperationResult EmptyRecycleBin(UserConfirmation confirmation)
    {
        if (!confirmation.Confirmed) return OperationResult.Fail("Не подтверждено пользователем.");
        if (_recycleBin is null) return OperationResult.Fail("Служба корзины недоступна.");
        var r = _recycleBin.Empty();
        _log.Action(new(_clock.UtcNow, "Cleanup", "Очистка корзины", null, null, r.Success ? "OK" : "ОШИБКА", r.Success ? null : r.Message, "Не восстанавливается"));
        return r;
    }
}

public static class CleanupCatalog
{
    private static string Env(Environment.SpecialFolder f) => Environment.GetFolderPath(f);

    public static IReadOnlyList<CleanupCategory> CreateDefault()
    {
        var local = Env(Environment.SpecialFolder.LocalApplicationData);
        var tempUser = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar);
        var downloads = Path.Combine(Env(Environment.SpecialFolder.UserProfile), "Downloads");
        var older = (Func<FileInfo, DateTime, bool>)((fi, now) => now - fi.LastWriteTimeUtc > TimeSpan.FromHours(24));

        IReadOnlyList<string> Chromium(string vendorPath)
        {
            var userData = Path.Combine(local, vendorPath, "User Data");
            var roots = new List<string>();
            if (!Directory.Exists(userData)) return roots;
            try
            {
                foreach (var prof in Directory.GetDirectories(userData))
                {
                    var n = Path.GetFileName(prof);
                    if (n != "Default" && !n.StartsWith("Profile ", StringComparison.Ordinal)) continue;
                    roots.Add(Path.Combine(prof, "Cache"));
                    roots.Add(Path.Combine(prof, "Code Cache"));
                    roots.Add(Path.Combine(prof, "GPUCache"));
                }
            }
            catch { }
            return roots;
        }

        IReadOnlyList<string> Firefox()
        {
            var root = Path.Combine(local, "Mozilla", "Firefox", "Profiles");
            var roots = new List<string>();
            if (!Directory.Exists(root)) return roots;
            try { foreach (var p in Directory.GetDirectories(root)) roots.Add(Path.Combine(p, "cache2")); } catch { }
            return roots;
        }

        return new List<CleanupCategory>
        {
            new("temp.user", "Временные файлы пользователя (TEMP)", "Временные файлы программ в каталоге TEMP.",
                "Файлы старше 24 часов. Используемые в данный момент файлы пропускаются. Программы создадут нужные файлы заново.", true, false,
                new[] { tempUser }, older),
            new("cache.nvidia.shader", "Кэш шейдеров NVIDIA (DXCache/GLCache)", "Скомпилированные шейдеры драйвера.",
                "После очистки игры заново компилируют шейдеры: возможны подвисания и повышенная нагрузка при следующих запусках. Прироста FPS очистка НЕ даёт.", false, false,
                new[] { Path.Combine(local, "NVIDIA", "DXCache"), Path.Combine(local, "NVIDIA", "GLCache") }, (fi, n) => true),
            new("cache.d3d.shader", "Кэш шейдеров DirectX (D3DSCache)", "Кэш шейдеров DirectX.",
                "После очистки возможны подвисания при перекомпиляции шейдеров. Прироста FPS очистка НЕ даёт.", false, false,
                new[] { Path.Combine(local, "D3DSCache") }, (fi, n) => true),
            new("cache.browser.chromium", "Кэш браузеров на Chromium (Chrome, Edge, Brave)", "Кэш страниц, код и GPU-кэш. Не затрагивает пароли, закладки, cookie и историю.",
                "Сайты при следующей загрузке будут открываться чуть дольше. Закройте браузер для полной очистки.", false, false,
                Chromium(Path.Combine("Google", "Chrome")).Concat(Chromium(Path.Combine("Microsoft", "Edge")))
                    .Concat(Chromium(Path.Combine("BraveSoftware", "Brave-Browser"))).ToList(), (fi, n) => true),
            new("cache.browser.firefox", "Кэш Firefox", "Кэш страниц Firefox (cache2). Не затрагивает пароли и закладки.",
                "Сайты при следующей загрузке будут открываться чуть дольше.", false, false, Firefox(), (fi, n) => true),
            new("installers.old", "Старые установщики в «Загрузках» (старше 90 дней)", "Файлы .exe/.msi/.msix, не изменявшиеся более 90 дней.",
                "ВНИМАНИЕ: FrameForge не может достоверно определить назначение файла. Отметьте вручную только то, что точно не нужно. Файлы удаляются без корзины.", false, false,
                new[] { downloads }, (fi, n) =>
                    new[] { ".exe", ".msi", ".msix" }.Contains(fi.Extension, StringComparer.OrdinalIgnoreCase) && n - fi.LastWriteTimeUtc > TimeSpan.FromDays(90), Recursive: false),
        };
    }
}
