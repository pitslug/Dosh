import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';

// Owner requests after using the register on real data (1 December 2026): no filler words in the Note column, dates with
// the year, thin one-line rows, and the second click opening the edit row with the clicked cell's box ready to type in.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');

function open() {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/accounts/everyday`]}>
        <App />
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

beforeEach(() => { sessionStorage.clear(); server.api = createFixtureApi({ signedIn: true }); });
afterEach(() => { cleanup(); localStorage.clear(); });

const home = () => server.api.forBudget(FIXTURE_BUDGET_ID);
const rowOf = async (name: RegExp) => (await screen.findByRole('checkbox', { name })).closest('tr') as HTMLTableRowElement;
const FILLER = /from the bank|tick to approve|choose a category/i;

describe('a row waiting for approval', () => {
  it('shows only its own note in the Note column, and nothing where it has none', async () => {
    const grocer = await home().getRegister('everyday', {}).then((r) => r.transactions.find((t) => t.payeeName === 'Evergas'));
    await home().updateTransaction(grocer?.id ?? '', { memo: 'Quarter to 30 November' });
    open();
    const evergas = await rowOf(/^Select Evergas/);
    expect(evergas.className).toContain('fresh');
    expect(evergas.cells[5]?.textContent).toBe('Quarter to 30 November');
    const waiting = await rowOf(/^Select Harvest Lane Grocer, −\$167\.30/);
    expect(waiting.cells[5]?.textContent).toBe('');
    for (const row of document.querySelectorAll<HTMLTableRowElement>('.reg tbody tr')) expect(row.cells[5]?.textContent ?? '').not.toMatch(FILLER);
  });

  it('keeps the words as the description of its state control, not its name, and on hover', async () => {
    open();
    const waiting = await rowOf(/^Select Harvest Lane Grocer, −\$167\.30/);
    const tick = within(waiting).getByRole('button', { name: 'Entered, not at the bank yet. Harvest Lane Grocer' });
    const described = (tick.getAttribute('aria-describedby') ?? '').split(' ').map((id) => document.getElementById(id)?.textContent ?? '').join(' ');
    expect(described).toBe('From the bank. Choose a category, then tick to approve.');
    expect(tick.title).toContain('From the bank. Choose a category, then tick to approve.');
    const evergas = await rowOf(/^Select Evergas/);
    const evergasTick = within(evergas).getByRole('button', { name: 'Entered, not at the bank yet. Evergas' });
    expect(document.getElementById(evergasTick.getAttribute('aria-describedby') ?? '')?.textContent).toBe('From the bank. Tick to approve.');
    // A row not waiting has no such description.
    const fruit = await rowOf(/^Select Corner Fruit Shop/);
    expect(within(fruit).getByRole('button', { name: /\. Corner Fruit Shop$/ }).getAttribute('aria-describedby')).toBeNull();
  });

  it('is not found by searching for those words', async () => {
    open();
    await rowOf(/^Select Evergas/);
    fireEvent.change(screen.getByRole('searchbox'), { target: { value: 'from the bank' } });
    await waitFor(() => expect(screen.queryByRole('checkbox', { name: /^Select Evergas/ })).toBeNull());
  });
});

describe('dates in the register', () => {
  it('show the year, dd/mm/yyyy, the same shape the date box shows', async () => {
    open();
    const fruit = await rowOf(/^Select Corner Fruit Shop/);
    expect(fruit.cells[2]?.textContent).toBe('08/12/2026');
    const reconciled = await rowOf(/^Select Starting balance/);
    expect(reconciled.cells[2]?.textContent).toBe('01/11/2026');
  });
});

describe('idle rows are one line', () => {
  it('carry the whole payee, category and note as a title, since a narrow column cuts them short', async () => {
    const t = await home().getRegister('everyday', {}).then((r) => r.transactions.find((x) => x.payeeName === 'Southern Mobile'));
    await home().updateTransaction(t?.id ?? '', { memo: 'Two phones on one plan, invented account ending 0000, December' });
    open();
    const mobile = await rowOf(/^Select Southern Mobile/);
    expect(mobile.cells[3]?.title).toBe('Southern Mobile');
    // Rows draw before the categories arrive; the full name follows them.
    await waitFor(() => expect(mobile.cells[4]?.title).toBe('Bills: Phones'));
    expect(mobile.cells[5]?.title).toBe('Two phones on one plan, invented account ending 0000, December');
    // The words are whole in the page for screen readers; only the drawing cuts them short.
    expect(mobile.cells[5]?.textContent).toBe('Two phones on one plan, invented account ending 0000, December');
    // A cell holding the category chooser has no title: the chooser names itself.
    const waiting = await rowOf(/^Select Harvest Lane Grocer, −\$167\.30/);
    expect(waiting.cells[4]?.getAttribute('title')).toBeNull();
  });
});

describe('the second click on a row opens it with the clicked cell\'s box ready to type in', () => {
  const box = (name: RegExp) => screen.findByRole(name.source.includes('Payee') || name.source.includes('Category') ? 'combobox' : 'textbox', { name });
  const expectSelected = (el: HTMLElement) => {
    const input = el as HTMLInputElement;
    expect(document.activeElement).toBe(input);
    expect([input.selectionStart, input.selectionEnd]).toEqual([0, input.value.length]);
  };
  for (const [cell, name, value] of [
    [3, /^Payee, Corner Fruit Shop/, 'Corner Fruit Shop'],
    [4, /^Category, Corner Fruit Shop/, 'Living: Groceries'],
    [5, /^Note, Corner Fruit Shop/, ''],
    [6, /^Amount out, Corner Fruit Shop/, '34.60'],
    [7, /^Amount in, Corner Fruit Shop/, ''],
    [8, /^Payee, Corner Fruit Shop/, 'Corner Fruit Shop'],
    [9, /^Payee, Corner Fruit Shop/, 'Corner Fruit Shop'],
    [0, /^Payee, Corner Fruit Shop/, 'Corner Fruit Shop'],
    // The link icon's column (SPEC 4.19) has no box of its own.
    [1, /^Payee, Corner Fruit Shop/, 'Corner Fruit Shop'],
  ] as const) {
    it(`cell ${cell} focuses ${name.source}, its text selected`, async () => {
      open();
      const row = await rowOf(/^Select Corner Fruit Shop/);
      fireEvent.click(row.cells[cell] as HTMLElement);
      fireEvent.click(row.cells[cell] as HTMLElement);
      const input = await box(name);
      expect((input as HTMLInputElement).value).toBe(value);
      expectSelected(input);
    });
  }

  it('the Date cell focuses the date box', async () => {
    open();
    const row = await rowOf(/^Select Corner Fruit Shop/);
    fireEvent.click(row.cells[2] as HTMLElement);
    fireEvent.click(row.cells[2] as HTMLElement);
    const date = await screen.findByLabelText(/^Date, Corner Fruit Shop/);
    expect(document.activeElement).toBe(date);
  });

  it('keeps the focus where it landed when the payee search answers', async () => {
    open();
    const row = await rowOf(/^Select Corner Fruit Shop/);
    act(() => { fireEvent.click(row.cells[5] as HTMLElement); fireEvent.click(row.cells[5] as HTMLElement); });
    const note = await box(/^Note, Corner Fruit Shop/);
    expect(document.activeElement).toBe(note);
    // The payee search for the row's own payee answers after the row is drawn.
    await act(async () => { await new Promise((r) => setTimeout(r, 50)); });
    expect(document.activeElement).toBe(note);
  });

  it('opens with Payee focused and selected from the keyboard', async () => {
    open();
    const row = await rowOf(/^Select Corner Fruit Shop/);
    fireEvent.click(row.cells[6] as HTMLElement);
    fireEvent.keyDown(window, { key: 'e' });
    expectSelected(await box(/^Payee, Corner Fruit Shop/));
  });

  it('falls back to Payee on a payment, where Category is words rather than a box', async () => {
    await home().createTransaction({ accountId: 'everyday', date: '2026-12-11', amountCents: -40000, transferAccountId: 'card' });
    open();
    const payment = await rowOf(/^Select Payment to Credit card/);
    fireEvent.click(payment.cells[4] as HTMLElement);
    fireEvent.click(payment.cells[4] as HTMLElement);
    const payee = await box(/^Payee, /);
    expect((payee as HTMLInputElement).value).toBe('Payment: Credit card');
    expectSelected(payee);
  });

  it('falls back to Payee on a transfer with no budget effect, where Category is a quiet note', async () => {
    open();
    const transfer = await rowOf(/^Select Transfer to Offset/);
    fireEvent.click(transfer.cells[4] as HTMLElement);
    fireEvent.click(transfer.cells[4] as HTMLElement);
    await screen.findByText('No category on a transfer');
    expectSelected(await box(/^Payee, /));
  });
});
