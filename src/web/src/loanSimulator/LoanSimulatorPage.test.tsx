import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, useLocation, useNavigate } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api, BudgetApi } from '../api/api';
import type { SimulationInputs, SimulationResult, ValuationHistory } from '../api/types';

// The whole app against the invented server, fresh for each test.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../api/fixtures');
const { exampleInputs, SCENARIO_CHANGED_TEXT, SCENARIO_BUSY_TEXT, SCENARIO_LIMIT_TEXT } = await import('../api/fixtures/loanSimulator');
const { reportBudgetGone } = await import('../api/budgetGone');
const { ApiError } = await import('../api/api');
const { App } = await import('../App');
const { formatMoney } = await import('../money');
const simple = (await import('../api/fixtures/loanSimulation.example.json')).default as unknown as SimulationResult;

const B = FIXTURE_BUDGET_ID;
const PAGE = `/b/${B}/loan-simulator`;

function Where() {
  const { pathname, search } = useLocation();
  return <output data-testid="where">{pathname + search}</output>;
}
const where = () => screen.getByTestId('where').textContent;
/** Steps back one history entry, as the browser's Back would. */
function Back() {
  const navigate = useNavigate();
  return <button type="button" data-testid="back" onClick={() => navigate(-1)}>Back</button>;
}

function open(url: string) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[url]}>
        <App />
        <Where />
        <Back />
      </MemoryRouter>
    </QueryClientProvider>,
  );
  return qc;
}

type Options = Parameters<typeof createFixtureApi>[0];
const fixtures = (o: Options = {}) => createFixtureApi({ signedIn: true, onBudgetNotFound: reportBudgetGone, ...o });

/** Every run the page sends, with its body and signal, answered by the invented server unless `hold` is set. */
interface Sent { body: SimulationInputs; signal: AbortSignal | undefined; resolve: (r: SimulationResult) => void; reject: (e: unknown) => void }
function watchRuns(api: Api, hold = false) {
  const sent: Sent[] = [];
  const forBudget = api.forBudget.bind(api);
  server.api = {
    ...api,
    forBudget: (id: string): BudgetApi => {
      const b = forBudget(id);
      return new Proxy(b, {
        get: (t, k) => k !== 'runLoanSimulation' ? (t as unknown as Record<string | symbol, unknown>)[k]
          : (body: SimulationInputs, signal?: AbortSignal) => new Promise<SimulationResult>((resolve, reject) => {
            sent.push({ body: structuredClone(body), signal, resolve, reject });
            if (!hold) b.runLoanSimulation(body).then(resolve, reject);
          }),
      });
    },
  };
  return sent;
}

beforeEach(() => { sessionStorage.clear(); server.api = fixtures(); });
afterEach(() => { cleanup(); localStorage.clear(); });

function must<T>(v: T | undefined): T { if (v === undefined) throw new Error('missing'); return v; }
const picker = () => screen.getByRole('button', { name: /^Scenario/ });
const box = (label: string | RegExp) => screen.getByLabelText(label) as HTMLInputElement;
const type = (label: string | RegExp, value: string) => fireEvent.change(box(label), { target: { value } });
async function choose(name: RegExp | string) {
  const p = await screen.findByRole('button', { name: /^Scenario/ });
  if (p.getAttribute('aria-expanded') !== 'true') fireEvent.click(p);
  fireEvent.click(await screen.findByRole('button', { name }));
}
async function openMortgage() {
  open(PAGE);
  await choose(/^Mortgage/);
  await waitFor(() => expect(picker().textContent).toContain('Mortgage'));
}
const results = () => screen.getByRole('region', { name: 'Results' });
/** The Paid off tile's figure, drawn only from an answer. */
const paidOffTile = () => within(results()).queryByText('Paid off', { selector: '.lbl' })?.parentElement?.querySelector('b')?.textContent ?? null;
const toast = () => document.getElementById('toast')?.textContent;

/**
 * Holds every call of the named budget endpoints until the test releases it (in the order it chooses); everything else
 * answers at once. `on` switches the holding on and off.
 */
function holdCalls(api: Api, names: (keyof BudgetApi)[]) {
  const held: { name: string; args: unknown[]; release: () => Promise<void>; fail: (e: unknown) => void }[] = [];
  const state = { on: true, held };
  const forBudget = api.forBudget.bind(api);
  server.api = {
    ...api,
    forBudget: (id: string): BudgetApi => {
      const b = forBudget(id) as unknown as Record<string | symbol, unknown>;
      return new Proxy(b, {
        get: (t, k) => {
          const real = t[k];
          if (!state.on || typeof real !== 'function' || !names.includes(k as keyof BudgetApi)) return real;
          return (...args: unknown[]) => new Promise((resolve, reject) => {
            held.push({
              name: String(k), args,
              release: async () => { await act(async () => { await (real as (...a: unknown[]) => Promise<unknown>)(...args).then(resolve, reject); }); },
              fail: reject,
            });
          });
        },
      }) as unknown as BudgetApi;
    },
  };
  return state;
}

describe('where the simulator is', () => {
  it('is in the top bar after Accounts, marked current on its own page only', async () => {
    open(PAGE);
    const nav = await screen.findByRole('navigation', { name: 'Main' });
    await within(nav).findByRole('link', { name: 'Loan simulator' });
    const links = within(nav).getAllByRole('link').map((l) => l.textContent);
    expect(links.indexOf('Loan simulator')).toBe(links.indexOf('Accounts') + 1);
    expect(within(nav).getByRole('link', { name: 'Loan simulator' }).getAttribute('aria-current')).toBe('page');
    expect(within(nav).getByRole('link', { name: 'Accounts' }).getAttribute('aria-current')).toBeNull();
    expect(await screen.findByRole('heading', { name: 'Loan simulator', level: 1 })).toBeTruthy();
    cleanup();
    open(`/b/${B}/budget`);
    const again = await screen.findByRole('navigation', { name: 'Main' });
    await within(again).findByRole('link', { name: 'Loan simulator' });
    expect(within(again).getByRole('link', { name: 'Loan simulator' }).getAttribute('aria-current')).toBeNull();
    expect(within(again).getByRole('link', { name: 'Loan simulator' }).getAttribute('href')).toBe(PAGE);
  });

  it('starts from the picker on a page load, keeping nothing in the browser', async () => {
    open(PAGE);
    expect(await screen.findByRole('button', { name: /^Mortgage/ })).toBeTruthy();
    expect(screen.getByRole('button', { name: /^From Home loan/ })).toBeTruthy();
    expect(screen.getByRole('button', { name: 'From your own figures' })).toBeTruthy();
    expect(screen.queryByRole('region', { name: 'Inputs' })).toBeNull();
  });

  it('names each loan’s Owing today from the server’s figure, the one Start from this loan fills in', async () => {
    // A repayment dated after today is in the side panel's balance but not in what is owed today (owner, 21 December 2026).
    const b = server.api.forBudget(B);
    await b.createTransaction({ accountId: 'mortgage', date: '2027-02-01', amountCents: 50000 });
    const loan = must((await b.listAccounts()).find((a) => a.id === 'mortgage'));
    const start = await b.startLoanSimulation('mortgage');
    open(PAGE);
    const from = await screen.findByRole('button', { name: /^From Home loan/ });
    expect(from.textContent).toBe(`From Home loanOwing today ${formatMoney(must(start.inputs.balanceCents ?? undefined))}`);
    expect(start.inputs.balanceCents).not.toBe(-loan.balanceCents);
  });

  it('Simulate on a loan opens the simulator started from it, as an unsaved scenario named after it', async () => {
    const sent = watchRuns(fixtures());
    open(`/b/${B}/accounts/mortgage`);
    fireEvent.click(await screen.findByRole('link', { name: 'Simulate' }));
    await waitFor(() => expect(where()).toBe(PAGE));
    await waitFor(() => expect(picker().textContent).toContain('Home loan'));
    expect(screen.getByText('Not saved')).toBeTruthy();
    expect(screen.getByText('Started from Home loan')).toBeTruthy();
    expect(box('Minimum repayment, per month').value).toBe('3,200.00');
    expect(screen.getByText('From Loan details. If you pay extra, enter the bank’s minimum.')).toBeTruthy();
    const start = await server.api.forBudget(B).startLoanSimulation('mortgage');
    await waitFor(() => expect(sent.length).toBeGreaterThan(0));
    expect(sent.at(-1)?.body).toMatchObject({ balanceCents: start.inputs.balanceCents, minimumCents: 320_000, termMonths: null, frequency: 'monthly', advanced: false });
  });
});

describe('running', () => {
  it('sends one run 300 ms after the last change, cancels the one on its way, and draws only the answer to what is on screen', async () => {
    const sent = watchRuns(fixtures(), true);
    try {
      await openMortgage();
      await waitFor(() => expect(sent).toHaveLength(1));
      // Three changes in quick succession: one run, for the last.
      type('Balance owing', '600,000.00');
      type('Balance owing', '610,000.00');
      type('Balance owing', '620,000.00');
      await waitFor(() => expect(sent).toHaveLength(2));
      await new Promise((r) => setTimeout(r, 400));
      expect(sent).toHaveLength(2);
      expect(sent[1]?.body.balanceCents).toBe(62_000_000);
      expect(sent[0]?.signal?.aborted).toBe(true);
      // The earlier body's answer arrives late: not drawn.
      await act(async () => { sent[0]?.resolve({ ...simple, tiles: { ...simple.tiles, paidOff: '2031-01-15' } }); });
      expect(paidOffTile()).toBeNull();
      await act(async () => { sent[1]?.resolve(simple); });
      await waitFor(() => expect(paidOffTile()).toBe('Jul 2042'));
    } finally {
      for (const s of sent) s.resolve(simple);
    }
  });

  it('in Simple shows none of the Advanced boxes and still sends them as they are', async () => {
    const sent = watchRuns(fixtures());
    await openMortgage();
    expect(screen.queryByText(/Advanced settings are kept/)).toBeNull();
    expect(screen.queryByLabelText('Repayment growth, % a year')).toBeNull();
    expect(screen.queryByRole('heading', { name: 'Yearly bonus' })).toBeNull();
    await waitFor(() => expect(sent.length).toBeGreaterThan(0));
    const ex = exampleInputs();
    expect(sent.at(-1)?.body).toMatchObject({ advanced: false, repaymentGrowthBp: ex.repaymentGrowthBp, bonus: ex.bonus, redraws: ex.redraws, property: ex.property, recycling: ex.recycling });
    fireEvent.click(screen.getByRole('button', { name: 'Advanced' }));
    expect(box('Repayment growth, % a year').value).toBe('5.00');
    await waitFor(() => expect(sent.at(-1)?.body.advanced).toBe(true));
    expect(await screen.findByRole('heading', { name: 'Debt recycling at payoff' })).toBeTruthy();
  });

  it('shows a refusal’s words above the results and keeps the last good results, dimmed', async () => {
    await openMortgage();
    await waitFor(() => expect(paidOffTile()).toBe('Jul 2042'));
    type('Balance owing', '');
    expect((await screen.findByRole('alert')).textContent).toBe('The balance owing must be more than $0.00.');
    expect(results().className).toContain('stale');
    expect(paidOffTile()).toBe('Jul 2042');
  });

  it('reads money with the sum parser and refuses a box it cannot read without sending it', async () => {
    const sent = watchRuns(fixtures());
    await openMortgage();
    await waitFor(() => expect(sent.length).toBeGreaterThan(0));
    type('Balance owing', '600,000+50,000');
    type('Interest rate, % a year', '6.2%');
    await waitFor(() => expect(sent.at(-1)?.body).toMatchObject({ balanceCents: 65_000_000, rateBasisPoints: 620 }));
    const before = sent.length;
    type('Balance owing', 'a lot');
    expect((await screen.findByRole('alert')).textContent).toBe('The balance owing could not be read.');
    await new Promise((r) => setTimeout(r, 400));
    expect(sent).toHaveLength(before);
  });

  it('names a dated input it left out', async () => {
    const api = fixtures();
    const forBudget = api.forBudget.bind(api);
    server.api = { ...api, forBudget: (id) => ({ ...forBudget(id), runLoanSimulation: async () => ({ ...simple, ignored: [{ kind: 'lumpSum', date: '2026-07-15' }] }) }) };
    await openMortgage();
    expect(await screen.findByText('Left out, dated on or before the start: a lump sum on 15 Jul 2026.')).toBeTruthy();
  });
});

describe('scenarios', () => {
  it('saves changes to the scenario open, and says Not saved only while they differ', async () => {
    await openMortgage();
    expect(screen.queryByText('Not saved')).toBeNull();
    type('Your repayment, per fortnight', '2,500.00');
    expect(screen.getByText('Not saved')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(toast()).toBe('Mortgage saved.'));
    expect(screen.queryByText('Not saved')).toBeNull();
    const [listed] = await server.api.forBudget(B).listLoanScenarios();
    expect((await server.api.forBudget(B).getLoanScenario(must(listed).id)).inputs?.repaymentCents).toBe(250_000);
  });

  it('Save as asks for a name in the bar, and refuses a name already used in the server’s words', async () => {
    await openMortgage();
    fireEvent.click(screen.getByRole('button', { name: 'Save as' }));
    const name = screen.getByLabelText('Name') as HTMLInputElement;
    expect(name.value).toBe('Mortgage copy');
    fireEvent.change(name, { target: { value: 'mortgage' } });
    fireEvent.click(within(screen.getByRole('group', { name: 'Save as a new scenario' })).getByRole('button', { name: 'Save' }));
    expect((await screen.findByRole('alert')).textContent).toBe('There is already a scenario called mortgage.');
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Fixed rate' } });
    fireEvent.keyDown(screen.getByLabelText('Name'), { key: 'Enter' });
    await waitFor(() => expect(toast()).toBe('Fixed rate saved.'));
    expect(picker().textContent).toContain('Fixed rate');
    expect((await server.api.forBudget(B).listLoanScenarios()).map((s) => s.name)).toEqual(['Fixed rate', 'Mortgage']);
  });

  it('Save as answers the server’s words when the budget is full or another save clashes', async () => {
    server.api = fixtures({ loanScenarios: [{ budgetId: B, busyOnce: true }] });
    await openMortgage();
    fireEvent.click(screen.getByRole('button', { name: 'Save as' }));
    fireEvent.keyDown(screen.getByLabelText('Name'), { key: 'Enter' });
    expect((await screen.findByRole('alert')).textContent).toBe(SCENARIO_BUSY_TEXT);
    cleanup();
    server.api = fixtures({ loanScenarios: [{ budgetId: B, scenarios: Array.from({ length: 50 }, (_, i) => ({ name: `Mortgage ${String(i).padStart(2, '0')}`, accountId: null, inputs: exampleInputs() })) }] });
    open(PAGE);
    await choose(/^Mortgage 00/);
    fireEvent.click(await screen.findByRole('button', { name: 'Save as' }));
    fireEvent.keyDown(screen.getByLabelText('Name'), { key: 'Enter' });
    expect((await screen.findByRole('alert')).textContent).toBe(SCENARIO_LIMIT_TEXT);
  });

  it('renames and deletes in the bar above the inputs', async () => {
    await openMortgage();
    fireEvent.click(screen.getByRole('button', { name: 'Rename' }));
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Home' } });
    fireEvent.keyDown(screen.getByLabelText('Name'), { key: 'Enter' });
    await waitFor(() => expect(toast()).toBe('Renamed.'));
    expect(picker().textContent).toContain('Home');
    expect(screen.queryByText('Not saved')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Delete' }));
    expect(screen.getByText('Delete the scenario Home?')).toBeTruthy();
    expect(screen.queryByText('The loan itself is not changed.')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Yes, delete' }));
    await waitFor(() => expect(toast()).toBe('Home deleted.'));
    expect(await server.api.forBudget(B).listLoanScenarios()).toEqual([]);
    await waitFor(() => expect(picker().textContent).toContain('New scenario'));
  });

  it('a save over a scenario changed elsewhere shows the server’s words and keeps what is on screen', async () => {
    await openMortgage();
    const [listed] = await server.api.forBudget(B).listLoanScenarios();
    await server.api.forBudget(B).replaceLoanScenario(must(listed).id, { name: 'Mortgage', inputs: exampleInputs(), revision: 1 });
    type('Your repayment, per fortnight', '2,600.00');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect((await screen.findByRole('alert')).textContent).toBe(SCENARIO_CHANGED_TEXT);
    expect(box('Your repayment, per fortnight').value).toBe('2,600.00');
    expect(screen.getByText('Not saved')).toBeTruthy();
  });

  it('asks before opening another with changes not saved: Cancel stays, Don’t save goes', async () => {
    await openMortgage();
    type('Your repayment, per fortnight', '2,700.00');
    await choose('From your own figures');
    expect(screen.getByText('Mortgage has changes not saved.')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(box('Your repayment, per fortnight').value).toBe('2,700.00');
    await choose('From your own figures');
    fireEvent.click(screen.getByRole('button', { name: 'Don’t save' }));
    await waitFor(() => expect(picker().textContent).toContain('New scenario'));
    expect(box('Balance owing').value).toBe('');
  });

  it('the question’s Save saves and then opens the other', async () => {
    await openMortgage();
    type('Your repayment, per fortnight', '2,800.00');
    await choose(/^From Home loan/);
    fireEvent.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(picker().textContent).toContain('Home loan'));
    const [listed] = await server.api.forBudget(B).listLoanScenarios();
    expect((await server.api.forBudget(B).getLoanScenario(must(listed).id)).inputs?.repaymentCents).toBe(280_000);
  });

  it('a page left with changes not saved asks the browser’s question', async () => {
    await openMortgage();
    const quiet = new Event('beforeunload', { cancelable: true });
    window.dispatchEvent(quiet);
    expect(quiet.defaultPrevented).toBe(false);
    type('Your repayment, per fortnight', '2,900.00');
    const asked = new Event('beforeunload', { cancelable: true });
    window.dispatchEvent(asked);
    expect(asked.defaultPrevented).toBe(true);
  });

  it('a link in the app asks before leaving changes not saved: Stay keeps the page, Leave goes', async () => {
    await openMortgage();
    const nav = screen.getByRole('navigation', { name: 'Main' });
    const accounts = within(nav).getByRole('link', { name: 'Accounts' });
    const away = must(accounts.getAttribute('href') ?? undefined);
    type('Your repayment, per fortnight', '2,950.00');
    accounts.focus();
    fireEvent.click(accounts);
    const q = await screen.findByRole('alertdialog');
    expect(within(q).getByText('Mortgage has changes not saved. Leave this page?')).toBeTruthy();
    expect(where()).toBe(PAGE);
    expect(document.activeElement).toBe(within(q).getByRole('button', { name: 'Stay' }));
    fireEvent.click(within(q).getByRole('button', { name: 'Stay' }));
    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect(where()).toBe(PAGE);
    expect(box('Your repayment, per fortnight').value).toBe('2,950.00');
    await waitFor(() => expect(document.activeElement).toBe(accounts));
    fireEvent.click(accounts);
    fireEvent.keyDown(await screen.findByRole('alertdialog'), { key: 'Escape' });
    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect(where()).toBe(PAGE);
    fireEvent.click(accounts);
    fireEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Leave' }));
    await waitFor(() => expect(where()?.startsWith(away)).toBe(true));
  });

  it('Getting started in the budget menu keeps its own handler: Stay goes back to the menu’s button, Leave reopens the card', async () => {
    localStorage.setItem(`getting-started:${B}`, 'hidden');
    await openMortgage();
    type('Your repayment, per fortnight', '2,960.00');
    const menu = () => screen.getByRole('button', { name: /budget menu$/ });
    fireEvent.click(menu());
    fireEvent.click(await screen.findByRole('link', { name: 'Getting started' }));
    const q = await screen.findByRole('alertdialog');
    expect(where()).toBe(PAGE);
    // A key still held from the link answers nothing.
    expect(fireEvent.keyDown(within(q).getByRole('button', { name: 'Stay' }), { key: 'Enter', repeat: true })).toBe(false);
    fireEvent.click(within(q).getByRole('button', { name: 'Stay' }));
    await waitFor(() => expect(document.activeElement).toBe(menu()));
    expect(where()).toBe(PAGE);
    fireEvent.click(menu());
    fireEvent.click(await screen.findByRole('link', { name: 'Getting started' }));
    fireEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Leave' }));
    await waitFor(() => expect(where()).toBe(`/b/${B}/budget`));
    expect(await screen.findByRole('region', { name: 'Getting started' })).toBeTruthy();
  });

  it('a link while another question is open or a save is on its way asks nothing new and stays', async () => {
    const calls = holdCalls(fixtures(), ['replaceLoanScenario']);
    calls.on = false;
    await openMortgage();
    type('Your repayment, per fortnight', '2,970.00');
    const accounts = within(screen.getByRole('navigation', { name: 'Main' })).getByRole('link', { name: 'Accounts' });
    fireEvent.click(screen.getByRole('button', { name: 'Delete' }));
    fireEvent.click(accounts);
    expect(screen.getByText('Delete the scenario Mortgage?')).toBeTruthy();
    expect(screen.queryByText(/Leave this page\?/)).toBeNull();
    expect(where()).toBe(PAGE);
    fireEvent.click(screen.getByRole('button', { name: 'Keep' }));
    calls.on = true;
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(calls.held.length).toBe(1));
    try {
      fireEvent.click(accounts);
      expect(screen.queryByText(/Leave this page\?/)).toBeNull();
      expect(where()).toBe(PAGE);
    } finally {
      await must(calls.held[0]).release();
    }
    await waitFor(() => expect(screen.queryByText('Not saved')).toBeNull());
  });

  it('after Leave the next link moves at once, and Leave pressed twice moves once', async () => {
    await openMortgage();
    type('Your repayment, per fortnight', '2,980.00');
    const nav = () => screen.getByRole('navigation', { name: 'Main' });
    const budget = within(nav()).getByRole('link', { name: 'Budget' });
    const away = must(budget.getAttribute('href') ?? undefined);
    fireEvent.click(budget);
    const leave = within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Leave' });
    act(() => { fireEvent.click(leave); fireEvent.click(leave); });
    await waitFor(() => expect(where()?.startsWith(away)).toBe(true));
    // One move: one step back is the simulator again.
    fireEvent.click(screen.getByTestId('back'));
    await waitFor(() => expect(where()).toBe(PAGE));
    fireEvent.click(within(nav()).getByRole('link', { name: 'Budget' }));
    await waitFor(() => expect(where()?.startsWith(away)).toBe(true));
    fireEvent.click(within(nav()).getByRole('link', { name: 'Reports' }));
    await waitFor(() => expect(where()).toContain('/reports'));
  });

  it('once the changes are saved a link moves at once, asking nothing', async () => {
    await openMortgage();
    type('Your repayment, per fortnight', '2,990.00');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(screen.queryByText('Not saved')).toBeNull());
    const budget = within(screen.getByRole('navigation', { name: 'Main' })).getByRole('link', { name: 'Budget' });
    const away = must(budget.getAttribute('href') ?? undefined);
    fireEvent.click(budget);
    await waitFor(() => expect(where()?.startsWith(away)).toBe(true));
    expect(screen.queryByText(/Leave this page\?/)).toBeNull();
  });

  it('a link in the app asks nothing when nothing is unsaved', async () => {
    await openMortgage();
    const accounts = within(screen.getByRole('navigation', { name: 'Main' })).getByRole('link', { name: 'Accounts' });
    const away = must(accounts.getAttribute('href') ?? undefined);
    fireEvent.click(accounts);
    await waitFor(() => expect(where()?.startsWith(away)).toBe(true));
    expect(screen.queryByText(/Leave this page\?/)).toBeNull();
  });

  it('says a scenario that no longer reads could not be read', async () => {
    server.api = fixtures({ loanScenarios: [{ budgetId: B, scenarios: [{ name: 'Old one', accountId: null, inputs: null }] }] });
    open(PAGE);
    await choose(/^Old one/);
    expect(await screen.findByText('This scenario could not be read. Start a new one.')).toBeTruthy();
    expect(screen.queryByRole('region', { name: 'Inputs' })).toBeNull();
  });
});

describe('answers that land after the screen has moved on', () => {
  it('a Refresh answered after another scenario was opened leaves that scenario untouched', async () => {
    const api = fixtures();
    const hold = holdCalls(api, ['startLoanSimulation']);
    hold.on = false;
    open(PAGE);
    await choose(/^From Home loan/);
    await waitFor(() => expect(picker().textContent).toContain('Home loan'));
    fireEvent.click(screen.getByRole('button', { name: 'Save as' }));
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'From the loan' } });
    fireEvent.keyDown(screen.getByLabelText('Name'), { key: 'Enter' });
    await waitFor(() => expect(toast()).toBe('From the loan saved.'));
    type('Balance owing', '1.00');
    hold.on = true;
    fireEvent.click(screen.getByRole('button', { name: 'Refresh' }));
    await waitFor(() => expect(hold.held).toHaveLength(1));
    await choose(/^Mortgage/);
    fireEvent.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Don’t save' }));
    await waitFor(() => expect(picker().textContent).toContain('Mortgage'));
    await hold.held[0]?.release();
    expect(box('Balance owing').value).toBe('650,000.00');
    expect(screen.queryByText('Not saved')).toBeNull();
  });

  it('typing while Save as is on its way keeps the typing, as a change not saved', async () => {
    const hold = holdCalls(fixtures(), ['createLoanScenario']);
    await openMortgage();
    fireEvent.click(screen.getByRole('button', { name: 'Save as' }));
    fireEvent.keyDown(screen.getByLabelText('Name'), { key: 'Enter' });
    await waitFor(() => expect(hold.held).toHaveLength(1));
    type('Your repayment, per fortnight', '2,950.00');
    await hold.held[0]?.release();
    await waitFor(() => expect(toast()).toBe('Mortgage copy saved.'));
    expect(picker().textContent).toContain('Mortgage copy');
    expect(box('Your repayment, per fortnight').value).toBe('2,950.00');
    expect(screen.getByText('Not saved')).toBeTruthy();
  });

  it('of two scenarios opened one after the other, the last one chosen is the one shown', async () => {
    const hold = holdCalls(fixtures({ loanScenarios: [{ budgetId: B, scenarios: [
      { name: 'First', accountId: null, inputs: exampleInputs() }, { name: 'Second', accountId: null, inputs: { ...exampleInputs(), balanceCents: 30_000_000 } }] }] }),
    ['getLoanScenario']);
    open(PAGE);
    await choose(/^First/);
    await choose(/^Second/);
    await waitFor(() => expect(hold.held).toHaveLength(2));
    await hold.held[1]?.release();
    await hold.held[0]?.release();
    expect(picker().textContent).toContain('Second');
    expect(box('Balance owing').value).toBe('300,000.00');
  });

  it('opening the scenario already open, or the same loan again, still shows its results', async () => {
    const hold = holdCalls(fixtures(), ['getLoanScenario', 'startLoanSimulation']);
    open(PAGE);
    await choose(/^Mortgage/);
    await waitFor(() => expect(hold.held).toHaveLength(1));
    await hold.held[0]?.release();
    await waitFor(() => expect(paidOffTile()).toBe('Jul 2042'));
    await choose(/^Mortgage/);
    await waitFor(() => expect(hold.held).toHaveLength(2));
    await hold.held[1]?.release();
    await new Promise((r) => setTimeout(r, 400));
    expect(paidOffTile()).toBe('Jul 2042');
    await choose(/^From Home loan/);
    await waitFor(() => expect(hold.held).toHaveLength(3));
    await hold.held[2]?.release();
    await waitFor(() => expect(picker().textContent).toContain('Home loan'));
    await waitFor(() => expect(paidOffTile()).toBe('Jul 2042'));
    await choose(/^From Home loan/);
    fireEvent.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Don’t save' }));
    await waitFor(() => expect(hold.held).toHaveLength(4));
    await hold.held[3]?.release();
    await new Promise((r) => setTimeout(r, 400));
    expect(paidOffTile()).toBe('Jul 2042');
  });
});

describe('the bar and the finder', () => {
  it('Cancel, Keep and Escape put the focus back on the control that asked', async () => {
    await openMortgage();
    const rename = screen.getByRole('button', { name: 'Rename' });
    rename.focus();
    fireEvent.click(rename);
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(document.activeElement).toBe(rename));
    const del = screen.getByRole('button', { name: 'Delete' });
    del.focus();
    fireEvent.click(del);
    fireEvent.click(screen.getByRole('button', { name: 'Keep' }));
    await waitFor(() => expect(document.activeElement).toBe(del));
    const saveAs = screen.getByRole('button', { name: 'Save as' });
    saveAs.focus();
    fireEvent.click(saveAs);
    fireEvent.keyDown(screen.getByLabelText('Name'), { key: 'Escape' });
    await waitFor(() => expect(document.activeElement).toBe(saveAs));
  });

  it('a delete whose next scenario cannot be opened closes its question and shows the picker', async () => {
    const api = fixtures({ loanScenarios: [{ budgetId: B, scenarios: [
      { name: 'Mortgage', accountId: null, inputs: exampleInputs() }, { name: 'Other', accountId: null, inputs: exampleInputs() }] }] });
    open(PAGE);
    server.api = api;
    await choose(/^Mortgage/);
    await waitFor(() => expect(picker().textContent).toContain('Mortgage'));
    const forBudget = api.forBudget.bind(api);
    server.api = { ...api, forBudget: (id) => ({ ...forBudget(id), getLoanScenario: () => Promise.reject(new ApiError(404, 'There is no scenario with id x.')) }) };
    fireEvent.click(screen.getByRole('button', { name: 'Delete' }));
    // No click left as window.event, which would make React commit at once and hide a focus move made too early.
    vi.stubGlobal('event', undefined);
    try {
      fireEvent.click(screen.getByRole('button', { name: 'Yes, delete' }));
      await waitFor(() => expect(picker().getAttribute('aria-expanded')).toBe('true'));
      expect(screen.queryByText('Delete the scenario Mortgage?')).toBeNull();
      expect(screen.queryByRole('region', { name: 'Inputs' })).toBeNull();
      expect(picker().textContent).not.toContain('Mortgage');
      // The question's button has gone: the focus is put on the picker, never left on nothing.
      await waitFor(() => expect(document.activeElement).toBe(picker()));
    } finally {
      vi.unstubAllGlobals();
    }
  });

  it('Add as a redraw is off when the amount is available at the start, and while the results are not for what is on screen', async () => {
    const sent = watchRuns(fixtures(), true);
    const advanced = (await import('../api/fixtures/loanSimulation.advanced.json')).default as unknown as SimulationResult;
    try {
      await openMortgage();
      fireEvent.click(screen.getByRole('button', { name: 'Advanced' }));
      await waitFor(() => expect(sent.at(-1)?.body.advanced).toBe(true));
      await act(async () => { sent.at(-1)?.resolve(advanced); });
      const add = await screen.findByRole('button', { name: 'Add as a redraw' });
      expect((add as HTMLButtonElement).disabled).toBe(true);
      expect(screen.getByText('Available now. Add it under Redraws with the date you want.')).toBeTruthy();
      type('Balance owing', '640,000.00');
      await waitFor(() => expect(sent.at(-1)?.body.balanceCents).toBe(64_000_000));
      await act(async () => { sent.at(-1)?.resolve({ ...advanced, headroom: { ...must(advanced.headroom ?? undefined), fitsOn: '2028-01-13' } }); });
      await waitFor(() => expect((screen.getByRole('button', { name: 'Add as a redraw' }) as HTMLButtonElement).disabled).toBe(false));
      type('Balance owing', '630,000.00');
      expect((screen.getByRole('button', { name: 'Add as a redraw' }) as HTMLButtonElement).disabled).toBe(true);
    } finally {
      for (const s of sent) s.resolve(simple);
    }
  });
});

describe('Refresh from a loan', () => {
  it('replaces only what the loan holds, keeps everything typed (a typed minimum included) and says what changed', async () => {
    open(PAGE);
    await choose(/^From Home loan/);
    await waitFor(() => expect(picker().textContent).toContain('Home loan'));
    const loanBalance = box('Balance owing').value;
    type('Balance owing', '1,000.00');
    type('Minimum repayment, per month', '3,500.00');
    type('Your repayment, per month', '4,000.00');
    fireEvent.click(screen.getByRole('button', { name: 'Add a rate change' }));
    const [date, rate] = [must(screen.getAllByLabelText(/^Rate change \d+, date$/).at(-1)), must(screen.getAllByLabelText(/^Rate change \d+, rate/).at(-1))];
    fireEvent.change(date, { target: { value: '2027-08-01' } });
    fireEvent.change(rate, { target: { value: '5.10' } });
    fireEvent.click(screen.getByRole('button', { name: 'Refresh' }));
    await waitFor(() => expect(toast()).toBe('Balance refreshed from Home loan.'));
    expect(box('Balance owing').value).toBe(loanBalance);
    expect(box('Minimum repayment, per month').value).toBe('3,500.00');
    expect(box('Your repayment, per month').value).toBe('4,000.00');
    expect(screen.getAllByLabelText(/^Rate change \d+, rate/).map((b) => (b as HTMLInputElement).value)).toContain('5.10');
    fireEvent.click(screen.getByRole('button', { name: 'Refresh' }));
    await waitFor(() => expect(toast()).toBe('Nothing has changed on Home loan.'));
  });

  it('a start the server refuses says its words', async () => {
    const api = fixtures();
    const forBudget = api.forBudget.bind(api);
    server.api = { ...api, forBudget: (id) => ({ ...forBudget(id), startLoanSimulation: () => Promise.reject(new ApiError(400, 'This loan has nothing owing.')) }) };
    open(PAGE);
    await choose(/^From Home loan/);
    await waitFor(() => expect(toast()).toBe('This loan has nothing owing.'));
  });
});

describe('words (UI text review, 13 December 2026)', () => {
  const tipOf = (name: string) => {
    const button = screen.getByRole('button', { name });
    fireEvent.click(button);
    return must(document.getElementById(button.getAttribute('aria-controls') ?? '') ?? undefined);
  };

  it('the picker has one New heading and no start note', async () => {
    open(PAGE);
    expect(await screen.findByRole('button', { name: /^From Home loan/ })).toBeTruthy();
    const menu = must(document.getElementById('sc-menu') ?? undefined);
    expect(within(menu).getAllByRole('heading').map((h) => h.textContent)).toEqual(['Saved scenarios', 'New']);
    expect(screen.queryByText(/Choose a saved scenario/)).toBeNull();
  });

  it('a scenario from your own figures says nothing about where it started', async () => {
    open(PAGE);
    await choose('From your own figures');
    await waitFor(() => expect(picker().textContent).toContain('New scenario'));
    expect(screen.queryByText('Your own figures')).toBeNull();
    expect(screen.getByText('Empty first repayment: one month after the start.')).toBeTruthy();
    expect(screen.getByText('A negative monthly amount takes money out.')).toBeTruthy();
    expect(tipOf('About the offset').textContent).toBe('Interest is charged on the balance less the offset.');
    expect(screen.queryByText('Straight off the loan on the day.')).toBeNull();
    expect(screen.queryByText(/The new rate from that date/)).toBeNull();
  });

  it('the minimum line leaves out what the placeholder says', async () => {
    await openMortgage();
    await waitFor(() => expect(document.getElementById('minhint')?.textContent).toMatch(/^The minimum is \$[\d,]+\.\d\d a fortnight now\.$/));
  });

  it('Advanced: notes cut, LVR and debt recycling behind an i, the recycling one on or off', async () => {
    await openMortgage();
    fireEvent.click(screen.getByRole('button', { name: 'Advanced' }));
    expect(screen.queryByText(/Paid every year on that date/)).toBeNull();
    expect(screen.getByText('Money taken back out of the loan.')).toBeTruthy();
    expect(tipOf('About LVR').textContent).toBe('LVR is all debt on the property over its value; the offset is not taken off.');
    expect(tipOf('About debt recycling').textContent).toContain('borrowed back as an interest-only split and invested');
    expect(screen.queryByText(/Once a year, that share/)).toBeNull();
    fireEvent.click(screen.getByRole('checkbox', { name: 'On' }));
    expect((screen.getByRole('checkbox', { name: 'On' }) as HTMLInputElement).checked).toBe(false);
    expect(screen.getByRole('button', { name: 'About debt recycling' })).toBeTruthy();
  });

  it('results: one name for each line, the method behind an i and the advice line shown', async () => {
    const sent = watchRuns(fixtures(), true);
    const advanced = (await import('../api/fixtures/loanSimulation.advanced.json')).default as unknown as SimulationResult;
    try {
      await openMortgage();
      fireEvent.click(screen.getByRole('button', { name: 'Advanced' }));
      await waitFor(() => expect(sent.at(-1)?.body.advanced).toBe(true));
      await act(async () => { sent.at(-1)?.resolve(advanced); });
      await screen.findByRole('heading', { name: 'Debt recycling at payoff' });
      expect(screen.getByText('This is a projection, not financial or tax advice.')).toBeTruthy();
      // A caution about the figures on screen never waits for a click.
      expect(screen.getByText('Fees, fixed-rate and interest-only periods are left out.').closest('.infotip-pop')).toBeNull();
      const method = screen.getByRole('button', { name: 'About how this is worked out' });
      expect(document.getElementById(method.getAttribute('aria-controls') ?? '')?.hidden).toBe(true);
      expect(tipOf('About how this is worked out').textContent).toContain('Interest is worked out daily on the balance less the offset');
      expect(screen.getAllByText('Minimum only').length).toBeGreaterThan(0);
      expect(screen.queryByText('Against minimum repayments only')).toBeNull();
      expect(screen.queryByText('Minimum repayments only')).toBeNull();
      expect(screen.getByText('Net owing (less the offset)')).toBeTruthy();
      expect(screen.queryByText('Growth assumed')).toBeNull();
      expect(screen.queryByText('Value at payoff against total interest')).toBeNull();
      expect(tipOf('About headroom').textContent).toContain('With recycling on, the amount is held back from recycling until it is taken out.');
      expect(screen.queryByText(/Selling ends the strategy/)).toBeNull();
    } finally {
      for (const s of sent) s.resolve(simple);
    }
  });

  it('a redraw added from the finder says so verb first', async () => {
    const sent = watchRuns(fixtures(), true);
    const advanced = (await import('../api/fixtures/loanSimulation.advanced.json')).default as unknown as SimulationResult;
    try {
      await openMortgage();
      fireEvent.click(screen.getByRole('button', { name: 'Advanced' }));
      await waitFor(() => expect(sent.at(-1)?.body.advanced).toBe(true));
      await act(async () => { sent.at(-1)?.resolve({ ...advanced, headroom: { ...must(advanced.headroom ?? undefined), fitsOn: '2028-01-13' } }); });
      const add = await screen.findByRole('button', { name: 'Add as a redraw' });
      await waitFor(() => expect((add as HTMLButtonElement).disabled).toBe(false));
      expect(screen.queryByText(/It goes into Redraws/)).toBeNull();
      fireEvent.click(add);
      expect(toast()).toBe('Redraw added: $200,000.00 on 13 Jan 2028.');
    } finally {
      for (const s of sent) s.resolve(simple);
    }
  });

  it('a tile that is not paid off does not say it twice', async () => {
    const api = fixtures();
    const forBudget = api.forBudget.bind(api);
    server.api = { ...api, forBudget: (id) => ({ ...forBudget(id), runLoanSimulation: async () => ({ ...simple, tiles: { ...simple.tiles, cleared: false } }) }) };
    await openMortgage();
    expect(await screen.findByText('Within the term plus 10 years')).toBeTruthy();
  });
});

describe("the inputs' layout (owner, 13 December 2026)", () => {
  const fold = (name: string) => screen.getByRole('button', { name });
  const stored = () => JSON.parse(localStorage.getItem('sim-folds') ?? 'null') as unknown;

  it('two groups, each a heading with a fold button, and the sections under them', async () => {
    await openMortgage();
    fireEvent.click(screen.getByRole('button', { name: 'Advanced' }));
    const inputs = screen.getByRole('region', { name: 'Inputs' });
    expect(within(inputs).getAllByRole('heading', { level: 2 }).map((h) => h.textContent?.replace(/^\W+/, ''))).toEqual(['Loan details', 'Strategy']);
    const h3 = within(inputs).getAllByRole('heading', { level: 3 }).map((h) => (h.textContent ?? '').replace(/^[▾▸\s]+/, ''));
    const starts = ['Loan', 'Offset account', 'Rate changes', 'Property',
      'What you choose to pay', 'Into the offset', 'Yearly bonus', 'Lump sums', 'Redraws', 'Debt recycling'];
    expect(h3.length).toBe(starts.length);
    starts.forEach((w, i) => expect(h3[i]?.startsWith(w)).toBe(true));
    for (const name of ['Loan details', 'Strategy', 'Debt recycling']) {
      const b = fold(name);
      expect(b.getAttribute('aria-expanded')).toBe('true');
      expect(b.querySelector('span[aria-hidden="true"]')?.textContent).toBe('▾');
    }
    // The offset's balance is a detail of the loan; what goes into it is strategy.
    const details = fold('Loan details').closest('.simgroup') as HTMLElement;
    expect(within(details).getByLabelText('Balance today')).toBeTruthy();
    expect(within(details).queryByLabelText('Added each month')).toBeNull();
    expect(within(details).getByLabelText('Value today')).toBeTruthy();
    const strategy = fold('Strategy').closest('.simgroup') as HTMLElement;
    expect(within(strategy).getByLabelText('Added each month')).toBeTruthy();
    expect(within(strategy).getByLabelText('Offset money growth, % a year')).toBeTruthy();
    expect(within(strategy).getByText('A negative monthly amount takes money out.')).toBeTruthy();
  });

  it('folding Loan details hides its sections, says back what was typed, keeps the focus and is remembered', async () => {
    await openMortgage();
    const b = fold('Loan details');
    b.focus();
    fireEvent.click(b);
    expect(document.activeElement).toBe(fold('Loan details'));
    expect(fold('Loan details').getAttribute('aria-expanded')).toBe('false');
    expect(fold('Loan details').querySelector('span[aria-hidden="true"]')?.textContent).toBe('▸');
    expect(screen.queryByLabelText('Balance owing')).toBeNull();
    expect(screen.queryByLabelText('Balance today')).toBeNull();
    expect(screen.queryByRole('heading', { name: /^Rate changes/ })).toBeNull();
    const line = screen.getByText('$650,000.00 at 6.10%, paid fortnightly');
    expect(line.getAttribute('title')).toBe('$650,000.00 at 6.10%, paid fortnightly');
    expect(screen.getByLabelText('Your repayment, per fortnight')).toBeTruthy();
    expect(stored()).toEqual({ details: true, strategy: false, recycling: false });
    fireEvent.click(fold('Loan details'));
    expect(screen.getByLabelText('Balance owing')).toBeTruthy();
    expect(screen.queryByText('$650,000.00 at 6.10%, paid fortnightly')).toBeNull();
    expect(stored()).toEqual({ details: false, strategy: false, recycling: false });
  });

  it('folding Strategy hides its sections and says back what was typed, debt recycling only in Advanced', async () => {
    await openMortgage();
    fireEvent.click(fold('Strategy'));
    expect(screen.queryByLabelText('Your repayment, per fortnight')).toBeNull();
    expect(screen.queryByLabelText('Added each month')).toBeNull();
    expect(screen.queryByRole('heading', { name: /^Lump sums/ })).toBeNull();
    expect(screen.getByLabelText('Balance owing')).toBeTruthy();
    const words = 'Paying $2,100.00 a fortnight, $1,500.00 into the offset each month, 1 lump sum';
    expect(screen.getByText(words).getAttribute('title')).toBe(words);
    fireEvent.click(screen.getByRole('button', { name: 'Advanced' }));
    expect(screen.getByText(`${words}, debt recycling on`)).toBeTruthy();
    expect(screen.queryByRole('checkbox', { name: 'On' })).toBeNull();
    expect(stored()).toEqual({ details: false, strategy: true, recycling: false });
  });

  it('the Strategy line with nothing typed says the minimum is paid', async () => {
    await openMortgage();
    type('Your repayment, per fortnight', '');
    type('Added each month', '');
    fireEvent.click(screen.getByRole('button', { name: /^Remove lump sum 1/ }));
    fireEvent.click(fold('Strategy'));
    expect(screen.getByText('Paying the minimum')).toBeTruthy();
  });

  it('debt recycling folds on its own, its i and its switch staying', async () => {
    await openMortgage();
    fireEvent.click(screen.getByRole('button', { name: 'Advanced' }));
    fold('Debt recycling').focus();
    fireEvent.click(fold('Debt recycling'));
    expect(document.activeElement).toBe(fold('Debt recycling'));
    expect(fold('Debt recycling').getAttribute('aria-expanded')).toBe('false');
    expect(screen.queryByLabelText('Share recycled, %')).toBeNull();
    expect(screen.getByRole('button', { name: 'About debt recycling' })).toBeTruthy();
    expect(screen.getByRole('checkbox', { name: 'On' })).toBeTruthy();
    expect(screen.getByLabelText('Your repayment, per fortnight')).toBeTruthy();
    expect(stored()).toEqual({ details: false, strategy: false, recycling: true });
    fireEvent.click(fold('Debt recycling'));
    expect(screen.getByLabelText('Share recycled, %')).toBeTruthy();
  });

  it('folding changes nothing that is sent: the run body is the same before and after', async () => {
    const sent = watchRuns(fixtures());
    await openMortgage();
    fireEvent.click(screen.getByRole('button', { name: 'Advanced' }));
    await waitFor(() => expect(sent.at(-1)?.body.advanced).toBe(true));
    const before = sent.at(-1)?.body;
    const count = sent.length;
    fireEvent.click(fold('Debt recycling'));
    fireEvent.click(fold('Loan details'));
    fireEvent.click(fold('Strategy'));
    // A run sent now (Simple, then Advanced again) reads the folded boxes as they were.
    fireEvent.click(screen.getByRole('button', { name: 'Simple' }));
    fireEvent.click(screen.getByRole('button', { name: 'Advanced' }));
    await waitFor(() => expect(sent.length).toBeGreaterThan(count));
    await waitFor(() => expect(sent.at(-1)?.body.advanced).toBe(true));
    expect(sent.at(-1)?.body).toEqual(before);
  });

  it('in Simple the groups hold no Property, Yearly bonus, Redraws or Debt recycling', async () => {
    await openMortgage();
    expect(screen.getByRole('button', { name: 'Simple' }).getAttribute('aria-pressed')).toBe('true');
    expect(fold('Loan details')).toBeTruthy();
    expect(fold('Strategy')).toBeTruthy();
    for (const name of [/^Property/, /^Yearly bonus/, /^Redraws/, /Debt recycling$/])
      expect(screen.queryByRole('heading', { name, level: 3 })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Debt recycling' })).toBeNull();
    expect(screen.queryByLabelText('Value today')).toBeNull();
  });

  it('opens folded as stored, and a bad stored value is ignored', async () => {
    localStorage.setItem('sim-folds', JSON.stringify({ details: true, strategy: 'yes', recycling: true }));
    await openMortgage();
    fireEvent.click(screen.getByRole('button', { name: 'Advanced' }));
    expect(fold('Loan details').getAttribute('aria-expanded')).toBe('false');
    expect(fold('Strategy').getAttribute('aria-expanded')).toBe('true');
    expect(fold('Debt recycling').getAttribute('aria-expanded')).toBe('false');
    cleanup();
    localStorage.setItem('sim-folds', '{not json');
    await openMortgage();
    expect(fold('Loan details').getAttribute('aria-expanded')).toBe('true');
    expect(screen.getByLabelText('Balance owing')).toBeTruthy();
  });

  it('the repayment is named apart from the minimum, and a repayment below it says so', async () => {
    await openMortgage();
    expect(screen.getByRole('heading', { name: 'What you choose to pay' })).toBeTruthy();
    expect(box('Your repayment, per fortnight').placeholder).toBe('The minimum');
    type('Your repayment, per fortnight', '10.00');
    await waitFor(() => expect(document.getElementById('minhint')?.textContent)
      .toMatch(/^The minimum is \$[\d,]+\.\d\d a fortnight now\. Yours is below it, so the minimum is paid\.$/));
  });

  it('Effectively paid off puts its note on a line of its own, and milestone dates never wrap', async () => {
    await openMortgage();
    const dt = await screen.findByText((_, el) => el?.tagName === 'DT' && el.textContent === 'Effectively paid off(offset reaches the balance)');
    expect(dt.querySelector('br')).toBeTruthy();
    const css = await cssOf('src/styles/app.css');
    expect(css).toMatch(/\.sim \.ms dd \{[^}]*white-space: nowrap;/);
  });
});

async function cssOf(path: string): Promise<string> {
  const nodeFs = 'node:fs';
  const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(p: string, e: string): string };
  const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
  return fs.readFileSync(`${cwd}/${path}`, 'utf8');
}

// Property from a tracking account (docs/SPEC.md 4.27, owner 13 December 2026; mockups/loan-simulator.html `propOf`).
describe('the property’s Value from', () => {
  /** The invented server with the history read of `home` answered by `answer` when it is given. */
  const withHistory = (answer?: ValuationHistory) => {
    const api = fixtures();
    if (!answer) return api;
    const forBudget = api.forBudget.bind(api);
    return { ...api, forBudget: (id: string): BudgetApi => ({ ...forBudget(id), getValuations: (a: string) => (a === 'home' ? Promise.resolve(structuredClone(answer)) : forBudget(id).getValuations(a)) }) } as Api;
  };
  async function ownAdvanced() {
    open(PAGE);
    await choose(/^From your own figures/);
    await waitFor(() => expect(picker().textContent).toContain('New scenario'));
    fireEvent.click(screen.getByRole('button', { name: 'Advanced' }));
    // The accounts are read beside the scenario: wait until the property account is offered.
    await screen.findByRole('option', { name: 'Home, valuation' });
  }
  const from = () => screen.getByLabelText('Value from') as HTMLSelectElement;
  /** Property's growth (the bonus has a box of the same name). */
  const growth = () => document.getElementById('i-propGrowth') as HTMLInputElement;

  it('offers Typed in and each open property tracking account', async () => {
    await ownAdvanced();
    expect([...from().options].map((o) => o.textContent)).toEqual(['Typed in', 'Home, valuation']);
    expect(from().value).toBe('');
    expect(box('Value today').readOnly).toBe(false);
    expect(screen.queryByRole('link', { name: 'See its valuations' })).toBeNull();
  });

  it('choosing one copies the server’s value and growth as given, and the run sends the account', async () => {
    const answer: ValuationHistory = {
      valueCents: 12_345_67, latestDate: '2026-01-02', yearAgo: null, yearChangeCents: null, growthBp: 1234, growthSince: '2019-03-05',
      valuations: [{ id: 'x', date: '2026-01-02', amountCents: 1_00, changeCents: 5, growthBp: 7 }, { id: 'y', date: '2019-03-05', amountCents: 1_00, changeCents: null, growthBp: null }],
    };
    const sent = watchRuns(withHistory(answer));
    await ownAdvanced();
    type('Balance owing', '500,000.00');
    type('Interest rate, % a year', '6.00');
    fireEvent.change(from(), { target: { value: 'home' } });
    await waitFor(() => expect(box('Value today').value).toBe('12,345.67'));
    expect(growth().value).toBe('12.34');
    expect(box('Value today').readOnly).toBe(true);
    expect(toast()).toBe('Value and growth filled in from Home, valuation.');
    const note = screen.getByText(/^Latest valuation of Home, valuation/);
    expect(note.textContent).toBe('Latest valuation of Home, valuation, 2 Jan 2026. It has grown 12.3% a year on average since Mar 2019. See its valuations');
    expect(within(note).getByRole('link', { name: 'See its valuations' }).getAttribute('href')).toBe(`/b/${B}/accounts/home`);
    await waitFor(() => expect(sent.at(-1)?.body.property).toEqual({ valueCents: 12_345_67, growthBp: 1234, accountId: 'home' }));
  });

  it('with no growth to read, copies the value only and leaves the growth as typed', async () => {
    await ownAdvanced();
    server.api = withHistory({ valueCents: 50_000_000, latestDate: '2026-11-01', yearAgo: null, yearChangeCents: null, growthBp: null, growthSince: null,
      valuations: [{ id: 'x', date: '2026-11-01', amountCents: 50_000_000, changeCents: null, growthBp: null }] });
    fireEvent.change(growth(), { target: { value: '4.5' } });
    fireEvent.change(from(), { target: { value: 'home' } });
    await waitFor(() => expect(box('Value today').value).toBe('500,000.00'));
    expect(growth().value).toBe('4.5');
    expect(toast()).toBe('Value filled in from Home, valuation.');
    expect(screen.getByText(/^Latest valuation of Home, valuation/).textContent).toBe('Latest valuation of Home, valuation, 1 Nov 2026. See its valuations');
  });

  it('Typed in clears the account and leaves the figures to edit', async () => {
    const sent = watchRuns(fixtures());
    await ownAdvanced();
    type('Balance owing', '500,000.00');
    type('Interest rate, % a year', '6.00');
    fireEvent.change(from(), { target: { value: 'home' } });
    await waitFor(() => expect(box('Value today').value).toBe('780,000.00'));
    expect(growth().value).toBe('2.98');
    fireEvent.change(from(), { target: { value: '' } });
    expect(box('Value today').value).toBe('780,000.00');
    expect(box('Value today').readOnly).toBe(false);
    expect(screen.queryByRole('link', { name: 'See its valuations' })).toBeNull();
    await waitFor(() => expect(sent.at(-1)?.body.property).toEqual({ valueCents: 78_000_000, growthBp: 298, accountId: null }));
  });

  it('Refresh shows with a linked property in Advanced, re-reads only its value and names it', async () => {
    await ownAdvanced();
    expect(screen.queryByRole('button', { name: 'Refresh' })).toBeNull();
    fireEvent.change(from(), { target: { value: 'home' } });
    await waitFor(() => expect(box('Value today').value).toBe('780,000.00'));
    fireEvent.change(growth(), { target: { value: '5.00' } });
    fireEvent.click(screen.getByRole('button', { name: 'Refresh' }));
    await waitFor(() => expect(toast()).toBe('Nothing has changed on Home, valuation.'));
    const latest = (await server.api.forBudget(B).getValuations('home')).valuations[0];
    await server.api.forBudget(B).editValuation(must(latest).id, { amountCents: 79_500_000 });
    fireEvent.click(screen.getByRole('button', { name: 'Refresh' }));
    await waitFor(() => expect(toast()).toBe('Property value refreshed from Home, valuation.'));
    expect(box('Value today').value).toBe('795,000.00');
    expect(growth().value).toBe('5.00');
    // In Simple the property is not counted, so there is nothing to refresh.
    fireEvent.click(screen.getByRole('button', { name: 'Simple' }));
    expect(screen.queryByRole('button', { name: 'Refresh' })).toBeNull();
  });

  it('Refresh from a loan with a linked property names both', async () => {
    open(PAGE);
    await choose(/^From Home loan/);
    await waitFor(() => expect(picker().textContent).toContain('Home loan'));
    fireEvent.click(screen.getByRole('button', { name: 'Advanced' }));
    await screen.findByRole('option', { name: 'Home, valuation' });
    fireEvent.change(from(), { target: { value: 'home' } });
    await waitFor(() => expect(box('Value today').value).toBe('780,000.00'));
    type('Balance owing', '1.00');
    const latest = (await server.api.forBudget(B).getValuations('home')).valuations[0];
    await server.api.forBudget(B).editValuation(must(latest).id, { amountCents: 79_500_000 });
    fireEvent.click(screen.getByRole('button', { name: 'Refresh' }));
    await waitFor(() => expect(toast()).toBe('Balance and property value refreshed from Home loan and Home, valuation.'));
    expect(box('Value today').value).toBe('795,000.00');
  });

  it('the link is set only once the read has answered; a read that fails leaves Value from as it was', async () => {
    const api = fixtures();
    const hold = holdCalls(api, ['getValuations']);
    await ownAdvanced();
    type('Value today', '500,000.00');
    fireEvent.change(from(), { target: { value: 'home' } });
    await waitFor(() => expect(hold.held).toHaveLength(1));
    // On its way: still Typed in, the box still the person's.
    expect(from().value).toBe('');
    expect(box('Value today').readOnly).toBe(false);
    await act(async () => { hold.held[0]?.fail(new ApiError(500, 'Could not read the valuations.')); });
    await waitFor(() => expect(toast()).toBe('Could not read the valuations.'));
    expect(from().value).toBe('');
    expect(box('Value today').value).toBe('500,000.00');
    fireEvent.change(from(), { target: { value: 'home' } });
    await waitFor(() => expect(hold.held).toHaveLength(2));
    await hold.held[1]?.release();
    await waitFor(() => expect(from().value).toBe('home'));
    expect(box('Value today').value).toBe('780,000.00');
    expect(box('Value today').readOnly).toBe(true);
  });

  it('of two choices on their way, the last one wins', async () => {
    const api = fixtures();
    const flat = await api.forBudget(B).createAccount({ name: 'Flat', group: 'tracking', trackingKind: 'property', asAt: '2026-06-01', openingCents: 45_000_000 });
    const hold = holdCalls(api, ['getValuations']);
    await ownAdvanced();
    await screen.findByRole('option', { name: 'Flat' });
    fireEvent.change(from(), { target: { value: 'home' } });
    await waitFor(() => expect(hold.held).toHaveLength(1));
    // The second choice answers at once; the first is released after it.
    hold.on = false;
    fireEvent.change(from(), { target: { value: flat.id } });
    await waitFor(() => expect(from().value).toBe(flat.id));
    expect(box('Value today').value).toBe('450,000.00');
    await hold.held[0]?.release();
    expect(from().value).toBe(flat.id);
    expect(box('Value today').value).toBe('450,000.00');
    expect(toast()).toBe('Value filled in from Flat.');
  });

  it('a growth outside what the simulator takes is not copied; the value is', async () => {
    server.api = withHistory({ valueCents: 50_000_000, latestDate: '2026-11-01', yearAgo: null, yearChangeCents: null, growthBp: 2_500, growthSince: '2025-11-01',
      valuations: [{ id: 'x', date: '2026-11-01', amountCents: 50_000_000, changeCents: 1, growthBp: 2_500 }, { id: 'y', date: '2025-11-01', amountCents: 40_000_000, changeCents: null, growthBp: null }] });
    await ownAdvanced();
    fireEvent.change(growth(), { target: { value: '4' } });
    fireEvent.change(from(), { target: { value: 'home' } });
    await waitFor(() => expect(box('Value today').value).toBe('500,000.00'));
    expect(growth().value).toBe('4');
    expect(toast()).toBe('Value filled in from Home, valuation.');
    // The note still says the account's growth.
    expect(screen.getByText(/^Latest valuation of Home, valuation/).textContent).toContain('It has grown 25.0% a year on average since Nov 2025.');
  });

  it('a stored account that is no longer a property account opens as Typed in, the figures kept', async () => {
    const api = fixtures();
    server.api = api;
    const inputs = { ...exampleInputs(true), property: { valueCents: 78_000_000, growthBp: 298, accountId: 'home' } };
    await api.forBudget(B).createLoanScenario({ name: 'Linked', accountId: null, inputs });
    await api.forBudget(B).closeAccount('home');
    open(PAGE);
    await choose(/^Linked/);
    await waitFor(() => expect(picker().textContent).toContain('Linked'));
    fireEvent.click(screen.getByRole('button', { name: 'Advanced' }));
    expect(from().value).toBe('');
    expect(box('Value today').value).toBe('780,000.00');
    expect(box('Value today').readOnly).toBe(false);
  });
});
