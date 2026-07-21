namespace SentinelPbx.Service.State;

public class CallRecord
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Caller { get; set; } = "";
    public string ChannelState { get; set; } = "";
    public DateTimeOffset Start { get; set; }
    public DateTimeOffset? End { get; set; }
    public int? Cause { get; set; }
    public string? CauseTxt { get; set; }
    public List<PbxEvent> Events { get; set; } = new();
}

public record PbxEvent(DateTimeOffset Timestamp, string Type, string? ChannelId, string Summary);

public record EndpointInfo(string Technology, string Resource, string State, DateTimeOffset UpdatedAt);

/// <summary>
/// Stato in-memory del PBX, alimentato dagli eventi ARI.
/// Thread-safe: ARI listener scrive, API/SignalR leggono.
/// </summary>
public class PbxState
{
    private readonly object _gate = new();
    private readonly Dictionary<string, CallRecord> _active = new();
    private readonly List<CallRecord> _history = new();
    private readonly Dictionary<string, EndpointInfo> _endpoints = new();
    private readonly LinkedList<PbxEvent> _events = new();

    private const int MaxGlobalEvents = 500;
    private const int MaxHistory = 200;
    private const int MaxEventsPerCall = 100;

    public volatile bool PbxConnected;

    public void AddEvent(PbxEvent e)
    {
        lock (_gate)
        {
            _events.AddLast(e);
            while (_events.Count > MaxGlobalEvents) _events.RemoveFirst();

            if (e.ChannelId is not null && _active.TryGetValue(e.ChannelId, out var call)
                && call.Events.Count < MaxEventsPerCall)
            {
                call.Events.Add(e);
            }
        }
    }

    public void UpsertChannel(string id, string name, string caller, string channelState, DateTimeOffset ts)
    {
        lock (_gate)
        {
            if (!_active.TryGetValue(id, out var call))
            {
                call = new CallRecord { Id = id, Start = ts };
                _active[id] = call;
            }
            call.Name = name;
            if (!string.IsNullOrEmpty(caller)) call.Caller = caller;
            call.ChannelState = channelState;
        }
    }

    public void DestroyChannel(string id, int cause, string causeTxt, DateTimeOffset ts)
    {
        lock (_gate)
        {
            if (_active.Remove(id, out var call))
            {
                call.End = ts;
                call.Cause = cause;
                call.CauseTxt = causeTxt;
                call.ChannelState = "Destroyed";
                _history.Add(call);
                while (_history.Count > MaxHistory) _history.RemoveAt(0);
            }
        }
    }

    public void SetEndpoint(string technology, string resource, string state)
    {
        lock (_gate)
        {
            _endpoints[$"{technology}/{resource}"] =
                new EndpointInfo(technology, resource, state, DateTimeOffset.UtcNow);
        }
    }

    public void ClearActive()
    {
        lock (_gate) { _active.Clear(); }
    }

    public CallRecord? GetCall(string id)
    {
        lock (_gate)
        {
            if (_active.TryGetValue(id, out var c)) return c;
            return _history.LastOrDefault(h => h.Id == id);
        }
    }

    public List<PbxEvent> EventsBetween(DateTimeOffset from, DateTimeOffset to)
    {
        lock (_gate)
        {
            return _events.Where(e => e.Timestamp >= from && e.Timestamp <= to).ToList();
        }
    }

    public List<EndpointInfo> SnapshotEndpoints()
    {
        lock (_gate) { return _endpoints.Values.OrderBy(e => e.Resource).ToList(); }
    }

    public object Snapshot()
    {
        lock (_gate)
        {
            return new
            {
                connected = PbxConnected,
                endpoints = _endpoints.Values.OrderBy(e => e.Resource).ToList(),
                activeCalls = _active.Values.OrderByDescending(c => c.Start)
                    .Select(ToDto).ToList(),
                history = _history.AsEnumerable().Reverse().Take(50)
                    .Select(ToDto).ToList(),
                events = _events.AsEnumerable().Reverse().Take(80).ToList()
            };
        }
    }

    private static object ToDto(CallRecord c) => new
    {
        c.Id, c.Name, c.Caller, c.ChannelState, c.Start, c.End, c.Cause, c.CauseTxt,
        DurationSec = ((c.End ?? DateTimeOffset.UtcNow) - c.Start).TotalSeconds
    };
}
