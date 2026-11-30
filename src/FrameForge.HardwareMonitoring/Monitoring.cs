using System.Diagnostics;
using System.Globalization;
using FrameForge.Core;

namespace FrameForge.HardwareMonitoring;

/// <summary>Один замер. null означает «не измерено/недоступно» — значения не выдумываются.</summary>
public sealed class MonitorSample
{
    public DateTimeOffset Time { get; set; }
    public double? CpuTotalPct { get; set; }
    public double[]? CpuLogicalPct { get; set; }
    public double[]? CpuCorePct { get; set; }
    public double? CpuMhz { get; set; }
    public double? CpuTempC { get; set; }
    public string? CpuTempSource { get; set; }
    public long? RamUsedBytes { get; set; }
    public long? RamTotalBytes { get; set; }
    public long? CommitUsedBytes { get; set; }
    public long? CommitLimitBytes { get; set; }
    public double? GpuUtilPct { get; set; }
    public double? GpuMemUsedMb { get; set; }
    public double? GpuMemTotalMb { get; set; }
    public double? GpuTempC { get; set; }
    public double? GpuClockMhz { get; set; }
    public double? GpuMemClockMhz { get; set; }
    public double? GpuPowerW { get; set; }
    public string? GpuName { get; set; }
    public string? GpuDriver { get; set; }
    public double? DiskReadBps { get; set; }
    public double? DiskWriteBps { get; set; }
    public double? NetRxBps { get; set; }
    public double? NetTxBps { get; set; }
}

public interface IMetricSource
{
    string Name { get; }
    void Collect(MonitorSample sample);
}

public sealed class RingBuffer<T>
{
    private readonly T[] _items;
    private int _start, _count;
    private readonly object _gate = new();
    public RingBuffer(int capacity) { _items = new T[Math.Max(1, capacity)]; }
    public int Count { get { lock (_gate) return _count; } }
    public void Add(T item)
    {
        lock (_gate)
        {
            if (_count < _items.Length) _items[(_start + _count++) % _items.Length] = item;
            else { _items[_start] = item; _start = (_start + 1) % _items.Length; }
        }
    }
    public T[] ToArray()
    {
        lock (_gate)
        {
            var r = new T[_count];
            for (int i = 0; i < _count; i++) r[i] = _items[(_start + i) % _items.Length];
            return r;
        }
    }
    public void Clear() { lock (_gate) { _start = 0; _count = 0; } }
}

/// <summary>Периодический сбор метрик. Частота настраивается (минимум 250 мс), вне опроса поток не работает.</summary>
public sealed class MonitoringService : IDisposable
{
    private readonly IReadOnlyList<IMetricSource> _sources;
    private readonly IClock _clock;
    private readonly IFfLog _log;
    private readonly HashSet<string> _reportedFailures = new();
    private readonly RingBuffer<MonitorSample> _history;
    private CancellationTokenSource? _cts;
    private Task? _loop;

    public MonitoringService(IEnumerable<IMetricSource> sources, IFfLog log, IClock? clock = null, int capacity = 3600)
    {
        _sources = sources.ToList(); _log = log; _clock = clock ?? SystemClock.Instance; _history = new RingBuffer<MonitorSample>(capacity);
    }

    public event Action<MonitorSample>? SampleCollected;
    public MonitorSample? Latest { get; private set; }
    public bool IsRunning => _loop is { IsCompleted: false };
    public IReadOnlyList<MonitorSample> History => _history.ToArray();

    public MonitorSample CollectOnce()
    {
        var s = new MonitorSample { Time = _clock.UtcNow };
        foreach (var src in _sources)
        {
            try { src.Collect(s); }
            catch (Exception ex)
            {
                if (_reportedFailures.Add(src.Name)) _log.Warn("Monitoring", $"Источник «{src.Name}» недоступен: {ex.Message}");
            }
        }
        Latest = s;
        _history.Add(s);
        return s;
    }

    public void Start(TimeSpan interval)
    {
        if (IsRunning) return;
        if (interval < TimeSpan.FromMilliseconds(250)) interval = TimeSpan.FromMilliseconds(250);
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _loop = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(interval);
            try
            {
                CollectAndRaise();
                while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false)) CollectAndRaise();
            }
            catch (OperationCanceledException) { }
        }, ct);
    }

    private void CollectAndRaise()
    {
        var s = CollectOnce();
        try { SampleCollected?.Invoke(s); } catch (Exception ex) { _log.Warn("Monitoring", "Ошибка обработчика замера: " + ex.Message); }
    }

    public void Stop()
    {
        try { _cts?.Cancel(); _loop?.Wait(TimeSpan.FromSeconds(3)); } catch { }
        _cts?.Dispose(); _cts = null; _loop = null;
    }

    public void ClearHistory() => _history.Clear();
    public void Dispose() => Stop();
}

public sealed record SessionSummary(
    int Samples, TimeSpan Duration, double? CpuAvg, double? CpuMax, double? GpuAvg, double? GpuMax,
    double? GpuTempMax, double? CpuTempMax, long? RamUsedAvg, long? RamUsedPeak, double? VramUsedPeakMb)
{
    public static SessionSummary From(IReadOnlyList<MonitorSample> s)
    {
        if (s.Count == 0) return new(0, TimeSpan.Zero, null, null, null, null, null, null, null, null, null);
        static double? Avg(IEnumerable<double?> v) { var l = v.Where(x => x.HasValue).Select(x => x!.Value).ToList(); return l.Count == 0 ? null : l.Average(); }
        static double? Max(IEnumerable<double?> v) { var l = v.Where(x => x.HasValue).Select(x => x!.Value).ToList(); return l.Count == 0 ? null : l.Max(); }
        var ram = s.Where(x => x.RamUsedBytes.HasValue).Select(x => x.RamUsedBytes!.Value).ToList();
        return new(s.Count, s[^1].Time - s[0].Time,
            Avg(s.Select(x => x.CpuTotalPct)), Max(s.Select(x => x.CpuTotalPct)),
            Avg(s.Select(x => x.GpuUtilPct)), Max(s.Select(x => x.GpuUtilPct)),
            Max(s.Select(x => x.GpuTempC)), Max(s.Select(x => x.CpuTempC)),
            ram.Count == 0 ? null : (long)ram.Average(), ram.Count == 0 ? null : ram.Max(),
            Max(s.Select(x => x.GpuMemUsedMb)));
    }

    public IEnumerable<string> ToLines()
    {
        string P(double? v, string u = "%") => v is null ? "не измерено" : v.Value.ToString("0.#", CultureInfo.InvariantCulture) + " " + u;
        yield return $"Замеров: {Samples}, длительность: {Duration.TotalSeconds:0} с";
        yield return $"CPU: среднее {P(CpuAvg)}, максимум {P(CpuMax)}";
        yield return $"GPU: среднее {P(GpuAvg)}, максимум {P(GpuMax)}";
        yield return $"Температура GPU (макс.): {P(GpuTempMax, "°C")}; CPU (макс.): {P(CpuTempMax, "°C")}";
        yield return $"ОЗУ: среднее {(RamUsedAvg is null ? "не измерено" : StatsMath.Bytes(RamUsedAvg.Value))}, пик {(RamUsedPeak is null ? "не измерено" : StatsMath.Bytes(RamUsedPeak.Value))}";
        yield return $"VRAM (пик): {P(VramUsedPeakMb, "МБ")}";
    }
}

public enum BottleneckKind { Insufficient, GpuBound, CpuBound, NoClearLimit }

public sealed record BottleneckVerdict(BottleneckKind Kind, string Explanation);

/// <summary>Эвристика, а не доказательство. Формулировки намеренно осторожные.</summary>
public static class BottleneckAnalyzer
{
    public static BottleneckVerdict Analyze(IReadOnlyList<MonitorSample> samples)
    {
        var gpu = samples.Where(s => s.GpuUtilPct.HasValue && s.CpuTotalPct.HasValue).ToList();
        if (gpu.Count < 10)
            return new(BottleneckKind.Insufficient, "Недостаточно данных (нужно не менее 10 замеров с загрузкой CPU и GPU во время игры).");
        var gpuAvg = gpu.Average(s => s.GpuUtilPct!.Value);
        var cpuAvg = gpu.Average(s => s.CpuTotalPct!.Value);
        var hot = gpu.Where(s => s.CpuLogicalPct is { Length: > 0 }).Select(s => s.CpuLogicalPct!.Max()).ToList();
        var hotAvg = hot.Count == 0 ? (double?)null : hot.Average();

        if (gpuAvg >= 95)
            return new(BottleneckKind.GpuBound, $"Загрузка GPU в среднем {gpuAvg:0}%: признаки ограничения видеокартой. Снижение разрешения/качества даст больше, чем настройки Windows.");
        if (cpuAvg >= 90 || (hotAvg is double h && h >= 90 && gpuAvg < 90))
            return new(BottleneckKind.CpuBound, $"GPU загружен на {gpuAvg:0}%, CPU {cpuAvg:0}%" + (hotAvg is double hh ? $", самый нагруженный поток {hh:0}%" : "") +
                ": признаки ограничения процессором (часто — главным потоком игры). Снижение дальности прорисовки и теней может помочь.");
        return new(BottleneckKind.NoClearLimit, $"Явного ограничения не видно (GPU {gpuAvg:0}%, CPU {cpuAvg:0}%). Возможные причины: лимит FPS, V-Sync, ожидание сервера/сети.");
    }
}

public sealed record LeakVerdict(bool Suspected, double SlopeBytesPerMinute, double RSquared, string Explanation);

public static class LeakDetector
{
    public static LeakVerdict Analyze(IReadOnlyList<(DateTimeOffset Time, double Bytes)> series,
        double minSlopeBytesPerMinute = 20 * 1024 * 1024, double minRSquared = 0.8, int minPoints = 10, TimeSpan? minDuration = null)
    {
        minDuration ??= TimeSpan.FromMinutes(5);
        if (series.Count < minPoints || series[^1].Time - series[0].Time < minDuration)
            return new(false, 0, 0, "Недостаточно данных для оценки (нужно больше замеров и минимум 5 минут наблюдения).");
        var t0 = series[0].Time;
        var xs = series.Select(p => (p.Time - t0).TotalMinutes).ToArray();
        var ys = series.Select(p => p.Bytes).ToArray();
        double mx = xs.Average(), my = ys.Average();
        double sxx = xs.Sum(x => (x - mx) * (x - mx));
        if (sxx <= 0) return new(false, 0, 0, "Нет изменения во времени.");
        double sxy = 0, syy = 0;
        for (int i = 0; i < xs.Length; i++) { sxy += (xs[i] - mx) * (ys[i] - my); syy += (ys[i] - my) * (ys[i] - my); }
        double slope = sxy / sxx;
        double r2 = syy <= 0 ? 0 : (sxy * sxy) / (sxx * syy);
        bool leak = slope >= minSlopeBytesPerMinute && r2 >= minRSquared;
        return new(leak, slope, r2, leak
            ? $"Устойчивый рост памяти: {StatsMath.Bytes((long)slope)}/мин (R²={r2:0.00}). Это признак утечки, но не доказательство: кэширование тоже растёт."
            : $"Устойчивого роста не обнаружено (наклон {StatsMath.Bytes((long)Math.Max(0, slope))}/мин, R²={r2:0.00}).");
    }
}

public sealed record NvidiaReading(string? Name, string? Driver, double? GpuUtil, double? MemUtil, double? MemUsedMb, double? MemTotalMb,
    double? TempC, double? ClockMhz, double? MemClockMhz, double? PowerW);

public static class NvidiaSmiParser
{
    public const string QueryFields = "name,driver_version,utilization.gpu,utilization.memory,memory.used,memory.total,temperature.gpu,clocks.sm,clocks.mem,power.draw";

    private static double? D(string s)
    {
        s = s.Trim();
        if (s.Length == 0 || s.StartsWith('[') || s.Equals("N/A", StringComparison.OrdinalIgnoreCase)) return null;
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    public static NvidiaReading? ParseLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        var p = line.Split(',');
        if (p.Length < 10) return null;
        return new(p[0].Trim(), p[1].Trim(), D(p[2]), D(p[3]), D(p[4]), D(p[5]), D(p[6]), D(p[7]), D(p[8]), D(p[9]));
    }
}

/// <summary>
/// Данные GPU через nvidia-smi (NVML, входит в драйвер NVIDIA). Один долгоживущий процесс с потоковым выводом.
/// Если nvidia-smi недоступен, поля остаются null.
/// </summary>
public sealed class NvidiaSmiSource : IMetricSource, IDisposable
{
    private readonly object _gate = new();
    private Process? _proc;
    private NvidiaReading? _latest;
    private bool _startFailed;
    private readonly int _intervalMs;
    private readonly string _exe;

    public NvidiaSmiSource(int intervalMs = 1000, string exe = "nvidia-smi") { _intervalMs = Math.Max(250, intervalMs); _exe = exe; }
    public string Name => "NVIDIA GPU (nvidia-smi)";

    private void EnsureStarted()
    {
        if (_proc is { HasExited: false } || _startFailed) return;
        try
        {
            var psi = new ProcessStartInfo(_exe, $"--query-gpu={NvidiaSmiParser.QueryFields} --format=csv,noheader,nounits -lms {_intervalMs}")
            {
                RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true
            };
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            p.OutputDataReceived += (_, e) =>
            {
                var r = NvidiaSmiParser.ParseLine(e.Data);
                if (r is not null) lock (_gate) _latest = r;
            };
            p.Start();
            p.BeginOutputReadLine();
            _proc = p;
        }
        catch { _startFailed = true; throw new InvalidOperationException("nvidia-smi не найден или не запускается (драйвер NVIDIA не установлен?)."); }
    }

    public void Collect(MonitorSample s)
    {
        EnsureStarted();
        NvidiaReading? r; lock (_gate) r = _latest;
        if (r is null) return;
        s.GpuName = r.Name; s.GpuDriver = r.Driver; s.GpuUtilPct = r.GpuUtil; s.GpuMemUsedMb = r.MemUsedMb; s.GpuMemTotalMb = r.MemTotalMb;
        s.GpuTempC = r.TempC; s.GpuClockMhz = r.ClockMhz; s.GpuMemClockMhz = r.MemClockMhz; s.GpuPowerW = r.PowerW;
    }

    public void Dispose()
    {
        try { if (_proc is { HasExited: false }) _proc.Kill(); } catch { }
        _proc?.Dispose(); _proc = null;
    }
}

public sealed record DiskSpeedResult(string Path, double WriteMBps, double ReadMBps, long BytesTested, DateTimeOffset At, TimeSpan Duration, string Caveat);

/// <summary>Последовательный тест скорости: запись с WriteThrough, затем чтение. Чтение может частично обслуживаться кэшем ОС.</summary>
public static class DiskSpeedTester
{
    public static Task<DiskSpeedResult> RunAsync(string directory, int megabytes = 256, CancellationToken ct = default) => Task.Run(() =>
    {
        const int block = 1024 * 1024;
        var path = Path.Combine(directory, $"frameforge-speedtest-{Guid.NewGuid():N}.tmp");
        var buf = new byte[block];
        new Random(42).NextBytes(buf);
        var total = Stopwatch.StartNew();
        double w, r;
        try
        {
            var sw = Stopwatch.StartNew();
            using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, block, FileOptions.WriteThrough))
            {
                for (int i = 0; i < megabytes; i++) { ct.ThrowIfCancellationRequested(); fs.Write(buf, 0, block); }
                fs.Flush(true);
            }
            w = megabytes / Math.Max(0.001, sw.Elapsed.TotalSeconds);
            sw.Restart();
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None, block, FileOptions.SequentialScan))
            {
                while (fs.Read(buf, 0, block) > 0) ct.ThrowIfCancellationRequested();
            }
            r = megabytes / Math.Max(0.001, sw.Elapsed.TotalSeconds);
        }
        finally { try { if (File.Exists(path)) File.Delete(path); } catch { } }
        return new DiskSpeedResult(directory, w, r, (long)megabytes * block, DateTimeOffset.Now, total.Elapsed,
            "Тест создаёт и удаляет временный файл. Скорость чтения может включать кэш ОС и не равна скорости, заявленной производителем.");
    }, ct);
}
