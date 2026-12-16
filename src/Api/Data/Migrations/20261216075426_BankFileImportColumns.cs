using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Budgeting.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class BankFileImportColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "FileImportColumns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BudgetId = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    HasHeadings = table.Column<bool>(type: "boolean", nullable: false),
                    DateColumn = table.Column<int>(type: "integer", nullable: false),
                    AmountColumn = table.Column<int>(type: "integer", nullable: true),
                    OutColumn = table.Column<int>(type: "integer", nullable: true),
                    InColumn = table.Column<int>(type: "integer", nullable: true),
                    DescriptionColumn = table.Column<int>(type: "integer", nullable: false),
                    NoteColumn = table.Column<int>(type: "integer", nullable: true),
                    DateOrder = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ReverseAmounts = table.Column<bool>(type: "boolean", nullable: false),
                    Width = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FileImportColumns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FileImportColumns_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FileImportColumns_Budgets_BudgetId",
                        column: x => x.BudgetId,
                        principalTable: "Budgets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FileImportColumns_AccountId",
                table: "FileImportColumns",
                column: "AccountId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FileImportColumns_BudgetId",
                table: "FileImportColumns",
                column: "BudgetId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FileImportColumns");
        }
    }
}
