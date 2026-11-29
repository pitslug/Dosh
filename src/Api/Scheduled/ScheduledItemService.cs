using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Scheduled;

public sealed record ScheduledItemInput(
    ScheduledKind? Kind,
    string? Name,
    long? AmountCents,
    Guid? CategoryId,
    Guid? AccountId,
    DateOnly? StartDate,
    ScheduleDto? Schedule,
    bool? IsActive);

public sealed record ScheduledItemView(
    Guid Id,
    ScheduledKind Kind,
    string Name,
    long AmountCents,
    Guid? CategoryId,
    Guid? AccountId,
    DateOnly StartDate,
    ScheduleDto Schedule,
    bool IsActive,
    DateOnly? NextDue);

/// <summary>Adds, edits, lists and deletes bills and pays (SPEC 4.3).</summary>
public sealed class ScheduledItemService(AppDbContext db, TimeProvider clock)
{
    public async Task<List<ScheduledItemView>> ListAsync()
    {
        var items = await db.Set<ScheduledItem>().AsNoTracking().ToListAsync();
        var settlements = await Settlements.LoadAsync(db);
        var today = clock.Today();
        return items
            .OrderBy(i => i.Kind).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.Id)
            .Select(i => View(i, settlements, today))
            .ToList();
    }

    public async Task<ScheduledItemView> CreateAsync(ScheduledItemInput input)
    {
        var item = new ScheduledItem
        {
            Kind = input.Kind ?? throw ApiProblem.BadInput("kind is required: bill or pay."),
            Name = RequireName(input.Name),
            AmountCents = input.AmountCents ?? throw ApiProblem.BadInput("amountCents is required."),
            CategoryId = input.CategoryId,
            AccountId = input.AccountId,
            StartDate = input.StartDate ?? throw ApiProblem.BadInput("startDate is required: the first occurrence that counts."),
            IsActive = input.IsActive ?? true,
        };
        ScheduleMapping.Apply(item, input.Schedule);
        await CheckAsync(item);
        db.Add(item);
        await db.SaveChangesAsync();
        return await GetAsync(item.Id);
    }

    public async Task<ScheduledItemView> UpdateAsync(Guid id, PatchBody<ScheduledItemInput> patch)
    {
        var item = await FindAsync(id);
        var input = patch.Value;
        if (patch.Has("kind")) item.Kind = input.Kind ?? throw ApiProblem.BadInput("kind cannot be empty.");
        if (patch.Has("name")) item.Name = RequireName(input.Name);
        if (patch.Has("amountCents")) item.AmountCents = input.AmountCents ?? throw ApiProblem.BadInput("amountCents cannot be empty.");
        if (patch.Has("categoryId")) item.CategoryId = input.CategoryId;
        if (patch.Has("accountId")) item.AccountId = input.AccountId;
        if (patch.Has("startDate")) item.StartDate = input.StartDate ?? throw ApiProblem.BadInput("startDate cannot be empty.");
        if (patch.Has("isActive")) item.IsActive = input.IsActive ?? throw ApiProblem.BadInput("isActive cannot be empty.");
        if (patch.Has("schedule")) ScheduleMapping.Apply(item, input.Schedule);
        await CheckAsync(item);
        await db.SaveChangesAsync();
        return await GetAsync(item.Id);
    }

    /// <summary>
    /// Deletes the item and unlinks the transactions that settled it, in one save. Refused while any of those
    /// transactions is reconciled, since reconciled rows do not change; set <c>isActive: false</c> instead.
    /// </summary>
    public async Task DeleteAsync(Guid id)
    {
        var item = await FindAsync(id);
        var linked = await db.Set<Transaction>().Where(t => t.ScheduledItemId == id).ToListAsync();
        if (linked.Any(t => t.State == TransactionState.Reconciled))
            throw ApiProblem.Conflict($"{item.Name} has reconciled transactions linked to it. Set it inactive instead of deleting it.");
        foreach (var row in linked)
        {
            row.ScheduledItemId = null;
            row.ScheduledDate = null;
        }
        db.Remove(item);
        await db.SaveChangesAsync();
    }

    private async Task<ScheduledItemView> GetAsync(Guid id)
    {
        var item = await db.Set<ScheduledItem>().AsNoTracking().SingleAsync(i => i.Id == id);
        var settlements = Settlements.From(await db.Set<Transaction>().AsNoTracking().Where(t => t.ScheduledItemId == id).ToListAsync());
        return View(item, settlements, clock.Today());
    }

    private async Task CheckAsync(ScheduledItem item)
    {
        if (item.AmountCents < 0)
            throw ApiProblem.BadInput("amountCents cannot be negative. A bill is money out and a pay money in by its kind.");
        if (item.Kind == ScheduledKind.Bill)
        {
            var categoryId = item.CategoryId ?? throw ApiProblem.BadInput("A bill needs a categoryId: the category it is paid from.");
            await ScheduledRules.RequireBillCategoryAsync(db, categoryId, item.Id);
        }
        else if (item.CategoryId is not null)
        {
            throw ApiProblem.BadInput("A pay takes no category; income goes to Unallocated.");
        }
        if (item.AccountId is Guid accountId) await ScheduledRules.RequireAccountAsync(db, item.Kind, accountId);
    }

    private static ScheduledItemView View(ScheduledItem i, Settlements settlements, DateOnly today) => new(
        i.Id, i.Kind, i.Name, i.AmountCents, i.CategoryId, i.AccountId, i.StartDate, ScheduleMapping.ToDto(i), i.IsActive,
        ScheduledRules.NextDue(i, settlements, today));

    private async Task<ScheduledItem> FindAsync(Guid id) =>
        await db.Set<ScheduledItem>().FindAsync(id) ?? throw ApiProblem.NotFound($"There is no scheduled item with id {id}.");

    private static string RequireName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? throw ApiProblem.BadInput("A name is required.") : FieldLimits.Check(name.Trim(), FieldLimits.Name, "name")!;
}
