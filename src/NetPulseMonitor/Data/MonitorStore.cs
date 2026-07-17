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
                interface_name TEXT,
                gateway_address TEXT,
                detail TEXT
            );
            CREATE INDEX IF NOT EXISTS ix_incidents_started_at ON incidents(started_at DESC);
            CREATE UNIQUE INDEX IF NOT EXISTS ix_incidents_single_open ON incidents((1)) WHERE ended_at IS NULL;
            CREATE TABLE IF NOT EXISTS settings (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<long> AddSampleAsync(ProbeSnapshot probe, Diagnosis diagnosis, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO samples(timestamp, is_online, reason, gateway_latency_ms, public_latency_ms,
                dns_latency_ms, http_latency_ms, interface_name, local_address, gateway_address, public_ip, detail)
            VALUES($timestamp, $online, $reason, $gateway, $public, $dns, $http, $interface,
                $local, $gatewayAddress, $publicIp, $detail);
            SELECT last_insert_rowid();
            """;
        Add(command, "$timestamp", Format(probe.Timestamp));
        Add(command, "$online", diagnosis.IsOnline ? 1 : 0);
        Add(command, "$reason", (int)diagnosis.Reason);
        Add(command, "$gateway", probe.GatewayLatencyMs);
        Add(command, "$public", probe.PublicLatencyMs);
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
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO incidents(started_at, reason, title, explanation, confidence, failed_checks,
                worst_public_latency_ms, interface_name, gateway_address, detail)
            VALUES($started, $reason, $title, $explanation, $confidence, 1, $latency, $interface, $gateway, $detail);
            SELECT last_insert_rowid();
            """;
        Add(command, "$started", Format(probe.Timestamp));
        Add(command, "$reason", (int)diagnosis.Reason);
        Add(command, "$title", diagnosis.Title);
        Add(command, "$explanation", diagnosis.Explanation);
        Add(command, "$confidence", diagnosis.Confidence);
        Add(command, "$latency", probe.PublicLatencyMs);
        Add(command, "$interface", probe.InterfaceName);
        Add(command, "$gateway", probe.GatewayAddress);
        Add(command, "$detail", probe.Detail);
        return (long)(await command.ExecuteScalarAsync(cancellationToken) ?? 0L);
    }

    public async Task UpdateIncidentAsync(long id, ProbeSnapshot probe, Diagnosis diagnosis, int failedChecks, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE incidents SET
                reason=$reason, title=$title, explanation=$explanation, confidence=$confidence,
                failed_checks=$checks,
                worst_public_latency_ms=CASE
                    WHEN $latency IS NULL THEN worst_public_latency_ms
                    WHEN worst_public_latency_ms IS NULL OR $latency > worst_public_latency_ms THEN $latency
                    ELSE worst_public_latency_ms END,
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
        Add(command, "$detail", probe.Detail);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task CloseIncidentAsync(long id, DateTimeOffset endedAt, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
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
        var csv = new StringBuilder("StartedAt,EndedAt,DurationSeconds,Reason,Title,Confidence,FailedChecks,Interface,Gateway,Detail\r\n");
        foreach (var incident in incidents)
        {
            var values = new[] { Format(incident.StartedAt), incident.EndedAt is null ? "" : Format(incident.EndedAt.Value),
                incident.DurationSeconds(DateTimeOffset.UtcNow).ToString("0.0", CultureInfo.InvariantCulture), incident.Reason.ToString(),
                incident.Title, incident.Confidence, incident.FailedChecks.ToString(CultureInfo.InvariantCulture),
                incident.InterfaceName ?? "", incident.GatewayAddress ?? "", incident.Detail ?? "" };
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
        NullableDouble(reader, "dns_latency_ms"), NullableDouble(reader, "http_latency_ms"),
        NullableString(reader, "interface_name"), NullableString(reader, "local_address"),
        NullableString(reader, "gateway_address"), NullableString(reader, "public_ip"), NullableString(reader, "detail"));

    private static Incident ReadIncident(SqliteDataReader reader) => new(
        reader.GetInt64(reader.GetOrdinal("id")), Parse(reader.GetString(reader.GetOrdinal("started_at"))),
        NullableDate(reader, "ended_at"), (FailureReason)reader.GetInt32(reader.GetOrdinal("reason")),
        reader.GetString(reader.GetOrdinal("title")), reader.GetString(reader.GetOrdinal("explanation")),
        reader.GetString(reader.GetOrdinal("confidence")), reader.GetInt32(reader.GetOrdinal("failed_checks")),
        NullableDouble(reader, "worst_public_latency_ms"), NullableString(reader, "interface_name"),
        NullableString(reader, "gateway_address"), NullableString(reader, "detail"));

    private static double? NullableDouble(SqliteDataReader reader, string name) =>
        reader.IsDBNull(reader.GetOrdinal(name)) ? null : reader.GetDouble(reader.GetOrdinal(name));
    private static string? NullableString(SqliteDataReader reader, string name) =>
        reader.IsDBNull(reader.GetOrdinal(name)) ? null : reader.GetString(reader.GetOrdinal(name));
    private static DateTimeOffset? NullableDate(SqliteDataReader reader, string name) =>
        reader.IsDBNull(reader.GetOrdinal(name)) ? null : Parse(reader.GetString(reader.GetOrdinal(name)));
    private static string Format(DateTimeOffset value) => value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
    private static DateTimeOffset Parse(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
    private static void Add(SqliteCommand command, string name, object? value) => command.Parameters.AddWithValue(name, value ?? DBNull.Value);
    private static string Csv(string value) => $"\"{value.Replace("\"", "\"\"")}\"";
}
