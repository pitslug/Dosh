import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../api/api';

// The Income window (owner, 2 December 2026; mockups/assets/windows.js): what was the Income section of Budget settings.
// Adding a pay keeps its Add pay button; a pay being edited saves each field as it is changed or left. The whole app runs
// against the invented server, fresh for each test.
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

function open(url: string) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[url]}><App /></MemoryRouter>
    </QueryClientProvider>,
  );
  return qc;
}
const fixtures = () => createFixtureApi({ signedIn: true, onBudgetNotFound: reportBudgetGone });
const trial = () => server.api.forBudget(FIXTURE_SECOND_BUDGET_ID);
const win = () => within(screen.getByRole('dialog', { name: 'Income' }));
const editor = (name: string) => within(win().getByRole('group', { name: `Edit ${name}` }));

async function income(budgetId = FIXTURE_SECOND_BUDGET_ID, first = 'Casual work') {
  const qc = open(`/b/${budgetId}/budget`);
  const name = budgetId === FIXTURE_BUDGET_ID ? 'Household' : 'Trying things out';
  fireEvent.click(await screen.findByRole('button', { name: `${name}: budget menu` }));
  fireEvent.click(screen.getByRole('button', { name: 'Income' }));
  await win().findByText(first);
  return qc;
}

beforeEach(() => { sessionStorage.clear(); server.api = fixtures(); });
afterEach(() => { cleanup(); localStorage.clear(); });

describe('the Income window', () => {
  it('describes Income as each pay and when it arrives, then what it feeds', async () => {
    await income();
    expect(win().getByText(/^Each pay and when it arrives\./).textContent)
      .toBe('Each pay and when it arrives. It feeds the weeks until pay, the coming-up strip, the Runway and the Plan totals.');
  });

  it('adds a pay with its Add pay button, in the budget on screen', async () => {
    const create = vi.spyOn(trial(), 'createScheduledItem');
    await income();
    fireEvent.click(win().getByRole('button', { name: 'Add a pay' }));
    expect(document.activeElement).toBe(win().getByLabelText('Who or what pays it'));
    fireEvent.change(win().getByLabelText('Who or what pays it'), { target: { value: 'Tutoring' } });
    fireEvent.change(win().getByLabelText('Amount each time'), { target: { value: '250' } });
    // Nothing is saved before Add pay: a new pay needs all its fields first.
    fireEvent.blur(win().getByLabelText('Amount each time'));
    expect(create).not.toHaveBeenCalled();
    fireEvent.click(win().getByRole('button', { name: 'Add pay' }));
    await waitFor(() => expect(create).toHaveBeenCalledWith(expect.objectContaining({ kind: 'pay', name: 'Tutoring', amountCents: 25000 })));
    expect(await win().findByText('Tutoring')).toBeTruthy();
  });

  it('offers every repeat choice for a pay, every N weeks included, with no line sending it to an amount each week', async () => {
    await income();
    fireEvent.click(win().getByRole('button', { name: 'Add a pay' }));
    const often = win().getByLabelText<HTMLSelectElement>('How often');
    expect(Array.from(often.options).map((o) => o.value)).toEqual(['weeks', 'monthDay', 'lastDay', 'nthWeekday', 'twice']);
    expect(win().queryByText('For something every week or fortnight, use an amount each week or fortnight.')).toBeNull();
  });

  it('asks for no account on a pay and says under the form that a pay is an estimate (SPEC 4.15)', async () => {
    await income();
    fireEvent.click(win().getByRole('button', { name: 'Add a pay' }));
    expect(win().queryByText(/Paid into/)).toBeNull();
    expect(win().queryByRole('combobox', { name: /account/i })).toBeNull();
    expect(win().getByText('About this much on each date. It shows when money comes in; the real deposit may be more or less, and it never changes what you have to allocate.')).toBeTruthy();
  });

  it('opens a pay for editing under its row, and saves its name on leaving the box, with no Save button', async () => {
    const update = vi.spyOn(trial(), 'updateScheduledItem');
    await income();
    fireEvent.click(win().getByRole('button', { name: 'Edit Casual work' }));
    expect(win().getByRole('button', { name: 'Close Casual work' }).getAttribute('aria-expanded')).toBe('true');
    expect(editor('Casual work').queryByRole('button', { name: /Save/ })).toBeNull();
    const name = editor('Casual work').getByLabelText('Who or what pays it');
    expect(document.activeElement).toBe(name);
    fireEvent.change(name, { target: { value: 'Weekend shifts' } });
    fireEvent.blur(name);
    await waitFor(() => expect(update).toHaveBeenCalledWith('si-tr-pay', expect.objectContaining({ name: 'Weekend shifts', amountCents: 180000 })));
    expect(await win().findByText('Weekend shifts', { selector: 'b' })).toBeTruthy();
    expect(update).toHaveBeenCalledTimes(1);
  });

  it('saves the amount on Enter, and a choice in a list at once', async () => {
    const update = vi.spyOn(trial(), 'updateScheduledItem');
    await income();
    fireEvent.click(win().getByRole('button', { name: 'Edit Casual work' }));
    const amount = editor('Casual work').getByLabelText('Amount each time');
    fireEvent.change(amount, { target: { value: '1900' } });
    fireEvent.keyDown(amount, { key: 'Enter' });
    await waitFor(() => expect(update).toHaveBeenCalledWith('si-tr-pay', expect.objectContaining({ amountCents: 190000 })));
    fireEvent.change(editor('Casual work').getByLabelText('If it lands on a weekend'), { target: { value: 'nextWeekday' } });
    await waitFor(() => expect(update).toHaveBeenLastCalledWith('si-tr-pay', expect.objectContaining({ schedule: expect.objectContaining({ weekendRule: 'nextWeekday' }) })));
    expect(update).toHaveBeenCalledTimes(2);
  });

  it('leaving a field unchanged sends nothing, and a held Enter saves once', async () => {
    const update = vi.spyOn(trial(), 'updateScheduledItem');
    await income();
    fireEvent.click(win().getByRole('button', { name: 'Edit Casual work' }));
    const name = editor('Casual work').getByLabelText('Who or what pays it');
    fireEvent.blur(name);
    expect(update).not.toHaveBeenCalled();
    fireEvent.change(name, { target: { value: 'Shifts' } });
    fireEvent.keyDown(name, { key: 'Enter', repeat: true });
    // A repeat on its own sends nothing.
    expect(update).not.toHaveBeenCalled();
    fireEvent.keyDown(name, { key: 'Enter' });
    fireEvent.keyDown(name, { key: 'Enter', repeat: true });
    await waitFor(() => expect(update).toHaveBeenCalledTimes(1));
  });

  it('the first Escape in a changed pay field puts the saved value back and keeps the window open; the next closes it; nothing is sent', async () => {
    const update = vi.spyOn(trial(), 'updateScheduledItem');
    await income();
    fireEvent.click(win().getByRole('button', { name: 'Edit Casual work' }));
    const amount = editor('Casual work').getByLabelText('Amount each time') as HTMLInputElement;
    amount.focus();
    fireEvent.change(amount, { target: { value: '12' } });
    fireEvent.keyDown(amount, { key: 'Escape' });
    expect(amount.value).toBe('1800.00');
    expect(screen.getByRole('dialog', { name: 'Income' })).toBeTruthy();
    expect(document.activeElement).toBe(amount);
    fireEvent.keyDown(amount, { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Income' })).toBeNull());
    await new Promise((r) => setTimeout(r, 100));
    expect(update).not.toHaveBeenCalled();
    expect((await trial().listScheduledItems()).find((i) => i.id === 'si-tr-pay')?.amountCents).toBe(180000);
  });

  it('Escape in an unchanged pay field closes the window at once, sending nothing', async () => {
    const update = vi.spyOn(trial(), 'updateScheduledItem');
    await income();
    fireEvent.click(win().getByRole('button', { name: 'Edit Casual work' }));
    const name = editor('Casual work').getByLabelText('Who or what pays it');
    name.focus();
    fireEvent.keyDown(name, { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Income' })).toBeNull());
    expect(update).not.toHaveBeenCalled();
  });

  it('a window closed by Escape saves no box it holds, even one that left Escape alone', async () => {
    const update = vi.spyOn(trial(), 'updateScheduledItem');
    await income();
    fireEvent.click(win().getByRole('button', { name: 'Edit Casual work' }));
    const amount = editor('Casual work').getByLabelText('Amount each time');
    amount.focus();
    fireEvent.change(amount, { target: { value: '12' } });
    // The key reaches the window itself (as from a box that does not handle Escape) while the changed field has the focus.
    fireEvent.keyDown(screen.getByRole('dialog', { name: 'Income' }), { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Income' })).toBeNull());
    await new Promise((r) => setTimeout(r, 100));
    expect(update).not.toHaveBeenCalled();
  });

  for (const [what, act, check] of [
    ['a list', (e: ReturnType<typeof editor>) => fireEvent.change(e.getByLabelText('If it lands on a weekend'), { target: { value: 'nextWeekday' } }),
      (e: ReturnType<typeof editor>) => expect((e.getByLabelText('If it lands on a weekend') as HTMLSelectElement).value).toBe('nextWeekday')],
    ['the Active tick box', (e: ReturnType<typeof editor>) => fireEvent.click(e.getByLabelText('Active')),
      (e: ReturnType<typeof editor>) => expect((e.getByLabelText('Active') as HTMLInputElement).checked).toBe(false)],
  ] as const) {
    it(`Escape while ${what}'s change is being saved keeps that change on screen, as the server will hold it`, async () => {
      const t = trial();
      const original = t.updateScheduledItem.bind(t);
      let release: () => void = () => undefined;
      const held = new Promise<void>((r) => { release = r; });
      const update = vi.spyOn(t, 'updateScheduledItem').mockImplementation(async (id, body) => { await held; return original(id, body); });
      await income();
      fireEvent.click(win().getByRole('button', { name: 'Edit Casual work' }));
      act(editor('Casual work'));
      expect(update).toHaveBeenCalledTimes(1);
      // A text field changed meanwhile: Escape puts back what is being sent, not what was saved before it.
      const name = editor('Casual work').getByLabelText('Who or what pays it') as HTMLInputElement;
      name.focus();
      fireEvent.change(name, { target: { value: 'Shifts' } });
      fireEvent.keyDown(name, { key: 'Escape' });
      expect(name.value).toBe('Casual work');
      check(editor('Casual work'));
      expect(screen.getByRole('dialog', { name: 'Income' })).toBeTruthy();
      release();
      await waitFor(async () => expect((await t.listScheduledItems()).find((i) => i.id === 'si-tr-pay')).toBeTruthy());
      check(editor('Casual work'));
      // What is on screen is what the server holds: Done sends nothing more.
      const done = win().getByRole('button', { name: 'Done' });
      done.focus();
      fireEvent.click(done);
      await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Income' })).toBeNull());
      await new Promise((r) => setTimeout(r, 100));
      expect(update).toHaveBeenCalledTimes(1);
    });
  }

  for (const how of ['Done', 'Close Income'] as const) {
    it(`${how === 'Done' ? 'Done' : 'The X'} with a changed field saves it once, as leaving the box does`, async () => {
      const update = vi.spyOn(trial(), 'updateScheduledItem');
      await income();
      fireEvent.click(win().getByRole('button', { name: 'Edit Casual work' }));
      const amount = editor('Casual work').getByLabelText('Amount each time');
      amount.focus();
      fireEvent.change(amount, { target: { value: '1900' } });
      // Pressing the button takes the focus from the box first, then clicks.
      const button = win().getByRole('button', { name: how });
      button.focus();
      fireEvent.click(button);
      await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Income' })).toBeNull());
      await waitFor(() => expect(update).toHaveBeenCalledTimes(1));
      expect(update).toHaveBeenCalledWith('si-tr-pay', expect.objectContaining({ amountCents: 190000 }));
      await new Promise((r) => setTimeout(r, 100));
      expect(update).toHaveBeenCalledTimes(1);
    });
  }

  it('sends a field changed while another change is being saved once that one is answered, with the fields as they are then', async () => {
    const t = trial();
    const original = t.updateScheduledItem.bind(t);
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    const update = vi.spyOn(t, 'updateScheduledItem').mockImplementation(async (id, body) => { if (update.mock.calls.length === 1) await held; return original(id, body); });
    try {
      await income();
      fireEvent.click(win().getByRole('button', { name: 'Edit Casual work' }));
      fireEvent.change(editor('Casual work').getByLabelText('If it lands on a weekend'), { target: { value: 'nextWeekday' } });
      expect(update).toHaveBeenCalledTimes(1);
      const amount = editor('Casual work').getByLabelText('Amount each time');
      fireEvent.change(amount, { target: { value: '1900' } });
      fireEvent.blur(amount);
      expect(update).toHaveBeenCalledTimes(1);
      await act(async () => { release(); await held; });
      await waitFor(() => expect(update).toHaveBeenCalledTimes(2));
      expect(update).toHaveBeenLastCalledWith('si-tr-pay', expect.objectContaining({ amountCents: 190000 }));
    } finally { release(); }
  });

  it('drops a change queued behind a save when the window closes before the answer', async () => {
    const t = trial();
    const original = t.updateScheduledItem.bind(t);
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    const update = vi.spyOn(t, 'updateScheduledItem').mockImplementation(async (id, body) => { if (update.mock.calls.length === 1) await held; return original(id, body); });
    try {
      const qc = await income();
      fireEvent.click(win().getByRole('button', { name: 'Edit Casual work' }));
      fireEvent.change(editor('Casual work').getByLabelText('If it lands on a weekend'), { target: { value: 'nextWeekday' } });
      const amount = editor('Casual work').getByLabelText('Amount each time');
      amount.focus();
      fireEvent.change(amount, { target: { value: '1900' } });
      const done = win().getByRole('button', { name: 'Done' });
      done.focus();
      fireEvent.click(done);
      await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Income' })).toBeNull());
      await act(async () => { release(); await held; });
      // The first change is saved (its toast shows): a replay would have been sent with it, before the refresh.
      await waitFor(() => expect(document.getElementById('toast')?.textContent).toBe('Casual work saved'));
      await waitFor(() => expect(qc.isFetching()).toBe(0));
      expect(update).toHaveBeenCalledTimes(1);
    } finally { release(); }
  });

  it('shows a field the client cannot read under that field, and saves nothing', async () => {
    const update = vi.spyOn(trial(), 'updateScheduledItem');
    await income();
    fireEvent.click(win().getByRole('button', { name: 'Edit Casual work' }));
    const amount = editor('Casual work').getByLabelText('Amount each time');
    fireEvent.change(amount, { target: { value: 'lots' } });
    fireEvent.blur(amount);
    expect(editor('Casual work').getByRole('alert').textContent).toBe('Enter the amount of each pay.');
    expect(amount.getAttribute('aria-invalid')).toBe('true');
    expect(update).not.toHaveBeenCalled();
  });

  it('shows the server’s words when a change is refused', async () => {
    vi.spyOn(trial(), 'updateScheduledItem').mockRejectedValue(new ApiError(400, 'That schedule never falls due.'));
    await income();
    fireEvent.click(win().getByRole('button', { name: 'Edit Casual work' }));
    const name = editor('Casual work').getByLabelText('Who or what pays it');
    fireEvent.change(name, { target: { value: 'Shifts' } });
    fireEvent.keyDown(name, { key: 'Enter' });
    expect((await editor('Casual work').findByText('That schedule never falls due.')).getAttribute('role')).toBe('alert');
  });

  it('does not send refused fields again when a box is left still holding them, but sends them on Enter', async () => {
    const update = vi.spyOn(trial(), 'updateScheduledItem').mockRejectedValueOnce(new ApiError(400, 'That schedule never falls due.'));
    await income();
    fireEvent.click(win().getByRole('button', { name: 'Edit Casual work' }));
    const name = editor('Casual work').getByLabelText('Who or what pays it');
    fireEvent.change(name, { target: { value: 'Shifts' } });
    fireEvent.blur(name);
    await editor('Casual work').findByText('That schedule never falls due.');
    fireEvent.blur(name);
    expect(update).toHaveBeenCalledTimes(1);
    fireEvent.keyDown(name, { key: 'Enter' });
    expect(update).toHaveBeenCalledTimes(2);
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toBe('Saved: Shifts'));
  });

  it('says what a rename saved even when a refresh brings the new name before the answer lands', async () => {
    const real = trial().updateScheduledItem.bind(trial());
    const held: { qc?: QueryClient } = {};
    // The write's answer arrives only after a refresh has already shown the new name on screen.
    vi.spyOn(trial(), 'updateScheduledItem').mockImplementation(async (id, body) => {
      const answer = await real(id, body);
      await held.qc?.refetchQueries();
      return answer;
    });
    held.qc = await income();
    fireEvent.click(win().getByRole('button', { name: 'Edit Casual work' }));
    const name = editor('Casual work').getByLabelText('Who or what pays it');
    fireEvent.change(name, { target: { value: 'Shifts' } });
    fireEvent.keyDown(name, { key: 'Enter' });
    await waitFor(() => expect(document.getElementById('toast')?.textContent).toBe('Saved: Shifts'));
  });

  it('deletes a pay only after asking, inside the window', async () => {
    const remove = vi.spyOn(trial(), 'deleteScheduledItem');
    await income();
    fireEvent.click(win().getByRole('button', { name: 'Delete Casual work' }));
    expect(win().getByText('Delete Casual work?')).toBeTruthy();
    expect(remove).not.toHaveBeenCalled();
    fireEvent.click(win().getByRole('button', { name: 'Yes, delete' }));
    await waitFor(() => expect(remove).toHaveBeenCalledWith('si-tr-pay'));
    await waitFor(() => expect(win().queryByText('Casual work')).toBeNull());
    expect(win().getByText('No pay set up yet.')).toBeTruthy();
  });

  it('the budget page’s Set up pay opens it in place', async () => {
    for (const p of (await trial().listScheduledItems()).filter((i) => i.kind === 'pay')) await trial().deleteScheduledItem(p.id);
    open(`/b/${FIXTURE_SECOND_BUDGET_ID}/budget`);
    const headline = await screen.findByRole('region', { name: 'Headline figures' });
    const opener = await within(headline).findByRole('button', { name: 'Set up pay' });
    expect(within(headline).getByText('None set')).toBeTruthy();
    fireEvent.click(opener);
    expect(await screen.findByRole('dialog', { name: 'Income' })).toBeTruthy();
    expect(win().getByText('No pay set up yet.')).toBeTruthy();
  });
});
