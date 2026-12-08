using System.Text.RegularExpressions;
using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Transactions;
using Budgeting.Api.Undo;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Undo;

/// <summary>The shape of a step, the restore rules and the source rules of docs/SPEC.md 4.14.</summary>
public partial class UndoModelTests
{
    private static AppDbContext ModelOnly() => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite("DataSource=:memory:").Options);

    [Fact]
    public void A_transaction_image_carries_every_stored_column_but_the_budget_and_the_revision()
    {
        using var db = ModelOnly();
        var stored = db.Model.FindEntityType(typeof(Transaction))!.GetProperties().Select(p => p.Name)
            .Where(n => n is not nameof(Transaction.BudgetId) and not nameof(Transaction.Revision)).Order().ToList();
        var imaged = typeof(TransactionImage).GetProperties().Select(p => p.Name).Order().ToList();
        Assert.Equal(stored, imaged);
    }

    [Fact]
    public void A_tombstone_image_and_a_reconciliation_image_carry_what_the_step_needs()
    {
        Assert.Equal(["AccountId", "Id", "ImportId"], typeof(TombstoneImage).GetProperties().Select(p => p.Name).Order());
        Assert.Equal(["AccountId", "At", "BalanceCents", "Id"], typeof(ReconciliationImage).GetProperties().Select(p => p.Name).Order());
    }

    private static readonly ShapeAccount Card = new(Guid.NewGuid(), "Visa", AccountGroup.Credit, false);
    private static readonly ShapeAccount Cash = new(Guid.NewGuid(), "Everyday", AccountGroup.Cash, false);
    private static readonly Dictionary<Guid, ShapeAccount> Accounts = new() { [Card.Id] = Card, [Cash.Id] = Cash };
    private static readonly Dictionary<Guid, ShapeCategory> NoCategories = new();

    [Fact]
    public void Restore_lets_a_balancing_row_on_a_card_stay_uncategorised_and_cleared_as_an_import_would()
    {
        var balancing = new ShapeDraft(Card.Id, null, -500, null, false, TransactionState.Reconciled, null) { IsBalancing = true, OtherLeg = OtherLeg.None };
        Assert.Null(TransactionShape.Check(balancing, ShapeMode.Restore, Accounts, NoCategories));
        Assert.Equal(ShapeRule.ClearedNeedsCategory,
            TransactionShape.Check(balancing with { IsBalancing = false }, ShapeMode.Restore, Accounts, NoCategories)?.Rule);
    }

    [Fact]
    public void Restore_lets_an_uncleared_row_or_a_starting_balance_lack_a_category_and_refuses_every_other_rule_as_a_hand_edit()
    {
        Assert.Null(TransactionShape.Check(new ShapeDraft(Cash.Id, null, -500, null, false, TransactionState.Uncleared, null) { OtherLeg = OtherLeg.None }, ShapeMode.Restore, Accounts, NoCategories));
        Assert.Null(TransactionShape.Check(new ShapeDraft(Cash.Id, null, 500, null, false, TransactionState.Cleared, null, IsStartingBalance: true) { OtherLeg = OtherLeg.None }, ShapeMode.Restore, Accounts, NoCategories));
        Assert.Equal(ShapeRule.ClearedNeedsCategory,
            TransactionShape.Check(new ShapeDraft(Cash.Id, null, -500, null, false, TransactionState.Cleared, null) { OtherLeg = OtherLeg.None }, ShapeMode.Restore, Accounts, NoCategories)?.Rule);
        Assert.Equal(ShapeRule.IncomeNotOnCash,
            TransactionShape.Check(new ShapeDraft(Card.Id, null, 500, null, true, TransactionState.Cleared, null) { OtherLeg = OtherLeg.None }, ShapeMode.Restore, Accounts, NoCategories)?.Rule);
        // A balancing row is not a starting balance: it may not carry a split.
        var food = new ShapeCategory(Guid.NewGuid(), "Food", CategoryKind.Normal, false);
        var categories = new Dictionary<Guid, ShapeCategory> { [food.Id] = food };
        Assert.Equal(ShapeRule.SplitLinesDoNotAddUp, TransactionShape.Check(
            new ShapeDraft(Cash.Id, null, -500, null, false, TransactionState.Cleared, [new SplitInput(food.Id, -400, null)]) { OtherLeg = OtherLeg.None }, ShapeMode.Restore, Accounts, categories)?.Rule);
    }

    [GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-")]
    private static partial Regex AnyGuid();

    /// <summary>
    /// A shape refusal reaches an undo's detail only through <see cref="UndoService.ReasonFor"/>: one about a missing
    /// account or category, whose words name an id, becomes the fixed words, whatever order the checks run in.
    /// </summary>
    [Fact]
    public void A_shape_refusal_about_something_missing_reaches_an_undo_as_the_fixed_words_with_no_id()
    {
        var missing = Guid.NewGuid();
        var refusals = new[]
        {
            TransactionShape.Check(new ShapeDraft(missing, null, -500, null, false, TransactionState.Uncleared, null) { OtherLeg = OtherLeg.None }, ShapeMode.Restore, Accounts, NoCategories),
            TransactionShape.Check(new ShapeDraft(Cash.Id, missing, -500, null, false, TransactionState.Uncleared, null) { OtherLeg = OtherLeg.StartsUncleared }, ShapeMode.Restore, Accounts, NoCategories),
            TransactionShape.Check(new ShapeDraft(Cash.Id, null, -500, missing, false, TransactionState.Uncleared, null) { OtherLeg = OtherLeg.None }, ShapeMode.Restore, Accounts, NoCategories),
            TransactionShape.Check(new ShapeDraft(Cash.Id, null, -500, null, false, TransactionState.Uncleared, [new SplitInput(missing, -500, null)]) { OtherLeg = OtherLeg.None },
                ShapeMode.Restore, Accounts, NoCategories),
        };

        Assert.Equal([ShapeRule.AccountNotFound, ShapeRule.TransferAccountNotFound, ShapeRule.CategoryNotFound, ShapeRule.CategoryNotFound],
            refusals.Select(r => r!.Rule));
        Assert.All(refusals, r => Assert.Equal("something it used has since been deleted.", UndoService.ReasonFor(r!)));
        var other = TransactionShape.Check(new ShapeDraft(Card.Id, null, 500, null, true, TransactionState.Cleared, null) { OtherLeg = OtherLeg.None }, ShapeMode.Restore, Accounts, NoCategories)!;
        Assert.Equal(other.Detail, UndoService.ReasonFor(other));
        Assert.DoesNotMatch(AnyGuid(), UndoService.ReasonFor(refusals[0]!));
    }

    private static string ApiRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Budgeting.sln"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "src", "Api");
    }

    private static List<(string Relative, string Text)> RunningCode()
    {
        var root = ApiRoot();
        return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Select(f => (Relative: Path.GetRelativePath(root, f).Replace('\\', '/'), Path: f))
            .Where(f => !f.Relative.StartsWith("Data/Migrations/", StringComparison.Ordinal) && !f.Relative.StartsWith("obj/", StringComparison.Ordinal)
                && !f.Relative.StartsWith("bin/", StringComparison.Ordinal))
            .Select(f => (f.Relative, File.ReadAllText(f.Path)))
            .ToList();
    }

    [GeneratedRegex(@"\.RecordAsync\(")]
    private static partial Regex RecordCall();

    [GeneratedRegex(@"await SaveRecordedAsync\(\)")]
    private static partial Regex SaveRecordedCall();

    [GeneratedRegex(@"await SaveMovingAllocationsAsync\(")]
    private static partial Regex SaveMovingCall();

    [GeneratedRegex(@"\n    (?:public|private|internal) async Task(?:<[^>]+>)? (\w+)\(")]
    private static partial Regex MethodStart();

    /// <summary>The names of the methods whose bodies make the call <paramref name="call"/> finds, read from the source text.</summary>
    private static List<string> MethodsCalling(string source, Regex call)
    {
        var starts = MethodStart().Matches(source).Select(m => (m.Index, Name: m.Groups[1].Value)).ToList();
        return call.Matches(source)
            .Select(call => starts.Last(s => s.Index < call.Index).Name)
            .Distinct().Order(StringComparer.Ordinal).ToList();
    }

    [Fact]
    public void Only_the_fourteen_write_paths_record_a_step_and_only_the_journal_and_budget_removal_reach_the_steps_table()
    {
        var files = RunningCode();
        var calls = files.Select(f => (f.Relative, Count: RecordCall().Matches(f.Text).Count)).Where(f => f.Count > 0).OrderBy(f => f.Relative, StringComparer.Ordinal).ToList();
        // BudgetService: set an allocation, fund underfunded, fund until next pay, a move, fund a period, a hide's clear-out and a group's hide's clear-out.
        // BankMatchWriter: merge and unmatch (docs/SPEC.md 4.19), through its own one save helper.
        Assert.Equal([("Accounts/Reconciler.cs", 1), ("Budget/BudgetService.cs", 7), ("Transactions/BankMatchWriter.cs", 1), ("Transactions/TransactionWriter.cs", 2)], calls);
        var matcher = files.Single(f => f.Relative == "Transactions/BankMatchWriter.cs").Text;
        Assert.Equal(["MergeAsync", "UnmatchAsync"], MethodsCalling(matcher, SaveRecordedCall()));
        // The writer records through its one save helper, called by exactly its four hand write paths: create, update, delete, bulk;
        // and through the helper that moves past months' allocations with a category change (owner, 5 December 2026), called by
        // update and bulk only.
        var writer = files.Single(f => f.Relative == "Transactions/TransactionWriter.cs").Text;
        Assert.Equal(4, SaveRecordedCall().Matches(writer).Count);
        Assert.Equal(["BulkAsync", "CreateAsync", "DeleteAsync", "UpdateAsync"], MethodsCalling(writer, SaveRecordedCall()));
        Assert.Equal(2, SaveMovingCall().Matches(writer).Count);
        Assert.Equal(["BulkAsync", "UpdateAsync"], MethodsCalling(writer, SaveMovingCall()));

        Assert.Equal(["Budgets/BudgetRemoval.cs", "Undo/UndoJournal.cs"],
            files.Where(f => f.Text.Contains("Set<UndoStep>", StringComparison.Ordinal)).Select(f => f.Relative).Order(StringComparer.Ordinal));
    }
}
