namespace NetPulseMonitor.Monitoring;

public sealed record RuntimeSnapshot(ProbeSnapshot? Probe, Diagnosis? Diagnosis, DateTimeOffset? LastUpdated,
    string? LastError, DateTimeOffset? LastErrorAt);

public sealed class MonitorRuntimeState
{
    private RuntimeSnapshot _snapshot = new(null, null, null, null, null);
    public RuntimeSnapshot Current => Volatile.Read(ref _snapshot);
    public void Update(ProbeSnapshot probe, Diagnosis diagnosis) =>
        Volatile.Write(ref _snapshot, new(probe, diagnosis, DateTimeOffset.UtcNow, null, null));

    public void MarkError(Exception exception)
    {
        var current = Current;
        Volatile.Write(ref _snapshot, current with
        {
            LastError = $"{exception.GetType().Name}: {exception.Message}",
            LastErrorAt = DateTimeOffset.UtcNow
        });
    }
}
