namespace InternalWorkflow.Shared;

public enum TransactionStatus { Draft, New, Sent, Received, InProgress, WaitingDepartment, NeedsCompletion, Completed, Closed, Cancelled }
public enum Priority { Low, Normal, High, Urgent }

/// <summary>Waiting = a later sequential step that has not been released to its department yet.</summary>
public enum WorkTaskStatus { Waiting, Sent, Received, InProgress, Submitted, Returned, Accepted, Rejected, Cancelled }
public enum ConversationType { Direct, Departments, Group, Transaction }
public enum NotificationType
{
    TransactionArrived, TaskReceived, TaskAssigned, FileAdded, FileUpdated, NoteAdded, TaskReturned,
    TaskSubmitted, TaskAccepted, TaskRejected, TaskCancelled, DueSoon, Overdue, MessageReceived, TransactionClosed, BackupFailed
}
