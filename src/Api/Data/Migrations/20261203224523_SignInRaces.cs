using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Budgeting.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class SignInRaces : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "InviteEpoch",
                table: "Users",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "PasswordRevision",
                table: "Users",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "CreatorEpoch",
                table: "Invites",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // The sign-in settings version row always exists, so every write to it is one conditional update and two
            // first writers can never both insert it. A database that has saved settings already has it and keeps it.
            // SignInStartup seeds it too, for a database built from the model (sqlite) rather than by migrations. Down
            // leaves the row: version 0 is what a missing row read as before.
            var id = migrationBuilder.ActiveProvider == "Npgsql.EntityFrameworkCore.PostgreSQL"
                ? "'5e771265-0000-4000-8000-000000000001'::uuid"
                : "'5E771265-0000-4000-8000-000000000001'";
            migrationBuilder.Sql(
                @"INSERT INTO ""Settings"" (""Id"", ""Key"", ""Value"") SELECT " + id + @", 'auth.settings_version', '0'
WHERE NOT EXISTS (SELECT 1 FROM ""Settings"" WHERE ""Key"" = 'auth.settings_version');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "InviteEpoch",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "PasswordRevision",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "CreatorEpoch",
                table: "Invites");
        }
    }
}
