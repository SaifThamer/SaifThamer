# واجهات API

كل المسارات تبدأ بـ`/api`، وتتبادل JSON، وتحتاج إلى جلسة دخول ما عدا `/auth/login` و`/public` و`/health/live`. الطلبات المغيِّرة تحتاج إلى ترويسة `X-CSRF` بقيمة `csrf` من `/auth/me`. يعود الخطأ بالشكل `{ "code": "...", "message": "نص عربي يُعرض للمستخدم" }`.

## الحالة
```
GET    /health/live
GET    /public
```

## الدخول
```
POST   /auth/login
POST   /auth/logout
POST   /auth/password
GET    /auth/me
```

## العمل اليومي
```
GET    /dashboard
GET    /books
POST   /books/incoming
POST   /books/outgoing
GET    /lookups
```

## المعاملات والإحالات
```
GET    /transactions/suggest
GET    /transactions/{id}
PUT    /transactions/{id}
POST   /transactions/{id}/close
POST   /transactions/{id}/reopen
POST   /transactions/{id}/archive
POST   /transactions/{id}/notes
POST   /transactions/{id}/referrals
POST   /transactions/{id}/conversation
GET    /referrals
POST   /recipients/{id}/action
POST   /recipients/{id}/extend
```

## البحث المحفوظ
```
GET    /searches
POST   /searches
DELETE /searches/{id}
```

## الملفات
```
PUT    /files
GET    /files/{id}
```

## الإشعارات
```
GET    /notifications
POST   /notifications/delivered
POST   /notifications/read
```

## المحادثات والمكالمات
```
GET    /conversations
POST   /conversations/direct/{unitId}
POST   /conversations/group
POST   /conversations/{id}/members
GET    /conversations/{id}/messages
POST   /conversations/{id}/messages
POST   /conversations/{id}/read
POST   /conversations/{id}/delivered
POST   /conversations/delivered
GET    /conversations/search
POST   /messages/{id}/pin
DELETE /messages/{id}/pin
GET    /calls
GET    /presence
GET    /directory
```

## الخرائط
```
GET    /gis/crs
POST   /gis/convert
POST   /gis/project
GET    /gis/file/{id}
GET    /gis/maps
GET    /gis/tiles/{map}/{z}/{x}/{y}
```

## التقارير
```
GET    /reports
GET    /reports/{key}
```

## الإدارة
```
GET    /admin/units
POST   /admin/units
PUT    /admin/units/{id}
DELETE /admin/units/{id}
GET    /admin/accounts
POST   /admin/accounts
PUT    /admin/accounts/{id}
POST   /admin/accounts/{id}/password
POST   /admin/accounts/missing
GET    /admin/roles
POST   /admin/roles
PUT    /admin/roles/{id}
DELETE /admin/roles/{id}
GET    /admin/devices
PUT    /admin/devices/{id}
POST   /admin/sessions/end
GET    /admin/attempts
GET    /admin/audit
GET    /admin/settings
PUT    /admin/settings
GET    /admin/health
GET    /admin/demo
POST   /admin/demo
DELETE /admin/demo
GET    /admin/backups
POST   /admin/backups
POST   /admin/backups/verify
POST   /admin/backups/drill
POST   /admin/backups/restore
```

## القناة الفورية
SignalR على `/hub`. يرسل الخادم `notification` و`tx` (تغيرت معاملة) و`message` و`messageStatus` و`conversation` و`presence` و`sessionEnded` وأحداث المكالمات.
