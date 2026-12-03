using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Budgeting.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class RaceGuards : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AllocationChanges_CategoryId_Month_AtTicks",
                table: "AllocationChanges");

            migrationBuilder.AddColumn<int>(
                name: "Version",
                table: "UndoSteps",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "ItemsVersion",
                table: "Categories",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<long>(
                name: "Sequence",
                table: "AllocationChanges",
                type: "bigint",
                nullable: false)
                .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn);

            // Rows recorded before the sequence existed are numbered in the order the list showed them (the clock's ticks, then
            // id), so every list reads as it did; the identity then continues above the highest, so every later change sorts
            // after them.
            migrationBuilder.Sql("""
                UPDATE "AllocationChanges" AS c SET "Sequence" = n.rn
                FROM (SELECT "Id", ROW_NUMBER() OVER (ORDER BY "AtTicks", "Id") AS rn FROM "AllocationChanges") AS n
                WHERE c."Id" = n."Id";
                SELECT setval(pg_get_serial_sequence('"AllocationChanges"', 'Sequence'),
                    COALESCE((SELECT MAX("Sequence") FROM "AllocationChanges"), 0) + 1, false);
                """);

            migrationBuilder.CreateIndex(
                name: "IX_AllocationChanges_CategoryId_Month_Sequence",
                table: "AllocationChanges",
                columns: new[] { "CategoryId", "Month", "Sequence" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AllocationChanges_CategoryId_Month_Sequence",
                table: "AllocationChanges");

            migrationBuilder.DropColumn(
                name: "Version",
                table: "UndoSteps");

            migrationBuilder.DropColumn(
                name: "ItemsVersion",
                table: "Categories");

            migrationBuilder.DropColumn(
                name: "Sequence",
                table: "AllocationChanges");

            migrationBuilder.CreateIndex(
                name: "IX_AllocationChanges_CategoryId_Month_AtTicks",
                table: "AllocationChanges",
                columns: new[] { "CategoryId", "Month", "AtTicks" });
        }
    }
}
