# مخطط قاعدة البيانات

PostgreSQL 16. تنشئ الترحيلات في `backend/Dms.Data/Migrations` المخطط وتحدّثه تلقائياً عند بدء الخادم.

## العلاقات الأساسية

```mermaid
erDiagram
  transactions ||--o{ books : has
  transactions ||--o{ referrals : has
  referrals ||--o{ referral_recipients : has
  referral_recipients ||--o{ referral_responses : has
  referral_recipients ||--o{ referrals : sub_referral
  transactions ||--o{ attachments : has
  transactions ||--o{ transaction_history : has
  transactions ||--o{ gis_coordinates : has
  transactions ||--o{ conversations : has
  conversations ||--o{ messages : has
  conversations ||--o{ conversation_members : has
  messages ||--o{ attachments : has
  units ||--o{ units : parent
  units ||--o{ accounts : has
  units ||--o{ transactions : owns
  units ||--o{ referral_recipients : has
  units ||--o{ notifications : has
  notifications ||--o{ notification_receipts : has
  accounts ||--o{ sessions : has
  devices ||--o{ sessions : has
  devices ||--o{ notification_receipts : has
  roles ||--o{ account_roles : has
  accounts ||--o{ account_roles : has
  roles ||--o{ role_permissions : has
  permissions ||--o{ role_permissions : has
```

الجداول المستقلة: `system_settings` و`number_sequences` و`backup_history` و`saved_searches` و`login_attempts` و`calls` و`audit_logs`.

## الجداول

| الجدول | الغرض | الأعمدة |
|---|---|---|
| `account_roles` | أدوار كل حساب | account_id, roles_id |
| `accounts` | حسابات الدخول، حساب أو أكثر لكل جهة | id, unit_id, username, username_key, password_hash, password_changed_at, must_change_password, is_active, max_sessions, locked_until, last_login_at, created_at |
| `attachments` | المرفقات وبصمتها وسلسلة نسخها | id, transaction_id, book_id, referral_id, response_id, message_id, unit_id, file_name, extension, content_type, size, sha256, storage_key, previous_version_id, created_at |
| `audit_logs` | سجل التدقيق، للإضافة فقط | id, at, account_id, unit_id, device_id, ip, action, entity, entity_id, success, details |
| `backup_history` | النسخ الاحتياطية ونتائج فحصها | id, kind, status, file_name, path, secondary_path, size, sha256, file_count, started_at, finished_at, verified_at, verified_ok, drill_at, drill_ok, error, pruned_at |
| `books` | الكتب الواردة والصادرة (`direction`) | id, transaction_id, direction, number, book_date, received_date, party, subject, notes, unit_id, created_at, archived_at, client_key |
| `calls` | سجل المكالمات، دون صوت | id, caller_unit_id, callee_unit_id, caller_device_id, callee_device_id, outcome, started_at, answered_at, ended_at |
| `conversation_members` | الأعضاء وآخر رسالة وصلت وقُرئت | conversation_id, unit_id, last_delivered_id, last_read_id, joined_at |
| `conversations` | المحادثات | id, kind, title, transaction_id, direct_key, created_by_unit_id, created_at, last_message_at |
| `devices` | الأجهزة المسجلة وحالتها | id, token_hash, name, host_name, last_ip, user_agent, app_version, status, unit_id, first_seen_at, last_seen_at, status_changed_at |
| `gis_coordinates` | الإحداثيات بنظامها الأصلي ومحولة إلى WGS 84 | id, transaction_id, referral_id, message_id, unit_id, label, crs, x, y, lat, lon, created_at |
| `login_attempts` | محاولات الدخول | id, username, ip, device_id, success, reason, at |
| `messages` | الرسائل | id, conversation_id, unit_id, body, search_text, reply_to_id, pinned_at, client_key, created_at |
| `notification_receipts` | وصول الإشعار إلى كل جهاز | notification_id, device_id, delivered_at |
| `notifications` | الإشعارات | id, unit_id, type, title, body, priority, from_unit_id, transaction_id, recipient_id, created_at, read_at |
| `number_sequences` | تسلسل أرقام المعاملات لكل سنة | year, last_value |
| `permissions` | الصلاحيات | code, name, category |
| `referral_recipients` | كل جهة مستلمة في الإحالة، بحالتها ومواعيدها وأوقات مراحل تسليمها | id, referral_id, transaction_id, unit_id, step, requirement, priority, deadline, mandatory, status, attempt, created_at, sent_at, delivered_at, opened_at, received_at, started_at, finished_at, due_soon_notified_at, overdue_notified_at |
| `referral_responses` | الردود وطلبات المعلومات والإعادة | id, recipient_id, unit_id, kind, body, created_at |
| `referrals` | عملية إحالة | id, transaction_id, from_unit_id, parent_recipient_id, mode, note, created_at, client_key |
| `role_permissions` | صلاحيات كل دور | permissions_code, role_id |
| `roles` | الأدوار | id, code, name, is_system |
| `saved_searches` | عمليات البحث المحفوظة | id, unit_id, name, query, created_at |
| `sessions` | جلسات الدخول | id, token_hash, csrf_token, account_id, device_id, ip, created_at, last_seen_at, expires_at, ended_at, end_reason |
| `system_settings` | الإعدادات | key, value, updated_at |
| `transaction_history` | السجل الزمني، للإضافة فقط | id, transaction_id, recipient_id, unit_id, device_id, ip, action, summary, changes, at |
| `transactions` | المعاملة: وحدة المتابعة | id, number, origin, owner_unit_id, subject, category, keywords, notes, priority, confidentiality, status, deadline, created_at, updated_at, completed_at, archived_at, due_soon_notified_at, overdue_notified_at, search_text, client_key, is_demo |
| `units` | الأقسام والشعب (`kind`) | id, kind, parent_id, name, code, description, manager, clearance, is_host, is_active, created_at, updated_at |

## المقابل لأسماء الجداول في وثيقة الطلب
| في الوثيقة | هنا |
|---|---|
| Departments، Sections | `units` بحقل `kind`، والشعبة ترتبط بقسمها عبر `parent_id` |
| IncomingBooks، OutgoingBooks | `books` بحقل `direction` |
| UserSessions | `sessions` |

## قواعد تفرضها قاعدة البيانات نفسها
- لا تُحذف المعاملات (`trg_transactions_no_delete`)، ولا يُعدل سجل الحركات وسجل التدقيق أو يُحذفان، حتى بأمر SQL مباشر من حساب البرنامج. الاستثناء الوحيد البيانات التجريبية الموسومة `is_demo`.
- كل العلاقات `ON DELETE RESTRICT`: لا يُحذف قسم له سجلات، بل يُعطل.
- `client_key` فريد: لا يتكرر كتاب أو إحالة أو رسالة عند إعادة الإرسال.
- البحث النصي بفهرس trigram على `search_text`، وهو نص موحد الهمزات والأرقام.
