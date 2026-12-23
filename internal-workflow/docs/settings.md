# مرجع الإعدادات

## إعدادات تُغيَّر من البرنامج

**إدارة الخادم والنظام ← الخادم ← إعدادات النظام والأمان**. يتحقق الخادم من الحدود، ويسجّل كل تغيير في سجل التدقيق.

| المفتاح | الافتراضي | المسموح | المعنى |
|---|---|---|---|
| `organization.name` | فارغ | نص | اسم الدائرة في رأس التقارير |
| `server.name` | من المثبّت | نص | الاسم الظاهر للموظفين |
| `session.idleMinutes` | 30 | 2 - 1440 | إنهاء الجلسة عند الخمول (دقيقة) |
| `session.maxHours` | 12 | 1 - 168 | أقصى مدة للجلسة (ساعة) |
| `security.maxFailedLogins` | 5 | 3 - 50 | محاولات خاطئة قبل قفل الحساب |
| `security.lockoutMinutes` | 15 | دقائق | مدة القفل |
| `security.passwordMinLength` | 10 | 8 - 64 | أقل طول لكلمة المرور |
| `files.maxSizeMb` | 500 | 1 - 4096 | أقصى حجم للملف |
| `files.allowedExtensions` | انظر أدناه | قائمة بفواصل | الأنواع المسموحة |
| `files.lockMinutes` | 10 | 2 - 240 | مدة القفل إذا انقطع جهاز المحرّر |
| `files.scanMode` | `auto` | `auto` / `required` / `off` | فحص البرمجيات الضارة: إن توفر / إلزامي ويرفض الملف إن تعذر الفحص / متوقف |
| `tasks.dueSoonHours` | 24 | ساعات | التنبيه قبل الاستحقاق |
| `backup.enabled` | `true` | `true` / `false` | النسخ التلقائي |
| `backup.time` | `22:00` | HH:mm | وقت النسخ اليومي |
| `backup.keep` | 14 | 2 - 365 | عدد النسخ المحتفظ بها |
| `backup.path` | مجلد المثبّت | مسار على الخادم | مكان النسخ |
| `backup.secondPath` | فارغ | مسار على الخادم | نسخة ثانية |

الأنواع الافتراضية: `pdf, docx, doc, xlsx, xls, pptx, ppt, jpg, jpeg, png, tif, tiff, dwg, dxf, shp.zip, geojson, json, kml, kmz, zip, txt, csv, gpkg, tfw`. ملفات Shapefile تُختار من ملف ‎`.shp` فتُجمع مكوناتها تلقائياً في ملف واحد `.shp.zip`.

## server.json

في مجلد البيانات، افتراضياً `C:\ProgramData\InternalWorkflow\Server`. ينشئه المثبّت و**يحتوي كلمة مرور قاعدة البيانات**، فلا تنسخه أو ترسله. أعد تشغيل الخدمة بعد أي تغيير.

| الحقل | المعنى |
|---|---|
| `ServerId` | معرّف الخادم. لا تغيّره |
| `HttpsPort` | منفذ HTTPS ‏(47443). إن غيّرته حدّث قاعدة جدار الحماية وملف `server-trust.json` في الأجهزة |
| `DiscoveryPort`، `DiscoveryEnabled` | الاكتشاف عبر UDP ‏(47800) وإيقافه |
| `DataDir`، `FilesDir`، `BackupDir`، `PgBin` | المجلدات |
| `ConnectionString` | الاتصال بقاعدة البيانات |
| `LoginAttemptsPerMinute` | حد محاولات الدخول من جهاز واحد في الدقيقة (30) |
| `ScannerCommand`، `ScannerArguments`، `ScannerInfectedExitCode` | برنامج فحص بديل عن Microsoft Defender |

## ملفات أخرى في مجلد البيانات

| الملف | سرّي؟ | الوظيفة |
|---|---|---|
| `server.pfx` | نعم | شهادة الخادم ومفتاحها، صالحة 15 سنة |
| `server-trust.json` | لا | هوية الخادم لأجهزة الموظفين |
| `update-private.pem` | نعم | مفتاح توقيع التحديثات. انقله خارج الجهاز |
| `pgdata`، `files` | نعم | قاعدة البيانات والملفات. لا تعدّلهما يدوياً |
| `logs` | - | سجلات الخادم |

## أوامر الخادم

شغّل `InternalWorkflow.Server.exe help` لعرضها: `setup`، `reset-admin`، `backup`، `verify-backup`، `restore`، `publish-update`. لا تُمرَّر كلمات المرور في سطر الأوامر بل في متغيرات البيئة.
