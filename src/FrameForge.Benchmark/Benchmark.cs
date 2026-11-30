using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using FrameForge.Core;

namespace FrameForge.Benchmark;

/// <summary>
/// Определения метрик (фиксированы, чтобы результаты были сопоставимы):
/// Average FPS = число кадров / суммарное время; 1% Low / 0.1% Low = FPS, соответствующий СРЕДНЕМУ времени самых медленных 1% / 0.1% кадров;
/// Stutter = кадр дольше 2.5 × медианного времени кадра; Pacing = среднее |Δ| времён соседних кадров.
/// </summary>
public sealed record FrameStats(int Frames, double DurationSec, double AvgFps, double Low1Fps, double Low01Fps,
    double MedianFrameTimeMs, double P99FrameTimeMs, double StdDevMs, double PacingMeanAbsDiffMs, int StutterCount);

public static class FrameAnalyzer
{
    public static FrameStats? Analyze(IReadOnlyList<double> frameTimesMs)
    {
        var ft = frameTimesMs.Where(x => x > 0 && !double.IsNaN(x) && !double.IsInfinity(x)).ToList();
        if (ft.Count < 2) return null;
        double totalMs = ft.Sum();
        var asc = ft.OrderBy(x => x).ToArray();
        var desc = ft.OrderByDescending(x => x).ToArray();

        double LowFps(double fraction)
        {
            int n = Math.Max(1, (int)Math.Ceiling(ft.Count * fraction));
            double mean = desc.Take(n).Average();
            return 1000.0 / mean;
        }

        double median = StatsMath.Percentile(asc, 50);
        double pacing = 0;
        for (int i = 1; i < ft.Count; i++) pacing += Math.Abs(ft[i] - ft[i - 1]);
        pacing /= ft.Count - 1;

        return new FrameStats(ft.Count, totalMs / 1000.0, ft.Count / (totalMs / 1000.0), LowFps(0.01), LowFps(0.001),
            median, StatsMath.Percentile(asc, 99), StatsMath.StdDev(ft), pacing, ft.Count(x => x > 2.5 * median));
    }
}

public static class PresentMonCsv
{
    private static readonly string[] FrameTimeColumns = { "MsBetweenPresents", "FrameTime", "msBetweenPresents" };
    private static readonly string[] ProcessColumns = { "Application", "ProcessName" };

    private static List<string> SplitCsv(string line)
    {
        var r = new List<string>(); var sb = new System.Text.StringBuilder(); bool q = false;
        foreach (var ch in line)
        {
            if (ch == '"') q = !q;
            else if (ch == ',' && !q) { r.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(ch);
        }
        r.Add(sb.ToString());
        return r;
    }

    /// <summary>Читает времена кадров (мс) из CSV PresentMon (1.x: MsBetweenPresents, 2.x: FrameTime). processName — фильтр по приложению.</summary>
    public static OperationResult<List<double>> Parse(TextReader reader, string? processName = null)
    {
        var header = reader.ReadLine();
        if (header is null) return OperationResult<List<double>>.Fail("Файл пуст.");
        var cols = SplitCsv(header.TrimStart('﻿')).Select(c => c.Trim()).ToList();
        int ftIdx = cols.FindIndex(c => FrameTimeColumns.Contains(c, StringComparer.OrdinalIgnoreCase));
        if (ftIdx < 0) return OperationResult<List<double>>.Fail("Не найден столбец MsBetweenPresents/FrameTime. Это не CSV PresentMon?");
        int pIdx = cols.FindIndex(c => ProcessColumns.Contains(c, StringComparer.OrdinalIgnoreCase));
        if (processName is not null && pIdx < 0)
            return OperationResult<List<double>>.Fail("Нельзя отфильтровать кадры: в CSV нет столбца Application или ProcessName.");
        var result = new List<double>();
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.Length == 0) continue;
            var f = SplitCsv(line);
            if (f.Count <= ftIdx) continue;
            if (processName is not null)
            {
                if (f.Count <= pIdx || !KeyEquals(f[pIdx].Trim(), processName)) continue;
            }
            if (double.TryParse(f[ftIdx], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) && ms > 0) result.Add(ms);
        }
        return result.Count == 0
            ? OperationResult<List<double>>.Fail("Подходящих кадров не найдено (проверьте имя процесса).")
            : OperationResult<List<double>>.Ok(result, $"Кадров: {result.Count}");
    }

    private static bool KeyEquals(string a, string b)
    {
        static string N(string s) => s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s[..^4] : s;
        return string.Equals(N(a), N(b), StringComparison.OrdinalIgnoreCase);
    }

    public static OperationResult<List<double>> ParseFile(string path, string? processName = null)
    {
        try { using var sr = new StreamReader(path); return Parse(sr, processName); }
        catch (Exception ex) { return OperationResult<List<double>>.Fail("Не удалось прочитать файл: " + ex.Message, ex); }
    }
}

public sealed record BenchmarkConditions(string Scene, string Resolution, string RenderMode, string FpsLimit, string ProfileName, int DurationSec);

public sealed record ResourceUsage(double? CpuAvg, double? GpuAvg, double? RamUsedAvgMb, double? VramPeakMb);

public sealed record BenchmarkRun(string Id, string Label, DateTimeOffset At, BenchmarkConditions Conditions, FrameStats Stats, ResourceUsage? Resources, string? CsvFile);

public sealed class BenchmarkStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private readonly string _dir;
    public BenchmarkStore(string dir) { _dir = dir; Directory.CreateDirectory(dir); }

    public void Save(BenchmarkRun run) => File.WriteAllText(Path.Combine(_dir, $"run-{run.Id}.json"), JsonSerializer.Serialize(run, Json));

    public IReadOnlyList<BenchmarkRun> List()
    {
        var list = new List<BenchmarkRun>();
        foreach (var f in Directory.GetFiles(_dir, "run-*.json"))
        {
            try { var r = JsonSerializer.Deserialize<BenchmarkRun>(File.ReadAllText(f), Json); if (r is not null) list.Add(r); } catch { }
        }
        return list.OrderByDescending(r => r.At).ToList();
    }

    public void Delete(string id) { try { File.Delete(Path.Combine(_dir, $"run-{id}.json")); } catch { } }
}

public sealed record MetricDelta(string Name, string Unit, double? Before, double? After, double? DeltaPercent, bool HigherIsBetter, string Verdict);

public sealed record ComparisonResult(IReadOnlyList<MetricDelta> Metrics, IReadOnlyList<string> Warnings);

public static class BenchmarkComparison
{
    public const double NoisePercent = 3.0;

    public static ComparisonResult Compare(BenchmarkRun? before, BenchmarkRun? after)
    {
        var warnings = new List<string>();
        if (before is null || after is null)
        {
            warnings.Add("Один из прогонов не измерен: сравнение невозможно («не измерено»).");
            return new(Array.Empty<MetricDelta>(), warnings);
        }

        void Check(string name, string a, string b) { if (!string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) warnings.Add($"Условия различаются: {name} («{a}» и «{b}»). Сравнение может быть некорректным."); }
        Check("сцена", before.Conditions.Scene, after.Conditions.Scene);
        Check("разрешение", before.Conditions.Resolution, after.Conditions.Resolution);
        Check("режим рендеринга", before.Conditions.RenderMode, after.Conditions.RenderMode);
        Check("лимит FPS", before.Conditions.FpsLimit, after.Conditions.FpsLimit);
        Check("профиль", before.Conditions.ProfileName, after.Conditions.ProfileName);

        var d1 = before.Stats.DurationSec; var d2 = after.Stats.DurationSec;
        if (Math.Abs(d1 - d2) / Math.Max(d1, d2) > 0.2) warnings.Add($"Длительности прогонов отличаются больше чем на 20% ({d1:0} с и {d2:0} с).");
        if (Math.Min(before.Stats.Frames, after.Stats.Frames) < 1000) warnings.Add("Менее 1000 кадров в одном из прогонов: 0.1% Low статистически ненадёжен.");
        warnings.Add($"Разница менее {NoisePercent:0}% считается неотличимой от обычного разброса между прогонами (эвристика). Для надёжности повторите каждый тест 3 раза и берите медиану.");

        MetricDelta M(string name, string unit, double b, double a, bool higherBetter)
        {
            double pct = b == 0 ? 0 : (a - b) / b * 100.0;
            string v = Math.Abs(pct) < NoisePercent ? "в пределах шума"
                : (pct > 0) == higherBetter ? "лучше" : "хуже";
            return new(name, unit, b, a, pct, higherBetter, v);
        }
        var s1 = before.Stats; var s2 = after.Stats;
        var metrics = new List<MetricDelta>
        {
            M("Average FPS", "FPS", s1.AvgFps, s2.AvgFps, true),
            M("1% Low", "FPS", s1.Low1Fps, s2.Low1Fps, true),
            M("0.1% Low", "FPS", s1.Low01Fps, s2.Low01Fps, true),
            M("Медианное время кадра", "мс", s1.MedianFrameTimeMs, s2.MedianFrameTimeMs, false),
            M("99-й перцентиль времени кадра", "мс", s1.P99FrameTimeMs, s2.P99FrameTimeMs, false),
            M("Неравномерность (Pacing)", "мс", s1.PacingMeanAbsDiffMs, s2.PacingMeanAbsDiffMs, false),
            M("Число подвисаний", "шт", s1.StutterCount, s2.StutterCount, false),
        };
        if (before.Resources?.CpuAvg is double c1 && after.Resources?.CpuAvg is double c2) metrics.Add(M("CPU (среднее)", "%", c1, c2, false));
        if (before.Resources?.GpuAvg is double g1 && after.Resources?.GpuAvg is double g2) metrics.Add(M("GPU (среднее)", "%", g1, g2, false));
        return new(metrics, warnings);
    }
}

public enum PresentMonStyle { V2DoubleDash, V1SingleDash }

public static class PresentMonRunner
{
    public static string BuildArguments(PresentMonStyle style, string processName, string outputCsv, int seconds)
    {
        var d = style == PresentMonStyle.V2DoubleDash ? "--" : "-";
        return $"{d}process_name \"{processName}\" {d}output_file \"{outputCsv}\" {d}timed {seconds} {d}terminate_after_timed";
    }

    /// <summary>Запускает PresentMon (его нужно скачать отдельно; лицензия MIT). Для сбора событий ETW нужны права администратора или группа «Performance Log Users».</summary>
    public static async Task<OperationResult> RunAsync(string presentMonExe, PresentMonStyle style, string processName, string outputCsv, int seconds, CancellationToken ct)
    {
        if (!File.Exists(presentMonExe)) return OperationResult.Fail("PresentMon не найден: " + presentMonExe);
        try
        {
            var psi = new ProcessStartInfo(presentMonExe, BuildArguments(style, processName, outputCsv, seconds))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("Процесс не запустился.");
            using var reg = ct.Register(() => { try { if (!p.HasExited) p.Kill(); } catch { } });
            // Оба перенаправленных канала нужно читать одновременно: иначе заполненный stdout
            // может заблокировать PresentMon, пока приложение ждёт завершения stderr.
            var stdoutTask = p.StandardOutput.ReadToEndAsync(ct);
            var stderrTask = p.StandardError.ReadToEndAsync(ct);
            await p.WaitForExitAsync(ct).ConfigureAwait(false);
            var output = await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
            var err = output[1];
            if (p.ExitCode != 0) return OperationResult.Fail($"PresentMon завершился с кодом {p.ExitCode}. {err.Trim()}");
            if (!File.Exists(outputCsv)) return OperationResult.Fail("PresentMon не создал файл. " + err.Trim());
            return OperationResult.Ok("Запись завершена.");
        }
        catch (OperationCanceledException) { return OperationResult.Fail("Отменено."); }
        catch (Exception ex) { return OperationResult.Fail("Ошибка запуска PresentMon: " + ex.Message, ex); }
    }
}
