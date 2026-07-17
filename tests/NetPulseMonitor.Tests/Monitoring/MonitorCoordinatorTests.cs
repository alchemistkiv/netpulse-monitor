using NetPulseMonitor.Data;
using NetPulseMonitor.Monitoring;

namespace NetPulseMonitor.Tests.Monitoring;

public sealed class MonitorCoordinatorTests : IAsyncLifetime
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "NetPulseMonitorTests", Guid.NewGuid().ToString("N"));
    private MonitorStore _store = null!;
    private MonitorCoordinator _coordinator = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_directory);
        _store = new MonitorStore(Path.Combine(_directory, "monitor.db"));
        await _store.InitializeAsync();
        _coordinator = new MonitorCoordinator(_store, new MonitorSettings());
        await _coordinator.InitializeAsync();
    }

    public Task DisposeAsync()
    {
        try { Directory.Delete(_directory, true); } catch { }
        return Task.CompletedTask;
    }

    [Fact]
    public async Task A_single_failure_opens_a_brief_incident()
    {
        await _coordinator.HandleAsync(Failed(DateTimeOffset.UtcNow));
        Assert.NotNull(await _store.GetOpenIncidentAsync());
    }

    [Fact]
    public async Task A_failure_opens_and_the_first_success_closes_an_incident()
    {
        var start = DateTimeOffset.UtcNow;
        await _coordinator.HandleAsync(Failed(start));
        await _coordinator.HandleAsync(Failed(start.AddSeconds(2)));
        var open = await _store.GetOpenIncidentAsync();
        Assert.NotNull(open);
        Assert.Equal(start, open.StartedAt, TimeSpan.FromMilliseconds(1));

        await _coordinator.HandleAsync(Healthy(start.AddSeconds(4)));
        Assert.Null(await _store.GetOpenIncidentAsync());

        var closed = Assert.Single(await _store.GetIncidentsAsync());
        Assert.Equal(start.AddSeconds(4), closed.EndedAt!.Value, TimeSpan.FromMilliseconds(1));

        var evidence = await _store.GetIncidentEvidenceAsync(closed.Id);
        Assert.Equal(3, evidence.Count);
        Assert.Equal(new[] { "failure", "failure", "recovery" }, evidence.Select(item => item.Phase));
        Assert.False(evidence[0].IsOnline);
        Assert.True(evidence[^1].IsOnline);
        Assert.Equal("Ethernet", evidence[0].InterfaceName);
        Assert.Equal("1.1.1.1", evidence[0].PublicIp);
    }

    [Fact]
    public async Task Failure_confirmation_survives_a_quick_process_restart()
    {
        var start = DateTimeOffset.UtcNow;
        await _coordinator.HandleAsync(Failed(start));

        var restarted = new MonitorCoordinator(_store, new MonitorSettings());
        await restarted.InitializeAsync();
        await restarted.HandleAsync(Failed(start.AddSeconds(2)));

        var open = await _store.GetOpenIncidentAsync();
        Assert.NotNull(open);
        Assert.Equal(start, open.StartedAt, TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public async Task Quality_flapping_is_grouped_until_three_clean_cycles_are_recorded()
    {
        var start = DateTimeOffset.UtcNow;
        var degraded = Healthy(start) with { PacketLossPercent = 25 };
        await _coordinator.HandleAsync(degraded);

        await _coordinator.HandleAsync(Healthy(start.AddSeconds(1)));
        Assert.NotNull(await _store.GetOpenIncidentAsync());
        await _coordinator.HandleAsync(Healthy(start.AddSeconds(2)));
        Assert.NotNull(await _store.GetOpenIncidentAsync());
        await _coordinator.HandleAsync(Healthy(start.AddSeconds(3)));

        Assert.Null(await _store.GetOpenIncidentAsync());
        var incident = Assert.Single(await _store.GetIncidentsAsync());
        Assert.Equal(FailureReason.ConnectionQuality, incident.Reason);
        var evidence = await _store.GetIncidentEvidenceAsync(incident.Id);
        Assert.Equal(new[] { "failure", "recovery", "recovery", "recovery" }, evidence.Select(item => item.Phase));
    }

    private static ProbeSnapshot Failed(DateTimeOffset at) => Healthy(at) with
    {
        PublicIpReachable = false, DnsReachable = false, HttpReachable = false,
        PublicLatencyMs = null, DnsLatencyMs = null, HttpLatencyMs = null
    };

    private static ProbeSnapshot Healthy(DateTimeOffset at) => new(at, true, "Ethernet", "Ethernet", "192.168.1.2", "192.168.1.1",
        true, 1, true, 12, true, 15, true, 30, "1.1.1.1", 0, 4, "complete probe snapshot");
}
