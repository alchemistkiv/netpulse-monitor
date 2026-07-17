using NetPulseMonitor.Data;

namespace NetPulseMonitor.Monitoring;

public sealed class MonitorCoordinator
{
    private readonly MonitorStore _store;
    private readonly MonitorSettings _settings;
    private int _consecutiveFailures;
    private int _consecutiveSuccesses;
    private long? _openIncidentId;
    private FailureReason? _openIncidentReason;
    private ProbeSnapshot? _firstFailure;
    private DateTimeOffset? _firstRecoveryAt;

    public MonitorCoordinator(MonitorStore store, MonitorSettings settings)
    {
        _store = store;
        _settings = settings;
    }

    public bool IsDegraded => _consecutiveFailures > 0 || _openIncidentId is not null;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var open = await _store.GetOpenIncidentAsync(cancellationToken);
        if (open is not null)
        {
            _openIncidentId = open.Id;
            _openIncidentReason = open.Reason;
            _consecutiveFailures = Math.Max(open.FailedChecks, _settings.ConfirmationFailures);
            return;
        }

        var recent = await _store.GetRecentSamplesAsync(_settings.ConfirmationFailures, cancellationToken);
        var failures = recent.Reverse().TakeWhile(x => !x.IsOnline).Reverse().ToArray();
        var maxGap = TimeSpan.FromSeconds(_settings.DegradedIntervalSeconds * _settings.ConfirmationFailures * 2);
        if (failures.Length > 0 && DateTimeOffset.UtcNow - failures[^1].Timestamp <= maxGap)
        {
            _consecutiveFailures = failures.Length;
            _firstFailure = FromSample(failures[0]);
        }
    }

    public async Task<Diagnosis> HandleAsync(ProbeSnapshot probe, CancellationToken cancellationToken = default)
    {
        var diagnosis = DiagnosisEngine.Diagnose(probe);
        await _store.AddSampleAsync(probe, diagnosis, cancellationToken);

        if (!diagnosis.IsOnline)
        {
            _consecutiveSuccesses = 0;
            _firstRecoveryAt = null;
            _consecutiveFailures++;
            _firstFailure ??= probe;

            if (_openIncidentId is null && _consecutiveFailures >= _settings.ConfirmationFailures)
            {
                var incidentProbe = _firstFailure with
                {
                    Detail = probe.Detail ?? _firstFailure.Detail,
                    PublicLatencyMs = probe.PublicLatencyMs ?? _firstFailure.PublicLatencyMs,
                    PacketLossPercent = probe.PacketLossPercent ?? _firstFailure.PacketLossPercent,
                    JitterMs = probe.JitterMs ?? _firstFailure.JitterMs
                };
                _openIncidentId = await _store.OpenIncidentAsync(incidentProbe, diagnosis, cancellationToken);
                _openIncidentReason = diagnosis.Reason;
                await _store.UpdateIncidentAsync(_openIncidentId.Value, probe, diagnosis, _consecutiveFailures, cancellationToken);
            }
            else if (_openIncidentId is not null)
            {
                _openIncidentReason = diagnosis.Reason;
                await _store.UpdateIncidentAsync(_openIncidentId.Value, probe, diagnosis, _consecutiveFailures, cancellationToken);
            }

            if (_openIncidentId is not null)
                await _store.AddIncidentEvidenceAsync(_openIncidentId.Value, probe, diagnosis, "failure", cancellationToken);
        }
        else
        {
            _consecutiveFailures = 0;
            _firstFailure = null;

            if (_openIncidentId is not null)
            {
                await _store.AddIncidentEvidenceAsync(_openIncidentId.Value, probe, diagnosis, "recovery", cancellationToken);
                _consecutiveSuccesses++;
                _firstRecoveryAt ??= probe.Timestamp;
                var requiredSuccesses = _openIncidentReason == FailureReason.ConnectionQuality
                    ? _settings.QualityRecoverySuccesses
                    : _settings.ConfirmationFailures;
                if (_consecutiveSuccesses >= requiredSuccesses)
                {
                    await _store.CloseIncidentAsync(_openIncidentId.Value, _firstRecoveryAt.Value, cancellationToken);
                    _openIncidentId = null;
                    _openIncidentReason = null;
                    _consecutiveSuccesses = 0;
                    _firstRecoveryAt = null;
                }
            }
        }

        return diagnosis;
    }

    private static ProbeSnapshot FromSample(ConnectionSample sample)
    {
        var interfaceUp = sample.Reason != FailureReason.LocalAdapter;
        var gateway = sample.Reason is not (FailureReason.LocalAdapter or FailureReason.Gateway);
        var publicIp = sample.Reason is not (FailureReason.LocalAdapter or FailureReason.Gateway or FailureReason.IspOrUpstream);
        var dns = sample.Reason is FailureReason.Healthy or FailureReason.WebAccess;
        var http = sample.Reason == FailureReason.Healthy;
        return new(sample.Timestamp, interfaceUp, sample.InterfaceName, null, sample.LocalAddress, sample.GatewayAddress,
            gateway, sample.GatewayLatencyMs, publicIp, sample.PublicLatencyMs, dns, sample.DnsLatencyMs,
            http, sample.HttpLatencyMs, sample.PublicIp, sample.PacketLossPercent, sample.JitterMs, sample.Detail);
    }
}
