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
        await store.AddSampleAsync(Probe(), DiagnosisEngine.Diagnose(Probe()));

        var reopened = new MonitorStore(DbPath);
        await reopened.InitializeAsync();
        var latest = await reopened.GetLatestSampleAsync();

        Assert.NotNull(latest);
        Assert.True(latest.IsOnline);
        Assert.Equal("Ethernet", latest.InterfaceName);
    }

    [Fact]
    public async Task Incident_can_be_opened_updated_and_closed()
    {
        var store = new MonitorStore(DbPath);
        await store.InitializeAsync();
        var failed = Probe(gateway: true, publicIp: false);
        var diagnosis = DiagnosisEngine.Diagnose(failed);

        var id = await store.OpenIncidentAsync(failed, diagnosis);
        await store.UpdateIncidentAsync(id, failed with { PublicLatencyMs = 900 }, diagnosis, 3);
        var open = await store.GetOpenIncidentAsync();

        Assert.NotNull(open);
        Assert.Equal(id, open.Id);
        Assert.Equal(3, open.FailedChecks);
        Assert.Equal(900, open.WorstPublicLatencyMs);

        await store.CloseIncidentAsync(id, failed.Timestamp.AddMinutes(2));
        Assert.Null(await store.GetOpenIncidentAsync());

        var rows = await store.GetIncidentsAsync(10);
        Assert.Single(rows);
        Assert.NotNull(rows[0].EndedAt);
    }

    private static ProbeSnapshot Probe(bool gateway = true, bool publicIp = true) => new(
        DateTimeOffset.UtcNow, true, "Ethernet", "Ethernet", "192.168.0.10", "192.168.0.1",
        gateway, gateway ? 1 : null, publicIp, publicIp ? 10 : null, publicIp, 12,
        publicIp, 25, "203.0.113.10");
}
