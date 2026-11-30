using System.Globalization;

namespace FrameForge.Core;

public enum RiskLevel { None, Low, Medium, High }

/// <summary>Достоверность доказательств эффекта (не обещание прироста).</summary>
public enum EvidenceLevel
{
    /// <summary>Документированное поведение, эффект воспроизводим (но величина зависит от системы).</summary>
    Established,
    /// <summary>Механизм документирован, эффект зависит от игры/драйвера/железа.</summary>
    Plausible,
    /// <summary>Эффект не подтверждён измерениями.</summary>
    Weak,
    /// <summary>Косметическая настройка Windows, к FPS отношения не имеет.</summary>
    Cosmetic,
    /// <summary>Только проверка состояния, ничего не меняется.</summary>
    Diagnostic
}

public enum RequiredRights { User, Administrator }

public enum TweakCategory { Gaming, Performance, Cpu, Gpu, Memory, Network, Storage, Input, Privacy, Security }

public enum ProcessCategory { WindowsSystem, Driver, Security, Gaming, UserApplication, BackgroundApplication, Unknown }

public enum SignatureState { Unknown, Signed, Unsigned, Invalid }

public enum CloseSafety { Safe, SafeWithWarning, Protected }

public sealed record OperationResult(bool Success, string Message, Exception? Error = null)
{
    public static OperationResult Ok(string message = "OK") => new(true, message);
    public static OperationResult Fail(string message, Exception? error = null) => new(false, message, error);
}

public sealed record OperationResult<T>(bool Success, string Message, T? Value = default, Exception? Error = null)
{
    public static OperationResult<T> Ok(T? value, string message = "OK") => new(true, message, value);
    public static OperationResult<T> Fail(string message, Exception? error = null) => new(false, message, default, error);
}

/// <summary>
/// Явное подтверждение пользователя. Любая операция, изменяющая систему, требует Confirmed == true.
/// Создаётся только после показа диалога с описанием изменений, рисков и способа отката.
/// </summary>
public sealed record UserConfirmation(bool Confirmed, string Source = "UI")
{
    public static readonly UserConfirmation Denied = new(false, "denied");
}

public interface IClock { DateTimeOffset UtcNow { get; } }

public sealed class SystemClock : IClock
{
    public static readonly SystemClock Instance = new();
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

public sealed record ActionRecord(
    DateTimeOffset Time, string Module, string Action, string? OldValue, string? NewValue,
    string Result, string? Error = null, string? RollbackMethod = null, string? ChangeId = null);

public interface IFfLog
{
    void Info(string module, string message);
    void Warn(string module, string message);
    void Error(string module, string message, Exception? ex = null);
    void Action(ActionRecord record);
}

public sealed class NullLog : IFfLog
{
    public static readonly NullLog Instance = new();
    public void Info(string module, string message) { }
    public void Warn(string module, string message) { }
    public void Error(string module, string message, Exception? ex = null) { }
    public void Action(ActionRecord record) { }
}

/// <summary>Журнал в памяти (тесты, режим демонстрации).</summary>
public sealed class MemoryLog : IFfLog
{
    private readonly object _gate = new();
    public List<ActionRecord> Actions { get; } = new();
    public List<string> Lines { get; } = new();
    public void Info(string module, string message) { lock (_gate) Lines.Add($"INFO {module}: {message}"); }
    public void Warn(string module, string message) { lock (_gate) Lines.Add($"WARN {module}: {message}"); }
    public void Error(string module, string message, Exception? ex = null) { lock (_gate) Lines.Add($"ERROR {module}: {message} {ex?.Message}"); }
    public void Action(ActionRecord record) { lock (_gate) Actions.Add(record); }
}

public sealed class AppPaths
{
    public string Root { get; }
    public string Logs => Path.Combine(Root, "logs");
    public string Backups => Path.Combine(Root, "backups");
    public string Reports => Path.Combine(Root, "reports");
    public string Sessions => Path.Combine(Root, "sessions");
    public string Benchmarks => Path.Combine(Root, "benchmarks");
    public string FortniteBackups => Path.Combine(Root, "fortnite-backups");
    public string Database => Path.Combine(Root, "frameforge.db");
    public string SettingsFile => Path.Combine(Root, "settings.json");

    public AppPaths(string root) { Root = root; }

    public static AppPaths Default() =>
        new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FrameForge"));

    public void EnsureCreated()
    {
        foreach (var d in new[] { Root, Logs, Backups, Reports, Sessions, Benchmarks, FortniteBackups })
            Directory.CreateDirectory(d);
    }
}

public sealed record ReportSection(string Title, IReadOnlyList<string> Lines);

public sealed record ReportDocument(
    string Title, DateTimeOffset GeneratedUtc, string AppVersion, IReadOnlyList<ReportSection> Sections);

public static class StatsMath
{
    public static double Mean(IReadOnlyList<double> v)
    {
        if (v.Count == 0) return double.NaN;
        double s = 0;
        for (int i = 0; i < v.Count; i++) s += v[i];
        return s / v.Count;
    }

    /// <summary>Стандартное отклонение генеральной совокупности.</summary>
    public static double StdDev(IReadOnlyList<double> v)
    {
        if (v.Count == 0) return double.NaN;
        var m = Mean(v);
        double s = 0;
        for (int i = 0; i < v.Count; i++) s += (v[i] - m) * (v[i] - m);
        return Math.Sqrt(s / v.Count);
    }

    /// <summary>Перцентиль с линейной интерполяцией. Вход обязан быть отсортирован по возрастанию.</summary>
    public static double Percentile(IReadOnlyList<double> sortedAscending, double p)
    {
        if (sortedAscending.Count == 0) return double.NaN;
        if (sortedAscending.Count == 1) return sortedAscending[0];
        p = Math.Clamp(p, 0, 100);
        double rank = p / 100.0 * (sortedAscending.Count - 1);
        int lo = (int)Math.Floor(rank);
        int hi = (int)Math.Ceiling(rank);
        double frac = rank - lo;
        return sortedAscending[lo] + (sortedAscending[hi] - sortedAscending[lo]) * frac;
    }

    public static double Median(IReadOnlyList<double> v)
    {
        if (v.Count == 0) return double.NaN;
        var s = v.OrderBy(x => x).ToArray();
        return Percentile(s, 50);
    }

    public static string Bytes(long bytes)
    {
        string[] u = { "Б", "КБ", "МБ", "ГБ", "ТБ" };
        double v = bytes; int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return string.Create(CultureInfo.InvariantCulture, $"{v:0.#} {u[i]}");
    }
}
