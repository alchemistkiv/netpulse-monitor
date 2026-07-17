using NetPulseMonitor.Data;
using NetPulseMonitor.Monitoring;

namespace NetPulseMonitor.Tests.Data;

public sealed class MonitorStoreTests : IAsyncLifetime
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "NetPulseMonitorTests", Guid.NewGuid().ToString("N"));
    private string DbPath => Path.Combine(_directory, "monitor.db");

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_directory);
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        try { Directory.Delete(_directory, true); } catch { }
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Samples_survive_reopening_database()
    {
        var store = new MonitorStore(DbPath);
        await store.InitializeAsync();
        var probe = Probe(packetLossPercent: 12.5, jitterMs: 42);
        await store.AddSampleAsync(probe, DiagnosisEngine.Diagnose(probe));

        var reopened = new MonitorStore(DbPath);
        await reopened.InitializeAsync();
        var latest = await reopened.GetLatestSampleAsync();

        Assert.NotNull(latest);
        Assert.True(latest.IsOnline);
        Assert.Equal("Ethernet", latest.InterfaceName);
        Assert.Equal(12.5, latest.PacketLossPercent);
        Assert.Equal(42, latest.JitterMs);
    }

    [Fact]
    public async Task Incident_can_be_opened_updated_and_closed()
    {
        var store = new MonitorStore(DbPath);
        await store.InitializeAsync();
        var failed = Probe(gateway: true, publicIp: false, packetLossPercent: 50, jitterMs: 65);
        var diagnosis = DiagnosisEngine.Diagnose(failed);

        var id = await store.OpenIncidentAsync(failed, diagnosis);
        await store.AddIncidentEvidenceAsync(id, failed, diagnosis, "failure");
        var worse = failed with { PublicLatencyMs = 900, PacketLossPercent = 75, JitterMs = 120 };
        await store.UpdateIncidentAsync(id, worse, diagnosis, 3);
        await store.AddIncidentEvidenceAsync(id, worse, diagnosis, "failure");
        var open = await store.GetOpenIncidentAsync();

        Assert.NotNull(open);
        Assert.Equal(id, open.Id);
        Assert.Equal(3, open.FailedChecks);
        Assert.Equal(900, open.WorstPublicLatencyMs);
        Assert.Equal(75, open.WorstPacketLossPercent);
        Assert.Equal(120, open.WorstJitterMs);
        Assert.Equal(2, open.EvidenceCount);

        var evidence = await store.GetIncidentEvidenceAsync(id);
        Assert.Equal(2, evidence.Count);
        Assert.All(evidence, item => Assert.Equal(id, item.IncidentId));
        Assert.False(evidence[0].PublicIpReachable);
        Assert.Equal("Ethernet", evidence[0].InterfaceType);
        Assert.Equal("failure", evidence[0].Phase);

        await store.CloseIncidentAsync(id, failed.Timestamp.AddMinutes(2));
        Assert.Null(await store.GetOpenIncidentAsync());

        var rows = await store.GetIncidentsAsync(10);
        Assert.Single(rows);
        Assert.NotNull(rows[0].EndedAt);
    }

    private static ProbeSnapshot Probe(bool gateway = true, bool publicIp = true,
        double? packetLossPercent = 0, double? jitterMs = 5) => new(
        DateTimeOffset.UtcNow, true, "Ethernet", "Ethernet", "192.168.0.10", "192.168.0.1",
        gateway, gateway ? 1 : null, publicIp, publicIp ? 10 : null, publicIp, 12,
        publicIp, 25, "203.0.113.10", packetLossPercent, jitterMs, "raw probe detail");
}
