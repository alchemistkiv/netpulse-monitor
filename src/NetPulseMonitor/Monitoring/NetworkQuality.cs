namespace NetPulseMonitor.Monitoring;

public sealed record NetworkQualityResult(
    double? PacketLossPercent,
    double? JitterMs,
    double? AverageLatencyMs,
    int Sent,
    int Received);

public static class NetworkQuality
{
    public static NetworkQualityResult Calculate(IReadOnlyList<double?> latencySamples)
    {
        var received = latencySamples.Where(value => value.HasValue).Select(value => value!.Value).ToArray();
        if (received.Length == 0)
            return new(null, null, null, latencySamples.Count, 0);

        var loss = (latencySamples.Count - received.Length) * 100d / latencySamples.Count;
        var jitter = received.Length < 2
            ? (double?)null
            : received.Zip(received.Skip(1), (first, second) => Math.Abs(second - first)).Average();
        return new(
            Math.Round(loss, 1),
            jitter is null ? null : Math.Round(jitter.Value, 1),
            Math.Round(received.Average(), 1),
            latencySamples.Count,
            received.Length);
    }
}
