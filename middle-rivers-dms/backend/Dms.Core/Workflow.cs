namespace Dms.Core;

/// <summary>قواعد سير العمل الخالصة، بلا أي اعتماد على قاعدة البيانات أو الواجهة.</summary>
public static class Workflow
{
    public readonly record struct Transition(RecipientStatus[] From, RecipientStatus To, bool ByRecipient, bool TextRequired);

    static readonly Dictionary<RecipientAction, Transition> Map = new()
    {
        [RecipientAction.Receive] = new([RecipientStatus.Sent], RecipientStatus.Received, true, false),
        [RecipientAction.Reject] = new([RecipientStatus.Sent], RecipientStatus.Rejected, true, true),
        [RecipientAction.RequestInfo] = new([RecipientStatus.Sent, RecipientStatus.Received, RecipientStatus.InProgress], RecipientStatus.InfoRequested, true, true),
        // الحالة بعد تزويد المعلومات تُحسب في NextStatus لأنها تعتمد على ما سبق الطلب
        [RecipientAction.ProvideInfo] = new([RecipientStatus.InfoRequested], RecipientStatus.InProgress, false, true),
        [RecipientAction.Start] = new([RecipientStatus.Received], RecipientStatus.InProgress, true, false),
        [RecipientAction.Complete] = new([RecipientStatus.Received, RecipientStatus.InProgress], RecipientStatus.Completed, true, true),
        [RecipientAction.Return] = new([RecipientStatus.Received, RecipientStatus.InProgress, RecipientStatus.InfoRequested], RecipientStatus.Returned, true, true),
        [RecipientAction.Cancel] = new([RecipientStatus.Queued, RecipientStatus.Sent, RecipientStatus.Received, RecipientStatus.InProgress,
            RecipientStatus.InfoRequested, RecipientStatus.Returned, RecipientStatus.Rejected], RecipientStatus.Cancelled, false, true),
        [RecipientAction.Reissue] = new([RecipientStatus.Returned, RecipientStatus.Rejected, RecipientStatus.Completed], RecipientStatus.Sent, false, true),
    };

    public static Transition Rule(RecipientAction a) => Map[a];

    public static bool CanApply(RecipientAction a, RecipientStatus s) => Map[a].From.Contains(s);

    public static RecipientStatus NextStatus(RecipientAction a, ReferralRecipient r) =>
        a != RecipientAction.ProvideInfo ? Map[a].To
        : r.StartedAt != null ? RecipientStatus.InProgress
        : r.ReceivedAt != null ? RecipientStatus.Received
        : RecipientStatus.Sent;

    /// <summary>الإحالة منتهية ولا تمنع إغلاق المعاملة.</summary>
    public static bool IsResolved(RecipientStatus s) => s is RecipientStatus.Completed or RecipientStatus.Cancelled;

    /// <summary>المهمة لدى الجهة المستلمة وما زالت مفتوحة (تُحسب للتأخير).</summary>
    public static bool IsOpen(RecipientStatus s) =>
        s is RecipientStatus.Sent or RecipientStatus.Received or RecipientStatus.InProgress or RecipientStatus.InfoRequested;

    public static bool BlocksClosing(ReferralRecipient r) => r.Mandatory && !IsResolved(r.Status);

    public static bool IsClosed(TxStatus s) => s is TxStatus.Completed or TxStatus.Archived;

    /// <summary>يشتق حالة المعاملة من مجموع حالات الإحالات. الأكثر حاجة إلى تدخل يغلب.</summary>
    public static TxStatus Derive(TxStatus current, IReadOnlyCollection<RecipientStatus> recipients)
    {
        if (IsClosed(current)) return current;
        var live = recipients.Where(s => s != RecipientStatus.Cancelled).ToList();
        if (live.Count == 0) return recipients.Count > 0 ? TxStatus.AwaitingReferral : current;
        if (live.Contains(RecipientStatus.InfoRequested)) return TxStatus.AwaitingInfo;
        if (live.Any(s => s is RecipientStatus.Returned or RecipientStatus.Rejected)) return TxStatus.Returned;
        if (live.Contains(RecipientStatus.InProgress)) return TxStatus.InProgress;
        if (live.Contains(RecipientStatus.Sent)) return TxStatus.AwaitingReceipt;
        if (live.Any(s => s is RecipientStatus.Received or RecipientStatus.Queued)) return TxStatus.Referred;
        return TxStatus.Answered;
    }

    /// <summary>الخطوة التالية التي يجب إرسالها في إحالة متسلسلة، أو null إن وُجدت خطوة غير محسومة قبلها.</summary>
    public static ReferralRecipient? NextInSequence(IEnumerable<ReferralRecipient> recipients)
    {
        foreach (var r in recipients.OrderBy(r => r.Step))
        {
            if (r.Status == RecipientStatus.Queued) return r;
            if (!IsResolved(r.Status)) return null;
        }
        return null;
    }
}
