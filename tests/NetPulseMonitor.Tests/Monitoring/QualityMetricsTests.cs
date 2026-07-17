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

    [Fact]
    public void A_clean_secondary_target_prevents_isolated_target_loss_from_becoming_an_incident()
    {
        var primary = NetworkQuality.Calculate(new double?[] { 20, null, 25, 30 });
        var secondary = NetworkQuality.Calculate(new double?[] { 22, 23, 24, 25 });

        var result = NetworkQuality.CombineConfirmed(primary, secondary);

        Assert.Equal(12.5, result.PacketLossPercent);
        Assert.Equal(1, result.JitterMs);
        Assert.Equal(8, result.Sent);
    }

    [Fact]
    public void Loss_seen_across_both_targets_remains_actionable()
    {
        var primary = NetworkQuality.Calculate(new double?[] { 20, null, 25, 30 });
        var secondary = NetworkQuality.Calculate(new double?[] { 22, 23, null, 25 });

        var result = NetworkQuality.CombineConfirmed(primary, secondary);

        Assert.Equal(25, result.PacketLossPercent);
        Assert.Equal(6, result.Received);
    }

    [Fact]
    public void Confirmation_is_unavailable_when_the_secondary_target_never_answers()
    {
        var primary = NetworkQuality.Calculate(new double?[] { 20, null, 25, 30 });
        var secondary = NetworkQuality.Calculate(new double?[] { null, null, null, null });

        var result = NetworkQuality.CombineConfirmed(primary, secondary);

        Assert.Null(result.PacketLossPercent);
        Assert.Null(result.JitterMs);
    }
}
