using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using SentinelPbx.Service.Hubs;

namespace SentinelPbx.Service.Rca;

/// <summary>
/// Orchestrazione asincrona delle analisi RCA. L'endpoint HTTP delega qui,
/// riceve subito un job id e chiude la connessione: il risultato viaggia poi
/// via SignalR ("rcaResult") quando il modello ha finito. Così il fetch del
/// browser non timeout-a durante inferenze lunghe (qwen3:4b su CPU).
/// </summary>
public class RcaJobRunner
{
    private readonly IncidentCollector _collector;
    private readonly RcaAgent _agent;
    private readonly IHubContext<EventsHub> _hub;
    private readonly ILogger<RcaJobRunner> _log;
    private readonly ConcurrentDictionary<string, RcaJob> _jobs = new();

    public RcaJobRunner(IncidentCollector collector, RcaAgent agent,
        IHubContext<EventsHub> hub, ILogger<RcaJobRunner> log)
    {
        _collector = collector; _agent = agent; _hub = hub; _log = log;
    }

    /// <summary>
    /// Avvia un'analisi. Ritorna il jobId immediatamente; l'esecuzione prosegue
    /// in background e pubblica il risultato via SignalR alla fine.
    /// </summary>
    public RcaJob Start(string channelId)
    {
        var bundle = _collector.Collect(channelId);
        if (bundle is null)
            return new RcaJob("", channelId, "not_found", null, "Canale non trovato nello storico");

        var jobId = Guid.NewGuid().ToString("N")[..12];
        var job = new RcaJob(jobId, channelId, "running", null, null);
        _jobs[jobId] = job;
        _log.LogInformation("RCA job {JobId} avviato per canale {ChannelId}", jobId, channelId);

        _ = Task.Run(async () =>
        {
            try
            {
                var report = await _agent.AnalyzeAsync(bundle, CancellationToken.None);
                var done = job with { Status = "done", Result = report };
                _jobs[jobId] = done;
                await _hub.Clients.All.SendAsync("rcaResult", new
                {
                    jobId, channelId, status = "done",
                    bundleSummary = bundle.Call, analysis = report
                });
                _log.LogInformation("RCA job {JobId} completato", jobId);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "RCA job {JobId} fallito", jobId);
                var failed = job with { Status = "error", Error = ex.Message };
                _jobs[jobId] = failed;
                await _hub.Clients.All.SendAsync("rcaResult", new
                {
                    jobId, channelId, status = "error", error = ex.Message
                });
            }
        });

        return job;
    }

    /// <summary>Recupera lo stato di un job (per polling di fallback).</summary>
    public RcaJob? Get(string jobId) => _jobs.TryGetValue(jobId, out var j) ? j : null;
}

public record RcaJob(string JobId, string ChannelId, string Status, object? Result, string? Error);
