import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import type { BudgetCategory } from '../../api/types';
import { FIXTURE_BUDGET_ID } from '../../api/fixtures';
import { ToastProvider } from '../../ui/Toast';

// The need window against the invented fixtures.
const holder = vi.hoisted(() => ({ api: null as Api | null }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const { createFixtureApi } = await import('../../api/fixtures');
  const api = createFixtureApi({ signedIn: true });
  holder.api = api;
  return { ...real, api };
});

const { NeedDialog } = await import('./NeedDialog');
const { keys } = await import('../../queries');
const { ApiError } = await import('../../api/api');

function must<T>(v: T | null | undefined): T {
  if (v === null || v === undefined) throw new Error('missing');
  return v;
}
const home = () => must(holder.api).forBudget(FIXTURE_BUDGET_ID);

async function category(id: string): Promise<BudgetCategory> {
  const month = await home().getBudget('2026-12', 'month', 'now');
  return must(month.groups.flatMap((g) => g.categories).find((c) => c.id === id));
}

function open(c: BudgetCategory, onClose = () => {}, qc = new QueryClient({ defaultOptions: { queries: { retry: false } } })) {
  render(
    <QueryClientProvider client={qc}>
      <ToastProvider>
        <NeedDialog budgetId={FIXTURE_BUDGET_ID} category={c} onClose={onClose} />
      </ToastProvider>
    </QueryClientProvider>,
  );
  // The window draws its form once the scheduled items have arrived.
  return screen.findByRole('button', { name: 'Save' });
}

afterEach(() => { cleanup(); vi.restoreAllMocks(); });

describe('the need window', () => {
  it('offers an amount each fortnight between the week and the month', async () => {
    await open(await category('household'));
    const kind = screen.getByLabelText<HTMLSelectElement>('Needed');
    expect(Array.from(kind.options).map((o) => o.textContent)).toEqual(
      ['Nothing', 'An amount each week', 'An amount each fortnight', 'An amount each month', 'An amount by a date']);
  });

  it('labels the amount a fortnight, explains it, and sends kind fortnightly', async () => {
    const setNeed = vi.spyOn(home(), 'setNeed');
    const closed = vi.fn();
    await open(await category('household'), closed);
    fireEvent.change(screen.getByLabelText('Needed'), { target: { value: 'fortnightly' } });
    expect(screen.getByText('Each month needs half this amount for every week the month holds, counted by the weekday in Settings.')).toBeTruthy();
    fireEvent.change(screen.getByLabelText('Amount a fortnight'), { target: { value: '400' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(setNeed).toHaveBeenCalledWith('household', { kind: 'fortnightly', amountCents: 40000, mode: 'topUp' });
  });

  it('offers no every-N-weeks repeat for a new need by a date, and says what to use instead', async () => {
    await open(await category('household'));
    fireEvent.change(screen.getByLabelText('Needed'), { target: { value: 'bill' } });
    const often = screen.getByLabelText<HTMLSelectElement>('How often');
    expect(Array.from(often.options).map((o) => o.value)).toEqual(['monthDay', 'lastDay', 'nthWeekday', 'twice']);
    expect(screen.getByText('For something every week or fortnight, use an amount each week or fortnight.')).toBeTruthy();
  });

  it('opens a stored need by a date on a weeks schedule as it is, saves it unchanged, and drops the weeks choice once changed away', async () => {
    await home().setNeed('fuel', null);
    const schedule = { pattern: 'everyNWeeks' as const, anchor: '2026-11-27', everyN: 2, dayOfMonth: null, secondDayOfMonth: null, nth: null, weekday: null, offsetDays: 0, weekendRule: 'none' as const };
    const item = await home().createScheduledItem({ kind: 'bill', name: 'Fuel card', amountCents: 9000, categoryId: 'fuel', startDate: '2026-12-11', schedule, isActive: true, mode: 'topUp' });
    const update = vi.spyOn(home(), 'updateScheduledItem');
    const closed = vi.fn();
    await open(await category('fuel'), closed);
    const often = screen.getByLabelText<HTMLSelectElement>('How often');
    await waitFor(() => expect(often.value).toBe('weeks'));
    expect(Array.from(often.options).map((o) => o.value)).toContain('weeks');
    expect(screen.getByLabelText<HTMLInputElement>('Every how many weeks').value).toBe('2');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    // The stored schedule and start date go back exactly as they were (its anchor is not its start date).
    expect(update).toHaveBeenCalledWith(item.id, expect.objectContaining({ schedule, startDate: '2026-12-11' }));
    cleanup();
    await open(await category('fuel'));
    const again = screen.getByLabelText<HTMLSelectElement>('How often');
    await waitFor(() => expect(again.value).toBe('weeks'));
    fireEvent.change(again, { target: { value: 'monthDay' } });
    expect(Array.from(again.options).map((o) => o.value)).toEqual(['monthDay', 'lastDay', 'nthWeekday', 'twice']);
  });

  it('reads the scheduled items afresh, not from a stale cached list, and opens a stored need by a date with its own values', async () => {
    const stored = must((await home().listScheduledItems()).find((s) => s.categoryId === 'rates'));
    // The budget page's cached list was read before this need existed.
    const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    qc.setQueryData(keys.scheduled(FIXTURE_BUDGET_ID), (await home().listScheduledItems()).filter((s) => s.id !== stored.id));
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    const original = home().listScheduledItems.bind(home());
    vi.spyOn(home(), 'listScheduledItems').mockImplementation(async () => { await held; return original(); });
    const update = vi.spyOn(home(), 'updateScheduledItem');
    const closed = vi.fn();
    void open(await category('rates'), closed, qc);
    expect(screen.getByText('Loading…')).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Save' })).toBeNull();
    release();
    fireEvent.click(await screen.findByRole('button', { name: 'Save' }));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    // Everything sent is what was stored: nothing it did not change.
    expect(update).toHaveBeenCalledWith(stored.id, {
      kind: 'bill', name: stored.name, amountCents: stored.amountCents, categoryId: 'rates', startDate: stored.startDate, schedule: stored.schedule,
      isActive: stored.isActive, mode: stored.mode,
    });
  });

  it('shows the server’s words with Try again and Cancel when the read fails, and the form once it succeeds', async () => {
    const original = home().listScheduledItems.bind(home());
    vi.spyOn(home(), 'listScheduledItems').mockRejectedValueOnce(new ApiError(500, 'The server could not read the needs by a date.')).mockImplementation(original);
    void open(await category('rates'));
    expect(await screen.findByText('The server could not read the needs by a date.')).toBeTruthy();
    expect(screen.getByRole('button', { name: 'Cancel' })).toBeTruthy();
    expect(screen.queryByText('Loading…')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByRole('button', { name: 'Save' })).toBeTruthy();
    expect(screen.getByLabelText<HTMLInputElement>('Paid to').value).toBe('Council rates');
  });

  it('opens an amount kind at once, without waiting for the scheduled items', async () => {
    vi.spyOn(home(), 'listScheduledItems').mockImplementation(() => new Promise(() => undefined));
    void open(await category('household'));
    expect(screen.getByRole('button', { name: 'Save' })).toBeTruthy();
    // Earlier tests in this file change Household's amount kind; any amount kind opens at once.
    expect(screen.getByLabelText(/^Amount a (week|fortnight|month)$/)).toBeTruthy();
  });

  it('draws nothing that can be saved until the scheduled items arrive, then opens a stored need by a date with its own values', async () => {
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    const original = home().listScheduledItems.bind(home());
    vi.spyOn(home(), 'listScheduledItems').mockImplementation(async () => { await held; return original(); });
    void open(await category('rates'));
    expect(screen.getByText('Loading…')).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Save' })).toBeNull();
    expect(screen.queryByLabelText('Paid to')).toBeNull();
    release();
    expect(await screen.findByRole('button', { name: 'Save' })).toBeTruthy();
    expect(screen.getByLabelText<HTMLInputElement>('Paid to').value).toBe('Council rates');
    expect(screen.getByLabelText<HTMLInputElement>('Day of the month').value).toBe('15');
    expect(screen.getByLabelText<HTMLInputElement>('Every how many months').value).toBe('6');
  });

  it('opens a stored fortnightly need on its own kind and amount', async () => {
    await home().setNeed('household', { kind: 'fortnightly', amountCents: 12345, mode: 'setAside' });
    await open(await category('household'));
    expect(screen.getByLabelText<HTMLSelectElement>('Needed').value).toBe('fortnightly');
    expect(screen.getByLabelText<HTMLInputElement>('Amount a fortnight').value).toBe('123.45');
  });

  // One snapshot per opening (owner's review, 3 December 2026): nothing a refresh brings replaces, remounts or hides the
  // open form. These run last: they change Council rates' stored need.
  it('keeps the form, the typed values and the server’s words when Save is refused and the refresh after it fails', async () => {
    const original = home().listScheduledItems.bind(home());
    vi.spyOn(home(), 'listScheduledItems').mockImplementationOnce(original).mockRejectedValue(new ApiError(500, 'The server could not read the needs by a date.'));
    vi.spyOn(home(), 'updateScheduledItem').mockRejectedValue(new ApiError(409, 'This change clashed with another change made at the same time. Nothing was saved; try again.'));
    await open(await category('rates'));
    fireEvent.change(screen.getByLabelText('Paid to'), { target: { value: 'Shire of Bayside' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('This change clashed with another change made at the same time. Nothing was saved; try again.')).toBeTruthy();
    // Long enough for the refresh to have been asked for and to have failed.
    await new Promise((r) => setTimeout(r, 200));
    expect(screen.getByLabelText<HTMLInputElement>('Paid to').value).toBe('Shire of Bayside');
    expect(screen.getByText('This change clashed with another change made at the same time. Nothing was saved; try again.')).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Try again' })).toBeNull();
  });

  it('keeps the form when a need by a date is removed and the new amount is then refused, and says the dated need was removed', async () => {
    vi.spyOn(home(), 'setNeed').mockRejectedValueOnce(new ApiError(409, 'This change clashed with another change made at the same time. Nothing was saved; try again.'));
    const removed = vi.spyOn(home(), 'deleteScheduledItem');
    await open(await category('rates'));
    fireEvent.change(screen.getByLabelText('Needed'), { target: { value: 'monthly' } });
    fireEvent.change(screen.getByLabelText('Amount a month'), { target: { value: '95' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    const alert = await screen.findByRole('alert');
    expect(alert.textContent).toBe('This change clashed with another change made at the same time. Nothing was saved; try again. The need by a date was removed.');
    await new Promise((r) => setTimeout(r, 200));
    expect(removed).toHaveBeenCalledTimes(1);
    expect(screen.getByLabelText<HTMLSelectElement>('Needed').value).toBe('monthly');
    expect(screen.getByLabelText<HTMLInputElement>('Amount a month').value).toBe('95');
    // Saving again sends only the new need: the dated one is already gone.
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(screen.queryByRole('alert')).toBeNull());
    expect(removed).toHaveBeenCalledTimes(1);
  });

  it('says nothing about a stored item its own save removed, when switched back to by a date', async () => {
    vi.spyOn(home(), 'setNeed').mockRejectedValueOnce(new ApiError(409, 'This change clashed with another change made at the same time. Nothing was saved; try again.'));
    await open(await category('streaming'));
    expect(screen.getByText(/^Saved: /)).toBeTruthy();
    fireEvent.change(screen.getByLabelText('Needed'), { target: { value: 'monthly' } });
    fireEvent.change(screen.getByLabelText('Amount a month'), { target: { value: '23' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await screen.findByRole('alert');
    fireEvent.change(screen.getByLabelText('Needed'), { target: { value: 'bill' } });
    expect(screen.queryByText(/^Saved: /)).toBeNull();
  });

  it('keeps an item its own save created, so a second Save updates it instead of creating another', async () => {
    const create = vi.spyOn(home(), 'createScheduledItem');
    const update = vi.spyOn(home(), 'updateScheduledItem');
    vi.spyOn(home(), 'updateCategory').mockRejectedValueOnce(new ApiError(409, 'This change clashed with another change made at the same time. Nothing was saved; try again.'));
    await open(await category('gifts'));
    fireEvent.change(screen.getByLabelText('Needed'), { target: { value: 'bill' } });
    fireEvent.change(screen.getByLabelText('Paid to'), { target: { value: 'Gift shop' } });
    fireEvent.change(screen.getByLabelText('Amount each time'), { target: { value: '100' } });
    fireEvent.change(screen.getByLabelText('If money is short'), { target: { value: 'critical' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await screen.findByRole('alert');
    expect(create).toHaveBeenCalledTimes(1);
    const made = await create.mock.results[0]?.value as { id: string };
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(update).toHaveBeenCalledWith(made.id, expect.objectContaining({ name: 'Gift shop' })));
    expect(create).toHaveBeenCalledTimes(1);
  });
  it('sends the opening item’s schedule when the form is put back as it opened, after an earlier save changed it', async () => {
    const stored = must((await home().listScheduledItems()).find((s) => s.categoryId === 'internet'));
    const update = vi.spyOn(home(), 'updateScheduledItem');
    vi.spyOn(home(), 'updateCategory').mockRejectedValueOnce(new ApiError(409, 'This change clashed with another change made at the same time. Nothing was saved; try again.'));
    const closed = vi.fn();
    await open(await category('utilities').then((u) => must(u.items.find((i) => i.id === 'internet'))), closed);
    fireEvent.change(screen.getByLabelText('Every how many months'), { target: { value: '3' } });
    fireEvent.change(screen.getByLabelText('If money is short'), { target: { value: 'critical' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await screen.findByRole('alert');
    expect(must(update.mock.calls[0])[1].schedule?.everyN).toBe(3);
    fireEvent.change(screen.getByLabelText('Every how many months'), { target: { value: '1' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(must(update.mock.calls[1])[1]).toMatchObject({ schedule: stored.schedule, startDate: stored.startDate });
  });
  it('opens on the item stored now when the need by a date was replaced elsewhere', async () => {
    const before = await category('household');
    await home().setNeed('household', null);
    const schedule = { pattern: 'monthlyOnDay' as const, anchor: '2026-12-01', everyN: 1, dayOfMonth: 20, secondDayOfMonth: null, nth: null, weekday: null, offsetDays: 0, weekendRule: 'none' as const };
    const first = await home().createScheduledItem({ kind: 'bill', name: 'Corner store', amountCents: 5000, categoryId: 'household', startDate: '2026-12-20', schedule, isActive: true, mode: 'topUp' });
    const stale = await category('household');
    await home().deleteScheduledItem(first.id);
    const now = await home().createScheduledItem({ kind: 'bill', name: 'Hardware store', amountCents: 6000, categoryId: 'household', startDate: '2026-12-20', schedule, isActive: true, mode: 'topUp' });
    expect(stale.need?.scheduledItemId).toBe(first.id);
    const update = vi.spyOn(home(), 'updateScheduledItem');
    const closed = vi.fn();
    await open(stale, closed);
    expect(screen.getByLabelText<HTMLInputElement>('Paid to').value).toBe('Hardware store');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(update).toHaveBeenCalledWith(now.id, expect.objectContaining({ name: 'Hardware store' }));
    expect(before.id).toBe('household');
  });
});
