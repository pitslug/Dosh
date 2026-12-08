import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';

// Matching bank rows with typed ones (owner, 8 December 2026; SPEC 4.19; mockups/register.html): a proposed match shows a link
// icon before its date, and a click on it offers Unmatch, as the row menu does; Merge is in the row menu when exactly two ticked
// rows qualify; a refusal shows the server's words. The whole app against the invented server's trial budget, fresh each test.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_SECOND_BUDGET_ID, MERGE_TEXT } = await import('../../api/fixtures');
const { App } = await import('../../App');

function open() {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_SECOND_BUDGET_ID}/accounts/tr-spending`]}>
        <App />
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

let plain: Api;
beforeEach(() => { sessionStorage.clear(); plain = createFixtureApi({ signedIn: true }); server.api = plain; });
afterEach(() => { cleanup(); localStorage.clear(); });

const budget = () => plain.forBudget(FIXTURE_SECOND_BUDGET_ID);
const rowOf = async (label: RegExp) => (await screen.findByRole('checkbox', { name: label })).closest('tr') as HTMLTableRowElement;
const menu = () => screen.getByRole('menu');
const items = () => within(menu()).getAllByRole('menuitem').map((m) => m.querySelector('span')?.textContent);
const stored = async (payee: string) => (await budget().getRegister('tr-spending', {})).transactions.find((t) => t.payeeName === payee);

describe('a proposed match', () => {
  it('shows the link icon in its own column after the tick box; no other row has one', async () => {
    open();
    const row = await rowOf(/^Select Kingfisher Craft Supplies/);
    const icon = within(row).getByRole('button', { name: 'Matched with a bank transaction' });
    // In its own column, right after the tick box's, so the Date column keeps its width and the whole date.
    expect(icon.closest('td')).toBe(row.cells[1]);
    expect(row.cells[1]?.className).toBe('mk');
    expect(row.cells[2]?.textContent).toBe('08/12/2026');
    expect(screen.getAllByRole('button', { name: 'Matched with a bank transaction' })).toHaveLength(1);
  });

  it('offers Unmatch on a click of its icon; Unmatch puts the bank row back on its own', async () => {
    open();
    const row = await rowOf(/^Select Kingfisher Craft Supplies/);
    fireEvent.click(within(row).getByRole('button', { name: 'Matched with a bank transaction' }));
    expect(items()).toEqual(['Unmatch']);
    fireEvent.click(within(menu()).getByRole('menuitem', { name: /Unmatch/ }));
    expect(await screen.findByRole('checkbox', { name: /^Select KINGFISHER CRAFT 042/ })).toBeTruthy();
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Matched with a bank transaction' })).toBeNull());
    expect(await stored('Kingfisher Craft Supplies')).toMatchObject({ proposedMatch: false, date: '2026-12-07' });
  });

  it('offers Unmatch in the row menu', async () => {
    open();
    fireEvent.contextMenu((await rowOf(/^Select Kingfisher Craft Supplies/)).cells[3] as HTMLElement);
    expect(items()).toContain('Unmatch');
    expect(items()).not.toContain('Merge');
  });

  it('loses its icon once approved', async () => {
    open();
    const row = await rowOf(/^Select Kingfisher Craft Supplies/);
    fireEvent.click(row.querySelector('button.st') as HTMLElement);
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Matched with a bank transaction' })).toBeNull());
  });
});

describe('merge', () => {
  it('is in the row menu for exactly two ticked rows that qualify, and makes the typed row the match', async () => {
    open();
    const typed = await rowOf(/^Select Paperbark Bakery/);
    const bank = await rowOf(/^Select PAPERBARK BAKERY 7/);
    fireEvent.click(within(typed).getByRole('checkbox'));
    fireEvent.contextMenu(typed.cells[3] as HTMLElement);
    expect(items()).not.toContain('Merge');
    fireEvent.keyDown(menu(), { key: 'Escape' });
    fireEvent.click(within(bank).getByRole('checkbox'));
    fireEvent.contextMenu(bank.cells[3] as HTMLElement);
    expect(items()).toContain('Merge');
    fireEvent.click(within(menu()).getByRole('menuitem', { name: /Merge/ }));
    await waitFor(() => expect(screen.queryByRole('checkbox', { name: /^Select PAPERBARK BAKERY 7/ })).toBeNull());
    const merged = await rowOf(/^Select Paperbark Bakery/);
    expect(await within(merged).findByRole('button', { name: 'Matched with a bank transaction' })).toBeTruthy();
  });

  it('is not offered for two rows of different amounts', async () => {
    open();
    const typed = await rowOf(/^Select Casual work/);
    const bank = await rowOf(/^Select PAPERBARK BAKERY 7/);
    fireEvent.click(within(typed).getByRole('checkbox'));
    fireEvent.click(within(bank).getByRole('checkbox'));
    fireEvent.contextMenu(bank.cells[3] as HTMLElement);
    expect(items()).not.toContain('Merge');
  });

  it('shows the server’s words when it refuses', async () => {
    open();
    const typed = await rowOf(/^Select Paperbark Bakery/);
    const bank = await rowOf(/^Select PAPERBARK BAKERY 7/);
    fireEvent.click(within(typed).getByRole('checkbox'));
    fireEvent.click(within(bank).getByRole('checkbox'));
    // Approved meanwhile, elsewhere: the screen still shows it waiting.
    const id = (await stored('PAPERBARK BAKERY 7'))?.id ?? '';
    await budget().updateTransaction(id, { categoryId: 'tr-food' });
    await budget().updateTransaction(id, { state: 'cleared' });
    fireEvent.contextMenu(bank.cells[3] as HTMLElement);
    fireEvent.click(within(menu()).getByRole('menuitem', { name: /Merge/ }));
    expect(await screen.findByText(MERGE_TEXT.bankApproved)).toBeTruthy();
  });
});
