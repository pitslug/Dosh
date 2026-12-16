import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api, BudgetApi } from '../../api/api';
import type { FileImportPreviewRequest, FileImportRequest } from '../../api/types';
import type { FixtureOptions } from '../../api/fixtures';

// Bank file import on an account's register (docs/SPEC.md 4.31 "Web"; mockups/register.html, "Bank file import"), in the
// whole app against the invented server, fresh for each test. Bills account has no bank feed and no saved columns.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');
const { keys } = await import('../../queries');

const B = FIXTURE_BUDGET_ID;
const CSV = '07/12/2026,"-42.10",BANKSIA BAKERY SEAVIEW\n08/12/2026,"-6.50",PIER COFFEE CO\n08/12/2026,"-6.50",PIER COFFEE CO\n09/12/2026,"1250.00",SALARY WATTLE WORKS\n';
const BAD_CSV = '07/12/2026,"-42.10",BANKSIA BAKERY SEAVIEW\n08/12/2026,"-6.50",PIER COFFEE CO\nsoon,"-6.50",PIER COFFEE CO\n';

type Sent = { previews: FileImportPreviewRequest[]; imports: FileImportRequest[] };
/** The invented server, with every preview and import it is sent; `lostImport`: the import never answers. */
function start(extra: FixtureOptions = {}, lostImport = false): Sent {
  const sent: Sent = { previews: [], imports: [] };
  const api = createFixtureApi({ signedIn: true, viewer: 'admin', ...extra });
  const forBudget = api.forBudget.bind(api);
  server.api = {
    ...api,
    forBudget: (id: string): BudgetApi => {
      const b = forBudget(id);
      return new Proxy(b, {
        get: (t, k) => k === 'previewFileImport' ? (accountId: string, body: FileImportPreviewRequest) => { sent.previews.push(body); return b.previewFileImport(accountId, body); }
          : k === 'importFile' ? (accountId: string, body: FileImportRequest) => {
            sent.imports.push(body);
            return lostImport ? Promise.reject(new TypeError('Failed to fetch')) : b.importFile(accountId, body);
          }
          : (t as unknown as Record<string | symbol, unknown>)[k],
      });
    },
  };
  return sent;
}

/** The production query defaults (`main.tsx`), retries aside. */
const production = () => new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 30_000, refetchOnWindowFocus: false } } });
let qc: QueryClient;
async function open(id: string) {
  qc = production();
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[`/b/${B}/accounts/${id}`]}><App /></MemoryRouter>
    </QueryClientProvider>,
  );
  await waitFor(() => { if (!document.querySelector('.acct-head h1')) throw new Error('no account yet'); });
}
const importButton = () => screen.queryByRole('button', { name: 'Import' });
const dialog = () => within(screen.getByRole('dialog'));
async function openDialog(id: string) {
  await open(id);
  const button = importButton();
  if (!button) throw new Error('no Import button');
  button.focus();
  fireEvent.click(button);
  await screen.findByRole('dialog');
}
function choose(text: string, name = 'export.csv') {
  const input = document.querySelector<HTMLInputElement>('.imp input[type=file]');
  if (!input) throw new Error('no file input');
  fireEvent.change(input, { target: { files: [new File([text], name, { type: 'text/csv' })] } });
}
const heading = (name: string) => screen.findByRole('heading', { name });

beforeEach(() => { sessionStorage.clear(); });
afterEach(() => { cleanup(); localStorage.clear(); });

describe('the Import button', () => {
  it('is on the register of an open cash account, card or loan', async () => {
    start();
    for (const id of ['bills', 'card', 'mortgage']) {
      await open(id);
      const b = importButton();
      expect(b, id).not.toBeNull();
      expect(b?.hasAttribute('disabled'), id).toBe(false);
      expect(b?.getAttribute('aria-haspopup'), id).toBe('dialog');
      cleanup();
    }
  });

  it('is not on a closed account or a tracking account', async () => {
    start();
    const spare = await server.api.forBudget(B).createAccount({ name: 'Spare cash', group: 'cash', openingCents: 0, asAt: '2026-12-10' });
    await server.api.forBudget(B).closeAccount(spare.id);
    await open(spare.id);
    expect(importButton()).toBeNull();
    cleanup();
    await open('home');
    expect(importButton()).toBeNull();
  });
});

describe('the dialog', () => {
  it('opens on choosing a file; Escape closes it and the focus goes back to Import', async () => {
    start();
    await openDialog('bills');
    await heading('Import a bank file into Bills account');
    fireEvent.keyDown(screen.getByRole('dialog'), { key: 'Escape' });
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(document.activeElement).toBe(importButton());
  });

  it('shows the columns step for a first CSV, from the server’s guess', async () => {
    const sent = start();
    await openDialog('bills');
    choose(CSV);
    await heading('Columns in this file');
    expect(sent.previews[0]?.columns).toBeUndefined();
    expect(dialog().getByText('These are a guess from the file. Check them; Bills account keeps them for its next import.')).toBeTruthy();
    expect((dialog().getByLabelText('Column 1') as HTMLSelectElement).value).toBe('date');
    expect((dialog().getByLabelText('Column 2') as HTMLSelectElement).value).toBe('amount');
    expect((dialog().getByLabelText('Column 3') as HTMLSelectElement).value).toBe('description');
    expect(dialog().getAllByRole('row')).toHaveLength(5);
    expect(dialog().getByText('Reads all 4 rows, 7 Dec to 9 Dec 2026.')).toBeTruthy();
  });

  it('shows the server’s words for columns that cannot read, and Preview is unavailable', async () => {
    start();
    await openDialog('bills');
    choose(BAD_CSV);
    await heading('Columns in this file');
    const alert = await dialog().findByRole('alert');
    expect(alert.textContent).toBe('The columns could not be worked out from this file. Choose which column is which.');
    expect(dialog().getByRole('button', { name: 'Preview' }).getAttribute('aria-disabled')).toBe('true');
  });

  it('previews again on each change, sending the columns with the number shown as width', async () => {
    const sent = start();
    await openDialog('bills');
    choose(CSV);
    await heading('Columns in this file');
    fireEvent.click(dialog().getByLabelText('Reverse amounts'));
    await waitFor(() => expect(sent.previews).toHaveLength(2));
    expect(sent.previews[1]?.columns).toEqual({
      hasHeadings: false, date: 0, amount: 1, out: null, in: null, description: 2, note: null, dateOrder: 'dayMonthYear', reverseAmounts: true, width: 3,
    });
    fireEvent.change(dialog().getByLabelText('Dates'), { target: { value: 'yearMonthDay' } });
    await waitFor(() => expect(sent.previews).toHaveLength(3));
    expect(await dialog().findByRole('alert')).toHaveProperty('textContent', 'Line 1: "07/12/2026" is not a date in year-month-day.');
    expect(sent.previews[2]?.columns?.dateOrder).toBe('yearMonthDay');
  });

  it('says the counts, and imports; the toast says so and the figures refresh under the production stale time', async () => {
    const sent = start();
    await openDialog('bills');
    choose(CSV);
    await heading('Columns in this file');
    fireEvent.click(dialog().getByRole('button', { name: 'Preview' }));
    await heading('Import into Bills account');
    expect(document.querySelector('.imp .isum')?.textContent).toBe('4 new transactions, 7 Dec to 9 Dec 2026. 0 already here.');
    expect(dialog().getByText('Columns: Date, Amount, Description.', { exact: false })).toBeTruthy();
    const reportKey = [...keys.reportsAll(B), 'held'];
    await qc.fetchQuery({ queryKey: reportKey, queryFn: () => 1 });
    fireEvent.click(dialog().getByRole('button', { name: 'Import 4 transactions' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(sent.imports[0]).toMatchObject({ restoreDeleted: false });
    expect(sent.imports[0]?.planHash).toBeTruthy();
    expect(sent.imports[0]?.columns).toBeUndefined();
    await waitFor(() => expect(document.querySelector('#toast')?.textContent).toBe("4 transactions imported. They're waiting for approval."));
    await waitFor(() => expect(qc.getQueryState(reportKey)?.isInvalidated).toBe(true));
    await screen.findByText('SALARY WATTLE WORKS');
    expect(document.activeElement).toBe(importButton());
  });

  it('goes straight to the preview once the account has columns, and says when nothing is new', async () => {
    start();
    const b = server.api.forBudget(B);
    const p = await b.previewFileImport('bills', { file: new File([CSV], 'a.csv') });
    await b.importFile('bills', { file: new File([CSV], 'a.csv'), planHash: p.planHash ?? '', restoreDeleted: false });
    await openDialog('bills');
    choose(CSV);
    await heading('Nothing new in this file');
    expect(dialog().getByText('Columns: Date, Amount, Description, as last time.', { exact: false })).toBeTruthy();
    expect(dialog().queryByRole('button', { name: /^Import/ })).toBeNull();
    fireEvent.click(dialog().getByRole('button', { name: 'Change columns' }));
    await heading('Columns in this file');
    expect(dialog().getByText("Bills account's columns from last time. A change is kept for its next import.")).toBeTruthy();
  });

  it('offers rows deleted earlier on a tick, off by default, which counts them in and sends restoreDeleted', async () => {
    const sent = start();
    const b = server.api.forBudget(B);
    const p = await b.previewFileImport('bills', { file: new File([CSV], 'a.csv') });
    await b.importFile('bills', { file: new File([CSV], 'a.csv'), planHash: p.planHash ?? '', restoreDeleted: false });
    const coffee = (await b.getRegister('bills', {})).transactions.find((t) => t.amountCents === -4210);
    await b.deleteTransaction(coffee?.id ?? '');
    sent.imports.length = 0;
    await openDialog('bills');
    choose(CSV);
    await heading('Import into Bills account');
    expect(document.querySelector('.imp .isum')?.textContent).toBe('Nothing new in this file. 3 already here.');
    const tick = dialog().getByLabelText('Bring back 1 you deleted') as HTMLInputElement;
    expect(tick.checked).toBe(false);
    expect(dialog().queryByLabelText('Transactions you deleted')).toBeNull();
    const none = dialog().getByRole('button', { name: 'Import 0 transactions' });
    expect(none.getAttribute('aria-disabled')).toBe('true');
    fireEvent.click(none);
    expect(sent.imports).toHaveLength(0);
    fireEvent.click(tick);
    expect(within(dialog().getByLabelText('Transactions you deleted')).getByText('BANKSIA BAKERY SEAVIEW')).toBeTruthy();
    fireEvent.click(dialog().getByRole('button', { name: 'Import 1 transaction' }));
    await waitFor(() => expect(sent.imports).toHaveLength(1));
    expect(sent.imports[0]?.restoreDeleted).toBe(true);
    await waitFor(() => expect(document.querySelector('#toast')?.textContent).toBe("1 transaction imported. It's waiting for approval."));
  });

  it('shows the server’s words when the account changed since the preview, and previews again', async () => {
    const sent = start({ fileImport: { changedOnce: true } });
    await openDialog('bills');
    choose(CSV);
    await heading('Columns in this file');
    fireEvent.click(dialog().getByRole('button', { name: 'Preview' }));
    fireEvent.click(await dialog().findByRole('button', { name: 'Import 4 transactions' }));
    expect((await dialog().findByRole('alert')).textContent).toBe('This account changed since the preview. Preview again.');
    await waitFor(() => expect(sent.previews).toHaveLength(2));
    expect(screen.getByRole('dialog')).toBeTruthy();
  });

  it('shows bank_feed_busy in the server’s words', async () => {
    start({ fileImport: { feedBusy: true, feedThrough: { everyday: null } } });
    await openDialog('everyday');
    choose(CSV);
    await heading('Columns in this file');
    fireEvent.click(dialog().getByRole('button', { name: 'Preview' }));
    fireEvent.click(await dialog().findByRole('button', { name: 'Import 4 transactions' }));
    expect((await dialog().findByRole('alert')).textContent).toBe('This bank feed is already being updated.');
  });

  it('says the outcome is unknown when no answer comes, refreshes, and offers only a fresh preview', async () => {
    const sent = start({}, true);
    await openDialog('bills');
    choose(CSV);
    await heading('Columns in this file');
    fireEvent.click(dialog().getByRole('button', { name: 'Preview' }));
    await heading('Import into Bills account');
    const reportKey = [...keys.reportsAll(B), 'held'];
    await qc.fetchQuery({ queryKey: reportKey, queryFn: () => 1 });
    fireEvent.click(dialog().getByRole('button', { name: 'Import 4 transactions' }));
    expect((await dialog().findByRole('alert')).textContent).toBe('No answer came back, so the import may or may not have happened. Preview again to see where things stand.');
    await waitFor(() => expect(qc.getQueryState(reportKey)?.isInvalidated).toBe(true));
    expect(dialog().queryByRole('button', { name: /^Import/ })).toBeNull();
    fireEvent.click(dialog().getByRole('button', { name: 'Preview again' }));
    await waitFor(() => expect(sent.previews).toHaveLength(2));
  });

  it('keeps the file out of storage and the query cache', async () => {
    start();
    await openDialog('bills');
    choose(CSV);
    await heading('Columns in this file');
    fireEvent.click(dialog().getByRole('button', { name: 'Preview' }));
    await heading('Import into Bills account');
    await act(async () => { await Promise.resolve(); });
    const stored = [localStorage, sessionStorage].flatMap((s) => Array.from({ length: s.length }, (_, i) => s.getItem(s.key(i) ?? '') ?? ''));
    expect(stored.join(' ')).not.toContain('WATTLE');
    const cached = qc.getQueryCache().getAll().map((q) => q.state.data);
    expect(cached.some((d) => d instanceof Blob)).toBe(false);
    expect(JSON.stringify(cached)).not.toContain('WATTLE');
    expect(window.location.href).not.toContain('WATTLE');
  });
});
