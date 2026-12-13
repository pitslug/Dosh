import { describe, expect, it } from 'vitest';
import { createFixtureApi } from '.';
import { ApiError } from '../api';
import {
  exampleInputs, NOTHING_OWING, ONLY_A_LOAN, SCENARIO_BUSY, SCENARIO_BUSY_TEXT, SCENARIO_CHANGED, SCENARIO_CHANGED_TEXT, SCENARIO_LIMIT,
  SCENARIO_LIMIT_TEXT, SCENARIO_NAME_TAKEN, SIMULATION_INVALID, PROPERTY_ACCOUNT_WORDS,
} from './loanSimulator';

/** The server's loan simulator files and the engine's check, read from disk (Node's types are not in the client's build). */
async function serverSource(): Promise<string> {
  const nodeFs = 'node:fs';
  const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
  const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
  return [
    ...['LoanScenarioService.cs', 'LoanSimulatorStart.cs', 'SimulationInputsBody.cs'].map((f) => `${cwd}/../Api/LoanSimulator/${f}`),
    ...['LoanSimulatorCheck.cs', 'LoanSimulator.cs'].map((f) => `${cwd}/../Engine/Loans/${f}`),
  ].map((p) => fs.readFileSync(p, 'utf8')).join(' ');
}

const refusal = (p: Promise<unknown>) => p.then(() => null, (e: unknown) => (e instanceof ApiError ? [e.status, e.code, e.message] : e));

describe('fixture loan simulator', () => {
  it('copies every word and code from the server’s own source', async () => {
    const source = await serverSource();
    for (const words of [SCENARIO_LIMIT_TEXT, SCENARIO_BUSY_TEXT, SCENARIO_CHANGED_TEXT, ONLY_A_LOAN, NOTHING_OWING,
      'A scenario starts from a loan in this budget.', 'Enter a name for the scenario.', "A scenario's name can be at most 80 characters.",
      "Enter the loan's figures.", 'Enter the interest rate.', 'How often must be weekly, fortnightly or monthly.', 'Enter the start date.',
      'The balance owing', '{subject} must be more than $0.00.', 'There is already a scenario called {name}.',
      'Enter at most {Simulator.MaxEntries} lump sums.', 'Enter at most {Simulator.MaxEntries} rate changes.', 'Enter at most {Simulator.MaxEntries} redraws.',
      'There is no scenario with id {id}.']) {
      expect(source, words).toContain(`${words}"`);
    }
    expect(source).toContain('public const int MaxEntries = 50;');
    for (const code of [SIMULATION_INVALID, SCENARIO_LIMIT, SCENARIO_BUSY, SCENARIO_CHANGED, SCENARIO_NAME_TAKEN]) expect(source, code).toContain(`"${code}"`);
  });

  it('answers the server’s refusals with its status, code and words', async () => {
    const b = createFixtureApi({ signedIn: true }).forBudget('b-home');
    expect(await refusal(b.runLoanSimulation({ ...exampleInputs(), balanceCents: 0 }))).toEqual([400, SIMULATION_INVALID, 'The balance owing must be more than $0.00.']);
    const many = Array.from({ length: 51 }, () => ({ date: '2027-01-01', cents: 100 }));
    expect(await refusal(b.runLoanSimulation({ ...exampleInputs(), redraws: many }))).toEqual([400, SIMULATION_INVALID, 'Enter at most 50 redraws.']);
    expect(await refusal(b.startLoanSimulation('everyday'))).toEqual([400, null, ONLY_A_LOAN]);
    expect(await refusal(b.createLoanScenario({ name: 'MORTGAGE', accountId: null, inputs: exampleInputs() })))
      .toEqual([409, SCENARIO_NAME_TAKEN, 'There is already a scenario called MORTGAGE.']);
  });
});

// The property from a tracking account (docs/SPEC.md 4.27, owner 13 December 2026): `property.accountId` names an open property
// tracking account in this budget, checked only in Advanced; Simple stores it as null; a stored one reads null once it is not.
describe('fixture loan simulator: the property’s account', () => {
  const withAccount = (accountId: string, advanced = true) => {
    const i = exampleInputs(advanced);
    return { ...i, property: { valueCents: 78_000_000, growthBp: 298, accountId } };
  };

  it('copies its words from the server’s source', async () => {
    expect(await serverSource()).toContain(`"${PROPERTY_ACCOUNT_WORDS}"`);
  });

  it.each([['a cash account', 'everyday'], ['a super tracking account', 'super-a'], ['no account', 'gone']])(
    'refuses %s in Advanced, and checks nothing in Simple', async (_, id) => {
      const b = createFixtureApi({ signedIn: true }).forBudget('b-home');
      expect(await refusal(b.runLoanSimulation(withAccount(id)))).toEqual([400, SIMULATION_INVALID, PROPERTY_ACCOUNT_WORDS]);
      expect(await refusal(b.createLoanScenario({ name: 'Linked', accountId: null, inputs: withAccount(id) }))).toEqual([400, SIMULATION_INVALID, PROPERTY_ACCOUNT_WORDS]);
      expect(await refusal(b.runLoanSimulation(withAccount(id, false)))).toBeNull();
    });

  it('stores an open property account in Advanced and reads it back; Simple stores none; the figures stay', async () => {
    const b = createFixtureApi({ signedIn: true }).forBudget('b-home');
    expect(await refusal(b.runLoanSimulation(withAccount('home')))).toBeNull();
    const adv = await b.createLoanScenario({ name: 'Linked', accountId: null, inputs: withAccount('home') });
    expect(adv.inputs?.property).toEqual({ valueCents: 78_000_000, growthBp: 298, accountId: 'home' });
    const simple = await b.createLoanScenario({ name: 'Simple linked', accountId: null, inputs: withAccount('home', false) });
    expect(simple.inputs?.property).toEqual({ valueCents: 78_000_000, growthBp: 298, accountId: null });
  });

  it('a stored account reads null once it is closed, and the figures stay', async () => {
    const b = createFixtureApi({ signedIn: true }).forBudget('b-home');
    const adv = await b.createLoanScenario({ name: 'Linked', accountId: null, inputs: withAccount('home') });
    await b.closeAccount('home');
    expect((await b.getLoanScenario(adv.id)).inputs?.property).toEqual({ valueCents: 78_000_000, growthBp: 298, accountId: null });
  });
});
