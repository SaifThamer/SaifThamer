# قاعدة البيانات

PostgreSQL، ‏33 جدولاً (منها جدول ترحيلات EF Core). التعريف الكامل بالفهارس والقيود والمشغّلات في [schema.sql](schema.sql)، وتُنشأ وتُحدَّث تلقائياً من ترحيلات `InternalWorkflow.Infrastructure`.

```mermaid
erDiagram
  Departments ||--o{ Sections : ""
  Departments ||--o{ Rooms : ""
  Departments ||--o{ Users : ""
  Sections |o--o{ Users : ""
  Users ||--o{ UserRoles : ""
  Users ||--o| UserPhotos : ""
  Roles ||--o{ UserRoles : ""
  Roles ||--o{ RolePermissions : ""
  Permissions ||--o{ RolePermissions : ""
  Permissions ||--o{ PermissionOverrides : ""
  Departments |o--o{ PermissionOverrides : ""
  Users |o--o{ PermissionOverrides : ""
  Users ||--o{ Sessions : ""
  Departments ||--o{ Transactions : "القسم المنشئ"
  Transactions ||--o{ TransactionParticipants : ""
  Transactions ||--o{ TransactionNotes : ""
  Transactions ||--o{ Tasks : ""
  Transactions ||--o{ TransactionFolders : ""
  Transactions ||--o{ TransactionFiles : ""
  Departments ||--o{ Tasks : "من / إلى"
  Tasks ||--o{ TaskAssignments : ""
  WorkflowTemplates ||--o{ WorkflowSteps : ""
  TransactionFolders |o--o{ TransactionFiles : ""
  TransactionFiles ||--o{ FileVersions : ""
  TransactionFiles ||--o{ FileGrants : ""
  TransactionFiles ||--o| FileLocks : ""
  Conversations ||--o{ ConversationMembers : ""
  Conversations ||--o{ Messages : ""
  Transactions |o--o{ Conversations : ""
  Messages ||--o{ Attachments : ""
  Users ||--o{ Notifications : ""
```

| المجموعة | الجداول |
|---|---|
| الهيكل | `Departments`، `Sections`، `Rooms` |
| المستخدمون والصلاحيات | `Users`، `Roles`، `UserRoles`، `UserPhotos`، `Permissions`، `RolePermissions`، `PermissionOverrides`، `Sessions` |
| المعاملات | `Transactions`، `TransactionParticipants`، `TransactionNotes`، `NumberSequences` |
| مسار العمل | `Tasks`، `TaskAssignments`، `WorkflowTemplates`، `WorkflowSteps` |
| الملفات | `TransactionFolders`، `TransactionFiles`، `FileVersions`، `FileGrants`، `FileLocks` |
| التواصل | `Conversations`، `ConversationMembers`، `Messages`، `Attachments`، `Notifications` |
| التشغيل | `AuditLogs`، `SystemSettings`، `BackupLogs` |

ملاحظات تصميم:

- المعرّفات ينشئها العميل (UUID)، فإعادة إرسال طلب بعد انقطاع لا تنشئ معاملة أو رسالة مكررة.
- أرقام المعاملات تُحجز من `NumberSequences` داخل العملية نفسها، فلا يتكرر رقم.
- `SearchText` نص موحّد (الهمزات والتاء المربوطة والتشكيل) بفهرس trigram للبحث العربي السريع.
- الأوقات محفوظة بتوقيت UTC وتُعرض بتوقيت الجهاز.
- الحذف في المعاملات والملفات منطقي مع سبب موثّق. و`AuditLogs` محمي بمشغّلات تمنع UPDATE وDELETE وTRUNCATE.
