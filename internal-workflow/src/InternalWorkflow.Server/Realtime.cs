using System.Collections.Concurrent;
using System.Security.Claims;
using InternalWorkflow.Application;
using InternalWorkflow.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace InternalWorkflow.Server;

/// <summary>One-way: the server pushes, clients act through the REST API. That keeps a single place where permissions are checked.</summary>
[Authorize]
public sealed class EventsHub(ConnectionRegistry registry) : Hub
{
    public override Task OnConnectedAsync()
    {
        registry.Add(Context, Guid.Parse(Context.User!.FindFirstValue(ClaimTypes.NameIdentifier)!), Guid.Parse(Context.User!.FindFirstValue("sid")!));
        return base.OnConnectedAsync();
    }
    public override Task OnDisconnectedAsync(Exception? exception) { registry.Remove(Context.ConnectionId); return base.OnDisconnectedAsync(exception); }
}

public sealed class ConnectionRegistry
{
    readonly ConcurrentDictionary<string, (HubCallerContext Context, Guid User, Guid Session)> _all = new();
    public void Add(HubCallerContext c, Guid user, Guid session) => _all[c.ConnectionId] = (c, user, session);
    public void Remove(string id) => _all.TryRemove(id, out _);
    public IReadOnlyList<string> OfUsers(IReadOnlyCollection<Guid> users) { var set = users.ToHashSet(); return _all.Where(x => set.Contains(x.Value.User)).Select(x => x.Key).ToList(); }
    public IReadOnlyList<HubCallerContext> OfSessions(IReadOnlyCollection<Guid> sessions) { var set = sessions.ToHashSet(); return _all.Values.Where(x => set.Contains(x.Session)).Select(x => x.Context).ToList(); }
    public IReadOnlySet<Guid> Users => _all.Values.Select(x => x.User).ToHashSet();
    public int Sessions => _all.Values.Select(x => x.Session).Distinct().Count();
}

public sealed class SignalRRealtime(IHubContext<EventsHub> hub, ConnectionRegistry registry, ILogger<SignalRRealtime> log) : IRealtime
{
    public IReadOnlySet<Guid> OnlineUsers => registry.Users;
    public int ConnectedDevices => registry.Sessions;

    public async Task SendAsync(IReadOnlyCollection<Guid> userIds, string eventName, object payload)
    {
        // The change is already committed; a failed push must not turn into a failed request.
        try { if (registry.OfUsers(userIds) is { Count: > 0 } ids) await hub.Clients.Clients(ids).SendAsync(eventName, payload); }
        catch (Exception e) { log.LogWarning(e, "Push {Event} failed", eventName); }
    }

    public async Task EndSessionsAsync(IReadOnlyCollection<Guid> sessionIds)
    {
        foreach (var c in registry.OfSessions(sessionIds))
        {
            try { await hub.Clients.Client(c.ConnectionId).SendAsync(HubEvents.SessionEnded); } catch (Exception e) { log.LogDebug(e, "Could not announce the end of a session"); }
            c.Abort();
        }
    }
}
