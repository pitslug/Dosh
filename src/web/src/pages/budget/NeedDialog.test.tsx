import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import type { BudgetCategory, CategoryNeed, NeedWrite } from '../../api/types';
import { FIXTURE_BUDGET_ID, FIXTURE_SECOND_BUDGET_ID } from '../../api/fixtures';
import { ToastProvider } from '../../ui/Toast';

// The need window against the invented fixtures (today there is Thursday 10 December 2026): one read when it opens, one
// write when it saves, and the server's preview for the dates (SPEC 4.9, "A category's need").
const holder = vi.hoisted(() => ({ api: null as Api | null }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const { createFixtureApi } = await import('../../api/fixtures');
  const api = createFixtureApi({ signedIn: true });
  holder.api = api;
  return { ...real, api };
});

const { NeedDialog } = await import('./NeedDialog');
const { ApiError } = await import('../../api/api');

function must<T>(v: T | null | undefined): T {
  if (v === null || v === undefined) throw new Error('missing');
  return v;
}
const home = () => must(holder.api).forBudget(FIXTURE_BUDGET_ID);
/** The second budget holds the need by a date stored every 2 weeks. */
const trial = () => must(holder.api).forBudget(FIXTURE_SECOND_BUDGET_ID);

async function category(id: string, b = home()): Promise<BudgetCategory> {
  const month = await b.getBudget('2026-12', 'month', 'now');
  return must(month.groups.flatMap((g) => g.categories.flatMap((c) => [c, ...c.items])).find((c) => c.id === id));
}

/** The writable part of a read: what an unedited Save sends back. */
function echoOf(n: CategoryNeed): NeedWrite {
  const b = n.byDate;
  return {
    kind: n.kind, amountCents: n.amountCents, mode: n.mode, priority: n.priority,
    byDate: b && { scheduledItemId: b.scheduledItemId, nextDue: b.nextDue, repeat: b.repeat, everyMonths: b.everyMonths, dayOfMonth: b.dayOfMonth, isActive: b.isActive },
  };
}

function open(c: BudgetCategory, onClose = () => {}, budgetId = FIXTURE_BUDGET_ID) {
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <ToastProvider>
        <NeedDialog budgetId={budgetId} category={c} onClose={onClose} />
      </ToastProvider>
    </QueryClientProvider>,
  );
  return screen.findByRole('button', { name: 'Save' });
}
const sent = (spy: { mock: { calls: unknown[][] } }, i = 0) => must(spy.mock.calls[i])[1];
const select = (label: string) => screen.getByLabelText<HTMLSelectElement>(label);
const input = (label: string) => screen.getByLabelText<HTMLInputElement>(label);
const settle = () => new Promise((r) => setTimeout(r, 400));
const CLASH = 'This change clashed with another change made at the same time. Nothing was saved; try again.';

afterEach(() => { cleanup(); vi.restoreAllMocks(); });

describe('opening the need window', () => {
  it('makes one read when it opens, showing Loading and Cancel until the answer, then the form', async () => {
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    const original = home().getNeed.bind(home());
    const read = vi.spyOn(home(), 'getNeed').mockImplementation(async (id) => { await held; return original(id); });
    const listed = vi.spyOn(home(), 'listScheduledItems');
    void open(await category('rego'));
    expect(screen.getByText('Loading…')).toBeTruthy();
    expect(screen.getByRole('button', { name: 'Cancel' })).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Save' })).toBeNull();
    release();
    expect(await screen.findByRole('button', { name: 'Save' })).toBeTruthy();
    await settle();
    expect(read).toHaveBeenCalledTimes(1);
    expect(read).toHaveBeenCalledWith('rego');
    expect(listed).not.toHaveBeenCalled();
  });

  it('shows the server’s words with Try again and Cancel when the read fails, and the form once a second read succeeds', async () => {
    const original = home().getNeed.bind(home());
    vi.spyOn(home(), 'getNeed').mockRejectedValueOnce(new ApiError(500, 'The server could not read the need.')).mockImplementation(original);
    void open(await category('rego'));
    expect(await screen.findByText('The server could not read the need.')).toBeTruthy();
    expect(screen.getByRole('button', { name: 'Cancel' })).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByRole('button', { name: 'Save' })).toBeTruthy();
    expect(input('Amount').value).toBe('780.00');
  });

  it('lays out a need by a date as the mock-up does: no Paid to, weekend rule or days after', async () => {
    await open(await category('rego'));
    expect(select('Needed').value).toBe('byDate');
    expect(input('Amount').value).toBe('780.00');
    expect(input('Next due').value).toBe('03/05/2027');
    expect(select('Repeats').value).toBe('m12');
    expect(screen.getByLabelText('If money is short')).toBeTruthy();
    expect(screen.getByRole('radio', { name: /Top up to this amount/ })).toBeTruthy();
    expect(screen.getByText(/Active \(an inactive need asks for nothing\)/)).toBeTruthy();
    for (const gone of [/Paid to/, /weekend/i, /Days after/, /More options/]) expect(screen.queryByLabelText(gone)).toBeNull();
  });

  it('lays out an amount kind with Needed, its amount, If money is short and Money left over only', async () => {
    await open(await category('fuel'));
    expect(select('Needed').value).toBe('weekly');
    expect(input('Amount a week').value).toBe('70.00');
    expect(screen.getByLabelText('If money is short')).toBeTruthy();
    expect(screen.getByRole('group', { name: 'Money left over from last month' })).toBeTruthy();
    expect(screen.queryByLabelText('Next due')).toBeNull();
    expect(screen.queryByLabelText('Repeats')).toBeNull();
    expect(screen.queryByText(/Active/)).toBeNull();
    // The mock-up has no line under the amount.
    expect(screen.queryByText(/for every week the month holds/)).toBeNull();
  });

  it('says quietly when a stored need by a date has no more dates, and shows its date as given', async () => {
    const original = home().getNeed.bind(home());
    vi.spyOn(home(), 'getNeed').mockImplementation(async (id) => {
      const n = await original(id);
      return { ...n, byDate: n.byDate && { ...n.byDate, nextDue: '2026-03-03', ended: true } };
    });
    await open(await category('rego'));
    expect(input('Next due').value).toBe('03/03/2026');
    expect(screen.getByText('This one has no more dates.')).toBeTruthy();
  });

  it('offers every kind, and no Does not repeat among the repeats', async () => {
    await open(await category('rego'));
    expect(Array.from(select('Needed').options).map((o) => o.textContent)).toEqual(
      ['Nothing', 'An amount each week', 'An amount each fortnight', 'An amount each month', 'An amount by a date']);
    expect(Array.from(select('Repeats').options).map((o) => [o.value, o.textContent])).toEqual(
      [['m1', 'Every month'], ['m3', 'Every 3 months'], ['m6', 'Every 6 months'], ['m12', 'Every year'], ['custom', 'Custom…']]);
  });
});

describe('the preview', () => {
  it('is asked with the body Save would send, and its dates and sentence are shown with their years', async () => {
    const read = await home().getNeed('rego');
    const preview = vi.spyOn(home(), 'previewNeed');
    await open(await category('rego'));
    await waitFor(() => expect(preview).toHaveBeenCalled());
    expect(sent(preview)).toEqual(echoOf(read));
    expect(await screen.findByText('$780.00 every year, next on Mon 3 May 2027.')).toBeTruthy();
    expect(screen.getByText('Next dates: Mon 3 May 2027 · Wed 3 May 2028 · Thu 3 May 2029 · Fri 3 May 2030')).toBeTruthy();
  });

  it('takes the day of the month in the sentence from the preview', async () => {
    await open(await category('phones'));
    expect(await screen.findByText('$65.00 on the 9th of every month, next on Sat 9 Jan 2027.')).toBeTruthy();
  });

  it('shows the server’s refusal where the sentence would be, and typing goes on', async () => {
    const preview = vi.spyOn(home(), 'previewNeed');
    await open(await category('water'));
    fireEvent.change(select('Repeats'), { target: { value: 'custom' } });
    fireEvent.change(input('Every how many months'), { target: { value: '0' } });
    expect(await screen.findByText('byDate.everyMonths must be from 1 to 120.')).toBeTruthy();
    fireEvent.change(input('Every how many months'), { target: { value: '4' } });
    expect(input('Every how many months').value).toBe('4');
    await waitFor(() => expect(screen.queryByText('byDate.everyMonths must be from 1 to 120.')).toBeNull());
    expect(sent(preview, preview.mock.calls.length - 1)).toMatchObject({ byDate: { everyMonths: 4, repeat: 'months' } });
  });

  it('says before Save that changing the date drops a stored weekend rule, and keeps it while left alone', async () => {
    const utilities = await category('utilities');
    await open(must(utilities.items.find((i) => i.id === 'internet')));
    expect(select('Repeats').value).toBe('m1');
    expect(screen.getByText('Keeps its weekend rule.')).toBeTruthy();
    expect(screen.queryByText('Saving this drops its weekend rule.')).toBeNull();
    fireEvent.change(input('Next due'), { target: { value: '19/12/2026' } });
    expect(await screen.findByText('Saving this drops its weekend rule.')).toBeTruthy();
    expect(screen.queryByText('Keeps its weekend rule.')).toBeNull();
  });
});

describe('Save sends one PUT', () => {
  it('sends back exactly what the server gave for an unedited monthly need, then refreshes and closes', async () => {
    const read = await home().getNeed('phones');
    const put = vi.spyOn(home(), 'setNeed');
    const closed = vi.fn();
    fireEvent.click(await open(await category('phones'), closed));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(put).toHaveBeenCalledTimes(1);
    expect(sent(put)).toEqual(echoOf(read));
    expect(await screen.findByText('Phones: saved')).toBeTruthy();
  });

  it('sends back a stored every-2-weeks need as keep with its id, showing its words first in Repeats', async () => {
    const read = await trial().getNeed('tr-storage');
    expect(read.byDate).toMatchObject({ repeat: 'keep', stored: { offered: false, words: 'Every 2 weeks' } });
    const put = vi.spyOn(trial(), 'setNeed');
    const closed = vi.fn();
    await open(await category('tr-storage', trial()), closed, FIXTURE_SECOND_BUDGET_ID);
    expect(Array.from(select('Repeats').options).map((o) => o.textContent)).toEqual(
      ['Every 2 weeks', 'Every month', 'Every 3 months', 'Every 6 months', 'Every year', 'Custom…']);
    expect(screen.getByText('Weekly and fortnightly dates are no longer offered here. Use an amount each week or fortnight.')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(sent(put)).toEqual(echoOf(read));
    expect(must(sent(put) as NeedWrite).byDate).toMatchObject({ repeat: 'keep', scheduledItemId: read.byDate?.scheduledItemId });
  });

  it('switches a stored legacy need to months when its Repeats changes', async () => {
    const read = await trial().getNeed('tr-storage');
    const put = vi.spyOn(trial(), 'setNeed').mockRejectedValue(new ApiError(409, CLASH));
    await open(await category('tr-storage', trial()), undefined, FIXTURE_SECOND_BUDGET_ID);
    fireEvent.change(select('Repeats'), { target: { value: 'm1' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await screen.findByText(CLASH);
    expect(must(sent(put) as NeedWrite).byDate).toEqual({
      scheduledItemId: read.byDate?.scheduledItemId, nextDue: read.byDate?.nextDue, repeat: 'months', everyMonths: 1, isActive: true,
    });
  });

  it('sends the server’s date, months and day untouched when only the amount, mode, priority or Active change', async () => {
    const read = await home().getNeed('streaming');
    const put = vi.spyOn(home(), 'setNeed').mockRejectedValue(new ApiError(409, CLASH));
    await open(await category('streaming'));
    fireEvent.change(input('Amount'), { target: { value: '25' } });
    fireEvent.click(screen.getByRole('radio', { name: /Set aside this much every time/ }));
    fireEvent.change(select('If money is short'), { target: { value: 'critical' } });
    fireEvent.click(screen.getByRole('checkbox', { name: /Active/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await screen.findByText(CLASH);
    const echo = echoOf(read);
    expect(sent(put)).toEqual({ ...echo, amountCents: 2500, mode: 'setAside', priority: 'critical', byDate: { ...must(echo.byDate), isActive: false } });
  });

  it('sends back a need stored on the 31st, read in a short month, with its day of 31, and the fixture stores nothing new', async () => {
    await home().setNeed('insurance', { kind: 'byDate', amountCents: 18600, mode: 'topUp', byDate: { repeat: 'months', nextDue: '2027-02-28', everyMonths: 2, dayOfMonth: 31 } });
    const read = await home().getNeed('insurance');
    expect(read.byDate).toMatchObject({ nextDue: '2027-02-28', everyMonths: 2, dayOfMonth: 31, repeat: 'months' });
    const before = (await home().listScheduledItems()).find((s) => s.categoryId === 'insurance');
    const put = vi.spyOn(home(), 'setNeed');
    const closed = vi.fn();
    fireEvent.click(await open(await category('insurance'), closed));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(sent(put)).toEqual(echoOf(read));
    expect(must(sent(put) as NeedWrite).byDate).toMatchObject({ dayOfMonth: 31 });
    expect((await home().listScheduledItems()).find((s) => s.categoryId === 'insurance')).toEqual(before);
  });

  it('sends months with the new date and no day when the date changes', async () => {
    const read = await home().getNeed('phones');
    const put = vi.spyOn(home(), 'setNeed').mockRejectedValue(new ApiError(409, CLASH));
    await open(await category('phones'));
    fireEvent.change(input('Next due'), { target: { value: '12/01/2027' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await screen.findByText(CLASH);
    expect(must(sent(put) as NeedWrite).byDate).toEqual({
      scheduledItemId: read.byDate?.scheduledItemId, nextDue: '2027-01-12', repeat: 'months', everyMonths: 1, isActive: true,
    });
  });

  it('sends Custom’s months and day, and moves the date to the day typed', async () => {
    const put = vi.spyOn(home(), 'setNeed').mockRejectedValue(new ApiError(409, CLASH));
    await open(await category('water'));
    expect(input('Next due').value).toBe('08/02/2027');
    fireEvent.change(select('Repeats'), { target: { value: 'custom' } });
    fireEvent.change(input('Every how many months'), { target: { value: '4' } });
    fireEvent.change(input('Day of the month'), { target: { value: '12' } });
    expect(input('Next due').value).toBe('12/02/2027');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await screen.findByText(CLASH);
    expect(must(sent(put) as NeedWrite).byDate).toMatchObject({ nextDue: '2027-02-12', repeat: 'months', everyMonths: 4, dayOfMonth: 12 });
  });

  it('keeps the form, the typed values and the server’s words after a refusal, and sends nothing more', async () => {
    const put = vi.spyOn(home(), 'setNeed').mockRejectedValue(new ApiError(409, CLASH));
    const read = vi.spyOn(home(), 'getNeed');
    await open(await category('insurance'));
    fireEvent.change(input('Amount'), { target: { value: '190' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText(CLASH)).toBeTruthy();
    await settle();
    expect(put).toHaveBeenCalledTimes(1);
    expect(read).toHaveBeenCalledTimes(1);
    expect(input('Amount').value).toBe('190');
    expect(screen.getByRole('dialog', { name: 'What Home and car insurance needs' })).toBeTruthy();
  });

  it('sends once for a double press and nothing for a held Enter', async () => {
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    const original = home().setNeed.bind(home());
    const put = vi.spyOn(home(), 'setNeed').mockImplementation(async (id, body) => { await held; return original(id, body); });
    const closed = vi.fn();
    const save = await open(await category('household'), closed);
    expect(fireEvent.keyDown(input('Amount a month'), { key: 'Enter', repeat: true })).toBe(false);
    await settle();
    expect(put).not.toHaveBeenCalled();
    act(() => { fireEvent.click(save); fireEvent.click(save); });
    release();
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(put).toHaveBeenCalledTimes(1);
  });

  it('saves on Enter in a box', async () => {
    const put = vi.spyOn(home(), 'setNeed');
    const closed = vi.fn();
    await open(await category('holiday'), closed);
    expect(fireEvent.keyDown(input('Amount a month'), { key: 'Enter' })).toBe(false);
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(put).toHaveBeenCalledTimes(1);
  });

  it('switches an amount to a need by a date and then to nothing, each in one PUT', async () => {
    const put = vi.spyOn(home(), 'setNeed');
    const closed = vi.fn();
    await open(await category('groceries'), closed);
    fireEvent.change(select('Needed'), { target: { value: 'byDate' } });
    expect(input('Amount').value).toBe('400.00');
    fireEvent.change(input('Next due'), { target: { value: '15/01/2027' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(closed).toHaveBeenCalledTimes(1));
    expect(put).toHaveBeenCalledTimes(1);
    expect(sent(put)).toEqual({
      kind: 'byDate', amountCents: 40000, mode: 'topUp', priority: 'important', byDate: { nextDue: '2027-01-15', repeat: 'months', everyMonths: 1, isActive: true },
    });
    cleanup();
    await open(await category('groceries'), closed);
    expect(select('Needed').value).toBe('byDate');
    fireEvent.change(select('Needed'), { target: { value: 'none' } });
    expect(screen.queryByLabelText('Amount')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(closed).toHaveBeenCalledTimes(2));
    expect(put).toHaveBeenCalledTimes(2);
    expect(sent(put, 1)).toEqual({ kind: 'none', amountCents: 0, mode: 'topUp', priority: 'important', byDate: null });
    expect((await home().getNeed('groceries')).kind).toBe('none');
  });

  it('offers Read it again when the need by a date was changed elsewhere, and rebuilds the form from the new read only then', async () => {
    const put = vi.spyOn(home(), 'setNeed');
    await open(await category('gas'));
    // Changed elsewhere after the window read it.
    await home().setNeed('gas', { kind: 'monthly', amountCents: 5000, mode: 'topUp' });
    fireEvent.change(input('Amount'), { target: { value: '170' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText(/Read the need again before saving\.$/)).toBeTruthy();
    expect(input('Amount').value).toBe('170');
    fireEvent.click(screen.getByRole('button', { name: 'Read it again' }));
    await waitFor(() => expect(select('Needed').value).toBe('monthly'));
    expect(input('Amount a month').value).toBe('50.00');
    expect(put).toHaveBeenCalledTimes(2);
  });

  it('shows the server’s words above the form and offers only Nothing where the category may hold no need', async () => {
    await open(await category('monthly-buffer'));
    expect(within(screen.getByRole('dialog')).getByText('Monthly buffer is nominated as the monthly buffer, so it takes no Needed amount.')).toBeTruthy();
    expect(Array.from(select('Needed').options).map((o) => o.textContent)).toEqual(['Nothing']);
    cleanup();
    await open(await category('cardpay'));
    expect(within(screen.getByRole('dialog')).getByText("Credit card payment is a card's payment category; it fills itself as you spend on the card, so it takes no Needed amount.")).toBeTruthy();
    expect(Array.from(select('Needed').options).map((o) => o.textContent)).toEqual(['Nothing']);
  });

  it('shows a refusal’s words with a code, as the server sent them', async () => {
    vi.spyOn(home(), 'setNeed').mockRejectedValue(new ApiError(409, 'Holiday holds line items. Set Needed amounts on its line items instead.', null, 'need_on_parent'));
    await open(await category('holiday'));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Holiday holds line items. Set Needed amounts on its line items instead.')).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Read it again' })).toBeNull();
  });

  it('closes the calendar, not the window, on the first Escape in Next due', async () => {
    const closed = vi.fn();
    await open(await category('rego'), closed);
    fireEvent.focus(input('Next due'));
    expect(await screen.findByRole('dialog', { name: 'Choose a date' })).toBeTruthy();
    fireEvent.keyDown(input('Next due'), { key: 'Escape' });
    expect(screen.queryByRole('dialog', { name: 'Choose a date' })).toBeNull();
    expect(closed).not.toHaveBeenCalled();
  });
});

describe('a loan’s repayment', () => {
  it('sends back an unedited repayment by a date exactly, with no warning', async () => {
    await home().setNeed('homeloan', { kind: 'byDate', amountCents: 320000, mode: 'topUp', priority: 'critical', byDate: { repeat: 'months', nextDue: '2026-12-21', everyMonths: 1 } });
    const read = await home().getNeed('homeloan');
    expect(read.loan).toEqual({ isRepayment: true, followsLoan: true });
    const put = vi.spyOn(home(), 'setNeed');
    const closed = vi.fn();
    fireEvent.click(await open(await category('homeloan'), closed));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(sent(put)).toEqual(echoOf(read));
  });

  it('warns before lowering the repayment or moving it off the loan’s schedule, then saves on the second press', async () => {
    const put = vi.spyOn(home(), 'setNeed');
    const closed = vi.fn();
    await open(await category('homeloan'), closed);
    await screen.findByText(/Next dates/);
    fireEvent.change(input('Amount'), { target: { value: '3000' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText("$3,000.00 is less than the loan's repayment of $3,200.00.")).toBeTruthy();
    expect(put).not.toHaveBeenCalled();
    fireEvent.change(input('Amount'), { target: { value: '3200' } });
    fireEvent.change(select('Repeats'), { target: { value: 'm3' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save anyway' }));
    expect(await screen.findByText("This schedule is not the loan's own. Check it still covers the repayment of $3,200.00.")).toBeTruthy();
    expect(put).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: 'Save anyway' }));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(put).toHaveBeenCalledTimes(1);
  });
});
