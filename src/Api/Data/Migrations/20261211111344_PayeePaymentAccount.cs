using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Budgeting.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class PayeePaymentAccount : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "PaymentAccountId",
                table: "Payees",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Payees_PaymentAccountId",
                table: "Payees",
                column: "PaymentAccountId");

            migrationBuilder.AddForeignKey(
                name: "FK_Payees_Accounts_PaymentAccountId",
                table: "Payees",
                column: "PaymentAccountId",
                principalTable: "Accounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Payees_Accounts_PaymentAccountId",
                table: "Payees");

            migrationBuilder.DropIndex(
                name: "IX_Payees_PaymentAccountId",
                table: "Payees");

            migrationBuilder.DropColumn(
                name: "PaymentAccountId",
                table: "Payees");
        }
    }
}
