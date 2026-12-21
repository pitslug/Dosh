using System.Data;
using Budgeting.Api.Accounts;
using Budgeting.Api.Budget;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.LoanSimulator;

/// <summary>One row of the scenario list. <c>AccountId</c> and <c>AccountName</c> are null once that account is no longer a loan.</summary>
public sealed record LoanScenarioListItem(Guid Id, string Name, Guid? AccountId, string? AccountName, DateTimeOffset UpdatedAt);

/// <summary>A scenario as opened. <c>Inputs</c> is null when the stored inputs no longer read.</summary>
public sealed record LoanScenarioView(Guid Id, string Name, Guid? AccountId, int Revision, SimulationInputsBody? Inputs);

public sealed record CreateLoanScenarioInput(string? Name, Guid? AccountId, SimulationInputsBody? Inputs);

public sealed record ReplaceLoanScenarioInput(string? Name, SimulationInputsBody? Inputs, int? Revision);

/// <summary>
/// Saved scenarios (docs/SPEC.md 4.27, "Scenarios"): the only writer of <see cref="LoanScenario"/>. Inputs are judged exactly
/// as a run judges them (<see cref="SimulationInputsBody.Run"/>). No undo step.
/// </summary>
public sealed class LoanScenarioService(AppDbContext db, TimeProvider time)
{
    public const int MaxScenarios = 50;
    public const string LimitCode = "scenario_limit";
    public const string LimitText = "A budget keeps at most 50 scenarios.";
    public const string BusyCode = "scenario_busy";
    public const string BusyText = "Another scenario was being saved at the same moment. Save again.";
    public const string ChangedCode = "scenario_changed";
    public const string ChangedText = "This scenario was changed elsewhere. Open it again, or save yours as a new scenario.";
    public const string NameTakenCode = "scenario_name_taken";
    public const string NotALoanText = "A scenario starts from a loan in this budget.";

    public static string KeyOf(string name) => name.ToLowerInvariant();

    public async Task<List<LoanScenarioListItem>> ListAsync()
    {
        // The inputs are not read for a list.
        var scenarios = await db.Set<LoanScenario>().Select(s => new { s.Id, s.Name, s.AccountId, s.UpdatedAt }).ToListAsync();
        var loans = await LoanNamesAsync();
        return scenarios
            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Id)
            .Select(s =>
            {
                var loan = s.AccountId is Guid id && loans.TryGetValue(id, out var name) ? name : null;
                return new LoanScenarioListItem(s.Id, s.Name, loan is null ? null : s.AccountId, loan, s.UpdatedAt);
            })
            .ToList();
    }

    public async Task<LoanScenarioView> GetAsync(Guid id) => await ViewAsync(await FindAsync(id, tracked: false));

    /// <summary>
    /// Saves a new scenario in one serialisable transaction, from the limit and name checks to the save, so two saves at once
    /// cannot pass the 50 limit or both take one name. A serialisation clash is tried once more, then answered 409
    /// <see cref="BusyCode"/>; the name index refusing the save is 409 <see cref="NameTakenCode"/>.
    /// </summary>
    public async Task<LoanScenarioView> CreateAsync(CreateLoanScenarioInput input)
    {
        var name = RequireName(input.Name);
        var inputs = await RequireInputsAsync(input.Inputs);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
                if (input.AccountId is Guid accountId
                    && !await db.Set<Account>().AnyAsync(a => a.Id == accountId && a.Group == AccountGroup.Loan))
                    throw ApiProblem.BadInput(NotALoanText);
                if (await db.Set<LoanScenario>().CountAsync() >= MaxScenarios) throw ApiProblem.Conflict(LimitText, LimitCode);
                await RequireNameFreeAsync(name, self: null);
                var scenario = new LoanScenario
                {
                    Name = name, NameKey = KeyOf(name), AccountId = input.AccountId, Inputs = StoredInputs.Write(inputs), UpdatedAt = Now(),
                };
                db.Add(scenario);
                await db.SaveChangesAsync();
                await transaction.CommitAsync();
                return await ViewAsync(scenario);
            }
            catch (Exception e) when (LoanScenarioConfiguration.IsNameClash(e))
            {
                throw NameTaken(name);
            }
            catch (Exception busy) when (Budgeting.Api.Budget.BudgetService.IsDatabaseBusy(busy))
            {
                // A lock wait that ran out is not another person's change: never retried, never worded as one (docs/SPEC.md 4.33).
                throw ApiProblem.DatabaseBusy();
            }
            catch (Exception e) when (BudgetService.IsSerialisationClash(e))
            {
                db.ChangeTracker.Clear();
                if (attempt == 2) throw ApiProblem.Conflict(BusyText, BusyCode);
            }
        }
    }

    /// <summary>
    /// Replaces a scenario's name and inputs, holding the row at the revision the caller read (<see cref="Revisions.Hold"/>): a
    /// stale revision, or a clash at the save, is 409 <see cref="ChangedCode"/>. The loan it started from stays.
    /// </summary>
    public async Task<LoanScenarioView> ReplaceAsync(Guid id, ReplaceLoanScenarioInput input)
    {
        var scenario = await FindAsync(id, tracked: true);
        var name = RequireName(input.Name);
        var inputs = await RequireInputsAsync(input.Inputs);
        var revision = input.Revision ?? throw ApiProblem.BadInput("revision is required: the revision the scenario was opened at.");
        if (scenario.Revision != revision) throw ApiProblem.Conflict(ChangedText, ChangedCode);
        Revisions.Hold(db, scenario, revision);
        await RequireNameFreeAsync(name, scenario.Id);
        scenario.Name = name;
        scenario.NameKey = KeyOf(name);
        scenario.Inputs = StoredInputs.Write(inputs);
        scenario.UpdatedAt = Now();
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            throw ApiProblem.Conflict(ChangedText, ChangedCode);
        }
        catch (DbUpdateException e) when (LoanScenarioConfiguration.IsNameClash(e))
        {
            throw NameTaken(name);
        }
        return await ViewAsync(scenario);
    }

    public async Task DeleteAsync(Guid id)
    {
        db.Remove(await FindAsync(id, tracked: true));
        await db.SaveChangesAsync();
    }

    private async Task<LoanScenarioView> ViewAsync(LoanScenario scenario)
    {
        var isLoan = scenario.AccountId is Guid accountId
            && await db.Set<Account>().AnyAsync(a => a.Id == accountId && a.Group == AccountGroup.Loan);
        var inputs = StoredInputs.Read(scenario.Inputs) is { } stored ? await stored.AsReadAsync(db) : null;
        return new LoanScenarioView(scenario.Id, scenario.Name, isLoan ? scenario.AccountId : null, scenario.Revision, inputs);
    }

    private async Task<Dictionary<Guid, string>> LoanNamesAsync() =>
        await db.Set<Account>().AsNoTracking().Where(a => a.Group == AccountGroup.Loan).ToDictionaryAsync(a => a.Id, a => a.Name);

    /// <summary>Through the budget filter: another budget's scenario is not found, exactly as an unknown one.</summary>
    private async Task<LoanScenario> FindAsync(Guid id, bool tracked)
    {
        var query = tracked ? db.Set<LoanScenario>() : db.Set<LoanScenario>().AsNoTracking();
        return await query.FirstOrDefaultAsync(s => s.Id == id) ?? throw ApiProblem.NotFound($"There is no scenario with id {id}.");
    }

    private async Task RequireNameFreeAsync(string name, Guid? self)
    {
        var key = KeyOf(name);
        if (await db.Set<LoanScenario>().AnyAsync(s => s.NameKey == key && s.Id != self)) throw NameTaken(name);
    }

    private static ApiProblem NameTaken(string name) => ApiProblem.Conflict($"There is already a scenario called {name}.", NameTakenCode);

    private static string RequireName(string? name)
    {
        var trimmed = Accounts.FieldLimits.Clean(name?.Trim()) ?? "";
        if (trimmed.Length == 0) throw ApiProblem.BadInput("Enter a name for the scenario.");
        if (trimmed.Length > LoanScenarioConfiguration.NameLength) throw ApiProblem.BadInput("A scenario's name can be at most 80 characters.");
        return trimmed;
    }

    /// <summary>The inputs, judged exactly as a run judges them.</summary>
    private async Task<SimulationInputsBody> RequireInputsAsync(SimulationInputsBody? inputs)
    {
        if (inputs is null) throw SimulationInputsBody.Invalid("Enter the loan's figures.");
        await inputs.RunAsync(db);
        return inputs.AsStored();
    }

    private DateTimeOffset Now() => Timestamps.ToMicroseconds(time.GetUtcNow());
}
