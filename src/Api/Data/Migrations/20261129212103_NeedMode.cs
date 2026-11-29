using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Budgeting.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class NeedMode : Migration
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
        }
    }
}
