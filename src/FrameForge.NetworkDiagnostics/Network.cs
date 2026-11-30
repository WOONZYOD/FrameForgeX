using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using FrameForge.Core;

namespace FrameForge.NetworkDiagnostics;

public enum TargetRole { Router, Dns, External, Game, Custom }

public sealed record PingTarget(string Host, TargetRole Role, string Label);

public sealed record PingStats(
    string Host, TargetRole Role, string Label, int Sent, int Received, double LossPercent,
    double? MinMs, double? AvgMs, double? MaxMs, double? JitterMs, DateTimeOffset StartedAt, TimeSpan Duration, string? Error)
{
    public static PingStats FromRtts(string host, TargetRole role, string label, int sent, IReadOnlyList<double> rtts, DateTimeOffset started, TimeSpan duration, string? error = null)
    {
        int recv = rtts.Count;
        double loss = sent == 0 ? 0 : (sent - recv) * 100.0 / sent;
        if (recv == 0) return new(host, role, label, sent, 0, loss, null, null, null, null, started, duration, error);
        double jitter = 0;
        if (recv > 1) { for (int i = 1; i < recv; i++) jitter += Math.Abs(rtts[i] - rtts[i - 1]); jitter /= recv - 1; }
        return new(host, role, label, sent, recv, loss, rtts.Min(), StatsMath.Mean(rtts), rtts.Max(), recv > 1 ? jitter : null, started, duration, error);
    }
}

public static class PingTester
{
    /// <summary>ICMP-ping. Jitter — среднее абсолютное отличие RTT соседних ответов. Результат относится ТОЛЬКО к указанному узлу.</summary>
    public static async Task<PingStats> RunAsync(PingTarget target, int count = 20, int timeoutMs = 1000, int intervalMs = 200, CancellationToken ct = default)
    {
        var started = DateTimeOffset.Now;
        var sw = Stopwatch.StartNew();
        var rtts = new List<double>();
        string? error = null;
        int sent = 0;
        try
        {
            using var ping = new Ping();
            for (int i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                sent++;
                var st = Stopwatch.StartNew();
                try
                {
                    var reply = await ping.SendPingAsync(target.Host, timeoutMs).ConfigureAwait(false);
                    if (reply.Status == IPStatus.Success)
                        rtts.Add(reply.RoundtripTime == 0 ? Math.Max(0.1, st.Elapsed.TotalMilliseconds) : reply.RoundtripTime);
                    else error ??= reply.Status.ToString();
                }
                catch (PingException ex) { error ??= ex.InnerException?.Message ?? ex.Message; }
                if (i < count - 1) await Task.Delay(intervalMs, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { error = "Отменено"; }
        return PingStats.FromRtts(target.Host, target.Role, target.Label, sent, rtts, started, sw.Elapsed, error);
    }
}

public sealed record TraceHop(int Ttl, string? Address, double? RttMs, string Status);

public static class Traceroute
{
    public static async Task<IReadOnlyList<TraceHop>> RunAsync(string host, int maxHops = 30, int timeoutMs = 1500, CancellationToken ct = default)
    {
        var hops = new List<TraceHop>();
        using var ping = new Ping();
        var data = new byte[32];
        for (int ttl = 1; ttl <= maxHops; ttl++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var sw = Stopwatch.StartNew();
                var r = await ping.SendPingAsync(host, timeoutMs, data, new PingOptions(ttl, true)).ConfigureAwait(false);
                var rtt = r.Status is IPStatus.Success or IPStatus.TtlExpired ? Math.Max(0.1, sw.Elapsed.TotalMilliseconds) : (double?)null;
                var addr = r.Status is IPStatus.Success or IPStatus.TtlExpired ? r.Address?.ToString() : null;
                hops.Add(new TraceHop(ttl, addr, rtt, r.Status.ToString()));
                if (r.Status == IPStatus.Success) break;
            }
            catch (PingException ex) { hops.Add(new TraceHop(ttl, null, null, ex.InnerException?.Message ?? ex.Message)); break; }
        }
        return hops;
    }
}

public sealed record DnsResult(string Server, string Label, int Queries, int Failures, double? MedianMs, double? MinMs, double? MaxMs, DateTimeOffset StartedAt);

/// <summary>Минимальный DNS-клиент (UDP, запись A) для измерения времени ответа конкретного сервера.</summary>
public static class DnsBenchmark
{
    public static byte[] BuildQuery(string domain, ushort id)
    {
        var ms = new MemoryStream();
        void W16(ushort v) { ms.WriteByte((byte)(v >> 8)); ms.WriteByte((byte)v); }
        W16(id); W16(0x0100); W16(1); W16(0); W16(0); W16(0);
        foreach (var label in domain.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var b = System.Text.Encoding.ASCII.GetBytes(label);
            if (b.Length == 0 || b.Length > 63) throw new ArgumentException("Недопустимая метка DNS: " + label);
            ms.WriteByte((byte)b.Length); ms.Write(b, 0, b.Length);
        }
        ms.WriteByte(0); W16(1); W16(1);
        return ms.ToArray();
    }

    /// <summary>true — получен ответ с тем же ID и кодом RCODE=0.</summary>
    public static bool IsSuccessfulResponse(byte[] response, ushort id) =>
        response.Length >= 12 && ((response[0] << 8) | response[1]) == id && (response[2] & 0x80) != 0 && (response[3] & 0x0F) == 0;

    public static async Task<DnsResult> RunAsync(string server, string label, IReadOnlyList<string> domains, int rounds = 3, int timeoutMs = 1500, CancellationToken ct = default)
    {
        var started = DateTimeOffset.Now;
        var times = new List<double>();
        int fail = 0, total = 0;
        var ep = new IPEndPoint(IPAddress.Parse(server), 53);
        var rnd = new Random();
        for (int r = 0; r < rounds; r++)
            foreach (var d in domains)
            {
                ct.ThrowIfCancellationRequested();
                total++;
                ushort id = (ushort)rnd.Next(1, 65535);
                try
                {
                    using var udp = new UdpClient(ep.AddressFamily);
                    var q = BuildQuery(d, id);
                    var sw = Stopwatch.StartNew();
                    await udp.SendAsync(q, q.Length, ep).ConfigureAwait(false);
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(timeoutMs);
                    var res = await udp.ReceiveAsync(cts.Token).ConfigureAwait(false);
                    var ms = sw.Elapsed.TotalMilliseconds;
                    if (IsSuccessfulResponse(res.Buffer, id)) times.Add(ms); else fail++;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { fail++; }
            }
        return new(server, label, total, fail, times.Count == 0 ? null : StatsMath.Median(times), times.Count == 0 ? null : times.Min(), times.Count == 0 ? null : times.Max(), started);
    }
}

public sealed record MtuProbeResult(string Host, int? MaxPayload, int? PathMtu, string Note);

public static class MtuProbe
{
    /// <summary>Поиск максимального пакета без фрагментации (ICMP + DF). Если узел не отвечает на ICMP, результат недоступен.</summary>
    public static async Task<MtuProbeResult> RunAsync(string host, CancellationToken ct = default)
    {
        using var ping = new Ping();
        async Task<bool?> Try(int size)
        {
            try
            {
                var r = await ping.SendPingAsync(host, 1500, new byte[size], new PingOptions(64, true)).ConfigureAwait(false);
                if (r.Status == IPStatus.Success) return true;
                if (r.Status == IPStatus.PacketTooBig) return false;
                return null;
            }
            catch { return null; }
        }
        var baseline = await Try(32).ConfigureAwait(false);
        if (baseline != true) return new(host, null, null, "Узел не отвечает на ICMP: проверка MTU невозможна.");
        int lo = 32, hi = 1472;
        while (lo < hi)
        {
            ct.ThrowIfCancellationRequested();
            int mid = (lo + hi + 1) / 2;
            var ok = await Try(mid).ConfigureAwait(false);
            if (ok == true) lo = mid; else hi = mid - 1;
        }
        return new(host, lo, lo + 28, lo >= 1472 ? "Фрагментация не требуется при MTU 1500." : "Путь до узла имеет MTU меньше 1500 (например, PPPoE даёт 1492).");
    }
}

public sealed record LocalNetInfo(string? AdapterName, string? GatewayAddress, IReadOnlyList<string> DnsServers);

public static class LocalNetwork
{
    /// <summary>Определяет шлюз и DNS активного адаптера с маршрутом по умолчанию (приоритет — Ethernet).</summary>
    public static LocalNetInfo Detect()
    {
        try
        {
            var candidates = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback && n.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                .Select(n => (Nic: n, Props: n.GetIPProperties()))
                .Where(x => x.Props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
                .OrderByDescending(x => x.Nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet).ToList();
            var best = candidates.FirstOrDefault();
            if (best.Nic is null) return new(null, null, Array.Empty<string>());
            var gw = best.Props.GatewayAddresses.First(g => g.Address.AddressFamily == AddressFamily.InterNetwork).Address.ToString();
            var dns = best.Props.DnsAddresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork).Select(a => a.ToString()).ToList();
            return new(best.Nic.Name, gw, dns);
        }
        catch { return new(null, null, Array.Empty<string>()); }
    }

    public static IReadOnlyList<PingTarget> DefaultTargets(LocalNetInfo local)
    {
        var l = new List<PingTarget>();
        if (local.GatewayAddress is not null) l.Add(new(local.GatewayAddress, TargetRole.Router, "Локальный роутер (шлюз)"));
        foreach (var d in local.DnsServers.Take(2)) l.Add(new(d, TargetRole.Dns, "DNS-сервер адаптера"));
        l.Add(new("1.1.1.1", TargetRole.External, "Внешний узел: Cloudflare 1.1.1.1"));
        l.Add(new("8.8.8.8", TargetRole.External, "Внешний узел: Google 8.8.8.8"));
        l.Add(new("77.88.8.8", TargetRole.External, "Внешний узел: Яндекс DNS 77.88.8.8"));
        return l;
    }

    public static readonly IReadOnlyList<string> DnsBenchServers = new[] { "1.1.1.1", "8.8.8.8", "77.88.8.8", "9.9.9.9" };
    public static readonly IReadOnlyList<string> DnsBenchDomains = new[] { "www.microsoft.com", "www.google.com", "www.epicgames.com", "yandex.ru" };
}

public sealed record AdapterThroughput(string Name, double RxBps, double TxBps);
