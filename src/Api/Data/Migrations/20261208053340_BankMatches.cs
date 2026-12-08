using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Budgeting.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class BankMatches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "BankMatches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BudgetId = table.Column<Guid>(type: "uuid", nullable: false),
                    TransactionId = table.Column<Guid>(type: "uuid", nullable: false),
                    TypedDate = table.Column<DateOnly>(type: "date", nullable: false),
                    TypedState = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    TypedNeedsApproval = table.Column<bool>(type: "boolean", nullable: false),
                    BankDate = table.Column<DateOnly>(type: "date", nullable: false),
                    BankAmountCents = table.Column<long>(type: "bigint", nullable: false),
                    BankPayeeName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    BankMemo = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    DateMoved = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BankMatches", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BankMatches_Budgets_BudgetId",
                        column: x => x.BudgetId,
                        principalTable: "Budgets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_BankMatches_Transactions_TransactionId",
                        column: x => x.TransactionId,
                        principalTable: "Transactions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BankMatches_BudgetId",
                table: "BankMatches",
                column: "BudgetId");

            migrationBuilder.CreateIndex(
                name: "IX_BankMatches_TransactionId",
                table: "BankMatches",
                column: "TransactionId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BankMatches");
        }
    }
}
