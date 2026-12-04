using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Budgeting.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class LoanRepaymentNeedMade : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "RepaymentNeedMade",
                table: "LoanTerms",
                type: "boolean",
                nullable: false,
                defaultValue: false);
            // A loan whose payment category holds a need now has had one. The rest are unmarked, so the start-up backfill
            // (LoanRepaymentBackfill) gives them their repayment: a loan saved before repayments were made, or, which cannot
            // be told apart from it in the data, one whose repayment the owner deleted before this migration.
            migrationBuilder.Sql(MarkSql);
        }

        /// <summary>The statement that marks every loan whose payment category has a need now.</summary>
        public const string MarkSql = """
            UPDATE "LoanTerms" SET "RepaymentNeedMade" = TRUE
            WHERE EXISTS (
                SELECT 1 FROM "Accounts" a
                WHERE a."Id" = "LoanTerms"."AccountId" AND a."PaymentCategoryId" IS NOT NULL
                  AND (EXISTS (SELECT 1 FROM "Needs" n WHERE n."CategoryId" = a."PaymentCategoryId")
                    OR EXISTS (SELECT 1 FROM "ScheduledItems" s WHERE s."CategoryId" = a."PaymentCategoryId" AND s."Kind" = 'Bill')));
            """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RepaymentNeedMade",
                table: "LoanTerms");
        }
    }
}
