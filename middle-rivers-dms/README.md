# منظومة المراسلات والإحالات الإلكترونية
مديرية الموارد المائية — ما بين النهرين

نظام مركزي لتسجيل الكتب الواردة والصادرة وإحالتها بين الأقسام والشعب ومتابعتها حتى الإغلاق. يعمل داخل الشبكة المحلية دون إنترنت: خادم واحد يحفظ كل شيء، وأجهزة الأقسام تفتحه من المتصفح.

| أريد أن | الملف |
|---|---|
| أثبت الخادم وأهيئ الأجهزة وأدير النظام | [docs/ADMIN.md](docs/ADMIN.md) |
| أستخدم النظام من قسم أو شعبة | [docs/USER.md](docs/USER.md) |
| أنسخ البيانات أو أستعيدها أو أتعامل مع توقف الخادم | [docs/BACKUP.md](docs/BACKUP.md) |
| أراجع المتطلبات وأين نُفذ كل منها | [docs/SRS.md](docs/SRS.md) |
| أفهم المعمارية والقرارات التقنية | [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) |
| أراجع مخطط قاعدة البيانات | [docs/ERD.md](docs/ERD.md) |
| أراجع واجهات API | [docs/API.md](docs/API.md) |
| أرى نتائج الاختبارات | [docs/TESTS.md](docs/TESTS.md) |

## بناء حزمة التثبيت
على جهاز متصل بالإنترنت، فيه .NET SDK 10 وNode.js 22 (لينكس، أو ويندوز مع Git Bash):

```bash
deploy/build-package.sh
```

ينتج مجلد `out/dms-server-1.0.1-win-x64/` وفيه البرنامج ومثبت PostgreSQL والأدلة. وعلى ويندوز مع Inno Setup 6 ينتج أيضاً ملفاً واحداً `out/DMS-Setup-1.0.1.exe`، وهو ما يبنيه GitHub مع كل رفع. انقلوا أياً منهما إلى الخادم بوحدة تخزين، ولا يحتاج الخادم إلى إنترنت بعدها.

## التشغيل للتطوير
يلزم PostgreSQL 16 وحساب اسمه `dms` بصلاحية `CREATEDB` وقاعدة باسم `dms`.

```bash
cd frontend && npm ci && npm run build
```

```bash
cd backend/Dms.Api && DMS_ConnectionStrings__Dms="Host=localhost;Database=dms;Username=dms;Password=dms" dotnet run
```

يفتح النظام على `https://localhost:8443`. كلمة مرور المدير المؤقتة في `data/initial-admin.txt`.

## المجلدات
| المجلد | المحتوى |
|---|---|
| `backend/Dms.Core` | الكيانات وقواعد سير العمل وتحويل الإحداثيات، بلا اعتماد على غيرها |
| `backend/Dms.Data` | قاعدة البيانات وترحيلاتها |
| `backend/Dms.Services` | منطق العمل |
| `backend/Dms.Api` | واجهات HTTP وSignalR والحماية |
| `backend/Dms.Tests` | اختبارات الخادم |
| `frontend` | واجهة الويب (React) |
| `e2e` | اختبارات المتصفح والحمل |
| `deploy` | بناء الحزمة والتثبيت |
