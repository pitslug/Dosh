using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Payees;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Transactions;
using Budgeting.Api.Undo;
using Budgeting.Engine;
using Budgeting.Engine.Needs;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Budget;

public sealed class BudgetFeature : IFeature
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddDefaultClock();
        services.AddScoped<BudgetSnapshotLoader>();
        services.AddScoped<BudgetService>();
        services.AddScoped<AllocationLog>();
        services.AddScoped<AllocationMoves>();
    }

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
    }

    public void MapBudgetEndpoints(RouteGroupBuilder budget)
    {
        var group = budget.MapGroup("").AddEndpointFilter<ApiErrorFilter>();

        group.MapGet("/budget/{month}", (string month, string? scale, string? mode, BudgetService budget) =>
        {
            var m = BudgetQuery.Month(month);
            BudgetQuery.ReadScale(scale);
            return budget.MonthAsync(m, BudgetQuery.Mode(mode));
        });

        group.MapPut("/budget/{month}/categories/{id:guid}", async (string month, Guid id, string? scale, string? mode, AllocationInput input, BudgetService budget,
            UndoJournal journal) =>
        {
            var m = BudgetQuery.Month(month);
            BudgetQuery.ReadScale(scale);
            var md = BudgetQuery.Mode(mode);
            await budget.SetAllocationAsync(m, id, input);
            return await budget.MonthAsync(m, md) with { UndoStepId = journal.LastStepId };
        });

        group.MapPut("/budget/{month}/categories/{id:guid}/snooze", async (string month, Guid id, string? scale, string? mode, SnoozeInput input, BudgetService budget) =>
        {
            var m = BudgetQuery.Month(month);
            BudgetQuery.ReadScale(scale);
            var md = BudgetQuery.Mode(mode);
            await budget.SnoozeAsync(m, id, input);
            return await budget.MonthAsync(m, md);
        });

        group.MapPost("/budget/{month}/moves", async (string month, string? scale, string? mode, MoveInput input, BudgetService budget, UndoJournal journal) =>
        {
            var m = BudgetQuery.Month(month);
            BudgetQuery.ReadScale(scale);
            var md = BudgetQuery.Mode(mode);
            await budget.MoveAsync(m, input);
            return await budget.MonthAsync(m, md) with { UndoStepId = journal.LastStepId };
        });

        group.MapPost("/budget/{month}/hide", async (string month, string? scale, string? mode, HideInput input, BudgetService budget, UndoJournal journal) =>
        {
            var m = BudgetQuery.Month(month);
            BudgetQuery.ReadScale(scale);
            var md = BudgetQuery.Mode(mode);
            var (returned, later) = await budget.HideAsync(m, input);
            return new HideResult(returned, later, await budget.MonthAsync(m, md), journal.LastStepId);
        });

        group.MapPost("/budget/{month}/hide-group", async (string month, string? scale, string? mode, HideGroupInput input, BudgetService budget, UndoJournal journal) =>
        {
            var m = BudgetQuery.Month(month);
            BudgetQuery.ReadScale(scale);
            var md = BudgetQuery.Mode(mode);
            var (returned, later, hidden) = await budget.HideGroupAsync(m, input);
            return new HideGroupResult(returned, later, hidden, await budget.MonthAsync(m, md), journal.LastStepId);
        });

        group.MapPost("/budget/{month}/fund-underfunded", async (string month, string? scale, string? mode,
            [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FundUnderfundedInput? input, BudgetService budget, UndoJournal journal) =>
        {
            var m = BudgetQuery.Month(month);
            BudgetQuery.ReadScale(scale);
            var md = BudgetQuery.Mode(mode);
            var (total, funded, leftShort, sourceShort) = await budget.FundUnderfundedAsync(m, input);
            return new FundUnderfundedResult(total, funded, leftShort, await budget.MonthAsync(m, md), journal.LastStepId, sourceShort);
        });

        group.MapPost("/budget/{month}/fund-until-pay", async (string month, string? mode,
            [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FundUntilPayInput? input, BudgetService budget, UndoJournal journal) =>
        {
            var m = BudgetQuery.Month(month);
            var md = BudgetQuery.Mode(mode);
            var (through, plan) = await budget.FundUntilPayAsync(m, input);
            var parts = plan.FundedParts.Select(p => new FundUntilPayPart(p.CategoryId, p.Month.ToString(), p.AmountCents)).ToList();
            var step = parts.Count == 0 ? null : journal.LastStepId;
            // The month as the table reads it, as fund a period answers (owner, 3 December 2026).
            return new FundUntilPayResult(plan.TotalCents, through, plan.Funded, plan.LeftShort, parts, await budget.MonthAsync(m, md), step);
        });

        group.MapPost("/budget/{month}/fund-period", async (string month, string? mode, FundPeriodInput input, BudgetService budget, UndoJournal journal) =>
        {
            var m = BudgetQuery.Month(month);
            var md = BudgetQuery.Mode(mode);
            var (total, parts) = await budget.FundPeriodAsync(m, input);
            var step = parts.Count == 0 ? null : journal.LastStepId;
            // The month as the table reads it, whatever period was funded (owner, 3 December 2026).
            return new FundPeriodResult(total, parts, await budget.MonthAsync(m, md), step);
        });

        group.MapGet("/budget/{month}/runway", (string month, string? scale, BudgetService budget) =>
            budget.RunwayAsync(BudgetQuery.Month(month), BudgetQuery.RunwayScale(scale)));

        group.MapGet("/budget/{month}/categories/{id:guid}/moves", (string month, Guid id, AllocationMoves moves) =>
            moves.ReadAsync(BudgetQuery.Month(month), id));

        group.MapGet("/categories/{id:guid}/transactions", (Guid id, int? limit, AppDbContext db) => CategoryTransactionsAsync(db, id, limit));
    }

    /// <summary>The most recent transactions and split lines in a category, newest first (default 5, at most 50).</summary>
    private static async Task<List<CategoryTransactionView>> CategoryTransactionsAsync(AppDbContext db, Guid categoryId, int? limit)
    {
        if (!await db.Set<Category>().AnyAsync(c => c.Id == categoryId))
            throw ApiProblem.NotFound($"There is no category with id {categoryId}.");
        var take = Math.Clamp(limit ?? 5, 1, 50);
        // The date of the take-th newest row, by date alone (a date sorts in SQL on both databases): every row the answer can
        // hold is on or after it, so only those are read, never the category's whole history.
        var inCategory = db.Set<Transaction>().AsNoTracking().Where(t => t.CategoryId == categoryId);
        var from = await inCategory.OrderByDescending(t => t.Date).Select(t => (DateOnly?)t.Date).Skip(take - 1).FirstOrDefaultAsync();
        var rows = from is DateOnly earliest ? await inCategory.Where(t => t.Date >= earliest).ToListAsync() : await inCategory.ToListAsync();
        // On sqlite DateTimeOffset is sorted in memory, never in SQL.
        var newest = rows.OrderByDescending(t => t.Date).ThenByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id).Take(take).ToList();
        var payeeIds = newest.Where(r => r.PayeeId is not null).Select(r => r.PayeeId!.Value).Distinct().ToList();
        var payees = await db.Set<Payee>().Where(p => payeeIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name);
        return newest
            .Select(t => new CategoryTransactionView(t.Id, t.BudgetId, t.Date, t.PayeeId is Guid p ? payees.GetValueOrDefault(p) : null, t.AmountCents, t.AccountId))
            .ToList();
    }
}

/// <summary>Reads the budget's path and query values, refusing anything else with a 400.</summary>
public static class BudgetQuery
{
    public static YearMonth Month(string text) =>
        YearMonth.TryParse(text, out var month) ? DateBounds.CheckMonth(month) : throw ApiProblem.BadInput($"'{text}' is not a month written yyyy-MM.");

    /// <summary>
    /// Checks the scale of the budget read and of the month the allocation writes answer with: the month only (the table,
    /// owner, 3 December 2026; the week went with the Runway's Plan read, 21 December 2026). Anything else is refused.
    /// </summary>
    public static void ReadScale(string? text)
    {
        if (text?.ToLowerInvariant() is not (null or "" or "month")) throw ApiProblem.BadInput(ReadScaleWords);
    }

    /// <summary>The refusal of any scale but the month on the budget read and the writes that answer with it.</summary>
    public const string ReadScaleWords = "scale must be month.";

    /// <summary>The Runway's own scale.</summary>
    public static Scale RunwayScale(string? text) => text?.ToLowerInvariant() switch
    {
        null or "" or "month" => Engine.Needs.Scale.Month,
        "week" => Engine.Needs.Scale.Week,
        "fortnight" => Engine.Needs.Scale.Fortnight,
        "year" => Engine.Needs.Scale.Year,
        _ => throw ApiProblem.BadInput("scale must be week, fortnight, month or year."),
    };

    /// <summary>The period fund a period adds through (its body's <c>scale</c>): the week, the fortnight or the month.</summary>
    public static Scale PeriodScale(string? text) => text?.ToLowerInvariant() switch
    {
        null or "" => throw ApiProblem.BadInput("scale is required: week, fortnight or month."),
        "month" => Engine.Needs.Scale.Month,
        "week" => Engine.Needs.Scale.Week,
        "fortnight" => Engine.Needs.Scale.Fortnight,
        _ => throw ApiProblem.BadInput("scale must be week, fortnight or month."),
    };

    public static BudgetMode Mode(string? text) => text?.ToLowerInvariant() switch
    {
        null or "" or "now" => BudgetMode.Now,
        "plan" => BudgetMode.Plan,
        _ => throw ApiProblem.BadInput("mode must be now or plan."),
    };
}
