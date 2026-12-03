using Microsoft.EntityFrameworkCore.Migrations;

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

            migrationBuilder.AddColumn<long>(
                name: "Sequence",
                table: "AllocationChanges",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            // Rows recorded before the sequence existed are numbered 1, 2, ... per category and month in the order the list
            // showed them (the clock's ticks, then id), so every list reads as it did and the unique index holds.
            migrationBuilder.Sql("""
                UPDATE "AllocationChanges" AS c SET "Sequence" = n.rn
                FROM (SELECT "Id", ROW_NUMBER() OVER (PARTITION BY "CategoryId", "Month" ORDER BY "AtTicks", "Id") AS rn
                      FROM "AllocationChanges") AS n
                WHERE c."Id" = n."Id";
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
                name: "Sequence",
                table: "AllocationChanges");

            migrationBuilder.CreateIndex(
                name: "IX_AllocationChanges_CategoryId_Month_AtTicks",
                table: "AllocationChanges",
                columns: new[] { "CategoryId", "Month", "AtTicks" });
        }
    }
}
