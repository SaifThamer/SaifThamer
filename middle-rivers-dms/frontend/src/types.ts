export type Priority = 'Normal' | 'High' | 'Urgent'
export type Conf = 'Normal' | 'Internal' | 'Secret' | 'TopSecret'
export type TxStatus = 'New' | 'AwaitingReferral' | 'Referred' | 'AwaitingReceipt' | 'InProgress' | 'AwaitingInfo' | 'Answered' | 'Returned' | 'Completed' | 'Archived'
export type RecStatus = 'Queued' | 'Sent' | 'Received' | 'InProgress' | 'InfoRequested' | 'Completed' | 'Returned' | 'Rejected' | 'Cancelled'
export type RecAction = 'Receive' | 'Reject' | 'RequestInfo' | 'ProvideInfo' | 'Start' | 'Complete' | 'Return' | 'Cancel' | 'Reissue'
export interface Page<T> { items: T[]; total: number; page: number; size: number }
export interface Me {
  unit: { id: number; name: string; code: string; kind: 'Department' | 'Section'; clearance: Conf }
  permissions: string[]; csrf: string; mustChangePassword: boolean; device: string; ip: string; version: string
  org: { name: string; system: string; logo: string }; callsEnabled: boolean; maxFileMb: number; extensions: string[]
}
export interface Unit { id: number; name: string; code: string; kind: 'Department' | 'Section'; parentId: number | null; parent: string | null; clearance: Conf }
export interface BookRow {
  bookId: number; transactionId: number; txNumber: string; direction: 'Incoming' | 'Outgoing'; number: string; bookDate: string; receivedDate: string | null; party: string; subject: string; owner: string; isOwner: boolean
  status: TxStatus; priority: Priority; confidentiality: Conf; deadline: string | null; updatedAt: string; late: boolean; attachments: number; referred: string[]
  mine: { id: number; status: RecStatus; fromUnit: string; sentAt: string; receivedAt: string | null; deadline: string | null } | null
}
export interface Attachment { id: string; fileName: string; extension: string; contentType: string; size: number; unit: string; createdAt: string; bookId: number | null; referralId: number | null; responseId: number | null; previousVersionId: string | null }
export interface Coord { id?: number; label: string; crs: string; x: number; y: number; lat: number | null; lon: number | null; unit?: string }
export interface Recipient {
  id: number; referralId: number; unitId: number; unit: string; step: number; requirement: string; priority: Priority; deadline: string | null; mandatory: boolean; status: RecStatus; attempt: number
  createdAt: string; sentAt: string | null; deliveredAt: string | null; openedAt: string | null; receivedAt: string | null; startedAt: string | null; finishedAt: string | null
  responses: { id: number; unit: string; kind: 'Answer' | 'Rejection' | 'InfoRequest' | 'InfoReply' | 'Return' | 'Cancellation' | 'Reissue'; body: string; createdAt: string }[]
}
export interface Referral { id: number; fromUnitId: number; fromUnit: string; parentRecipientId: number | null; mode: 'Single' | 'Parallel' | 'Sequential'; note: string | null; createdAt: string }
export interface Tx {
  id: number; number: string; origin: 'Incoming' | 'Outgoing'; ownerUnitId: number; ownerUnit: string; subject: string; category: string | null; keywords: string | null; notes: string | null; priority: Priority; confidentiality: Conf
  status: TxStatus; deadline: string | null; createdAt: string; updatedAt: string; completedAt: string | null; archivedAt: string | null; isDemo: boolean; version: number; late: boolean; blocking: number
  books: { id: number; direction: 'Incoming' | 'Outgoing'; number: string; bookDate: string; receivedDate: string | null; party: string; subject: string; notes: string | null; unit: string; createdAt: string; archivedAt: string | null }[]
  referrals: Referral[]; recipients: Recipient[]; attachments: Attachment[]; coordinates: Coord[]
  history: { id: number; action: string; summary: string; changes: string | null; at: string; unit: string | null; device: string | null; ip: string | null }[]
  can: Record<'edit' | 'refer' | 'close' | 'reopen' | 'archive' | 'attach' | 'outgoing', boolean>
}
export interface Notice { id: number; type: string; title: string; body: string; priority: Priority; fromUnit: string | null; transactionId: number | null; transactionNumber: string | null; recipientId: number | null; createdAt: string; readAt: string | null }
export interface Conversation {
  id: number; kind: 'Direct' | 'Group' | 'Transaction'; title: string | null; transactionId: number | null; transactionNumber: string | null; transactionSubject: string | null; createdByUnitId: number; lastMessageAt: string; unread: number
  members: { unitId: number; name: string; lastDeliveredId: number; lastReadId: number }[]; last: { id: number; unitId: number; unit: string; body: string; createdAt: string } | null
}
export interface Message {
  id: number; conversationId: number; unitId: number; unit: string; body: string; createdAt: string; pinnedAt: string | null; clientKey: string; replyTo: { id: number; unit: string; body: string } | null
  attachments: { id: string; fileName: string; extension: string; contentType: string; size: number }[]; coordinate: Coord | null; pending?: boolean; failed?: string
}
