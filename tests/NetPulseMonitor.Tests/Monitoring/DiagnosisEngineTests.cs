using NetPulseMonitor.Monitoring;

namespace NetPulseMonitor.Tests.Monitoring;

public class DiagnosisEngineTests
{
    [Fact]
    public void Healthy_when_all_checks_succeed()
    {
        var result = DiagnosisEngine.Diagnose(Snapshot());
        Assert.True(result.IsOnline);
        Assert.Equal(FailureReason.Healthy, result.Reason);
    }

    [Fact]
    public void Local_adapter_when_no_interface_is_up()
    {
        var result = DiagnosisEngine.Diagnose(Snapshot(interfaceUp: false));
        Assert.Equal(FailureReason.LocalAdapter, result.Reason);
        Assert.Equal("high", result.Confidence);
    }

    [Fact]
    public void Gateway_when_modem_or_router_does_not_answer()
    {
        var result = DiagnosisEngine.Diagnose(Snapshot(gateway: false, publicIp: false, dns: false, http: false));
        Assert.Equal(FailureReason.Gateway, result.Reason);
    }

    [Fact]
    public void Healthy_when_icmp_is_blocked_but_dns_and_web_work()
    {
        var result = DiagnosisEngine.Diagnose(Snapshot(gateway: false, publicIp: false));
        Assert.True(result.IsOnline);
        Assert.Equal(FailureReason.Healthy, result.Reason);
    }

    [Fact]
    public void Isp_when_gateway_works_but_public_ip_does_not()
    {
        var result = DiagnosisEngine.Diagnose(Snapshot(publicIp: false, dns: false, http: false));
        Assert.Equal(FailureReason.IspOrUpstream, result.Reason);
    }

    [Fact]
    public void Dns_when_ip_works_but_name_resolution_does_not()
    {
        var result = DiagnosisEngine.Diagnose(Snapshot(dns: false, http: false));
        Assert.Equal(FailureReason.Dns, result.Reason);
    }

    [Fact]
    public void Dns_when_gateway_blocks_ping_but_public_ip_still_works()
    {
        var result = DiagnosisEngine.Diagnose(Snapshot(gateway: false, publicIp: true, dns: false, http: false));
        Assert.Equal(FailureReason.Dns, result.Reason);
    }

    [Fact]
    public void Web_access_when_network_and_dns_work_but_http_does_not()
    {
        var result = DiagnosisEngine.Diagnose(Snapshot(http: false));
        Assert.Equal(FailureReason.WebAccess, result.Reason);
    }

    [Fact]
    public void Connection_quality_when_a_burst_has_partial_packet_loss()
    {
        var result = DiagnosisEngine.Diagnose(Snapshot(packetLossPercent: 25, jitterMs: 8));

        Assert.False(result.IsOnline);
        Assert.Equal(FailureReason.ConnectionQuality, result.Reason);
        Assert.Contains("packet loss", result.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Connection_quality_when_jitter_is_gaming_sensitive()
    {
        var result = DiagnosisEngine.Diagnose(Snapshot(packetLossPercent: 0, jitterMs: 50));

        Assert.False(result.IsOnline);
        Assert.Equal(FailureReason.ConnectionQuality, result.Reason);
        Assert.Contains("jitter", result.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Healthy_when_quality_variation_is_below_threshold()
    {
        var result = DiagnosisEngine.Diagnose(Snapshot(packetLossPercent: 0, jitterMs: 12));

        Assert.True(result.IsOnline);
        Assert.Equal(FailureReason.Healthy, result.Reason);
    }

    private static ProbeSnapshot Snapshot(
        bool interfaceUp = true,
        bool gateway = true,
        bool publicIp = true,
        bool dns = true,
        bool http = true,
        double? packetLossPercent = 0,
        double? jitterMs = 5) => new(
            DateTimeOffset.UtcNow,
            interfaceUp,
            "Ethernet",
            "Ethernet",
            "192.168.0.10",
            "192.168.0.1",
            gateway,
            gateway ? 1 : null,
            publicIp,
            publicIp ? 10 : null,
            dns,
            dns ? 12 : null,
            http,
            http ? 25 : null,
            "203.0.113.10",
            packetLossPercent,
            jitterMs);
}
