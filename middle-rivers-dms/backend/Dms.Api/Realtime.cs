using System.Collections.Concurrent;
using Dms.Core;
using Dms.Services;
using Microsoft.AspNetCore.SignalR;

namespace Dms.Api;

public class Realtime(IHubContext<DmsHub> hub, CallRegistry calls) : IRealtime
{
    public record Conn(RequestContext Ctx, HubCallerContext Hub);
    public readonly ConcurrentDictionary<string, Conn> Connections = new();

    public static string UnitGroup(int id) => "unit:" + id;
    public const string Admins = "admins";

    public Task ToUnit(int unitId, string evt, object payload) => hub.Clients.Group(UnitGroup(unitId)).SendAsync(evt, payload);
    public Task ToAdmins(string evt, object payload) => hub.Clients.Group(Admins).SendAsync(evt, payload);
    public Task ToAll(string evt, object payload) => hub.Clients.All.SendAsync(evt, payload);
    public int[] OnlineUnits() => [.. Connections.Values.Select(c => c.Ctx.UnitId).Distinct()];
    public int ConnectionCount => Connections.Count;
    public bool IsSessionOnline(Guid sessionId) => Connections.Values.Any(c => c.Ctx.SessionId == sessionId);
    public Task Presence() => ToAll("presence", new { online = OnlineUnits(), busy = calls.BusyUnits() });

    public async Task RevokeSessions(IEnumerable<Guid> sessionIds, string reason)
    {
        var ids = sessionIds.ToHashSet();
        foreach (var (id, c) in Connections.Where(c => ids.Contains(c.Value.Ctx.SessionId)).ToList())
        {
            try { await hub.Clients.Client(id).SendAsync("sessionEnded", new { reason }); } catch (Exception) { /* الاتصال مقطوع أصلاً */ }
            _ = Task.Delay(500).ContinueWith(_ => c.Hub.Abort(), TaskScheduler.Default);
        }
    }
}

/// <summary>قناة الوقت الفعلي: الحضور وإشارات المكالمات. أما البيانات فتمر كلها عبر واجهات HTTP المؤمنة.</summary>
public class DmsHub(Realtime rt, CallRegistry calls, SettingsStore settings, IServiceScopeFactory scopes) : Hub
{
    RequestContext Ctx => rt.Connections.TryGetValue(Context.ConnectionId, out var c) ? c.Ctx : throw new HubException("انتهت الجلسة");

    public override async Task OnConnectedAsync()
    {
        if (Context.GetHttpContext()?.Items["ctx"] is not RequestContext { MustChangePassword: false } ctx) { Context.Abort(); return; }
        rt.Connections[Context.ConnectionId] = new(ctx, Context);
        await Groups.AddToGroupAsync(Context.ConnectionId, Realtime.UnitGroup(ctx.UnitId));
        if (ctx.Has(Perm.Monitor) || ctx.Has(Perm.Devices)) await Groups.AddToGroupAsync(Context.ConnectionId, Realtime.Admins);
        await rt.Presence();
        await rt.ToAdmins("devices", new { });
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        foreach (var c in calls.OfConnection(Context.ConnectionId)) await Finish(c, c.CalleeConnection == null ? CallOutcome.Cancelled : CallOutcome.Completed, "disconnected");
        rt.Connections.TryRemove(Context.ConnectionId, out _);
        await rt.Presence();
        await rt.ToAdmins("devices", new { });
        await base.OnDisconnectedAsync(exception);
    }

    // ───── المكالمات ─────

    public async Task<object> StartCall(int unitId)
    {
        var ctx = Ctx;
        object Fail(string m) => new { ok = false, message = m };
        if (!ctx.Has(Perm.Call) || !settings.Bool("calls.enabled")) return Fail("المكالمات غير متاحة لهذا الحساب");
        if (unitId == ctx.UnitId) return Fail("لا يمكن الاتصال بالقسم نفسه");
        var call = new ActiveCall { Id = Guid.NewGuid(), CallerUnit = ctx.UnitId, CallerName = ctx.UnitName, CalleeUnit = unitId, CallerConnection = Context.ConnectionId };
        var record = new Call { Id = call.Id, CallerUnitId = ctx.UnitId, CalleeUnitId = unitId, CallerDeviceId = ctx.DeviceId, StartedAt = DateTime.UtcNow, Outcome = CallOutcome.Ringing };
        if (!rt.Connections.Values.Any(c => c.Ctx.UnitId == unitId && c.Ctx.Has(Perm.Call)))
        {
            using var s = scopes.CreateScope();
            var db = s.ServiceProvider.GetRequiredService<Data.DmsDb>();
            if (await db.Units.FindAsync(unitId) is not { IsActive: true }) return Fail("الجهة غير موجودة");
            (record.Outcome, record.EndedAt) = (CallOutcome.Missed, DateTime.UtcNow);
            await calls.Save(d => { d.Calls.Add(record); return d.SaveChangesAsync(); });
            await calls.NotifyMissed(call);
            return Fail("القسم غير متصل حالياً. وصله إشعار بمكالمة فائتة.");
        }
        if (!calls.TryAdd(call))
        {
            (record.Outcome, record.EndedAt) = (CallOutcome.Busy, DateTime.UtcNow);
            await calls.Save(d => { d.Calls.Add(record); return d.SaveChangesAsync(); });
            return Fail("القسم مشغول بمكالمة أخرى");
        }
        await calls.Save(d => { d.Calls.Add(record); return d.SaveChangesAsync(); });
        await Clients.Group(Realtime.UnitGroup(unitId)).SendAsync("callIncoming", new { call.Id, unitId = ctx.UnitId, unit = ctx.UnitName });
        await rt.Presence();
        _ = Expire(call);
        return new { ok = true, id = call.Id };
    }

    /// <summary>يعمل خارج عمر الـ Hub، لذلك يعتمد على الخدمات المفردة فقط.</summary>
    async Task Expire(ActiveCall call)
    {
        var (r, c) = (rt, calls);
        try { await Task.Delay(CallRegistry.RingTime, call.Timeout.Token); } catch (OperationCanceledException) { return; }
        if (c.Remove(call.Id) == null) return;
        await c.Finish(call.Id, CallOutcome.Missed);
        await r.ToUnit(call.CalleeUnit, "callEnded", new { call.Id, reason = "missed" });
        await r.ToUnit(call.CallerUnit, "callEnded", new { call.Id, reason = "noAnswer" });
        await c.NotifyMissed(call);
        await r.Presence();
    }

    public async Task<bool> AnswerCall(Guid id)
    {
        var ctx = Ctx;
        if (!ctx.Has(Perm.Call) || calls.Answer(id, ctx.UnitId, Context.ConnectionId) is not { } call) return false;
        await calls.Save(d => Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ExecuteUpdateAsync(d.Calls.Where(c => c.Id == id),
            u => u.SetProperty(c => c.AnsweredAt, DateTime.UtcNow).SetProperty(c => c.CalleeDeviceId, ctx.DeviceId).SetProperty(c => c.Outcome, CallOutcome.Active)));
        await Clients.GroupExcept(Realtime.UnitGroup(ctx.UnitId), Context.ConnectionId).SendAsync("callEnded", new { id, reason = "answeredElsewhere" });
        await Clients.Client(call.CallerConnection).SendAsync("callAnswered", new { id });
        return true;
    }

    /// <summary>ينقل عروض SDP ومرشحات ICE بين طرفي المكالمة فقط.</summary>
    public async Task Signal(Guid id, string payload)
    {
        if (payload.Length > 60_000 || calls.Get(id) is not { CalleeConnection: not null } c) return;
        var peer = Context.ConnectionId == c.CallerConnection ? c.CalleeConnection : Context.ConnectionId == c.CalleeConnection ? c.CallerConnection : null;
        if (peer != null) await Clients.Client(peer).SendAsync("callSignal", new { id, payload });
    }

    public async Task EndCall(Guid id)
    {
        var unit = Ctx.UnitId;
        if (calls.Get(id) is not { } c || (c.CallerUnit != unit && c.CalleeUnit != unit)) return;
        // بعد الرد، لا ينهي المكالمة إلا الجهازان المشاركان فيها
        if (c.CalleeConnection != null && Context.ConnectionId != c.CallerConnection && Context.ConnectionId != c.CalleeConnection) return;
        if (c.CalleeConnection == null && c.CallerUnit == unit && Context.ConnectionId != c.CallerConnection) return;
        var (outcome, reason) = c.CalleeConnection != null ? (CallOutcome.Completed, "ended") : unit == c.CallerUnit ? (CallOutcome.Cancelled, "cancelled") : (CallOutcome.Rejected, "rejected");
        await Finish(c, outcome, reason);
    }

    async Task Finish(ActiveCall c, CallOutcome outcome, string reason)
    {
        if (calls.Remove(c.Id) == null) return;
        await calls.Finish(c.Id, outcome);
        await rt.ToUnit(c.CallerUnit, "callEnded", new { c.Id, reason });
        await rt.ToUnit(c.CalleeUnit, "callEnded", new { c.Id, reason });
        if (outcome == CallOutcome.Cancelled) await calls.NotifyMissed(c);
        await rt.Presence();
    }
}
