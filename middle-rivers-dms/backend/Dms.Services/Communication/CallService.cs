using Dms.Core;
using Dms.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dms.Services;

public class ActiveCall
{
    public required Guid Id { get; init; }
    public required int CallerUnit { get; init; }
    public required string CallerName { get; init; }
    public required int CalleeUnit { get; init; }
    public required string CallerConnection { get; init; }
    public string? CalleeConnection { get; set; }
    public CancellationTokenSource Timeout { get; } = new();
}

/// <summary>
/// المكالمات الجارية. الصوت ينتقل مباشرة بين الجهازين عبر WebRTC داخل الشبكة، والخادم ينسق الاتصال فقط ولا يمر به الصوت.
/// </summary>
public class CallRegistry(IServiceScopeFactory scopes)
{
    readonly Dictionary<Guid, ActiveCall> _calls = [];
    readonly Lock _lock = new();
    public static readonly TimeSpan RingTime = TimeSpan.FromSeconds(45);

    public int[] BusyUnits() { lock (_lock) return [.. _calls.Values.SelectMany(c => new[] { c.CallerUnit, c.CalleeUnit }).Distinct()]; }

    public bool TryAdd(ActiveCall c)
    {
        lock (_lock)
        {
            if (_calls.Values.Any(x => x.CallerUnit == c.CallerUnit || x.CalleeUnit == c.CallerUnit || x.CallerUnit == c.CalleeUnit || x.CalleeUnit == c.CalleeUnit)) return false;
            _calls[c.Id] = c;
            return true;
        }
    }

    public ActiveCall? Answer(Guid id, int unit, string connection)
    {
        lock (_lock)
        {
            if (!_calls.TryGetValue(id, out var c) || c.CalleeUnit != unit || c.CalleeConnection != null) return null;
            c.CalleeConnection = connection;
            c.Timeout.Cancel();
            return c;
        }
    }

    public ActiveCall? Get(Guid id) { lock (_lock) return _calls.GetValueOrDefault(id); }

    public ActiveCall? Remove(Guid id)
    {
        lock (_lock)
        {
            if (!_calls.Remove(id, out var c)) return null;
            c.Timeout.Cancel();
            return c;
        }
    }

    public ActiveCall[] OfConnection(string conn) { lock (_lock) return [.. _calls.Values.Where(c => c.CallerConnection == conn || c.CalleeConnection == conn)]; }

    public async Task Save(Func<DmsDb, Task> action)
    {
        await using var s = scopes.CreateAsyncScope();
        await action(s.ServiceProvider.GetRequiredService<DmsDb>());
    }

    public Task Finish(Guid id, CallOutcome outcome) => Save(db => db.Calls.Where(c => c.Id == id && c.EndedAt == null)
        .ExecuteUpdateAsync(u => u.SetProperty(c => c.EndedAt, DateTime.UtcNow).SetProperty(c => c.Outcome, outcome)));

    public async Task NotifyMissed(ActiveCall call)
    {
        await using var s = scopes.CreateAsyncScope();
        var notifier = s.ServiceProvider.GetRequiredService<Notifier>();
        await s.ServiceProvider.GetRequiredService<Work>().Run(() =>
        {
            notifier.ToUnit(call.CalleeUnit, "MissedCall", "مكالمة فائتة", $"اتصلت بكم {call.CallerName}", Priority.Normal, call.CallerUnit);
            return Task.CompletedTask;
        });
    }
}

public class CallLogService(DmsDb db, RequestContext ctx)
{
    public async Task<object> List(int page)
    {
        ctx.Require(Perm.Call);
        return await db.Calls.AsNoTracking().Where(c => c.CallerUnitId == ctx.UnitId || c.CalleeUnitId == ctx.UnitId).OrderByDescending(c => c.StartedAt).Select(c => new
        {
            c.Id, Outgoing = c.CallerUnitId == ctx.UnitId, PeerId = c.CallerUnitId == ctx.UnitId ? c.CalleeUnitId : c.CallerUnitId, Peer = c.CallerUnitId == ctx.UnitId ? c.CalleeUnit.Name : c.CallerUnit.Name,
            c.Outcome, c.StartedAt, c.AnsweredAt, c.EndedAt
        }).ToPage(page, 30);
    }
}
