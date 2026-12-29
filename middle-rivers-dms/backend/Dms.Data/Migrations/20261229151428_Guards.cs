using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dms.Data.Migrations
{
    /// <summary>ترقيم المعاملات، وحماية السجلات التاريخية من التعديل والحذف على مستوى قاعدة البيانات.</summary>
    public partial class Guards : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TABLE number_sequences (year int PRIMARY KEY, last_value int NOT NULL);

                CREATE FUNCTION dms_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP = 'DELETE' AND TG_TABLE_NAME = 'transaction_history'
                       AND current_setting('dms.purge_demo', true) = 'on' THEN
                        IF EXISTS (SELECT 1 FROM public.transactions t WHERE t.id = OLD.transaction_id AND t.is_demo) THEN
                            RETURN OLD;
                        END IF;
                    END IF;
                    RAISE EXCEPTION 'append-only table: % on % is not allowed', TG_OP, TG_TABLE_NAME USING ERRCODE = '42501';
                END $$;

                CREATE FUNCTION dms_no_delete() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_TABLE_NAME = 'transactions' AND current_setting('dms.purge_demo', true) = 'on' THEN
                        IF OLD.is_demo THEN RETURN OLD; END IF;
                    END IF;
                    RAISE EXCEPTION 'records in % cannot be deleted', TG_TABLE_NAME USING ERRCODE = '42501';
                END $$;

                CREATE TRIGGER trg_history_append_only BEFORE UPDATE OR DELETE ON transaction_history
                    FOR EACH ROW EXECUTE FUNCTION dms_append_only();
                CREATE TRIGGER trg_history_no_truncate BEFORE TRUNCATE ON transaction_history
                    FOR EACH STATEMENT EXECUTE FUNCTION dms_append_only();
                CREATE TRIGGER trg_audit_append_only BEFORE UPDATE OR DELETE ON audit_logs
                    FOR EACH ROW EXECUTE FUNCTION dms_append_only();
                CREATE TRIGGER trg_audit_no_truncate BEFORE TRUNCATE ON audit_logs
                    FOR EACH STATEMENT EXECUTE FUNCTION dms_append_only();
                CREATE TRIGGER trg_transactions_no_delete BEFORE DELETE ON transactions
                    FOR EACH ROW EXECUTE FUNCTION dms_no_delete();
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER trg_transactions_no_delete ON transactions;
                DROP TRIGGER trg_audit_no_truncate ON audit_logs;
                DROP TRIGGER trg_audit_append_only ON audit_logs;
                DROP TRIGGER trg_history_no_truncate ON transaction_history;
                DROP TRIGGER trg_history_append_only ON transaction_history;
                DROP FUNCTION dms_no_delete();
                DROP FUNCTION dms_append_only();
                DROP TABLE number_sequences;
                """);
        }
    }
}
