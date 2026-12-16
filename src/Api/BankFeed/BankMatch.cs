using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Budgeting.Api.BankFeed;

/// <summary>
/// A transaction typed by hand that a bank feed row was matched with (docs/SPEC.md 4.19): what the match replaced, kept for
/// Unmatch. One per transaction, removed with it (cascade). The typed row is <b>proposed</b> while it waits for approval;
/// once approved the record stays, unused. Written only by <see cref="BankMatching.Apply"/> and removed only by Unmatch, the
/// delete paths (with the row) and undo. No budget figure reads it.
/// </summary>
public sealed class BankMatch : IBudgetOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BudgetId { get; set; }

    /// <summary>The typed row (top level) that took the bank row's import id.</summary>
    public Guid TransactionId { get; set; }

    /// <summary>The typed row's date before the match (both legs of a transfer share it).</summary>
    public DateOnly TypedDate { get; set; }

    /// <summary>The typed row's cleared state before the match.</summary>
    public TransactionState TypedState { get; set; }

    /// <summary>The typed row's approval flag before the match (false for a row typed by hand).</summary>
    public bool TypedNeedsApproval { get; set; }

    /// <summary>The bank row's date and amount as they arrived, for the row Unmatch adds back.</summary>
    public DateOnly BankDate { get; set; }

    public long BankAmountCents { get; set; }

    /// <summary>The bank row's payee name and memo as mapped (<see cref="FeedRows.Map"/>), or as the bank row stood when merged by hand.</summary>
    public string BankPayeeName { get; set; } = "";

    public string? BankMemo { get; set; }

    /// <summary>
    /// Whether the match moved the typed row's date (and its other leg's) to the bank's. False when the other leg already held an
    /// import id (a bank row or a match of its own), so nothing moved, and Unmatch moves nothing back.
    /// </summary>
    public bool DateMoved { get; set; }
}

public sealed class BankMatchConfiguration : IEntityTypeConfiguration<BankMatch>
{
    public void Configure(EntityTypeBuilder<BankMatch> builder)
    {
        builder.ToTable("BankMatches");
        builder.HasKey(m => m.Id);
        builder.Property(m => m.TypedState).HasConversion(new StoredWordConverter<TransactionState>()).HasMaxLength(20);
        builder.Property(m => m.BankPayeeName).HasMaxLength(FieldLimits.Name).IsRequired();
        builder.Property(m => m.BankMemo).HasMaxLength(FieldLimits.Memo);
        builder.HasIndex(m => m.TransactionId).IsUnique();
        builder.HasOne<Transaction>().WithMany().HasForeignKey(m => m.TransactionId).OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>
/// The rules of matching a bank row with a typed one (docs/SPEC.md 4.19), shared by the automatic match on arrival
/// (<c>IngestService.AddFedAsync</c>) and Merge by hand. Pure except <see cref="Apply"/>, which changes the unit of work only.
/// </summary>
public static class BankMatching
{
    /// <summary>The typed date may be up to this many days before the bank's date (owner, 8 December 2026).</summary>
    public const int DaysBefore = 3;

    /// <summary>The typed date may be up to this many days after the bank's date.</summary>
    public const int DaysAfter = 7;

    /// <summary>How far apart, either way, the two sides of a payment the bank sent one side of may be (docs/SPEC.md 4.24).</summary>
    public const int PaymentDays = 7;

    /// <summary>
    /// A typed row: top level, no import id, not a starting balance or a balancing row, not reconciled. A plain row, a split
    /// (matched as a whole) or one leg of a transfer.
    /// </summary>
    public static bool IsTyped(Transaction t) =>
        t.SplitParentId is null && t.ImportId is null && !t.IsStartingBalance && !t.IsBalancing && t.State != TransactionState.Reconciled;

    /// <summary>A bank row (a <c>bank-feed:</c> or <c>file:</c> import id, <see cref="BankRows.IsBankImportId"/>), top level.</summary>
    public static bool IsBankRow(Transaction t) => t.SplitParentId is null && BankRows.IsBankImportId(t.ImportId);

    /// <summary>Whether a typed date falls in the window around the bank's date; <paramref name="payment"/>: that of a leg whose other leg is a bank feed row.</summary>
    public static bool InWindow(DateOnly typedDate, DateOnly bankDate, bool payment = false) =>
        typedDate >= bankDate.AddDays(payment ? -PaymentDays : -DaysBefore) && typedDate <= bankDate.AddDays(payment ? PaymentDays : DaysAfter);

    /// <summary>One bank row of a pull as matching reads it.</summary>
    public readonly record struct BankSide(string ImportId, DateOnly Date, long AmountCents);

    /// <summary>
    /// Pairs the typed rows on <paramref name="accountId"/> with one link's new bank rows of a pull (owner, 8 December 2026): a typed
    /// row and a bank row of exactly the same amount, the typed date in the window, are a pair when each is the other's one nearest by
    /// date. A typed row equally near two bank rows, or a bank row equally near two typed rows, matches nothing; so does a row whose
    /// nearest has a nearer partner of its own. The order the rows arrive in decides nothing. Answers the typed row each paired bank
    /// row's import id takes.
    /// </summary>
    /// <param name="dateLocked">A typed row that may pair only with a bank row on its own date (<see cref="DateLocked"/>).</param>
    /// <param name="payment">A typed leg whose other leg is a bank feed row (docs/SPEC.md 4.24): its window is <see cref="PaymentDays"/> either way.</param>
    public static Dictionary<string, Transaction> Pair(IReadOnlyCollection<Transaction> typed, IReadOnlyCollection<BankSide> bank, Guid accountId,
        Func<Transaction, bool>? dateLocked = null, Func<Transaction, bool>? payment = null)
    {
        var open = typed.Where(t => t.AccountId == accountId && IsTyped(t)).ToList();
        bool Fits(Transaction t, BankSide b) =>
            t.AmountCents == b.AmountCents && InWindow(t.Date, b.Date, payment?.Invoke(t) == true) && (dateLocked?.Invoke(t) != true || t.Date == b.Date);
        return Nearest(open, bank, Fits);
    }

    /// <summary>How far apart, either way, a bank feed row and the bank file's row it takes over may be (docs/SPEC.md 4.31).</summary>
    public const int FileDays = 3;

    /// <summary>A bank file's row (a <c>file:</c> import id), top level.</summary>
    public static bool IsFileRow(Transaction t) =>
        t.SplitParentId is null && t.ImportId?.StartsWith(FileImport.FileRows.ImportIdPrefix, StringComparison.Ordinal) == true;

    /// <summary>
    /// Pairs the bank file's rows on <paramref name="accountId"/> with one link's new bank feed rows of a pull (docs/SPEC.md 4.31, "An
    /// account with a bank feed"): exactly the same amount, dated within <see cref="FileDays"/> either way, each the other's one
    /// nearest, by <see cref="Pair"/>'s rule (a tie matches nothing). A reconciled file row takes part: taking over changes only its
    /// import id, which <see cref="Transactions.ReconciledFields"/> does not lock. Answers the file row each paired bank row's import id takes.
    /// </summary>
    public static Dictionary<string, Transaction> PairFileRows(IReadOnlyCollection<Transaction> fileRows, IReadOnlyCollection<BankSide> bank, Guid accountId) =>
        Nearest(fileRows.Where(t => t.AccountId == accountId && IsFileRow(t)).ToList(), bank,
            (t, b) => t.AmountCents == b.AmountCents && Math.Abs(t.Date.DayNumber - b.Date.DayNumber) <= FileDays);

    /// <summary>
    /// Makes <paramref name="fileRow"/> the bank feed's row (docs/SPEC.md 4.31): it takes the feed row's import id and keeps everything
    /// else (date, payee, category, state, approval). No record is kept. Changes the unit of work only.
    /// </summary>
    public static void TakeOver(Transaction fileRow, string importId)
    {
        if (!IsFileRow(fileRow)) throw new ArgumentException("Only a bank file's row is taken over.", nameof(fileRow));
        fileRow.ImportId = importId;
    }

    /// <summary>The pairs of <paramref name="open"/> and <paramref name="bank"/> that <paramref name="fits"/>, each the other's one nearest by date.</summary>
    private static Dictionary<string, Transaction> Nearest(List<Transaction> open, IReadOnlyCollection<BankSide> bank, Func<Transaction, BankSide, bool> fits)
    {
        bool Fits(Transaction t, BankSide b) => fits(t, b);
        var bankRows = bank.DistinctBy(b => b.ImportId).Select(b => new BankBox(b)).ToList();
        var pairs = new Dictionary<string, Transaction>(StringComparer.Ordinal);
        foreach (var b in bankRows)
        {
            if (OnlyNearest(open.Where(t => Fits(t, b.Side)).Select(t => (t, Distance(t, b.Side)))) is not { } t) continue;
            if (OnlyNearest(bankRows.Where(o => Fits(t, o.Side)).Select(o => (o, Distance(t, o.Side)))) == b) pairs[b.Side.ImportId] = t;
        }
        return pairs;
    }

    private static int Distance(Transaction t, BankSide b) => Math.Abs(t.Date.DayNumber - b.Date.DayNumber);

    /// <summary>The one item nearest by date, or null when there is none or two are equally near.</summary>
    private static T? OnlyNearest<T>(IEnumerable<(T Item, int Distance)> near) where T : class
    {
        var nearest = near.GroupBy(x => x.Distance).OrderBy(g => g.Key).FirstOrDefault()?.ToList();
        return nearest is { Count: 1 } ? nearest[0].Item : null;
    }

    /// <summary>A bank row as a reference, so "the one nearest" is told apart from an equal row by identity.</summary>
    private sealed class BankBox(BankSide side)
    {
        public BankSide Side { get; } = side;
    }

    /// <summary>
    /// The typed row as a match leaves it (Uncleared) or Unmatch puts it back (<paramref name="state"/>), judged by
    /// <see cref="TransactionShape.Check"/> as a stored row put back (<see cref="ShapeMode.Restore"/>: its effect is kept as it
    /// is), with its other leg's state and its split lines. Null when the shape is allowed, otherwise the refusal.
    /// </summary>
    public static ShapeRefusal? Check(Transaction typed, Transaction? otherLeg, bool isLone, IReadOnlyList<Transaction> lines,
        IReadOnlyDictionary<Guid, ShapeAccount> accounts, IReadOnlyDictionary<Guid, ShapeCategory> categories,
        TransactionState state = TransactionState.Uncleared)
    {
        var transferAccountId = isLone ? null : typed.TransferAccountId;
        var splits = lines.Count == 0 ? null : lines.Select(l => new SplitInput(l.CategoryId, l.AmountCents, l.Memo)).ToList();
        var draft = new ShapeDraft(typed.AccountId, transferAccountId, typed.AmountCents, typed.CategoryId ?? otherLeg?.CategoryId,
            typed.IsIncome || (otherLeg?.IsIncome ?? false), state, splits)
        {
            OtherLeg = transferAccountId is null ? OtherLeg.None : otherLeg is null ? OtherLeg.StartsUncleared : OtherLeg.Kept(otherLeg.State),
        };
        return TransactionShape.Check(draft, ShapeMode.Restore, accounts, categories, ShapeExisting.From(typed, otherLeg));
    }

    /// <summary>
    /// Makes <paramref name="typed"/> the match of a bank row (docs/SPEC.md 4.19, "What a match does"): it keeps its payee,
    /// category or split, memo and transfer, takes the bank row's import id and date (its split lines and its transfer's other
    /// leg take the date too, so both legs keep one date) and waits for approval, Uncleared, with its lines. The record of what
    /// it replaced is added. Changes the unit of work only.
    /// </summary>
    public static BankMatch Apply(AppDbContext db, Transaction typed, Transaction? otherLeg, IEnumerable<Transaction> lines,
        string importId, DateOnly bankDate, long bankAmountCents, string bankPayeeName, string? bankMemo)
    {
        var moves = !KeepsDates(otherLeg);
        var record = new BankMatch
        {
            TransactionId = typed.Id,
            TypedDate = typed.Date,
            TypedState = typed.State,
            TypedNeedsApproval = typed.NeedsApproval,
            BankDate = bankDate,
            BankAmountCents = bankAmountCents,
            BankPayeeName = bankPayeeName,
            BankMemo = bankMemo,
            DateMoved = moves,
        };
        db.Add(record);
        typed.ImportId = importId;
        foreach (var t in lines.Prepend(typed))
        {
            if (moves) t.Date = bankDate;
            t.State = TransactionState.Uncleared;
            t.NeedsApproval = true;
        }
        if (moves && otherLeg is not null) otherLeg.Date = bankDate;
        return record;
    }

    /// <summary>
    /// A match changes no date when the typed leg's other leg already holds an import id (a bank row, or a match of its own): the
    /// other account's bank has dated it, and both legs keep one date (owner, 8 December 2026).
    /// </summary>
    public static bool KeepsDates(Transaction? otherLeg) => otherLeg?.ImportId is not null;

    /// <summary>
    /// A typed leg whose reconciled other leg a match would move: it may take only a bank row on its own date, which moves nothing
    /// (a reconciled row's date never changes).
    /// </summary>
    public static bool DateLocked(Transaction? otherLeg) => otherLeg is { State: TransactionState.Reconciled } && !KeepsDates(otherLeg);
}
