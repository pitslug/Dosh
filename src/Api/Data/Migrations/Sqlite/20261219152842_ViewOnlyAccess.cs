using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Budgeting.Api.Data.Migrations.Sqlite
{
    /// <summary>
    /// View only, per budget (docs/SPEC.md 4.39). Edited by hand: everyone who has a budget when this runs could edit it, so the
    /// column is added true (scaffolded false), and <c>Down</c> removes the view-only rows first.
    /// </summary>
    public partial class ViewOnlyAccess : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "CanEdit",
                table: "InviteBudgets",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "CanEdit",
                table: "BudgetAccess",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Without the column every row reads as full access, so going back would turn viewers into editors.
            migrationBuilder.Sql("DELETE FROM \"InviteBudgets\" WHERE NOT \"CanEdit\";");
            migrationBuilder.Sql("DELETE FROM \"BudgetAccess\" WHERE NOT \"CanEdit\";");

            migrationBuilder.DropColumn(
                name: "CanEdit",
                table: "InviteBudgets");

            migrationBuilder.DropColumn(
                name: "CanEdit",
                table: "BudgetAccess");
        }
    }
}
