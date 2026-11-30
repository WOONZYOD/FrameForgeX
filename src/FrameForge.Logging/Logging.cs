using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using FrameForge.Core;

namespace FrameForge.Logging;

public sealed record LogEntry(DateTimeOffset Time, string Level, string Module, string Message, string? Exception, ActionRecord? Action);

public static class LogSanitizer
{
    private static readonly Regex Secret = new(@"(?i)\b(password|passwd|pwd|token|secret|api[_-]?key|authorization)\b\s*[=:]\s*\S+", RegexOptions.Compiled);
    private static readonly Regex UserDir = new(@"(?i)([A-Z]:\\Users\\)[^\\/\s""]+", RegexOptions.Compiled);

    public static string Redact(string? s)
    {
        if (string.IsNullOrEmpty(s)) return s ?? "";
        s = Secret.Replace(s, m => m.Groups[1].Value + "=<скрыто>");
        s = UserDir.Replace(s, "$1<user>");
        return s;
    }
}

/// <summary>Структурированный журнал: по одному JSON-объекту в строке, файл на каждый день.</summary>
public sealed class JsonlFileLog : IFfLog
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _dir;
    private readonly IClock _clock;
    private readonly object _gate = new();

    public JsonlFileLog(string logsDir, IClock? clock = null, int retentionFiles = 14)
    {
        _dir = logsDir;
        _clock = clock ?? SystemClock.Instance;
        Directory.CreateDirectory(_dir);
        Prune(retentionFiles);
    }

    private string CurrentFile => Path.Combine(_dir, $"frameforge-{_clock.UtcNow.UtcDateTime:yyyyMMdd}.jsonl");

    private void Prune(int keep)
    {
        try
        {
            foreach (var f in Directory.GetFiles(_dir, "frameforge-*.jsonl").OrderByDescending(f => f).Skip(keep))
                File.Delete(f);
        }
        catch { /* журнал не должен ронять приложение */ }
    }

    private void Write(LogEntry e)
    {
        try
        {
            var line = JsonSerializer.Serialize(e, JsonOptions);
            lock (_gate) File.AppendAllText(CurrentFile, line + Environment.NewLine, Encoding.UTF8);
        }
        catch { /* ошибка записи журнала не должна прерывать операцию */ }
    }

    public void Info(string module, string message) =>
        Write(new(_clock.UtcNow, "INFO", module, LogSanitizer.Redact(message), null, null));

    public void Warn(string module, string message) =>
        Write(new(_clock.UtcNow, "WARN", module, LogSanitizer.Redact(message), null, null));

    public void Error(string module, string message, Exception? ex = null) =>
        Write(new(_clock.UtcNow, "ERROR", module, LogSanitizer.Redact(message), ex is null ? null : LogSanitizer.Redact(ex.ToString()), null));

    public void Action(ActionRecord r)
    {
        var safe = r with
        {
            OldValue = r.OldValue is null ? null : LogSanitizer.Redact(r.OldValue),
            NewValue = r.NewValue is null ? null : LogSanitizer.Redact(r.NewValue),
            Error = r.Error is null ? null : LogSanitizer.Redact(r.Error)
        };
        Write(new(r.Time, "ACTION", r.Module, $"{r.Action}: {r.Result}", null, safe));
    }

    /// <summary>Читает последние записи (новые — в конце).</summary>
    public IReadOnlyList<LogEntry> ReadRecent(int max = 500, string? levelFilter = null)
    {
        var result = new List<LogEntry>();
        try
        {
            foreach (var f in Directory.GetFiles(_dir, "frameforge-*.jsonl").OrderByDescending(f => f))
            {
                string[] lines;
                lock (_gate) lines = File.ReadAllLines(f, Encoding.UTF8);
                for (int i = lines.Length - 1; i >= 0 && result.Count < max; i--)
                {
                    try
                    {
                        var e = JsonSerializer.Deserialize<LogEntry>(lines[i], JsonOptions);
                        if (e is null) continue;
                        if (levelFilter is not null && !e.Level.Equals(levelFilter, StringComparison.OrdinalIgnoreCase)) continue;
                        result.Add(e);
                    }
                    catch (JsonException) { }
                }
                if (result.Count >= max) break;
            }
        }
        catch { }
        result.Reverse();
        return result;
    }
}

public enum ReportFormat { Txt, Json }

public static class ReportExporter
{
    public static string ToText(ReportDocument doc)
    {
        var sb = new StringBuilder();
        sb.AppendLine(doc.Title);
        sb.AppendLine(new string('=', Math.Max(8, doc.Title.Length)));
        sb.AppendLine($"Сформирован (UTC): {doc.GeneratedUtc:yyyy-MM-dd HH:mm:ss}   Версия: {doc.AppVersion}");
        foreach (var s in doc.Sections)
        {
            sb.AppendLine();
            sb.AppendLine("## " + s.Title);
            foreach (var l in s.Lines) sb.AppendLine(LogSanitizer.Redact(l));
        }
        return sb.ToString();
    }

    public static string ToJson(ReportDocument doc)
    {
        var safe = doc with
        {
            Sections = doc.Sections.Select(s => new ReportSection(s.Title, s.Lines.Select(LogSanitizer.Redact).ToList())).ToList()
        };
        return JsonSerializer.Serialize(safe, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            Converters = { new JsonStringEnumConverter() }
        });
    }

    public static string Save(ReportDocument doc, string directory, string baseName, ReportFormat format)
    {
        Directory.CreateDirectory(directory);
        var ext = format == ReportFormat.Txt ? "txt" : "json";
        var path = Path.Combine(directory, $"{baseName}-{doc.GeneratedUtc:yyyyMMdd-HHmmss}.{ext}");
        File.WriteAllText(path, format == ReportFormat.Txt ? ToText(doc) : ToJson(doc), new UTF8Encoding(true));
        return path;
    }
}
