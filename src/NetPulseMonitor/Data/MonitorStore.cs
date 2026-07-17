using System.Globalization;
using System.Text;
using NetPulseMonitor.Monitoring;
using Microsoft.Data.Sqlite;

namespace NetPulseMonitor.Data;

public sealed class MonitorStore
{
    static MonitorStore() => SQLitePCL.Batteries_V2.Init();

    private readonly string _connectionString;
    public string DatabasePath { get; }

    public MonitorStore(string databasePath)
    {
        DatabasePath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = true,
            DefaultTimeout = 5
        }.ToString();
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            PRAGMA synchronous=NORMAL;
            PRAGMA busy_timeout=5000;
            CREATE TABLE IF NOT EXISTS samples (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp TEXT NOT NULL,
                is_online INTEGER NOT NULL,
                reason INTEGER NOT NULL,
                gateway_latency_ms REAL,
                public_latency_ms REAL,
                packet_loss_percent REAL,
                jitter_ms REAL,
                dns_latency_ms REAL,
                http_latency_ms REAL,
                interface_name TEXT,
                local_address TEXT,
                gateway_address TEXT,
                public_ip TEXT,
                detail TEXT
            );
            CREATE INDEX IF NOT EXISTS ix_samples_timestamp ON samples(timestamp DESC);
            CREATE INDEX IF NOT EXISTS ix_samples_period_latency ON samples(timestamp, public_latency_ms);
            CREATE TABLE IF NOT EXISTS incidents (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                started_at TEXT NOT NULL,
                ended_at TEXT,
                reason INTEGER NOT NULL,
                title TEXT NOT NULL,
                explanation TEXT NOT NULL,
                confidence TEXT NOT NULL,
                failed_checks INTEGER NOT NULL DEFAULT 1,
                worst_public_latency_ms REAL,
                worst_packet_loss_percent REAL,
                worst_jitter_ms REAL,
                evidence_count INTEGER NOT NULL DEFAULT 0,
                interface_name TEXT,
                gateway_address TEXT,
                detail TEXT
            );
            CREATE INDEX IF NOT EXISTS ix_incidents_started_at ON incidents(started_at DESC);
            CREATE UNIQUE INDEX IF NOT EXISTS ix_incidents_single_open ON incidents((1)) WHERE ended_at IS NULL;
            CREATE TABLE IF NOT EXISTS incident_evidence (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                incident_id INTEGER NOT NULL,
                timestamp TEXT NOT NULL,
                phase TEXT NOT NULL,
                is_online INTEGER NOT NULL,
                reason INTEGER NOT NULL,
                title TEXT NOT NULL,
                explanation TEXT NOT NULL,
                confidence TEXT NOT NULL,
                interface_up INTEGER NOT NULL,
                interface_name TEXT,
                interface_type TEXT,
                local_address TEXT,
                gateway_address TEXT,
                gateway_reachable INTEGER NOT NULL,
                gateway_latency_ms REAL,
                public_ip_reachable INTEGER NOT NULL,
                public_latency_ms REAL,
                packet_loss_percent REAL,
                jitter_ms REAL,
                dns_reachable INTEGER NOT NULL,
                dns_latency_ms REAL,
                http_reachable INTEGER NOT NULL,
                http_latency_ms REAL,
                public_ip TEXT,
                detail TEXT,
                FOREIGN KEY(incident_id) REFERENCES incidents(id) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS ix_incident_evidence_incident_timestamp
                ON incident_evidence(incident_id, timestamp, id);
            CREATE TABLE IF NOT EXISTS settings (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
        await EnsureColumnAsync(connection, "samples", "packet_loss_percent", "REAL", cancellationToken);
        await EnsureColumnAsync(connection, "samples", "jitter_ms", "REAL", cancellationToken);
        await EnsureColumnAsync(connection, "incidents", "worst_packet_loss_percent", "REAL", cancellationToken);
        await EnsureColumnAsync(connection, "incidents", "worst_jitter_ms", "REAL", cancellationToken);
        await EnsureColumnAsync(connection, "incidents", "evidence_count", "INTEGER NOT NULL DEFAULT 0", cancellationToken);
    }

    public async Task<long> RecordFailureCycleAsync(ProbeSnapshot probe, ProbeSnapshot incidentStartProbe,
        Diagnosis diagnosis, long? incidentId, int failedChecks, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        await InsertSampleAsync(connection, transaction, probe, diagnosis, cancellationToken);
        var id = incidentId ?? await InsertIncidentAsync(connection, transaction, incidentStartProbe, diagnosis, cancellationToken);
        await UpdateIncidentAsync(connection, transaction, id, probe, diagnosis, failedChecks, cancellationToken);
        await InsertIncidentEvidenceAsync(connection, transaction, id, probe, diagnosis, "failure", cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return id;
    }

    public async Task RecordRecoveryCycleAsync(ProbeSnapshot probe, Diagnosis diagnosis, long incidentId,
        DateTimeOffset? closeAt, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        await InsertSampleAsync(connection, transaction, probe, diagnosis, cancellationToken);
        await InsertIncidentEvidenceAsync(connection, transaction, incidentId, probe, diagnosis, "recovery", cancellationToken);
        if (closeAt is not null)
            await CloseIncidentAsync(connection, transaction, incidentId, closeAt.Value, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<long> AddSampleAsync(ProbeSnapshot probe, Diagnosis diagnosis, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        return await InsertSampleAsync(connection, null, probe, diagnosis, cancellationToken);
    }

    private static async Task<long> InsertSampleAsync(SqliteConnection connection, SqliteTransaction? transaction,
        ProbeSnapshot probe, Diagnosis diagnosis, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO samples(timestamp, is_online, reason, gateway_latency_ms, public_latency_ms,
                packet_loss_percent, jitter_ms, dns_latency_ms, http_latency_ms, interface_name,
                local_address, gateway_address, public_ip, detail)
            VALUES($timestamp, $online, $reason, $gateway, $public, $packetLoss, $jitter, $dns, $http,
                $interface, $local, $gatewayAddress, $publicIp, $detail);
            SELECT last_insert_rowid();
            """;
        Add(command, "$timestamp", Format(probe.Timestamp));
        Add(command, "$online", diagnosis.IsOnline ? 1 : 0);
        Add(command, "$reason", (int)diagnosis.Reason);
        Add(command, "$gateway", probe.GatewayLatencyMs);
        Add(command, "$public", probe.PublicLatencyMs);
        Add(command, "$packetLoss", probe.PacketLossPercent);
        Add(command, "$jitter", probe.JitterMs);
        Add(command, "$dns", probe.DnsLatencyMs);
        Add(command, "$http", probe.HttpLatencyMs);
        Add(command, "$interface", probe.InterfaceName);
        Add(command, "$local", probe.LocalAddress);
        Add(command, "$gatewayAddress", probe.GatewayAddress);
        Add(command, "$publicIp", probe.PublicIp);
        Add(command, "$detail", probe.Detail);
        return (long)(await command.ExecuteScalarAsync(cancellationToken) ?? 0L);
    }

    public async Task<ConnectionSample?> GetLatestSampleAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM samples ORDER BY id DESC LIMIT 1;";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadSample(reader) : null;
    }

    public async Task<IReadOnlyList<ConnectionSample>> GetTimelineAsync(DateTimeOffset from, int limit = 5000, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM samples WHERE timestamp >= $from ORDER BY timestamp DESC LIMIT $limit;";
        Add(command, "$from", Format(from));
        Add(command, "$limit", Math.Clamp(limit, 1, 50000));
        var rows = new List<ConnectionSample>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) rows.Add(ReadSample(reader));
        rows.Reverse();
        return rows;
    }

    public async Task<IReadOnlyList<ConnectionSample>> GetRecentSamplesAsync(int limit, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM samples ORDER BY id DESC LIMIT $limit;";
        Add(command, "$limit", Math.Clamp(limit, 1, 20));
        var rows = new List<ConnectionSample>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) rows.Add(ReadSample(reader));
        rows.Reverse();
        return rows;
    }

    public async Task<long> OpenIncidentAsync(ProbeSnapshot probe, Diagnosis diagnosis, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        return await InsertIncidentAsync(connection, null, probe, diagnosis, cancellationToken);
    }

    private static async Task<long> InsertIncidentAsync(SqliteConnection connection, SqliteTransaction? transaction,
        ProbeSnapshot probe, Diagnosis diagnosis, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO incidents(started_at, reason, title, explanation, confidence, failed_checks,
                worst_public_latency_ms, worst_packet_loss_percent, worst_jitter_ms,
                interface_name, gateway_address, detail)
            VALUES($started, $reason, $title, $explanation, $confidence, 1, $latency, $packetLoss,
                $jitter, $interface, $gateway, $detail);
            SELECT last_insert_rowid();
            """;
        Add(command, "$started", Format(probe.Timestamp));
        Add(command, "$reason", (int)diagnosis.Reason);
        Add(command, "$title", diagnosis.Title);
        Add(command, "$explanation", diagnosis.Explanation);
        Add(command, "$confidence", diagnosis.Confidence);
        Add(command, "$latency", probe.PublicLatencyMs);
        Add(command, "$packetLoss", probe.PacketLossPercent);
        Add(command, "$jitter", probe.JitterMs);
        Add(command, "$interface", probe.InterfaceName);
        Add(command, "$gateway", probe.GatewayAddress);
        Add(command, "$detail", probe.Detail);
        return (long)(await command.ExecuteScalarAsync(cancellationToken) ?? 0L);
    }

    public async Task UpdateIncidentAsync(long id, ProbeSnapshot probe, Diagnosis diagnosis, int failedChecks, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await UpdateIncidentAsync(connection, null, id, probe, diagnosis, failedChecks, cancellationToken);
    }

    private static async Task UpdateIncidentAsync(SqliteConnection connection, SqliteTransaction? transaction,
        long id, ProbeSnapshot probe, Diagnosis diagnosis, int failedChecks, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE incidents SET
                reason=$reason, title=$title, explanation=$explanation, confidence=$confidence,
                failed_checks=$checks,
                worst_public_latency_ms=CASE
                    WHEN $latency IS NULL THEN worst_public_latency_ms
                    WHEN worst_public_latency_ms IS NULL OR $latency > worst_public_latency_ms THEN $latency
                    ELSE worst_public_latency_ms END,
                worst_packet_loss_percent=CASE
                    WHEN $packetLoss IS NULL THEN worst_packet_loss_percent
                    WHEN worst_packet_loss_percent IS NULL OR $packetLoss > worst_packet_loss_percent THEN $packetLoss
                    ELSE worst_packet_loss_percent END,
                worst_jitter_ms=CASE
                    WHEN $jitter IS NULL THEN worst_jitter_ms
                    WHEN worst_jitter_ms IS NULL OR $jitter > worst_jitter_ms THEN $jitter
                    ELSE worst_jitter_ms END,
                detail=COALESCE($detail, detail)
            WHERE id=$id AND ended_at IS NULL;
            """;
        Add(command, "$id", id);
        Add(command, "$reason", (int)diagnosis.Reason);
        Add(command, "$title", diagnosis.Title);
        Add(command, "$explanation", diagnosis.Explanation);
        Add(command, "$confidence", diagnosis.Confidence);
        Add(command, "$checks", failedChecks);
        Add(command, "$latency", probe.PublicLatencyMs);
        Add(command, "$packetLoss", probe.PacketLossPercent);
        Add(command, "$jitter", probe.JitterMs);
        Add(command, "$detail", probe.Detail);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task AddIncidentEvidenceAsync(long incidentId, ProbeSnapshot probe, Diagnosis diagnosis,
        string phase, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await InsertIncidentEvidenceAsync(connection, (SqliteTransaction)transaction, incidentId, probe, diagnosis,
            phase, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static async Task InsertIncidentEvidenceAsync(SqliteConnection connection, SqliteTransaction transaction,
        long incidentId, ProbeSnapshot probe, Diagnosis diagnosis, string phase, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO incident_evidence(
                incident_id, timestamp, phase, is_online, reason, title, explanation, confidence,
                interface_up, interface_name, interface_type, local_address, gateway_address,
                gateway_reachable, gateway_latency_ms, public_ip_reachable, public_latency_ms,
                packet_loss_percent, jitter_ms, dns_reachable, dns_latency_ms, http_reachable,
                http_latency_ms, public_ip, detail)
            VALUES(
                $incidentId, $timestamp, $phase, $online, $reason, $title, $explanation, $confidence,
                $interfaceUp, $interfaceName, $interfaceType, $localAddress, $gatewayAddress,
                $gatewayReachable, $gatewayLatency, $publicReachable, $publicLatency,
                $packetLoss, $jitter, $dnsReachable, $dnsLatency, $httpReachable,
                $httpLatency, $publicIp, $detail);
            """;
        Add(command, "$incidentId", incidentId);
        Add(command, "$timestamp", Format(probe.Timestamp));
        Add(command, "$phase", phase);
        Add(command, "$online", diagnosis.IsOnline ? 1 : 0);
        Add(command, "$reason", (int)diagnosis.Reason);
        Add(command, "$title", diagnosis.Title);
        Add(command, "$explanation", diagnosis.Explanation);
        Add(command, "$confidence", diagnosis.Confidence);
        Add(command, "$interfaceUp", probe.InterfaceUp ? 1 : 0);
        Add(command, "$interfaceName", probe.InterfaceName);
        Add(command, "$interfaceType", probe.InterfaceType);
        Add(command, "$localAddress", probe.LocalAddress);
        Add(command, "$gatewayAddress", probe.GatewayAddress);
        Add(command, "$gatewayReachable", probe.GatewayReachable ? 1 : 0);
        Add(command, "$gatewayLatency", probe.GatewayLatencyMs);
        Add(command, "$publicReachable", probe.PublicIpReachable ? 1 : 0);
        Add(command, "$publicLatency", probe.PublicLatencyMs);
        Add(command, "$packetLoss", probe.PacketLossPercent);
        Add(command, "$jitter", probe.JitterMs);
        Add(command, "$dnsReachable", probe.DnsReachable ? 1 : 0);
        Add(command, "$dnsLatency", probe.DnsLatencyMs);
        Add(command, "$httpReachable", probe.HttpReachable ? 1 : 0);
        Add(command, "$httpLatency", probe.HttpLatencyMs);
        Add(command, "$publicIp", probe.PublicIp);
        Add(command, "$detail", probe.Detail);
        await command.ExecuteNonQueryAsync(cancellationToken);

        await using var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = "UPDATE incidents SET evidence_count=evidence_count+1 WHERE id=$id;";
        Add(update, "$id", incidentId);
        await update.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<IncidentEvidence>> GetIncidentEvidenceAsync(long incidentId, int limit = 5000,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = limit > 0 ? """
            SELECT * FROM incident_evidence
            WHERE incident_id=$incidentId
            ORDER BY timestamp, id
            LIMIT $limit;
            """ : """
            SELECT * FROM incident_evidence
            WHERE incident_id=$incidentId
            ORDER BY timestamp, id;
            """;
        Add(command, "$incidentId", incidentId);
        if (limit > 0) Add(command, "$limit", Math.Clamp(limit, 1, 25000));
        var rows = new List<IncidentEvidence>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) rows.Add(ReadIncidentEvidence(reader));
        return rows;
    }

    public async Task<bool> IncidentExistsAsync(long incidentId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM incidents WHERE id=$id);";
        Add(command, "$id", incidentId);
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture) == 1;
    }

    public async Task CloseIncidentAsync(long id, DateTimeOffset endedAt, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await CloseIncidentAsync(connection, null, id, endedAt, cancellationToken);
    }

    private static async Task CloseIncidentAsync(SqliteConnection connection, SqliteTransaction? transaction,
        long id, DateTimeOffset endedAt, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE incidents SET ended_at=$ended WHERE id=$id AND ended_at IS NULL;";
        Add(command, "$id", id);
        Add(command, "$ended", Format(endedAt));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<Incident?> GetOpenIncidentAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM incidents WHERE ended_at IS NULL ORDER BY id DESC LIMIT 1;";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadIncident(reader) : null;
    }

    public async Task<IReadOnlyList<Incident>> GetIncidentsAsync(int limit = 100, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM incidents ORDER BY started_at DESC LIMIT $limit;";
        Add(command, "$limit", Math.Clamp(limit, 1, 1000));
        var rows = new List<Incident>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) rows.Add(ReadIncident(reader));
        return rows;
    }

    public async Task<DateTimeOffset?> GetMonitoringSinceAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT MIN(timestamp) FROM samples;";
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is string text ? Parse(text) : null;
    }

    public async Task<PeriodStats> GetStatsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default)
    {
        var incidents = await GetIncidentsForPeriodAsync(from, to, cancellationToken);
        var downtime = incidents.Sum(x =>
        {
            var end = (x.EndedAt ?? to) > to ? to : (x.EndedAt ?? to);
            var start = x.StartedAt < from ? from : x.StartedAt;
            return Math.Max(0, (end - start).TotalSeconds);
        });
        var period = Math.Max(1, (to - from).TotalSeconds);

        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            WITH ordered AS (
                SELECT timestamp, is_online, public_latency_ms,
                    LEAD(timestamp) OVER (ORDER BY timestamp) AS next_timestamp
                FROM samples WHERE timestamp >= $from AND timestamp <= $to
            ), weighted AS (
                SELECT is_online, public_latency_ms,
                    MIN(15.0, MAX(0.0, (julianday(COALESCE(next_timestamp, $to)) - julianday(timestamp)) * 86400.0)) AS seconds
                FROM ordered
            )
            SELECT COALESCE(SUM(seconds), 0.0),
                COALESCE(SUM(CASE WHEN is_online=1 THEN seconds ELSE 0.0 END), 0.0),
                AVG(public_latency_ms), COUNT(public_latency_ms)
            FROM weighted;
            """;
        Add(command, "$from", Format(from));
        Add(command, "$to", Format(to));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        var observed = reader.GetDouble(0);
        var online = reader.GetDouble(1);
        var average = reader.IsDBNull(2) ? (double?)null : reader.GetDouble(2);
        var latencyCount = reader.GetInt64(3);
        await reader.DisposeAsync();

        double? p95 = null;
        if (latencyCount > 0)
        {
            await using var percentile = connection.CreateCommand();
            percentile.CommandText = """
                SELECT public_latency_ms FROM samples
                WHERE timestamp >= $from AND timestamp <= $to AND public_latency_ms IS NOT NULL
                ORDER BY public_latency_ms LIMIT 1 OFFSET $offset;
                """;
            Add(percentile, "$from", Format(from));
            Add(percentile, "$to", Format(to));
            Add(percentile, "$offset", Math.Max(0, (long)Math.Ceiling(latencyCount * .95) - 1));
            var value = await percentile.ExecuteScalarAsync(cancellationToken);
            if (value is not null and not DBNull) p95 = Convert.ToDouble(value, CultureInfo.InvariantCulture);
        }

        var uptime = observed <= 0 ? 0 : Math.Clamp(online / observed * 100, 0, 100);
        var unknown = Math.Max(0, period - observed);
        return new(from, to, uptime, incidents.Count, downtime, unknown, average, p95);
    }

    public async Task<string> ExportCsvAsync(CancellationToken cancellationToken = default)
    {
        var incidents = await GetAllIncidentsAsync(cancellationToken);
        var csv = new StringBuilder("StartedAt,EndedAt,DurationSeconds,Reason,Title,Confidence,FailedChecks,WorstPublicLatencyMs,WorstPacketLossPercent,WorstJitterMs,EvidenceSnapshots,Interface,Gateway,Detail\r\n");
        foreach (var incident in incidents)
        {
            var values = new[] { Format(incident.StartedAt), incident.EndedAt is null ? "" : Format(incident.EndedAt.Value),
                incident.DurationSeconds(DateTimeOffset.UtcNow).ToString("0.0", CultureInfo.InvariantCulture), incident.Reason.ToString(),
                incident.Title, incident.Confidence, incident.FailedChecks.ToString(CultureInfo.InvariantCulture),
                Number(incident.WorstPublicLatencyMs), Number(incident.WorstPacketLossPercent), Number(incident.WorstJitterMs),
                incident.EvidenceCount.ToString(CultureInfo.InvariantCulture),
                incident.InterfaceName ?? "", incident.GatewayAddress ?? "", incident.Detail ?? "" };
            csv.AppendLine(string.Join(',', values.Select(Csv)));
        }
        return csv.ToString();
    }

    public async Task<string?> ExportIncidentEvidenceCsvAsync(long incidentId, CancellationToken cancellationToken = default)
    {
        if (!await IncidentExistsAsync(incidentId, cancellationToken)) return null;
        var rows = await GetIncidentEvidenceAsync(incidentId, 0, cancellationToken);
        var csv = new StringBuilder("Timestamp,Phase,IsOnline,Reason,Title,Explanation,Confidence,InterfaceUp,InterfaceName,InterfaceType,LocalAddress,GatewayAddress,GatewayReachable,GatewayLatencyMs,PublicIpReachable,PublicLatencyMs,PacketLossPercent,JitterMs,DnsReachable,DnsLatencyMs,HttpReachable,HttpLatencyMs,PublicIp,Detail\r\n");
        foreach (var row in rows)
        {
            var values = new[]
            {
                Format(row.Timestamp), row.Phase, row.IsOnline.ToString(), row.Reason.ToString(), row.Title,
                row.Explanation, row.Confidence, row.InterfaceUp.ToString(), row.InterfaceName ?? "",
                row.InterfaceType ?? "", row.LocalAddress ?? "", row.GatewayAddress ?? "",
                row.GatewayReachable.ToString(), Number(row.GatewayLatencyMs), row.PublicIpReachable.ToString(),
                Number(row.PublicLatencyMs), Number(row.PacketLossPercent), Number(row.JitterMs),
                row.DnsReachable.ToString(), Number(row.DnsLatencyMs), row.HttpReachable.ToString(),
                Number(row.HttpLatencyMs), row.PublicIp ?? "", row.Detail ?? ""
            };
            csv.AppendLine(string.Join(',', values.Select(Csv)));
        }
        return csv.ToString();
    }

    public async Task PruneHealthySamplesAsync(DateTimeOffset before, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM samples WHERE timestamp < $before AND is_online=1;";
        Add(command, "$before", Format(before));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task<List<Incident>> GetIncidentsForPeriodAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM incidents WHERE started_at <= $to AND (ended_at IS NULL OR ended_at >= $from) ORDER BY started_at;";
        Add(command, "$from", Format(from));
        Add(command, "$to", Format(to));
        var rows = new List<Incident>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) rows.Add(ReadIncident(reader));
        return rows;
    }

    private async Task<List<Incident>> GetAllIncidentsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM incidents ORDER BY started_at DESC;";
        var rows = new List<Incident>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) rows.Add(ReadIncident(reader));
        return rows;
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static ConnectionSample ReadSample(SqliteDataReader reader) => new(
        reader.GetInt64(reader.GetOrdinal("id")), Parse(reader.GetString(reader.GetOrdinal("timestamp"))),
        reader.GetInt64(reader.GetOrdinal("is_online")) == 1, (FailureReason)reader.GetInt32(reader.GetOrdinal("reason")),
        NullableDouble(reader, "gateway_latency_ms"), NullableDouble(reader, "public_latency_ms"),
        NullableDouble(reader, "packet_loss_percent"), NullableDouble(reader, "jitter_ms"),
        NullableDouble(reader, "dns_latency_ms"), NullableDouble(reader, "http_latency_ms"),
        NullableString(reader, "interface_name"), NullableString(reader, "local_address"),
        NullableString(reader, "gateway_address"), NullableString(reader, "public_ip"), NullableString(reader, "detail"));

    private static Incident ReadIncident(SqliteDataReader reader) => new(
        reader.GetInt64(reader.GetOrdinal("id")), Parse(reader.GetString(reader.GetOrdinal("started_at"))),
        NullableDate(reader, "ended_at"), (FailureReason)reader.GetInt32(reader.GetOrdinal("reason")),
        reader.GetString(reader.GetOrdinal("title")), reader.GetString(reader.GetOrdinal("explanation")),
        reader.GetString(reader.GetOrdinal("confidence")), reader.GetInt32(reader.GetOrdinal("failed_checks")),
        NullableDouble(reader, "worst_public_latency_ms"), NullableDouble(reader, "worst_packet_loss_percent"),
        NullableDouble(reader, "worst_jitter_ms"), reader.GetInt32(reader.GetOrdinal("evidence_count")),
        NullableString(reader, "interface_name"),
        NullableString(reader, "gateway_address"), NullableString(reader, "detail"));

    private static IncidentEvidence ReadIncidentEvidence(SqliteDataReader reader) => new(
        reader.GetInt64(reader.GetOrdinal("id")), reader.GetInt64(reader.GetOrdinal("incident_id")),
        Parse(reader.GetString(reader.GetOrdinal("timestamp"))), reader.GetString(reader.GetOrdinal("phase")),
        reader.GetInt64(reader.GetOrdinal("is_online")) == 1, (FailureReason)reader.GetInt32(reader.GetOrdinal("reason")),
        reader.GetString(reader.GetOrdinal("title")), reader.GetString(reader.GetOrdinal("explanation")),
        reader.GetString(reader.GetOrdinal("confidence")), reader.GetInt64(reader.GetOrdinal("interface_up")) == 1,
        NullableString(reader, "interface_name"), NullableString(reader, "interface_type"),
        NullableString(reader, "local_address"), NullableString(reader, "gateway_address"),
        reader.GetInt64(reader.GetOrdinal("gateway_reachable")) == 1, NullableDouble(reader, "gateway_latency_ms"),
        reader.GetInt64(reader.GetOrdinal("public_ip_reachable")) == 1, NullableDouble(reader, "public_latency_ms"),
        NullableDouble(reader, "packet_loss_percent"), NullableDouble(reader, "jitter_ms"),
        reader.GetInt64(reader.GetOrdinal("dns_reachable")) == 1, NullableDouble(reader, "dns_latency_ms"),
        reader.GetInt64(reader.GetOrdinal("http_reachable")) == 1, NullableDouble(reader, "http_latency_ms"),
        NullableString(reader, "public_ip"), NullableString(reader, "detail"));

    private static async Task EnsureColumnAsync(SqliteConnection connection, string table, string column,
        string definition, CancellationToken cancellationToken)
    {
        await using var inspect = connection.CreateCommand();
        inspect.CommandText = $"PRAGMA table_info({table});";
        await using var reader = await inspect.ExecuteReaderAsync(cancellationToken);
        var exists = false;
        while (await reader.ReadAsync(cancellationToken))
        {
            if (string.Equals(reader.GetString(reader.GetOrdinal("name")), column, StringComparison.OrdinalIgnoreCase))
            {
                exists = true;
                break;
            }
        }
        await reader.DisposeAsync();
        if (exists) return;

        await using var alter = connection.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition};";
        await alter.ExecuteNonQueryAsync(cancellationToken);
    }

    private static double? NullableDouble(SqliteDataReader reader, string name) =>
        reader.IsDBNull(reader.GetOrdinal(name)) ? null : reader.GetDouble(reader.GetOrdinal(name));
    private static string? NullableString(SqliteDataReader reader, string name) =>
        reader.IsDBNull(reader.GetOrdinal(name)) ? null : reader.GetString(reader.GetOrdinal(name));
    private static DateTimeOffset? NullableDate(SqliteDataReader reader, string name) =>
        reader.IsDBNull(reader.GetOrdinal(name)) ? null : Parse(reader.GetString(reader.GetOrdinal(name)));
    private static string Format(DateTimeOffset value) => value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
    private static DateTimeOffset Parse(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
    private static void Add(SqliteCommand command, string name, object? value) => command.Parameters.AddWithValue(name, value ?? DBNull.Value);
    private static string Number(double? value) => value?.ToString("0.###", CultureInfo.InvariantCulture) ?? "";
    private static string Csv(string value) => $"\"{value.Replace("\"", "\"\"")}\"";
}
