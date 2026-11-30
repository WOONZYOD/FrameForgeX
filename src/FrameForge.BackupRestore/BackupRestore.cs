using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FrameForge.Core;
using Microsoft.Data.Sqlite;

namespace FrameForge.BackupRestore;

public enum ChangeStatus { Pending, Applied, Failed, RolledBack, RollbackFailed }

/// <summary>Состояние одного параметра реестра ДО изменения. Previous == null означает «значения не было».</summary>
public sealed record RegistrySnapshot(RegHive Hive, string SubKey, string Name, RegValue? Previous);

public sealed record ChangeRecord
{
    public string ChangeId { get; init; } = "";
    public string TweakId { get; init; } = "";
    public string Description { get; init; } = "";
    public string? RunId { get; init; }
    public DateTimeOffset CreatedUtc { get; init; }
    public ChangeStatus Status { get; init; }
    public List<RegistrySnapshot> Registry { get; init; } = new();
    public string? PreviousPowerScheme { get; init; }
    public string? AppliedPowerScheme { get; init; }
    public bool RebootRequired { get; init; }
    public string? RegFilePath { get; init; }
    public DateTimeOffset? RolledBackUtc { get; init; }
    public string? ErrorMessage { get; init; }
}

/// <summary>Формирует .reg-файл с ИСХОДНЫМИ значениями (импорт возвращает систему к состоянию до изменения).</summary>
public static class RegFileExporter
{
    public static string Export(IEnumerable<RegistrySnapshot> snapshots)
    {
        var sb = new StringBuilder();
        sb.Append("Windows Registry Editor Version 5.00\r\n");
        foreach (var g in snapshots.GroupBy(s => (s.Hive, Key: s.SubKey.Trim('\\').ToLowerInvariant())))
        {
            var first = g.First();
            sb.Append("\r\n[").Append(RegistryPaths.HiveName(first.Hive)).Append('\\').Append(first.SubKey.Trim('\\')).Append("]\r\n");
            foreach (var s in g)
            {
                var n = s.Name.Length == 0 ? "@" : "\"" + Escape(s.Name) + "\"";
                sb.Append(n).Append('=');
                if (s.Previous is null) { sb.Append("-\r\n"); continue; }
                var v = s.Previous;
                switch (v.Kind)
                {
                    case RegKind.DWord: sb.Append("dword:").Append(v.AsDWord().ToString("x8", CultureInfo.InvariantCulture)); break;
                    case RegKind.String: sb.Append('"').Append(Escape(v.Text)).Append('"'); break;
                    case RegKind.QWord: sb.Append("hex(b):").Append(HexList(BitConverter.GetBytes(v.AsQWord()))); break;
                    case RegKind.ExpandString:
                        sb.Append("hex(2):").Append(HexList(Encoding.Unicode.GetBytes(v.Text + "\0"))); break;
                    default: sb.Append("hex:").Append(HexList(v.AsBytes())); break;
                }
                sb.Append("\r\n");
            }
        }
        return sb.ToString();
    }

    private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");
    private static string HexList(byte[] b) => string.Join(",", b.Select(x => x.ToString("x2", CultureInfo.InvariantCulture)));
}

/// <summary>История изменений в SQLite. Запись создаётся ДО применения изменения.</summary>
public sealed class ChangeHistoryStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    private readonly string _connectionString;

    public ChangeHistoryStore(string dbPath)
    {
        var full = Path.GetFullPath(dbPath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = full, Pooling = false }.ToString();
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText =
            "CREATE TABLE IF NOT EXISTS changes(" +
            "change_id TEXT PRIMARY KEY, tweak_id TEXT NOT NULL, run_id TEXT, created_utc TEXT NOT NULL, " +
            "status TEXT NOT NULL, json TEXT NOT NULL);" +
            "CREATE INDEX IF NOT EXISTS ix_changes_run ON changes(run_id);";
        cmd.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        return c;
    }

    public void Save(ChangeRecord r)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText =
            "INSERT OR REPLACE INTO changes(change_id, tweak_id, run_id, created_utc, status, json) " +
            "VALUES($id,$tweak,$run,$created,$status,$json)";
        cmd.Parameters.AddWithValue("$id", r.ChangeId);
        cmd.Parameters.AddWithValue("$tweak", r.TweakId);
        cmd.Parameters.AddWithValue("$run", (object?)r.RunId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$created", r.CreatedUtc.ToString("o", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$status", r.Status.ToString());
        cmd.Parameters.AddWithValue("$json", JsonSerializer.Serialize(r, Json));
        cmd.ExecuteNonQuery();
    }

    public ChangeRecord? Get(string changeId)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT json FROM changes WHERE change_id=$id";
        cmd.Parameters.AddWithValue("$id", changeId);
        var s = cmd.ExecuteScalar() as string;
        return s is null ? null : JsonSerializer.Deserialize<ChangeRecord>(s, Json);
    }

    public IReadOnlyList<ChangeRecord> List(int limit = 1000) => Query("ORDER BY created_utc DESC LIMIT $limit", ("$limit", limit));

    public IReadOnlyList<ChangeRecord> ListByRun(string runId) => Query("WHERE run_id=$run ORDER BY created_utc ASC", ("$run", runId));

    private IReadOnlyList<ChangeRecord> Query(string tail, params (string Name, object Value)[] ps)
    {
        var list = new List<ChangeRecord>();
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT json FROM changes " + tail;
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        using var rd = cmd.ExecuteReader();
        while (rd.Read())
        {
            var r = JsonSerializer.Deserialize<ChangeRecord>(rd.GetString(0), Json);
            if (r is not null) list.Add(r);
        }
        return list;
    }
}
