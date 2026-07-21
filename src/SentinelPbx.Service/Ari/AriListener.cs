using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using SentinelPbx.Service.Hubs;
using SentinelPbx.Service.State;

namespace SentinelPbx.Service.Ari;

/// <summary>
/// Si collega al WebSocket ARI di Asterisk e mantiene aggiornato lo stato.
/// Fault-tolerant by design: se il PBX cade, il servizio non muore —
/// segnala "unreachable", ritenta con backoff e riaggancia da solo.
/// </summary>
public class AriListener : BackgroundService
{
    private readonly PbxState _state;
    private readonly IHubContext<EventsHub> _hub;
    private readonly IHttpClientFactory _httpFactory;
    private readonly ILogger<AriListener> _log;
    private readonly string _baseUrl, _user, _password, _app;

    private static readonly int[] BackoffSeconds = { 1, 2, 5, 10, 15 };

    public AriListener(PbxState state, IHubContext<EventsHub> hub,
        IHttpClientFactory httpFactory, IConfiguration cfg, ILogger<AriListener> log)
    {
        _state = state; _hub = hub; _httpFactory = httpFactory; _log = log;
        _baseUrl = cfg["Ari:BaseUrl"] ?? "http://localhost:8088";
        _user = cfg["Ari:User"] ?? "sentinel";
        _password = cfg["Ari:Password"] ?? "sentinel-demo";
        _app = cfg["Ari:App"] ?? "sentinel";
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var attempt = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await RunSessionAsync(ct);
                attempt = 0; // sessione chiusa in modo pulito: riparte subito
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.LogWarning("Connessione ARI persa: {Message}", ex.Message);
            }

            // PBX irraggiungibile: lo stato lo dice, la dashboard lo mostra, si ritenta.
            _state.PbxConnected = false;
            _state.ClearActive();
            _state.AddEvent(new PbxEvent(DateTimeOffset.UtcNow, "PbxUnreachable", null,
                "Connessione al PBX persa — riconnessione in corso"));
            await BroadcastAsync(ct);

            var delay = BackoffSeconds[Math.Min(attempt, BackoffSeconds.Length - 1)];
            attempt++;
            _log.LogInformation("Riconnessione ARI tra {Delay}s (tentativo {Attempt})", delay, attempt);
            try { await Task.Delay(TimeSpan.FromSeconds(delay), ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task RunSessionAsync(CancellationToken ct)
    {
        var wsBase = _baseUrl.Replace("http://", "ws://").Replace("https://", "wss://");
        var uri = new Uri(
            $"{wsBase}/ari/events?app={_app}&subscribeAll=true&api_key={Uri.EscapeDataString($"{_user}:{_password}")}");

        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(uri, ct);
        _log.LogInformation("Connesso al WebSocket ARI");

        _state.PbxConnected = true;
        _state.AddEvent(new PbxEvent(DateTimeOffset.UtcNow, "PbxConnected", null, "Connesso al PBX"));
        await SeedEndpointsAsync(ct);
        await BroadcastAsync(ct);

        var buffer = new byte[64 * 1024];
        var message = new StringBuilder();

        while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            message.Clear();
            WebSocketReceiveResult result;
            do
            {
                result = await ws.ReceiveAsync(buffer, ct);
                if (result.MessageType == WebSocketMessageType.Close)
                    throw new IOException("WebSocket ARI chiuso dal server");
                message.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
            } while (!result.EndOfMessage);

            var raw = message.ToString();
            HandleEvent(raw);
            await BroadcastAsync(ct);
        }
    }

    private async Task SeedEndpointsAsync(CancellationToken ct)
    {
        var http = _httpFactory.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_user}:{_password}")));
        var json = await http.GetStringAsync($"{_baseUrl}/ari/endpoints", ct);
        using var doc = JsonDocument.Parse(json);
        foreach (var ep in doc.RootElement.EnumerateArray())
        {
            _state.SetEndpoint(
                ep.GetProperty("technology").GetString() ?? "?",
                ep.GetProperty("resource").GetString() ?? "?",
                ep.GetProperty("state").GetString() ?? "unknown");
        }
    }

    private void HandleEvent(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var type = root.TryGetProperty("type", out var t) ? t.GetString() ?? "?" : "?";
        var ts = root.TryGetProperty("timestamp", out var tsEl)
                 && DateTimeOffset.TryParse(tsEl.GetString(), out var parsed)
            ? parsed : DateTimeOffset.UtcNow;

        string? channelId = null;
        string summary = type;

        if (root.TryGetProperty("channel", out var ch))
        {
            channelId = ch.GetProperty("id").GetString();
            var name = ch.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            var chState = ch.TryGetProperty("state", out var st) ? st.GetString() ?? "" : "";
            var caller = ch.TryGetProperty("caller", out var c)
                         && c.TryGetProperty("number", out var num) ? num.GetString() ?? "" : "";
            summary = $"{type} {name} [{chState}]";

            switch (type)
            {
                case "ChannelDestroyed":
                    var cause = root.TryGetProperty("cause", out var cs) ? cs.GetInt32() : 0;
                    var causeTxt = root.TryGetProperty("cause_txt", out var ctx)
                        ? ctx.GetString() ?? "" : "";
                    summary = $"ChannelDestroyed {name} — causa {cause} ({causeTxt})";
                    _state.AddEvent(new PbxEvent(ts, type, channelId, summary));
                    _state.DestroyChannel(channelId!, cause, causeTxt, ts);
                    return;
                default:
                    _state.UpsertChannel(channelId!, name, caller, chState, ts);
                    break;
            }
        }
        else if (type == "EndpointStateChange" && root.TryGetProperty("endpoint", out var ep))
        {
            var tech = ep.GetProperty("technology").GetString() ?? "?";
            var res = ep.GetProperty("resource").GetString() ?? "?";
            var epState = ep.GetProperty("state").GetString() ?? "unknown";
            _state.SetEndpoint(tech, res, epState);
            summary = $"Endpoint {tech}/{res} → {epState}";
        }

        _state.AddEvent(new PbxEvent(ts, type, channelId, summary));
    }

    private Task BroadcastAsync(CancellationToken ct) =>
        _hub.Clients.All.SendAsync("update", _state.Snapshot(), ct);
}
