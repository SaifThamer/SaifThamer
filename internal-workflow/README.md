# نظام التعاون وإدارة المهام والمعاملات الداخلية

نظام مكتبي لدائرة صغيرة (10 إلى 20 جهازاً) يعمل داخل الشبكة المحلية فقط، بلا إنترنت وبلا خدمات سحابية. يعرف النظام أين توجد كل معاملة، ومن المسؤول عنها، وما المطلوب ومتى، وما أُنجز فعلاً.

- **العميل:** تطبيق Windows مكتبي (WPF، ‎.NET 10) بالعربية (من اليمين لليسار) والإنجليزية.
- **الخادم:** خدمة Windows (ASP.NET Core + SignalR + PostgreSQL) تعمل على جهاز عادي في الدائرة.

## الأدلة

| الدليل | لمن |
|---|---|
| [تثبيت الخادم](docs/server-install.md) | مدير النظام |
| [تثبيت أجهزة الموظفين](docs/client-install.md) | مدير النظام |
| [دليل المستخدم](docs/user-guide.md) | الموظفون |
| [النسخ الاحتياطي والاستعادة](docs/backup-restore.md) | مدير النظام |
| [مرجع الإعدادات](docs/settings.md) | مدير النظام |
| [البنية وتدفق البيانات والحماية](docs/architecture.md) | المطوّر |
| [قاعدة البيانات](docs/database.md) و[ملف المخطط](docs/schema.sql) | المطوّر |
| [نتائج الاختبارات وما لم يُختبر](docs/test-results.md) | الجميع |

## بناء ملفي التثبيت

على جهاز Windows متصل بالإنترنت (جهاز المطوّر، وليس أجهزة الدائرة):

1. ثبّت ‎.NET 10 SDK و[Inno Setup 6](https://jrsoftware.org/isdl.php).
2. ضع الملفين الموضحين في [installer/prereq/README.md](installer/prereq/README.md).
3. نفّذ من مجلد `internal-workflow`:

```powershell
powershell -ExecutionPolicy Bypass -File installer\build.ps1
```

الناتج في `artifacts\setup`: ‏`ServerSetup.exe` (يتضمن كل ما يلزم، ومعه مثبّت العميل) و`ClientSetup.exe`. بعد البناء لا يحتاج أي جهاز إلى الإنترنت.

## التطوير

افتح `InternalWorkflow.slnx` في Visual Studio 2026. لتشغيل الاختبارات تحتاج PostgreSQL 15 أو أحدث محلياً:

```bash
IW_TEST_PG="Host=127.0.0.1;Username=postgres;Password=..." IW_TEST_PG_BIN="<مجلد bin>" ./run-tests.sh
```
