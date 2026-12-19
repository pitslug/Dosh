namespace Budgeting.Api.Tests.Budgets;

/// <summary>
/// The hand-edited <c>ViewOnlyAccess</c> migration on Postgres (docs/SPEC.md 4.39); sqlite's is tested in
/// <c>MigrationTests</c>. All rows are synthetic.
/// </summary>
public class ViewOnlyAccessMigrationTests
{
    [PostgresFact]
    public async Task Postgres_access_from_before_view_only_can_edit_and_going_back_removes_view_only_rows()
    {
        await using var db = new SeveralBudgetsMigrationTests.ThrowawayDatabase();
        await db.CreateAsync();
        await db.MigrateAsync("BankFileImportColumns");
        Guid user = Guid.NewGuid(), invite = Guid.NewGuid(), shared = Guid.NewGuid(), looked = Guid.NewGuid();
        await db.ExecuteAsync($"""
            INSERT INTO "Users" ("Id", "Username", "NormalisedUsername", "DisplayName", "IsAdmin", "IsDisabled", "CreatedAt", "SessionStamp", "PasswordRevision", "InviteEpoch")
                VALUES ('{user}', 'member.one', 'MEMBER.ONE', 'Member One', FALSE, FALSE, now(), 's1', 0, 0);
            INSERT INTO "Invites" ("Id", "DisplayName", "IsAdmin", "TokenHash", "CreatedAt", "ExpiresAt", "CreatedByUserId", "CreatorEpoch")
                VALUES ('{invite}', 'Member Two', FALSE, '{new string('A', 64)}', now(), now(), '{user}', 0);
            INSERT INTO "Budgets" ("Id", "Name", "NormalisedName", "WeekCountWeekday", "CreatedAt") VALUES
                ('{shared}', 'Shared', 'SHARED', 'Friday', now()), ('{looked}', 'Looked at', 'LOOKED AT', 'Friday', now());
            INSERT INTO "BudgetAccess" ("Id", "UserId", "BudgetId") VALUES ('{Guid.NewGuid()}', '{user}', '{shared}');
            INSERT INTO "InviteBudgets" ("Id", "InviteId", "BudgetId") VALUES ('{Guid.NewGuid()}', '{invite}', '{shared}');
            """);

        await db.MigrateAsync("ViewOnlyAccess");

        foreach (var table in new[] { "BudgetAccess", "InviteBudgets" })
            Assert.True((bool)Assert.Single(await db.QueryAsync($"""SELECT "CanEdit" FROM "{table}" """))[0]!, table);

        await db.ExecuteAsync($"""
            INSERT INTO "BudgetAccess" ("Id", "UserId", "BudgetId", "CanEdit") VALUES ('{Guid.NewGuid()}', '{user}', '{looked}', FALSE);
            INSERT INTO "InviteBudgets" ("Id", "InviteId", "BudgetId", "CanEdit") VALUES ('{Guid.NewGuid()}', '{invite}', '{looked}', FALSE);
            """);
        await db.MigrateAsync("BankFileImportColumns");

        foreach (var table in new[] { "BudgetAccess", "InviteBudgets" })
            Assert.Equal(shared, (Guid)Assert.Single(await db.QueryAsync($"""SELECT "BudgetId" FROM "{table}" """))[0]!);
    }
}
