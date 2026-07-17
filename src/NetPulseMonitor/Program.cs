using System.Text.Json.Serialization;
using NetPulseMonitor.Data;
using NetPulseMonitor.Monitoring;
using Microsoft.AspNetCore.ResponseCompression;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://127.0.0.1:5137");
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
});
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = false;
    options.Providers.Add<GzipCompressionProvider>();
});

var dataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NetPulseMonitor");
Directory.CreateDirectory(dataDirectory);
var store = new MonitorStore(Path.Combine(dataDirectory, "netpulse-monitor.db"));
await store.InitializeAsync();

var settings = new MonitorSettings();
builder.Services.AddSingleton(store);
builder.Services.AddSingleton(settings);
builder.Services.AddSingleton<StatsCache>();
builder.Services.AddSingleton<MonitorRuntimeState>();
builder.Services.AddSingleton<INetworkProbe, NetworkProbe>();
builder.Services.AddSingleton<MonitorCoordinator>();
builder.Services.AddHostedService<MonitorWorker>();

var app = builder.Build();
app.UseResponseCompression();
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = "no-cache"
});

app.MapGet("/api/status", async (MonitorStore db, MonitorRuntimeState runtime, CancellationToken ct) =>
{
    var latest = await db.GetLatestSampleAsync(ct);
    var incident = await db.GetOpenIncidentAsync(ct);
    var since = await db.GetMonitoringSinceAsync(ct);
    var state = runtime.Current;
    return Results.Ok(new DashboardSnapshot(DateTimeOffset.UtcNow, latest, state.Diagnosis,
        incident, db.DatabasePath, since, state.LastUpdated, state.LastError));
});

app.MapGet("/api/incidents", async (int? limit, MonitorStore db, CancellationToken ct) =>
    Results.Ok(await db.GetIncidentsAsync(Math.Clamp(limit ?? 100, 1, 500), ct)));

app.MapGet("/api/incidents/{id:long}/evidence", async (long id, MonitorStore db, CancellationToken ct) =>
{
    if (!await db.IncidentExistsAsync(id, ct)) return Results.NotFound();
    return Results.Ok(await db.GetIncidentEvidenceAsync(id, 5000, ct));
});

app.MapGet("/api/incidents/{id:long}/evidence.csv", async (long id, MonitorStore db, CancellationToken ct) =>
{
    var csv = await db.ExportIncidentEvidenceCsvAsync(id, ct);
    if (csv is null) return Results.NotFound();
    var bytes = System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(csv)).ToArray();
    return Results.File(bytes, "text/csv; charset=utf-8", $"netpulse-incident-{id}-evidence.csv");
});

app.MapGet("/api/timeline", async (int? hours, MonitorStore db, CancellationToken ct) =>
{
    var boundedHours = Math.Clamp(hours ?? 24, 1, 168);
    var rows = await db.GetTimelineAsync(DateTimeOffset.UtcNow.AddHours(-boundedHours), 25000, ct);
    if (rows.Count <= 900) return Results.Ok(rows);
    var step = (int)Math.Ceiling(rows.Count / 900d);
    var compact = rows.Where((_, index) => index % step == 0 || index == rows.Count - 1).ToArray();
    return Results.Ok(compact);
});

app.MapGet("/api/stats", async (int? hours, StatsCache cache, CancellationToken ct) =>
{
    var boundedHours = Math.Clamp(hours ?? 24, 1, 24 * 90);
    return Results.Ok(await cache.GetAsync(boundedHours, ct));
});

app.MapGet("/api/export.csv", async (MonitorStore db, CancellationToken ct) =>
{
    var bytes = System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(await db.ExportCsvAsync(ct))).ToArray();
    return Results.File(bytes, "text/csv; charset=utf-8", $"netpulse-incidents-{DateTime.Now:yyyy-MM-dd}.csv");
});

app.MapGet("/api/settings", (MonitorSettings current) => Results.Ok(new
{
    current.HealthyIntervalSeconds,
    current.DegradedIntervalSeconds,
    current.ConfirmationFailures,
    current.QualityRecoverySuccesses,
    PacketLossIncidentThresholdPercent = DiagnosisEngine.PacketLossThresholdPercent,
    JitterIncidentThresholdMs = DiagnosisEngine.JitterThresholdMs,
    HealthyRetentionDays = 90,
    IncidentsAreNeverDeleted = true,
    IncidentEvidenceIsNeverDeleted = true,
    DashboardAddress = "http://127.0.0.1:5137"
}));

app.MapGet("/api/health", (MonitorRuntimeState runtime) =>
{
    var state = runtime.Current;
    var age = state.LastUpdated is null ? TimeSpan.MaxValue : DateTimeOffset.UtcNow - state.LastUpdated.Value;
    var healthy = age <= TimeSpan.FromSeconds(20);
    var payload = new { status = healthy ? "ok" : "stale", time = DateTimeOffset.UtcNow,
        lastSuccessfulProbe = state.LastUpdated, error = healthy ? null : state.LastError };
    return healthy ? Results.Ok(payload) : Results.Json(payload, statusCode: StatusCodes.Status503ServiceUnavailable);
});
app.MapFallbackToFile("index.html");

await app.RunAsync();
