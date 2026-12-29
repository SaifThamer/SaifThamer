using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dms.Data.Migrations
{
    /// <inheritdoc />
    public partial class PerformanceIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_transactions_open",
                table: "transactions",
                column: "owner_unit_id",
                filter: "completed_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_referral_recipients_open",
                table: "referral_recipients",
                column: "unit_id",
                filter: "finished_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_books_created_at",
                table: "books",
                column: "created_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_transactions_open",
                table: "transactions");

            migrationBuilder.DropIndex(
                name: "ix_referral_recipients_open",
                table: "referral_recipients");

            migrationBuilder.DropIndex(
                name: "ix_books_created_at",
                table: "books");
        }
    }
}
