using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Budgeting.Api.Data.Migrations
{
    /// <summary>
    /// A loan's next repayment has one holder at a time (docs/SPEC.md 4.8, 5 December 2026): the need by a date its payment
    /// category shows, or, with none shown, the loan's terms. The terms' next-due date becomes the nullable <c>OwnNextDue</c>;
    /// nothing is cleared here, because only the app can tell whether a stored need by a date can be read. The start-up step
    /// (<c>LoanRepaymentBackfill.HandDatesToNeeds</c>) takes the date off a loan whose category shows a readable one. Back up first.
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
        }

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
