using System.Text;
using Dms.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Dms.Data;

public class DmsDb(DbContextOptions<DmsDb> options) : DbContext(options)
{
    public DbSet<Unit> Units => Set<Unit>();
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<Session> Sessions => Set<Session>();
    public DbSet<LoginAttempt> LoginAttempts => Set<LoginAttempt>();
    public DbSet<Transaction> Transactions => Set<Transaction>();
    public DbSet<Book> Books => Set<Book>();
    public DbSet<Referral> Referrals => Set<Referral>();
    public DbSet<ReferralRecipient> Recipients => Set<ReferralRecipient>();
    public DbSet<ReferralResponse> Responses => Set<ReferralResponse>();
    public DbSet<Attachment> Attachments => Set<Attachment>();
    public DbSet<Coordinate> Coordinates => Set<Coordinate>();
    public DbSet<TransactionHistory> History => Set<TransactionHistory>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<NotificationReceipt> NotificationReceipts => Set<NotificationReceipt>();
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<ConversationMember> ConversationMembers => Set<ConversationMember>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<Call> Calls => Set<Call>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<BackupRecord> Backups => Set<BackupRecord>();
    public DbSet<SystemSetting> Settings => Set<SystemSetting>();
    public DbSet<SavedSearch> SavedSearches => Set<SavedSearch>();

    protected override void ConfigureConventions(ModelConfigurationBuilder b)
    {
        foreach (var t in new[] { typeof(UnitKind), typeof(BookDirection), typeof(TxStatus), typeof(ReferralMode), typeof(RecipientStatus), typeof(ResponseKind),
                     typeof(DeviceStatus), typeof(ConversationKind), typeof(CallOutcome), typeof(BackupKind), typeof(BackupStatus) })
            b.Properties(t).HaveConversion<string>().HaveMaxLength(24);
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.HasPostgresExtension("pg_trgm");

        b.Entity<Unit>(e =>
        {
            e.HasIndex(x => x.Name).IsUnique();
            e.HasIndex(x => x.Code).IsUnique();
            e.HasOne(x => x.Parent).WithMany().HasForeignKey(x => x.ParentId);
        });
        b.Entity<Account>(e =>
        {
            e.HasIndex(x => x.UsernameKey).IsUnique();
            e.HasMany(x => x.Roles).WithMany().UsingEntity("account_roles");
        });
        b.Entity<Role>(e =>
        {
            e.HasIndex(x => x.Code).IsUnique();
            e.HasMany(x => x.Permissions).WithMany().UsingEntity("role_permissions");
        });
        b.Entity<Permission>().HasKey(x => x.Code);
        b.Entity<Device>().HasIndex(x => x.TokenHash).IsUnique();
        b.Entity<Session>(e =>
        {
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => x.AccountId).HasFilter("ended_at IS NULL");
        });
        b.Entity<LoginAttempt>().HasIndex(x => new { x.At, x.Ip });

        b.Entity<Transaction>(e =>
        {
            e.HasIndex(x => x.Number).IsUnique();
            e.HasIndex(x => x.ClientKey).IsUnique();
            e.HasIndex(x => new { x.OwnerUnitId, x.Status });
            e.HasIndex(x => x.UpdatedAt);
            e.HasIndex(x => x.OwnerUnitId).HasFilter("completed_at IS NULL").HasDatabaseName("ix_transactions_open");
            e.HasIndex(x => x.Deadline).HasFilter("completed_at IS NULL");
            e.HasIndex(x => x.SearchText).HasMethod("gin").HasOperators("gin_trgm_ops");
            e.Property(x => x.Version).IsRowVersion();
        });
        b.Entity<Book>(e =>
        {
            e.HasIndex(x => x.ClientKey).IsUnique();
            e.HasIndex(x => x.Number);
            e.HasIndex(x => new { x.Direction, x.BookDate });
            e.HasIndex(x => x.CreatedAt);
        });
        b.Entity<Referral>(e =>
        {
            e.HasIndex(x => x.ClientKey).IsUnique();
            e.HasOne(x => x.ParentRecipient).WithMany().HasForeignKey(x => x.ParentRecipientId);
            e.HasMany(x => x.Recipients).WithOne(x => x.Referral).HasForeignKey(x => x.ReferralId);
        });
        b.Entity<ReferralResponse>().ToTable("referral_responses");
        b.Entity<ReferralRecipient>(e =>
        {
            e.ToTable("referral_recipients");
            e.HasIndex(x => new { x.UnitId, x.Status });
            e.HasIndex(x => x.UnitId).HasFilter("finished_at IS NULL").HasDatabaseName("ix_referral_recipients_open");
            e.HasIndex(x => x.TransactionId);
            e.HasIndex(x => x.Deadline).HasFilter("finished_at IS NULL");
            e.HasOne(x => x.Transaction).WithMany(x => x.Recipients).HasForeignKey(x => x.TransactionId);
        });
        b.Entity<Attachment>(e =>
        {
            e.HasIndex(x => x.TransactionId);
            e.HasIndex(x => x.MessageId);
            e.HasIndex(x => x.Extension);
            e.HasOne<Transaction>().WithMany(x => x.Attachments).HasForeignKey(x => x.TransactionId);
            e.HasOne<Book>().WithMany().HasForeignKey(x => x.BookId);
            e.HasOne<Referral>().WithMany().HasForeignKey(x => x.ReferralId);
            e.HasOne<ReferralResponse>().WithMany().HasForeignKey(x => x.ResponseId);
            e.HasOne<Message>().WithMany().HasForeignKey(x => x.MessageId);
            e.HasOne<Attachment>().WithMany().HasForeignKey(x => x.PreviousVersionId);
        });
        b.Entity<Coordinate>(e =>
        {
            e.ToTable("gis_coordinates");
            e.HasOne<Transaction>().WithMany(x => x.Coordinates).HasForeignKey(x => x.TransactionId);
            e.HasOne<Referral>().WithMany().HasForeignKey(x => x.ReferralId);
            e.HasOne<Message>().WithMany().HasForeignKey(x => x.MessageId);
        });
        b.Entity<TransactionHistory>(e =>
        {
            e.ToTable("transaction_history");
            e.HasIndex(x => new { x.TransactionId, x.At });
            e.HasIndex(x => x.At);
            e.HasOne<Transaction>().WithMany().HasForeignKey(x => x.TransactionId);
            e.Property(x => x.Changes).HasColumnType("jsonb");
        });
        b.Entity<Notification>(e =>
        {
            e.HasIndex(x => new { x.UnitId, x.Id });
            e.HasIndex(x => x.UnitId).HasFilter("read_at IS NULL").HasDatabaseName("ix_notifications_unread");
            e.HasOne<Unit>().WithMany().HasForeignKey(x => x.UnitId);
            e.HasOne<Transaction>().WithMany().HasForeignKey(x => x.TransactionId);
            e.HasOne<ReferralRecipient>().WithMany().HasForeignKey(x => x.RecipientId);
        });
        b.Entity<NotificationReceipt>(e =>
        {
            e.HasKey(x => new { x.NotificationId, x.DeviceId });
            e.HasOne<Device>().WithMany().HasForeignKey(x => x.DeviceId);
        });
        b.Entity<Conversation>(e =>
        {
            e.HasIndex(x => x.DirectKey).IsUnique();
            e.HasIndex(x => x.TransactionId).IsUnique();
            e.HasOne<Unit>().WithMany().HasForeignKey(x => x.CreatedByUnitId);
        });
        b.Entity<ConversationMember>(e =>
        {
            e.HasKey(x => new { x.ConversationId, x.UnitId });
            e.HasIndex(x => x.UnitId);
        });
        b.Entity<Message>(e =>
        {
            e.HasIndex(x => new { x.ConversationId, x.Id });
            e.HasIndex(x => new { x.UnitId, x.ClientKey }).IsUnique();
            e.HasIndex(x => x.SearchText).HasMethod("gin").HasOperators("gin_trgm_ops");
            e.HasOne(x => x.ReplyTo).WithMany().HasForeignKey(x => x.ReplyToId);
        });
        b.Entity<Call>(e =>
        {
            e.HasIndex(x => x.StartedAt);
            e.HasOne<Device>().WithMany().HasForeignKey(x => x.CallerDeviceId);
            e.HasOne<Device>().WithMany().HasForeignKey(x => x.CalleeDeviceId);
        });
        b.Entity<AuditLog>(e =>
        {
            e.HasIndex(x => x.At);
            e.HasIndex(x => x.Action);
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId);
        });
        b.Entity<BackupRecord>().ToTable("backup_history");
        b.Entity<SystemSetting>(e => { e.HasKey(x => x.Key); e.ToTable("system_settings"); });
        b.Entity<SavedSearch>().HasOne<Unit>().WithMany().HasForeignKey(x => x.UnitId);

        foreach (var t in b.Model.GetEntityTypes())
        {
            // لا حذف متسلسل: السجلات التاريخية لا تُمحى بحذف سجل آخر
            foreach (var fk in t.GetForeignKeys()) fk.DeleteBehavior = DeleteBehavior.Restrict;
            t.SetTableName(Snake(t.GetTableName()!));
            foreach (var p in t.GetProperties())
                if (p.Name != "Version") p.SetColumnName(Snake(p.Name));
            foreach (var k in t.GetKeys()) k.SetName(Snake(k.GetName()!));
            foreach (var k in t.GetForeignKeys()) k.SetConstraintName(Snake(k.GetConstraintName()!));
            foreach (var i in t.GetIndexes()) i.SetDatabaseName(Snake(i.GetDatabaseName()!));
        }
    }

    static string Snake(string s)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < s.Length; i++)
        {
            if (char.IsUpper(s[i]) && i > 0 && s[i - 1] != '_' && (!char.IsUpper(s[i - 1]) || (i + 1 < s.Length && char.IsLower(s[i + 1])))) sb.Append('_');
            sb.Append(char.ToLowerInvariant(s[i]));
        }
        return sb.ToString().Replace("__", "_");
    }
}

public class DesignTimeFactory : IDesignTimeDbContextFactory<DmsDb>
{
    public DmsDb CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<DmsDb>().UseNpgsql("Host=localhost;Database=dms;Username=dms;Password=dms").Options);
}
