using System.Globalization;
using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;
using BudgetRow = Budgeting.Api.Budgets.Budget;

namespace Budgeting.Api.Auth;

/// <summary>
/// Creates the first user, who is always an admin. Used by <c>/auth/setup</c> and by the first OIDC sign-in.
/// The first budget, named "Budget", is created in the same save.
/// The guard is the unique <c>setup_complete</c> setting: it is inserted in the same database transaction as the
/// user, so of two concurrent attempts only one can commit. The cheap <see cref="IsCompleteAsync"/> check is
/// only for a friendly early answer; correctness never depends on it.
/// </summary>
public sealed class FirstUserSetup(AppDbContext db, SettingsVersionHold hold)
{
    public async Task<bool> IsCompleteAsync(CancellationToken ct = default) =>
        await db.Set<Setting>().AnyAsync(s => s.Key == SettingKeys.SetupComplete, ct)
        || await db.Set<User>().AnyAsync(ct);

    /// <summary>
    /// Inserts <paramref name="user"/> as an admin together with the <c>setup_complete</c> setting.
    /// Returns false, and leaves nothing behind, if setup was already complete.
    /// </summary>
    public async Task<bool> TryCreateFirstAdminAsync(User user, CancellationToken ct = default)
    {
        user.ChangeAdminStanding(isAdmin: true, isDisabled: false); // the first administrator's first term

        DbUpdateException failure;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            db.Add(new Setting { Key = SettingKeys.SetupComplete, Value = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture) });
            db.Add(user);
            // The instance starts with one budget (docs/SPEC.md 4.10), unless an upgraded database already brought one.
            if (!await db.Set<BudgetRow>().AnyAsync(ct)) db.Add(BudgetRow.Create(BudgetRow.FirstBudgetName, DateTimeOffset.UtcNow));
            try
            {
                await hold.SaveAsync(db, ct); // conditional on the settings version when this is a single-sign-on callback
                await tx.CommitAsync(ct);
                return true;
            }
            catch (DbUpdateException ex) when (!Budgeting.Api.Budget.BudgetService.IsDatabaseBusy(ex))
            {
                failure = ex;
                await tx.RollbackAsync(ct);
                db.ChangeTracker.Clear();
            }
        }

        // The insert failed. If that is because the settings moved under a single-sign-on callback, or another attempt
        // completed setup, say so; otherwise it is a real fault.
        if (await hold.MovedAsync(db, ct)) throw new SettingsChangedDuringCallbackException(failure);
        if (await db.Set<Setting>().AnyAsync(s => s.Key == SettingKeys.SetupComplete, ct)) return false;
        throw new InvalidOperationException("Creating the first user failed for a reason other than setup already being complete.", failure);
    }
}
