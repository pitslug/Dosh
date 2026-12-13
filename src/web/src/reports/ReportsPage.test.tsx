import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, useLocation, useNavigate } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api, BudgetApi } from '../api/api';
import type { BalancesReport, ProfitLossReport, ReportAnswers, ReportFilters, ReportTab } from '../api/types';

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
  it('opens Profit and loss at /reports, linked as Reports in the top bar after Loan simulator', async () => {
    open(PAGE);
    await waitFor(() => expect(where()).toBe(`${PAGE}/profit-loss`));
    const nav = screen.getByRole('navigation', { name: 'Main' });
    await within(nav).findByRole('link', { name: 'Reports' });
    const links = within(nav).getAllByRole('link').map((a) => a.textContent);
    expect(links.indexOf('Reports')).toBe(links.indexOf('Loan simulator') + 1);
    expect(within(nav).getByRole('link', { name: 'Reports' }).getAttribute('aria-current')).toBe('page');
    expect(tab('Profit and loss').getAttribute('aria-selected')).toBe('true');
    expect(await screen.findByRole('columnheader', { name: 'Average (whole months)' })).toBeTruthy();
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
    open(`${PAGE}/spending?focus=groceries`);
    await screen.findByRole('heading', { name: 'Groceries, month by month' });
    expect(screen.getByText(/^Total \$[\d,]+\. Choose one for its months\.$/)).toBeTruthy();
    expect(screen.queryByRole('heading', { name: 'Every category' })).toBeNull();
    expect(screen.getByText('Average (whole months)')).toBeTruthy();
    expect(document.querySelector('.rep p.foot')).toBeNull();
    expect(tipOf('About shares')?.textContent).toBe('Share is of spending above zero.A line item is named with its parent.');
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
