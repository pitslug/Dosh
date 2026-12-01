using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Budgeting.Api.Data.Migrations
{
    /// <summary>
    /// Data only, no schema change (owner, 1 December 2026): closing a card or loan now hides its payment category, so the
    /// payment categories of accounts closed before this rule are hidden once, in every budget. Nothing else changes. Unlike
    /// a close, this does not look at what the category holds this month (SQL cannot work that out); one that holds money
    /// stays in the budget's totals and can be shown again from Budget settings, since its account is closed.
    /// </summary>
    public partial class HidePaymentCategoriesOfClosedAccounts : Migration
    {
        /// <summary>The statement, valid on Postgres and on sqlite; public so the sqlite tests can run it against the model's schema.</summary>
        public const string Sql = """
            UPDATE "Categories" SET "IsHidden" = TRUE
            WHERE "IsHidden" = FALSE
              AND "Id" IN (SELECT "PaymentCategoryId" FROM "Accounts" WHERE "IsClosed" = TRUE AND "PaymentCategoryId" IS NOT NULL);
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(Sql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // One-way: which of these categories were hidden before the upgrade is not recorded.
        }
    }
}
