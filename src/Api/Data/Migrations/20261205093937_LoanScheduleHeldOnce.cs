using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Budgeting.Api.Data.Migrations
{
    /// <summary>
    /// A loan's next repayment has one holder at a time (docs/SPEC.md 4.8, 5 December 2026): the need by a date its payment
    /// category shows, or, with none shown, the loan's terms. The terms' next-due date becomes the nullable <c>OwnNextDue</c>
    /// and is cleared only on loans whose payment category shows a need by a date (a bill row and no <c>Need</c> row); every
    /// other loan keeps its date. Back up first.
    /// </summary>
    public partial class LoanScheduleHeldOnce : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "NextDue",
                table: "LoanTerms",
                newName: "OwnNextDue");

            migrationBuilder.AlterColumn<DateOnly>(
                name: "OwnNextDue",
                table: "LoanTerms",
                type: "date",
                nullable: true,
                oldClrType: typeof(DateOnly),
                oldType: "date");

            migrationBuilder.Sql(ClearSql);
        }

        /// <summary>
        /// Clears the date on every loan whose payment category shows a need by a date: a bill row and no <c>Need</c> row (a
        /// <c>Need</c> row wins, as every read shows it). That need holds the schedule now. A loan with a weekly, fortnightly
        /// or monthly need, with no need, or still waiting for the backfill keeps its date on its terms.
        /// </summary>
        public const string ClearSql = """
            UPDATE "LoanTerms" SET "OwnNextDue" = NULL
            WHERE EXISTS (
                SELECT 1 FROM "Accounts" a
                WHERE a."Id" = "LoanTerms"."AccountId" AND a."PaymentCategoryId" IS NOT NULL
                  AND EXISTS (SELECT 1 FROM "ScheduledItems" s WHERE s."CategoryId" = a."PaymentCategoryId" AND s."Kind" = 'Bill')
                  AND NOT EXISTS (SELECT 1 FROM "Needs" n WHERE n."CategoryId" = a."PaymentCategoryId"));
            """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Approximate (docs/SPEC.md 4.9, "Loans"): the old column needs a date on every loan. Where the need by a date
            // held it, the need's start date is put back (one of its dates, as the old stored date was, not moved on); a loan
            // with neither gets today.
            migrationBuilder.Sql("""
                UPDATE "LoanTerms" t SET "OwnNextDue" = s."StartDate"
                FROM "Accounts" a JOIN "ScheduledItems" s ON s."CategoryId" = a."PaymentCategoryId" AND s."Kind" = 'Bill'
                WHERE a."Id" = t."AccountId" AND t."OwnNextDue" IS NULL;
                UPDATE "LoanTerms" SET "OwnNextDue" = CURRENT_DATE WHERE "OwnNextDue" IS NULL;
                """);

            migrationBuilder.AlterColumn<DateOnly>(
                name: "OwnNextDue",
                table: "LoanTerms",
                type: "date",
                nullable: false,
                oldClrType: typeof(DateOnly),
                oldType: "date",
                oldNullable: true);

            migrationBuilder.RenameColumn(
                name: "OwnNextDue",
                table: "LoanTerms",
                newName: "NextDue");
        }
    }
}
