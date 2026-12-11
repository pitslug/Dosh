import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, useNavigate } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../api/api';

// The Payees window (SPEC 4.12, "Web client"; mockups/assets/windows.js), opened from the budget menu over the budget
// page. The whole app runs against the invented server, fresh for each test, whose payees are invented.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID, FIXTURE_SECOND_BUDGET_ID } = await import('../api/fixtures');
const { reportBudgetGone } = await import('../api/budgetGone');
const { App } = await import('../App');
const { ApiError } = await import('../api/api');

function Elsewhere() {
  const go = useNavigate();
  return <button type="button" onClick={() => go(`/b/${FIXTURE_SECOND_BUDGET_ID}/budget`)}>go to the other budget</button>;
}
function open() {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/budget`]}><App /><Elsewhere /></MemoryRouter>
    </QueryClientProvider>,
  );
  return qc;
}
const fixtures = (viewer: 'admin' | 'member' = 'admin') => createFixtureApi({ signedIn: true, viewer, onBudgetNotFound: reportBudgetGone });
const home = () => server.api.forBudget(FIXTURE_BUDGET_ID);
const other = () => server.api.forBudget(FIXTURE_SECOND_BUDGET_ID);
const section = () => within(screen.getByRole('dialog', { name: 'Payees' }));
const table = () => within(screen.getByRole('list', { name: 'Payees' }));
const panel = () => within(screen.getByRole('region', { name: 'Chosen payee' }));
const rowButtons = () => table().queryAllByRole('button');
/** A row's button is named by the payee's name; its counts and other names describe it. */
const rowNames = () => rowButtons().map((b) => b.querySelector('b')?.textContent);
const rowOf = (name: string) => table().getByRole('button', { name });
const filter = (v: string) => fireEvent.change(section().getByLabelText('Search payees'), { target: { value: v } });
const problem = async () => (await panel().findByRole('alert')).textContent;

async function payee(name: string) {
  const all = await home().listAllPayees();
  const p = all.find((x) => x.name === name);
  if (!p) throw new Error(`no fixture payee ${name}`);
  return p;
}
/** Opens the Payees window from the budget menu of the budget on screen, and waits for its list. */
async function loaded(budgetName = 'Household', first = 'Harvest Lane Grocer') {
  fireEvent.click(await screen.findByRole('button', { name: `${budgetName}: budget menu` }));
  fireEvent.click(screen.getByRole('button', { name: 'Payees' }));
  await screen.findByRole('dialog', { name: 'Payees' });
  await screen.findByRole('list', { name: 'Payees' });
  await table().findByRole('button', { name: first });
}
async function pick(name: string) {
  fireEvent.click(table().getByRole('button', { name }));
  await panel().findByRole('heading', { name });
}
/** Types a new name and presses Enter, which saves it (as leaving the box does). */
function rename(to: string) {
  fireEvent.change(panel().getByLabelText('Name'), { target: { value: to } });
  fireEvent.keyDown(panel().getByLabelText('Name'), { key: 'Enter' });
}

beforeEach(() => { sessionStorage.clear(); server.api = fixtures(); });
afterEach(() => { cleanup(); localStorage.clear(); });

describe('Payees', () => {
  it('lists this budget’s payees by name with their transactions and other names', async () => {
    open();
    await loaded();
    const names = rowNames();
    expect(names).toEqual([...names].sort((a, b) => (a ?? '').localeCompare(b ?? '', undefined, { sensitivity: 'base' })));
    const harvest = await payee('Harvest Lane Grocer');
    const row = within(rowOf('Harvest Lane Grocer'));
    expect(row.getByText(`${harvest.transactionCount} transactions`)).toBeTruthy();
    expect(row.getByText(/^Also .*HARVEST LANE GROCER 0417/)).toBeTruthy();
    expect(rowOf('Harvest Lane Grocer').getAttribute('aria-describedby')).toBeTruthy();
    expect(names).not.toContain('Kingfisher Craft Supplies');
  });

  it('moves between rows with the arrow keys, and a keyboard pick opens the payee with focus on its name', async () => {
    open();
    await loaded();
    const buttons = rowButtons;
    const [first, second] = buttons() as [HTMLElement, HTMLElement, ...HTMLElement[]];
    first.focus();
    fireEvent.keyDown(first, { key: 'ArrowDown' });
    expect(document.activeElement).toBe(second);
    fireEvent.keyDown(second, { key: 'ArrowUp' });
    expect(document.activeElement).toBe(first);
    // Nothing above the first row: focus stays put.
    fireEvent.keyDown(first, { key: 'ArrowUp' });
    expect(document.activeElement).toBe(first);
    const last = buttons().at(-1) as HTMLElement;
    last.focus();
    fireEvent.keyDown(last, { key: 'ArrowDown' });
    expect(document.activeElement).toBe(last);
    // Other keys are left alone: focus stays put, nothing is selected and no panel opens.
    second.focus();
    for (const key of ['ArrowRight', 'ArrowLeft', 'Home', 'End']) fireEvent.keyDown(second, { key });
    expect(document.activeElement).toBe(second);
    expect(buttons().filter((b) => b.getAttribute('aria-current'))).toEqual([]);
    expect(panel().queryByRole('heading', { level: 3 })).toBeNull();
    // Enter or Space on the row's button is a click with no pointer (detail 0): the panel opens and takes focus.
    second.focus();
    fireEvent.click(second, { detail: 0 });
    const title = await panel().findByRole('heading', { name: second.querySelector('b')?.textContent ?? '' });
    await waitFor(() => expect(document.activeElement).toBe(title));
    expect(second.getAttribute('aria-current')).toBe('true');
    // A pointer click opens it too, but leaves focus on the row's button the person clicked.
    first.focus();
    fireEvent.click(first, { detail: 1 });
    await panel().findByRole('heading', { name: first.querySelector('b')?.textContent ?? '' });
    expect(document.activeElement).toBe(first);
  });

  it('filters by the shown name and by other names, ignoring case', async () => {
    open();
    await loaded();
    filter('fruit');
    expect(rowNames()).toEqual(['Corner Fruit Shop']);
    filter('harvest lane grocer 04');
    expect(rowNames()).toEqual(['Harvest Lane Grocer']);
    filter('nothing like this');
    expect(rowButtons()).toHaveLength(0);
    expect(section().getByText('No payee matches that search.')).toBeTruthy();
  });

  it('renames through the budget on screen, and the panel shows the new name', async () => {
    const update = vi.spyOn(home(), 'updatePayee');
    const elsewhere = vi.spyOn(other(), 'updatePayee');
    const p = await payee('Evergas');
    open();
    await loaded();
    await pick('Evergas');
    rename('Evergas Bottled Gas');
    await panel().findByRole('heading', { name: 'Evergas Bottled Gas' });
    expect(update).toHaveBeenCalledWith(p.id, { name: 'Evergas Bottled Gas' });
    expect(elsewhere).not.toHaveBeenCalled();
    // The old name stays as an other name.
    expect(await panel().findByText('Evergas')).toBeTruthy();
  });

  it('shows a rename to another payee’s name refused in the server’s words, with its hint to merge instead', async () => {
    open();
    await loaded();
    await pick('Evergas');
    rename('HARVEST LANE GROCER 0417');
    expect(await problem()).toBe('Another payee already answers to HARVEST LANE GROCER 0417. Merge this payee into it instead.');
  });

  it('does not send a refused name again when the box is left still holding it, but sends an edited one', async () => {
    const update = vi.spyOn(home(), 'updatePayee');
    open();
    await loaded();
    await pick('Evergas');
    rename('HARVEST LANE GROCER 0417');
    expect(await problem()).toBe('Another payee already answers to HARVEST LANE GROCER 0417. Merge this payee into it instead.');
    expect(update).toHaveBeenCalledTimes(1);
    fireEvent.blur(panel().getByLabelText('Name'));
    expect(update).toHaveBeenCalledTimes(1);
    expect(panel().getByRole('alert').textContent).toBe('Another payee already answers to HARVEST LANE GROCER 0417. Merge this payee into it instead.');
    // An edited name is the person's new answer: leaving the box sends it.
    fireEvent.change(panel().getByLabelText('Name'), { target: { value: 'Evergas Bottled Gas' } });
    fireEvent.blur(panel().getByLabelText('Name'));
    await panel().findByRole('heading', { name: 'Evergas Bottled Gas' });
    expect(update).toHaveBeenCalledTimes(2);
  });

  it('reads whether a payee is used from the server\'s flag, with words for one used only by split lines', async () => {
    // Not reachable through the fixtures (a line's payee is its parent's), so the list is stubbed.
    const scoped = home();
    const real = scoped.listAllPayees.bind(scoped);
    vi.spyOn(scoped, 'listAllPayees').mockImplementation(async () =>
      (await real()).map((p) => (p.name === 'Corner Fruit Shop' ? { ...p, transactionCount: 0, unused: false } : p)));
    open();
    await loaded();
    expect(within(rowOf('Corner Fruit Shop')).getByText(/^Used only by split lines/)).toBeTruthy();
    await pick('Corner Fruit Shop');
    expect(panel().getByText('Used only by split lines')).toBeTruthy();
    expect(panel().getByText('Used only by split lines, so it cannot be deleted. Merge it into another payee instead.')).toBeTruthy();
    expect(panel().queryByRole('button', { name: 'Delete payee' })).toBeNull();
  });

  it('sends a blank name to the server and shows its refusal, rather than judging it here', async () => {
    const update = vi.spyOn(home(), 'updatePayee');
    open();
    await loaded();
    await pick('Evergas');
    rename('   ');
    expect(await problem()).toBe('name cannot be empty.');
    expect(update).toHaveBeenCalledTimes(1);
  });

  it('offers Most used and Last used for the category, starting on the payee’s choice, and saves a change with its toast', async () => {
    const update = vi.spyOn(home(), 'updatePayee');
    const p = await payee('Evergas');
    open();
    await loaded();
    await pick('Evergas');
    const select = panel().getByLabelText('Category') as HTMLSelectElement;
    expect([...select.options].map((o) => [o.value, o.textContent])).toEqual([['mostUsed', 'Most used'], ['lastUsed', 'Last used']]);
    expect(select.value).toBe('mostUsed');
    fireEvent.change(select, { target: { value: 'lastUsed' } });
    await waitFor(() => expect(update).toHaveBeenCalledWith(p.id, { categoryChoice: 'lastUsed' }));
    await waitFor(() => expect((panel().getByLabelText('Category') as HTMLSelectElement).value).toBe('lastUsed'));
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toBe('Evergas now takes its last used category'));
    expect(panel().queryByText(/suggest/i)).toBeNull();
  });

  it('shows a refused choice in the server’s words', async () => {
    vi.spyOn(home(), 'updatePayee').mockRejectedValue(new ApiError(400, 'categoryChoice cannot be empty: mostUsed or lastUsed.'));
    open();
    await loaded();
    await pick('Evergas');
    fireEvent.change(panel().getByLabelText('Category'), { target: { value: 'lastUsed' } });
    expect(await problem()).toBe('categoryChoice cannot be empty: mostUsed or lastUsed.');
  });

  it('offers an ordinary transaction and a payment to each open card and loan, and saves a change with its toast', async () => {
    const closed = await home().createAccount({ name: 'Old card', group: 'credit', openingCents: 0, asAt: '2026-12-01' });
    await home().closeAccount(closed.id);
    const update = vi.spyOn(home(), 'updatePayee');
    const unused = (await home().listAllPayees()).find((p) => p.unused);
    if (!unused) throw new Error('no unused fixture payee');
    open();
    await loaded();
    await pick(unused.name);
    const select = () => panel().getByLabelText('From the bank') as HTMLSelectElement;
    await waitFor(() => expect(select().disabled).toBe(false));
    const pays = (await home().listAccounts()).filter((a) => !a.isClosed && (a.group === 'credit' || a.group === 'loan'));
    expect([...select().options].map((o) => [o.value, o.textContent])).toEqual([['', 'An ordinary transaction'], ...pays.map((a) => [a.id, `Payment: ${a.name}`])]);
    expect(select().value).toBe('');
    expect(panel().getByText('Money out of a cash account that arrives for this payee comes in as this payment.')).toBeTruthy();

    fireEvent.change(select(), { target: { value: 'card' } });

    await waitFor(() => expect(update).toHaveBeenCalledWith(unused.id, { paymentAccountId: 'card' }));
    const card = pays.find((a) => a.id === 'card')?.name ?? '';
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toBe(`${unused.name} will come in as Payment: ${card}`));
    // With no transactions it is used all the same, and says for what.
    await waitFor(() => expect(panel().getByText(`Used for payments to ${card}`)).toBeTruthy());
    expect(within(rowOf(unused.name)).getByText(`Used for payments to ${card}`)).toBeTruthy();
    expect(panel().getByText(`Used for payments to ${card}, so it cannot be deleted. Merge it into another payee instead.`)).toBeTruthy();
    expect(select().value).toBe('card');

    fireEvent.change(select(), { target: { value: '' } });

    await waitFor(() => expect(update).toHaveBeenLastCalledWith(unused.id, { paymentAccountId: null }));
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toBe(`${unused.name} will come in as an ordinary transaction`));
  });

  it('keeps showing the payment it is set to once that card has closed', async () => {
    const p = await payee('Evergas');
    const card = await home().createAccount({ name: 'Old card', group: 'credit', openingCents: 0, asAt: '2026-12-01' });
    await home().updatePayee(p.id, { paymentAccountId: card.id });
    await home().closeAccount(card.id);
    open();
    await loaded();
    await pick('Evergas');
    await waitFor(() => expect((panel().getByLabelText('From the bank') as HTMLSelectElement).selectedOptions[0]?.textContent).toBe('Payment: Old card'));
  });

  it('shows a refused payment in the server’s words', async () => {
    vi.spyOn(home(), 'updatePayee').mockRejectedValue(new ApiError(400, 'Choose an open card or loan.'));
    open();
    await loaded();
    await pick('Evergas');
    await waitFor(() => expect((panel().getByLabelText('From the bank') as HTMLSelectElement).disabled).toBe(false));
    fireEvent.change(panel().getByLabelText('From the bank'), { target: { value: 'card' } });
    expect(await problem()).toBe('Choose an open card or loan.');
  });

  it('merges only after a confirmation naming both payees and the transactions that move, and says it cannot be undone', async () => {
    const merge = vi.spyOn(home(), 'mergePayee');
    const from = await payee('Corner Fruit Shop');
    const into = await payee('Harvest Lane Grocer');
    open();
    await loaded();
    await pick('Corner Fruit Shop');
    const picker = panel().getByLabelText('Merge into') as HTMLSelectElement;
    expect([...picker.options].map((o) => o.textContent)).not.toContain('Corner Fruit Shop');
    fireEvent.change(picker, { target: { value: into.id } });
    fireEvent.click(panel().getByRole('button', { name: 'Merge' }));
    const confirm = within(panel().getByRole('group', { name: 'Confirm merge' }));
    expect(confirm.getByText('Merge Corner Fruit Shop into Harvest Lane Grocer?')).toBeTruthy();
    expect(confirm.getByText(new RegExp(`^${from.transactionCount} transactions? will move from Corner Fruit Shop to Harvest Lane Grocer`))).toBeTruthy();
    expect(confirm.getByText(/This cannot be undone\./)).toBeTruthy();
    expect(merge).not.toHaveBeenCalled();

    // Both clicks land before React re-renders: only the guard stops the second.
    const yes = confirm.getByRole('button', { name: 'Yes, merge' }) as HTMLButtonElement;
    act(() => { yes.click(); yes.click(); });
    await panel().findByRole('heading', { name: 'Harvest Lane Grocer' });
    expect(merge).toHaveBeenCalledTimes(1);
    expect(merge).toHaveBeenCalledWith(from.id, into.id);
    await waitFor(() => expect(table().queryByRole('button', { name: 'Corner Fruit Shop' })).toBeNull());
    expect(panel().getByText(`Used by ${from.transactionCount + into.transactionCount} transactions`)).toBeTruthy();
    expect(panel().getByText('Corner Fruit Shop')).toBeTruthy();
  });

  it('after Cancel, a new choice gets its own confirmation and Confirm sends the payee that one names', async () => {
    const merge = vi.spyOn(home(), 'mergePayee');
    const into = await payee('Harvest Lane Grocer');
    const evergas = await payee('Evergas');
    open();
    await loaded();
    await pick('Corner Fruit Shop');
    fireEvent.change(panel().getByLabelText('Merge into'), { target: { value: into.id } });
    fireEvent.click(panel().getByRole('button', { name: 'Merge' }));
    expect(panel().getByRole('group', { name: 'Confirm merge' })).toBeTruthy();
    fireEvent.click(panel().getByRole('button', { name: 'Cancel' }));
    fireEvent.change(panel().getByLabelText('Merge into'), { target: { value: evergas.id } });
    fireEvent.click(panel().getByRole('button', { name: 'Merge' }));
    expect(panel().getByText('Merge Corner Fruit Shop into Evergas?')).toBeTruthy();
    fireEvent.click(panel().getByRole('button', { name: 'Yes, merge' }));
    await panel().findByRole('heading', { name: 'Evergas' });
    expect(merge).toHaveBeenCalledWith(expect.any(String), evergas.id);
  });

  it('shows a clash in the server’s words and keeps the payee shown', async () => {
    vi.spyOn(home(), 'mergePayee').mockRejectedValue(new ApiError(409, 'This change clashed with another change saved at the same time. Nothing was saved; try again.', null, 'try-again'));
    const into = await payee('Harvest Lane Grocer');
    open();
    await loaded();
    await pick('Corner Fruit Shop');
    fireEvent.change(panel().getByLabelText('Merge into'), { target: { value: into.id } });
    fireEvent.click(panel().getByRole('button', { name: 'Merge' }));
    fireEvent.click(panel().getByRole('button', { name: 'Yes, merge' }));
    expect(await problem()).toBe('This change clashed with another change saved at the same time. Nothing was saved; try again.');
    expect(panel().getByRole('heading', { name: 'Corner Fruit Shop' })).toBeTruthy();
  });

  it('warns before removing an other name, and sends nothing until confirmed', async () => {
    const remove = vi.spyOn(home(), 'removePayeeName');
    const p = await payee('Harvest Lane Grocer');
    const name = p.otherNames.find((n) => n.name === 'HARVEST LANE GROCER 0417');
    open();
    await loaded();
    await pick('Harvest Lane Grocer');
    fireEvent.click(panel().getByRole('button', { name: 'Remove HARVEST LANE GROCER 0417' }));
    const warning = within(panel().getByRole('group', { name: 'Confirm removing a name' }));
    expect(warning.getByText(/A transaction that arrives with this name will make a new payee again\./)).toBeTruthy();
    expect(warning.getByText(/imported rows that came in under HARVEST LANE GROCER 0417 and have not been changed here will move to whatever HARVEST LANE GROCER 0417 means then/)).toBeTruthy();
    expect(remove).not.toHaveBeenCalled();
    fireEvent.click(warning.getByRole('button', { name: 'Yes, remove' }));
    await waitFor(() => expect(panel().queryByRole('button', { name: 'Remove HARVEST LANE GROCER 0417' })).toBeNull());
    expect(remove).toHaveBeenCalledWith(p.id, name?.id);
  });

  it('shows removing the payee’s own name refused in the server’s words', async () => {
    vi.spyOn(home(), 'removePayeeName').mockRejectedValue(new ApiError(409, "Harvest Lane Grocer is the payee's own name, so it cannot be removed. Rename the payee first."));
    open();
    await loaded();
    await pick('Harvest Lane Grocer');
    fireEvent.click(panel().getByRole('button', { name: 'Remove HARVEST LANE GROCER 0417' }));
    fireEvent.click(panel().getByRole('button', { name: 'Yes, remove' }));
    expect(await problem()).toBe("Harvest Lane Grocer is the payee's own name, so it cannot be removed. Rename the payee first.");
  });

  it('offers Delete only for a payee no transaction uses, and deletes it after a confirmation', async () => {
    const del = vi.spyOn(home(), 'deletePayee');
    const unused = await payee('Driftwood Picture Framers');
    expect(unused.transactionCount).toBe(0);
    open();
    await loaded();
    await pick('Harvest Lane Grocer');
    expect(panel().queryByRole('button', { name: 'Delete payee' })).toBeNull();
    await pick('Driftwood Picture Framers');
    fireEvent.click(panel().getByRole('button', { name: 'Delete payee' }));
    expect(del).not.toHaveBeenCalled();
    fireEvent.click(within(panel().getByRole('group', { name: 'Confirm delete' })).getByRole('button', { name: 'Yes, delete' }));
    await waitFor(() => expect(table().queryByRole('button', { name: 'Driftwood Picture Framers' })).toBeNull());
    expect(del).toHaveBeenCalledWith(unused.id);
    expect(panel().getByText(/^Choose a payee/)).toBeTruthy();
  });

  it('shows a delete refused because the payee is in use in the server’s words', async () => {
    vi.spyOn(home(), 'deletePayee').mockRejectedValue(new ApiError(409, 'Driftwood Picture Framers is used by transactions, so it cannot be deleted. Merge it into another payee instead.'));
    open();
    await loaded();
    await pick('Driftwood Picture Framers');
    fireEvent.click(panel().getByRole('button', { name: 'Delete payee' }));
    fireEvent.click(panel().getByRole('button', { name: 'Yes, delete' }));
    expect(await problem()).toBe('Driftwood Picture Framers is used by transactions, so it cannot be deleted. Merge it into another payee instead.');
  });

  it('refreshes the payee list, the register’s payee suggestions and every row showing payee names, inside this budget only', async () => {
    const qc = open();
    await loaded();
    await pick('Evergas');
    const refresh = vi.spyOn(qc, 'invalidateQueries');
    rename('Evergas Bottled Gas');
    await panel().findByRole('heading', { name: 'Evergas Bottled Gas' });
    await waitFor(() => expect(refresh).toHaveBeenCalled());
    const refreshed = refresh.mock.calls.map((c) => c[0]?.queryKey);
    for (const key of refreshed) expect(key?.slice(0, 2)).toEqual(['b', FIXTURE_BUDGET_ID]);
    expect(refreshed).toEqual(expect.arrayContaining([
      ['b', FIXTURE_BUDGET_ID, 'payee-list'], ['b', FIXTURE_BUDGET_ID, 'payees'], ['b', FIXTURE_BUDGET_ID, 'register'],
      ['b', FIXTURE_BUDGET_ID, 'category-transactions'], ['b', FIXTURE_BUDGET_ID, 'budget'],
    ]));
  });

  it('reads the list again after a refused request, still showing the server’s words', async () => {
    vi.spyOn(home(), 'updatePayee').mockRejectedValue(new ApiError(409, 'This change clashed with another change saved at the same time. Nothing was saved; try again.', null, 'try-again'));
    const qc = open();
    await loaded();
    await pick('Evergas');
    const refresh = vi.spyOn(qc, 'invalidateQueries');
    rename('Evergas Bottled Gas');
    expect(await problem()).toBe('This change clashed with another change saved at the same time. Nothing was saved; try again.');
    expect(refresh).toHaveBeenCalledWith({ queryKey: ['b', FIXTURE_BUDGET_ID, 'payee-list'] });
  });

  it('closes the panel when a refused request shows the payee is gone, and keeps the refusal on screen', async () => {
    const p = await payee('Driftwood Picture Framers');
    open();
    await loaded();
    await pick('Driftwood Picture Framers');
    // Someone else deletes it meanwhile.
    await home().deletePayee(p.id);
    rename('Driftwood Framing');
    await waitFor(() => expect(panel().queryByRole('heading', { name: 'Driftwood Picture Framers' })).toBeNull());
    expect(table().queryByRole('button', { name: 'Driftwood Picture Framers' })).toBeNull();
    expect((await panel().findByRole('alert')).textContent).toBe(`There is no payee with id ${p.id}.`);
  });

  it('keeps what is being typed in the name when a refetch brings a new name, and follows the new name when nothing was typed', async () => {
    const p = await payee('Evergas');
    const qc = open();
    await loaded();
    await pick('Evergas');
    const field = () => panel().getByLabelText('Name') as HTMLInputElement;
    // Untouched: the field follows a rename made elsewhere.
    await home().updatePayee(p.id, { name: 'Evergas Bottled' });
    await act(async () => { await qc.invalidateQueries({ queryKey: ['b', FIXTURE_BUDGET_ID, 'payee-list'] }); });
    await panel().findByRole('heading', { name: 'Evergas Bottled' });
    expect(field().value).toBe('Evergas Bottled');
    // Being typed in: the field keeps what is typed.
    fireEvent.change(field(), { target: { value: 'Evergas Gas Co' } });
    await home().updatePayee(p.id, { name: 'Evergas Again' });
    await act(async () => { await qc.invalidateQueries({ queryKey: ['b', FIXTURE_BUDGET_ID, 'payee-list'] }); });
    await panel().findByRole('heading', { name: 'Evergas Again' });
    expect(field().value).toBe('Evergas Gas Co');
  });

  it('can be used by a member', async () => {
    server.api = fixtures('member');
    const update = vi.spyOn(home(), 'updatePayee');
    open();
    await loaded();
    await pick('Evergas');
    rename('Evergas Bottled Gas');
    await panel().findByRole('heading', { name: 'Evergas Bottled Gas' });
    expect(update).toHaveBeenCalledTimes(1);
  });

  it('saves a new name on leaving the box, as Enter does, and Escape puts the shown name back without closing the window', async () => {
    const update = vi.spyOn(home(), 'updatePayee');
    const p = await payee('Evergas');
    open();
    await loaded();
    await pick('Evergas');
    const field = () => panel().getByLabelText('Name') as HTMLInputElement;
    fireEvent.change(field(), { target: { value: 'Evergas Rural' } });
    fireEvent.keyDown(field(), { key: 'Escape' });
    expect(field().value).toBe('Evergas');
    expect(screen.getByRole('dialog', { name: 'Payees' })).toBeTruthy();
    expect(update).not.toHaveBeenCalled();
    fireEvent.change(field(), { target: { value: 'Evergas Rural' } });
    fireEvent.blur(field());
    await panel().findByRole('heading', { name: 'Evergas Rural' });
    expect(update).toHaveBeenCalledWith(p.id, { name: 'Evergas Rural' });
    // Nothing typed: leaving the box sends nothing.
    fireEvent.blur(field());
    expect(update).toHaveBeenCalledTimes(1);
  });

  it('a held Enter in the name box saves once', async () => {
    const update = vi.spyOn(home(), 'updatePayee');
    open();
    await loaded();
    await pick('Evergas');
    fireEvent.change(panel().getByLabelText('Name'), { target: { value: 'Evergas Bottled' } });
    fireEvent.keyDown(panel().getByLabelText('Name'), { key: 'Enter', repeat: true });
    // A repeat on its own sends nothing.
    expect(update).not.toHaveBeenCalled();
    fireEvent.keyDown(panel().getByLabelText('Name'), { key: 'Enter' });
    fireEvent.keyDown(panel().getByLabelText('Name'), { key: 'Enter', repeat: true });
    await panel().findByRole('heading', { name: 'Evergas Bottled' });
    expect(update).toHaveBeenCalledTimes(1);
  });

  it('Escape in a changed name box puts the name back; the next Escape closes the window, sending nothing', async () => {
    const update = vi.spyOn(home(), 'updatePayee');
    open();
    await loaded();
    await pick('Evergas');
    const field = panel().getByLabelText('Name') as HTMLInputElement;
    field.focus();
    fireEvent.change(field, { target: { value: 'Evergas Rural' } });
    fireEvent.keyDown(field, { key: 'Escape' });
    expect(field.value).toBe('Evergas');
    fireEvent.keyDown(field, { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Payees' })).toBeNull());
    expect(update).not.toHaveBeenCalled();
  });

  /** Holds the fixture's answer to a rename until `release`; `refuse` makes the held answer a refusal. */
  function holdRename(refuse?: string) {
    const h = home();
    const original = h.updatePayee.bind(h);
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    const update = vi.spyOn(h, 'updatePayee').mockImplementation(async (id, body) => {
      if (body.name === undefined) return original(id, body);
      await held;
      if (refuse) throw new ApiError(409, refuse);
      return original(id, body);
    });
    return { update, release: () => release() };
  }
  /** Types a name and leaves the box, as a mousedown elsewhere does. */
  function typeAndLeave(to: string) {
    const field = panel().getByLabelText('Name');
    fireEvent.change(field, { target: { value: to } });
    fireEvent.blur(field);
  }

  it('a name box left while its rename is being answered sends what it then holds once the answer comes', async () => {
    const { update, release } = holdRename();
    const p = await payee('Evergas');
    open();
    await loaded();
    await pick('Evergas');
    rename('Evergas Rural');
    await waitFor(() => expect(update).toHaveBeenCalledTimes(1));
    typeAndLeave('Evergas Rural Gas');
    expect(update).toHaveBeenCalledTimes(1);
    await act(async () => { release(); });
    await panel().findByRole('heading', { name: 'Evergas Rural Gas' });
    expect(update.mock.calls).toEqual([[p.id, { name: 'Evergas Rural' }], [p.id, { name: 'Evergas Rural Gas' }]]);
  });

  it('says a press is waiting behind the rename on its way, until the rename is answered', async () => {
    const { update, release } = holdRename();
    try {
      open();
      await loaded();
      await pick('Evergas');
      typeAndLeave('Evergas Rural');
      expect(panel().queryByText('Waiting for the new name to be saved first.')).toBeNull();
      fireEvent.change(panel().getByLabelText('Category'), { target: { value: 'lastUsed' } });
      expect(panel().getByText('Waiting for the new name to be saved first.')).toBeTruthy();
      await act(async () => { release(); });
      await waitFor(() => expect(update).toHaveBeenCalledTimes(2));
      expect(panel().queryByText('Waiting for the new name to be saved first.')).toBeNull();
    } finally { release(); }
  });

  it('a category choice made while a left name box is saving is sent after it, not dropped', async () => {
    const { update, release } = holdRename();
    const p = await payee('Evergas');
    open();
    await loaded();
    await pick('Evergas');
    typeAndLeave('Evergas Rural');
    const select = panel().getByLabelText('Category') as HTMLSelectElement;
    expect(select.disabled).toBe(false);
    fireEvent.change(select, { target: { value: 'lastUsed' } });
    release();
    await waitFor(() => expect(update).toHaveBeenCalledWith(p.id, { categoryChoice: 'lastUsed' }));
    expect(update.mock.calls.map((c) => Object.keys(c[1]))).toEqual([['name'], ['categoryChoice']]);
  });

  it('Yes, merge pressed while a left name box is saving is not disabled, and the merge follows the rename', async () => {
    const { release } = holdRename();
    const merge = vi.spyOn(home(), 'mergePayee');
    const into = await payee('Harvest Lane Grocer');
    open();
    await loaded();
    await pick('Corner Fruit Shop');
    fireEvent.change(panel().getByLabelText('Merge into'), { target: { value: into.id } });
    fireEvent.click(panel().getByRole('button', { name: 'Merge' }));
    typeAndLeave('Corner Fruit');
    const yes = panel().getByRole('button', { name: 'Yes, merge' }) as HTMLButtonElement;
    expect(yes.disabled).toBe(false);
    fireEvent.click(yes);
    expect(merge).not.toHaveBeenCalled();
    release();
    await waitFor(() => expect(merge).toHaveBeenCalledTimes(1));
    await panel().findByRole('heading', { name: 'Harvest Lane Grocer' });
  });

  it('when the left name box’s rename is refused, the action that waited on it is not sent and the refusal shows', async () => {
    const { update, release } = holdRename('Another payee already answers to HARVEST LANE GROCER 0417. Merge this payee into it instead.');
    open();
    await loaded();
    await pick('Evergas');
    typeAndLeave('HARVEST LANE GROCER 0417');
    fireEvent.change(panel().getByLabelText('Category'), { target: { value: 'lastUsed' } });
    release();
    expect(await problem()).toBe('Another payee already answers to HARVEST LANE GROCER 0417. Merge this payee into it instead.');
    await new Promise((r) => setTimeout(r, 100));
    expect(update).toHaveBeenCalledTimes(1);
  });

  it('a refused rename of a payee left for another marks that payee in the list, leaving the one now chosen alone', async () => {
    const { release } = holdRename('Another payee already answers to HARVEST LANE GROCER 0417. Merge this payee into it instead.');
    open();
    await loaded();
    await pick('Evergas');
    typeAndLeave('HARVEST LANE GROCER 0417');
    fireEvent.click(table().getByRole('button', { name: 'Corner Fruit Shop' }));
    await panel().findByRole('heading', { name: 'Corner Fruit Shop' });
    // The person is typing in the payee now chosen.
    const field = panel().getByLabelText('Name') as HTMLInputElement;
    field.focus();
    fireEvent.change(field, { target: { value: 'Corner Fruit' } });
    release();
    await waitFor(() => expect(rowOf('Evergas').textContent).toContain('Another payee already answers to HARVEST LANE GROCER 0417.'));
    expect(panel().getByRole('heading', { name: 'Corner Fruit Shop' })).toBeTruthy();
    expect(document.activeElement).toBe(field);
    expect(field.value).toBe('Corner Fruit');
    expect(rowOf('Corner Fruit Shop').getAttribute('aria-current')).toBe('true');
    // Choosing it again shows the refusal and what was typed.
    fireEvent.click(rowOf('Evergas'));
    await panel().findByRole('heading', { name: 'Evergas' });
    expect(await problem()).toBe('Another payee already answers to HARVEST LANE GROCER 0417. Merge this payee into it instead.');
    expect((panel().getByLabelText('Name') as HTMLInputElement).value).toBe('HARVEST LANE GROCER 0417');
  });

  it('a press queued behind a rename is dropped when another payee is chosen before the rename lands', async () => {
    const { release } = holdRename();
    const del = vi.spyOn(home(), 'deletePayee');
    open();
    await loaded();
    await pick('Driftwood Picture Framers');
    fireEvent.click(panel().getByRole('button', { name: 'Delete payee' }));
    typeAndLeave('Driftwood Framing');
    fireEvent.click(panel().getByRole('button', { name: 'Yes, delete' }));
    fireEvent.click(table().getByRole('button', { name: 'Corner Fruit Shop' }));
    await panel().findByRole('heading', { name: 'Corner Fruit Shop' });
    const field = panel().getByLabelText('Name') as HTMLInputElement;
    fireEvent.change(field, { target: { value: 'Corner Fruit' } });
    release();
    await waitFor(() => expect(rowOf('Driftwood Framing')).toBeTruthy());
    await new Promise((r) => setTimeout(r, 150));
    expect(del).not.toHaveBeenCalled();
    expect(panel().getByRole('heading', { name: 'Corner Fruit Shop' })).toBeTruthy();
    expect(field.value).toBe('Corner Fruit');
  });

  it('a delete answered after another payee was chosen leaves that choice alone', async () => {
    const h = home();
    const original = h.deletePayee.bind(h);
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    vi.spyOn(h, 'deletePayee').mockImplementation(async (id) => { await held; return original(id); });
    open();
    await loaded();
    await pick('Driftwood Picture Framers');
    fireEvent.click(panel().getByRole('button', { name: 'Delete payee' }));
    fireEvent.click(panel().getByRole('button', { name: 'Yes, delete' }));
    await pick('Corner Fruit Shop');
    release();
    await waitFor(() => expect(table().queryByRole('button', { name: 'Driftwood Picture Framers' })).toBeNull());
    await new Promise((r) => setTimeout(r, 100));
    expect(panel().getByRole('heading', { name: 'Corner Fruit Shop' })).toBeTruthy();
  });

  it('a press queued behind a rename is dropped when the window closes before the rename lands', async () => {
    const { release } = holdRename();
    const del = vi.spyOn(home(), 'deletePayee');
    open();
    await loaded();
    await pick('Driftwood Picture Framers');
    fireEvent.click(panel().getByRole('button', { name: 'Delete payee' }));
    typeAndLeave('Driftwood Framing');
    fireEvent.click(panel().getByRole('button', { name: 'Yes, delete' }));
    fireEvent.keyDown(screen.getByRole('dialog', { name: 'Payees' }), { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Payees' })).toBeNull());
    release();
    await new Promise((r) => setTimeout(r, 200));
    expect(del).not.toHaveBeenCalled();
  });

  it('a window closed by Escape does not save a changed name box that had the focus', async () => {
    const update = vi.spyOn(home(), 'updatePayee');
    open();
    await loaded();
    await pick('Evergas');
    const field = panel().getByLabelText('Name');
    field.focus();
    fireEvent.change(field, { target: { value: 'Evergas Rural' } });
    fireEvent.keyDown(screen.getByRole('dialog', { name: 'Payees' }), { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Payees' })).toBeNull());
    await new Promise((r) => setTimeout(r, 100));
    expect(update).not.toHaveBeenCalled();
  });

  it('the toast for a press queued behind a rename names the payee by its new name', async () => {
    const { release } = holdRename();
    open();
    await loaded();
    await pick('Evergas');
    typeAndLeave('Evergas Rural');
    fireEvent.change(panel().getByLabelText('Category'), { target: { value: 'lastUsed' } });
    release();
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toBe('Evergas Rural now takes its last used category'));
  });

  it('puts the focus somewhere in the window after a delete or a merge removes the button that had it', async () => {
    const into = await payee('Harvest Lane Grocer');
    open();
    await loaded();
    await pick('Driftwood Picture Framers');
    fireEvent.click(panel().getByRole('button', { name: 'Delete payee' }));
    const yes = panel().getByRole('button', { name: 'Yes, delete' });
    yes.focus();
    fireEvent.click(yes);
    await waitFor(() => expect(document.activeElement?.id).toBe('py-filter'));
    await pick('Corner Fruit Shop');
    fireEvent.change(panel().getByLabelText('Merge into'), { target: { value: into.id } });
    fireEvent.click(panel().getByRole('button', { name: 'Merge' }));
    const merge = panel().getByRole('button', { name: 'Yes, merge' });
    merge.focus();
    fireEvent.click(merge);
    await panel().findByRole('heading', { name: 'Harvest Lane Grocer' });
    await waitFor(() => expect(document.activeElement?.id).toBe('py-title'));
  });

  // ---------------------------------------------------------------- Delete unused

  const side = () => within(screen.getByRole('dialog', { name: 'Payees' }).querySelector('.pyside') as HTMLElement);
  const unusedButton = () => side().getByRole('button', { name: /^Delete unused/ }) as HTMLButtonElement;
  const question = () => within(side().getByRole('group', { name: 'Confirm deleting unused payees' }));
  /** Adds an invented payee that no row names: a row is entered for it, then deleted. */
  async function addUnused(name: string) {
    const account = (await home().listAccounts()).find((a) => a.group === 'cash' && !a.isClosed);
    if (!account) throw new Error('no open cash account in the fixtures');
    const row = await home().createTransaction({ accountId: account.id, date: '2026-11-05', amountCents: 1000, payeeName: name, isIncome: true });
    await home().deleteTransaction(row.id);
  }

  it('Delete unused counts the payees the server marks unused, asks once, and deletes them with the list refreshed', async () => {
    await addUnused('Idle Ibis Imports');
    const unused = (await home().listAllPayees()).filter((p) => p.unused);
    expect(unused.length).toBe(2);
    const sent = vi.spyOn(home(), 'deleteUnusedPayees');
    const qc = open();
    await loaded();
    const refresh = vi.spyOn(qc, 'invalidateQueries');
    expect(unusedButton().textContent).toBe('Delete unused (2)');
    fireEvent.click(unusedButton());
    expect(question().getByText('Delete 2 payees that no transaction or rule uses?')).toBeTruthy();
    expect(sent).not.toHaveBeenCalled();
    const yes = question().getByRole('button', { name: 'Delete' }) as HTMLButtonElement;
    act(() => { yes.click(); yes.click(); });
    await waitFor(() => expect(table().queryByRole('button', { name: 'Idle Ibis Imports' })).toBeNull());
    expect(table().queryByRole('button', { name: 'Driftwood Picture Framers' })).toBeNull();
    expect(sent).toHaveBeenCalledTimes(1);
    // The count the question named goes with the request, so a different number unused on the server is refused.
    expect(sent).toHaveBeenCalledWith(2);
    const refreshed = refresh.mock.calls.map((c) => c[0]?.queryKey);
    expect(refreshed).toEqual(expect.arrayContaining([['b', FIXTURE_BUDGET_ID, 'payee-list'], ['b', FIXTURE_BUDGET_ID, 'payees']]));
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toBe('Deleted 2 payees'));
    // Nothing is left to delete: the button says so and is disabled, and the focus has moved on to the search box.
    await waitFor(() => expect(unusedButton().disabled).toBe(true));
    expect(unusedButton().textContent).toBe('Delete unused (0)');
    expect(side().getByText('Every payee is used by a transaction, a rule or a payment.')).toBeTruthy();
    expect(document.activeElement?.id).toBe('py-filter');
  });

  it('after Delete unused, the list on screen drops the deleted payees at once, before any refresh lands', async () => {
    await addUnused('Jolly Jabiru Joinery');
    const before = (await home().listAllPayees()).filter((p) => p.unused).length;
    open();
    await loaded();
    expect(unusedButton().textContent).toBe(`Delete unused (${before})`);
    // Every read from here is held unanswered, so only the answer to the delete can change the list.
    vi.spyOn(home(), 'listAllPayees').mockImplementation(() => new Promise(() => undefined));
    fireEvent.click(unusedButton());
    fireEvent.click(question().getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(unusedButton().textContent).toBe('Delete unused (0)'));
    expect(unusedButton().disabled).toBe(true);
    expect(table().queryByRole('button', { name: 'Jolly Jabiru Joinery' })).toBeNull();
  });

  it('Delete unused asks in the singular for one payee, and Cancel sends nothing', async () => {
    const sent = vi.spyOn(home(), 'deleteUnusedPayees');
    open();
    await loaded();
    fireEvent.click(unusedButton());
    expect(question().getByText('Delete 1 payee that no transaction or rule uses?')).toBeTruthy();
    // Set-up payees go too (owner, 3 December 2026): the question says what goes with them.
    expect(question().getByText('Delete 1 payee that no transaction or rule uses?').closest('p')?.textContent).toBe(
      'Delete 1 payee that no transaction or rule uses? They are removed, and their other names go with them. This cannot be undone.');
    fireEvent.click(question().getByRole('button', { name: 'Cancel' }));
    expect(side().queryByRole('group', { name: 'Confirm deleting unused payees' })).toBeNull();
    expect(document.activeElement).toBe(unusedButton());
    expect(sent).not.toHaveBeenCalled();
  });

  it('Escape closes the Delete unused question first and keeps the window; the next Escape closes the window', async () => {
    const sent = vi.spyOn(home(), 'deleteUnusedPayees');
    open();
    await loaded();
    fireEvent.click(unusedButton());
    const yes = question().getByRole('button', { name: 'Delete' });
    expect(document.activeElement).toBe(yes);
    expect(fireEvent.keyDown(yes, { key: 'Escape' })).toBe(false);
    expect(side().queryByRole('group', { name: 'Confirm deleting unused payees' })).toBeNull();
    expect(screen.getByRole('dialog', { name: 'Payees' })).toBeTruthy();
    expect(document.activeElement).toBe(unusedButton());
    fireEvent.keyDown(unusedButton(), { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Payees' })).toBeNull());
    expect(sent).not.toHaveBeenCalled();
  });

  it('a held Enter or the second click of a double-click on the question’s Delete sends nothing', async () => {
    const sent = vi.spyOn(home(), 'deleteUnusedPayees');
    open();
    await loaded();
    fireEvent.click(unusedButton());
    const yes = question().getByRole('button', { name: 'Delete' });
    expect(fireEvent.keyDown(yes, { key: 'Enter', repeat: true })).toBe(false);
    fireEvent.click(yes, { detail: 2 });
    await new Promise((r) => setTimeout(r, 50));
    expect(sent).not.toHaveBeenCalled();
    expect(question().getByText('Delete 1 payee that no transaction or rule uses?')).toBeTruthy();
  });

  it('shows Delete unused refused in the server’s words and reads the list again', async () => {
    vi.spyOn(home(), 'deleteUnusedPayees').mockRejectedValue(new ApiError(409, 'This change clashed with another change saved at the same time. Nothing was saved; try again.'));
    const qc = open();
    await loaded();
    const refresh = vi.spyOn(qc, 'invalidateQueries');
    fireEvent.click(unusedButton());
    fireEvent.click(question().getByRole('button', { name: 'Delete' }));
    expect((await side().findByRole('alert')).textContent).toBe('This change clashed with another change saved at the same time. Nothing was saved; try again.');
    expect(refresh).toHaveBeenCalledWith({ queryKey: ['b', FIXTURE_BUDGET_ID, 'payee-list'] });
    expect(table().getByRole('button', { name: 'Driftwood Picture Framers' })).toBeTruthy();
  });

  it('a Delete unused whose count the server no longer has is refused in its words, deletes nothing and reads the list again', async () => {
    open();
    await loaded();
    // Another device made one more payee unused after the list was read.
    await addUnused('Late Lorikeet Laundry');
    fireEvent.click(unusedButton());
    fireEvent.click(question().getByRole('button', { name: 'Delete' }));
    expect((await side().findByRole('alert')).textContent).toBe(
      'The unused payees changed since the list was read: 2 are unused now, not 1. Nothing was deleted; check the list and try again.');
    // The list read again, the question asks about the number unused now.
    await waitFor(() => expect(question().getByText('Delete 2 payees that no transaction or rule uses?')).toBeTruthy());
    expect((await home().listAllPayees()).filter((p) => p.unused).length).toBe(2);
  });

  it('shows nothing of one budget’s payees after switching to another', async () => {
    open();
    await loaded();
    await pick('Harvest Lane Grocer');
    filter('harvest');
    // A window belongs to its budget: switching closes it, and the other budget's starts afresh.
    fireEvent.click(screen.getByRole('button', { name: 'go to the other budget' }));
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Payees' })).toBeNull());
    await loaded('Trying things out', 'Kingfisher Craft Supplies');
    expect(screen.queryByText(/Harvest Lane Grocer/)).toBeNull();
    expect((section().getByLabelText('Search payees') as HTMLInputElement).value).toBe('');
    expect(panel().getByText(/^Choose a payee/)).toBeTruthy();
  });
});

// Payee rules (SPEC 4.12, "Payee rules", "Web"): each rule as "Equals …" or "Contains …" with Remove, and an add row; the server's
// words on a refusal. Mirrors mockups/assets/windows.js.
describe('Payee rules in the Payees window', () => {
  const rules = () => panel().queryByRole('list', { name: /^Rules of / });
  const ruleWords = () => [...(rules()?.querySelectorAll('li .mmain') ?? [])].map((n) => n.textContent);
  function addRule(kind: 'Equals' | 'Contains', text: string) {
    fireEvent.change(panel().getByLabelText('Kind of rule'), { target: { value: kind.toLowerCase() } });
    fireEvent.change(panel().getByLabelText('Rule text'), { target: { value: text } });
    fireEvent.click(panel().getByRole('button', { name: 'Add rule' }));
  }
  const toastText = () => document.getElementById('toast')?.textContent;

  it('shows a payee’s rules as Equals or Contains, adds one from the add row and removes one', async () => {
    const grocer = await payee('Harvest Lane Grocer');
    await home().addPayeeRule(grocer.id, 'equals', 'HARVEST LANE GROCER 0417 BAYSIDE');
    open();
    await loaded();
    await pick('Harvest Lane Grocer');
    expect(ruleWords()).toEqual(['Equals HARVEST LANE GROCER 0417 BAYSIDE']);

    addRule('Contains', '  harvest   lane ');
    await waitFor(() => expect(ruleWords()).toEqual(['Equals HARVEST LANE GROCER 0417 BAYSIDE', 'Contains harvest lane']));
    await waitFor(() => expect(toastText()).toBe('Rule added: Contains harvest lane'));
    expect((panel().getByLabelText('Rule text') as HTMLInputElement).value).toBe('');
    expect((await payee('Harvest Lane Grocer')).rules.map((r) => r.text)).toEqual(['HARVEST LANE GROCER 0417 BAYSIDE', 'harvest lane']);

    fireEvent.click(panel().getByRole('button', { name: 'Remove Equals HARVEST LANE GROCER 0417 BAYSIDE' }));
    await waitFor(() => expect(ruleWords()).toEqual(['Contains harvest lane']));
    await waitFor(() => expect(toastText()).toBe('Rule removed: Equals HARVEST LANE GROCER 0417 BAYSIDE'));
    // The button that had the focus went with the rule: the focus moves to the add row's text box.
    expect(document.activeElement).toBe(panel().getByLabelText('Rule text'));
  });

  it('says No rules for a payee without any', async () => {
    open();
    await loaded();
    await pick('Harvest Lane Grocer');
    expect(rules()).toBeNull();
    expect(panel().getByText('No rules.')).toBeTruthy();
  });

  it('shows the server’s words when a rule’s kind and text are taken, and keeps what was typed', async () => {
    const other = (await home().listAllPayees()).find((p) => p.name !== 'Harvest Lane Grocer');
    if (!other) throw new Error('no second fixture payee');
    await home().addPayeeRule(other.id, 'contains', 'HARVEST');
    open();
    await loaded();
    await pick('Harvest Lane Grocer');

    addRule('Contains', 'harvest');

    expect(await problem()).toBe('Another rule already uses this text.');
    expect((panel().getByLabelText('Rule text') as HTMLInputElement).value).toBe('harvest');
    expect(ruleWords()).toEqual([]);
  });

  it('a payee with only a rule reads as used, and cannot be deleted', async () => {
    open();
    await loaded();
    const unused = (await home().listAllPayees()).find((p) => p.unused);
    if (!unused) throw new Error('no unused fixture payee');
    await pick(unused.name);
    addRule('Equals', 'SOME BANK NAME');
    await waitFor(() => expect(panel().getByText('Used by its rules')).toBeTruthy());
    expect(panel().queryByRole('button', { name: 'Delete payee' })).toBeNull();
    expect(panel().getByText('Used by its rules, so it cannot be deleted. Merge it into another payee instead.')).toBeTruthy();
  });

  it('says how many waiting rows the rules moved without naming a payee, since they may have gone to any', async () => {
    const raw = 'INVENTED MART 5434 NOWHERE';
    server.api = createFixtureApi({
      signedIn: true, viewer: 'admin', onBudgetNotFound: reportBudgetGone,
      fedRows: ['2026-12-07', '2026-12-08'].map((date) => ({ budgetId: FIXTURE_BUDGET_ID, accountId: 'everyday', date, amountCents: -1234, payeeName: raw })),
    });
    open();
    await loaded();
    await pick('Harvest Lane Grocer');

    addRule('Contains', 'INVENTED MART');

    await waitFor(() => expect(toastText()).toBe('Rule added: Contains INVENTED MART. 2 waiting rows moved.'));
  });

  it('a held Enter in the rule box adds nothing, and a second press while an add is on its way sends nothing', async () => {
    open();
    await loaded();
    await pick('Harvest Lane Grocer');
    let release: () => void = () => {};
    const real = home().addPayeeRule.bind(home());
    const spy = vi.spyOn(home(), 'addPayeeRule').mockImplementation(async (...args) => {
      await new Promise<void>((r) => { release = r; });
      return real(...args);
    });
    fireEvent.change(panel().getByLabelText('Rule text'), { target: { value: 'HARVEST' } });

    expect(fireEvent.keyDown(panel().getByLabelText('Rule text'), { key: 'Enter', repeat: true })).toBe(false);

    fireEvent.click(panel().getByRole('button', { name: 'Add rule' }));
    fireEvent.click(panel().getByRole('button', { name: 'Add rule' }));
    try {
      await waitFor(() => expect(spy).toHaveBeenCalledTimes(1));
    } finally {
      release();
    }
    await waitFor(() => expect(ruleWords()).toEqual(['Equals HARVEST']));
    expect(spy).toHaveBeenCalledTimes(1);
  });

  it('a rule removed after the person moved to another payee does not take the focus there', async () => {
    const grocer = await payee('Harvest Lane Grocer');
    await home().addPayeeRule(grocer.id, 'equals', 'HARVEST LANE GROCER 0417 BAYSIDE');
    open();
    await loaded();
    await pick('Harvest Lane Grocer');
    let release: () => void = () => {};
    const real = home().deletePayeeRule.bind(home());
    vi.spyOn(home(), 'deletePayeeRule').mockImplementation(async (id) => {
      await new Promise<void>((r) => { release = r; });
      return real(id);
    });
    fireEvent.click(panel().getByRole('button', { name: 'Remove Equals HARVEST LANE GROCER 0417 BAYSIDE' }));
    await pick('Evergas');
    const search = section().getByLabelText('Search payees');
    search.focus();

    release();

    await waitFor(() => expect(toastText()).toBe('Rule removed: Equals HARVEST LANE GROCER 0417 BAYSIDE'));
    expect(document.activeElement).toBe(search);
  });

  it('a name removed after the person moved to another payee does not take the focus there', async () => {
    open();
    await loaded();
    await pick('Harvest Lane Grocer');
    let release: () => void = () => {};
    const real = home().removePayeeName.bind(home());
    vi.spyOn(home(), 'removePayeeName').mockImplementation(async (id, nameId) => {
      await new Promise<void>((r) => { release = r; });
      return real(id, nameId);
    });
    fireEvent.click(panel().getByRole('button', { name: 'Remove HARVEST LANE GROCER 0417' }));
    fireEvent.click(panel().getByRole('button', { name: 'Yes, remove' }));
    await pick('Evergas');
    const search = section().getByLabelText('Search payees');
    search.focus();

    release();

    await waitFor(() => expect(toastText()).toBe('HARVEST LANE GROCER 0417 removed'));
    expect(document.activeElement).toBe(search);
  });
});
