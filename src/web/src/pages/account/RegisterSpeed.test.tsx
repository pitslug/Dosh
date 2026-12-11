import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { ApiError, type Api, type BudgetApi } from '../../api/api';

// How quick a register feels (docs/SPEC.md 4.26): only the rows near the screen are drawn, and a tick shows at once. The whole
// app against the invented server, fresh each test, with an account of 250 invented bank rows.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_SECOND_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');

const ROWS = 250;
/** The i-th bank row, newest first: its own amount, so each row's label is its own. */
const fedRows = Array.from({ length: ROWS }, (_, i) => ({
  budgetId: FIXTURE_SECOND_BUDGET_ID, accountId: 'tr-spending', payeeName: 'Paperbark Bakery', amountCents: -(10000 + i),
  date: new Date(Date.UTC(2026, 10, 30 - i)).toISOString().slice(0, 10),
}));
const label = (i: number) => `Select Paperbark Bakery, −$${((10000 + i) / 100).toFixed(2)}`;
const box = (i: number) => screen.findByRole('checkbox', { name: label(i) });
const absent = (i: number) => expect(screen.queryByRole('checkbox', { name: label(i) })).toBeNull();
const rowOf = async (i: number) => (await box(i)).closest('tr') as HTMLTableRowElement;
const tickOf = async (i: number) => (await rowOf(i)).querySelector('button.st') as HTMLButtonElement;
const words = async (i: number) => (await tickOf(i)).getAttribute('aria-label')?.split('.')[0];
const drawn = () => document.querySelectorAll('.reg tbody input[type=checkbox]').length;
const scroller = () => document.querySelector('.reg .scroll') as HTMLElement;
const toast = () => document.querySelector('#toast')?.textContent;

type Call = { method: string; args: unknown[] };
let calls: Call[] = [];
/** How a call is answered: given the real answer to make, and the call. */
let answer: (c: Call, real: () => Promise<unknown>) => Promise<unknown>;
const ids: Record<number, string> = {};

beforeEach(() => {
  sessionStorage.clear();
  // Never idle, so no account is read ahead and every register read counted here is the page's own.
  window.requestIdleCallback = () => 0;
  calls = [];
  answer = (_c, real) => real();
  const real = createFixtureApi({ signedIn: true, fedRows });
  server.api = new Proxy(real, {
    get: (t, key: string) => key !== 'forBudget' ? (t as unknown as Record<string, unknown>)[key] : (id: string) => new Proxy(t.forBudget(id), {
      get: (b, method: string) => {
        const fn = (b as unknown as Record<string, unknown>)[method] as (...a: unknown[]) => Promise<unknown>;
        return typeof fn !== 'function' ? fn : (...args: unknown[]) => {
          const call = { method, args };
          calls.push(call);
          return answer(call, () => fn.apply(b, args));
        };
      },
    }),
  }) as Api;
});
afterEach(() => { cleanup(); localStorage.clear(); delete (window as Partial<Window>).requestIdleCallback; });

let qc: QueryClient;
async function open() {
  qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_SECOND_BUDGET_ID}/accounts/tr-spending`]}><App /></MemoryRouter>
    </QueryClientProvider>,
  );
  await box(0);
  const { transactions } = await server.api.forBudget(FIXTURE_SECOND_BUDGET_ID).getRegister('tr-spending', {});
  for (const t of transactions) ids[-t.amountCents - 10000] = t.id;
  await act(async () => { await settled(); });
  calls = [];
}
const settled = () => waitFor(() => expect(qc.isFetching()).toBe(0));
const key = (k: string, more = {}) => fireEvent.keyDown(document.body, { key: k, ...more });
const gate = () => { let open = () => {}; const p = new Promise<void>((r) => { open = r; }); return { p, open }; };
const sent = (method: keyof BudgetApi) => calls.filter((c) => c.method === method);

/** Gives the list a height, as a browser would, with `at` the scroll position. */
function layout(at: number) {
  const el = scroller();
  Object.defineProperty(el, 'scrollHeight', { configurable: true, get: () => drawn() * 33 });
  Object.defineProperty(el, 'clientHeight', { configurable: true, get: () => 600 });
  el.scrollTop = at;
}

describe('only the rows near the screen are drawn', () => {
  it('100 at first, and 100 more near the end of the scroll', async () => {
    await open();
    expect(drawn()).toBe(100);
    expect(document.querySelector('tr.more')?.textContent).toBe('More appear as you scroll.');
    layout(0);
    fireEvent.scroll(scroller());
    expect(drawn()).toBe(100);
    layout(100 * 33 - 600);
    fireEvent.scroll(scroller());
    expect(drawn()).toBe(200);
    layout(200 * 33 - 600);
    fireEvent.scroll(scroller());
    // Every row: the bank's 250 and the trial budget's own five.
    expect(drawn()).toBe(255);
    expect(document.querySelector('tr.more')).toBeNull();
  });

  it('the rows grown to are kept when a write refreshes the list, and a row the write moves far down is not followed', async () => {
    await open();
    layout(100 * 33 - 600);
    fireEvent.scroll(scroller());
    fireEvent.click(await tickOf(0));
    await waitFor(() => expect(toast()).toBe('Approved and cleared'));
    expect(drawn()).toBe(200);
  });

  it('End draws every row and goes to the end', async () => {
    await open();
    layout(0);
    expect(key('End')).toBe(false);
    expect(drawn()).toBe(255);
    expect(scroller().scrollTop).toBe(255 * 33);
  });

  it('an arrow past the last drawn row draws the row it moves to, and brings it into view', async () => {
    await open();
    const seen: (string | null)[] = [];
    Element.prototype.scrollIntoView = function (this: Element) { seen.push(this.querySelector('input')?.getAttribute('aria-label') ?? null); };
    try {
      const last = [...document.querySelectorAll<HTMLElement>('.reg tbody input[type=checkbox]')].at(-1) as HTMLElement;
      fireEvent.click(last);
      key('ArrowDown');
      expect(drawn()).toBe(200);
      const current = document.querySelector('tr.cur input')?.getAttribute('aria-label');
      expect(current).toBe(label(98));
      expect(seen.at(-1)).toBe(current);
    } finally {
      delete (Element.prototype as Partial<Element>).scrollIntoView;
    }
  });

  it('select all ticks every row, drawn or not, and the bulk action reaches them', async () => {
    await open();
    fireEvent.click(screen.getByRole('checkbox', { name: 'Select all' }));
    expect(screen.getByRole('toolbar').textContent).toContain('255 selected');
    expect(drawn()).toBe(100);
    fireEvent.click(screen.getByRole('button', { name: 'Mark cleared' }));
    await waitFor(() => expect(sent('bulkTransactions')).toHaveLength(1));
    expect((sent('bulkTransactions')[0]?.args[0] as { ids: string[] }).ids).toHaveLength(255);
    await waitFor(() => expect(toast()).toMatch(/marked cleared/));
  });

  it('shift-click reaches across rows drawn later', async () => {
    await open();
    fireEvent.click(await box(0));
    key('End');
    fireEvent.click(await box(199), { shiftKey: true });
    expect(screen.getByRole('toolbar').textContent).toContain('200 selected');
  });

  it('a search finds a row not drawn, and clearing it starts again at 100', async () => {
    await open();
    key('End');
    expect(drawn()).toBe(255);
    fireEvent.change(screen.getByRole('searchbox', { name: /search/i }), { target: { value: 'casual' } });
    expect(drawn()).toBe(1);
    fireEvent.change(screen.getByRole('searchbox', { name: /search/i }), { target: { value: '' } });
    expect(drawn()).toBe(100);
  });

  it('a new search leaves the current row current, and does not draw down to it', async () => {
    await open();
    key('End');
    fireEvent.click(await rowOf(150));
    fireEvent.change(screen.getByRole('searchbox', { name: /search/i }), { target: { value: 'bakery' } });
    expect(drawn()).toBe(100);
    key('ArrowDown');
    expect(document.querySelector('tr.cur input')?.getAttribute('aria-label')).toBe(label(151));
  });

  it('a row past 100 edits in place, stays through a refresh, and undo leaves it there', async () => {
    await open();
    key('End');
    const row = await rowOf(180);
    fireEvent.click(row);
    key('e');
    const memo = await waitFor(() => document.querySelector('tr.editing input[aria-label="Note"], tr.editing input[placeholder="Note"]') as HTMLInputElement);
    fireEvent.change(memo, { target: { value: 'invented' } });
    // A new search starts the list again at 100, but never takes away the row being edited.
    fireEvent.change(screen.getByRole('searchbox', { name: /search/i }), { target: { value: 'bakery' } });
    expect(memo.isConnected).toBe(true);
    expect(drawn()).toBeLessThan(250);
    fireEvent.keyDown(memo, { key: 'Enter', ctrlKey: true });
    await waitFor(() => expect(document.querySelector('tr.editing')).toBeNull());
    // Saved, so approved: it has gone to its place among the cleared rows.
    key('End');
    await waitFor(async () => expect((await rowOf(180)).textContent).toContain('invented'));
    await waitFor(() => expect(screen.getByRole('button', { name: 'Undo' }).getAttribute('aria-disabled')).not.toBe('true'));
    fireEvent.keyDown(document.body, { key: 'z', ctrlKey: true });
    await waitFor(() => expect(toast()).toMatch(/^Undone/));
    expect(document.querySelector('tr.cur input')?.getAttribute('aria-label')).toBe(label(180));
    expect(document.querySelector('tr.cur')?.textContent).not.toContain('invented');
  });

  it('undo draws the row it makes current, though a new search had started the list again', async () => {
    await open();
    key('End');
    fireEvent.click(await rowOf(230));
    key('c');
    await waitFor(() => expect(toast()).toBe('Approved and cleared'));
    // Still the current row, so only the undo itself says to go to it.
    fireEvent.change(screen.getByRole('searchbox', { name: /search/i }), { target: { value: 'b' } });
    expect(drawn()).toBe(100);
    absent(230);
    await waitFor(() => expect(screen.getByRole('button', { name: 'Undo' }).getAttribute('aria-disabled')).not.toBe('true'));
    fireEvent.click(screen.getByRole('button', { name: 'Undo' }));
    await waitFor(() => expect(document.querySelector('tr.cur input')?.getAttribute('aria-label')).toBe(label(230)));
  });
});

describe('a tick shows at once', () => {
  const held = (method: string, g: { p: Promise<void> }, which: (c: Call) => boolean = () => true) => {
    answer = async (c, real) => { if (c.method === method && which(c)) await g.p; return real(); };
  };

  it('before the server answers, and the order, figures and counts wait for it', async () => {
    await open();
    const g = gate();
    held('updateTransaction', g);
    const before = document.querySelector('.acct-head')?.textContent;
    const at = (await rowOf(5)).rowIndex;
    try {
      fireEvent.click(await tickOf(5));
      expect(await words(5)).toBe('Cleared');
      expect((await rowOf(5)).rowIndex).toBe(at);
      expect(document.querySelector('.acct-head')?.textContent).toBe(before);
    } finally { g.open(); }
    await waitFor(() => expect(toast()).toBe('Approved and cleared'));
    key('End');
    expect(await words(5)).toBe('Cleared');
    expect(document.querySelector('.acct-head')?.textContent).not.toBe(before);
  });

  it('a refusal puts it back and says the server’s words', async () => {
    await open();
    const g = gate();
    answer = async (c, real) => {
      if (c.method !== 'updateTransaction') return real();
      await g.p;
      throw new ApiError(409, 'Invented refusal.', null, null, null);
    };
    try {
      fireEvent.click(await tickOf(5));
      expect(await words(5)).toBe('Cleared');
    } finally { g.open(); }
    await waitFor(() => expect(toast()).toBe('Invented refusal.'));
    expect(await words(5)).toBe('To approve');
  });

  it('two ticks overlap: the first’s refresh never flickers the second back', async () => {
    await open();
    const g = gate();
    held('updateTransaction', g, (c) => c.args[0] === ids[6]);
    try {
      fireEvent.click(await tickOf(5));
      fireEvent.click(await tickOf(6));
      expect(sent('updateTransaction').map((c) => c.args[0])).toEqual([ids[5], ids[6]]);
      const second = await tickOf(6);
      const shown: (string | null)[] = [];
      const watch = new MutationObserver(() => shown.push(second.getAttribute('aria-label')));
      watch.observe(second, { attributes: true });
      await waitFor(() => expect(toast()).toBe('Approved and cleared'));
      // The first has gone to its place among the cleared rows, past those drawn.
      absent(5);
      key('End');
      expect(await words(5)).toBe('Cleared');
      expect(await words(6)).toBe('Cleared');
      watch.disconnect();
      expect(shown).toEqual([]);
    } finally { g.open(); }
    await settled();
    await waitFor(async () => expect(await words(6)).toBe('Cleared'));
  });

  it('a tick while the last one’s refresh is on its way', async () => {
    await open();
    const g = gate();
    let armed = true;
    answer = async (c, real) => {
      const early = await real();
      if (armed && c.method === 'getRegister') { armed = false; await g.p; }
      return early;
    };
    try {
      fireEvent.click(await tickOf(5));
      await waitFor(() => expect(armed).toBe(false));
      expect(await words(5)).toBe('Cleared');
      fireEvent.click(await tickOf(6));
      expect(await words(6)).toBe('Cleared');
      await waitFor(() => expect(sent('getRegister')).toHaveLength(2));
      // The first's read is no longer wanted, so it stops downloading.
      const [first, second] = sent('getRegister').map((c) => c.args[2] as AbortSignal | undefined);
      expect([first?.aborted, second?.aborted]).toEqual([true, false]);
    } finally { g.open(); }
    await settled();
    await waitFor(() => expect(toast()).toBe('Approved and cleared'));
    key('End');
    expect([await words(5), await words(6)]).toEqual(['Cleared', 'Cleared']);
  });

  it('a second tick on the same row waits for the first, then takes it back', async () => {
    await open();
    const g = gate();
    held('updateTransaction', g);
    try {
      fireEvent.click(await tickOf(5));
      fireEvent.click(await tickOf(5));
      expect(await words(5)).toBe('Not cleared');
      expect(sent('updateTransaction')).toHaveLength(1);
    } finally { g.open(); }
    await waitFor(() => expect(toast()).toBe('Marked not cleared, so it waits for approval again'));
    expect(sent('updateTransaction').map((c) => c.args[1])).toEqual([{ state: 'cleared' }, { state: 'uncleared' }]);
    expect(await words(5)).toBe('To approve');
  });

  it('the first tick’s refresh does not take the second’s symbol away', async () => {
    await open();
    const g = gate();
    answer = async (c, real) => { if (c.method === 'updateTransaction' && (c.args[1] as { state: string }).state === 'uncleared') await g.p; return real(); };
    try {
      fireEvent.click(await tickOf(5));
      fireEvent.click(await tickOf(5));
      key('End');
      // The first has landed: the row is in its place among the cleared rows.
      await waitFor(async () => expect((await rowOf(5)).rowIndex).toBeGreaterThan(200));
      // A later tick on another row says so only once every refresh before it has ended, the first tick's included.
      fireEvent.click(await tickOf(7));
      await waitFor(() => expect(toast()).toBe('Approved and cleared'));
      expect(await words(5)).toBe('Not cleared');
    } finally { g.open(); }
    await waitFor(() => expect(toast()).toBe('Marked not cleared, so it waits for approval again'));
  });

  it('a double click is one tick', async () => {
    await open();
    fireEvent.click(await tickOf(5), { detail: 1 });
    fireEvent.click(await tickOf(5), { detail: 2 });
    expect(await words(5)).toBe('Cleared');
    await waitFor(() => expect(toast()).toBe('Approved and cleared'));
    expect(sent('updateTransaction')).toHaveLength(1);
  });

  it.each([['Mark cleared', 'updateTransaction', { state: 'cleared' }], ['Approve', 'bulkTransactions', 'clear']])('the row menu’s %s says what it wants, whatever the row shows', async (item, method, body) => {
    await open();
    const g = gate();
    held('updateTransaction', g);
    try {
      fireEvent.click(await tickOf(5));
      fireEvent.contextMenu(await rowOf(5));
      fireEvent.click(screen.getByRole('menuitem', { name: new RegExp(`^${item}`) }));
      expect(await words(5)).toBe('Cleared');
    } finally { g.open(); }
    await waitFor(() => expect(calls.filter((c) => /^(update|bulk)Transaction/.test(c.method))).toHaveLength(2));
    const last = sent(method as keyof BudgetApi).at(-1);
    expect(typeof body === 'string' ? (last?.args[0] as { action: string }).action : last?.args[1]).toEqual(body);
    await settled();
  });

  it('a tick with no answer reads the account again, so one the server took is shown', async () => {
    await open();
    answer = async (c, real) => {
      const r = await real();
      if (c.method === 'updateTransaction') throw new TypeError('Failed to fetch');
      return r;
    };
    fireEvent.click(await tickOf(5));
    await waitFor(() => expect(sent('getRegister')).toHaveLength(1));
    key('End');
    await waitFor(async () => expect((await rowOf(5)).rowIndex).toBeGreaterThan(200));
    expect(await words(5)).toBe('Cleared');
  });

  it('a tick with no answer shows nothing that was not read, even while it is being read again', async () => {
    await open();
    const g = gate();
    answer = async (c, real) => {
      if (c.method === 'updateTransaction') throw new TypeError('Failed to fetch');
      if (c.method === 'getRegister') await g.p;
      return real();
    };
    try {
      fireEvent.click(await tickOf(5));
      await waitFor(() => expect(sent('getRegister')).toHaveLength(1));
      expect(await words(5)).toBe('To approve');
    } finally { g.open(); }
    await settled();
  });

  it('when its tick moves the current row past those drawn, the row now there becomes current and takes the focus', async () => {
    await open();
    const tick = await tickOf(5);
    tick.focus();
    fireEvent.click(tick);
    await waitFor(() => expect(toast()).toBe('Approved and cleared'));
    absent(5);
    expect(document.querySelector('tr.cur input')?.getAttribute('aria-label')).toBe(label(6));
    expect(document.activeElement?.getAttribute('aria-label')).toBe(label(6));
    expect(drawn()).toBe(100);
  });

  it('then leaves the focus alone if it was elsewhere', async () => {
    await open();
    fireEvent.click(await tickOf(5));
    const search = screen.getByRole('searchbox', { name: /search/i });
    search.focus();
    await waitFor(() => expect(toast()).toBe('Approved and cleared'));
    expect(document.querySelector('tr.cur input')?.getAttribute('aria-label')).toBe(label(6));
    expect(document.activeElement).toBe(search);
  });

  it('a bulk answer is still said when only some of its rows were ticked again', async () => {
    await open();
    const g = gate();
    held('bulkTransactions', g);
    const said: (string | null | undefined)[] = [];
    const watch = new MutationObserver(() => said.push(toast()));
    watch.observe(document.querySelector('#toast') as HTMLElement, { childList: true, characterData: true, subtree: true });
    try {
      for (const i of [5, 6]) fireEvent.click(await box(i));
      fireEvent.click(within(screen.getByRole('toolbar')).getByRole('button', { name: 'Mark cleared' }));
      fireEvent.click(await tickOf(5));
    } finally { g.open(); }
    await waitFor(() => expect(said).toContain('2 marked cleared'));
    await settled();
    watch.disconnect();
  });

  it('a second tick is not sent when the first was refused', async () => {
    await open();
    const g = gate();
    answer = async (c, real) => {
      if (c.method !== 'updateTransaction') return real();
      await g.p;
      throw new ApiError(409, 'Invented refusal.', null, null, null);
    };
    try {
      fireEvent.click(await tickOf(5));
      fireEvent.click(await tickOf(5));
    } finally { g.open(); }
    await waitFor(() => expect(toast()).toBe('Invented refusal.'));
    await settled();
    expect(sent('updateTransaction')).toHaveLength(1);
    expect(await words(5)).toBe('To approve');
  });

  it('a row that needs a category waits for the server', async () => {
    await open();
    const row = (await screen.findByRole('checkbox', { name: 'Select PAPERBARK BAKERY 7, −$18.50' })).closest('tr') as HTMLTableRowElement;
    const tick = row.querySelector('button.st') as HTMLButtonElement;
    fireEvent.click(tick);
    expect(tick.getAttribute('aria-label')).toMatch(/^To approve/);
    await waitFor(() => expect(toast()).toMatch(/category/i));
    expect(tick.getAttribute('aria-label')).toMatch(/^To approve/);
  });

  it('a reconciled row asks first', async () => {
    await open();
    key('End');
    const row = (await screen.findByRole('checkbox', { name: /^Select Starting balance/ })).closest('tr') as HTMLTableRowElement;
    fireEvent.click(row.querySelector('button.st') as HTMLButtonElement);
    expect(row.querySelector('button.st')?.className).toBe('st r');
    expect(await screen.findByText('Unlock and mark not cleared?')).toBeTruthy();
    expect(sent('updateTransaction')).toHaveLength(0);
  });

  it.each([['the A key', async () => { key('a'); }], ['the row menu', async () => { fireEvent.contextMenu(await rowOf(5)); fireEvent.click(screen.getByRole('menuitem', { name: /^Approve/ })); }]])('with %s', async (_n, go) => {
    await open();
    const g = gate();
    held('bulkTransactions', g);
    try {
      fireEvent.click(await rowOf(5));
      await go();
      expect(await words(5)).toBe('Cleared');
    } finally { g.open(); }
    await waitFor(() => expect(toast()).toBe('Approved and cleared'));
  });

  it('with the bulk bar, both ways, leaving the rows that need a category', async () => {
    await open();
    const g = gate();
    held('bulkTransactions', g);
    const bar = () => within(screen.getByRole('toolbar'));
    try {
      for (const i of [5, 6]) fireEvent.click(await box(i));
      fireEvent.click(screen.getByRole('checkbox', { name: 'Select PAPERBARK BAKERY 7, −$18.50' }));
      fireEvent.click(bar().getByRole('button', { name: 'Mark cleared' }));
      expect([await words(5), await words(6), await words(7)]).toEqual(['Cleared', 'Cleared', 'To approve']);
      expect(document.querySelector('[aria-label^="To approve. PAPERBARK BAKERY 7"]')).toBeTruthy();
      // The other way before the first is answered: it shows at once and is sent after it.
      fireEvent.click(bar().getByRole('button', { name: 'Mark not cleared' }));
      expect([await words(5), await words(6)]).toEqual(['Not cleared', 'Not cleared']);
      expect(sent('bulkTransactions')).toHaveLength(1);
    } finally { g.open(); }
    await waitFor(() => expect(sent('bulkTransactions').map((c) => (c.args[0] as { action: string }).action)).toEqual(['clear', 'unclear']));
    await settled();
    await waitFor(async () => expect([await words(5), await words(6)]).toEqual(['To approve', 'To approve']));
  });
});
