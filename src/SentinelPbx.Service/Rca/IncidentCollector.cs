using SentinelPbx.Service.State;

namespace SentinelPbx.Service.Rca;

public record IncidentBundle(
    object Call,
    List<PbxEvent> CallEvents,
    List<PbxEvent> ContextEvents,
    List<EndpointInfo> Endpoints,
    List<string> CdrLines,
    string CollectedAt);

/// <summary>
/// Raccolta DETERMINISTICA dei dati dell'incidente: nessuna AI qui.
/// Il bundle è riproducibile e testabile; l'LLM riceve solo fatti, mai accesso diretto al sistema.
/// </summary>
public class IncidentCollector
{
    private readonly PbxState _state;
    private readonly string _cdrPath;
    private readonly ILogger<IncidentCollector> _log;

    public IncidentCollector(PbxState state, IConfiguration cfg, ILogger<IncidentCollector> log)
    {
        _state = state;
        _cdrPath = cfg["Cdr:Path"] ?? "";
        _log = log;
    }

    public IncidentBundle? Collect(string channelId)
    {
        var call = _state.GetCall(channelId);
        if (call is null) return null;

        var from = call.Start.AddSeconds(-30);
        var to = (call.End ?? DateTimeOffset.UtcNow).AddSeconds(5);

        return new IncidentBundle(
            Call: new
            {
                call.Id, call.Name, call.Caller, call.ChannelState,
                call.Start, call.End, call.Cause, call.CauseTxt
            },
            CallEvents: call.Events.ToList(),
            // Payload contenuto: il contesto ampio rallentava molto il prompt processing
            // dell'LLM su CPU (2000+ token). 8 eventi coprono comunque la finestra utile.
            ContextEvents: _state.EventsBetween(from, to)
                .Where(e => e.ChannelId != channelId).Take(8).ToList(),
            Endpoints: _state.SnapshotEndpoints(),
            CdrLines: TryReadCdr(call),
            CollectedAt: DateTimeOffset.UtcNow.ToString("O"));
    }

    private List<string> TryReadCdr(CallRecord call)
    {
        try
        {
            var path = PathResolver.Resolve(_cdrPath);
            if (!File.Exists(path)) return new List<string> { "(CDR non disponibile)" };

            // Ultime 200 righe, filtrate sul nome canale o sul chiamante
            var lines = File.ReadLines(path).TakeLast(200);
            var needle1 = call.Name;
            var needle2 = string.IsNullOrEmpty(call.Caller) ? "\u0000" : call.Caller;
            var hits = lines.Where(l =>
                    (!string.IsNullOrEmpty(needle1) && l.Contains(needle1)) || l.Contains(needle2))
                .TakeLast(5).ToList();
            return hits.Count > 0 ? hits : new List<string> { "(nessuna riga CDR corrispondente)" };
        }
        catch (Exception ex)
        {
            _log.LogWarning("Lettura CDR fallita: {Message}", ex.Message);
            return new List<string> { $"(errore lettura CDR: {ex.Message})" };
        }
    }
}
