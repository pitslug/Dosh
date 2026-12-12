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
    open(`${PAGE}/profit-loss`);
    const net = (await screen.findByText('Net', { selector: 'td' })).closest('tr') as HTMLElement;
    const cells = within(net).getAllByRole('cell').slice(1);
    expect(cells).toHaveLength(profitLoss.months.length + 2);
    expect(cells[profitLoss.months.length]?.getAttribute('title')).toBe(formatMoney(profitLoss.net.totalCents));
    expect(cells[profitLoss.months.length]?.textContent).toBe(formatMoney(Math.round(profitLoss.net.totalCents / 100) * 100, true));
    expect(screen.getByText('Total spending').closest('tr')?.lastElementChild?.getAttribute('title')).toBe(formatMoney(profitLoss.spending.averageCents ?? 0));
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

  it('downloads the table as CSV, built from the answer', async () => {
    let written: Blob | null = null;
    const create = vi.fn((b: Blob) => { written = b; return 'blob:report'; });
    Object.assign(URL, { createObjectURL: create, revokeObjectURL: vi.fn() });
    const clicked = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});
    open(`${PAGE}/profit-loss`);
    fireEvent.click(await screen.findByRole('button', { name: 'Download CSV' }));
    expect(clicked).toHaveBeenCalled();
    const text = await new Promise<string>((resolve) => { const fr = new FileReader(); fr.onload = () => resolve(String(fr.result)); fr.readAsText(written as unknown as Blob); });
    expect(text.split('\r\n')[0]).toContain('"Section","Payee or group","Category","Line item","January 2026"');
    expect(text).toContain('"Spending","Bills","Utilities","Electricity"');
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
    expect(screen.getByText('All shows the last 10 years.')).toBeTruthy();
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
    expect(await screen.findByText('Showing the total of 9 accounts. Choose 8 or fewer to see each one.')).toBeTruthy();
    expect((screen.getByRole('checkbox', { name: 'Total' }) as HTMLInputElement).disabled).toBe(true);
  });
});
