using System.Data;
using System.Globalization;
using Budgeting.Api.Accounts;
using Budgeting.Api.Budget;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Engine;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Valuations;

public sealed record ValuationView(Guid Id, DateOnly Date, long AmountCents);

/// <summary>One row of the history: its change and growth a year from the next older row, both null on the oldest.</summary>
public sealed record ValuationHistoryRow(Guid Id, DateOnly Date, long AmountCents, long? ChangeCents, int? GrowthBp);

public sealed record ValuationYearAgo(DateOnly Date, long ValueCents);

/// <summary>A tracking account's valuations as a history (docs/SPEC.md 4.29, "The read").</summary>
public sealed record ValuationHistory(
    long ValueCents,
    DateOnly? LatestDate,
    ValuationYearAgo? YearAgo,
    long? YearChangeCents,
    int? GrowthBp,
    DateOnly? GrowthSince,
    List<ValuationHistoryRow> Valuations);

/// <summary>The add's body, and the PATCH's (read through <see cref="PatchBody"/>: a field left out stays as stored).</summary>
public sealed record ValuationInput(DateOnly? Date, long? AmountCents);

public sealed class ValuationsFeature : IFeature
{
    public void AddServices(IServiceCollection services, IConfiguration configuration) =>
        services.AddScoped<ValuationService>();

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
    }

    public void MapBudgetEndpoints(RouteGroupBuilder budget)
    {
        var group = budget.MapGroup("").AddEndpointFilter<ApiErrorFilter>();
        group.MapGet("/accounts/{id:guid}/valuations", (Guid id, ValuationService valuations) => valuations.HistoryAsync(id));
        group.MapPost("/accounts/{id:guid}/valuations", (Guid id, ValuationInput input, ValuationService valuations) => valuations.AddAsync(id, input));
        group.MapPatch("/valuations/{id:guid}", async (Guid id, HttpRequest request, ValuationService valuations) =>
            await valuations.EditAsync(id, await PatchBody.ReadAsync<ValuationInput>(request)));
        group.MapDelete("/valuations/{id:guid}", async (Guid id, ValuationService valuations) =>
        {
            await valuations.DeleteAsync(id);
            return Results.NoContent();
        });
    }
}

/// <summary>
/// A tracking account's value over time (docs/SPEC.md 4.8 and 4.29). Only tracking accounts hold valuations, the last one is
/// never deleted, because the latest valuation is the account's balance, and an account has at most one valuation a day: an
/// add or an edit checks that and saves in one serialisable transaction. There is no unique index, so data stored before the
/// rule may still hold two on one day; reads keep the greatest-id tie-break for those (<see cref="AccountBalances.Latest"/>).
/// </summary>
public sealed class ValuationService(AppDbContext db, TimeProvider time)
{
    public const string DateTakenCode = "valuation_date_taken";
    /// <summary>The page marks the date box on this code (docs/SPEC.md 4.29).</summary>
    public const string AfterTodayCode = "valuation_date_after_today";
    /// <summary>The page marks the value box on this code (docs/SPEC.md 4.29).</summary>
    public const string BelowZeroCode = "valuation_below_zero";
    public const string BelowNothingText = "A value cannot be below $0.00.";
    public const string AfterTodayText = "A valuation cannot be dated after today.";

    /// <summary>"There is already a valuation on 31 Mar 2026. Edit that one instead."</summary>
    public static string DateTakenText(DateOnly date) =>
        $"There is already a valuation on {date.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}. Edit that one instead.";

    /// <summary>The history: every figure is the server's, the client works none of them out (docs/SPEC.md 4.29).</summary>
    public async Task<ValuationHistory> HistoryAsync(Guid accountId)
    {
        await RequireTrackingAsync(accountId);
        var stored = await db.Set<Valuation>().AsNoTracking().Where(v => v.AccountId == accountId).ToListAsync();
        var newestFirst = stored.OrderByDescending(v => v.Date).ThenByDescending(v => v.Id).ToList();

        var rows = new List<ValuationHistoryRow>(newestFirst.Count);
        for (var i = 0; i < newestFirst.Count; i++)
        {
            var v = newestFirst[i];
            var older = i + 1 < newestFirst.Count ? newestFirst[i + 1] : null;
            rows.Add(new ValuationHistoryRow(v.Id, v.Date, v.AmountCents,
                older is null ? null : v.AmountCents - older.AmountCents,
                older is null ? null : Growth.AnnualRateBp(older.AmountCents, v.AmountCents, older.Date, v.Date)));
        }

        var today = Today();
        var latest = AccountBalances.Latest(stored, today);
        var yearAgoDay = today.AddYears(-1);
        var then = AccountBalances.Latest(stored, yearAgoDay);
        var value = latest?.AmountCents ?? 0;
        var oldest = newestFirst.Count > 1 ? newestFirst[^1] : null;
        var growth = oldest is null || latest is null ? null : Growth.AnnualRateBp(oldest.AmountCents, latest.AmountCents, oldest.Date, latest.Date);

        return new ValuationHistory(
            value,
            latest?.Date,
            then is null ? null : new ValuationYearAgo(yearAgoDay, then.AmountCents),
            then is null ? null : value - then.AmountCents,
            growth,
            growth is null ? null : oldest!.Date,
            rows);
    }

    public async Task<ValuationView> AddAsync(Guid accountId, ValuationInput input)
    {
        var date = CheckDate(input.Date ?? throw ApiProblem.BadInput("date is required."));
        var amount = CheckAmount(input.AmountCents ?? throw ApiProblem.BadInput("amountCents is required."));
        return await OneADayAsync(date, async () =>
        {
            await RequireTrackingAsync(accountId);
            await RequireDateFreeAsync(accountId, date, self: null);
            var valuation = new Valuation { AccountId = accountId, Date = date, AmountCents = amount };
            db.Add(valuation);
            await db.SaveChangesAsync();
            return View(valuation);
        });
    }

    /// <summary>
    /// Changes a valuation's date or amount in place; a field left out stays as stored. Moving it onto a date that has another
    /// is refused; one that keeps its own date is never refused for a twin stored before the rule.
    /// </summary>
    public async Task<ValuationView> EditAsync(Guid id, PatchBody<ValuationInput> body)
    {
        var input = body.Value;
        DateOnly? newDate = body.Has("date") ? CheckDate(input.Date ?? throw ApiProblem.BadInput("date cannot be empty.")) : null;
        long? newAmount = body.Has("amountCents") ? CheckAmount(input.AmountCents ?? throw ApiProblem.BadInput("amountCents cannot be empty.")) : null;
        // The words of a clash name the date the edit would leave it on; a clash on an amount-only edit names its own date.
        DateOnly? clashDate = newDate;
        return await OneADayAsync(() => clashDate, async () =>
        {
            var valuation = await db.Set<Valuation>().FirstOrDefaultAsync(v => v.Id == id)
                ?? throw ApiProblem.NotFound($"There is no valuation with id {id}.");
            clashDate ??= valuation.Date;
            if (newDate is DateOnly date && date != valuation.Date)
            {
                await RequireDateFreeAsync(valuation.AccountId, date, self: valuation.Id);
                valuation.Date = date;
            }
            if (newAmount is long amount) valuation.AmountCents = amount;
            await db.SaveChangesAsync();
            return View(valuation);
        });
    }

    /// <summary>
    /// Deletes a valuation unless it is the account's only one. The check and the save run in the one-a-day serialisable
    /// transaction, so two deletes at once cannot leave an account with none.
    /// </summary>
    public Task DeleteAsync(Guid id) => OneADayAsync(() => null, async () =>
    {
        var valuation = await db.Set<Valuation>().FindAsync(id) ?? throw ApiProblem.NotFound($"There is no valuation with id {id}.");
        if (!await db.Set<Valuation>().AnyAsync(v => v.AccountId == valuation.AccountId && v.Id != id))
            throw ApiProblem.Conflict("This is the account's only valuation, and its value comes from it. Add another before deleting this one.");
        db.Remove(valuation);
        await db.SaveChangesAsync();
        return true;
    });

    private Task<T> OneADayAsync<T>(DateOnly date, Func<Task<T>> work) => OneADayAsync(() => date, work);

    /// <summary>
    /// Runs the one-a-day check and the save in one serialisable transaction. A serialisation clash is tried once more, from
    /// a cleared change tracker; a second one is answered as the date being taken (docs/SPEC.md 4.29).
    /// </summary>
    private async Task<T> OneADayAsync<T>(Func<DateOnly?> date, Func<Task<T>> work)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
                var result = await work();
                await transaction.CommitAsync();
                return result;
            }
            catch (Exception busy) when (Budgeting.Api.Budget.BudgetService.IsDatabaseBusy(busy))
            {
                // A lock wait that ran out is not another person's change: never retried, never worded as one (docs/SPEC.md 4.33).
                throw ApiProblem.DatabaseBusy();
            }
            catch (Exception e) when (BudgetService.IsSerialisationClash(e))
            {
                db.ChangeTracker.Clear();
                if (attempt == 2)
                    throw date() is DateOnly taken
                        ? ApiProblem.Conflict(DateTakenText(taken), DateTakenCode)
                        : ApiProblem.Conflict("This change clashed with another change made at the same time. Nothing was saved; try again.");
            }
        }
    }

    private async Task RequireDateFreeAsync(Guid accountId, DateOnly date, Guid? self)
    {
        if (await db.Set<Valuation>().AnyAsync(v => v.AccountId == accountId && v.Date == date && v.Id != self))
            throw ApiProblem.Conflict(DateTakenText(date), DateTakenCode);
    }

    private DateOnly CheckDate(DateOnly date) => CheckDate(date, "date", Today());

    private static long CheckAmount(long cents) => CheckAmount(cents, "The value");

    /// <summary>A valuation's date: within <see cref="DateBounds"/> (naming <paramref name="field"/>) and not after today.</summary>
    public static DateOnly CheckDate(DateOnly date, string field, DateOnly today)
    {
        DateBounds.Check(date, field);
        return date > today ? throw ApiProblem.BadInput(AfterTodayText, AfterTodayCode) : date;
    }

    /// <summary>A valuation's amount: within <see cref="AmountBounds"/> (naming <paramref name="subject"/>) and 0 or more.</summary>
    public static long CheckAmount(long cents, string subject)
    {
        AmountBounds.Require(cents, subject);
        return cents < 0 ? throw ApiProblem.BadInput(BelowNothingText, BelowZeroCode) : cents;
    }

    private async Task RequireTrackingAsync(Guid accountId)
    {
        var account = await db.Set<Account>().FindAsync(accountId) ?? throw ApiProblem.NotFound($"There is no account with id {accountId}.");
        if (account.Group != AccountGroup.Tracking)
            throw ApiProblem.Conflict($"{account.Name} is not a tracking account. Only tracking accounts hold valuations.");
    }

    private DateOnly Today() => Scheduled.Clock.Today(time);

    private static ValuationView View(Valuation v) => new(v.Id, v.Date, v.AmountCents);
}
