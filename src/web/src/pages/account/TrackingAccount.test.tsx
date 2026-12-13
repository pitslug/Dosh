import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api, BudgetApi } from '../../api/api';
import type { ValuationEdit, ValuationHistory, ValuationRequest } from '../../api/types';

// A tracking account's page (docs/SPEC.md 4.29, mockups/tracking.html): its valuations as a history, every figure the
// server's, with add, edit in place and delete asked in the bar above the table.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  // The fixtures' day, so the add row's date and the server's 'today' agree.
  return { ...real, useFixtures: false, api, fixtureToday: '2026-12-10' };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');
const { accountPath } = await import('../../budgets/paths');
const { ApiError } = await import('../../api/api');

const B = FIXTURE_BUDGET_ID;

interface Calls { add: [string, ValuationRequest][]; edit: [string, ValuationEdit][]; del: string[] }
/** The invented server, with every valuation write recorded and, if given, the history read answered by `history`. */
function serve(history?: (accountId: string) => ValuationHistory | undefined): Calls {
  const calls: Calls = { add: [], edit: [], del: [] };
  const api = createFixtureApi({ signedIn: true });
  const forBudget = api.forBudget.bind(api);
  server.api = {
    ...api,
    forBudget: (id: string): BudgetApi => {
      const b = forBudget(id);
      return {
        ...b,
        getValuations: (accountId) => { const h = history?.(accountId); return h ? Promise.resolve(structuredClone(h)) : b.getValuations(accountId); },
        addValuation: (accountId, body) => { calls.add.push([accountId, body]); return b.addValuation(accountId, body); },
        editValuation: (vid, body) => { calls.edit.push([vid, body]); return b.editValuation(vid, body); },
        deleteValuation: (vid) => { calls.del.push(vid); return b.deleteValuation(vid); },
      };
    },
  };
  return calls;
}

function open(accountId = 'home') {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[accountPath(B, accountId)]}><App /></MemoryRouter>
    </QueryClientProvider>,
  );
  return qc;
}

beforeEach(() => { sessionStorage.clear(); serve(); });
afterEach(() => { cleanup(); localStorage.clear(); });

const history = () => screen.getByRole('region', { name: 'Valuations' });
const table = () => within(history()).getByRole('table');
const bodyRows = () => within(table()).getAllByRole('row').slice(1);
const cells = (row: HTMLElement) => within(row).getAllByRole('cell').map((c) => c.textContent ?? '');
const toast = () => document.getElementById('toast')?.textContent;
const fact = (name: string) => {
  const f = screen.getByText(name, { selector: '.fact span' }).parentElement as HTMLElement;
  return { value: f.querySelector('b')?.textContent, line: f.querySelector('small')?.textContent };
};
const addButton = () => within(history()).getByRole('button', { name: '+ Add valuation' });
const dateBox = () => within(table()).getByLabelText('Date') as HTMLInputElement;
const valueBox = () => within(table()).getByLabelText('Value') as HTMLInputElement;
async function loaded(name = 'Home, valuation') {
  await screen.findByRole('heading', { level: 1, name });
  await waitFor(() => expect(bodyRows().length).toBeGreaterThan(0));
}

/** An answer whose figures no client could work out from its rows: the page must show these as given. */
const ODD: ValuationHistory = {
  valueCents: 12_345_67, latestDate: '2026-01-02',
  yearAgo: { date: '2025-12-10', valueCents: 1_000_00 }, yearChangeCents: 99_900,
  growthBp: 1234, growthSince: '2019-03-05',
  valuations: [
    { id: 'n', date: '2026-09-30', amountCents: 500_000_00, changeCents: 100, growthBp: -250 },
    { id: 'm', date: '2026-03-31', amountCents: 400_000_00, changeCents: -7_00, growthBp: 25 },
    { id: 'o', date: '2018-05-14', amountCents: 1_00, changeCents: null, growthBp: null },
  ],
};

describe('the page', () => {
  it('names the account, its kind, and that it is not in the budget', async () => {
    open();
    await loaded();
    expect(screen.getByText('Property. Tracking account, not in the budget.')).toBeTruthy();
  });

  it('shows the server’s figures as given, never its own', async () => {
    serve((id) => (id === 'home' ? ODD : undefined));
    open();
    await loaded();
    expect(fact('Value')).toEqual({ value: '$12,345.67', line: 'Latest valuation, 2 Jan 2026' });
    expect(fact('Change in 12 months')).toEqual({ value: '+$999.00', line: 'From $1,000.00 on 10 Dec 2025' });
    expect(fact('Growth a year')).toEqual({ value: '12.3%', line: 'On average since Mar 2019' });
    expect(bodyRows().map(cells)).toEqual([
      ['30 Sep 2026latest', '$500,000.00', '+$1.00', '−2.5%', 'EditDelete'],
      ['31 Mar 2026', '$400,000.00', '−$7.00', '+0.3%', 'EditDelete'],
      ['14 May 2018', '$1.00', 'First valuation', '–', 'EditDelete'],
    ]);
    // Rises in --ok, falls in --over, by the server's change.
    const [n, m, o] = bodyRows();
    expect(n?.querySelectorAll('td.up')).toHaveLength(2);
    expect(m?.querySelectorAll('td.down')).toHaveLength(2);
    expect(o?.querySelectorAll('td.up, td.down')).toHaveLength(0);
  });

  it('says what is missing when there is no valuation a year ago and no growth', async () => {
    serve((id) => (id === 'home' ? { ...ODD, yearAgo: null, yearChangeCents: null, growthBp: null, growthSince: null, valuations: ODD.valuations.slice(2) } : undefined));
    open();
    await loaded();
    expect(fact('Change in 12 months')).toEqual({ value: '–', line: 'No valuation a year ago' });
    expect(fact('Growth a year')).toEqual({ value: '–', line: 'Needs two valuations' });
  });

  it('charts the valuations, a dot at each, with the count and the note under the table', async () => {
    open();
    await loaded();
    const card = screen.getByRole('heading', { level: 2, name: 'Value over time' }).closest('section') as HTMLElement;
    expect(within(card).getByText('7 valuations')).toBeTruthy();
    const chart = within(card).getByRole('img');
    expect(chart.getAttribute('aria-label')).toBe('Value of Home, valuation from May 2018 to today: $610,000.00 to $780,000.00.');
    expect(chart.querySelectorAll('circle.dot')).toHaveLength(7);
    expect(chart.querySelector('circle.dot title')?.textContent).toBe('14 May 2018: $610,000.00');
    expect(within(history()).getByText('One valuation a day. The value holds until the next one.')).toBeTruthy();
  });

  it('explains growth a year behind an i', async () => {
    open();
    await loaded();
    const i = within(table()).getByRole('button', { name: 'About growth a year' });
    fireEvent.click(i);
    expect(i.parentElement?.textContent).toContain('How fast the value grew between this valuation and the one before, as a yearly rate.');
    expect(i.parentElement?.textContent).toContain('The figure at the top is the same, from the first valuation to the latest.');
  });
});

describe('adding and editing', () => {
  it('+ Add valuation opens a row at the top dated today, the focus in its value; Enter saves it', async () => {
    const calls = serve();
    open();
    await loaded();
    fireEvent.click(addButton());
    expect(bodyRows()[0]?.classList.contains('editing')).toBe(true);
    expect(dateBox().value).toBe('2026-12-10');
    expect(valueBox().value).toBe('');
    await waitFor(() => expect(document.activeElement).toBe(valueBox()));
    expect((addButton() as HTMLButtonElement).disabled).toBe(true);
    fireEvent.change(valueBox(), { target: { value: '790,000' } });
    fireEvent.keyDown(valueBox(), { key: 'Enter' });
    await waitFor(() => expect(toast()).toBe('Valuation of 10 Dec 2026 saved.'));
    expect(calls.add).toEqual([['home', { date: '2026-12-10', amountCents: 79_000_000 }]]);
    await waitFor(() => expect(cells(bodyRows()[0] as HTMLElement)[0]).toBe('10 Dec 2026latest'));
    expect(within(table()).queryByLabelText('Value')).toBeNull();
    expect(document.activeElement).toBe(addButton());
    // The account's value follows: the facts and the side panel.
    await waitFor(() => expect(fact('Value').value).toBe('$790,000.00'));
  });

  it('Edit opens the row in place with its figures; Save sends only what changed', async () => {
    const calls = serve();
    open();
    await loaded();
    fireEvent.click(within(table()).getByRole('button', { name: 'Edit the valuation of 31 Mar 2026' }));
    expect(bodyRows()[1]?.classList.contains('editing')).toBe(true);
    expect(dateBox().value).toBe('2026-03-31');
    expect(valueBox().value).toBe('762,000.00');
    await waitFor(() => expect(document.activeElement).toBe(valueBox()));
    fireEvent.change(valueBox(), { target: { value: '765,000.00' } });
    fireEvent.click(within(table()).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(toast()).toBe('Valuation of 31 Mar 2026 saved.'));
    expect(calls.edit).toEqual([['v-home-6', { amountCents: 76_500_000 }]]);
    await waitFor(() => expect(cells(bodyRows()[1] as HTMLElement).slice(0, 3)).toEqual(['31 Mar 2026', '$765,000.00', '+$15,000.00']));
    expect(document.activeElement).toBe(addButton());
  });

  it('a refusal shows the server’s words under the table, keeps what was typed, and puts the focus on the box it names', async () => {
    const calls = serve();
    open();
    await loaded();
    fireEvent.click(within(table()).getByRole('button', { name: 'Edit the valuation of 30 Sep 2026' }));
    fireEvent.change(dateBox(), { target: { value: '2026-03-31' } });
    fireEvent.change(valueBox(), { target: { value: '781,000' } });
    fireEvent.keyDown(valueBox(), { key: 'Enter' });
    const err = await within(history()).findByRole('alert');
    expect(err.textContent).toBe('There is already a valuation on 31 Mar 2026. Edit that one instead.');
    expect(calls.edit).toEqual([['v-home-7', { date: '2026-03-31', amountCents: 78_100_000 }]]);
    expect(dateBox().value).toBe('2026-03-31');
    expect(valueBox().value).toBe('781,000');
    expect(dateBox().getAttribute('aria-invalid')).toBe('true');
    await waitFor(() => expect(document.activeElement).toBe(dateBox()));
  });

  it('a refused value puts the focus on the value box', async () => {
    serve();
    open();
    await loaded();
    fireEvent.click(addButton());
    fireEvent.change(valueBox(), { target: { value: '-5' } });
    fireEvent.keyDown(valueBox(), { key: 'Enter' });
    expect((await within(history()).findByRole('alert')).textContent).toBe('A value cannot be below $0.00.');
    expect(valueBox().getAttribute('aria-invalid')).toBe('true');
    expect(dateBox().getAttribute('aria-invalid')).toBeNull();
    await waitFor(() => expect(document.activeElement).toBe(valueBox()));
  });

  it('a value no parser can read is said in words and sends nothing', async () => {
    const calls = serve();
    open();
    await loaded();
    fireEvent.click(addButton());
    fireEvent.change(valueBox(), { target: { value: 'lots' } });
    fireEvent.click(within(table()).getByRole('button', { name: 'Save' }));
    expect((await within(history()).findByRole('alert')).textContent).toBe('Enter the value, such as 780,000.00.');
    expect(calls.add).toEqual([]);
  });

  it('Escape and Cancel close the row unsaved, the focus back on + Add valuation; a held Escape does nothing', async () => {
    const calls = serve();
    open();
    await loaded();
    fireEvent.click(addButton());
    fireEvent.change(valueBox(), { target: { value: '1' } });
    expect(fireEvent.keyDown(valueBox(), { key: 'Escape', repeat: true })).toBe(false);
    expect(within(table()).queryByLabelText('Value')).not.toBeNull();
    fireEvent.keyDown(valueBox(), { key: 'Escape' });
    expect(within(table()).queryByLabelText('Value')).toBeNull();
    expect(document.activeElement).toBe(addButton());
    fireEvent.click(within(table()).getByRole('button', { name: 'Edit the valuation of 30 Sep 2026' }));
    fireEvent.click(within(table()).getByRole('button', { name: 'Cancel' }));
    expect(within(table()).queryByLabelText('Value')).toBeNull();
    expect(document.activeElement).toBe(addButton());
    expect(calls.add).toEqual([]);
    expect(calls.edit).toEqual([]);
  });

  it('a held Enter saves nothing', async () => {
    const calls = serve();
    open();
    await loaded();
    fireEvent.click(addButton());
    fireEvent.change(valueBox(), { target: { value: '1' } });
    expect(fireEvent.keyDown(valueBox(), { key: 'Enter', repeat: true })).toBe(false);
    expect(calls.add).toEqual([]);
  });
});

describe('deleting', () => {
  it('asks in the bar above the table; Delete deletes, with the focus back on + Add valuation', async () => {
    const calls = serve();
    open();
    await loaded();
    fireEvent.click(within(table()).getByRole('button', { name: 'Delete the valuation of 30 Sep 2026' }));
    const ask = within(history()).getByRole('alertdialog');
    expect(within(ask).getByText('Delete the valuation of 30 Sep 2026?')).toBeTruthy();
    const yes = within(ask).getByRole('button', { name: 'Delete' });
    await waitFor(() => expect(document.activeElement).toBe(yes));
    // While it asks, only Enter, Escape and Tab act.
    expect(fireEvent.keyDown(yes, { key: 'a' })).toBe(false);
    // Enter on the button is the button's own: the browser presses it (jsdom does not, so the test clicks).
    expect(fireEvent.keyDown(yes, { key: 'Enter' })).toBe(true);
    fireEvent.click(yes);
    await waitFor(() => expect(toast()).toBe('Valuation of 30 Sep 2026 deleted.'));
    expect(calls.del).toEqual(['v-home-7']);
    await waitFor(() => expect(bodyRows()).toHaveLength(6));
    expect(cells(bodyRows()[0] as HTMLElement)[0]).toBe('31 Mar 2026latest');
    expect(within(history()).queryByRole('alertdialog')).toBeNull();
    expect(document.activeElement).toBe(addButton());
  });

  it('Escape and Cancel put the question away and delete nothing', async () => {
    const calls = serve();
    open();
    await loaded();
    fireEvent.click(within(table()).getByRole('button', { name: 'Delete the valuation of 31 Mar 2026' }));
    fireEvent.keyDown(within(history()).getByRole('alertdialog'), { key: 'Escape' });
    expect(within(history()).queryByRole('alertdialog')).toBeNull();
    expect(document.activeElement).toBe(addButton());
    fireEvent.click(within(table()).getByRole('button', { name: 'Delete the valuation of 31 Mar 2026' }));
    fireEvent.click(within(within(history()).getByRole('alertdialog')).getByRole('button', { name: 'Cancel' }));
    expect(within(history()).queryByRole('alertdialog')).toBeNull();
    expect(calls.del).toEqual([]);
  });

  it('deleting the last valuation is refused in the server’s words', async () => {
    serve();
    const qc = open();
    await loaded();
    const made = await server.api.forBudget(B).createAccount({ name: 'Car', group: 'tracking', trackingKind: 'other', asAt: '2026-06-01', openingCents: 1_500_000 });
    cleanup();
    qc.clear();
    open(made.id);
    await loaded('Car');
    expect(screen.getByText('Other. Tracking account, not in the budget.')).toBeTruthy();
    fireEvent.click(within(table()).getByRole('button', { name: 'Delete the valuation of 1 Jun 2026' }));
    fireEvent.click(within(within(history()).getByRole('alertdialog')).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(within(history()).getByRole('alert').textContent)
      .toBe("This is the account's only valuation, and its value comes from it. Add another before deleting this one."));
    expect(bodyRows()).toHaveLength(1);
  });
});

/** Lays `patch` over the budget API now being served (after `serve`), each method given the one it replaces. */
function override(patch: (b: BudgetApi) => Partial<BudgetApi>) {
  const api = server.api;
  const forBudget = api.forBudget.bind(api);
  server.api = { ...api, forBudget: (id: string): BudgetApi => { const b = forBudget(id); return { ...b, ...patch(b) }; } };
}

describe('review: keys, codes and answers that land late', () => {
  it('Enter and Space on Cancel in the delete bar are left to the button: nothing is deleted', async () => {
    const calls = serve();
    const qc = open();
    await loaded();
    fireEvent.click(within(table()).getByRole('button', { name: 'Delete the valuation of 30 Sep 2026' }));
    const cancel = within(within(history()).getByRole('alertdialog')).getByRole('button', { name: 'Cancel' });
    expect(fireEvent.keyDown(cancel, { key: 'Enter' })).toBe(true);
    expect(fireEvent.keyDown(cancel, { key: ' ' })).toBe(true);
    // A held Enter on a button is still ignored.
    expect(fireEvent.keyDown(cancel, { key: 'Enter', repeat: true })).toBe(false);
    await waitFor(() => expect(qc.isFetching()).toBe(0));
    expect(calls.del).toEqual([]);
  });

  it('Enter and Space on Cancel in the edit row are left to the button: nothing is saved', async () => {
    const calls = serve();
    const qc = open();
    await loaded();
    fireEvent.click(within(table()).getByRole('button', { name: 'Edit the valuation of 30 Sep 2026' }));
    fireEvent.change(valueBox(), { target: { value: '1' } });
    const cancel = within(table()).getByRole('button', { name: 'Cancel' });
    expect(fireEvent.keyDown(cancel, { key: 'Enter' })).toBe(true);
    expect(fireEvent.keyDown(cancel, { key: ' ' })).toBe(true);
    await waitFor(() => expect(qc.isFetching()).toBe(0));
    expect(calls.edit).toEqual([]);
    expect(calls.add).toEqual([]);
  });

  it('a date after today marks the date box, by its code', async () => {
    serve();
    open();
    await loaded();
    fireEvent.click(addButton());
    fireEvent.change(dateBox(), { target: { value: '2026-12-11' } });
    fireEvent.change(valueBox(), { target: { value: '1' } });
    fireEvent.keyDown(valueBox(), { key: 'Enter' });
    expect((await within(history()).findByRole('alert')).textContent).toBe('A valuation cannot be dated after today.');
    expect(dateBox().getAttribute('aria-invalid')).toBe('true');
    await waitFor(() => expect(document.activeElement).toBe(dateBox()));
  });

  it('a refusal with no code marks no box and leaves the focus where it was, whatever its words say', async () => {
    serve();
    override(() => ({ addValuation: () => Promise.reject(new ApiError(400, 'The date and the value could not be saved.')) }));
    open();
    await loaded();
    fireEvent.click(addButton());
    fireEvent.change(valueBox(), { target: { value: '1' } });
    valueBox().focus();
    fireEvent.keyDown(valueBox(), { key: 'Enter' });
    expect((await within(history()).findByRole('alert')).textContent).toBe('The date and the value could not be saved.');
    expect(dateBox().getAttribute('aria-invalid')).toBeNull();
    expect(valueBox().getAttribute('aria-invalid')).toBeNull();
    expect(document.activeElement).toBe(valueBox());
  });

  it('a save answered after another row was opened leaves that row open and unmarked', async () => {
    serve();
    let settle: (ok: boolean) => void = () => undefined;
    override((b) => ({
      addValuation: (id, body) => new Promise((resolve, reject) => {
        settle = (ok) => (ok ? b.addValuation(id, body).then(resolve, reject) : reject(new ApiError(400, 'A value cannot be below $0.00.', null, 'valuation_below_zero')));
      }),
    }));
    open();
    await loaded();
    fireEvent.click(addButton());
    fireEvent.change(valueBox(), { target: { value: '1' } });
    fireEvent.keyDown(valueBox(), { key: 'Enter' });
    fireEvent.keyDown(valueBox(), { key: 'Escape' });
    fireEvent.click(within(table()).getByRole('button', { name: 'Edit the valuation of 31 Mar 2026' }));
    valueBox().focus();
    await act(async () => { settle(false); await Promise.resolve(); });
    expect(within(history()).queryByRole('alert')).toBeNull();
    expect(valueBox().getAttribute('aria-invalid')).toBeNull();
    expect(dateBox().value).toBe('2026-03-31');
    expect(document.activeElement).toBe(valueBox());
    // The same for a save that lands: the row open now stays open.
    fireEvent.keyDown(valueBox(), { key: 'Escape' });
    fireEvent.click(addButton());
    fireEvent.change(valueBox(), { target: { value: '2' } });
    fireEvent.keyDown(valueBox(), { key: 'Enter' });
    fireEvent.keyDown(valueBox(), { key: 'Escape' });
    fireEvent.click(within(table()).getByRole('button', { name: 'Edit the valuation of 31 Mar 2026' }));
    await act(async () => { settle(true); await new Promise((r) => setTimeout(r, 20)); });
    await waitFor(() => expect(cells(bodyRows()[0] as HTMLElement)[0]).toBe('10 Dec 2026latest'));
    expect(dateBox().value).toBe('2026-03-31');
    expect(document.activeElement).toBe(valueBox());
  });

  it('a row being edited that is deleted elsewhere goes, and + Add valuation works again', async () => {
    serve();
    const qc = open();
    await loaded();
    fireEvent.click(within(table()).getByRole('button', { name: 'Edit the valuation of 31 Mar 2026' }));
    expect((addButton() as HTMLButtonElement).disabled).toBe(true);
    await waitFor(() => expect(document.activeElement).toBe(valueBox()));
    await server.api.forBudget(B).deleteValuation('v-home-6');
    await act(async () => { await qc.invalidateQueries(); });
    await waitFor(() => expect(within(table()).queryByLabelText('Value')).toBeNull());
    expect((addButton() as HTMLButtonElement).disabled).toBe(false);
    // The focus was in the row that went: it moves to + Add valuation, never to nothing.
    await waitFor(() => expect(document.activeElement).toBe(addButton()));
  });

  it('a failed refresh shows its words while the history stays on screen', async () => {
    serve();
    const qc = open();
    await loaded();
    override(() => ({ getValuations: () => Promise.reject(new ApiError(500, 'Could not read the valuations.')) }));
    await act(async () => { await qc.invalidateQueries(); });
    expect((await screen.findByText('Could not read the valuations.')).getAttribute('role')).toBe('alert');
    expect(bodyRows()).toHaveLength(7);
  });
});

describe('review: the opening token and held keys', () => {
  it('a first add answered after a second add row opened neither closes nor marks the second', async () => {
    serve();
    const settles: ((ok: boolean) => void)[] = [];
    override((b) => ({
      addValuation: (id, body) => new Promise((resolve, reject) => {
        settles.push((ok) => (ok ? b.addValuation(id, body).then(resolve, reject) : reject(new ApiError(400, 'A value cannot be below $0.00.', null, 'valuation_below_zero'))));
      }),
    }));
    open();
    await loaded();
    fireEvent.click(addButton());
    fireEvent.change(valueBox(), { target: { value: '1' } });
    fireEvent.keyDown(valueBox(), { key: 'Enter' });
    fireEvent.keyDown(valueBox(), { key: 'Escape' });
    fireEvent.click(addButton());
    fireEvent.change(valueBox(), { target: { value: '22' } });
    await act(async () => { settles[0]?.(false); await Promise.resolve(); });
    expect(within(history()).queryByRole('alert')).toBeNull();
    expect(valueBox().getAttribute('aria-invalid')).toBeNull();
    // A first save that lands: the second add row, both with no id, stays open as typed.
    fireEvent.keyDown(valueBox(), { key: 'Escape' });
    fireEvent.click(addButton());
    fireEvent.change(valueBox(), { target: { value: '3' } });
    fireEvent.keyDown(valueBox(), { key: 'Enter' });
    fireEvent.keyDown(valueBox(), { key: 'Escape' });
    fireEvent.click(addButton());
    fireEvent.change(valueBox(), { target: { value: '44' } });
    await act(async () => { settles[1]?.(true); await new Promise((r) => setTimeout(r, 0)); });
    await waitFor(() => expect(toast()).toBe('Valuation of 10 Dec 2026 saved.'));
    expect(valueBox().value).toBe('44');
  });

  it('+ Add valuation ignores a held key, so a held Enter cannot open an add row again', async () => {
    serve();
    open();
    await loaded();
    expect(fireEvent.keyDown(addButton(), { key: 'Enter', repeat: true })).toBe(false);
    expect(fireEvent.keyDown(addButton(), { key: ' ', repeat: true })).toBe(false);
    expect(fireEvent.keyDown(addButton(), { key: 'Enter' })).toBe(true);
  });
});
