using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Budgeting.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class NeedModesAndPriority : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsBalancing",
                table: "Transactions",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Mode",
                table: "Needs",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                // Needs that existed before modes keep the default, top up (SPEC 2.2).
                defaultValue: "TopUp");

            migrationBuilder.AddColumn<string>(
                name: "Priority",
                table: "Categories",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                // Categories that existed before priorities are important, the default (SPEC 4.6).
                defaultValue: "Important");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsBalancing",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "Mode",
                table: "Needs");

            migrationBuilder.DropColumn(
                name: "Priority",
                table: "Categories");
        }
    }
}
