using System.Text;
using Dms.Core;
using Dms.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Dms.Services;

public class Seeder(DmsDb db, DmsOptions options, RequestContext ctx, Audit audit, TotalsCache totals, ILogger<Seeder> log)
{
    public string InitialAdminFile => options.InitialAdminFile;

    /// <summary>البيانات الأساسية: الصلاحيات والأدوار والهيكل الإداري وحساب مدير النظام الأول.</summary>
    public async Task Base()
    {
        var known = await db.Permissions.ToDictionaryAsync(p => p.Code);
        foreach (var (code, name, cat) in Perm.All)
        {
            if (!known.TryGetValue(code, out var p)) db.Permissions.Add(known[code] = p = new Permission { Code = code });
            (p.Name, p.Category) = (name, cat);
        }
        foreach (var (code, name, perms) in Perm.DefaultRoles)
            if (!await db.Roles.AnyAsync(r => r.Code == code))
                db.Roles.Add(new Role { Code = code, Name = name, IsSystem = true, Permissions = perms.Select(p => known[p]).ToList() });
        await db.SaveChangesAsync();
        if (await db.Accounts.AnyAsync()) return;

        var now = DateTime.UtcNow;
        Unit Add(UnitKind k, string name, string code, Confidentiality c = Confidentiality.Internal, Unit? parent = null, bool host = false)
        {
            var u = new Unit { Kind = k, Name = name, Code = code, Clearance = c, Parent = parent, IsHost = host, CreatedAt = now, UpdatedAt = now };
            db.Units.Add(u);
            return u;
        }
        var it = Add(UnitKind.Section, "شعبة تقنية المعلومات", "IT", Confidentiality.Internal, null, true);
        var studies = Add(UnitKind.Department, "قسم الدراسات والتصاميم", "STD", Confidentiality.Secret);
        Add(UnitKind.Department, "قسم التشغيل", "OPR", Confidentiality.Secret);
        Add(UnitKind.Department, "قسم الإشراف", "SUP", Confidentiality.Secret);
        Add(UnitKind.Section, "شعبة نظم المعلومات الجغرافية", "GIS", Confidentiality.Secret, studies);
        Add(UnitKind.Section, "شعبة الموارد البشرية", "HR");
        Add(UnitKind.Section, "شعبة الحسابات", "ACC");
        Add(UnitKind.Section, "شعبة الصيانة", "MNT");
        var pw = string.IsNullOrEmpty(options.InitialAdminPassword) ? Passwords.Generate() : options.InitialAdminPassword;
        db.Accounts.Add(new Account
        {
            Unit = it, Username = "مدير النظام", UsernameKey = ArabicText.Normalize("مدير النظام"), PasswordHash = Passwords.Hash(pw), PasswordChangedAt = now, MustChangePassword = true, CreatedAt = now,
            Roles = [await db.Roles.FirstAsync(r => r.Code == "super_admin")]
        });
        if (options.SecondaryBackupDir != "") db.Settings.Add(new SystemSetting { Key = "backup.secondary_dir", Value = options.SecondaryBackupDir, UpdatedAt = now });
        await db.SaveChangesAsync();
        await WriteAdminFile(pw);
        log.LogWarning("أُنشئ حساب مدير النظام الأول. كلمة المرور في الملف {File}", InitialAdminFile);
    }

    async Task WriteAdminFile(string pw)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(InitialAdminFile)!);
        await File.WriteAllTextAsync(InitialAdminFile, $"اسم المستخدم: مدير النظام\r\nكلمة المرور: {pw}\r\n\r\nيُطلب تغييرها عند أول دخول، ويُحذف هذا الملف تلقائياً بعد ذلك.\r\n", new UTF8Encoding(true));
    }

    /// <summary>
    /// استرجاع الدخول عند فقدان كلمة مرور المدير. يُنفذ من سطر الأوامر على الخادم نفسه بصلاحية مدير ويندوز:
    /// Dms.Api.exe --reset-admin
    /// </summary>
    public async Task<string> ResetAdmin()
    {
        var a = await db.Accounts.Where(x => x.Roles.Any(r => r.Code == "super_admin")).OrderBy(x => x.Id).FirstAsync();
        var pw = Passwords.Generate();
        var now = DateTime.UtcNow;
        (a.PasswordHash, a.PasswordChangedAt, a.MustChangePassword, a.LockedUntil, a.IsActive) = (Passwords.Hash(pw), now, true, null, true);
        db.AuditLogs.Add(new AuditLog { At = now, AccountId = a.Id, UnitId = a.UnitId, Ip = "server-console", Action = "auth.admin_reset" });
        await db.SaveChangesAsync();
        await db.Sessions.Where(x => x.AccountId == a.Id && x.EndedAt == null).ExecuteUpdateAsync(u => u.SetProperty(x => x.EndedAt, now).SetProperty(x => x.EndReason, "استرجاع حساب المدير"));
        await WriteAdminFile(pw);
        return a.Username;
    }

    public Task<int> DemoCount() => db.Transactions.CountAsync(t => t.IsDemo);

    /// <summary>بيانات تجريبية موسومة IsDemo، يمكن حذفها كاملة دون المساس بالبيانات الحقيقية.</summary>
    public async Task<int> Demo()
    {
        ctx.Require(Perm.Settings);
        if (await DemoCount() > 0) throw AppException.Conflict("البيانات التجريبية موجودة مسبقاً");
        var units = await db.Units.Where(u => u.IsActive && !u.IsHost).OrderBy(u => u.Id).ToListAsync();
        if (units.Count < 3) throw AppException.Conflict("تحتاج البيانات التجريبية إلى ثلاث جهات فعالة على الأقل");
        var rnd = new Random(7);
        string[] parties = ["وزارة الموارد المائية", "محافظة بابل", "مديرية الزراعة", "مديرية البلديات", "دائرة الري والبزل", "جامعة بابل", "مديرية الكهرباء"];
        (string S, string C)[] subjects =
        [
            ("طلب إعداد خريطة لموقع مشروع تبطين جدول", "خرائط"), ("تزويدنا ببيانات التصاريف المائية الشهرية", "بيانات فنية"), ("كشف موقعي على تجاوزات محرمات النهر", "متابعة ميدانية"), ("صيانة بوابات ناظم قاطع", "صيانة"),
            ("تدقيق مخططات محطة ضخ", "تصاميم"), ("طلب حصة مائية لمشروع زراعي", "حصص مائية"), ("تقرير مناسيب المياه الجوفية", "بيانات فنية"), ("استملاك أراضٍ لمشروع مبزل", "أراضٍ"), ("كري وتطهير جدول رئيسي", "صيانة"), ("إحداثيات منشآت الري في القاطع", "خرائط")
        ];
        var now = DateTime.UtcNow;
        await using var t0 = await db.Database.BeginTransactionAsync();
        for (var i = 0; i < 40; i++)
        {
            var created = now.AddDays(-29 + i * 0.7).AddMinutes(rnd.Next(300));
            var owner = units[rnd.Next(Math.Min(4, units.Count))];
            var (s, c) = subjects[i % subjects.Length];
            var outgoing = i % 5 == 4;
            var local = options.ToLocal(created);
            var t = new Transaction
            {
                Number = $"تجريبي-{i + 1:D3}", Origin = outgoing ? BookDirection.Outgoing : BookDirection.Incoming, OwnerUnitId = owner.Id, Subject = s, Category = c, Priority = (Priority)(i % 7 == 0 ? 2 : i % 3 == 0 ? 1 : 0),
                Confidentiality = i % 11 == 0 && owner.Clearance >= Confidentiality.Secret ? Confidentiality.Secret : Confidentiality.Normal, Status = TxStatus.New, CreatedAt = created, UpdatedAt = created, IsDemo = true, Deadline = created.AddDays(5 + rnd.Next(15))
            };
            var party = parties[rnd.Next(parties.Length)];
            var book = new Book { Transaction = t, Direction = t.Origin, Number = $"{rnd.Next(100, 9999)}", BookDate = DateOnly.FromDateTime(local.AddDays(outgoing ? 0 : -2)), ReceivedDate = outgoing ? null : DateOnly.FromDateTime(local), Party = party, Subject = s, UnitId = owner.Id, CreatedAt = created };
            db.Books.Add(book);
            t.SearchText = ArabicText.Normalize($"{t.Number} {s} {c} {book.Number} {party}");
            await db.SaveChangesAsync();
            void H(string action, string text, int unit, DateTime at) => db.History.Add(new TransactionHistory { TransactionId = t.Id, UnitId = unit, Action = action, Summary = text, At = at });
            H("Created", $"تسجيل كتاب رقم {book.Number} — {party}", owner.Id, created);
            if (!outgoing && i % 6 != 0)
            {
                var targets = units.Where(u => u.Id != owner.Id && u.Clearance >= t.Confidentiality).OrderBy(_ => rnd.Next()).Take(1 + i % 2).ToList();
                var sent = created.AddHours(1 + rnd.Next(5));
                var rf = new Referral { TransactionId = t.Id, FromUnitId = owner.Id, Mode = targets.Count > 1 ? ReferralMode.Parallel : ReferralMode.Single, CreatedAt = sent };
                foreach (var (u, k) in targets.Select((u, k) => (u, k)))
                {
                    var r = new ReferralRecipient { TransactionId = t.Id, UnitId = u.Id, Step = k + 1, Requirement = $"{s} — المطلوب إكماله من {u.Name}", Priority = t.Priority, CreatedAt = sent, SentAt = sent, DeliveredAt = sent.AddSeconds(2), Deadline = sent.AddDays(3 + rnd.Next(10)), Status = RecipientStatus.Sent };
                    H("Referred", $"إحالة من {owner.Name} إلى {u.Name}", owner.Id, sent);
                    var stage = i < 24 ? 3 : rnd.Next(4);
                    if (stage >= 1) { r.OpenedAt = sent.AddMinutes(30); r.ReceivedAt = sent.AddHours(1 + rnd.Next(8)); r.Status = RecipientStatus.Received; H("Received", $"أكدت {u.Name} استلام المعاملة رسمياً", u.Id, r.ReceivedAt.Value); }
                    if (stage >= 2) { r.StartedAt = r.ReceivedAt!.Value.AddHours(1 + rnd.Next(10)); r.Status = RecipientStatus.InProgress; H("Started", $"بدأت {u.Name} العمل", u.Id, r.StartedAt.Value); }
                    if (stage >= 3 && r.StartedAt!.Value.AddHours(60) < now)
                    {
                        r.FinishedAt = r.StartedAt.Value.AddHours(4 + rnd.Next(55));
                        r.Status = RecipientStatus.Completed;
                        r.Responses.Add(new ReferralResponse { UnitId = u.Id, Kind = ResponseKind.Answer, Body = "أُنجز المطلوب وفق التفاصيل المبينة في الكتاب.", CreatedAt = r.FinishedAt.Value });
                        H("Answered", $"أنجزت {u.Name} المطلوب", u.Id, r.FinishedAt.Value);
                    }
                    rf.Recipients.Add(r);
                }
                db.Referrals.Add(rf);
                t.Status = Workflow.Derive(t.Status, rf.Recipients.Select(r => r.Status).ToList());
                if (t.Status == TxStatus.Answered && i % 4 != 0) { (t.Status, t.CompletedAt) = (TxStatus.Completed, rf.Recipients.Max(r => r.FinishedAt)!.Value.AddHours(3)); H("Closed", "إغلاق المعاملة", owner.Id, t.CompletedAt.Value); }
                // المواعيد المنقضية في البيانات التجريبية لا تولد موجة إشعارات
                foreach (var r in rf.Recipients) (r.DueSoonNotifiedAt, r.OverdueNotifiedAt) = (now, now);
            }
            (t.DueSoonNotifiedAt, t.OverdueNotifiedAt) = (now, now);
            t.UpdatedAt = t.CompletedAt ?? created.AddHours(6);
            await db.SaveChangesAsync();
        }
        audit.Add("demo.create");
        await db.SaveChangesAsync();
        await t0.CommitAsync();
        totals.Clear();
        return 40;
    }

    public async Task<int> PurgeDemo(FileService files)
    {
        ctx.Require(Perm.Settings);
        var ids = await db.Transactions.Where(t => t.IsDemo).Select(t => t.Id).ToListAsync();
        if (ids.Count == 0) return 0;
        await using var t = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("SET LOCAL dms.purge_demo = 'on'");
        var msgs = db.Messages.Where(m => m.Conversation.TransactionId != null && ids.Contains(m.Conversation.TransactionId.Value)).Select(m => m.Id);
        var atts = db.Attachments.Where(a => ids.Contains(a.TransactionId!.Value) || msgs.Contains(a.MessageId!.Value));
        var keys = await atts.Select(a => a.StorageKey).ToListAsync();
        await atts.ExecuteUpdateAsync(u => u.SetProperty(a => a.PreviousVersionId, (Guid?)null));
        await atts.ExecuteDeleteAsync();
        await db.Coordinates.Where(c => ids.Contains(c.TransactionId!.Value) || msgs.Contains(c.MessageId!.Value)).ExecuteDeleteAsync();
        await db.NotificationReceipts.Where(r => ids.Contains(r.Notification.TransactionId!.Value)).ExecuteDeleteAsync();
        await db.Notifications.Where(n => ids.Contains(n.TransactionId!.Value)).ExecuteDeleteAsync();
        await db.Messages.Where(m => msgs.Contains(m.Id)).ExecuteUpdateAsync(u => u.SetProperty(m => m.ReplyToId, (long?)null));
        await db.Messages.Where(m => msgs.Contains(m.Id)).ExecuteDeleteAsync();
        await db.ConversationMembers.Where(m => ids.Contains(m.Conversation.TransactionId!.Value)).ExecuteDeleteAsync();
        await db.Conversations.Where(c => ids.Contains(c.TransactionId!.Value)).ExecuteDeleteAsync();
        await db.History.Where(h => ids.Contains(h.TransactionId)).ExecuteDeleteAsync();
        await db.Responses.Where(r => ids.Contains(r.Recipient.TransactionId)).ExecuteDeleteAsync();
        await db.Referrals.Where(r => ids.Contains(r.TransactionId)).ExecuteUpdateAsync(u => u.SetProperty(r => r.ParentRecipientId, (long?)null));
        await db.Recipients.Where(r => ids.Contains(r.TransactionId)).ExecuteDeleteAsync();
        await db.Referrals.Where(r => ids.Contains(r.TransactionId)).ExecuteDeleteAsync();
        await db.Books.Where(b => ids.Contains(b.TransactionId)).ExecuteDeleteAsync();
        await db.Transactions.Where(x => ids.Contains(x.Id)).ExecuteDeleteAsync();
        audit.Add("demo.purge", details: $"عدد المعاملات: {ids.Count}");
        await db.SaveChangesAsync();
        await t.CommitAsync();
        totals.Clear();
        foreach (var k in keys) File.Delete(files.PathOf(k));
        return ids.Count;
    }
}
