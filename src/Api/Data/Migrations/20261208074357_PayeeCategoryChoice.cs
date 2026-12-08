using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Budgeting.Api.Data.Migrations
{
    /// <summary>
    /// The per-payee category choice (docs/SPEC.md 4.12, "The payee's category"): drops the stored category
    /// (<c>Payees.LastCategoryId</c>), whatever it held, and adds <c>CategoryChoice</c>, every existing payee taking
    /// <c>MostUsed</c>. No rule decides what is dropped: the whole column goes. One-way in effect: Down puts the column back
    /// empty, so back up before upgrading (docs/DEPLOY.md, "Things to know").
    /// </summary>
    public partial class PayeeCategoryChoice : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Payees_Categories_LastCategoryId",
                table: "Payees");

            migrationBuilder.DropIndex(
                name: "IX_Payees_LastCategoryId",
                table: "Payees");

            migrationBuilder.DropColumn(
                name: "LastCategoryId",
                table: "Payees");

            migrationBuilder.AddColumn<string>(
                name: "CategoryChoice",
                table: "Payees",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "MostUsed");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CategoryChoice",
                table: "Payees");

            migrationBuilder.AddColumn<Guid>(
                name: "LastCategoryId",
                table: "Payees",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Payees_LastCategoryId",
                table: "Payees",
                column: "LastCategoryId");

            migrationBuilder.AddForeignKey(
                name: "FK_Payees_Categories_LastCategoryId",
                table: "Payees",
                column: "LastCategoryId",
                principalTable: "Categories",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }
    }
}
