using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InternalWorkflow.Infrastructure.Migrations
{
    /// <summary>The audit log can only grow. The database enforces it, whatever the application does.</summary>
    public partial class AuditLogAppendOnly : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            CREATE FUNCTION audit_log_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'The audit log cannot be changed or deleted';
            END $$;
            CREATE TRIGGER audit_log_no_change BEFORE UPDATE OR DELETE ON "AuditLogs" FOR EACH ROW EXECUTE FUNCTION audit_log_append_only();
            CREATE TRIGGER audit_log_no_truncate BEFORE TRUNCATE ON "AuditLogs" FOR EACH STATEMENT EXECUTE FUNCTION audit_log_append_only();
            """);

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            DROP TRIGGER audit_log_no_change ON "AuditLogs";
            DROP TRIGGER audit_log_no_truncate ON "AuditLogs";
            DROP FUNCTION audit_log_append_only();
            """);
    }
}
