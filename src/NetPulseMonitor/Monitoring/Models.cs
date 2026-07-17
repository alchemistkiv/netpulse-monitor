namespace NetPulseMonitor.Monitoring;

public enum FailureReason
{
    Healthy,
    LocalAdapter,
    Gateway,
    IspOrUpstream,
    Dns,
    WebAccess,
    Unknown,
    ConnectionQuality
}

public sealed record ProbeSnapshot(
    DateTimeOffset Timestamp,
    bool InterfaceUp,
    string? InterfaceName,
    string? InterfaceType,
    string? LocalAddress,
    string? GatewayAddress,
    bool GatewayReachable,
    double? GatewayLatencyMs,
    bool PublicIpReachable,
    double? PublicLatencyMs,
    bool DnsReachable,
    double? DnsLatencyMs,
    bool HttpReachable,
    double? HttpLatencyMs,
    string? PublicIp,
    double? PacketLossPercent = null,
    double? JitterMs = null,
    string? Detail = null);

public sealed record Diagnosis(
    FailureReason Reason,
    bool IsOnline,
    string Title,
    string Explanation,
    string Confidence);

public sealed record ConnectionSample(
    long Id,
    DateTimeOffset Timestamp,
    bool IsOnline,
    FailureReason Reason,
    double? GatewayLatencyMs,
    double? PublicLatencyMs,
    double? PacketLossPercent,
    double? JitterMs,
    double? DnsLatencyMs,
    double? HttpLatencyMs,
    string? InterfaceName,
    string? LocalAddress,
    string? GatewayAddress,
    string? PublicIp,
    string? Detail);

public sealed record Incident(
    long Id,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    FailureReason Reason,
    string Title,
    string Explanation,
    string Confidence,
    int FailedChecks,
    double? WorstPublicLatencyMs,
    double? WorstPacketLossPercent,
    double? WorstJitterMs,
    int EvidenceCount,
    string? InterfaceName,
    string? GatewayAddress,
    string? Detail)
{
    public bool IsOpen => EndedAt is null;
    public double DurationSeconds(DateTimeOffset now) =>
        Math.Max(0, ((EndedAt ?? now) - StartedAt).TotalSeconds);
}

public sealed record IncidentEvidence(
    long Id,
    long IncidentId,
    DateTimeOffset Timestamp,
    string Phase,
    bool IsOnline,
    FailureReason Reason,
    string Title,
    string Explanation,
    string Confidence,
    bool InterfaceUp,
    string? InterfaceName,
    string? InterfaceType,
    string? LocalAddress,
    string? GatewayAddress,
    bool GatewayReachable,
    double? GatewayLatencyMs,
    bool PublicIpReachable,
    double? PublicLatencyMs,
    double? PacketLossPercent,
    double? JitterMs,
    bool DnsReachable,
    double? DnsLatencyMs,
    bool HttpReachable,
    double? HttpLatencyMs,
    string? PublicIp,
    string? Detail);

public sealed record MonitorSettings(
    int HealthyIntervalSeconds = 3,
    int DegradedIntervalSeconds = 1,
    int ConfirmationFailures = 1,
    int QualityRecoverySuccesses = 3);

public sealed record DashboardSnapshot(
    DateTimeOffset ServerTime,
    ConnectionSample? Current,
    Diagnosis? Diagnosis,
    Incident? ActiveIncident,
    string DataPath,
    DateTimeOffset? MonitoringSince,
    DateTimeOffset? LastSuccessfulProbe,
    string? MonitorError);

public sealed record PeriodStats(
    DateTimeOffset From,
    DateTimeOffset To,
    double UptimePercent,
    int IncidentCount,
    double TotalDowntimeSeconds,
    double UnknownSeconds,
    double? AverageLatencyMs,
    double? P95LatencyMs);
