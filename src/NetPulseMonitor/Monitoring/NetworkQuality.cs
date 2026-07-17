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

    public static NetworkQualityResult CombineConfirmed(NetworkQualityResult primary, NetworkQualityResult secondary)
    {
        var sent = primary.Sent + secondary.Sent;
        var received = primary.Received + secondary.Received;
        double? weightedLatency = received == 0
            ? null
            : ((primary.AverageLatencyMs ?? 0) * primary.Received
                + (secondary.AverageLatencyMs ?? 0) * secondary.Received) / received;

        if (primary.Received == 0 || secondary.Received == 0)
            return new(null, null, weightedLatency is null ? null : Math.Round(weightedLatency.Value, 1), sent, received);

        var loss = (sent - received) * 100d / sent;
        double? jitter = primary.JitterMs.HasValue && secondary.JitterMs.HasValue
            ? Math.Min(primary.JitterMs.Value, secondary.JitterMs.Value)
            : null;
        return new(
            Math.Round(loss, 1),
            jitter is null ? null : Math.Round(jitter.Value, 1),
            weightedLatency is null ? null : Math.Round(weightedLatency.Value, 1),
            sent,
            received);
    }
}
