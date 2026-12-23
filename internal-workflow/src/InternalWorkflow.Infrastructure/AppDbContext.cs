using InternalWorkflow.Application;
using InternalWorkflow.Domain;
using InternalWorkflow.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace InternalWorkflow.Infrastructure;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options), IAppDb
{
    public DbSet<Department> Departments => Set<Department>();
    public DbSet<Section> Sections => Set<Section>();
    public DbSet<Room> Rooms => Set<Room>();
    public DbSet<User> Users => Set<User>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<UserPhoto> UserPhotos => Set<UserPhoto>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<PermissionOverride> PermissionOverrides => Set<PermissionOverride>();
    public DbSet<Session> Sessions => Set<Session>();
    public DbSet<Transaction> Transactions => Set<Transaction>();
    public DbSet<TransactionParticipant> TransactionParticipants => Set<TransactionParticipant>();
    public DbSet<TransactionNote> TransactionNotes => Set<TransactionNote>();
    public DbSet<NumberSequence> NumberSequences => Set<NumberSequence>();
    public DbSet<WorkflowTemplate> WorkflowTemplates => Set<WorkflowTemplate>();
    public DbSet<WorkflowStep> WorkflowSteps => Set<WorkflowStep>();
    public DbSet<WorkTask> Tasks => Set<WorkTask>();
    public DbSet<TaskAssignment> TaskAssignments => Set<TaskAssignment>();
    public DbSet<TransactionFolder> TransactionFolders => Set<TransactionFolder>();
    public DbSet<TransactionFile> TransactionFiles => Set<TransactionFile>();
    public DbSet<FileGrant> FileGrants => Set<FileGrant>();
    public DbSet<FileVersion> FileVersions => Set<FileVersion>();
    public DbSet<FileLock> FileLocks => Set<FileLock>();
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<ConversationMember> ConversationMembers => Set<ConversationMember>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<Attachment> Attachments => Set<Attachment>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<SystemSetting> SystemSettings => Set<SystemSetting>();
    public DbSet<BackupLog> BackupLogs => Set<BackupLog>();

    protected override void ConfigureConventions(ModelConfigurationBuilder c)
    {
        c.Properties<TransactionStatus>().HaveConversion<string>().HaveMaxLength(30);
        c.Properties<WorkTaskStatus>().HaveConversion<string>().HaveMaxLength(30);
        c.Properties<ConversationType>().HaveConversion<string>().HaveMaxLength(30);
        c.Properties<NotificationType>().HaveConversion<string>().HaveMaxLength(30);
    }

    protected override void OnModelCreating(ModelBuilder m)
    {
        m.HasPostgresExtension("pg_trgm");
        // History must never disappear because something it refers to was removed.
        const DeleteBehavior keep = DeleteBehavior.Restrict;

        m.Entity<Department>(e =>
        {
            e.Property(x => x.Code).HasMaxLength(20); e.Property(x => x.Name).HasMaxLength(200); e.Property(x => x.NameEn).HasMaxLength(200);
            e.HasIndex(x => x.Code).IsUnique();
            e.HasOne(x => x.Manager).WithMany().HasForeignKey(x => x.ManagerId).OnDelete(DeleteBehavior.SetNull);
            e.HasMany(x => x.Sections).WithOne(x => x.Department).HasForeignKey(x => x.DepartmentId).OnDelete(keep);
            e.HasMany(x => x.Rooms).WithOne(x => x.Department).HasForeignKey(x => x.DepartmentId).OnDelete(keep);
        });
        m.Entity<Section>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200); e.Property(x => x.NameEn).HasMaxLength(200);
            e.HasOne(x => x.Manager).WithMany().HasForeignKey(x => x.ManagerId).OnDelete(DeleteBehavior.SetNull);
        });
        m.Entity<Room>(e => { e.Property(x => x.Name).HasMaxLength(200); e.HasOne(x => x.Section).WithMany().HasForeignKey(x => x.SectionId).OnDelete(keep); });

        m.Entity<User>(e =>
        {
            e.Property(x => x.UserName).HasMaxLength(50); e.Property(x => x.NormalizedUserName).HasMaxLength(50); e.Property(x => x.FullName).HasMaxLength(200);
            e.Property(x => x.JobTitle).HasMaxLength(200); e.Property(x => x.Phone).HasMaxLength(50);
            e.HasIndex(x => x.NormalizedUserName).IsUnique();
            e.HasOne(x => x.Department).WithMany().HasForeignKey(x => x.DepartmentId).OnDelete(keep);
            e.HasOne(x => x.Section).WithMany().HasForeignKey(x => x.SectionId).OnDelete(keep);
            e.HasMany(x => x.Roles).WithOne().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        m.Entity<Role>(e => { e.Property(x => x.Name).HasMaxLength(100); e.Property(x => x.NameAr).HasMaxLength(100); e.HasIndex(x => x.Name).IsUnique(); e.HasMany(x => x.Permissions).WithOne().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Cascade); });
        m.Entity<Permission>(e => { e.HasKey(x => x.Code); e.Property(x => x.Code).HasMaxLength(60); e.HasData(Shared.Permissions.All.Select(c => new Permission { Code = c })); });
        m.Entity<RolePermission>(e => { e.HasKey(x => new { x.RoleId, x.PermissionCode }); e.HasOne(x => x.Permission).WithMany().HasForeignKey(x => x.PermissionCode); });
        m.Entity<UserPhoto>(e => { e.HasKey(x => x.UserId); e.HasOne<User>().WithOne().HasForeignKey<UserPhoto>(x => x.UserId).OnDelete(DeleteBehavior.Cascade); });
        m.Entity<UserRole>(e => { e.HasKey(x => new { x.UserId, x.RoleId }); e.HasOne(x => x.Role).WithMany().HasForeignKey(x => x.RoleId).OnDelete(keep); });
        m.Entity<PermissionOverride>(e =>
        {
            e.ToTable(t => t.HasCheckConstraint("CK_PermissionOverrides_Target", "(\"DepartmentId\" IS NULL) <> (\"UserId\" IS NULL)"));
            e.HasOne<Permission>().WithMany().HasForeignKey(x => x.PermissionCode);
            e.HasOne<Department>().WithMany().HasForeignKey(x => x.DepartmentId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.DepartmentId, x.UserId, x.PermissionCode }).IsUnique().AreNullsDistinct(false);
        });
        m.Entity<Session>(e => { e.Property(x => x.TokenHash).HasMaxLength(64); e.Property(x => x.Machine).HasMaxLength(100); e.Property(x => x.ClientVersion).HasMaxLength(40); e.HasIndex(x => x.TokenHash).IsUnique(); e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(keep); });

        m.Entity<Transaction>(e =>
        {
            e.Property(x => x.Number).HasMaxLength(20); e.Property(x => x.BookNumber).HasMaxLength(100); e.Property(x => x.Title).HasMaxLength(300); e.Property(x => x.Version).IsRowVersion();
            e.HasIndex(x => x.Number).IsUnique(); e.HasIndex(x => new { x.DepartmentId, x.Status }); e.HasIndex(x => x.CreatedAt); e.HasIndex(x => x.UpdatedAt);
            e.HasIndex(x => x.SearchText).HasMethod("gin").HasOperators("gin_trgm_ops");
            e.HasOne(x => x.Department).WithMany().HasForeignKey(x => x.DepartmentId).OnDelete(keep);
            e.HasOne(x => x.CreatedBy).WithMany().HasForeignKey(x => x.CreatedById).OnDelete(keep);
            e.HasMany(x => x.Participants).WithOne().HasForeignKey(x => x.TransactionId).OnDelete(keep);
            e.HasMany(x => x.Tasks).WithOne(x => x.Transaction).HasForeignKey(x => x.TransactionId).OnDelete(keep);
            e.HasMany(x => x.Notes).WithOne(x => x.Transaction).HasForeignKey(x => x.TransactionId).OnDelete(keep);
            e.HasMany(x => x.Files).WithOne(x => x.Transaction).HasForeignKey(x => x.TransactionId).OnDelete(keep);
        });
        m.Entity<TransactionParticipant>(e =>
        {
            e.ToTable(t => t.HasCheckConstraint("CK_TransactionParticipants_Target", "(\"DepartmentId\" IS NULL) <> (\"UserId\" IS NULL)"));
            e.HasOne(x => x.Department).WithMany().HasForeignKey(x => x.DepartmentId).OnDelete(keep);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(keep);
            e.HasIndex(x => new { x.TransactionId, x.DepartmentId, x.UserId }).IsUnique().AreNullsDistinct(false);
        });
        m.Entity<TransactionNote>(e => { e.Property(x => x.Id).ValueGeneratedNever(); e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(keep); e.HasOne<WorkTask>().WithMany().HasForeignKey(x => x.TaskId).OnDelete(keep); });
        m.Entity<NumberSequence>(e => { e.HasKey(x => x.Year); e.Property(x => x.Year).ValueGeneratedNever(); });

        m.Entity<WorkflowTemplate>(e => { e.Property(x => x.Name).HasMaxLength(200); e.HasOne(x => x.Department).WithMany().HasForeignKey(x => x.DepartmentId).OnDelete(keep); e.HasMany(x => x.Steps).WithOne().HasForeignKey(x => x.TemplateId).OnDelete(DeleteBehavior.Cascade); });
        m.Entity<WorkflowStep>(e => { e.Property(x => x.Title).HasMaxLength(300); e.HasOne(x => x.Department).WithMany().HasForeignKey(x => x.DepartmentId).OnDelete(keep); e.HasOne(x => x.Section).WithMany().HasForeignKey(x => x.SectionId).OnDelete(keep); });
        m.Entity<WorkTask>(e =>
        {
            e.ToTable("Tasks"); e.Property(x => x.Id).ValueGeneratedNever(); e.Property(x => x.Title).HasMaxLength(300); e.Property(x => x.Version).IsRowVersion();
            e.HasIndex(x => new { x.ToDepartmentId, x.Status }); e.HasIndex(x => new { x.FromDepartmentId, x.Status }); e.HasIndex(x => x.AssignedToId); e.HasIndex(x => x.RunId); e.HasIndex(x => x.DueAt);
            e.HasOne(x => x.FromDepartment).WithMany().HasForeignKey(x => x.FromDepartmentId).OnDelete(keep);
            e.HasOne(x => x.ToDepartment).WithMany().HasForeignKey(x => x.ToDepartmentId).OnDelete(keep);
            e.HasOne(x => x.ToSection).WithMany().HasForeignKey(x => x.ToSectionId).OnDelete(keep);
            e.HasOne(x => x.CreatedBy).WithMany().HasForeignKey(x => x.CreatedById).OnDelete(keep);
            e.HasOne(x => x.AssignedTo).WithMany().HasForeignKey(x => x.AssignedToId).OnDelete(keep);
            e.HasOne(x => x.ReceivedBy).WithMany().HasForeignKey(x => x.ReceivedById).OnDelete(keep);
            e.HasMany(x => x.Assignments).WithOne().HasForeignKey(x => x.TaskId).OnDelete(keep);
        });
        m.Entity<TaskAssignment>(e => { e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(keep); e.HasOne<User>().WithMany().HasForeignKey(x => x.AssignedById).OnDelete(keep); });

        m.Entity<TransactionFolder>(e => { e.Property(x => x.Id).ValueGeneratedNever(); e.Property(x => x.Name).HasMaxLength(200); e.HasOne<Transaction>().WithMany().HasForeignKey(x => x.TransactionId).OnDelete(keep); e.HasOne<TransactionFolder>().WithMany().HasForeignKey(x => x.ParentId).OnDelete(keep); });
        m.Entity<TransactionFile>(e =>
        {
            e.Property(x => x.Id).ValueGeneratedNever(); e.Property(x => x.Name).HasMaxLength(200); e.Property(x => x.Extension).HasMaxLength(20); e.Property(x => x.Version).IsRowVersion();
            e.HasIndex(x => new { x.TransactionId, x.Extension });
            e.HasOne(x => x.Folder).WithMany().HasForeignKey(x => x.FolderId).OnDelete(keep);
            e.HasOne<WorkTask>().WithMany().HasForeignKey(x => x.TaskId).OnDelete(keep);
            e.HasOne<Department>().WithMany().HasForeignKey(x => x.DepartmentId).OnDelete(keep);
            e.HasOne(x => x.CreatedBy).WithMany().HasForeignKey(x => x.CreatedById).OnDelete(keep);
            e.HasOne(x => x.UpdatedBy).WithMany().HasForeignKey(x => x.UpdatedById).OnDelete(keep);
            e.HasMany(x => x.Versions).WithOne().HasForeignKey(x => x.FileId).OnDelete(keep);
            e.HasMany(x => x.Grants).WithOne().HasForeignKey(x => x.FileId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Lock).WithOne().HasForeignKey<FileLock>(x => x.FileId).OnDelete(DeleteBehavior.Cascade);
        });
        m.Entity<FileGrant>(e =>
        {
            e.ToTable(t => t.HasCheckConstraint("CK_FileGrants_Target", "(\"DepartmentId\" IS NULL) <> (\"UserId\" IS NULL)"));
            e.HasOne<Department>().WithMany().HasForeignKey(x => x.DepartmentId).OnDelete(keep); e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(keep);
        });
        m.Entity<FileVersion>(e => { e.Property(x => x.Id).ValueGeneratedNever(); e.Property(x => x.Sha256).HasMaxLength(64); e.Property(x => x.StoragePath).HasMaxLength(400); e.HasIndex(x => new { x.FileId, x.Number }).IsUnique(); e.HasOne(x => x.UploadedBy).WithMany().HasForeignKey(x => x.UploadedById).OnDelete(keep); });
        m.Entity<FileLock>(e => { e.HasKey(x => x.FileId); e.Property(x => x.Machine).HasMaxLength(100); e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(keep); });

        m.Entity<Conversation>(e =>
        {
            e.Property(x => x.Id).ValueGeneratedNever(); e.Property(x => x.Title).HasMaxLength(200); e.Property(x => x.UniqueKey).HasMaxLength(100); e.HasIndex(x => x.UniqueKey).IsUnique();
            e.HasOne(x => x.Transaction).WithMany().HasForeignKey(x => x.TransactionId).OnDelete(keep);
            e.HasOne(x => x.DepartmentA).WithMany().HasForeignKey(x => x.DepartmentAId).OnDelete(keep); e.HasOne(x => x.DepartmentB).WithMany().HasForeignKey(x => x.DepartmentBId).OnDelete(keep);
            e.HasMany(x => x.Members).WithOne().HasForeignKey(x => x.ConversationId).OnDelete(keep); e.HasMany(x => x.Messages).WithOne(x => x.Conversation).HasForeignKey(x => x.ConversationId).OnDelete(keep);
        });
        m.Entity<ConversationMember>(e => { e.HasKey(x => new { x.ConversationId, x.UserId }); e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(keep); });
        m.Entity<Message>(e => { e.Property(x => x.Id).ValueGeneratedNever(); e.HasIndex(x => new { x.ConversationId, x.SentAt }); e.HasOne(x => x.Sender).WithMany().HasForeignKey(x => x.SenderId).OnDelete(keep); e.HasMany(x => x.Attachments).WithOne().HasForeignKey(x => x.MessageId).OnDelete(keep); });
        m.Entity<Attachment>(e => { e.Property(x => x.Id).ValueGeneratedNever(); e.Property(x => x.Name).HasMaxLength(200); e.Property(x => x.Sha256).HasMaxLength(64); e.Property(x => x.StoragePath).HasMaxLength(400); e.HasOne<Conversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(keep); e.HasOne<User>().WithMany().HasForeignKey(x => x.UploadedById).OnDelete(keep); });

        m.Entity<Notification>(e =>
        {
            e.Property(x => x.Subject).HasMaxLength(300); e.Property(x => x.DedupKey).HasMaxLength(150); e.HasIndex(x => x.DedupKey).IsUnique(); e.HasIndex(x => new { x.UserId, x.ReadAt, x.CreatedAt });
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        // No foreign keys: the log stands on its own and must accept entries about things that no longer exist.
        m.Entity<AuditLog>(e => { e.Property(x => x.UserName).HasMaxLength(100); e.Property(x => x.Action).HasMaxLength(60); e.Property(x => x.Machine).HasMaxLength(100); e.HasIndex(x => x.At); e.HasIndex(x => x.TransactionId); e.HasIndex(x => x.UserId); });
        m.Entity<SystemSetting>(e => { e.HasKey(x => x.Key); e.Property(x => x.Key).HasMaxLength(100); });
        m.Entity<BackupLog>(e => e.HasIndex(x => x.StartedAt));
    }

    public async Task LockTransactionAsync(Guid transactionId) =>
        await Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"Transactions\" WHERE \"Id\" = {transactionId} FOR UPDATE");

    public async Task<int> NextNumberAsync(int year) => (await Database.SqlQuery<int>(
        $"INSERT INTO \"NumberSequences\" (\"Year\", \"LastValue\") VALUES ({year}, 1) ON CONFLICT (\"Year\") DO UPDATE SET \"LastValue\" = \"NumberSequences\".\"LastValue\" + 1 RETURNING \"LastValue\" AS \"Value\"").ToListAsync())[0];
}

/// <summary>Used only by "dotnet ef migrations add"; it never connects.</summary>
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=localhost;Database=design").Options);
}

public static class DatabaseSetup
{
    /// <summary>Applies pending migrations and seeds the default roles into an empty database.</summary>
    public static async Task MigrateAsync(AppDbContext db)
    {
        await db.Database.MigrateAsync();
        if (await db.Roles.AnyAsync()) return;
        foreach (var (name, ar, codes) in Permissions.DefaultRoles)
        {
            var role = new Role { Name = name, NameAr = ar, IsSystem = name == Permissions.AdministratorRole };
            role.Permissions = codes.Select(c => new RolePermission { RoleId = role.Id, PermissionCode = c }).ToList();
            db.Roles.Add(role);
        }
        await db.SaveChangesAsync();
    }
}
