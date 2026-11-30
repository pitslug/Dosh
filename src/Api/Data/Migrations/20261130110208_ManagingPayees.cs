using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Budgeting.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ManagingPayees : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Edited by hand (docs/SPEC.md 4.12), in this order: create PayeeNames; give every existing payee one name row, its
            // own, from its name and normalised name; then drop the old index and column. Postgres only: sqlite (tests) builds
            // the schema from the model.
            migrationBuilder.CreateTable(
                name: "PayeeNames",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BudgetId = table.Column<Guid>(type: "uuid", nullable: false),
                    PayeeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    NormalisedName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PayeeNames", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PayeeNames_Budgets_BudgetId",
                        column: x => x.BudgetId,
                        principalTable: "Budgets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PayeeNames_Payees_PayeeId",
                        column: x => x.PayeeId,
                        principalTable: "Payees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PayeeNames_BudgetId",
                table: "PayeeNames",
                column: "BudgetId");

            migrationBuilder.CreateIndex(
                name: "IX_PayeeNames_BudgetId_NormalisedName",
                table: "PayeeNames",
                columns: new[] { "BudgetId", "NormalisedName" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PayeeNames_PayeeId",
                table: "PayeeNames",
                column: "PayeeId");

            migrationBuilder.Sql("""
                INSERT INTO "PayeeNames" ("Id", "BudgetId", "PayeeId", "Name", "NormalisedName")
                SELECT gen_random_uuid(), "BudgetId", "Id", "Name", "NormalisedName" FROM "Payees";
                """);

            migrationBuilder.DropIndex(
                name: "IX_Payees_BudgetId_NormalisedName",
                table: "Payees");

            migrationBuilder.DropColumn(
                name: "NormalisedName",
                table: "Payees");

            migrationBuilder.AddColumn<int>(
                name: "Revision",
                table: "Payees",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Edited by hand: the column is filled again from each payee's own name row (the name row whose name is the
            // payee's) before the unique index is re-created and the names are dropped. Other names are lost. A payee with no
            // own name row stops the migration with a clear error, and the migration's transaction leaves everything as it was:
            // no normalised name is ever worked out in SQL, which would not equal the app's own rule.
            migrationBuilder.DropColumn(
                name: "Revision",
                table: "Payees");

            migrationBuilder.AddColumn<string>(
                name: "NormalisedName",
                table: "Payees",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.Sql("""
                UPDATE "Payees" p SET "NormalisedName" = n."NormalisedName"
                FROM "PayeeNames" n WHERE n."PayeeId" = p."Id" AND n."Name" = p."Name";
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM "Payees" WHERE "NormalisedName" = '') THEN
                        RAISE EXCEPTION 'ManagingPayees cannot be undone: % payee(s) have no own name row (a name row whose name is the payee''s name), so their normalised name cannot be restored. Nothing was changed.',
                            (SELECT count(*) FROM "Payees" WHERE "NormalisedName" = '');
                    END IF;
                END
                $$;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Payees_BudgetId_NormalisedName",
                table: "Payees",
                columns: new[] { "BudgetId", "NormalisedName" },
                unique: true);

            migrationBuilder.DropTable(
                name: "PayeeNames");
        }
    }
}
