using System.Collections.Concurrent;
using NetPulseMonitor.Monitoring;

namespace NetPulseMonitor.Data;

public sealed class StatsCache
{
    private readonly MonitorStore _store;
    private readonly ConcurrentDictionary<int, CacheEntry> _entries = new();
    private readonly SemaphoreSlim _gate = new(1, 1);

    public StatsCache(MonitorStore store) => _store = store;

    public async Task<PeriodStats> GetAsync(int hours, CancellationToken cancellationToken)
    {
        var ttl = hours <= 24 ? TimeSpan.FromSeconds(20) : TimeSpan.FromMinutes(5);
        if (_entries.TryGetValue(hours, out var hit) && DateTimeOffset.UtcNow - hit.CreatedAt < ttl)
            return hit.Stats;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_entries.TryGetValue(hours, out hit) && DateTimeOffset.UtcNow - hit.CreatedAt < ttl)
                return hit.Stats;

            var to = DateTimeOffset.UtcNow;
            var requestedFrom = to.AddHours(-hours);
            var since = await _store.GetMonitoringSinceAsync(cancellationToken);
            var from = since is not null && since > requestedFrom ? since.Value : requestedFrom;
            var stats = await _store.GetStatsAsync(from, to, cancellationToken);
            _entries[hours] = new(DateTimeOffset.UtcNow, stats);
            return stats;
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed record CacheEntry(DateTimeOffset CreatedAt, PeriodStats Stats);
}
