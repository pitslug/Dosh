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
            budget.MonthAsync(BudgetQuery.Month(month), BudgetQuery.Scale(scale), BudgetQuery.Mode(mode)));

        group.MapPut("/budget/{month}/categories/{id:guid}", async (string month, Guid id, string? scale, string? mode, AllocationInput input, BudgetService budget,
            UndoJournal journal) =>
        {
            var m = BudgetQuery.Month(month);
            var (s, md) = (BudgetQuery.Scale(scale), BudgetQuery.Mode(mode));
            await budget.SetAllocationAsync(m, id, input);
            return await budget.MonthAsync(m, s, md) with { UndoStepId = journal.LastStepId };
        });

        group.MapPost("/budget/{month}/moves", async (string month, string? scale, string? mode, MoveInput input, BudgetService budget, UndoJournal journal) =>
        {
            var m = BudgetQuery.Month(month);
            var (s, md) = (BudgetQuery.Scale(scale), BudgetQuery.Mode(mode));
            await budget.MoveAsync(m, input);
            return await budget.MonthAsync(m, s, md) with { UndoStepId = journal.LastStepId };
        });

        group.MapPost("/budget/{month}/fund-underfunded", async (string month, string? scale, string? mode,
            [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FundUnderfundedInput? input, BudgetService budget, UndoJournal journal) =>
        {
            var m = BudgetQuery.Month(month);
            var (s, md) = (BudgetQuery.Scale(scale), BudgetQuery.Mode(mode));
            var (total, funded, leftShort, sourceShort) = await budget.FundUnderfundedAsync(m, input);
            return new FundUnderfundedResult(total, funded, leftShort, await budget.MonthAsync(m, s, md), journal.LastStepId, sourceShort);
        });

        group.MapPost("/budget/{month}/fund-period", async (string month, string? mode, FundPeriodInput input, BudgetService budget, UndoJournal journal) =>
        {
            var m = BudgetQuery.Month(month);
            var md = BudgetQuery.Mode(mode);
            var (total, parts, scale) = await budget.FundPeriodAsync(m, input);
            var step = parts.Count == 0 ? null : journal.LastStepId;
            return new FundPeriodResult(total, parts, await budget.MonthAsync(m, scale, md), step);
        });

        group.MapGet("/budget/{month}/runway", (string month, string? scale, BudgetService budget) =>
            budget.RunwayAsync(BudgetQuery.Month(month), BudgetQuery.Scale(scale)));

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
        var rows = await db.Set<Transaction>().AsNoTracking().Where(t => t.CategoryId == categoryId).ToListAsync();
        var payeeIds = rows.Where(r => r.PayeeId is not null).Select(r => r.PayeeId!.Value).Distinct().ToList();
        var payees = await db.Set<Payee>().Where(p => payeeIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name);
        // On sqlite DateTimeOffset is sorted in memory, never in SQL.
        return rows.OrderByDescending(t => t.Date).ThenByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id).Take(take)
            .Select(t => new CategoryTransactionView(t.Id, t.BudgetId, t.Date, t.PayeeId is Guid p ? payees.GetValueOrDefault(p) : null, t.AmountCents, t.AccountId))
            .ToList();
    }
}

/// <summary>Reads the budget's path and query values, refusing anything else with a 400.</summary>
public static class BudgetQuery
{
    public static YearMonth Month(string text) =>
        YearMonth.TryParse(text, out var month) ? DateBounds.CheckMonth(month) : throw ApiProblem.BadInput($"'{text}' is not a month written yyyy-MM.");

    public static Scale Scale(string? text) => text?.ToLowerInvariant() switch
    {
        null or "" or "month" => Engine.Needs.Scale.Month,
        "week" => Engine.Needs.Scale.Week,
        "fortnight" => Engine.Needs.Scale.Fortnight,
        "year" => Engine.Needs.Scale.Year,
        _ => throw ApiProblem.BadInput("scale must be week, fortnight, month or year."),
    };

    public static BudgetMode Mode(string? text) => text?.ToLowerInvariant() switch
    {
        null or "" or "now" => BudgetMode.Now,
        "plan" => BudgetMode.Plan,
        _ => throw ApiProblem.BadInput("mode must be now or plan."),
    };
}
