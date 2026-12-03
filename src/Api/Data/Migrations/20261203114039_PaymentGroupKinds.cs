using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Budgeting.Api.Data.Migrations
{
    /// <summary>
    /// Payment groups are found by a system kind, never by name (docs/SPEC.md 4.9): a nullable <c>SystemKind</c> on
    /// <c>CategoryGroups</c>. Existing groups are marked once by the names the app gave them ("Credit card payments",
    /// "Loan repayments"): in each budget, of the groups with that exact name, the one with the lowest sort order (then
    /// id). A group the owner renamed before this change is not marked; the old code had already made a new one with the
    /// name, which is. Down drops the column.
    /// </summary>
    public partial class PaymentGroupKinds : Migration
    {
        /// <summary>The marking statement, valid on Postgres and on sqlite; public so the sqlite tests can run it against the model's schema.</summary>
        public const string MarkSql = """
            UPDATE "CategoryGroups" SET "SystemKind" = 'CardPayments'
            WHERE "Name" = 'Credit card payments' AND "SystemKind" IS NULL
              AND NOT EXISTS (
                SELECT 1 FROM "CategoryGroups" AS k
                WHERE k."BudgetId" = "CategoryGroups"."BudgetId" AND k."Name" = 'Credit card payments' AND k."Id" <> "CategoryGroups"."Id"
                  AND (k."SortOrder" < "CategoryGroups"."SortOrder" OR (k."SortOrder" = "CategoryGroups"."SortOrder" AND k."Id" < "CategoryGroups"."Id")));
            UPDATE "CategoryGroups" SET "SystemKind" = 'LoanPayments'
            WHERE "Name" = 'Loan repayments' AND "SystemKind" IS NULL
              AND NOT EXISTS (
                SELECT 1 FROM "CategoryGroups" AS k
                WHERE k."BudgetId" = "CategoryGroups"."BudgetId" AND k."Name" = 'Loan repayments' AND k."Id" <> "CategoryGroups"."Id"
                  AND (k."SortOrder" < "CategoryGroups"."SortOrder" OR (k."SortOrder" = "CategoryGroups"."SortOrder" AND k."Id" < "CategoryGroups"."Id")));
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SystemKind",
                table: "CategoryGroups",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.Sql(MarkSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SystemKind",
                table: "CategoryGroups");
        }
    }
}
