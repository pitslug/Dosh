// The loan simulator (docs/SPEC.md 4.27) as the invented server answers it. A run answers the server's own recorded answer
// for the example inputs (`loanSimulation.example.json` for Simple, `loanSimulation.advanced.json` for Advanced, written by
// the API's LoanSimulationFixtureTests), whatever was sent, apart from the first refusals the server would give; the start
// from a loan reads the seed's loan as LoanSimulatorStart does; scenarios live in memory. Every word is the server's.
import { ApiError } from '../api';
import type { LoanRate, LoanScenario, LoanScenarioListItem, SimulationInputs, SimulationResult, SimulationStart, SimFrequency } from '../types';
import type { SeedAccount, SeedLoan, SeedTransaction } from './seed';
import simple from './loanSimulation.example.json';
import advanced from './loanSimulation.advanced.json';

/** SimulationInputsBody.InvalidCode. */
export const SIMULATION_INVALID = 'simulation_invalid';
/** LoanScenarioService's codes and words, copied exactly. */
export const SCENARIO_LIMIT = 'scenario_limit';
export const SCENARIO_LIMIT_TEXT = 'A budget keeps at most 50 scenarios.';
export const SCENARIO_BUSY = 'scenario_busy';
export const SCENARIO_BUSY_TEXT = 'Another scenario was being saved at the same moment. Save again.';
export const SCENARIO_CHANGED = 'scenario_changed';
export const SCENARIO_CHANGED_TEXT = 'This scenario was changed elsewhere. Open it again, or save yours as a new scenario.';
export const SCENARIO_NAME_TAKEN = 'scenario_name_taken';
export const scenarioNameTaken = (name: string) => `There is already a scenario called ${name}.`;
const NOT_A_LOAN_SCENARIO = 'A scenario starts from a loan in this budget.';
/** SimulationInputsBody.PropertyAccountWords. */
export const PROPERTY_ACCOUNT_WORDS = 'Choose a property tracking account.';
/** LoanSimulatorStart's words. */
export const ONLY_A_LOAN = 'Only a loan can be simulated.';
export const NOTHING_OWING = 'This loan has nothing owing.';

/**
 * As AccountBalances.OwingTodayAsync: what a loan owes from its top-level rows dated today or earlier. The start's balance and
 * the accounts read's `owingTodayCents` both come from it, so the picker and the start never differ.
 */
export const owingToday = (rows: readonly { date: string; amountCents: number }[], today: string): number =>
  0 - rows.filter((t) => t.date <= today).reduce((s, t) => s + t.amountCents, 0);

/** The owner's example figures (LoanSimKit.Example): the inputs the recorded answers answer. */
export function exampleInputs(isAdvanced = false): SimulationInputs {
  return {
    balanceCents: 65_000_000, rateBasisPoints: 610, frequency: 'fortnightly', startDate: '2026-12-10', firstRepayment: null,
    termMonths: 27 * 12, minimumCents: null, offsetCents: 4_000_000, offsetMonthlyCents: 150_000, repaymentCents: 210_000,
    lumpSums: [{ date: '2027-07-15', cents: 1_500_000 }], rateChanges: [{ date: '2027-12-10', rateBasisPoints: 585, fromLoan: false }],
    advanced: isAdvanced, repaymentGrowthBp: 500, offsetGrowthBp: 0,
    bonus: { cents: 1_000_000, firstDate: '2027-09-15', growthBp: 500, to: 'loan' },
    redraws: [{ date: '2028-12-10', cents: 12_000_000 }],
    property: { valueCents: 110_000_000, growthBp: 400 },
    headroom: { cents: 20_000_000, maxLvrBp: 8000, byDate: null },
    recycling: { on: true, shareBp: 10_000, fixedYearCents: 0, maxLvrBp: 8000, rateBasisPoints: null, yieldBp: 400, growthBp: 400, taxBp: 4700 },
  };
}

export interface FixtureScenarioSeed { name: string; accountId: string | null; inputs: SimulationInputs | null }

interface Deps {
  today: string;
  now: () => string;
  newId: (prefix: string) => string;
  accounts: SeedAccount[];
  rows: (accountId: string) => SeedTransaction[];
  ratesOf: (a: SeedAccount) => LoanRate[];
  nextDue: (a: SeedAccount & { loan: SeedLoan }) => string | null;
  /** Tests only: the next POST answers 409 `scenario_busy`, as a serialisation clash tried twice does. */
  busyOnce?: boolean;
  scenarios?: FixtureScenarioSeed[];
}

const invalid = (words: string) => new ApiError(400, words, null, SIMULATION_INVALID);

/** The refusals SimulationInputsBody.ToEngine and the engine's check give first, in their order. */
function refuse(i: SimulationInputs | null) {
  if (!i) throw invalid("Enter the loan's figures.");
  // Every list is held to 50 entries whatever the switch says.
  if ((i.lumpSums?.length ?? 0) > 50) throw invalid('Enter at most 50 lump sums.');
  if ((i.rateChanges?.length ?? 0) > 50) throw invalid('Enter at most 50 rate changes.');
  if ((i.redraws?.length ?? 0) > 50) throw invalid('Enter at most 50 redraws.');
  if (i.rateBasisPoints === null) throw invalid('Enter the interest rate.');
  if (i.frequency === null) throw invalid('How often must be weekly, fortnightly or monthly.');
  if (i.startDate === null) throw invalid('Enter the start date.');
  if (i.balanceCents === null || i.balanceCents <= 0) throw invalid('The balance owing must be more than $0.00.');
}

/** <paramref name="sum"/> / count, rounded half away from zero (LoanSimulatorStart.RoundedQuotient). */
function roundedQuotient(sum: number, count: number): number {
  const q = Math.trunc(sum / count), r = sum - q * count;
  return Math.abs(r) * 2 >= count ? q + Math.sign(sum) : q;
}

const isoAddMonths = (iso: string, n: number): string => {
  const [y = 1970, m = 1, d = 1] = iso.split('-').map(Number);
  const t = m - 1 + n, Y = y + Math.floor(t / 12), M = ((t % 12) + 12) % 12;
  const last = new Date(Date.UTC(Y, M + 1, 0)).getUTCDate();
  return `${Y}-${String(M + 1).padStart(2, '0')}-${String(Math.min(d, last)).padStart(2, '0')}`;
};
const isoAddDays = (iso: string, n: number): string => {
  const [y = 1970, m = 1, d = 1] = iso.split('-').map(Number);
  return new Date(Date.UTC(y, m - 1, d + n)).toISOString().slice(0, 10);
};
const onePeriodAfter = (iso: string, f: SimFrequency) => (f === 'weekly' ? isoAddDays(iso, 7) : f === 'fortnightly' ? isoAddDays(iso, 14) : isoAddMonths(iso, 1));

export function fixtureLoanSimulator(d: Deps) {
  type Stored = { id: string; name: string; accountId: string | null; revision: number; updatedAt: string; inputs: SimulationInputs | null };
  let busy = d.busyOnce ?? false;
  const stored: Stored[] = (d.scenarios ?? [{ name: 'Mortgage', accountId: 'mortgage', inputs: exampleInputs() }])
    .map((s) => ({ ...s, id: d.newId('scn'), revision: 1, updatedAt: d.now() }));
  const isLoan = (id: string | null) => !!id && d.accounts.some((a) => a.id === id && a.group === 'loan');
  const balanceOn = (accountId: string, on: string) => d.rows(accountId).filter((t) => t.date <= on).reduce((s, t) => s + t.amountCents, 0);
  /** SimulationInputsBody.IsPropertyAccountAsync: an open tracking account of kind Property in this budget. */
  const isPropertyAccount = (id: string) => d.accounts.some((a) => a.id === id && a.group === 'tracking' && a.trackingKind === 'property' && !a.isClosed);
  /** SimulationInputsBody.RunAsync's own check, before the run: in Advanced only. */
  const refuseProperty = (i: SimulationInputs | null) => {
    const id = i?.property?.accountId;
    if (i?.advanced === true && id && !isPropertyAccount(id)) throw invalid(PROPERTY_ACCOUNT_WORDS);
  };
  /** SimulationInputsBody.AsStored: in Simple a property account is stored as null; the figures stay. */
  const asStored = (i: SimulationInputs): SimulationInputs =>
    i.advanced !== true && i.property?.accountId ? { ...i, property: { ...i.property, accountId: null } } : i;
  /** SimulationInputsBody.AsReadAsync: a stored account that is no longer an open property account reads null. */
  const asRead = (i: SimulationInputs | null): SimulationInputs | null =>
    i?.property?.accountId && !isPropertyAccount(i.property.accountId) ? { ...i, property: { ...i.property, accountId: null } } : i;
  const view = (s: Stored): LoanScenario => ({ id: s.id, name: s.name, accountId: isLoan(s.accountId) ? s.accountId : null, revision: s.revision, inputs: structuredClone(asRead(s.inputs)) });
  const find = (id: string) => stored.find((s) => s.id === id) ?? (() => { throw new ApiError(404, `There is no scenario with id ${id}.`); })();
  const requireName = (name: string | null | undefined) => {
    const n = (name ?? '').trim();
    if (!n) throw new ApiError(400, 'Enter a name for the scenario.');
    if (n.length > 80) throw new ApiError(400, "A scenario's name can be at most 80 characters.");
    return n;
  };
  const requireFree = (name: string, self: string | null) => {
    if (stored.some((s) => s.id !== self && s.name.toLowerCase() === name.toLowerCase())) throw new ApiError(409, scenarioNameTaken(name), null, SCENARIO_NAME_TAKEN);
  };

  /** As LoanSimulatorStart.AverageMonthlyChangeAsync. */
  const averageMonthlyChange = (accountId: string) => {
    const rows = d.rows(accountId);
    if (!rows.length) return 0;
    const thisMonth = d.today.slice(0, 7) + '-01';
    let from = isoAddMonths(thisMonth, -12);
    const opened = rows.reduce((m, r) => (r.date < m ? r.date : m), rows[0]?.date ?? d.today);
    const firstWhole = opened.endsWith('-01') ? opened : isoAddMonths(opened.slice(0, 7) + '-01', 1);
    if (firstWhole > from) from = firstWhole;
    const months = (Number(thisMonth.slice(0, 4)) - Number(from.slice(0, 4))) * 12 + Number(thisMonth.slice(5, 7)) - Number(from.slice(5, 7));
    if (months <= 0) return 0;
    const sum = rows.filter((r) => !r.isStartingBalance && r.date >= from && r.date < thisMonth).reduce((s, r) => s + r.amountCents, 0);
    return roundedQuotient(sum, months);
  };

  return {
    run(inputs: SimulationInputs): SimulationResult {
      refuseProperty(inputs);
      refuse(inputs);
      return structuredClone((inputs.advanced ? advanced : simple) as SimulationResult);
    },
    /** As LoanSimulatorStart.FromLoanAsync. */
    start(accountId: string): SimulationStart {
      const a = d.accounts.find((x) => x.id === accountId);
      if (!a) throw new ApiError(404, `There is no account with id ${accountId}.`);
      if (a.group !== 'loan') throw new ApiError(400, ONLY_A_LOAN);
      const missing: SimulationStart['missing'] = [];
      const owing = owingToday(d.rows(a.id), d.today);
      if (owing <= 0) throw new ApiError(400, NOTHING_OWING);
      const history = d.ratesOf(a);
      const started = history.filter((r) => r.fromDate <= d.today);
      const rate = started.at(-1)?.rateBasisPoints ?? null;
      if (rate === null) missing.push('rate');
      const changes = history.filter((r) => r.fromDate > d.today).slice(0, 50).map((r) => ({ date: r.fromDate, rateBasisPoints: r.rateBasisPoints, fromLoan: true }));
      const loan = a.loan;
      const hasRepayment = !!loan && loan.repaymentCents > 0;
      if (!hasRepayment) missing.push('repayment');
      const frequency: SimFrequency = hasRepayment ? loan.frequency : 'monthly';
      const next = loan ? d.nextDue({ ...a, loan }) : null;
      const first = next && next > d.today && next <= onePeriodAfter(d.today, frequency) ? next : null;
      const offset = loan?.offsetAccountId ? d.accounts.find((x) => x.id === loan.offsetAccountId) : undefined;
      let offsetCents: number | null = null, offsetMonthlyCents: number | null = null;
      if (!offset || offset.isClosed) missing.push('offset');
      else {
        offsetCents = Math.max(0, balanceOn(offset.id, d.today));
        offsetMonthlyCents = averageMonthlyChange(offset.id);
      }
      return {
        inputs: {
          balanceCents: owing, rateBasisPoints: rate, frequency, startDate: d.today, firstRepayment: first, termMonths: null,
          minimumCents: hasRepayment ? loan.repaymentCents : null, offsetCents, offsetMonthlyCents, repaymentCents: null,
          lumpSums: [], rateChanges: changes, advanced: false, repaymentGrowthBp: null, offsetGrowthBp: null, bonus: null, redraws: null,
          property: null, headroom: null, recycling: null,
        },
        missing,
      };
    },
    list(): LoanScenarioListItem[] {
      return [...stored]
        .sort((x, y) => x.name.toLowerCase().localeCompare(y.name.toLowerCase()) || x.id.localeCompare(y.id))
        .map((s) => {
          const loan = isLoan(s.accountId) ? d.accounts.find((a) => a.id === s.accountId) : undefined;
          return { id: s.id, name: s.name, accountId: loan ? s.accountId : null, accountName: loan?.name ?? null, updatedAt: s.updatedAt };
        });
    },
    get: (id: string): LoanScenario => view(find(id)),
    /** As LoanScenarioService.CreateAsync, its checks in order. */
    create(body: { name: string; accountId: string | null; inputs: SimulationInputs }): LoanScenario {
      const name = requireName(body.name);
      refuseProperty(body.inputs);
      refuse(body.inputs);
      if (busy) { busy = false; throw new ApiError(409, SCENARIO_BUSY_TEXT, null, SCENARIO_BUSY); }
      if (body.accountId !== null && !isLoan(body.accountId)) throw new ApiError(400, NOT_A_LOAN_SCENARIO);
      if (stored.length >= 50) throw new ApiError(409, SCENARIO_LIMIT_TEXT, null, SCENARIO_LIMIT);
      requireFree(name, null);
      const s: Stored = { id: d.newId('scn'), name, accountId: body.accountId, revision: 1, updatedAt: d.now(), inputs: structuredClone(asStored(body.inputs)) };
      stored.push(s);
      return view(s);
    },
    /** As LoanScenarioService.ReplaceAsync. */
    replace(id: string, body: { name: string; inputs: SimulationInputs; revision: number }): LoanScenario {
      const s = find(id);
      const name = requireName(body.name);
      refuseProperty(body.inputs);
      refuse(body.inputs);
      if (s.revision !== body.revision) throw new ApiError(409, SCENARIO_CHANGED_TEXT, null, SCENARIO_CHANGED);
      requireFree(name, s.id);
      Object.assign(s, { name, inputs: structuredClone(asStored(body.inputs)), revision: s.revision + 1, updatedAt: d.now() });
      return view(s);
    },
    remove(id: string) {
      const s = find(id);
      stored.splice(stored.indexOf(s), 1);
    },
  };
}
