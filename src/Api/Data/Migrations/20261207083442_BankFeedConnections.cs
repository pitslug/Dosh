using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Budgeting.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class BankFeedConnections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "BankConnections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BudgetId = table.Column<Guid>(type: "uuid", nullable: false),
                    GrantId = table.Column<string>(type: "character varying(36)", maxLength: 36, nullable: true),
                    ClientId = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    DpopThumbprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    RefreshTokenProtected = table.Column<string>(type: "text", nullable: false),
                    State = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    StateSince = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    TroubleSince = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Institutions = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    ConsentHandle = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ConsentReturnTo = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BankConnections", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BankConnections_Budgets_BudgetId",
                        column: x => x.BudgetId,
                        principalTable: "Budgets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "BankFeedStarts",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    BudgetId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReturnTo = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    CodeVerifier = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Nonce = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BankFeedStarts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BankFeedStarts_Budgets_BudgetId",
                        column: x => x.BudgetId,
                        principalTable: "Budgets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "BankLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BudgetId = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    BankAccountId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    BankAccountName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    MaskedNumber = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Institution = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    StartDate = table.Column<DateOnly>(type: "date", nullable: false),
                    State = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    NewestPostedDate = table.Column<DateOnly>(type: "date", nullable: true),
                    LastPullAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    BankCurrentCents = table.Column<long>(type: "bigint", nullable: true),
                    BankAvailableCents = table.Column<long>(type: "bigint", nullable: true),
                    BankLimitCents = table.Column<long>(type: "bigint", nullable: true),
                    BalanceReadAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    BalanceUnavailable = table.Column<bool>(type: "boolean", nullable: false),
                    LinkedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BankLinks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BankLinks_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_BankLinks_BankConnections_ConnectionId",
                        column: x => x.ConnectionId,
                        principalTable: "BankConnections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_BankLinks_Budgets_BudgetId",
                        column: x => x.BudgetId,
                        principalTable: "Budgets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BankConnections_BudgetId",
                table: "BankConnections",
                column: "BudgetId");

            migrationBuilder.CreateIndex(
                name: "IX_BankConnections_BudgetId_GrantId",
                table: "BankConnections",
                columns: new[] { "BudgetId", "GrantId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BankConnections_ConsentHandle",
                table: "BankConnections",
                column: "ConsentHandle",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BankFeedStarts_BudgetId",
                table: "BankFeedStarts",
                column: "BudgetId");

            migrationBuilder.CreateIndex(
                name: "IX_BankLinks_AccountId",
                table: "BankLinks",
                column: "AccountId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BankLinks_BudgetId",
                table: "BankLinks",
                column: "BudgetId");

            migrationBuilder.CreateIndex(
                name: "IX_BankLinks_ConnectionId_BankAccountId",
                table: "BankLinks",
                columns: new[] { "ConnectionId", "BankAccountId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BankFeedStarts");

            migrationBuilder.DropTable(
                name: "BankLinks");

            migrationBuilder.DropTable(
                name: "BankConnections");
        }
    }
}
