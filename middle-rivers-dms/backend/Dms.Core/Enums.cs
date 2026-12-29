namespace Dms.Core;

public enum UnitKind { Department, Section }

/// <summary>درجات السرية — القيمة العددية تُستخدم للمقارنة مع مستوى تخويل القسم.</summary>
public enum Confidentiality { Normal = 0, Internal = 1, Secret = 2, TopSecret = 3 }

public enum Priority { Normal = 0, High = 1, Urgent = 2 }

public enum BookDirection { Incoming, Outgoing }

public enum TxStatus
{
    New, AwaitingReferral, Referred, AwaitingReceipt, InProgress, AwaitingInfo, Answered, Returned, Completed, Archived
}

public enum ReferralMode { Single, Parallel, Sequential }

public enum RecipientStatus
{
    /// <summary>خطوة لاحقة في إحالة متسلسلة لم يحن دورها.</summary>
    Queued,
    Sent, Received, InProgress, InfoRequested, Completed, Returned, Rejected, Cancelled
}

public enum RecipientAction { Receive, Reject, RequestInfo, ProvideInfo, Start, Complete, Return, Cancel, Reissue }

public enum ResponseKind { Answer, Rejection, InfoRequest, InfoReply, Return, Cancellation, Reissue }

public enum DeviceStatus { Pending, Allowed, Blocked }

public enum ConversationKind { Direct, Group, Transaction }

public enum CallOutcome { Ringing, Active, Completed, Rejected, Missed, Busy, Cancelled, Failed }

public enum BackupKind { Manual, Scheduled, Safety }

public enum BackupStatus { Running, Succeeded, Failed }
