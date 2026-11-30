using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Budgeting.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ImportFoundations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ImportHash",
                table: "Transactions",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Revision",
                table: "Transactions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "ExternalId",
                table: "CategoryGroups",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ExternalId",
                table: "Categories",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ImportSource",
                table: "Budgets",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ImportSourceId",
                table: "Budgets",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ExternalId",
                table: "Accounts",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_CategoryGroups_BudgetId_ExternalId",
                table: "CategoryGroups",
                columns: new[] { "BudgetId", "ExternalId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Categories_BudgetId_ExternalId",
                table: "Categories",
                columns: new[] { "BudgetId", "ExternalId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Accounts_BudgetId_ExternalId",
                table: "Accounts",
                columns: new[] { "BudgetId", "ExternalId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_CategoryGroups_BudgetId_ExternalId",
                table: "CategoryGroups");

            migrationBuilder.DropIndex(
                name: "IX_Categories_BudgetId_ExternalId",
                table: "Categories");

            migrationBuilder.DropIndex(
                name: "IX_Accounts_BudgetId_ExternalId",
                table: "Accounts");

            migrationBuilder.DropColumn(
                name: "ImportHash",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "Revision",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "ExternalId",
                table: "CategoryGroups");

            migrationBuilder.DropColumn(
                name: "ExternalId",
                table: "Categories");

            migrationBuilder.DropColumn(
                name: "ImportSource",
                table: "Budgets");

            migrationBuilder.DropColumn(
                name: "ImportSourceId",
                table: "Budgets");

            migrationBuilder.DropColumn(
                name: "ExternalId",
                table: "Accounts");
        }
    }
}
