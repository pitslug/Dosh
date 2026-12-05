using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Engine.Needs;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Scheduled;

public sealed record ScheduledItemInput(
    ScheduledKind? Kind,
    string? Name,
    long? AmountCents,
    Guid? CategoryId,
    DateOnly? StartDate,
    ScheduleDto? Schedule,
    bool? IsActive,
    NeedMode? Mode);

public sealed record ScheduledItemView(
    Guid Id,
    Guid BudgetId,
    ScheduledKind Kind,
    string Name,
    long AmountCents,
    Guid? CategoryId,
    DateOnly StartDate,
    ScheduleDto Schedule,
    bool IsActive,
    NeedMode? Mode,
    DateOnly? NextDue);

public sealed record SchedulePreviewInput(DateOnly? StartDate, ScheduleDto? Schedule, int? Count);

public sealed record SchedulePreview(IReadOnlyList<DateOnly> Dates);

/// <summary>The next dates of a schedule being set up, from the engine, so the client never re-implements recurrence.</summary>
public static class SchedulePreviewer
{
    public const int DefaultCount = 6;
    public const int MaxCount = 24;

    /// <summary>The first <c>count</c> occurrences on or after the start date (default 6, clamped to 1 to 24). Reads no data.</summary>
    public static SchedulePreview Preview(SchedulePreviewInput input)
    {
        var start = DateBounds.Check(input.StartDate ?? throw ApiProblem.BadInput("startDate is required."), "startDate");
        var item = new ScheduledItem { Name = "preview", StartDate = start };
        ScheduleMapping.Apply(item, input.Schedule);
        // A one-off reads as one only in its whole shape (StoredShapes): its date as its start, a save-from month (its dates do not
        // depend on which), no offset and no weekend rule. The dates are still counted from the start date sent.
        if (item.Pattern == SchedulePatternKind.Once && item.Anchor is { } date)
        {
            if (item.OffsetDays != 0 || item.WeekendRule != Budgeting.Engine.Scheduling.WeekendRule.None) throw ApiProblem.BadInput(ScheduledRules.OneOffTakesNoRule);
            item.StartDate = date;
            item.SaveFrom = new DateOnly(date.Year, date.Month, 1);
        }
        var count = Math.Clamp(input.Count ?? DefaultCount, 1, MaxCount);
        // Apply checked the schedule, so it reads.
        var schedule = ScheduleMapping.TryToEngine(item) ?? throw new InvalidOperationException("A schedule Apply accepted could not be read.");
        return new SchedulePreview(schedule.Occurrences(start, DateOnly.MaxValue).Take(count).ToList());
    }
}

/// <summary>
/// Adds, edits, lists and deletes needs by a date (bills) and pays (SPEC 4.3). None of it touches a transaction. A write runs
/// in the need write's serialisable transaction and under its rules (<see cref="OneNeed"/>), so this door and
/// <c>PUT /categories/{id}/need</c> cannot leave a category with two needs. A need by a date is named after its category
/// when read; its stored name is never shown.
/// </summary>
public sealed class ScheduledItemService(AppDbContext db, TimeProvider clock, ILoggerFactory loggers)
{
    /// <summary>Every stored item, but one holding a word the app does not know, which is left out and logged by type and id (<see cref="StoredShapes"/>).</summary>
    public async Task<List<ScheduledItemView>> ListAsync()
    {
        var items = StoredShapes.Readable(await db.Set<ScheduledItem>().AsNoTracking().ToListAsync(), loggers.CreateLogger(Logging.AppEvents.BudgetCategory));
        var names = await CategoryNamesAsync();
        var today = clock.Today();
        return items
            .Select(i => View(i, today, names))
            .OrderBy(i => i.Kind).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.Id)
            .ToList();
    }

    public Task<ScheduledItemView> CreateAsync(ScheduledItemInput input) => OneNeed.SerialisableAsync(db, () => CreateInTransactionAsync(input));

    private async Task<ScheduledItemView> CreateInTransactionAsync(ScheduledItemInput input)
    {
        var item = new ScheduledItem
        {
            Kind = input.Kind ?? throw ApiProblem.BadInput("kind is required: bill or pay."),
            Name = RequireName(input.Name),
            AmountCents = input.AmountCents ?? throw ApiProblem.BadInput("amountCents is required."),
            CategoryId = input.CategoryId,
            StartDate = input.StartDate ?? throw ApiProblem.BadInput("startDate is required: the first occurrence that counts."),
            IsActive = input.IsActive ?? true,
        };
        if (item.Kind == ScheduledKind.Pay && input.Mode is not null) throw NoModeOnPay();
        item.Mode = item.Kind == ScheduledKind.Bill ? RequireMode(input.Mode ?? NeedMode.TopUp) : NeedMode.TopUp;
        RefuseOneOff(input.Schedule);
        ScheduleMapping.Apply(item, input.Schedule);
        await CheckAsync(item);
        // On a loan's payment category the next repayment changes holder with the need by a date (OneNeed.KeepOneLoanDate).
        var loanDate = await OneNeed.HoldLoanDateAsync(db, item.CategoryId);
        db.Add(item);
        await loanDate.SettleAsync(db, clock.Today());
        await db.SaveChangesAsync();
        return await GetAsync(item.Id);
    }

    public Task<ScheduledItemView> UpdateAsync(Guid id, PatchBody<ScheduledItemInput> patch) => OneNeed.SerialisableAsync(db, () => UpdateInTransactionAsync(id, patch));

    private async Task<ScheduledItemView> UpdateInTransactionAsync(Guid id, PatchBody<ScheduledItemInput> patch)
    {
        var item = await FindAsync(id);
        var input = patch.Value;
        // The category it leaves and the one it joins: on a loan's payment category the next repayment changes holder with
        // the need by a date (OneNeed.KeepOneLoanDate).
        var loanDate = await OneNeed.HoldLoanDateAsync(db, item.CategoryId, patch.Has("categoryId") ? input.CategoryId : null);
        if (patch.Has("kind"))
        {
            var kind = input.Kind ?? throw ApiProblem.BadInput("kind cannot be empty.");
            // A pay stores top up and shows no mode; a bill made from a pay starts top up unless the patch says otherwise.
            if (kind != item.Kind) item.Mode = NeedMode.TopUp;
            item.Kind = kind;
        }
        if (patch.Has("mode"))
        {
            if (item.Kind == ScheduledKind.Pay)
            {
                if (input.Mode is not null) throw NoModeOnPay();
            }
            else
            {
                item.Mode = RequireMode(input.Mode ?? throw ApiProblem.BadInput("mode cannot be empty: topUp or setAside."));
            }
        }
        if (patch.Has("name")) item.Name = RequireName(input.Name);
        if (patch.Has("amountCents")) item.AmountCents = input.AmountCents ?? throw ApiProblem.BadInput("amountCents cannot be empty.");
        if (patch.Has("categoryId")) item.CategoryId = input.CategoryId;
        if (patch.Has("startDate")) item.StartDate = input.StartDate ?? throw ApiProblem.BadInput("startDate cannot be empty.");
        if (patch.Has("isActive")) item.SetActiveByOwner(input.IsActive ?? throw ApiProblem.BadInput("isActive cannot be empty."));
        if (patch.Has("schedule"))
        {
            // A new pattern clears a stored one-off's save-from month (ScheduleMapping.Apply).
            RefuseOneOff(input.Schedule);
            ScheduleMapping.Apply(item, input.Schedule);
        }
        await CheckAsync(item);
        await loanDate.SettleAsync(db, clock.Today());
        await db.SaveChangesAsync();
        return await GetAsync(item.Id);
    }

    /// <summary>Deletes the item. No transaction is touched: none is ever linked to it.</summary>
    /// <remarks>
    /// In the need write's serialisable transaction too, so a delete and a need write on the same row cannot interleave: the
    /// later one is a 409 rather than a write over a row the other has removed or changed.
    /// </remarks>
    public Task DeleteAsync(Guid id) => OneNeed.SerialisableAsync(db, async () =>
    {
        var item = await FindAsync(id);
        // A loan's need by a date hands its next date to the loan's terms (OneNeed.KeepOneLoanDate).
        var loanDate = await OneNeed.HoldLoanDateAsync(db, item.CategoryId);
        db.Remove(item);
        await loanDate.SettleAsync(db, clock.Today());
        await db.SaveChangesAsync();
        return true;
    });

    private async Task<ScheduledItemView> GetAsync(Guid id) =>
        View(await db.Set<ScheduledItem>().AsNoTracking().SingleAsync(i => i.Id == id), clock.Today(), await CategoryNamesAsync());

    private Task<Dictionary<Guid, string>> CategoryNamesAsync() =>
        db.Set<Category>().AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name);

    private async Task CheckAsync(ScheduledItem item)
    {
        DateBounds.Check(item.StartDate, "startDate");
        if (item.AmountCents < 0)
            throw ApiProblem.BadInput("amountCents cannot be negative. A need by a date is money out and a pay money in by its kind.");
        // Bounded as a need's amount is, so one absurd figure cannot make the engine's checked arithmetic throw on every read.
        if (item.AmountCents > Import.ImportPlanner.MaxCents) throw ApiProblem.BadInput(CategoryNeedService.AmountTooLarge);
        if (await ScheduledRules.OneOffRefusalAsync(db, item) is { } oneOff) throw ApiProblem.BadInput(oneOff);
        if (item.Kind == ScheduledKind.Bill)
        {
            var categoryId = item.CategoryId ?? throw ApiProblem.BadInput("A need by a date needs a categoryId: the category whose need it is.");
            await ScheduledRules.RequireBillCategoryAsync(db, categoryId, item.Id);
        }
        else if (item.CategoryId is not null)
        {
            throw ApiProblem.BadInput("A pay takes no category; income goes to Unallocated.");
        }
    }

    /// <summary>A need by a date is named after its category; a pay by its own name.</summary>
    private static ScheduledItemView View(ScheduledItem i, DateOnly today, IReadOnlyDictionary<Guid, string> categoryNames) => new(
        i.Id, i.BudgetId, i.Kind,
        i.Kind == ScheduledKind.Bill && i.CategoryId is Guid categoryId && categoryNames.TryGetValue(categoryId, out var name) ? name : i.Name,
        i.AmountCents, i.CategoryId, i.StartDate, ScheduleMapping.ToDto(i), i.IsActive,
        i.Kind == ScheduledKind.Pay ? null : i.Mode, ScheduledRules.NextDue(i, today));

    /// <summary>The words of this door's refusal of a one-off: one is made only in the need window (docs/SPEC.md 4.9).</summary>
    public const string OneOffInNeedWindow = "A need by a date that does not repeat is set up in its category's need window.";

    /// <summary>This door makes no one-off and turns nothing into one; it may still change a stored one-off's amount or name.</summary>
    private static void RefuseOneOff(ScheduleDto? schedule)
    {
        if (schedule?.Pattern == SchedulePatternKind.Once) throw ApiProblem.BadInput(OneOffInNeedWindow);
    }

    private static ApiProblem NoModeOnPay() => ApiProblem.BadInput("A pay has no mode.");

    private static NeedMode RequireMode(NeedMode mode) =>
        mode is NeedMode.TopUp or NeedMode.SetAside ? mode : throw ApiProblem.BadInput("mode must be topUp or setAside.");

    private async Task<ScheduledItem> FindAsync(Guid id) =>
        await db.Set<ScheduledItem>().FindAsync(id) ?? throw ApiProblem.NotFound($"There is no scheduled item with id {id}.");

    private static string RequireName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? throw ApiProblem.BadInput("A name is required.") : FieldLimits.Check(name.Trim(), FieldLimits.Name, "name")!;
}
