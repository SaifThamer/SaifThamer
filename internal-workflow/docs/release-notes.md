نظام داخلي للمعاملات والمهام والملفات والدردشة، يعمل على الشبكة المحلية وبلا إنترنت.

## التثبيت
1. شغّل `ServerSetup.exe` على جهاز الخادم بصلاحية مدير ([الدليل](https://github.com/SaifThamer/SaifThamer/blob/internal-workflow-v1.0.0/internal-workflow/docs/server-install.md)).
2. من جهاز الخادم انسخ المجلد `C:\Program Files\InternalWorkflow\Server\ClientPackage` كاملاً، وشغّل منه `ClientSetup.exe` على كل جهاز موظف ([الدليل](https://github.com/SaifThamer/SaifThamer/blob/internal-workflow-v1.0.0/internal-workflow/docs/client-install.md)). في المجلد ملف هوية الخادم الذي يمنع الاتصال بجهاز منتحل، ولا يوجد مع `ClientSetup.exe` المنشور هنا.

يتطلب Windows 10 (1809) أو أحدث، 64 بت. الملفان غير موقّعين بشهادة ناشر، لذلك قد يظهر تحذير SmartScreen. قارن الملف بالبصمة في `SHA256SUMS.txt`:

```powershell
Get-FileHash .\ServerSetup.exe
```

## قبل إدخال بيانات فعلية
اجتاز الإصدار الفحص الآلي على Windows Server 2022، ولم يُجرَّب بعد على Windows 10 أو 11 ولا بين جهازين فعليين. راجع [ما لم يُختبر](https://github.com/SaifThamer/SaifThamer/blob/internal-workflow-v1.0.0/internal-workflow/docs/test-results.md#ما-لم-يُختبر) وجرّبه على جهاز تجريبي أولاً.
