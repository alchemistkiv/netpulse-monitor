using NetPulseMonitor.Data;

namespace NetPulseMonitor.Monitoring;

public sealed class MonitorWorker : BackgroundService
{
    private readonly INetworkProbe _probe;
    private readonly MonitorCoordinator _coordinator;
    private readonly MonitorRuntimeState _runtime;
    private readonly MonitorStore _store;
    private readonly MonitorSettings _settings;
    private readonly ILogger<MonitorWorker> _logger;
    private DateTimeOffset _nextPrune = DateTimeOffset.MinValue;
    private DateTimeOffset _lastPersistedError = DateTimeOffset.MinValue;

    public MonitorWorker(INetworkProbe probe, MonitorCoordinator coordinator, MonitorRuntimeState runtime,
        MonitorStore store, MonitorSettings settings, ILogger<MonitorWorker> logger)
    {
        _probe = probe;
        _coordinator = coordinator;
        _runtime = runtime;
        _store = store;
        _settings = settings;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await _coordinator.InitializeAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var result = await _probe.ProbeAsync(stoppingToken);
                var diagnosis = await _coordinator.HandleAsync(result, stoppingToken);
                _runtime.Update(result, diagnosis);

                if (DateTimeOffset.UtcNow >= _nextPrune)
                {
                    await _store.PruneHealthySamplesAsync(DateTimeOffset.UtcNow.AddDays(-90), stoppingToken);
                    _nextPrune = DateTimeOffset.UtcNow.AddDays(1);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "The monitoring cycle failed; the service will keep retrying.");
                _runtime.MarkError(ex);
                if (DateTimeOffset.UtcNow - _lastPersistedError >= TimeSpan.FromMinutes(1))
                {
                    _lastPersistedError = DateTimeOffset.UtcNow;
                    try
                    {
                        var path = Path.Combine(Path.GetDirectoryName(_store.DatabasePath)!, "service-errors.log");
                        await File.AppendAllTextAsync(path,
                            $"{DateTimeOffset.Now:O}\t{ex.GetType().Name}\t{ex.Message}{Environment.NewLine}", stoppingToken);
                    }
                    catch { /* Monitoring must keep retrying even if the diagnostic log is unavailable. */ }
                }
            }

            var seconds = _coordinator.IsDegraded ? _settings.DegradedIntervalSeconds : _settings.HealthyIntervalSeconds;
            try { await Task.Delay(TimeSpan.FromSeconds(seconds), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
