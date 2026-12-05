using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Budgeting.Api.Data.Migrations
{
    /// <summary>
    /// A loan's repayment schedule is held only by its repayment need (docs/SPEC.md 4.8, 5 December 2026). The terms' next-due
    /// date becomes <c>PendingNextDue</c>, kept only on loans still waiting for the start-up backfill to make their repayment
    /// from it (<c>RepaymentNeedMade</c> false) and cleared on every other loan. One-way in effect: back up first.
    /// </summary>
    public partial class LoanScheduleHeldOnce : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "NextDue",
                table: "LoanTerms",
                newName: "PendingNextDue");

            migrationBuilder.AlterColumn<DateOnly>(
                name: "PendingNextDue",
                table: "LoanTerms",
                type: "date",
                nullable: true,
                oldClrType: typeof(DateOnly),
                oldType: "date");

            migrationBuilder.Sql(ClearSql);
        }

        /// <summary>
        /// Clears the date on every loan whose payment category has had a need: its repayment need (or the owner's choice to
        /// have none) now holds the schedule. A loan not yet marked keeps it for <c>LoanRepaymentBackfill</c>.
        /// </summary>
        public const string ClearSql = """
            UPDATE "LoanTerms" SET "PendingNextDue" = NULL WHERE "RepaymentNeedMade" = TRUE;
            """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The old column needs a date on every loan: the repayment need's start date where there is one, today otherwise.
            migrationBuilder.Sql("""
                UPDATE "LoanTerms" t SET "PendingNextDue" = s."StartDate"
                FROM "Accounts" a JOIN "ScheduledItems" s ON s."CategoryId" = a."PaymentCategoryId" AND s."Kind" = 'Bill'
                WHERE a."Id" = t."AccountId" AND t."PendingNextDue" IS NULL;
                UPDATE "LoanTerms" SET "PendingNextDue" = CURRENT_DATE WHERE "PendingNextDue" IS NULL;
                """);

            migrationBuilder.AlterColumn<DateOnly>(
                name: "PendingNextDue",
                table: "LoanTerms",
                type: "date",
                nullable: false,
                oldClrType: typeof(DateOnly),
                oldType: "date",
                oldNullable: true);

            migrationBuilder.RenameColumn(
                name: "PendingNextDue",
                table: "LoanTerms",
                newName: "NextDue");
        }
    }
}
