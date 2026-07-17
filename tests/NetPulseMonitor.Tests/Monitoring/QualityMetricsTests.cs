using NetPulseMonitor.Monitoring;

namespace NetPulseMonitor.Tests.Monitoring;

public sealed class QualityMetricsTests
{
    [Fact]
    public void Partial_replies_report_loss_average_latency_and_jitter()
    {
        var result = NetworkQuality.Calculate(new double?[] { 20, null, 30, 40 });

        Assert.Equal(25, result.PacketLossPercent);
        Assert.Equal(30, result.AverageLatencyMs);
        Assert.Equal(10, result.JitterMs);
        Assert.Equal(3, result.Received);
    }

    [Fact]
    public void No_replies_leave_quality_unavailable_instead_of_creating_a_false_alarm()
    {
        var result = NetworkQuality.Calculate(new double?[] { null, null, null, null });

        Assert.Null(result.PacketLossPercent);
        Assert.Null(result.AverageLatencyMs);
        Assert.Null(result.JitterMs);
        Assert.Equal(0, result.Received);
    }

    [Fact]
    public void Consecutive_latency_variation_is_averaged_as_jitter()
    {
        var result = NetworkQuality.Calculate(new double?[] { 20, 70, 20, 70 });

        Assert.Equal(0, result.PacketLossPercent);
        Assert.Equal(50, result.JitterMs);
    }
}
