using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Budgeting.Api.Data.Migrations
{
    /// <summary>
    /// One need per category (docs/SPEC.md 4.9, "A category's need"): a unique index on <c>ScheduledItems.CategoryId</c> for
    /// bill rows (a pay has no category). First, by the rules the reads and writes apply: a need by a date on a category
    /// that has a Need row is deleted (the Need row wins); where a category holds several needs by a date, all but one are
    /// deleted (<c>OneNeed.Keep</c>: an active one before an inactive one, then the lowest id in its text form). One-way: the
    /// deleted rows are not kept, so back up first.
    /// </summary>
    public partial class NeedOneWriter : Migration
    {
        /// <summary>
        /// Deletes every need by a date on a category with a Need row, then every one that another for the same category
        /// comes before. Valid on Postgres and on sqlite (a uuid compares as its text does); public so the sqlite tests can
        /// run it against the model's schema.
        /// </summary>
        public const string DedupeSql = """
            DELETE FROM "ScheduledItems"
            WHERE "Kind" = 'Bill' AND "CategoryId" IN (SELECT "CategoryId" FROM "Needs");
            DELETE FROM "ScheduledItems"
            WHERE "Kind" = 'Bill' AND "CategoryId" IS NOT NULL
              AND EXISTS (
                SELECT 1 FROM "ScheduledItems" AS k
                WHERE k."Kind" = 'Bill' AND k."CategoryId" = "ScheduledItems"."CategoryId" AND k."Id" <> "ScheduledItems"."Id"
                  AND (k."IsActive" > "ScheduledItems"."IsActive" OR (k."IsActive" = "ScheduledItems"."IsActive" AND k."Id" < "ScheduledItems"."Id")));
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(DedupeSql);

            migrationBuilder.DropIndex(
                name: "IX_ScheduledItems_CategoryId",
                table: "ScheduledItems");

            migrationBuilder.CreateIndex(
                name: "IX_ScheduledItems_CategoryId",
                table: "ScheduledItems",
                column: "CategoryId",
                unique: true,
                filter: "\"Kind\" = 'Bill'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The index goes back to what it was; the deleted needs by a date do not come back.
            migrationBuilder.DropIndex(
                name: "IX_ScheduledItems_CategoryId",
                table: "ScheduledItems");

            migrationBuilder.CreateIndex(
                name: "IX_ScheduledItems_CategoryId",
                table: "ScheduledItems",
                column: "CategoryId");
        }
    }
}
