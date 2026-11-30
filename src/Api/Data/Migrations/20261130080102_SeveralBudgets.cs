using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Budgeting.Api.Data.Migrations
{
    /// <summary>
    /// Several budgets in one instance (docs/SPEC.md 4.10). Scaffolded, then edited by hand so existing data lands in
    /// one budget named "Budget": the tables first; that budget only if the instance has any user or any budget data;
    /// <c>BudgetId</c> added as nullable, filled, then made required with its foreign key and index; the payee index
    /// made per budget; every existing member (not an admin) given access so nobody loses sight of anything; and the
    /// weekday setting moved onto the budget. An instance never set up gets the tables and columns only.
    /// </summary>
    public partial class SeveralBudgets : Migration
    {
        /// <summary>The thirteen budget-data tables.</summary>
        private static readonly string[] BudgetDataTables =
        [
            "Accounts", "LoanTerms", "LoanRates", "Valuations", "Reconciliations", "CategoryGroups", "Categories",
            "Allocations", "Needs", "Payees", "ScheduledItems", "Transactions", "ImportTombstones",
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Budgets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    NormalisedName = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    WeekCountWeekday = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Budgets", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "BudgetAccess",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    BudgetId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BudgetAccess", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BudgetAccess_Budgets_BudgetId",
                        column: x => x.BudgetId,
                        principalTable: "Budgets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_BudgetAccess_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "InviteBudgets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    InviteId = table.Column<Guid>(type: "uuid", nullable: false),
                    BudgetId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InviteBudgets", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InviteBudgets_Budgets_BudgetId",
                        column: x => x.BudgetId,
                        principalTable: "Budgets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_InviteBudgets_Invites_InviteId",
                        column: x => x.InviteId,
                        principalTable: "Invites",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BudgetAccess_BudgetId",
                table: "BudgetAccess",
                column: "BudgetId");

            migrationBuilder.CreateIndex(
                name: "IX_BudgetAccess_UserId_BudgetId",
                table: "BudgetAccess",
                columns: new[] { "UserId", "BudgetId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Budgets_NormalisedName",
                table: "Budgets",
                column: "NormalisedName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InviteBudgets_BudgetId",
                table: "InviteBudgets",
                column: "BudgetId");

            migrationBuilder.CreateIndex(
                name: "IX_InviteBudgets_InviteId_BudgetId",
                table: "InviteBudgets",
                columns: new[] { "InviteId", "BudgetId" },
                unique: true);

            // One budget for everything already here, only if anything is here. The weekday comes from the old
            // setting when it names a day (stored lower-case there, as the enum name on the budget).
            var anyData = string.Join(" OR ", BudgetDataTables.Prepend("Users").Select(t => $"EXISTS (SELECT 1 FROM \"{t}\")"));
            migrationBuilder.Sql($"""
                INSERT INTO "Budgets" ("Id", "Name", "NormalisedName", "WeekCountWeekday", "CreatedAt")
                SELECT gen_random_uuid(), 'Budget', 'BUDGET',
                    COALESCE(
                        (SELECT d.name FROM (VALUES ('Sunday'), ('Monday'), ('Tuesday'), ('Wednesday'), ('Thursday'), ('Friday'), ('Saturday')) AS d(name)
                         WHERE lower(d.name) = (SELECT lower(trim(s."Value")) FROM "Settings" s WHERE s."Key" = 'week_count_weekday')),
                        'Friday'),
                    now()
                WHERE {anyData};
                """);

            foreach (var table in BudgetDataTables)
            {
                migrationBuilder.AddColumn<Guid>(
                    name: "BudgetId",
                    table: table,
                    type: "uuid",
                    nullable: true);

                // There is at most one budget at this point, and there is one whenever this table has rows.
                migrationBuilder.Sql($"UPDATE \"{table}\" SET \"BudgetId\" = (SELECT \"Id\" FROM \"Budgets\" LIMIT 1);");

                migrationBuilder.AlterColumn<Guid>(
                    name: "BudgetId",
                    table: table,
                    type: "uuid",
                    nullable: false,
                    oldClrType: typeof(Guid),
                    oldType: "uuid",
                    oldNullable: true);

                migrationBuilder.CreateIndex(
                    name: $"IX_{table}_BudgetId",
                    table: table,
                    column: "BudgetId");

                migrationBuilder.AddForeignKey(
                    name: $"FK_{table}_Budgets_BudgetId",
                    table: table,
                    column: "BudgetId",
                    principalTable: "Budgets",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            }

            migrationBuilder.DropIndex(
                name: "IX_Payees_NormalisedName",
                table: "Payees");

            migrationBuilder.CreateIndex(
                name: "IX_Payees_BudgetId_NormalisedName",
                table: "Payees",
                columns: new[] { "BudgetId", "NormalisedName" },
                unique: true);

            // Every member, disabled or not, keeps what they can see today. Admins see every budget without a row.
            migrationBuilder.Sql("""
                INSERT INTO "BudgetAccess" ("Id", "UserId", "BudgetId")
                SELECT gen_random_uuid(), u."Id", b."Id"
                FROM "Users" u CROSS JOIN "Budgets" b
                WHERE NOT u."IsAdmin";
                """);

            migrationBuilder.Sql("DELETE FROM \"Settings\" WHERE \"Key\" = 'week_count_weekday';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // One budget can be folded back into the single-budget shape; several cannot.
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF (SELECT count(*) FROM "Budgets") > 1 THEN
                        RAISE EXCEPTION 'This database holds more than one budget, so it cannot be migrated back to a single budget.';
                    END IF;
                END $$;
                """);

            migrationBuilder.Sql("""
                INSERT INTO "Settings" ("Id", "Key", "Value")
                SELECT gen_random_uuid(), 'week_count_weekday', lower("WeekCountWeekday") FROM "Budgets";
                """);

            migrationBuilder.DropIndex(
                name: "IX_Payees_BudgetId_NormalisedName",
                table: "Payees");

            migrationBuilder.CreateIndex(
                name: "IX_Payees_NormalisedName",
                table: "Payees",
                column: "NormalisedName",
                unique: true);

            foreach (var table in BudgetDataTables)
            {
                migrationBuilder.DropForeignKey(
                    name: $"FK_{table}_Budgets_BudgetId",
                    table: table);

                migrationBuilder.DropIndex(
                    name: $"IX_{table}_BudgetId",
                    table: table);

                migrationBuilder.DropColumn(
                    name: "BudgetId",
                    table: table);
            }

            migrationBuilder.DropTable(
                name: "BudgetAccess");

            migrationBuilder.DropTable(
                name: "InviteBudgets");

            migrationBuilder.DropTable(
                name: "Budgets");
        }
    }
}
