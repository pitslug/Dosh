using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Budgeting.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class NeedsByDate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // One-way: dropping the columns drops every link from a transaction to a bill or pay and every item's account.
            migrationBuilder.DropForeignKey(
                name: "FK_ScheduledItems_Accounts_AccountId",
                table: "ScheduledItems");

            migrationBuilder.DropForeignKey(
                name: "FK_Transactions_ScheduledItems_ScheduledItemId",
                table: "Transactions");

            migrationBuilder.DropIndex(
                name: "IX_Transactions_ScheduledItemId",
                table: "Transactions");

            migrationBuilder.DropIndex(
                name: "IX_ScheduledItems_AccountId",
                table: "ScheduledItems");

            migrationBuilder.DropColumn(
                name: "ScheduledDate",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "ScheduledItemId",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "AccountId",
                table: "ScheduledItems");

            migrationBuilder.AddColumn<string>(
                name: "Mode",
                table: "ScheduledItems",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                // Every existing need by a date becomes top up, the carry-over behaviour it had (docs/SPEC.md 4.15).
                defaultValue: "TopUp");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Mode",
                table: "ScheduledItems");

            migrationBuilder.AddColumn<DateOnly>(
                name: "ScheduledDate",
                table: "Transactions",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ScheduledItemId",
                table: "Transactions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "AccountId",
                table: "ScheduledItems",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Transactions_ScheduledItemId",
                table: "Transactions",
                column: "ScheduledItemId");

            migrationBuilder.CreateIndex(
                name: "IX_ScheduledItems_AccountId",
                table: "ScheduledItems",
                column: "AccountId");

            migrationBuilder.AddForeignKey(
                name: "FK_ScheduledItems_Accounts_AccountId",
                table: "ScheduledItems",
                column: "AccountId",
                principalTable: "Accounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Transactions_ScheduledItems_ScheduledItemId",
                table: "Transactions",
                column: "ScheduledItemId",
                principalTable: "ScheduledItems",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
