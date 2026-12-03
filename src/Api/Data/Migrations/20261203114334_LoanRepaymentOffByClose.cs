using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Budgeting.Api.Data.Migrations
{
    /// <summary>
    /// Reopening a loan switches its repayment back on only if the close switched it off: a new
    /// <c>ScheduledItems.SwitchedOffByClose</c>. Before this change a close always switched the repayment off and a reopen
    /// always on, so the repayment of every loan closed now, if off, is marked as switched off by the close, which keeps
    /// what reopening it does as it was (whether the owner had switched it off first was not recorded). Down drops the column.
    /// </summary>
    public partial class LoanRepaymentOffByClose : Migration
    {
        /// <summary>The marking statement, valid on Postgres and on sqlite; public so the sqlite tests can run it against the model's schema.</summary>
        public const string MarkSql = """
            UPDATE "ScheduledItems" SET "SwitchedOffByClose" = TRUE
            WHERE "Kind" = 'Bill' AND "IsActive" = FALSE
              AND "CategoryId" IN (SELECT "PaymentCategoryId" FROM "Accounts" WHERE "Group" = 'Loan' AND "IsClosed" = TRUE AND "PaymentCategoryId" IS NOT NULL);
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "SwitchedOffByClose",
                table: "ScheduledItems",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.Sql(MarkSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SwitchedOffByClose",
                table: "ScheduledItems");
        }
    }
}
