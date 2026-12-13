using System.Text.Json;
using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Engine.Loans;
using Microsoft.EntityFrameworkCore;
using Simulator = Budgeting.Engine.Loans.LoanSimulator;

namespace Budgeting.Api.LoanSimulator;

/// <summary>A dated amount as sent: a lump sum or a redraw.</summary>
public sealed record DatedAmountBody(DateOnly? Date, long? Cents);

/// <summary>A rate from a date as sent; <c>fromLoan</c> marks one the loan's rate history gave.</summary>
public sealed record RateChangeBody(DateOnly? Date, int? RateBasisPoints, bool? FromLoan);

public sealed record BonusBody(long? Cents, DateOnly? FirstDate, int? GrowthBp, LoanSimulationBonusTo? To);

/// <summary>
/// The property as sent. <c>AccountId</c> (docs/SPEC.md 4.27, "Property from a tracking account") names the open property
/// tracking account whose value the page copied in; the run uses <c>ValueCents</c> as sent and never reads the account.
/// </summary>
public sealed record PropertyBody(long? ValueCents, int? GrowthBp, Guid? AccountId = null);

public sealed record HeadroomBody(long? Cents, int? MaxLvrBp, DateOnly? ByDate);

public sealed record RecyclingBody(bool? On, int? ShareBp, long? FixedYearCents, int? MaxLvrBp, int? RateBasisPoints, int? YieldBp, int? GrowthBp, int? TaxBp);

/// <summary>
/// <c>LoanSimulationInputs</c> as the API reads and writes it (docs/SPEC.md 4.27, "The inputs"): the same body for a run, a
/// saved scenario and the start from a loan. Every box may be empty, so a body as typed always reads; <see cref="ToEngine"/>
/// turns it into the engine's inputs or refuses it with words naming the box. An empty amount, growth or share counts as
/// nothing (which the engine then judges), while a box with no value of its own (the rate, how often, a date, where the bonus
/// goes) is refused. The Advanced parts are kept as sent and passed to the engine only while <see cref="Advanced"/> is on, so
/// nothing hidden changes an answer or a refusal.
/// </summary>
public sealed record SimulationInputsBody
{
    public long? BalanceCents { get; init; }
    public int? RateBasisPoints { get; init; }
    public LoanSimulationFrequency? Frequency { get; init; }
    public DateOnly? StartDate { get; init; }
    public DateOnly? FirstRepayment { get; init; }
    public int? TermMonths { get; init; }
    public long? MinimumCents { get; init; }
    public long? OffsetCents { get; init; }
    public long? OffsetMonthlyCents { get; init; }
    public long? RepaymentCents { get; init; }
    public List<DatedAmountBody?>? LumpSums { get; init; }
    public List<RateChangeBody?>? RateChanges { get; init; }
    public bool? Advanced { get; init; }
    public int? RepaymentGrowthBp { get; init; }
    public int? OffsetGrowthBp { get; init; }
    public BonusBody? Bonus { get; init; }
    public List<DatedAmountBody?>? Redraws { get; init; }
    public PropertyBody? Property { get; init; }
    public HeadroomBody? Headroom { get; init; }
    public RecyclingBody? Recycling { get; init; }

    public const string InvalidCode = "simulation_invalid";

    public const string PropertyAccountWords = "Choose a property tracking account.";

    /// <summary>A 400 <c>simulation_invalid</c> with plain words naming the box.</summary>
    public static ApiProblem Invalid(string words) => ApiProblem.BadInput(words, InvalidCode);

    /// <summary>
    /// The engine's inputs, or a 400 <c>simulation_invalid</c> for a box left empty that has no value of its own, or for a list
    /// longer than the engine takes. Every list is held to that size whatever <see cref="Advanced"/> says, so input the engine is
    /// not shown (redraws while Simple is on) is still bounded before it is stored.
    /// </summary>
    public LoanSimulationInputs ToEngine()
    {
        if (LumpSums?.Count > Simulator.MaxEntries) throw Invalid($"Enter at most {Simulator.MaxEntries} lump sums.");
        if (RateChanges?.Count > Simulator.MaxEntries) throw Invalid($"Enter at most {Simulator.MaxEntries} rate changes.");
        if (Redraws?.Count > Simulator.MaxEntries) throw Invalid($"Enter at most {Simulator.MaxEntries} redraws.");
        var advanced = Advanced ?? false;
        var rate = RateBasisPoints ?? throw Invalid("Enter the interest rate.");
        var frequency = Frequency ?? throw Invalid("How often must be weekly, fortnightly or monthly.");
        var start = StartDate ?? throw Invalid("Enter the start date.");
        var lumps = Dated(LumpSums, "Enter a date for each lump sum.");
        var rates = (RateChanges ?? []).Select(r => new LoanSimulationRateChange(
            r?.Date ?? throw Invalid("Enter a date for each rate change."),
            r?.RateBasisPoints ?? throw Invalid("Enter the rate for each rate change."),
            r?.FromLoan ?? false)).ToList();

        LoanSimulationBonus? bonus = null;
        List<LoanSimulationDatedAmount> redraws = [];
        LoanSimulationProperty? property = null;
        LoanSimulationHeadroom? headroom = null;
        LoanSimulationRecycling? recycling = null;
        if (advanced)
        {
            if (Bonus is { } b)
                bonus = new LoanSimulationBonus(b.Cents ?? 0,
                    b.FirstDate ?? throw Invalid("Enter the date the bonus is first paid."),
                    b.GrowthBp ?? 0,
                    b.To ?? throw Invalid("Choose where the bonus goes: the loan or the offset account."));
            redraws = Dated(Redraws, "Enter a date for each redraw.");
            if (Property is { } p) property = new LoanSimulationProperty(p.ValueCents ?? 0, p.GrowthBp ?? 0);
            if (Headroom is { } h) headroom = new LoanSimulationHeadroom(h.Cents, h.MaxLvrBp, h.ByDate);
            if (Recycling is { } r)
                recycling = new LoanSimulationRecycling(r.On ?? false, r.ShareBp ?? 0, r.FixedYearCents ?? 0, r.MaxLvrBp, r.RateBasisPoints,
                    r.YieldBp ?? 0, r.GrowthBp ?? 0, r.TaxBp ?? 0);
        }

        return new LoanSimulationInputs
        {
            BalanceCents = BalanceCents ?? 0,
            RateBasisPoints = rate,
            Frequency = frequency,
            StartDate = start,
            FirstRepayment = FirstRepayment,
            TermMonths = TermMonths,
            MinimumCents = MinimumCents,
            OffsetCents = OffsetCents ?? 0,
            OffsetMonthlyCents = OffsetMonthlyCents ?? 0,
            RepaymentCents = RepaymentCents,
            LumpSums = lumps,
            RateChanges = rates,
            Advanced = advanced,
            RepaymentGrowthBp = advanced ? RepaymentGrowthBp ?? 0 : 0,
            OffsetGrowthBp = advanced ? OffsetGrowthBp ?? 0 : 0,
            Bonus = bonus,
            Redraws = redraws,
            Property = property,
            Headroom = headroom,
            Recycling = recycling,
        };
    }

    private static List<LoanSimulationDatedAmount> Dated(List<DatedAmountBody?>? entries, string noDate) =>
        (entries ?? []).Select(e => new LoanSimulationDatedAmount(e?.Date ?? throw Invalid(noDate), e?.Cents ?? 0)).ToList();

    /// <summary>
    /// Whether <paramref name="accountId"/> is an open tracking account of kind Property in this budget, loaded through the
    /// budget filter, so another budget's account answers exactly as one that does not exist.
    /// </summary>
    public static Task<bool> IsPropertyAccountAsync(AppDbContext db, Guid accountId) =>
        db.Set<Account>().AnyAsync(a => a.Id == accountId && a.Group == AccountGroup.Tracking && a.TrackingKind == TrackingKind.Property && !a.IsClosed);

    /// <summary>
    /// <see cref="Run"/>, after refusing a property <c>accountId</c> that is not an open property tracking account in this
    /// budget (400 <c>simulation_invalid</c>). Like every Advanced input it is checked only while <see cref="Advanced"/> is on.
    /// The run itself never reads the account.
    /// </summary>
    public async Task<LoanSimulationResult> RunAsync(AppDbContext db)
    {
        if (Advanced == true && Property?.AccountId is Guid accountId && !await IsPropertyAccountAsync(db, accountId))
            throw Invalid(PropertyAccountWords);
        return Run();
    }

    /// <summary>
    /// These inputs as a scenario stores them: in Simple a property <c>accountId</c> is stored as null, since only Advanced
    /// checks it (docs/SPEC.md 4.27); the figures stay as sent.
    /// </summary>
    public SimulationInputsBody AsStored() =>
        Advanced != true && Property is { AccountId: not null } property ? this with { Property = property with { AccountId = null } } : this;

    /// <summary>
    /// These inputs as a stored scenario reads them: a property <c>accountId</c> that is no longer an open property tracking
    /// account in this budget reads null, and the figures stay.
    /// </summary>
    public async Task<SimulationInputsBody> AsReadAsync(AppDbContext db) =>
        Property is { AccountId: Guid accountId } property && !await IsPropertyAccountAsync(db, accountId)
            ? this with { Property = property with { AccountId = null } }
            : this;

    /// <summary>
    /// Runs the inputs, or refuses them with the engine's words (its check, or figures grown too large): the one way a run, a
    /// saved scenario and a replaced one judge inputs.
    /// </summary>
    public LoanSimulationResult Run()
    {
        var inputs = ToEngine();
        try
        {
            return Simulator.Run(inputs);
        }
        catch (LoanSimulationRefusedException refused)
        {
            throw Invalid(refused.Words);
        }
    }
}

/// <summary>
/// A scenario's inputs as stored (docs/SPEC.md 4.27, "Scenarios"): <c>{"format":1,"inputs":{...}}</c>, written with the API's
/// own JSON words. Text that no longer reads (another format, or JSON that does not bind) reads as null.
/// </summary>
public static class StoredInputs
{
    public const int Format = 1;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { Converters = { new EnumWordsConverter() } };

    private sealed record Stored(int Format, SimulationInputsBody? Inputs);

    public static string Write(SimulationInputsBody inputs) => JsonSerializer.Serialize(new Stored(Format, inputs), Options);

    public static SimulationInputsBody? Read(string text)
    {
        try
        {
            return JsonSerializer.Deserialize<Stored>(text, Options) is { Format: Format, Inputs: { } inputs } ? inputs : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
