import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, useLocation, useNavigate } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api, BudgetApi } from '../api/api';
import type { BalancesReport, ProfitLossReport, ReportAnswers, ReportFilters, ReportTab, SpendingReport, SpendingTransaction } from '../api/types';

// The whole app against the invented server, fresh for each test.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../api/fixtures');
const { reportBudgetGone } = await import('../api/budgetGone');
const { formatMoney } = await import('../money');
const { App } = await import('../App');
const profitLoss = (await import('../api/fixtures/reports.profitLoss.json')).default as unknown as ProfitLossReport;
const balances = (await import('../api/fixtures/reports.balances.json')).default as unknown as BalancesReport;
const spendingFocus = (await import('../api/fixtures/reports.spendingFocus.json')).default as unknown as SpendingReport;
const { accountPath } = await import('../budgets/paths');

const B = FIXTURE_BUDGET_ID;
const PAGE = `/b/${B}/reports`;

function Where() {
  const { pathname, search } = useLocation();
  const navigate = useNavigate();
  return <><output data-testid="where">{pathname + search}</output><button type="button" onClick={() => navigate(-1)}>Back (test)</button></>;
}
const where = () => screen.getByTestId('where').textContent;

function open(url: string) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[url]}>
        <App />
        <Where />
      </MemoryRouter>
    </QueryClientProvider>,
  );
  return qc;
}

const fixtures = () => createFixtureApi({ signedIn: true, onBudgetNotFound: reportBudgetGone });

/** Every report read the page sends; `answer` replaces the invented server's answer when given. */
function watchReports(answer?: (tab: ReportTab, f: ReportFilters, real: () => Promise<unknown>) => Promise<unknown>) {
  const sent: { tab: ReportTab; filters: ReportFilters }[] = [];
  const api = fixtures();
  const forBudget = api.forBudget.bind(api);
  server.api = {
    ...api,
    forBudget: (id: string): BudgetApi => {
      const b = forBudget(id);
      return new Proxy(b, {
        get: (t, k) => k !== 'getReport' ? (t as unknown as Record<string | symbol, unknown>)[k]
          : (tab: ReportTab, filters: ReportFilters) => {
            sent.push({ tab, filters: { ...filters } });
            const real = () => b.getReport(tab, filters);
            return answer ? answer(tab, filters, real) : real();
          },
      });
    },
  };
  return sent;
}

beforeEach(() => { sessionStorage.clear(); server.api = fixtures(); });
afterEach(() => { cleanup(); localStorage.clear(); vi.restoreAllMocks(); });

const tab = (name: string) => screen.getByRole('tab', { name });

describe('reports page', () => {
  it('opens Net worth at /reports, its first tab, linked as Reports in the top bar after Loan simulator', async () => {
    open(PAGE);
    await waitFor(() => expect(where()).toBe(`${PAGE}/net-worth`));
    const nav = screen.getByRole('navigation', { name: 'Main' });
    await within(nav).findByRole('link', { name: 'Reports' });
    const links = within(nav).getAllByRole('link').map((a) => a.textContent);
    expect(links.indexOf('Reports')).toBe(links.indexOf('Loan simulator') + 1);
    expect(within(nav).getByRole('link', { name: 'Reports' }).getAttribute('aria-current')).toBe('page');
    expect(within(nav).getByRole('link', { name: 'Reports' }).getAttribute('href')).toBe(`${PAGE}/net-worth`);
    expect(screen.getAllByRole('tab').map((t) => t.textContent)).toEqual(['Net worth', 'Profit and loss', 'Spending', 'Balance over time']);
    expect(tab('Net worth').getAttribute('aria-selected')).toBe('true');
    expect(await screen.findByRole('cell', { name: 'Net worth' })).toBeTruthy();
  });

  it('draws the server’s figures as whole dollars with the cents in the title, and sums nothing', async () => {
    // Totals and averages that disagree with their months: a page that added the months up would show something else.
    watchReports(async (t, _f, real) => {
      const r = (await real()) as ReportAnswers['profit-loss'];
      return t !== 'profit-loss' ? r : {
        ...r, net: { ...r.net, totalCents: 1_234_567, averageCents: -98_765 },
        spending: { ...r.spending, totalCents: 55_555, averageCents: 4_321 },
        income: { ...r.income, totalCents: 7, averageCents: null },
      };
    });
    open(`${PAGE}/profit-loss`);
    const net = (await screen.findByText('Net', { selector: 'td' })).closest('tr') as HTMLElement;
    const cells = within(net).getAllByRole('cell').slice(1);
    const n = profitLoss.months.length;
    expect(cells).toHaveLength(n + 2);
    expect(cells[n]?.getAttribute('title')).toBe(formatMoney(1_234_567));
    expect(cells[n]?.textContent).toBe('$12,346');
    expect(cells[n + 1]?.textContent).toBe('−$988');
    const spent = within(screen.getByText('Total spending').closest('tr') as HTMLElement).getAllByRole('cell');
    expect(spent.at(-2)?.getAttribute('title')).toBe(formatMoney(55_555));
    expect(spent.at(-1)?.getAttribute('title')).toBe(formatMoney(4_321));
    const income = within(screen.getByText('Total income').closest('tr') as HTMLElement).getAllByRole('cell');
    expect(income.at(-2)?.getAttribute('title')).toBe(formatMoney(7));
    expect(income.at(-1)?.textContent).toBe('–');
  });

  it('draws a chart tip that is not announced on every move', async () => {
    open(`${PAGE}/profit-loss`);
    await screen.findByText('Net', { selector: 'td' });
    const col = document.querySelector('.rep .chart g.col');
    if (!col) throw new Error('no column');
    fireEvent.mouseMove(col, { clientX: 100, clientY: 50 });
    const tip = document.querySelector('.rep .rtip');
    expect(tip).not.toBeNull();
    expect(tip?.getAttribute('role')).toBeNull();
    expect(tip?.getAttribute('aria-live')).toBe('off');
  });

  it('collapses a group of the table and shows it again (display only)', async () => {
    open(`${PAGE}/profit-loss`);
    expect(await screen.findByText('Groceries', { selector: 'td' })).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Hide categories in Living' }));
    expect(screen.queryByText('Groceries', { selector: 'td' })).toBeNull();
    expect(screen.getByText('Living', { selector: 'td' })).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Show categories in Living' }));
    expect(screen.getByText('Groceries', { selector: 'td' })).toBeTruthy();
  });

  it('downloads the table as CSV, built from the answer, with a BOM, and keeps the file’s address a while', async () => {
    let written: Blob | null = null;
    const create = vi.fn((b: Blob) => { written = b; return 'blob:report'; });
    const revoke = vi.fn();
    Object.assign(URL, { createObjectURL: create, revokeObjectURL: revoke });
    const clicked = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});
    open(`${PAGE}/profit-loss`);
    fireEvent.click(await screen.findByRole('button', { name: 'Download CSV' }));
    expect(clicked).toHaveBeenCalled();
    const bytes = await new Promise<Uint8Array>((resolve) => { const fr = new FileReader(); fr.onload = () => resolve(new Uint8Array(fr.result as ArrayBuffer)); fr.readAsArrayBuffer(written as unknown as Blob); });
    expect([...bytes.slice(0, 3)]).toEqual([0xef, 0xbb, 0xbf]);
    const text = new TextDecoder('utf-8', { ignoreBOM: false }).decode(bytes);
    expect(text.split('\r\n')[0]).toContain('"Section","Payee or group","Category","Line item","January 2026"');
    expect(text).toContain('"Spending","Bills","Utilities","Electricity"');
    await new Promise((r) => setTimeout(r, 20));
    expect(revoke).not.toHaveBeenCalled();
  });

  it('keeps the shared filters on a tab change, leaves Spending’s own behind, and Back returns', async () => {
    open(`${PAGE}/spending?range=all&accounts=everyday,card&by=payee&focus=x`);
    await screen.findByRole('heading', { name: 'Spending by payee' });
    fireEvent.click(tab('Net worth'));
    await waitFor(() => expect(where()).toBe(`${PAGE}/net-worth?range=all&accounts=everyday,card`));
    expect(tab('Net worth').getAttribute('aria-selected')).toBe('true');
    fireEvent.click(screen.getByRole('button', { name: 'Back (test)' }));
    await waitFor(() => expect(where()).toBe(`${PAGE}/spending?range=all&accounts=everyday,card&by=payee&focus=x`));
    expect(tab('Spending').getAttribute('aria-selected')).toBe('true');
  });

  it('sends the address’s filters under the API’s names, and the range chosen goes into the address', async () => {
    const sent = watchReports();
    open(`${PAGE}/balances?range=last-month`);
    await waitFor(() => expect(sent.at(-1)).toEqual({ tab: 'balances', filters: { range: 'last-month' } }));
    fireEvent.change(await screen.findByLabelText('Dates'), { target: { value: 'all' } });
    await waitFor(() => expect(where()).toBe(`${PAGE}/balances?range=all`));
    await waitFor(() => expect(sent.at(-1)?.filters).toEqual({ range: 'all' }));
  });

  it('starts a custom range from the dates the server answered', async () => {
    open(`${PAGE}/net-worth`);
    await screen.findByText(/^Net worth \$/);
    fireEvent.change(screen.getByLabelText('Dates'), { target: { value: 'custom' } });
    await waitFor(() => expect(where()).toBe(`${PAGE}/net-worth?range=custom&from=2026-01-01&to=2026-12-10`));
    fireEvent.change(screen.getByLabelText('From'), { target: { value: '2026-03-01' } });
    await waitFor(() => expect(where()).toBe(`${PAGE}/net-worth?range=custom&from=2026-03-01&to=2026-12-10`));
  });

  it('shows the server’s words for a refused request', async () => {
    open(`${PAGE}/profit-loss?range=custom&from=2026-03-02&to=2026-03-01`);
    expect((await screen.findByRole('alert')).textContent).toBe('The start date must be on or before the end date.');
  });

  it('says Choose an account. for accounts=, and None and the boxes write the accounts', async () => {
    open(`${PAGE}/net-worth`);
    await screen.findByText(/^Net worth \$/);
    fireEvent.click(screen.getByRole('button', { name: /^Accounts:/ }));
    const menu = screen.getByRole('group', { name: 'Accounts' });
    const headings = within(menu).getAllByRole('heading').map((h) => h.textContent);
    expect(headings).toEqual(['Cash', 'Credit cards', 'Loans', 'Tracking', 'Closed']);
    fireEvent.click(within(menu).getByRole('checkbox', { name: 'Credit card' }));
    await waitFor(() => expect(where()).toBe(`${PAGE}/net-worth?accounts=everyday,bills,offset,mortgage,super-a,super-j,home,oldsave`));
    fireEvent.click(within(screen.getByRole('group', { name: 'Accounts' })).getByRole('button', { name: 'None' }));
    await waitFor(() => expect(where()).toBe(`${PAGE}/net-worth?accounts=`));
    expect(await screen.findByText('Choose an account.')).toBeTruthy();
    fireEvent.click(within(screen.getByRole('group', { name: 'Accounts' })).getByRole('button', { name: 'All' }));
    await waitFor(() => expect(where()).toBe(`${PAGE}/net-worth?accounts=everyday,bills,offset,card,mortgage,super-a,super-j,home,oldsave`));
  });

  it('keeps every box ticked while a read is on its way: the ticks follow the address', async () => {
    const gate: { open: () => void } = { open: () => {} };
    let hold = false;
    watchReports(async (_t, _f, real) => {
      if (hold) await new Promise<void>((resolve) => { gate.open = resolve; });
      return real();
    });
    open(`${PAGE}/net-worth`);
    await screen.findByText(/^Net worth \$/);
    fireEvent.click(screen.getByRole('button', { name: /^Accounts:/ }));
    hold = true;
    fireEvent.click(within(screen.getByRole('group', { name: 'Accounts' })).getByRole('checkbox', { name: 'Credit card' }));
    await waitFor(() => expect(where()).toBe(`${PAGE}/net-worth?accounts=everyday,bills,offset,mortgage,super-a,super-j,home,oldsave`));
    const box = within(screen.getByRole('group', { name: 'Accounts' })).getByRole('checkbox', { name: 'Credit card' }) as HTMLInputElement;
    expect(box.checked).toBe(false);
    fireEvent.click(within(screen.getByRole('group', { name: 'Accounts' })).getByRole('checkbox', { name: 'Home loan' }));
    await waitFor(() => expect(where()).toBe(`${PAGE}/net-worth?accounts=everyday,bills,offset,super-a,super-j,home,oldsave`));
    hold = false;
    gate.open();
  });

  it('closes the accounts list with Escape on its button and when the focus leaves it; it is not a menu', async () => {
    open(`${PAGE}/net-worth`);
    await screen.findByText(/^Net worth \$/);
    const button = screen.getByRole('button', { name: /^Accounts:/ });
    expect(button.getAttribute('aria-haspopup')).toBeNull();
    fireEvent.click(button);
    expect(screen.getByRole('group', { name: 'Accounts' })).toBeTruthy();
    expect(fireEvent.keyDown(button, { key: 'Escape' })).toBe(false);
    expect(screen.queryByRole('group', { name: 'Accounts' })).toBeNull();
    expect(button.getAttribute('aria-expanded')).toBe('false');
    fireEvent.click(button);
    const box = within(screen.getByRole('group', { name: 'Accounts' })).getByRole('checkbox', { name: 'Offset' });
    // A press on a name's words, a heading or padding blurs to nothing first (Chromium): the list stays open for the click.
    fireEvent.focusOut(button, { relatedTarget: null });
    expect(screen.getByRole('group', { name: 'Accounts' })).toBeTruthy();
    fireEvent.focusOut(box, { relatedTarget: tab('Spending') });
    expect(screen.queryByRole('group', { name: 'Accounts' })).toBeNull();
  });

  it('sends a filter given twice as it is, and shows the server’s refusal', async () => {
    const sent = watchReports();
    open(`${PAGE}/net-worth?range=all&range=last-month`);
    expect((await screen.findByRole('alert')).textContent).toBe('range must be given once.');
    expect(sent.at(-1)?.filters.range).toEqual(['all', 'last-month']);
  });

  it('says a refusal about the dates in the alert, and marks no box by its words', async () => {
    open(`${PAGE}/net-worth?range=custom&from=2026-03-02&to=2026-03-01`);
    expect((await screen.findByRole('alert')).textContent).toBe('The start date must be on or before the end date.');
    expect(screen.getByLabelText('From').getAttribute('aria-invalid')).toBeNull();
    expect(screen.getByLabelText('To').getAttribute('aria-invalid')).toBeNull();
  });

  it('heads Spending by what the figures shown are by while the next read is on its way', async () => {
    const gate: { open: () => void } = { open: () => {} };
    watchReports(async (_t, f, real) => {
      if (f.by === 'payee') await new Promise<void>((resolve) => { gate.open = resolve; });
      return real();
    });
    open(`${PAGE}/spending`);
    await screen.findByRole('heading', { name: 'Spending by category' });
    fireEvent.click(screen.getByRole('button', { name: 'By payee' }));
    await waitFor(() => expect(where()).toBe(`${PAGE}/spending?by=payee`));
    expect(screen.getByRole('heading', { name: 'Spending by category' })).toBeTruthy();
    expect(screen.getByRole('columnheader', { name: 'Category' })).toBeTruthy();
    gate.open();
    expect(await screen.findByRole('heading', { name: 'Spending by payee' })).toBeTruthy();
  });

  it('says Nothing in this range. for an empty range, and the cut note when all was cut', async () => {
    watchReports(async (t, _f, real) => {
      const r = (await real()) as ReportAnswers['profit-loss'];
      return t !== 'profit-loss' ? r : {
        ...r, cut: true,
        income: { ...r.income, rows: [] },
        spending: { ...r.spending, groups: [], uncategorised: null },
      };
    });
    open(`${PAGE}/profit-loss?range=all`);
    expect(await screen.findByText('Nothing in this range.')).toBeTruthy();
    expect(screen.getByText('All dates shows the last 10 years.')).toBeTruthy();
  });

  it('heads Net worth with its figure and the change since the opening date', async () => {
    open(`${PAGE}/net-worth`);
    expect(await screen.findByText('Net worth $611,389')).toBeTruthy();
    expect(screen.getByText('up $126,689 since 31 December 2025')).toBeTruthy();
    expect(screen.getByRole('cell', { name: 'Total assets' })).toBeTruthy();
    expect(screen.getByRole('cell', { name: 'Total debts' })).toBeTruthy();
  });

  it('draws the 15 largest spending items and Everything else, and a chosen item month by month with its average', async () => {
    open(`${PAGE}/spending`);
    const chart = await screen.findByRole('img', { name: /^Spending by category, the 15 largest and everything else/ });
    expect(within(chart).getByText(/^Everything else \(4\)/)).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Groceries' }));
    await waitFor(() => expect(where()).toBe(`${PAGE}/spending?focus=groceries`));
    expect(await screen.findByRole('heading', { name: 'Groceries, month by month' })).toBeTruthy();
    expect(document.querySelector('.focusavg')?.textContent).toMatch(/^Average \$[\d,]+ a month$/);
    fireEvent.click(screen.getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(where()).toBe(`${PAGE}/spending`));
  });

  it('chooses Spending by payee, leaving the focus behind', async () => {
    open(`${PAGE}/spending?focus=groceries`);
    await screen.findByRole('heading', { name: 'Groceries, month by month' });
    fireEvent.click(screen.getByRole('button', { name: 'By payee' }));
    await waitFor(() => expect(where()).toBe(`${PAGE}/spending?by=payee`));
    expect(await screen.findByRole('columnheader', { name: 'Payee' })).toBeTruthy();
  });

  it('gives every drawn line a colour of its own, closed accounts and accounts past the eighth included', async () => {
    watchReports(async (t, _f, real) => {
      const r = (await real()) as BalancesReport;
      if (t !== 'balances') return r;
      const one = balances.accounts[0];
      if (!one) throw new Error('no account recorded');
      return { ...r, accounts: ['oldsave', 'x1', 'x2'].map((id) => ({ ...one, accountId: id, name: `Account ${id}` })) };
    });
    open(`${PAGE}/balances`);
    const legend = await screen.findByTestId('legend');
    const colours = [...legend.querySelectorAll('i')].map((i) => (i as HTMLElement).style.borderColor);
    expect(colours).toHaveLength(3);
    expect(new Set(colours).size).toBe(3);
    expect(colours.some((c) => c.includes('muted'))).toBe(false);
  });

  it('draws a line per account, the total alone with the switch, and the total alone past 8 accounts with the note', async () => {
    let many = false;
    watchReports(async (t, _f, real) => {
      const r = (await real()) as BalancesReport;
      if (t !== 'balances' || !many) return r;
      const one = balances.accounts[0];
      if (!one) throw new Error('no account recorded');
      const accounts = Array.from({ length: 9 }, (_, i) => ({ ...one, accountId: `x${i}`, name: `Account ${i}` }));
      return { ...r, accounts };
    });
    open(`${PAGE}/balances`);
    const legend = await screen.findByTestId('legend');
    expect(within(legend).getAllByText(/./).map((x) => x.textContent)).toEqual(['Everyday', 'Bills account', 'Offset', 'Credit card']);
    fireEvent.click(screen.getByRole('checkbox', { name: 'Total' }));
    expect(within(screen.getByTestId('legend')).getByText('Total')).toBeTruthy();
    many = true;
    fireEvent.change(screen.getByLabelText('Dates'), { target: { value: 'all' } });
    expect(await screen.findByText('Choose 8 or fewer accounts to see each one.')).toBeTruthy();
    expect((screen.getByRole('checkbox', { name: 'Total' }) as HTMLInputElement).disabled).toBe(true);
  });
});

describe('folding Net worth’s table (SPEC 4.28)', () => {
  const fold = (name: string) => screen.getByRole('button', { name });
  /** A part's row: its first cell is the fold, the part's name and its count. */
  const partRow = (name: string) => Array.from(document.querySelectorAll<HTMLTableRowElement>('.rep tr.nwpart'))
    .find((tr) => tr.cells[0]?.textContent?.replace(/^[▾▸]/, '').startsWith(name)) ?? null;
  const rowOf = (name: string) => partRow(name) as HTMLElement;

  it('starts with Assets, Debts, Cash and Tracking open and Closed folded, with no Closed tag', async () => {
    open(`${PAGE}/net-worth`);
    await screen.findByRole('cell', { name: 'Total assets' });
    for (const name of ['Hide assets', 'Hide debts', 'Hide cash assets', 'Hide tracking assets']) expect(fold(name).getAttribute('aria-expanded')).toBe('true');
    expect(fold('Show closed assets').getAttribute('aria-expanded')).toBe('false');
    expect(screen.getByRole('cell', { name: 'Everyday' })).toBeTruthy();
    expect(screen.queryByRole('cell', { name: 'Old savings' })).toBeNull();
    expect(rowOf('Closed').textContent).toContain('1 account');
    expect(rowOf('Cash').textContent).toContain('3 accounts');
    expect(screen.queryByRole('button', { name: /open debts/ })).toBeNull();
    // Debts' open accounts sit directly under Debts.
    expect(screen.getByRole('cell', { name: 'Credit card' })).toBeTruthy();
    expect(document.querySelector('.rep .rtbl .tag')).toBeNull();
  });

  it('folds and shows each side and part, display only: a folded side keeps its total, a folded part its row', async () => {
    open(`${PAGE}/net-worth`);
    await screen.findByRole('cell', { name: 'Total assets' });
    const address = where();
    fireEvent.click(fold('Show closed assets'));
    expect(screen.getByRole('cell', { name: 'Old savings' })).toBeTruthy();
    expect(fold('Hide closed assets').getAttribute('aria-expanded')).toBe('true');

    fireEvent.click(fold('Hide cash assets'));
    expect(screen.queryByRole('cell', { name: 'Everyday' })).toBeNull();
    expect(rowOf('Cash')).toBeTruthy();
    expect(fold('Show cash assets').getAttribute('aria-expanded')).toBe('false');

    fireEvent.click(fold('Hide assets'));
    expect(partRow('Cash')).toBeNull();
    expect(screen.queryByRole('cell', { name: 'Old savings' })).toBeNull();
    expect(screen.getByRole('cell', { name: 'Total assets' })).toBeTruthy();
    expect(fold('Show assets').getAttribute('aria-expanded')).toBe('false');
    fireEvent.click(fold('Hide debts'));
    expect(screen.queryByRole('cell', { name: 'Credit card' })).toBeNull();
    expect(screen.getByRole('cell', { name: 'Total debts' })).toBeTruthy();

    fireEvent.click(fold('Show assets'));
    // The parts inside keep the fold they had.
    expect(fold('Show cash assets')).toBeTruthy();
    expect(screen.getByRole('cell', { name: 'Old savings' })).toBeTruthy();
    expect(where()).toBe(address);
  });

  it('shows the answer’s figures on a part’s row, never its accounts added up', async () => {
    watchReports(async (t, _f, real) => {
      const r = (await real()) as ReportAnswers['net-worth'];
      return t !== 'net-worth' ? r : { ...r, parts: r.parts.map((p) => p.part !== 'cash' ? p : { ...p, openingCents: 123_456, months: p.months.map(() => 7_777) }) };
    });
    open(`${PAGE}/net-worth`);
    await screen.findByRole('cell', { name: 'Total assets' });
    const cells = within(rowOf('Cash')).getAllByRole('cell').slice(1);
    expect(cells[0]?.getAttribute('title')).toBe(formatMoney(123_456));
    expect(cells.slice(1).every((c) => c.getAttribute('title') === formatMoney(7_777))).toBe(true);
  });
});

describe('the chosen item’s transactions (SPEC 4.28)', () => {
  const focus = spendingFocus.focus as NonNullable<SpendingReport['focus']>;
  const june = focus.months.findIndex((m) => m.month === '2026-06');
  const focusChart = () => screen.getByRole('img', { name: /^Groceries month by month/ });
  const columns = () => Array.from(focusChart().querySelectorAll('g.col'));
  const row = (over: Partial<SpendingTransaction>): SpendingTransaction => ({
    transactionId: 'txn-1', accountId: 'card', accountName: 'Credit card', date: '2026-06-18', payeeName: 'Corner Shop',
    categoryName: 'Groceries', memo: '', cents: 1_000, ...over,
  });
  /** The recorded focus with other transactions: the figures shown must be these. */
  const withTransactions = (transactions: NonNullable<SpendingReport['focus']>['transactions']) =>
    watchReports(async (t, f, real) => {
      const r = (await real()) as SpendingReport;
      // The fixtures record one focus; any other asked for is drawn with the recorded months.
      const shown = r.focus ?? (f.focus ? focus : null);
      return t !== 'spending' || !shown ? r : { ...r, focus: { ...shown, transactions: { ...transactions, month: one(f.month) ?? null } } };
    });
  const one = (v: ReportFilters['month']) => (typeof v === 'string' ? v : undefined);

  it('hides the table of items while an item is chosen, and brings it back on Close or choosing the same bar again', async () => {
    open(`${PAGE}/spending`);
    await screen.findByRole('columnheader', { name: 'Category' });
    fireEvent.click(screen.getByRole('button', { name: 'Groceries' }));
    await screen.findByRole('heading', { name: 'Transactions' });
    expect(screen.queryByRole('columnheader', { name: 'Share About shares' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Groceries' })).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(where()).toBe(`${PAGE}/spending`));
    expect(await screen.findByRole('button', { name: 'Groceries' })).toBeTruthy();
    expect(screen.queryByRole('heading', { name: 'Transactions' })).toBeNull();

    fireEvent.click(screen.getByRole('button', { name: 'Groceries' }));
    await screen.findByRole('heading', { name: 'Transactions' });
    const bars = screen.getByRole('img', { name: /^Spending by category/ });
    fireEvent.click(within(bars).getByText('Groceries').closest('g') as Element);
    await waitFor(() => expect(where()).toBe(`${PAGE}/spending`));
    expect(await screen.findByRole('button', { name: 'Groceries' })).toBeTruthy();
  });

  it('lists the answer’s rows under the month chart with its count, total and a link to each row’s register', async () => {
    open(`${PAGE}/spending?focus=groceries`);
    const card = (await screen.findByRole('heading', { name: 'Transactions' })).closest('section') as HTMLElement;
    const t = focus.transactions;
    expect(card.querySelector('.txnsum')?.textContent).toBe(`${t.count} transactions, ${formatMoney(t.totalCents)} spent.`);
    const first = t.rows[0] as SpendingTransaction;
    const link = within(card).getAllByRole('link', { name: first.payeeName })[0] as HTMLElement;
    expect(link.getAttribute('href')).toBe(accountPath(B, first.accountId));
    expect(within(card).getAllByRole('columnheader').map((h) => h.textContent)).toEqual(['Date', 'Payee', 'Account', 'Memo', 'Spent']);
    const foot = card.querySelector('tfoot tr') as HTMLElement;
    expect(foot.textContent).toBe(`Total${formatMoney(t.totalCents)}`);
    expect(card.querySelectorAll('tbody tr')).toHaveLength(t.rows.length);
  });

  it('chooses a month from the Month box and from a column of the month chart, and the same month again takes it out', async () => {
    const sent = watchReports();
    open(`${PAGE}/spending?focus=groceries`);
    await screen.findByRole('heading', { name: 'Transactions' });
    const box = screen.getByRole('combobox', { name: 'Month' }) as HTMLSelectElement;
    expect(Array.from(box.options).map((o) => o.textContent)[0]).toBe('Every month');
    expect(Array.from(box.options).map((o) => o.textContent)).toContain('June 2026');
    fireEvent.change(box, { target: { value: '2026-06' } });
    await waitFor(() => expect(where()).toBe(`${PAGE}/spending?focus=groceries&month=2026-06`));
    expect(await screen.findByRole('heading', { name: 'Transactions in June 2026' })).toBeTruthy();
    expect(sent.at(-1)?.filters).toEqual({ focus: 'groceries', month: '2026-06' });
    expect(columns()[june]?.getAttribute('class')).toContain('on');
    expect(document.querySelector('#txncard tfoot')?.textContent).toMatch(/^Total in June 2026/);
    fireEvent.change(screen.getByRole('combobox', { name: 'Month' }), { target: { value: '' } });
    await waitFor(() => expect(where()).toBe(`${PAGE}/spending?focus=groceries`));

    await screen.findByRole('heading', { name: 'Transactions' });
    fireEvent.click(columns()[june] as Element);
    await waitFor(() => expect(where()).toBe(`${PAGE}/spending?focus=groceries&month=2026-06`));
    await screen.findByRole('heading', { name: 'Transactions in June 2026' });
    fireEvent.click(columns()[june] as Element);
    await waitFor(() => expect(where()).toBe(`${PAGE}/spending?focus=groceries`));
  });

  it('moves the focus to the chosen item’s heading when the table goes, and back to its row when the table returns', async () => {
    open(`${PAGE}/spending`);
    await screen.findByRole('columnheader', { name: 'Category' });
    const pick = screen.getByRole('button', { name: 'Groceries' });
    pick.focus();
    fireEvent.click(pick);
    const heading = await screen.findByRole('heading', { name: 'Groceries, month by month' });
    await waitFor(() => expect(document.activeElement).toBe(heading));
    expect(heading.getAttribute('tabindex')).toBe('-1');

    fireEvent.click(screen.getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Groceries' })));

    fireEvent.click(screen.getByRole('button', { name: 'Groceries' }));
    await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('heading', { name: 'Groceries, month by month' })));
    // Choosing the same bar again brings the table back with the focus on that item.
    const bars = screen.getByRole('img', { name: /^Spending by category/ });
    fireEvent.click(within(bars).getByText('Groceries').closest('g') as Element);
    await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Groceries' })));
  });

  it('sets the month the Month box names, never toggling it off: only a repeat click on a column does', async () => {
    // The fixtures answer May with no month (only June is recorded), so the box shows Every month while the address names May.
    open(`${PAGE}/spending?focus=groceries&month=2026-05`);
    await screen.findByRole('heading', { name: 'Transactions' });
    fireEvent.change(screen.getByRole('combobox', { name: 'Month' }), { target: { value: '2026-05' } });
    await waitFor(() => expect(screen.getByRole('combobox', { name: 'Month' })).toBeTruthy());
    expect(where()).toBe(`${PAGE}/spending?focus=groceries&month=2026-05`);
    fireEvent.change(screen.getByRole('combobox', { name: 'Month' }), { target: { value: '2026-06' } });
    await waitFor(() => expect(where()).toBe(`${PAGE}/spending?focus=groceries&month=2026-06`));
  });

  it('points the bars at Close while the table is hidden', async () => {
    open(`${PAGE}/spending`);
    expect(await screen.findByRole('img', { name: /The table below lists every one\.$/ })).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Groceries' }));
    await screen.findByRole('heading', { name: 'Transactions' });
    const bars = screen.getByRole('img', { name: /^Spending by category/ });
    expect(bars.getAttribute('aria-label')).toMatch(/\. Close Groceries to list every one\.$/);
    fireEvent.mouseMove(within(bars).getByText(/^Everything else/).closest('g') as Element, { clientX: 10, clientY: 10 });
    expect(await screen.findByText('listed when you close Groceries')).toBeTruthy();
  });

  it('drops the month when the focus or any filter that drops it changes', async () => {
    open(`${PAGE}/spending?focus=groceries&month=2026-06`);
    await screen.findByRole('heading', { name: 'Transactions in June 2026' });
    fireEvent.click(screen.getByRole('button', { name: 'By payee' }));
    await waitFor(() => expect(where()).toBe(`${PAGE}/spending?by=payee`));
    cleanup();
    open(`${PAGE}/spending?focus=groceries&month=2026-06`);
    await screen.findByRole('heading', { name: 'Transactions in June 2026' });
    fireEvent.change(screen.getByRole('combobox', { name: 'Dates' }), { target: { value: 'all' } });
    await waitFor(() => expect(where()).toBe(`${PAGE}/spending?range=all`));
    cleanup();
    open(`${PAGE}/spending?focus=groceries&month=2026-06`);
    await screen.findByRole('heading', { name: 'Transactions in June 2026' });
    fireEvent.click(screen.getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(where()).toBe(`${PAGE}/spending`));
  });

  it('says the list is cut, with no total row, and words a refund', async () => {
    withTransactions({ month: null, count: 250, totalCents: 999_999, rows: [row({ cents: -2_500, memo: 'Returned lamp' }), row({ transactionId: 'txn-2' })] });
    open(`${PAGE}/spending?focus=groceries`);
    const card = (await screen.findByRole('heading', { name: 'Transactions' })).closest('section') as HTMLElement;
    expect(card.querySelector('.txnsum')?.textContent).toBe(`250 transactions, ${formatMoney(999_999)} spent. The newest 2 are listed; choose a month to see the rest.`);
    expect(card.querySelector('tfoot')).toBeNull();
    const refund = within(card).getByText(`Refund ${formatMoney(2_500)}`);
    expect(refund.closest('tr')?.className).toBe('refund');
    expect(within(card).getByText('Returned lamp')).toBeTruthy();
  });

  it('shows the answer’s count and total, never the rows added up', async () => {
    withTransactions({ month: null, count: 1, totalCents: 12_345, rows: [row({ cents: 1_000 }), row({ transactionId: 'txn-2', cents: 2_000 })] });
    open(`${PAGE}/spending?focus=groceries`);
    const card = (await screen.findByRole('heading', { name: 'Transactions' })).closest('section') as HTMLElement;
    expect(card.querySelector('.txnsum')?.textContent).toBe(`1 transaction, ${formatMoney(12_345)} spent.`);
    expect(card.querySelector('tfoot')?.textContent).toBe(`Total${formatMoney(12_345)}`);
  });

  it('says Nothing in a month with no transactions', async () => {
    withTransactions({ month: null, count: 0, totalCents: 0, rows: [] });
    open(`${PAGE}/spending?focus=groceries&month=2026-06`);
    const card = (await screen.findByRole('heading', { name: 'Transactions in June 2026' })).closest('section') as HTMLElement;
    expect(card.querySelector('.txnsum')?.textContent).toBe('Nothing in June 2026.');
    expect(card.querySelector('table')).toBeNull();
  });

  it('names each row’s category when by payee', async () => {
    withTransactions({ month: null, count: 1, totalCents: 1_000, rows: [row({ categoryName: 'Living: Groceries' })] });
    open(`${PAGE}/spending?by=payee&focus=payee-harvest-lane-grocer`);
    const card = (await screen.findByRole('heading', { name: 'Transactions' })).closest('section') as HTMLElement;
    expect(within(card).getAllByRole('columnheader').map((h) => h.textContent)).toEqual(['Date', 'Category', 'Account', 'Memo', 'Spent']);
    expect(within(card).getByRole('link', { name: 'Living: Groceries' }).getAttribute('href')).toBe(accountPath(B, 'card'));
  });
});

describe('words (UI text review, 13 December 2026)', () => {
  const tipOf = (name: string) => {
    const button = screen.getByRole('button', { name });
    fireEvent.click(button);
    return document.getElementById(button.getAttribute('aria-controls') ?? '');
  };

  it('Profit and loss: no subtitle, no heading repeating the tab, the footnote behind an i and the CSV toast short', async () => {
    URL.createObjectURL = vi.fn(() => 'blob:x');
    URL.revokeObjectURL = vi.fn();
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});
    open(`${PAGE}/profit-loss`);
    await screen.findByText('Net', { selector: 'td' });
    expect(screen.queryByText(/Read from your transactions/)).toBeNull();
    expect(screen.queryByRole('heading', { name: 'Profit and loss' })).toBeNull();
    expect(screen.getByRole('button', { name: /^Accounts:/ }).textContent).toBe('Accounts: All▾');
    expect(document.querySelector('.rep p.foot')).toBeNull();
    expect(screen.queryByText(/part of a month/)).toBeNull();
    expect(tipOf('About these figures')?.textContent).toBe('Whole dollars; hover for cents.Spending is money out, less refunds.A card counts when spent on, not when paid; a loan repayment counts in full.');
    fireEvent.click(screen.getByRole('button', { name: 'Download CSV' }));
    expect(document.getElementById('toast')?.textContent).toBe('CSV downloaded');
  });

  it('Net worth: a short sub-heading and assets and debts explained behind an i', async () => {
    open(`${PAGE}/net-worth`);
    await screen.findByText(/^Net worth \$/);
    expect(screen.getByText('Month-end balances')).toBeTruthy();
    expect(document.querySelector('.rep p.foot')).toBeNull();
    expect(tipOf('About assets and debts')?.textContent).toBe('Assets: cash and tracking accounts, tracking at their latest valuation; an overdrawn account shows below zero.Debts: cards and loans, as amounts owed.');
  });

  it('Spending: one way to say each thing, no heading over the table, shares behind an i', async () => {
    open(`${PAGE}/spending`);
    await screen.findByRole('columnheader', { name: 'Category' });
    expect(screen.getByText(/^Total \$[\d,]+\. Choose one for its months and transactions\.$/)).toBeTruthy();
    expect(screen.queryByRole('heading', { name: 'Every category' })).toBeNull();
    expect(document.querySelector('.rep p.foot')).toBeNull();
    expect(tipOf('About shares')?.textContent).toBe('Share is of spending above zero.A line item is named with its parent.');
    cleanup();
    open(`${PAGE}/spending?focus=groceries`);
    await screen.findByRole('heading', { name: 'Groceries, month by month' });
    expect(screen.getByText(/^Total \$[\d,]+\. Choose another, or the same one again to see the list\.$/)).toBeTruthy();
    expect(screen.getByText('Average (whole months)')).toBeTruthy();
  });

  it('Spending with no whole months says it the same way as the table', async () => {
    watchReports(async (t, _f, real) => {
      const r = (await real()) as ReportAnswers['spending'];
      return t !== 'spending' || !r.focus ? r : { ...r, focus: { ...r.focus, averageCents: null } };
    });
    open(`${PAGE}/spending?focus=groceries`);
    await screen.findByRole('heading', { name: 'Groceries, month by month' });
    expect(document.querySelector('.focusavg')?.textContent).toBe('No whole months in this range');
  });

  it('Balance over time: no heading repeating the tab and a short footnote', async () => {
    open(`${PAGE}/balances`);
    await screen.findByTestId('legend');
    expect(screen.queryByRole('heading', { name: 'Balance over time' })).toBeNull();
    expect(screen.getByText('End-of-day balances.')).toBeTruthy();
  });

  it('the accounts picker names a part without repeating Accounts', async () => {
    open(`${PAGE}/net-worth?accounts=everyday,bills,offset`);
    await screen.findByText(/^Net worth \$/);
    expect(screen.getByRole('button', { name: /^Accounts:/ }).textContent).toBe('Accounts: 3 of 9▾');
  });
});
