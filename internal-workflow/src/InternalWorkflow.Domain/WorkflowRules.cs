using InternalWorkflow.Shared;

namespace InternalWorkflow.Domain;

/// <summary>Pure workflow logic: which moves are legal, which step runs next, and what the transaction's status is.</summary>
public static class WorkflowRules
{
    static readonly Dictionary<WorkTaskStatus, WorkTaskStatus[]> Moves = new()
    {
        [WorkTaskStatus.Waiting] = [WorkTaskStatus.Sent, WorkTaskStatus.Cancelled],
        [WorkTaskStatus.Sent] = [WorkTaskStatus.Received, WorkTaskStatus.Rejected, WorkTaskStatus.Cancelled],
        [WorkTaskStatus.Received] = [WorkTaskStatus.InProgress, WorkTaskStatus.Rejected, WorkTaskStatus.Cancelled],
        [WorkTaskStatus.InProgress] = [WorkTaskStatus.Submitted, WorkTaskStatus.Rejected, WorkTaskStatus.Cancelled],
        [WorkTaskStatus.Submitted] = [WorkTaskStatus.Accepted, WorkTaskStatus.Returned],
        [WorkTaskStatus.Returned] = [WorkTaskStatus.InProgress, WorkTaskStatus.Rejected, WorkTaskStatus.Cancelled],
        [WorkTaskStatus.Rejected] = [WorkTaskStatus.Sent, WorkTaskStatus.Cancelled],
        [WorkTaskStatus.Accepted] = [],
        [WorkTaskStatus.Cancelled] = []
    };

    public static bool CanMove(WorkTaskStatus from, WorkTaskStatus to) => Moves[from].Contains(to);

    /// <summary>A rejected task is not finished: it holds the run until the sender resends or cancels it.</summary>
    public static bool IsFinished(WorkTaskStatus s) => s is WorkTaskStatus.Accepted or WorkTaskStatus.Cancelled;

    /// <summary>Work the receiving department still has to do; the basis of "overdue" and "due soon".</summary>
    public static readonly WorkTaskStatus[] Pending = [WorkTaskStatus.Sent, WorkTaskStatus.Received, WorkTaskStatus.InProgress, WorkTaskStatus.Returned];

    /// <summary>The waiting tasks of one run to release now: the lowest unfinished step, if it has not been released.</summary>
    public static IReadOnlyList<WorkTask> NextToRelease(IEnumerable<WorkTask> run)
    {
        var step = run.Where(t => !IsFinished(t.Status)).GroupBy(t => t.StepOrder).MinBy(g => g.Key);
        return step?.Where(t => t.Status == WorkTaskStatus.Waiting).ToList() ?? [];
    }

    public static TransactionStatus DeriveStatus(IEnumerable<WorkTask> tasks)
    {
        var s = tasks.Select(t => t.Status).Where(x => x != WorkTaskStatus.Cancelled).ToHashSet();
        if (s.Count == 0) return TransactionStatus.New;
        if (s.Contains(WorkTaskStatus.Returned) || s.Contains(WorkTaskStatus.Rejected)) return TransactionStatus.NeedsCompletion;
        if (s.SetEquals([WorkTaskStatus.Accepted])) return TransactionStatus.Completed;
        if (s.Contains(WorkTaskStatus.InProgress)) return TransactionStatus.InProgress;
        if (s.Contains(WorkTaskStatus.Received)) return TransactionStatus.Received;
        return s.Contains(WorkTaskStatus.Accepted) || s.Contains(WorkTaskStatus.Submitted)
            ? TransactionStatus.WaitingDepartment
            : TransactionStatus.Sent;
    }
}
