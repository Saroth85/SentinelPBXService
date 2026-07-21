using SentinelPbx.Service.Ari;
using SentinelPbx.Service.Hubs;
using SentinelPbx.Service.Rca;
using SentinelPbx.Service.State;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(k =>
{
    k.Limits.RequestHeadersTimeout = TimeSpan.FromMinutes(10);
    k.Limits.KeepAliveTimeout = TimeSpan.FromMinutes(10);
});
builder.Services.AddSignalR();
builder.Services.AddHttpClient();
builder.Services.AddSingleton<PbxState>();
builder.Services.AddSingleton<KnowledgeBase>();
builder.Services.AddSingleton<IncidentCollector>();
builder.Services.AddSingleton<RcaAgent>();
builder.Services.AddSingleton<RcaJobRunner>();
builder.Services.AddHostedService<AriListener>();

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapHub<EventsHub>("/hub/events");

// Snapshot completo dello stato PBX
app.MapGet("/api/state", (PbxState state) => Results.Json(state.Snapshot()));

// Root Cause Analysis di una chiamata: avvio asincrono.
// L'endpoint ritorna subito il jobId, l'analisi gira in background e il
// risultato viene pubblicato via SignalR (evento "rcaResult") — così il
// browser non deve tenere aperta una richiesta HTTP per minuti.
app.MapPost("/api/rca/{channelId}", (string channelId, RcaJobRunner runner) =>
{
    var job = runner.Start(channelId);
    if (job.Status == "not_found")
        return Results.NotFound(new { error = job.Error });
    return Results.Accepted($"/api/rca/status/{job.JobId}",
        new { jobId = job.JobId, channelId, status = job.Status });
});

// Polling di fallback per il risultato del job (utile se il browser
// perde la connessione hub durante l'analisi).
app.MapGet("/api/rca/status/{jobId}", (string jobId, RcaJobRunner runner) =>
{
    var job = runner.Get(jobId);
    return job is null ? Results.NotFound() : Results.Json(job);
});

app.Run("http://localhost:5080");
