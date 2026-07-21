using Microsoft.AspNetCore.SignalR;

namespace SentinelPbx.Service.Hubs;

/// <summary>Hub SignalR: il server invia "update" con lo snapshot dello stato PBX.</summary>
public class EventsHub : Hub
{
}
