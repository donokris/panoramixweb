using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Panoramix.Engine.Security;

namespace Panoramix.Engine.Services;

/// <summary>Un punto de la grafica de contestacion.</summary>
public sealed record HistoryPoint(DateTime Utc, double AnswerRate, int Avail, int Signed, int Active, int Joined, int Dropped, int Requested);

/// <summary>Resumen de una campania para la lista (tarjetas).</summary>
public sealed record CampaignSummary(string Id, string Name, bool Enabled, bool CruiseControl, bool AsteriskConnected,
    double AnswerRate, int Avail, int Signed, int ActiveCalls, int Joined, int Dropped, int Requested, double OverdialFactor);

/// <summary>Guarda la ultima hora de cada campania (un punto cada 10 s).</summary>
public sealed class CampaignHistory
{
    private const int MaxPoints = 360;
    private readonly Dictionary<string, Queue<HistoryPoint>> _data = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    public void Add(string id, HistoryPoint p)
    {
        lock (_gate)
        {
            if (!_data.TryGetValue(id, out var q)) _data[id] = q = new Queue<HistoryPoint>();
            q.Enqueue(p);
            while (q.Count > MaxPoints) q.Dequeue();
        }
    }

    public IReadOnlyList<HistoryPoint> Get(string id)
    {
        lock (_gate) return _data.TryGetValue(id, out var q) ? q.ToList() : [];
    }
}

/// <summary>
/// Canal en tiempo real con la web. El navegador se suscribe a una campania y recibe su foto cada 500 ms;
/// la lista de campanias llega cada segundo. Reemplaza el Timer de 450 ms de gui.vb.
/// </summary>
[Authorize]
public sealed class CampaignHub(CampaignRegistry registry, UserStore users) : Hub
{
    public static string Group(string id) => "campaign:" + id.ToLowerInvariant();

    public async Task Watch(string campaignId)
    {
        var user = users.Find(Context.User?.Identity?.Name ?? "");
        if (registry.Get(campaignId) is null || user is null || !user.CanSee(campaignId))
            throw new HubException("Campania no encontrada.");
        await Groups.AddToGroupAsync(Context.ConnectionId, Group(campaignId));
    }

    /// <summary>Vuelve a suscribirse a la lista (despues de crear una campania nueva).</summary>
    public async Task SubscribeList()
    {
        var user = users.Find(Context.User?.Identity?.Name ?? "");
        if (user is null || !user.Active) return;
        foreach (var e in registry.All.Where(e => user.CanSee(e.Id)))
            await Groups.AddToGroupAsync(Context.ConnectionId, ListGroup(e.Id));
    }

    public Task Unwatch(string campaignId) => Groups.RemoveFromGroupAsync(Context.ConnectionId, Group(campaignId));

    public static string ListGroup(string id) => "list:" + id.ToLowerInvariant();

    /// <summary>Al conectarse, recibe el resumen solo de las campanias que su usuario puede ver.</summary>
    public override async Task OnConnectedAsync()
    {
        var user = users.Find(Context.User?.Identity?.Name ?? "");
        if (user is null || !user.Active) { Context.Abort(); return; }
        foreach (var e in registry.All.Where(e => user.CanSee(e.Id)))
            await Groups.AddToGroupAsync(Context.ConnectionId, ListGroup(e.Id));
        await base.OnConnectedAsync();
    }
}

/// <summary>Empuja las fotos a los navegadores conectados y alimenta el historico.</summary>
public sealed class LiveBroadcaster(CampaignRegistry registry, CampaignHistory history, IHubContext<CampaignHub> hub,
    ILogger<LiveBroadcaster> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var tick = 0;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                tick++;
                try
                {
                    foreach (var engine in registry.All)
                    {
                        var s = engine.Snapshot();
                        await hub.Clients.Group(CampaignHub.Group(s.Id)).SendAsync("snapshot", s, ct);
                        var avail = s.Agents.Count(a => a.Status == Core.Domain.AgentStatus.Avail);
                        var summary = new CampaignSummary(s.Id, s.Name, s.Enabled, s.CruiseControl, s.AsteriskConnected,
                            s.AnswerRate, avail, s.Agents.Count, s.Calls.Count, s.Counters.Joined, s.Counters.Dropped,
                            s.Counters.Requested, s.OverdialFactor);
                        if (tick % 2 == 0) await hub.Clients.Group(CampaignHub.ListGroup(s.Id)).SendAsync("summary", summary, ct);
                        if (tick % 20 == 0)
                            history.Add(s.Id, new HistoryPoint(DateTime.UtcNow, s.AnswerRate, avail, s.Agents.Count,
                                s.Calls.Count, s.Counters.Joined, s.Counters.Dropped, s.Counters.Requested));
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning(ex, "Error enviando actualizaciones en vivo");
                }
            }
        }
        catch (OperationCanceledException) { }
    }
}

public static class ClaimsExtensions
{
    public static string UserName(this ClaimsPrincipal p) => p.Identity?.Name ?? "?";
}
