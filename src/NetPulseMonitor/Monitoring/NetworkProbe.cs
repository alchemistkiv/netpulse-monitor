using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace NetPulseMonitor.Monitoring;

public interface INetworkProbe
{
    Task<ProbeSnapshot> ProbeAsync(CancellationToken cancellationToken);
}

public sealed class NetworkProbe : INetworkProbe, IDisposable
{
    private const string PublicPingTarget = "1.1.1.1";
    private const string ConfirmationPingTarget = "8.8.8.8";
    private const string DnsTarget = "one.one.one.one";
    private const int QualityPacketCount = 4;
    private const int QualityPacketSpacingMs = 60;
    private const int QualityPacketTimeoutMs = 700;
    private readonly HttpClient _httpClient;

    public NetworkProbe()
    {
        _httpClient = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromMilliseconds(1500),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = DecompressionMethods.None
        })
        {
            Timeout = TimeSpan.FromSeconds(2)
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("NetPulse-Monitor/1.0");
    }

    public async Task<ProbeSnapshot> ProbeAsync(CancellationToken cancellationToken)
    {
        var timestamp = DateTimeOffset.UtcNow;
        var adapter = FindActiveAdapter();
        if (adapter is null)
        {
            return new(timestamp, false, null, null, null, null, false, null, false, null,
                false, null, false, null, null, null, null,
                "No active network adapter with a default gateway was found.");
        }

        var gatewayTask = PingAsync(adapter.GatewayAddress, cancellationToken);
        var publicTask = MeasureQualityAsync(PublicPingTarget, cancellationToken);
        var dnsTask = DnsAsync(adapter.DnsServer, cancellationToken);
        var httpTask = HttpAsync(cancellationToken);
        await Task.WhenAll(gatewayTask, publicTask, dnsTask, httpTask);

        var gateway = await gatewayTask;
        var internet = await publicTask;
        var dns = await dnsTask;
        var http = await httpTask;
        if (dns.Success && http.Success && NeedsQualityConfirmation(internet))
        {
            var confirmation = await MeasureQualityAsync(ConfirmationPingTarget, cancellationToken);
            internet = CombineConfirmedQuality(internet, confirmation);
        }
        var details = new[] { gateway.Detail, internet.Detail, dns.Detail, http.Detail }
            .Where(x => !string.IsNullOrWhiteSpace(x));

        return new(timestamp, true, adapter.Name, adapter.Type, adapter.LocalAddress, adapter.GatewayAddress,
            gateway.Success, gateway.LatencyMs, internet.Success, internet.LatencyMs,
            dns.Success, dns.LatencyMs, http.Success, http.LatencyMs, PublicPingTarget,
            internet.PacketLossPercent, internet.JitterMs,
            string.Join(" | ", details));
    }

    private static AdapterInfo? FindActiveAdapter()
    {
        var routedLocalAddress = GetRoutedLocalAddress();
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up)
            .Where(n => n.NetworkInterfaceType is not NetworkInterfaceType.Loopback and not NetworkInterfaceType.Tunnel)
            .Select(n =>
            {
                var properties = n.GetIPProperties();
                var gateway = properties.GatewayAddresses
                    .Select(x => x.Address)
                    .FirstOrDefault(x => x.AddressFamily == AddressFamily.InterNetwork && !IPAddress.Any.Equals(x));
                var local = properties.UnicastAddresses
                    .Select(x => x.Address)
                    .FirstOrDefault(x => x.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(x));
                var dns = properties.DnsAddresses
                    .FirstOrDefault(x => x.AddressFamily == AddressFamily.InterNetwork)
                    ?? properties.DnsAddresses.FirstOrDefault();
                return gateway is null || local is null ? null : new AdapterInfo(n.Name,
                    FriendlyType(n.NetworkInterfaceType), local.ToString(), gateway.ToString(), dns, n.Speed);
            })
            .Where(x => x is not null)
            .OrderByDescending(x => routedLocalAddress is not null && x!.LocalAddress == routedLocalAddress)
            .ThenByDescending(x => x!.Speed)
            .FirstOrDefault();
    }

    private static string? GetRoutedLocalAddress()
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect(PublicPingTarget, 53);
            return (socket.LocalEndPoint as IPEndPoint)?.Address.ToString();
        }
        catch (SocketException)
        {
            return null;
        }
    }

    private static async Task<CheckResult> PingAsync(string target, CancellationToken cancellationToken, int timeoutMs = 900)
    {
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(target, timeoutMs, new byte[32]).WaitAsync(cancellationToken);
            return reply.Status == IPStatus.Success
                ? new(true, reply.RoundtripTime, null)
                : new(false, null, $"Ping {target}: {reply.Status}");
        }
        catch (Exception ex) when (ex is PingException or TimeoutException or SocketException)
        {
            return new(false, null, $"Ping {target}: {ex.GetType().Name}");
        }
    }

    private static async Task<QualityCheckResult> MeasureQualityAsync(string target, CancellationToken cancellationToken)
    {
        var tasks = Enumerable.Range(0, QualityPacketCount)
            .Select(index => PingQualityPacketAsync(target, index * QualityPacketSpacingMs, cancellationToken))
            .ToArray();
        var results = await Task.WhenAll(tasks);
        var quality = NetworkQuality.Calculate(results.Select(result => result.LatencyMs).ToArray());
        var detail = quality.Received switch
        {
            0 => $"Public ICMP {target}: no replies to {quality.Sent} tiny probes",
            < QualityPacketCount => $"Public ICMP {target}: {quality.Sent - quality.Received}/{quality.Sent} probes lost",
            _ => null
        };
        return new(quality.Received > 0, quality.AverageLatencyMs, quality.PacketLossPercent, quality.JitterMs,
            quality.Sent, quality.Received, detail);
    }

    private static bool NeedsQualityConfirmation(QualityCheckResult quality) =>
        quality.PacketLossPercent is >= DiagnosisEngine.PacketLossThresholdPercent
        || quality.JitterMs is >= DiagnosisEngine.JitterThresholdMs;

    private static QualityCheckResult CombineConfirmedQuality(QualityCheckResult primary, QualityCheckResult secondary)
    {
        var combined = NetworkQuality.CombineConfirmed(
            new(primary.PacketLossPercent, primary.JitterMs, primary.LatencyMs, primary.Sent, primary.Received),
            new(secondary.PacketLossPercent, secondary.JitterMs, secondary.LatencyMs, secondary.Sent, secondary.Received));
        var detail = $"Quality confirmation: {PublicPingTarget} {QualitySummary(primary)}; "
            + $"{ConfirmationPingTarget} {QualitySummary(secondary)}";
        return new(primary.Success || secondary.Success, combined.AverageLatencyMs, combined.PacketLossPercent,
            combined.JitterMs, combined.Sent, combined.Received, detail);
    }

    private static string QualitySummary(QualityCheckResult quality) => quality.Received == 0
        ? $"no replies ({quality.Sent} sent)"
        : $"{quality.Sent - quality.Received}/{quality.Sent} lost, {quality.JitterMs?.ToString("0.#") ?? "—"} ms jitter";

    private static async Task<CheckResult> PingQualityPacketAsync(string target, int delayMs, CancellationToken cancellationToken)
    {
        if (delayMs > 0) await Task.Delay(delayMs, cancellationToken);
        return await PingAsync(target, cancellationToken, QualityPacketTimeoutMs);
    }

    private static async Task<CheckResult> DnsAsync(IPAddress? dnsServer, CancellationToken cancellationToken)
    {
        var timer = Stopwatch.StartNew();
        try
        {
            if (dnsServer is null)
            {
                var addresses = await Dns.GetHostAddressesAsync(DnsTarget, AddressFamily.InterNetwork, cancellationToken)
                    .WaitAsync(TimeSpan.FromSeconds(2), cancellationToken);
                timer.Stop();
                return addresses.Length > 0
                    ? new(true, timer.Elapsed.TotalMilliseconds, null)
                    : new(false, null, "The DNS response was empty");
            }

            var transactionId = (ushort)Random.Shared.Next(1, ushort.MaxValue);
            var query = BuildDnsQuery(transactionId, DnsTarget);
            using var udp = new UdpClient(dnsServer.AddressFamily);
            udp.Connect(dnsServer, 53);
            await udp.SendAsync(query, cancellationToken);
            var response = await udp.ReceiveAsync(cancellationToken).AsTask()
                .WaitAsync(TimeSpan.FromSeconds(2), cancellationToken);
            timer.Stop();
            var bytes = response.Buffer;
            var valid = bytes.Length >= 12
                && bytes[0] == (byte)(transactionId >> 8) && bytes[1] == (byte)transactionId
                && (bytes[3] & 0x0F) == 0
                && (bytes[6] != 0 || bytes[7] != 0);
            return valid
                ? new(true, timer.Elapsed.TotalMilliseconds, null)
                : new(false, null, $"DNS {dnsServer}: invalid response or no answer");
        }
        catch (Exception ex) when (ex is SocketException or TimeoutException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return new(false, null, $"DNS: {ex.GetType().Name}");
        }
    }

    private static byte[] BuildDnsQuery(ushort transactionId, string host)
    {
        using var stream = new MemoryStream();
        stream.WriteByte((byte)(transactionId >> 8));
        stream.WriteByte((byte)transactionId);
        stream.WriteByte(0x01); stream.WriteByte(0x00); // recursion desired
        stream.WriteByte(0x00); stream.WriteByte(0x01); // one question
        stream.Write(new byte[6]);
        foreach (var label in host.Split('.'))
        {
            var bytes = Encoding.ASCII.GetBytes(label);
            stream.WriteByte((byte)bytes.Length);
            stream.Write(bytes);
        }
        stream.WriteByte(0);
        stream.WriteByte(0); stream.WriteByte(1); // A
        stream.WriteByte(0); stream.WriteByte(1); // IN
        return stream.ToArray();
    }

    private async Task<CheckResult> HttpAsync(CancellationToken cancellationToken)
    {
        var first = await RequestAsync("https://www.gstatic.com/generate_204", HttpStatusCode.NoContent, null, cancellationToken);
        if (first.Success) return first;
        var fallback = await RequestAsync("https://www.msftconnecttest.com/connecttest.txt", HttpStatusCode.OK, "Microsoft Connect Test", cancellationToken);
        return fallback.Success ? fallback : fallback with { Detail = $"{first.Detail}; {fallback.Detail}" };
    }

    private async Task<CheckResult> RequestAsync(string url, HttpStatusCode expectedStatus, string? expectedBody, CancellationToken cancellationToken)
    {
        var timer = Stopwatch.StartNew();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            timer.Stop();
            if (response.StatusCode != expectedStatus)
                return new(false, null, $"HTTP {(int)response.StatusCode}, beklenen {(int)expectedStatus}");
            if (expectedBody is not null)
            {
                await using var content = await response.Content.ReadAsStreamAsync(cancellationToken);
                var buffer = new byte[64];
                var count = await content.ReadAsync(buffer, cancellationToken);
                var prefix = Encoding.UTF8.GetString(buffer, 0, count);
                if (!prefix.StartsWith(expectedBody, StringComparison.Ordinal))
                    return new(false, null, "The HTTP response did not match the expected connectivity-check content");
            }
            return new(true, timer.Elapsed.TotalMilliseconds, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return new(false, null, $"HTTP: {ex.GetType().Name}");
        }
    }

    private static string FriendlyType(NetworkInterfaceType type) => type switch
    {
        NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.FastEthernetT => "Ethernet",
        NetworkInterfaceType.Wireless80211 => "Wi-Fi",
        _ => type.ToString()
    };

    public void Dispose() => _httpClient.Dispose();

    private sealed record AdapterInfo(string Name, string Type, string LocalAddress, string GatewayAddress, IPAddress? DnsServer, long Speed);
    private sealed record CheckResult(bool Success, double? LatencyMs, string? Detail);
    private sealed record QualityCheckResult(bool Success, double? LatencyMs, double? PacketLossPercent, double? JitterMs,
        int Sent, int Received, string? Detail);
}
