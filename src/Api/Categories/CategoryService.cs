using Budgeting.Api.Accounts;
using Budgeting.Api.Budget;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Payees;
using Budgeting.Api.Scheduled;
using Budgeting.Engine.Needs;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Categories;

/// <summary>
/// A category's need. <see cref="Mode"/> is top up or set aside for every kind (a need by a date's is its scheduled
/// item's); for a need by a date (<c>bill</c>), <see cref="ScheduledItemId"/> names it and the amount is each occurrence's.
/// </summary>
public sealed record NeedView(NeedKind Kind, long AmountCents, NeedMode? Mode, Guid? ScheduledItemId)
{
    /// <summary>
    /// On the budget read only, for a weekly, fortnightly or monthly need: the viewed month's figure before money left over
    /// (the amount for each nominated weekday, half of it for a fortnightly need with a half cent rounded up, or the monthly
    /// amount), so the explain panel's sentence works out nothing. Null for any other need, and on every other read.
    /// </summary>
    public long? MonthFigureCents { get; init; }

    public static NeedView From(Need need) => new(need.Kind, need.AmountCents, need.Mode, null);

    public static NeedView ForBill(long amountCents, NeedMode mode, Guid scheduledItemId) => new(NeedKind.Bill, amountCents, mode, scheduledItemId);
}

public sealed record CategoryNode(
    Guid Id, Guid BudgetId, string Name, CategoryKind Kind, int SortOrder, bool IsHidden, CategoryPriority Priority, NeedView? Need, IReadOnlyList<CategoryNode> Items,
    bool IsMonthlyBuffer);

/// <summary>A group in the tree. <see cref="SystemKind"/>: the card or loan payment group, which is never deleted; null for any other.</summary>
public sealed record CategoryGroupTree(Guid Id, string Name, int SortOrder, IReadOnlyList<CategoryNode> Categories, PaymentGroupKind? SystemKind);

public sealed record CategoryGroupView(Guid Id, string Name, int SortOrder, PaymentGroupKind? SystemKind);

public sealed record CategoryView(
    Guid Id, Guid BudgetId, Guid GroupId, Guid? ParentId, string Name, CategoryKind Kind, int SortOrder, bool IsHidden, CategoryPriority Priority, NeedView? Need,
    bool IsMonthlyBuffer);

public sealed record CategoryGroupInput(string? Name, int? SortOrder);

/// <summary><see cref="HoldExistingAs"/>: "Name what is there" (docs/SPEC.md 4.9), the name for the parent's history.</summary>
public sealed record CreateCategoryInput(Guid? GroupId, Guid? ParentId, string? Name, int? SortOrder, string? HoldExistingAs = null);

public sealed record PatchCategoryInput(Guid? GroupId, Guid? ParentId, string? Name, int? SortOrder, bool? IsHidden, CategoryPriority? Priority, bool? IsMonthlyBuffer = null,
    string? HoldExistingAs = null);

/// <summary>The body of <c>PUT /category-groups/order</c> (docs/SPEC.md 4.32): every group in its new order.</summary>
public sealed record GroupOrderInput(List<Guid>? Ids, List<Guid>? From);

/// <summary>
/// The body of <c>PUT /categories/order</c> (docs/SPEC.md 4.32): with <see cref="ParentId"/> null, every top-level category of
/// the group; otherwise every line item under that category; in the new order.
/// </summary>
public sealed record CategoryOrderInput(Guid? GroupId, Guid? ParentId, List<Guid>? Ids, List<Guid>? From);

public sealed class CategoryService(AppDbContext db)
{
    /// <summary>The refusal code of a delete of a category that holds a merged category's import id (docs/SPEC.md 4.9).</summary>
    public const string HoldsMergedIdsCode = "category_holds_merged_ids";

    /// <summary>The words of that refusal.</summary>
    public static string HoldsMergedIdsRefusal(string name) =>
        $"Other categories were merged into {name}, and a later import finds it through them, so it cannot be deleted. Merge it into another category instead: they go with it.";

    public async Task<List<CategoryGroupTree>> TreeAsync()
    {
        var groups = await db.Set<CategoryGroup>().ToListAsync();
        var categories = await db.Set<Category>().ToListAsync();
        var needs = await NeedsAsync(null);
        var itemsByParent = categories.Where(c => c.ParentId is not null).ToLookup(c => c.ParentId!.Value);

        CategoryNode Node(Category c, bool withItems) => new(
            c.Id, c.BudgetId, c.Name, c.Kind, c.SortOrder, c.IsHidden, c.Priority, needs.GetValueOrDefault(c.Id),
            withItems ? Ordered(itemsByParent[c.Id]).Select(i => Node(i, false)).ToList() : [], c.IsMonthlyBuffer);

        return groups
            .OrderBy(g => g.SortOrder).ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ThenBy(g => g.Id)
            .Select(g => new CategoryGroupTree(g.Id, g.Name, g.SortOrder,
                Ordered(categories.Where(c => c.GroupId == g.Id && c.ParentId is null)).Select(c => Node(c, true)).ToList(), g.SystemKind))
            .ToList();
    }

    public async Task<CategoryGroupView> CreateGroupAsync(CategoryGroupInput input)
    {
        var name = RequireName(input.Name);
        var sortOrder = input.SortOrder ?? (await db.Set<CategoryGroup>().MaxAsync(g => (int?)g.SortOrder) ?? -1) + 1;
        var group = new CategoryGroup { Name = name, SortOrder = sortOrder };
        db.Add(group);
        await db.SaveChangesAsync();
        return new CategoryGroupView(group.Id, group.Name, group.SortOrder, group.SystemKind);
    }

    public async Task<CategoryGroupView> UpdateGroupAsync(Guid id, CategoryGroupInput input)
    {
        var group = await db.Set<CategoryGroup>().FindAsync(id) ?? throw ApiProblem.NotFound($"There is no category group with id {id}.");
        if (input.Name is not null) group.Name = RequireName(input.Name);
        if (input.SortOrder is int sortOrder) group.SortOrder = sortOrder;
        await db.SaveChangesAsync();
        return new CategoryGroupView(group.Id, group.Name, group.SortOrder, group.SystemKind);
    }

    /// <summary>Orders every group, payment groups included (docs/SPEC.md 4.32); 409 <c>order_changed</c> unless the ids are exactly the groups.</summary>
    public Task OrderGroupsAsync(GroupOrderInput input)
    {
        var ids = ListOrder.RequireIds(input.Ids);
        var from = ListOrder.RequireFrom(input.From);
        return ListOrder.SaveAsync(db, async () =>
        {
            var groups = await db.Set<CategoryGroup>().ToListAsync();
            ListOrder.Apply(groups, ids, from, g => g.Id, g => g.SortOrder, g => g.Name, (g, order) => g.SortOrder = order);
        });
    }

    /// <summary>
    /// Orders a group's top-level categories, or a category's line items, hidden and payment categories included (docs/SPEC.md
    /// 4.32); 409 <c>order_changed</c> unless the ids are exactly the rows that place holds. Another budget's group or parent
    /// holds nothing here, so any id sent for it is extra.
    /// </summary>
    public Task OrderAsync(CategoryOrderInput input)
    {
        var groupId = input.GroupId ?? throw ApiProblem.BadInput("groupId is required.");
        var parentId = input.ParentId;
        var ids = ListOrder.RequireIds(input.Ids);
        var from = ListOrder.RequireFrom(input.From);
        return ListOrder.SaveAsync(db, async () =>
        {
            var rows = await db.Set<Category>().Where(c => c.GroupId == groupId && c.ParentId == parentId).ToListAsync();
            ListOrder.Apply(rows, ids, from, c => c.Id, c => c.SortOrder, c => c.Name, (c, order) => c.SortOrder = order);
        });
    }

    /// <summary>
    /// Deletes a group with no categories at all, hidden ones included (owner, 4 December 2026; docs/SPEC.md 4.9, "Deleting a
    /// group"). The card and loan payment groups are never deleted, even empty: the next card or loan lands there. Runs in one
    /// serialisable transaction, so a category added or moved into the group meanwhile makes one of the two answer 409.
    /// </summary>
    public Task DeleteGroupAsync(Guid id) => SerialisableAsync(async () =>
    {
        var group = await db.Set<CategoryGroup>().FindAsync(id) ?? throw ApiProblem.NotFound($"There is no category group with id {id}.");
        if (group.SystemKind is PaymentGroupKind kind)
            throw ApiProblem.Conflict($"{group.Name} is where {(kind == PaymentGroupKind.CardPayments ? "card payment" : "loan repayment")} categories are kept, so it cannot be deleted.");
        if (await db.Set<Category>().AnyAsync(c => c.GroupId == id))
            throw ApiProblem.Conflict($"{group.Name} still holds categories. Move or delete them first.");
        db.Remove(group);
        await db.SaveChangesAsync();
        return true;
    });

    public Task<CategoryView> CreateAsync(CreateCategoryInput input) => SerialisableAsync(() => CreateInTransactionAsync(input));

    /// <summary>
    /// Adds the suggested list (docs/SPEC.md 4.38) after the budget's groups: each group and its categories in order, every
    /// name through the one-name rule, no needs, in one serialisable transaction and one save. Refused (409
    /// <see cref="StarterCategories.HasCategoriesCode"/>) once the budget holds a category of its own, so two presses at once
    /// add it once. Records no undo step, as no category write does.
    /// </summary>
    public Task<StarterResult> AddStarterAsync() => SerialisableAsync(async () =>
    {
        // One read of each, for the offer, every name and the order (as RequireNameFreeAsync reads them).
        var categories = await db.Set<Category>().AsNoTracking().ToListAsync();
        var groups = await db.Set<CategoryGroup>().AsNoTracking().ToListAsync();
        if (!StarterCategories.Offered(categories))
            throw ApiProblem.Conflict(StarterCategories.HasCategoriesRefusal, StarterCategories.HasCategoriesCode);
        foreach (var (_, names) in StarterCategories.List)
            foreach (var name in names) RequireNameFree(categories, groups, name, null);
        var groupOrder = (groups.Count == 0 ? -1 : groups.Max(g => g.SortOrder)) + 1;
        var count = 0;
        foreach (var (groupName, names) in StarterCategories.List)
        {
            var group = new CategoryGroup { Name = groupName, SortOrder = groupOrder++ };
            db.Add(group);
            for (var i = 0; i < names.Count; i++)
            {
                db.Add(new Category { GroupId = group.Id, Name = names[i], Kind = CategoryKind.Normal, SortOrder = i });
                count++;
            }
        }
        await db.SaveChangesAsync();
        return new StarterResult(StarterCategories.List.Count, count);
    });

    private async Task<CategoryView> CreateInTransactionAsync(CreateCategoryInput input)
    {
        var groupId = input.GroupId ?? throw ApiProblem.BadInput("groupId is required.");
        await RequireGroupAsync(groupId);
        await RequirePaymentGroupRuleAsync(CategoryKind.Normal, groupId);
        var name = RequireName(input.Name);
        await RequireNameFreeAsync(name, null);
        if (input.HoldExistingAs is not null && input.ParentId is null) throw HoldNeedsParent();
        var parentIdToUse = input.ParentId;
        int? holdingOrder = null;
        // Money put away in a line item of a savings category is still saved (docs/SPEC.md 4.46), flexible until it has an amount.
        var priority = CategoryPriority.Important;
        if (input.ParentId is Guid parentId)
        {
            var parent = await db.Set<Category>().FindAsync(parentId) ?? throw ApiProblem.BadInput($"There is no category with id {parentId}.");
            await CategoryRules.RequireCanHoldItemsAsync(db, parent, input.HoldExistingAs is not null);
            if (parent.GroupId != groupId) throw ApiProblem.BadInput("A line item must be in the same group as the category that holds it.");
            if (SavingsRule.IsSavings(parent.Priority)) priority = SavingsRule.WithNoAmount(parent.Priority);
            if (input.HoldExistingAs is not null)
            {
                parentIdToUse = (await HoldExistingAsync(parent, input.HoldExistingAs, name)).Id;
                holdingOrder = HeldItemOrder + 1;
            }
            else CategoryRules.RaiseItemsVersion(parent);
        }

        var sortOrder = input.SortOrder ?? holdingOrder
            ?? (await db.Set<Category>().Where(c => c.GroupId == groupId && c.ParentId == input.ParentId).MaxAsync(c => (int?)c.SortOrder) ?? -1) + 1;
        var category = new Category { GroupId = groupId, ParentId = parentIdToUse, Name = name, Kind = CategoryKind.Normal, Priority = priority, SortOrder = sortOrder };
        db.Add(category);
        await db.SaveChangesAsync();
        return await ViewAsync(category);
    }

    /// <summary>
    /// A patch that renames, nominates the monthly buffer, changes the priority, moves under a parent (or to the top level) or moves
    /// to another group runs in one serialisable transaction, from the check to the save: two names or two buffers cannot both pass, a
    /// category cannot become savings while a need it does not take is being saved (<see cref="SavingsRule"/>), a category
    /// gaining a line item cannot race a row or an import landing on it, and a category moved into a group cannot race that
    /// group's delete into a refused save. Any other patch runs as before. A patch never hides a category (owner, 21 December
    /// 2026): <c>isHidden: true</c> is refused (<see cref="HideThroughHideWords"/>); Hide (<c>POST /budget/{month}/hide</c>) is the
    /// one way, because it clears the category out first. <c>isHidden: false</c> shows a hidden one again.
    /// </summary>
    public async Task<CategoryView> UpdateAsync(Guid id, PatchBody<PatchCategoryInput> patch)
    {
        if (patch.Has("isHidden") && patch.Value.IsHidden == true) throw ApiProblem.BadInput(HideThroughHideWords);
        var serialisable = patch.Has("name") || patch.Has("isMonthlyBuffer") || patch.Has("priority") || patch.Has("parentId") || patch.Has("groupId") || patch.Value.HoldExistingAs is not null;
        return serialisable ? await SerialisableAsync(() => UpdateInTransactionAsync(id, patch)) : await UpdateInTransactionAsync(id, patch);
    }

    /// <summary>
    /// Payment groups keep only payment categories (owner, 21 December 2026; docs/SPEC.md 4.9, "Moving a category"): an ordinary
    /// category is never added or moved into a group with a <see cref="CategoryGroup.SystemKind"/> (409 with this code)...
    /// </summary>
    public const string PaymentGroupOnlyCode = "payment_group_payments_only";
    public const string PaymentGroupOnlyWords = "Only card and loan payments go in that group.";

    /// <summary>...and a card's or loan's payment category never moves to any group but its own payment group (409 with this code).</summary>
    public const string PaymentCategoryStaysCode = "payment_category_stays";
    public const string PaymentCategoryStaysWords = "Card and loan payments stay in their own group.";

    /// <summary>The refusal of a patch that sends <c>isHidden: true</c> (owner, 21 December 2026).</summary>
    public const string HideThroughHideWords = "A category is hidden with Hide, which gives back the money it holds first. Use Hide on the budget page.";

    private async Task<CategoryView> UpdateInTransactionAsync(Guid id, PatchBody<PatchCategoryInput> patch)
    {
        var category = await FindAsync(id);
        var input = patch.Value;
        if (input.HoldExistingAs is not null && input.ParentId is null) throw HoldNeedsParent();

        if (patch.Has("name"))
        {
            var name = RequireName(input.Name);
            // Sending the stored name back is no rename, so it is never refused (twins stored before the rule stay as they are).
            if (!string.Equals(name, category.Name, StringComparison.Ordinal)) await RequireNameFreeAsync(name, category.Id);
            category.Name = name;
        }
        if (patch.Has("sortOrder")) category.SortOrder = input.SortOrder ?? throw ApiProblem.BadInput("sortOrder cannot be empty.");
        bool? buffer = patch.Has("isMonthlyBuffer") ? input.IsMonthlyBuffer ?? throw ApiProblem.BadInput("isMonthlyBuffer cannot be empty.") : null;
        // Only showing again: UpdateAsync refused a hide.
        if (patch.Has("isHidden")) category.IsHidden = input.IsHidden ?? throw ApiProblem.BadInput("isHidden cannot be empty.");
        if (patch.Has("priority")) category.Priority = input.Priority ?? throw ApiProblem.BadInput("priority cannot be empty: critical, important, flexible, savings or criticalSavings.");
        if (patch.Has("priority") && await SavingsRule.RefusalForStoredAsync(db, category.Priority, category.Kind, category.Id) is { } notSavings) throw ApiProblem.Conflict(notSavings, SavingsRule.Code);
        if (patch.Has("parentId") || patch.Has("groupId")) await MoveAsync(category, patch);
        if (buffer is bool nominate) await SetMonthlyBufferAsync(category, nominate);

        await db.SaveChangesAsync();
        return await ViewAsync(category);
    }

    /// <summary>
    /// Deletes a category with nothing in it. Serialisable, like the other category writes: a merge into it (serialisable, holding
    /// its target) committing between the alias check and the save makes this answer 409, so a merged id is never dropped.
    /// </summary>
    public Task DeleteAsync(Guid id) => SerialisableAsync(async () =>
    {
        await DeleteInTransactionAsync(id);
        return true;
    });

    private async Task DeleteInTransactionAsync(Guid id)
    {
        var category = await FindAsync(id);
        if (category.Kind != CategoryKind.Normal && await PaymentCategories.HasAccountAsync(db, id))
            throw ApiProblem.Conflict($"{category.Name} is the payment category of an account, so it cannot be deleted while the account exists.");
        if (await CategoryRules.HasItemsAsync(db, id))
            throw ApiProblem.Conflict($"{category.Name} holds line items. Delete or move them first.");
        if (await CategoryRules.HasTransactionsAsync(db, id))
            throw ApiProblem.Conflict($"{category.Name} has transactions. Move them to another category first.");
        if (await CategoryRules.HasAllocationsAsync(db, id))
            throw ApiProblem.Conflict($"{category.Name} has money allocated in the budget, so it cannot be deleted.");
        if (await ScheduledRules.HasBillAsync(db, id))
            throw ApiProblem.Conflict($"{category.Name} has a need by a date. Delete it or move it to another category first.");
        // A merge left the merged categories' import ids here (CategoryAlias); deleting would drop them, and a later import would
        // bring those categories back. Kept until the person decides otherwise; nothing removes an alias but its budget.
        if (await db.Set<CategoryAlias>().AnyAsync(a => a.CategoryId == id))
            throw ApiProblem.Conflict(HoldsMergedIdsRefusal(category.Name), HoldsMergedIdsCode);

        var need = await db.Set<Need>().FirstOrDefaultAsync(n => n.CategoryId == id);
        if (need is not null) db.Remove(need);
        // A line item's parent loses it: the parent's version rises in the same save, so a line item created or moved under
        // that parent at the same moment, or a write that judged the parent, cannot pass on what it read (Category.ItemsVersion).
        if (category.ParentId is Guid parentId && await db.Set<Category>().FindAsync(parentId) is { } parent)
            CategoryRules.RaiseItemsVersion(parent);
        db.Remove(category);
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Nominates the category as the monthly buffer, or clears it (docs/SPEC.md 4.9). Nominating checks the category
    /// against <see cref="MonthlyBufferRule.Why"/> as the patch leaves it (a category already flagged is not checked again)
    /// and clears the flag on every other category of the budget in the same save. Runs inside the patch's serialisable
    /// transaction, so two nominations at once leave one.
    /// </summary>
    private async Task SetMonthlyBufferAsync(Category category, bool nominate)
    {
        if (!nominate)
        {
            category.IsMonthlyBuffer = false;
            return;
        }
        if (!category.IsMonthlyBuffer)
        {
            var parent = category.ParentId is Guid parentId ? await db.Set<Category>().FindAsync(parentId) : null;
            // As the reads show it: a Need row the app cannot read is as if absent (OneNeed.ShownByCategory).
            var hasNeedRow = await OneNeed.HasReadableNeedRowAsync(db, category.Id);
            var hasBill = await ScheduledRules.HasBillAsync(db, category.Id);
            var why = MonthlyBufferRule.Why(category, parent is { IsHidden: true }, await CategoryRules.HasItemsAsync(db, category.Id), hasNeedRow || hasBill);
            if (why is not null)
                throw ApiProblem.Conflict(why switch
                {
                    BufferNotInEffect.Hidden when !category.IsHidden => $"{category.Name} is under {parent!.Name}, which is hidden. Show it before making it the monthly buffer.",
                    BufferNotInEffect.Hidden => $"{category.Name} is hidden. Show it before making it the monthly buffer.",
                    BufferNotInEffect.HasItems => $"{category.Name} holds line items, so it cannot be the monthly buffer.",
                    BufferNotInEffect.NotNormal => $"{category.Name} is a payment category, so it cannot be the monthly buffer.",
                    _ when hasNeedRow => $"{category.Name} has a Needed amount. Remove it before making it the monthly buffer: the buffer works out its own.",
                    _ => $"{category.Name} has a need by a date. Move it to another category before making it the monthly buffer.",
                }, MonthlyBufferRule.NotAllowedCode);
        }
        foreach (var other in await db.Set<Category>().Where(c => c.IsMonthlyBuffer && c.Id != category.Id).ToListAsync()) other.IsMonthlyBuffer = false;
        category.IsMonthlyBuffer = true;
    }

    /// <summary>
    /// Moves a category to another group, under a category, or back to the top level. A move to a new place puts it last
    /// there (one after the highest sort order beside it), unless the patch sends its own <c>sortOrder</c>; a patch that
    /// leaves the place as it was keeps the number.
    /// </summary>
    private async Task MoveAsync(Category category, PatchBody<PatchCategoryInput> patch)
    {
        var parentId = patch.Has("parentId") ? patch.Value.ParentId : category.ParentId;
        var groupId = patch.Has("groupId") ? patch.Value.GroupId ?? throw ApiProblem.BadInput("groupId cannot be empty.") : category.GroupId;

        if (parentId is Guid newParentId)
        {
            if (newParentId == category.Id) throw ApiProblem.BadInput("A category cannot hold itself.");
            if (category.Kind != CategoryKind.Normal) throw ApiProblem.Conflict($"{category.Name} is a payment category, so it cannot be a line item.");
            if (await CategoryRules.HasItemsAsync(db, category.Id))
                throw ApiProblem.Conflict($"{category.Name} holds line items of its own, so it cannot become a line item.");
            var parent = await db.Set<Category>().FindAsync(newParentId) ?? throw ApiProblem.BadInput($"There is no category with id {newParentId}.");
            var hold = patch.Value.HoldExistingAs;
            if (parent.Id != category.ParentId || hold is not null) await CategoryRules.RequireCanHoldItemsAsync(db, parent, hold is not null);
            if (patch.Has("groupId") && groupId != parent.GroupId)
                throw ApiProblem.BadInput("A line item must be in the same group as the category that holds it.");
            groupId = parent.GroupId;
            if (hold is not null) parentId = (await HoldExistingAsync(parent, hold, category.Name)).Id;
            else if (parent.Id != category.ParentId) CategoryRules.RaiseItemsVersion(parent);
        }

        await RequireGroupAsync(groupId);
        if (groupId != category.GroupId) await RequirePaymentGroupRuleAsync(category.Kind, groupId);
        // The parent it leaves loses a line item: its version rises too, so a change racing this on that parent fails.
        if (category.ParentId is Guid leaving && leaving != parentId && await db.Set<Category>().FindAsync(leaving) is { } former)
            CategoryRules.RaiseItemsVersion(former);
        var moved = parentId != category.ParentId || groupId != category.GroupId;
        category.ParentId = parentId;
        category.GroupId = groupId;
        foreach (var item in await db.Set<Category>().Where(c => c.ParentId == category.Id).ToListAsync()) item.GroupId = groupId;
        if (moved && !patch.Has("sortOrder")) category.SortOrder = await LastOrderAsync(category) + 1;
    }

    /// <summary>
    /// The highest sort order of the categories beside <paramref name="category"/> in its place as the unit of work leaves
    /// it (a parent made by Name what is there, and its held line item, are not saved yet), or -1 if there are none.
    /// </summary>
    private async Task<int> LastOrderAsync(Category category)
    {
        var (groupId, parentId, id) = (category.GroupId, category.ParentId, category.Id);
        var local = db.Set<Category>().Local;
        // A tracked row counts by its tracked place; a saved one the unit of work has not touched, by its saved place.
        var saved = await db.Set<Category>().Where(c => c.GroupId == groupId && c.ParentId == parentId && c.Id != id)
            .Select(c => new { c.Id, c.SortOrder }).ToListAsync();
        var orders = saved.Where(r => local.All(l => l.Id != r.Id)).Select(r => r.SortOrder)
            .Concat(local.Where(c => c.GroupId == groupId && c.ParentId == parentId && c.Id != id).Select(c => c.SortOrder))
            .ToList();
        return orders.Count == 0 ? -1 : orders.Max();
    }

    /// <summary>The sort order of the line item that holds what was there: first under its new parent.</summary>
    private const int HeldItemOrder = 0;

    private static ApiProblem HoldNeedsParent() => ApiProblem.BadInput("holdExistingAs goes with parentId: the category whose history it holds.");

    /// <summary>
    /// "Name what is there" (owner, 2 December 2026; docs/SPEC.md 4.9). <paramref name="existing"/> has history and has
    /// passed <see cref="CategoryRules.RequireCanHoldItemsAsync"/> with a name for it. Nothing is moved row by row: the
    /// category itself, with its id and everything keyed by it (transactions, split lines, allocations, its need or need by
    /// a date, its import id, payees that remember it, its priority), becomes the first line item, renamed to
    /// <paramref name="holdName"/>, under a new parent that takes its name and its place in the group. Changes the unit of
    /// work only; the caller's one save writes it. <paramref name="arrivingName"/> is the name of the line item added or
    /// moved under the new parent beside it, which the held item may not share. Returns the new parent.
    /// </summary>
    private async Task<Category> HoldExistingAsync(Category existing, string holdName, string arrivingName)
    {
        var name = RequireName(holdName);
        // Counted against every stored name, the existing category's own included: the new parent keeps that name.
        await RequireNameFreeAsync(name, null);
        if (string.Equals(name, arrivingName.Trim(), StringComparison.OrdinalIgnoreCase))
            throw ApiProblem.Conflict($"{arrivingName} is the new line item's name too. Names are used once.");

        var parent = new Category
        {
            GroupId = existing.GroupId, Name = existing.Name, Kind = CategoryKind.Normal, Priority = SavingsRule.WithNoAmount(existing.Priority), SortOrder = existing.SortOrder,
        };
        db.Add(parent);
        existing.Name = name;
        existing.ParentId = parent.Id;
        existing.SortOrder = HeldItemOrder;
        return parent;
    }

    /// <summary>The one-name rule (<see cref="RequireNameFreeAsync(AppDbContext, string, Guid?)"/>) for this service's adds and renames.</summary>
    private Task RequireNameFreeAsync(string name, Guid? selfId) => RequireNameFreeAsync(db, name, selfId);

    /// <summary>
    /// One name, one category (owner, 2 December 2026; docs/SPEC.md 4.9): a name a person types for a new or renamed category
    /// or line item must not be any other category's or line item's in the budget, hidden ones and payment categories
    /// included, compared trimmed with case ignored. Compared here in memory, never by database collation, so sqlite and
    /// Postgres agree. Group names are not counted. Only a person's add or rename comes here, and a person's add, rename or
    /// change of kind of a card or loan, whose name is its payment category's (owner, 3 December 2026; the account's own
    /// payment category is <paramref name="selfId"/>). The importer writes names without it.
    /// </summary>
    public static async Task RequireNameFreeAsync(AppDbContext db, string name, Guid? selfId)
    {
        var categories = await db.Set<Category>().AsNoTracking().ToListAsync();
        var groups = await db.Set<CategoryGroup>().AsNoTracking().ToListAsync();
        RequireNameFree(categories, groups, name, selfId);
    }

    /// <summary>The one-name rule over categories and groups already read, so several names are checked against one read.</summary>
    public static void RequireNameFree(IReadOnlyList<Category> categories, IReadOnlyList<CategoryGroup> groupRows, string name, Guid? selfId)
    {
        var groups = groupRows.ToDictionary(g => g.Id, g => (g.Name, g.SortOrder));
        var taken = categories
            .Where(c => c.Id != selfId && string.Equals(c.Name.Trim(), name, StringComparison.OrdinalIgnoreCase))
            .OrderBy(c => groups.TryGetValue(c.GroupId, out var g) ? g.SortOrder : int.MaxValue)
            .ThenBy(c => c.ParentId is null ? 0 : 1).ThenBy(c => c.SortOrder).ThenBy(c => c.Id)
            .FirstOrDefault();
        if (taken is null) return;

        var group = groups.TryGetValue(taken.GroupId, out var found) ? found.Name : "";
        var where = taken.ParentId is Guid parentId && categories.FirstOrDefault(c => c.Id == parentId) is { } parent ? $"{group}: {parent.Name}" : group;
        throw ApiProblem.Conflict($"There is already a category called {taken.Name} (in {where}). Names are used once." + (taken.IsHidden ? " It is hidden." : ""));
    }

    /// <summary>
    /// Runs a name check and its save in one serialisable database transaction, so two people adding or renaming to one name
    /// at once cannot both pass the check. A clash the database detects is the allocation writes' 409; nothing was saved.
    /// </summary>
    private Task<T> SerialisableAsync<T>(Func<Task<T>> work) => Serialisable.RunAsync(db, work);

    private async Task<Category> FindAsync(Guid id) =>
        await db.Set<Category>().FindAsync(id) ?? throw ApiProblem.NotFound($"There is no category with id {id}.");

    private async Task RequireGroupAsync(Guid groupId)
    {
        if (!await db.Set<CategoryGroup>().AnyAsync(g => g.Id == groupId))
            throw ApiProblem.BadInput($"There is no category group with id {groupId}.");
    }

    /// <summary>
    /// A category of <paramref name="kind"/> arriving in <paramref name="groupId"/> (added there, or moved there from another
    /// group): an ordinary one never enters a payment group, and a payment category goes only to the payment group of its own
    /// kind. Judged only when the group changes, so a category stored in a payment group before this rule still reads, is
    /// renamed or reordered where it is, and may move out. The importer and <c>PaymentCategories.CreateForAsync</c> do not come here.
    /// </summary>
    private async Task RequirePaymentGroupRuleAsync(CategoryKind kind, Guid groupId)
    {
        var systemKind = await db.Set<CategoryGroup>().Where(g => g.Id == groupId).Select(g => g.SystemKind).SingleAsync();
        var own = kind switch
        {
            CategoryKind.CardPayment => PaymentGroupKind.CardPayments,
            CategoryKind.LoanPayment => PaymentGroupKind.LoanPayments,
            _ => (PaymentGroupKind?)null,
        };
        if (own is null && systemKind is not null) throw ApiProblem.Conflict(PaymentGroupOnlyWords, PaymentGroupOnlyCode);
        if (own is not null && systemKind != own) throw ApiProblem.Conflict(PaymentCategoryStaysWords, PaymentCategoryStaysCode);
    }

    private async Task<CategoryView> ViewAsync(Category c)
    {
        var need = (await NeedsAsync(c.Id)).GetValueOrDefault(c.Id);
        return new CategoryView(c.Id, c.BudgetId, c.GroupId, c.ParentId, c.Name, c.Kind, c.SortOrder, c.IsHidden, c.Priority, need, c.IsMonthlyBuffer);
    }

    /// <summary>Each category's need: its Need row or its need by a date (at most one of the two). All categories when the id is null.</summary>
    private async Task<Dictionary<Guid, NeedView>> NeedsAsync(Guid? categoryId)
    {
        // A row holding a word the app does not know is left out, as the budget read leaves it out (StoredShapes).
        var rows = (await db.Set<Need>().Where(n => categoryId == null || n.CategoryId == categoryId).ToListAsync())
            .Where(StoredShapes.IsReadable).ToList();
        var needs = rows.ToDictionary(n => n.CategoryId, NeedView.From);
        var bills = (await db.Set<ScheduledItem>()
            .Where(s => s.Kind == ScheduledKind.Bill && s.CategoryId != null && (categoryId == null || s.CategoryId == categoryId))
            .ToListAsync()).Where(StoredShapes.IsReadable).ToList();
        // One need per category: the need by a date the reads show (OneNeed.ShownByCategory), never beside a Need row.
        foreach (var (id, bill) in OneNeed.ShownByCategory(bills, rows))
            needs.Add(id, NeedView.ForBill(bill.AmountCents, bill.Mode, bill.Id));
        return needs;
    }

    private static IEnumerable<Category> Ordered(IEnumerable<Category> categories) =>
        categories.OrderBy(c => c.SortOrder).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Id);

    private static string RequireName(string? name) =>
        FieldLimits.RequireName(name);
}
