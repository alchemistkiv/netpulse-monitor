using NetPulseMonitor.Data;
using NetPulseMonitor.Monitoring;
using Microsoft.Data.Sqlite;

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

        var evidenceCsv = await store.ExportIncidentEvidenceCsvAsync(id);
        Assert.Contains("PacketLossPercent", evidenceCsv);
        Assert.Contains("raw probe detail", evidenceCsv);

        await store.CloseIncidentAsync(id, failed.Timestamp.AddMinutes(2));
        Assert.Null(await store.GetOpenIncidentAsync());

        var rows = await store.GetIncidentsAsync(10);
        Assert.Single(rows);
        Assert.NotNull(rows[0].EndedAt);
    }

    [Fact]
    public async Task Existing_pre_quality_database_is_migrated_without_losing_rows()
    {
        var connectionString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
        await using (var connection = new SqliteConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE samples (
                    id INTEGER PRIMARY KEY AUTOINCREMENT, timestamp TEXT NOT NULL, is_online INTEGER NOT NULL,
                    reason INTEGER NOT NULL, gateway_latency_ms REAL, public_latency_ms REAL, dns_latency_ms REAL,
                    http_latency_ms REAL, interface_name TEXT, local_address TEXT, gateway_address TEXT,
                    public_ip TEXT, detail TEXT);
                CREATE TABLE incidents (
                    id INTEGER PRIMARY KEY AUTOINCREMENT, started_at TEXT NOT NULL, ended_at TEXT,
                    reason INTEGER NOT NULL, title TEXT NOT NULL, explanation TEXT NOT NULL, confidence TEXT NOT NULL,
                    failed_checks INTEGER NOT NULL DEFAULT 1, worst_public_latency_ms REAL, interface_name TEXT,
                    gateway_address TEXT, detail TEXT);
                INSERT INTO samples(timestamp, is_online, reason, interface_name)
                    VALUES('2026-07-18T00:00:00.0000000Z', 1, 0, 'Existing Ethernet');
                """;
            await command.ExecuteNonQueryAsync();
        }

        var store = new MonitorStore(DbPath);
        await store.InitializeAsync();
        var probe = Probe(packetLossPercent: 25, jitterMs: 55);
        var diagnosis = DiagnosisEngine.Diagnose(probe);
        await store.AddSampleAsync(probe, diagnosis);
        var incidentId = await store.OpenIncidentAsync(probe, diagnosis);
        await store.AddIncidentEvidenceAsync(incidentId, probe, diagnosis, "failure");

        var recent = await store.GetRecentSamplesAsync(10);
        Assert.Contains(recent, sample => sample.InterfaceName == "Existing Ethernet");
        Assert.Equal(25, recent[^1].PacketLossPercent);
        Assert.Single(await store.GetIncidentEvidenceAsync(incidentId));
    }

    [Fact]
    public async Task Evidence_insert_failure_rolls_back_the_entire_failure_cycle()
    {
        var store = new MonitorStore(DbPath);
        await store.InitializeAsync();
        await CreateFailingEvidenceTriggerAsync();
        var failed = Probe(publicIp: false, packetLossPercent: 50, jitterMs: 60);
        var diagnosis = DiagnosisEngine.Diagnose(failed);

        await Assert.ThrowsAsync<SqliteException>(() =>
            store.RecordFailureCycleAsync(failed, failed, diagnosis, null, 1));

        Assert.Null(await store.GetLatestSampleAsync());
        Assert.Empty(await store.GetIncidentsAsync());
    }

    [Fact]
    public async Task Evidence_insert_failure_does_not_close_or_partially_record_recovery()
    {
        var store = new MonitorStore(DbPath);
        await store.InitializeAsync();
        var failed = Probe(publicIp: false, packetLossPercent: 50, jitterMs: 60);
        var failureDiagnosis = DiagnosisEngine.Diagnose(failed);
        var incidentId = await store.RecordFailureCycleAsync(failed, failed, failureDiagnosis, null, 1);
        await CreateFailingEvidenceTriggerAsync();
        var recovered = Probe();

        await Assert.ThrowsAsync<SqliteException>(() => store.RecordRecoveryCycleAsync(
            recovered, DiagnosisEngine.Diagnose(recovered), incidentId, recovered.Timestamp));

        Assert.NotNull(await store.GetOpenIncidentAsync());
        Assert.Single(await store.GetRecentSamplesAsync(10));
        Assert.Single(await store.GetIncidentEvidenceAsync(incidentId));
    }

    private async Task CreateFailingEvidenceTriggerAsync()
    {
        var connectionString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TRIGGER fail_incident_evidence
            BEFORE INSERT ON incident_evidence
            BEGIN
                SELECT RAISE(ABORT, 'forced evidence failure');
            END;
            """;
        await command.ExecuteNonQueryAsync();
    }

    private static ProbeSnapshot Probe(bool gateway = true, bool publicIp = true,
        double? packetLossPercent = 0, double? jitterMs = 5) => new(
        DateTimeOffset.UtcNow, true, "Ethernet", "Ethernet", "192.168.0.10", "192.168.0.1",
        gateway, gateway ? 1 : null, publicIp, publicIp ? 10 : null, publicIp, 12,
        publicIp, 25, "203.0.113.10", packetLossPercent, jitterMs, "raw probe detail");
}
