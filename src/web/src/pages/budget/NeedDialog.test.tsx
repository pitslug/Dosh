import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { QueryClient, QueryClientProvider, useQuery } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import type { BudgetCategory, CategoryNeed, NeedWrite } from '../../api/types';
import { FIXTURE_BUDGET_ID, FIXTURE_SECOND_BUDGET_ID } from '../../api/fixtures';
import { ToastProvider } from '../../ui/Toast';

// The need window against the invented fixtures (today there is Thursday 10 December 2026): one read when it opens, one
// write when it saves, and the server's preview for the dates (SPEC 4.9, "A category's need"). Every test has a fixture
// server of its own, so none depends on another's writes.
const holder = vi.hoisted(() => ({ api: null as Api | null }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key) => Reflect.get(holder.api ?? {}, key) as unknown }) as Api;
  return { ...real, api };
});

const { NeedDialog } = await import('./NeedDialog');
const { keys } = await import('../../queries');
const { ApiError } = await import('../../api/api');
const { createFixtureApi } = await import('../../api/fixtures');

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

/** What an unedited Save sends: the read's amount, mode and priority, its stored schedule kept by its id, and the read's stamp. */
function keepOf(n: CategoryNeed, over: Partial<NeedWrite> = {}, active = n.byDate?.isActive ?? true): NeedWrite {
  return {
    kind: 'byDate', amountCents: n.amountCents, mode: n.mode, priority: n.priority,
    byDate: { scheduledItemId: must(n.byDate).scheduledItemId, repeat: 'keep', isActive: active }, revision: n.revision, ...over,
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
const sent = (spy: { mock: { calls: unknown[][] } }, i = 0) => must(spy.mock.calls[i])[1] as NeedWrite;
const select = (label: string) => screen.getByLabelText<HTMLSelectElement>(label);
const input = (label: string) => screen.getByLabelText<HTMLInputElement>(label);
const settle = () => new Promise((r) => setTimeout(r, 400));
const CLASH = 'This change clashed with another change made at the same time. Nothing was saved; try again.';
const refuseSave = () => vi.spyOn(home(), 'setNeed').mockRejectedValue(new ApiError(409, CLASH));
/** Saves and waits for the refusal, so the body sent can be read without changing the fixture. */
async function saveRefused() {
  fireEvent.click(screen.getByRole('button', { name: 'Save' }));
  await screen.findByText(CLASH);
}

/** Home and car insurance, stored on the 31st every month from 28 February 2027: read as the 28th with its day of 31. */
async function storedOn31st() {
  await home().setNeed('insurance', { kind: 'byDate', amountCents: 18600, mode: 'topUp', byDate: { repeat: 'months', nextDue: '2027-02-28', everyMonths: 1, dayOfMonth: 31 } });
}
/** Home and car insurance, monthly on the 19th with a weekend rule: 19 December 2026 is a Saturday, so it reads the 21st. */
async function storedWithWeekendRule() {
  await home().setNeed('insurance', { kind: 'byDate', amountCents: 18600, mode: 'topUp', byDate: { repeat: 'months', nextDue: '2026-12-19', everyMonths: 1 } });
  const stored = must((await home().listScheduledItems()).find((s) => s.categoryId === 'insurance'));
  await home().updateScheduledItem(stored.id, { schedule: { ...stored.schedule, weekendRule: 'nextWeekday' } });
}

beforeEach(() => { holder.api = createFixtureApi({ signedIn: true }); });
afterEach(() => { cleanup(); vi.restoreAllMocks(); });

describe('opening the need window', () => {
  it('makes one read when it opens, showing Loading and Cancel until the answer, then the form', async () => {
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    const original = home().getNeed.bind(home());
    const read = vi.spyOn(home(), 'getNeed').mockImplementation(async (id) => { await held; return original(id); });
    const listed = vi.spyOn(home(), 'listScheduledItems');
    const accounts = vi.spyOn(home(), 'listAccounts');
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
    expect(accounts).not.toHaveBeenCalled();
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

  it('lays out a need by a date as the mock-up does: no Paid to, weekend rule, days after or day box', async () => {
    await open(await category('rego'));
    expect(select('Needed').value).toBe('byDate');
    expect(input('Amount').value).toBe('780.00');
    expect(input('Next due').value).toBe('03/05/2027');
    expect(select('Repeats').value).toBe('m12');
    expect(screen.getByLabelText('If money is short')).toBeTruthy();
    expect(screen.getByRole('radio', { name: /Top up to this amount/ })).toBeTruthy();
    expect(screen.getByLabelText('Active')).toBeTruthy();
    expect(screen.queryByText('Asks for nothing while inactive.')).toBeNull();
    fireEvent.click(screen.getByLabelText('Active'));
    expect(screen.getByText('Asks for nothing while inactive.')).toBeTruthy();
    fireEvent.click(screen.getByLabelText('Active'));
    expect(screen.queryByText('Asks for nothing while inactive.')).toBeNull();
    for (const gone of [/Paid to/, /weekend/i, /Days after/, /More options/]) expect(screen.queryByLabelText(gone)).toBeNull();
    fireEvent.change(select('Repeats'), { target: { value: 'custom' } });
    expect(screen.getByLabelText('Months apart')).toBeTruthy();
    expect(screen.queryByLabelText('Day of the month')).toBeNull();
  });

  it('lays out an amount kind with Needed, its amount, If money is short and Money left over only', async () => {
    await open(await category('fuel'));
    expect(select('Needed').value).toBe('weekly');
    expect(input('Amount').value).toBe('70.00');
    expect(screen.getByLabelText('If money is short')).toBeTruthy();
    expect(screen.getByRole('group', { name: 'Money left over' })).toBeTruthy();
    expect(screen.queryByLabelText('Next due')).toBeNull();
    expect(screen.queryByLabelText('Repeats')).toBeNull();
    expect(screen.queryByText(/Active/)).toBeNull();
    expect(screen.queryByText(/for every week the month holds/)).toBeNull();
  });

  it('offers every kind, and Does not repeat first among the repeats', async () => {
    await open(await category('rego'));
    expect(Array.from(select('Needed').options).map((o) => o.textContent)).toEqual(
      ['Nothing', 'Each week', 'Each fortnight', 'Each month', 'By a date']);
    expect(Array.from(select('Repeats').options).map((o) => [o.value, o.textContent])).toEqual(
      [['once', 'Does not repeat'], ['m1', 'Every month'], ['m3', 'Every 3 months'], ['m6', 'Every 6 months'], ['m12', 'Every year'], ['custom', 'Custom…']]);
  });

  it('says quietly when a stored need by a date has no more dates, and shows its date as given', async () => {
    const original = home().getNeed.bind(home());
    vi.spyOn(home(), 'getNeed').mockImplementation(async (id) => {
      const n = await original(id);
      return { ...n, byDate: n.byDate && { ...n.byDate, nextDue: '2026-03-03', baseDue: '2026-03-03', ended: true } };
    });
    await open(await category('rego'));
    expect(input('Next due').value).toBe('03/03/2026');
    expect(screen.getByText('This one has no more dates.')).toBeTruthy();
  });
});

describe('a need by a date that does not repeat', () => {
  it('shows Save from in place of Custom, says the one-off back from the server, and saves it with its date', async () => {
    const save = vi.spyOn(home(), 'setNeed');
    await open(await category('rego'));
    fireEvent.change(select('Repeats'), { target: { value: 'once' } });
    expect(screen.queryByLabelText('Months apart')).toBeNull();
    fireEvent.change(select('Save from'), { target: { value: '2027-01' } });
    expect(select('Save from').selectedOptions[0]?.textContent).toBe('January 2027');
    expect(await screen.findByText('$780.00 once, on Mon 3 May 2027, saving from January 2027.')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(save).toHaveBeenCalled());
    expect(sent(save).byDate).toMatchObject({ nextDue: '2027-05-03', repeat: 'once', saveFrom: '2027-01' });
    expect(sent(save).byDate).not.toHaveProperty('everyMonths');
  });

  it('starts Save from on the read’s month and offers no month before it', async () => {
    const original = home().getNeed.bind(home());
    vi.spyOn(home(), 'getNeed').mockImplementation(async (id) => ({ ...(await original(id)), saveFromDefault: '2027-02' }));
    await open(await category('rego'));
    fireEvent.change(select('Repeats'), { target: { value: 'once' } });
    expect(select('Save from').value).toBe('2027-02');
    expect(Array.from(select('Save from').options).map((o) => o.value)).toEqual(['2027-02', '2027-03', '2027-04', '2027-05']);
  });

  it('opens a stored one-off as it is, and an unedited Save keeps it', async () => {
    await home().setNeed('rego', { kind: 'byDate', amountCents: 120000, mode: 'topUp', byDate: { repeat: 'once', nextDue: '2027-06-15', saveFrom: '2027-02' } });
    const read = await home().getNeed('rego');
    const save = vi.spyOn(home(), 'setNeed');
    await open(await category('rego'));
    expect(select('Repeats').value).toBe('once');
    expect(select('Save from').value).toBe('2027-02');
    expect(input('Next due').value).toBe('15/06/2027');
    await settle();
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(save).toHaveBeenCalled());
    expect(sent(save)).toEqual(keepOf(read));
  });

  it('shows the server\u2019s refusal of a save-from month after the date\u2019s month', async () => {
    await open(await category('rego'));
    fireEvent.change(select('Repeats'), { target: { value: 'once' } });
    fireEvent.change(select('Save from'), { target: { value: '2027-03' } });
    fireEvent.change(input('Next due'), { target: { value: '15/01/2027' } });
    expect(await screen.findByText('The month to save from must be no later than the month of the date.')).toBeTruthy();
  });
});

describe('each field changes only by the person’s own act on it', () => {
  it('keeps Repeats when a date is typed, and the date when Repeats is chosen', async () => {
    await open(await category('water'));
    fireEvent.change(input('Next due'), { target: { value: '11/02/2027' } });
    expect(select('Repeats').value).toBe('m3');
    fireEvent.change(select('Repeats'), { target: { value: 'custom' } });
    fireEvent.change(select('Repeats'), { target: { value: 'm12' } });
    expect(input('Next due').value).toBe('11/02/2027');
  });

  it('keeps Custom’s number of months while Repeats is elsewhere', async () => {
    await open(await category('water'));
    fireEvent.change(select('Repeats'), { target: { value: 'custom' } });
    fireEvent.change(input('Months apart'), { target: { value: '4' } });
    fireEvent.change(select('Repeats'), { target: { value: 'm1' } });
    fireEvent.change(select('Repeats'), { target: { value: 'custom' } });
    expect(input('Months apart').value).toBe('4');
  });
});

describe('an unedited schedule is kept', () => {
  const cases: [string, () => void][] = [
    ['nothing touched', () => undefined],
    ['the date typed away and back', () => {
      fireEvent.change(input('Next due'), { target: { value: '12/01/2027' } });
      fireEvent.change(input('Next due'), { target: { value: '09/01/2027' } });
    }],
    ['Repeats changed and back', () => {
      fireEvent.change(select('Repeats'), { target: { value: 'm6' } });
      fireEvent.change(select('Repeats'), { target: { value: 'm1' } });
    }],
    ['the kind changed away and back', () => {
      fireEvent.change(select('Needed'), { target: { value: 'monthly' } });
      fireEvent.change(select('Needed'), { target: { value: 'byDate' } });
    }],
    ['the calendar picking the same day', () => {
      fireEvent.focus(input('Next due'));
      fireEvent.click(must(document.querySelector('td[data-day="2027-01-09"]')));
    }],
  ];
  for (const [name, edit] of cases) {
    it(`sends keep with the read's id after ${name}`, async () => {
      const read = await home().getNeed('phones');
      expect(read.byDate?.repeat).toBe('months');
      const put = vi.spyOn(home(), 'setNeed');
      const closed = vi.fn();
      await open(await category('phones'), closed);
      edit();
      fireEvent.click(screen.getByRole('button', { name: 'Save' }));
      await waitFor(() => expect(closed).toHaveBeenCalled());
      expect(put).toHaveBeenCalledTimes(1);
      expect(sent(put)).toEqual(keepOf(read));
    });
  }

  it('sends keep when the same date is typed in another form the box reads', async () => {
    const read = await home().getNeed('phones');
    const put = refuseSave();
    await open(await category('phones'));
    fireEvent.change(input('Next due'), { target: { value: '9-1-2027' } });
    await saveRefused();
    expect(sent(put)).toEqual(keepOf(read));
  });

  it('keeps a need stored on the 31st, read in February, and the fixture stores nothing new', async () => {
    await storedOn31st();
    const read = await home().getNeed('insurance');
    expect(read.byDate).toMatchObject({ nextDue: '2027-02-28', everyMonths: 1, dayOfMonth: 31, repeat: 'months' });
    const before = (await home().listScheduledItems()).find((s) => s.categoryId === 'insurance');
    const put = vi.spyOn(home(), 'setNeed');
    const closed = vi.fn();
    fireEvent.click(await open(await category('insurance'), closed));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(sent(put)).toEqual(keepOf(read));
    expect((await home().listScheduledItems()).find((s) => s.categoryId === 'insurance')).toEqual(before);
  });

  it('sends the amount, mode, priority and Active with the schedule kept', async () => {
    const read = await home().getNeed('streaming');
    const put = refuseSave();
    await open(await category('streaming'));
    fireEvent.change(input('Amount'), { target: { value: '25' } });
    fireEvent.click(screen.getByRole('radio', { name: /Set aside this much every time/ }));
    fireEvent.change(select('If money is short'), { target: { value: 'critical' } });
    fireEvent.click(screen.getByRole('checkbox', { name: /Active/ }));
    await saveRefused();
    expect(sent(put)).toEqual(keepOf(read, { amountCents: 2500, mode: 'setAside', priority: 'critical' }, false));
  });
});

describe('a changed schedule is sent as months', () => {
  it('sends the date typed with no day', async () => {
    const read = await home().getNeed('phones');
    const put = refuseSave();
    await open(await category('phones'));
    fireEvent.change(input('Next due'), { target: { value: '12/01/2027' } });
    await saveRefused();
    expect(sent(put).byDate).toEqual({ scheduledItemId: read.byDate?.scheduledItemId, nextDue: '2027-01-12', repeat: 'months', everyMonths: 1, isActive: true });
  });

  it('sends a stored 31st read in February with its day when only Repeats changes', async () => {
    await storedOn31st();
    const read = await home().getNeed('insurance');
    const put = refuseSave();
    await open(await category('insurance'));
    fireEvent.change(select('Repeats'), { target: { value: 'm3' } });
    await saveRefused();
    expect(sent(put).byDate).toEqual({ scheduledItemId: read.byDate?.scheduledItemId, nextDue: '2027-02-28', repeat: 'months', everyMonths: 3, dayOfMonth: 31, isActive: true });
  });

  it('sends Custom 3 on an every-3-months read as months on its own date and day (the server finds no change)', async () => {
    const read = await home().getNeed('water');
    const put = refuseSave();
    await open(await category('water'));
    fireEvent.change(select('Repeats'), { target: { value: 'custom' } });
    fireEvent.change(input('Months apart'), { target: { value: '3' } });
    await saveRefused();
    expect(sent(put).byDate).toEqual({ scheduledItemId: read.byDate?.scheduledItemId, nextDue: '2027-02-08', repeat: 'months', everyMonths: 3, dayOfMonth: 8, isActive: true });
  });

  it('sends Custom’s months from the date in the box', async () => {
    const put = refuseSave();
    await open(await category('water'));
    fireEvent.change(select('Repeats'), { target: { value: 'custom' } });
    fireEvent.change(input('Months apart'), { target: { value: '4' } });
    await saveRefused();
    expect(sent(put).byDate).toMatchObject({ nextDue: '2027-02-08', repeat: 'months', everyMonths: 4, dayOfMonth: 8 });
  });
});

describe('a stored repeat with a weekend rule', () => {
  it('shows its own repeat as the current value, its date read-only, and is kept when left alone', async () => {
    await storedWithWeekendRule();
    const read = await home().getNeed('insurance');
    expect(read.byDate).toMatchObject({ repeat: 'keep', nextDue: '2026-12-21', baseDue: '2026-12-19', dayOfMonth: 19 });
    const put = vi.spyOn(home(), 'setNeed');
    const closed = vi.fn();
    await open(await category('insurance'), closed);
    expect(select('Repeats').value).toBe('stored');
    expect(Array.from(select('Repeats').options).map((o) => o.textContent)).toEqual(
      ['Every month, moved off the weekend', 'Does not repeat', 'Every month', 'Every 3 months', 'Every 6 months', 'Every year', 'Custom…']);
    expect(input('Next due').value).toBe('21/12/2026');
    expect(input('Next due').readOnly).toBe(true);
    expect(input('Next due').getAttribute('aria-readonly')).toBe('true');
    expect(screen.getByText('Keeps its weekend rule. Choose a repeat to change the date.')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(sent(put)).toEqual(keepOf(read));
  });

  it('starts a changed repeat from the schedule’s own date and day, and puts the stored date back when chosen again', async () => {
    await storedWithWeekendRule();
    const read = await home().getNeed('insurance');
    const put = refuseSave();
    await open(await category('insurance'));
    fireEvent.change(select('Repeats'), { target: { value: 'm1' } });
    expect(input('Next due').value).toBe('19/12/2026');
    expect(input('Next due').readOnly).toBe(false);
    await saveRefused();
    expect(sent(put).byDate).toEqual({ scheduledItemId: read.byDate?.scheduledItemId, nextDue: '2026-12-19', repeat: 'months', everyMonths: 1, dayOfMonth: 19, isActive: true });
    fireEvent.change(select('Repeats'), { target: { value: 'stored' } });
    expect(input('Next due').value).toBe('21/12/2026');
    expect(input('Next due').readOnly).toBe(true);
  });

  it('sends a moved 18th changed to every 3 months on its own date and day, saying first that the rule goes', async () => {
    // 18 September 2027 is a Saturday: the need reads Monday the 20th, its own date the 18th.
    await home().setNeed('insurance', { kind: 'byDate', amountCents: 18600, mode: 'topUp', byDate: { repeat: 'months', nextDue: '2027-09-18', everyMonths: 1 } });
    const stored = must((await home().listScheduledItems()).find((s) => s.categoryId === 'insurance'));
    await home().updateScheduledItem(stored.id, { schedule: { ...stored.schedule, weekendRule: 'nextWeekday' } });
    const read = await home().getNeed('insurance');
    expect(read.byDate).toMatchObject({ repeat: 'keep', nextDue: '2027-09-20', baseDue: '2027-09-18', dayOfMonth: 18 });
    const put = refuseSave();
    await open(await category('insurance'));
    vi.spyOn(home(), 'previewNeed').mockImplementation(() => new Promise(() => undefined));
    fireEvent.change(select('Repeats'), { target: { value: 'm3' } });
    expect(input('Next due').value).toBe('18/09/2027');
    expect(screen.getByText('Saving this drops its weekend rule.')).toBeTruthy();
    await saveRefused();
    expect(sent(put).byDate).toEqual({ scheduledItemId: read.byDate?.scheduledItemId, nextDue: '2027-09-18', repeat: 'months', everyMonths: 3, dayOfMonth: 18, isActive: true });
  });

  it('says Save drops the weekend rule as soon as the repeat changes, before any preview answers', async () => {
    await storedWithWeekendRule();
    await open(await category('insurance'));
    vi.spyOn(home(), 'previewNeed').mockImplementation(() => new Promise(() => undefined));
    expect(screen.queryByText('Saving this drops its weekend rule.')).toBeNull();
    fireEvent.change(select('Repeats'), { target: { value: 'm3' } });
    expect(screen.getByText('Saving this drops its weekend rule.')).toBeTruthy();
    // Still said with the amount box emptied or unreadable.
    fireEvent.change(input('Amount'), { target: { value: '' } });
    expect(screen.getByText('Saving this drops its weekend rule.')).toBeTruthy();
    fireEvent.change(input('Amount'), { target: { value: 'twelve' } });
    expect(screen.getByText('Saving this drops its weekend rule.')).toBeTruthy();
  });

  it('says quietly that it keeps its weekend rule while its own repeat is chosen', async () => {
    await storedWithWeekendRule();
    await open(await category('insurance'));
    expect(screen.getByText(/Keeps its weekend rule\./)).toBeTruthy();
    fireEvent.change(select('Repeats'), { target: { value: 'm1' } });
    expect(screen.queryByText(/Keeps its weekend rule\./)).toBeNull();
  });
});

describe('a stored repeat the window no longer offers', () => {
  it('shows its words first and its date read-only, and is kept with its id when left alone', async () => {
    const read = await trial().getNeed('tr-storage');
    expect(read.byDate).toMatchObject({ repeat: 'keep', stored: { offered: false, words: 'Every 2 weeks' } });
    const put = vi.spyOn(trial(), 'setNeed');
    const closed = vi.fn();
    await open(await category('tr-storage', trial()), closed, FIXTURE_SECOND_BUDGET_ID);
    expect(Array.from(select('Repeats').options).map((o) => o.textContent)).toEqual(
      ['Every 2 weeks', 'Does not repeat', 'Every month', 'Every 3 months', 'Every 6 months', 'Every year', 'Custom…']);
    expect(screen.getByText(/Weekly and fortnightly dates are no longer offered here\. Use an amount each week or fortnight\./)).toBeTruthy();
    expect(input('Next due').readOnly).toBe(true);
    expect(screen.getByText(/Choose a repeat to change the date\./)).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(sent(put)).toEqual(keepOf(read));
  });

  it('switches to months from the schedule’s own date when its Repeats changes, with no day', async () => {
    const read = await trial().getNeed('tr-storage');
    const put = vi.spyOn(trial(), 'setNeed').mockRejectedValue(new ApiError(409, CLASH));
    await open(await category('tr-storage', trial()), undefined, FIXTURE_SECOND_BUDGET_ID);
    fireEvent.change(select('Repeats'), { target: { value: 'm1' } });
    await saveRefused();
    expect(sent(put).byDate).toEqual({ scheduledItemId: read.byDate?.scheduledItemId, nextDue: read.byDate?.baseDue, repeat: 'months', everyMonths: 1, isActive: true });
  });
});

describe('the preview', () => {
  it('is asked with the body Save would send, and its dates and sentence are shown with their years', async () => {
    const read = await home().getNeed('rego');
    const preview = vi.spyOn(home(), 'previewNeed');
    await open(await category('rego'));
    await waitFor(() => expect(preview).toHaveBeenCalled());
    expect(sent(preview)).toEqual(keepOf(read));
    expect(await screen.findByText('$780.00 every year, next on Mon 3 May 2027.')).toBeTruthy();
    expect(screen.getByText('Next dates: Mon 3 May 2027 · Wed 3 May 2028 · Thu 3 May 2029 · Fri 3 May 2030')).toBeTruthy();
  });

  it('never pairs the Repeats on screen with dates answered for another, while a newer preview is out', async () => {
    await open(await category('phones'));
    expect(await screen.findByText('$65.00 on the 9th of every month, next on Sat 9 Jan 2027.')).toBeTruthy();
    vi.spyOn(home(), 'previewNeed').mockImplementation(() => new Promise(() => undefined));
    fireEvent.change(select('Repeats'), { target: { value: 'm3' } });
    expect(screen.queryByText(/every 3 months/)).toBeNull();
    expect(screen.queryByText(/Sat 9 Jan 2027/)).toBeNull();
    expect(screen.getByText('Checking the dates…')).toBeTruthy();
    await settle();
    expect(screen.queryByText(/every 3 months/)).toBeNull();
    expect(screen.getByText('Checking the dates…')).toBeTruthy();
  });

  it('says a kept repeat the window no longer offers in the server’s words', async () => {
    await open(await category('tr-storage', trial()), undefined, FIXTURE_SECOND_BUDGET_ID);
    expect(await screen.findByText('$95.00 every 2 weeks, next on Fri 18 Dec 2026.')).toBeTruthy();
  });

  it('shows the dates with no $0.00 sentence while the amount cannot be read', async () => {
    await open(await category('rego'));
    await screen.findByText('$780.00 every year, next on Mon 3 May 2027.');
    fireEvent.change(input('Amount'), { target: { value: '' } });
    expect(await screen.findByText('Next dates: Mon 3 May 2027 · Wed 3 May 2028 · Thu 3 May 2029 · Fri 3 May 2030')).toBeTruthy();
    await settle();
    expect(screen.queryByText(/\$0\.00/)).toBeNull();
  });

  it('formats the sentence from the server’s answer alone: its amount, repeat, days after, weekend rule and first date', async () => {
    vi.spyOn(home(), 'previewNeed').mockResolvedValue({
      nextDates: ['2027-01-11', '2027-04-12'], schedule: null, rebuilds: false, dropsWeekendRule: false, dropsDaysAfter: false, coversLoan: null,
      amountCents: 1234, repeats: { everyMonths: 3, dayOfMonth: 9, words: null, weekendRule: 'nextWeekday', daysAfter: 2, saveFrom: null },
    });
    await open(await category('phones'));
    expect(await screen.findByText('$12.34 every 3 months on the 9th, 2 days after, moved to the Monday after a weekend, next on Mon 11 Jan 2027.')).toBeTruthy();
  });

  it('formats a repeat the window does not offer from the answer’s words', async () => {
    vi.spyOn(home(), 'previewNeed').mockResolvedValue({
      nextDates: ['2027-01-28'], schedule: null, rebuilds: false, dropsWeekendRule: false, dropsDaysAfter: false, coversLoan: null,
      amountCents: 1234, repeats: { everyMonths: null, dayOfMonth: null, words: 'Last day of the month', weekendRule: 'previousWeekday', daysAfter: -3, saveFrom: null },
    });
    await open(await category('phones'));
    expect(await screen.findByText('$12.34 on the last day of the month, 3 days before, moved to the Friday before a weekend, next on Thu 28 Jan 2027.')).toBeTruthy();
  });

  it('says it is checking while the answer for a changed amount is out, never the old answer beside the new amount', async () => {
    await open(await category('rego'));
    await screen.findByText('$780.00 every year, next on Mon 3 May 2027.');
    vi.spyOn(home(), 'previewNeed').mockImplementation(() => new Promise(() => undefined));
    fireEvent.change(input('Amount'), { target: { value: '800' } });
    expect(screen.queryByText(/every year/)).toBeNull();
    expect(screen.getByText('Checking the dates…')).toBeTruthy();
  });

  it('takes the day of the month in the sentence from the preview', async () => {
    await open(await category('phones'));
    expect(await screen.findByText('$65.00 on the 9th of every month, next on Sat 9 Jan 2027.')).toBeTruthy();
  });

  it('never shows a refusal about one amount beside a corrected amount while the corrected body is being checked', async () => {
    await open(await category('rego'));
    await screen.findByText('$780.00 every year, next on Mon 3 May 2027.');
    fireEvent.change(input('Amount'), { target: { value: '99999999999' } });
    expect(await screen.findByText('The amount is larger than the app can hold.')).toBeTruthy();
    // The corrected amount's answer is held: until it comes, the window says it is checking, never the old refusal.
    vi.spyOn(home(), 'previewNeed').mockImplementation(() => new Promise(() => undefined));
    fireEvent.change(input('Amount'), { target: { value: '800' } });
    expect(screen.queryByText('The amount is larger than the app can hold.')).toBeNull();
    expect(screen.getByText('Checking the dates…')).toBeTruthy();
  });

  it('shows the server’s refusal where the sentence would be, and typing goes on', async () => {
    const preview = vi.spyOn(home(), 'previewNeed').mockRejectedValue(new ApiError(400, 'Months apart must be from 1 to 120.', null, 'need_invalid'));
    await open(await category('water'));
    fireEvent.change(select('Repeats'), { target: { value: 'custom' } });
    fireEvent.change(input('Months apart'), { target: { value: '0' } });
    expect(await screen.findByText('Months apart must be from 1 to 120.')).toBeTruthy();
    fireEvent.change(input('Months apart'), { target: { value: '4' } });
    expect(input('Months apart').value).toBe('4');
    await waitFor(() => expect(sent(preview, preview.mock.calls.length - 1)).toMatchObject({ byDate: { everyMonths: 4, repeat: 'months' } }));
  });
});

describe('Save sends one PUT', () => {
  it('closes and says so on the server’s yes without waiting for the page to refresh', async () => {
    const c = await category('phones');
    const closed = vi.fn();
    // The page behind reads the categories; after the write its refresh never answers.
    let reads = 0;
    const original = home().listCategories.bind(home());
    vi.spyOn(home(), 'listCategories').mockImplementation(() => (++reads > 1 ? new Promise(() => undefined) : original()));
    function Behind() {
      useQuery({ queryKey: keys.categories(FIXTURE_BUDGET_ID), queryFn: () => home().listCategories() });
      return null;
    }
    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <ToastProvider>
          <Behind />
          <NeedDialog budgetId={FIXTURE_BUDGET_ID} category={c} onClose={closed} />
        </ToastProvider>
      </QueryClientProvider>,
    );
    await waitFor(() => expect(reads).toBe(1));
    fireEvent.click(await screen.findByRole('button', { name: 'Save' }));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(reads).toBe(2);
    expect(await screen.findByText('Phones: saved')).toBeTruthy();
  });

  it('keeps the window on a click of the veil while the PUT is out', async () => {
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    const original = home().setNeed.bind(home());
    vi.spyOn(home(), 'setNeed').mockImplementation(async (id, body) => { await held; return original(id, body); });
    const closed = vi.fn();
    fireEvent.click(await open(await category('household'), closed));
    fireEvent.mouseDown(must(document.querySelector('.veil')));
    await settle();
    expect(closed).not.toHaveBeenCalled();
    release();
    await waitFor(() => expect(closed).toHaveBeenCalledTimes(1));
  });

  it('sends nothing and says why when the date or Custom’s months cannot be read', async () => {
    const put = vi.spyOn(home(), 'setNeed');
    await open(await category('water'));
    fireEvent.change(input('Next due'), { target: { value: 'soon' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Enter the date as dd/mm/yyyy.', { selector: '.err' })).toBeTruthy();
    fireEvent.change(input('Next due'), { target: { value: '08/02/2027' } });
    fireEvent.change(select('Repeats'), { target: { value: 'custom' } });
    fireEvent.change(input('Months apart'), { target: { value: '' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Enter how many months apart, such as 2.', { selector: '.err' })).toBeTruthy();
    await settle();
    expect(put).not.toHaveBeenCalled();
  });

  it('says before Save that it removes a stored need by a date, from the read', async () => {
    await open(await category('rego'));
    expect(screen.queryByText(/Saving this removes the amount by a date/)).toBeNull();
    fireEvent.change(select('Needed'), { target: { value: 'monthly' } });
    expect(screen.getByText('Saving this removes the amount by a date (every year on the 3rd, next Mon 3 May 2027).')).toBeTruthy();
    fireEvent.change(select('Needed'), { target: { value: 'none' } });
    expect(screen.getByText('Saving this removes the amount by a date (every year on the 3rd, next Mon 3 May 2027).')).toBeTruthy();
    fireEvent.change(select('Needed'), { target: { value: 'byDate' } });
    expect(screen.queryByText(/Saving this removes the amount by a date/)).toBeNull();
  });

  it('saves Nothing where the category may hold no need, saying first what it removes', async () => {
    const original = trial().getNeed.bind(trial());
    vi.spyOn(trial(), 'getNeed').mockImplementation(async (id) => ({ ...(await original(id)), mayHold: false, mayHoldCode: 'need_on_parent', mayHoldDetail: 'Words from the read.' }));
    const put = vi.spyOn(trial(), 'setNeed');
    const closed = vi.fn();
    await open(await category('tr-storage', trial()), closed, FIXTURE_SECOND_BUDGET_ID);
    expect(screen.getByText('Saving this removes the amount by a date (Every 2 weeks, next Fri 18 Dec 2026).')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(sent(put)).toEqual({ kind: 'none', amountCents: 0, mode: 'topUp', byDate: null, revision: expect.any(String) });
  });

  it('keeps the form, the typed values and the server’s words after a refusal, and sends nothing more', async () => {
    const put = refuseSave();
    const read = vi.spyOn(home(), 'getNeed');
    await open(await category('insurance'));
    fireEvent.change(input('Amount'), { target: { value: '190' } });
    await saveRefused();
    await settle();
    expect(put).toHaveBeenCalledTimes(1);
    expect(read).toHaveBeenCalledTimes(1);
    expect(input('Amount').value).toBe('190');
    expect(screen.getByRole('dialog', { name: 'What Home and car insurance needs' })).toBeTruthy();
  });

  it('shows a refusal’s words as the server sent them', async () => {
    vi.spyOn(home(), 'setNeed').mockRejectedValue(new ApiError(400, 'The date must be between 1 January 1900 and 31 December 2999.', null, 'need_invalid'));
    await open(await category('holiday'));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('The date must be between 1 January 1900 and 31 December 2999.')).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Read it again' })).toBeNull();
  });

  it('sends once for a double press and nothing for a held Enter', async () => {
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    const original = home().setNeed.bind(home());
    const put = vi.spyOn(home(), 'setNeed').mockImplementation(async (id, body) => { await held; return original(id, body); });
    const closed = vi.fn();
    const save = await open(await category('household'), closed);
    expect(fireEvent.keyDown(input('Amount'), { key: 'Enter', repeat: true })).toBe(false);
    await settle();
    expect(put).not.toHaveBeenCalled();
    act(() => { fireEvent.click(save); fireEvent.click(save); });
    release();
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(put).toHaveBeenCalledTimes(1);
  });

  it('keeps the window while the PUT is out: Cancel and Escape do nothing until the answer', async () => {
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    const original = home().setNeed.bind(home());
    vi.spyOn(home(), 'setNeed').mockImplementation(async (id, body) => { await held; return original(id, body); });
    const closed = vi.fn();
    fireEvent.click(await open(await category('household'), closed));
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    fireEvent.keyDown(input('Amount'), { key: 'Escape' });
    await settle();
    expect(closed).not.toHaveBeenCalled();
    release();
    await waitFor(() => expect(closed).toHaveBeenCalledTimes(1));
  });

  it('saves on Enter in a box', async () => {
    const put = vi.spyOn(home(), 'setNeed');
    const closed = vi.fn();
    await open(await category('holiday'), closed);
    expect(fireEvent.keyDown(input('Amount'), { key: 'Enter' })).toBe(false);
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
    expect(sent(put)).toEqual({
      kind: 'byDate', amountCents: 40000, mode: 'topUp', priority: 'important', byDate: { nextDue: '2027-01-15', repeat: 'months', everyMonths: 1, isActive: true },
      revision: expect.any(String),
    });
    cleanup();
    await open(await category('groceries'), closed);
    expect(select('Needed').value).toBe('byDate');
    fireEvent.change(select('Needed'), { target: { value: 'none' } });
    expect(screen.queryByLabelText('Amount')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(closed).toHaveBeenCalledTimes(2));
    expect(put).toHaveBeenCalledTimes(2);
    expect(sent(put, 1)).toEqual({ kind: 'none', amountCents: 0, mode: 'topUp', byDate: null, revision: expect.any(String) });

    expect((await home().getNeed('groceries')).kind).toBe('none');
  });

  it('offers Read it again when the need by a date was changed elsewhere, and rebuilds the form from the new read only then', async () => {
    await open(await category('gas'));
    // Changed elsewhere after the window read it.
    await home().setNeed('gas', { kind: 'monthly', amountCents: 5000, mode: 'topUp' });
    fireEvent.change(input('Amount'), { target: { value: '170' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByRole('button', { name: 'Read it again' })).toBeTruthy();
    expect(input('Amount').value).toBe('170');
    fireEvent.click(screen.getByRole('button', { name: 'Read it again' }));
    await waitFor(() => expect(select('Needed').value).toBe('monthly'));
    expect(input('Amount').value).toBe('50.00');
  });

  it('refuses an edited Save from a window read before another tab changed the need, and says to read it again', async () => {
    await home().setNeed('groceries', { kind: 'weekly', amountCents: 20000, mode: 'topUp' });
    const read = await home().getNeed('groceries');
    await open(await category('groceries'));
    // Another tab changes the amount after this window read it.
    await home().setNeed('groceries', { kind: 'weekly', amountCents: 25000, mode: 'topUp' });
    const put = vi.spyOn(home(), 'setNeed');
    fireEvent.change(input('Amount'), { target: { value: '210' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText(/^Groceries's need was changed after this window read it\. Read the need again before saving\.$/)).toBeTruthy();
    // The read's stamp went with the body; the other tab's amount stands.
    expect(sent(put)).toMatchObject({ revision: read.revision });
    expect((await home().getNeed('groceries')).amountCents).toBe(25000);
    fireEvent.click(screen.getByRole('button', { name: 'Read it again' }));
    await waitFor(() => expect(input('Amount').value).toBe('250.00'));
  });

  it('says a need it could not read, and starts on Nothing so it can be set again', async () => {
    const original = home().getNeed.bind(home());
    vi.spyOn(home(), 'getNeed').mockImplementation(async (id) => ({ ...(await original(id)), kind: 'none', amountCents: 0, byDate: null, unreadable: true }));
    await open(await category('groceries'));
    expect(within(screen.getByRole('dialog')).getByText('This need could not be read; set it again.')).toBeTruthy();
    expect(select('Needed').value).toBe('none');
    expect(Array.from(select('Needed').options).map((o) => o.value)).toEqual(['none', 'weekly', 'fortnightly', 'monthly', 'byDate']);
    // An unedited Save would remove it: the window says so before Save, from the read and the form.
    expect(screen.getByText('Saving Nothing removes the need that could not be read.')).toBeTruthy();
    fireEvent.change(select('Needed'), { target: { value: 'weekly' } });
    expect(screen.queryByText('Saving Nothing removes the need that could not be read.')).toBeNull();
  });

  it('refuses a Save from a window read before the priority was changed elsewhere', async () => {
    await home().setNeed('groceries', { kind: 'weekly', amountCents: 20000, mode: 'topUp', priority: 'important' });
    await open(await category('groceries'));
    await home().updateCategory('groceries', { priority: 'critical' });
    fireEvent.change(input('Amount'), { target: { value: '210' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByRole('button', { name: 'Read it again' })).toBeTruthy();
    expect((await home().getNeed('groceries')).priority).toBe('critical');
  });

  it('shows the read’s own words above the form and offers only Nothing where the category may hold no need', async () => {
    const original = home().getNeed.bind(home());
    vi.spyOn(home(), 'getNeed').mockImplementation(async (id) => ({ ...(await original(id)), mayHold: false, mayHoldCode: 'need_on_parent', mayHoldDetail: 'Words from the read.' }));
    await open(await category('holiday'));
    expect(within(screen.getByRole('dialog')).getByText('Words from the read.')).toBeTruthy();
    expect(Array.from(select('Needed').options).map((o) => o.textContent)).toEqual(['Nothing']);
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
  /** The warning on the server's word that the need asks for less over a year than the loan's repayments. */
  const SHORT = "Over a year this asks for less than the loan's repayments of $3,200.00 a month.";
  const followsLoan = () => home().setNeed('homeloan', {
    kind: 'byDate', amountCents: 320000, mode: 'topUp', priority: 'critical', byDate: { repeat: 'months', nextDue: '2026-12-21', everyMonths: 1 },
  });

  it('keeps an unedited repayment by a date with no warning, and reads no account list', async () => {
    await followsLoan();
    const read = await home().getNeed('homeloan');
    expect(read.loan).toMatchObject({ isRepayment: true, followsLoan: true, repaymentCents: 320000, frequency: 'monthly', amountFollows: true, scheduleFollows: true });
    const put = vi.spyOn(home(), 'setNeed');
    const accounts = vi.spyOn(home(), 'listAccounts');
    const closed = vi.fn();
    fireEvent.click(await open(await category('homeloan'), closed));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(sent(put)).toEqual(keepOf(read));
    expect(accounts).not.toHaveBeenCalled();
  });

  /** Waits until the debounced preview has answered for the amount typed, so Save decides at once on its word. */
  async function answeredFor(preview: { mock: { calls: unknown[][]; results: { value: unknown }[] } }, amountCents: number) {
    await waitFor(() => expect(preview.mock.calls.some((c) => (c[1] as NeedWrite).amountCents === amountCents)).toBe(true));
    await act(async () => { await preview.mock.results.at(-1)?.value; });
  }

  it('never takes a press aimed at Save as the confirm: Save again shows the same warning, and only the warning’s own Save anyway saves', async () => {
    await followsLoan();
    const put = vi.spyOn(home(), 'setNeed');
    const closed = vi.fn();
    await open(await category('homeloan'), closed);
    const preview = vi.spyOn(home(), 'previewNeed');
    fireEvent.change(input('Amount'), { target: { value: '3000' } });
    await answeredFor(preview, 300000);
    const save = screen.getByRole('button', { name: 'Save' });
    fireEvent.click(save, { detail: 1 });
    expect(screen.getByText(SHORT)).toBeTruthy();
    // A double-click's second click, and a later deliberate press, both land on Save: neither confirms.
    fireEvent.click(screen.getByRole('button', { name: 'Save' }), { detail: 2 });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }), { detail: 1 });
    expect(put).not.toHaveBeenCalled();
    expect(screen.getByText(SHORT)).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Save anyway' }));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(put).toHaveBeenCalledTimes(1);
  });

  it('shows the warning below the buttons, so nothing above Save moves when it appears', async () => {
    await followsLoan();
    await open(await category('homeloan'));
    fireEvent.change(input('Amount'), { target: { value: '3000' } });
    const save = screen.getByRole('button', { name: 'Save' });
    fireEvent.click(save);
    const warning = must((await screen.findByText(SHORT)).closest('.warnbox'));
    expect(save.compareDocumentPosition(warning) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(within(warning as HTMLElement).getByRole('button', { name: 'Save anyway' })).toBeTruthy();
  });

  it('clears an earlier refusal when Save anyway is pressed again', async () => {
    await followsLoan();
    const put = vi.spyOn(home(), 'setNeed').mockRejectedValueOnce(new ApiError(409, CLASH)).mockImplementation(() => new Promise(() => undefined));
    await open(await category('homeloan'));
    fireEvent.change(input('Amount'), { target: { value: '3000' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Save anyway' }));
    expect(await screen.findByText(CLASH)).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Save anyway' }));
    expect(put).toHaveBeenCalledTimes(2);
    expect(screen.queryByText(CLASH)).toBeNull();
  });

  it('takes the warning and its Save anyway away when the form is edited', async () => {
    await followsLoan();
    await open(await category('homeloan'));
    fireEvent.change(input('Amount'), { target: { value: '3000' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText(SHORT)).toBeTruthy();
    fireEvent.change(input('Amount'), { target: { value: '3100' } });
    expect(screen.queryByText(SHORT)).toBeNull();
    expect(screen.queryByRole('button', { name: 'Save anyway' })).toBeNull();
    expect(screen.getByRole('button', { name: 'Save' })).toBeTruthy();
  });

  it('takes no held Enter or Space on Save or on the warning’s Save anyway', async () => {
    await followsLoan();
    const put = vi.spyOn(home(), 'setNeed');
    await open(await category('homeloan'));
    fireEvent.change(input('Amount'), { target: { value: '3000' } });
    const save = screen.getByRole('button', { name: 'Save' });
    // A button's click fires again on key repeat: the repeat is refused on the button's own keydown.
    expect(fireEvent.keyDown(save, { key: 'Enter', repeat: true })).toBe(false);
    expect(fireEvent.keyDown(save, { key: ' ', repeat: true })).toBe(false);
    expect(fireEvent.keyDown(save, { key: 'Enter' })).toBe(true);
    fireEvent.click(save);
    const anyway = await screen.findByRole('button', { name: 'Save anyway' });
    expect(fireEvent.keyDown(anyway, { key: 'Enter', repeat: true })).toBe(false);
    expect(fireEvent.keyDown(anyway, { key: ' ', repeat: true })).toBe(false);
    expect(put).not.toHaveBeenCalled();
  });

  it('warns before lowering the repayment or moving it to a schedule whose yearly total falls short, then saves on Save anyway', async () => {
    await followsLoan();
    const put = vi.spyOn(home(), 'setNeed');
    const closed = vi.fn();
    await open(await category('homeloan'), closed);
    fireEvent.change(input('Amount'), { target: { value: '3000' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText(SHORT)).toBeTruthy();
    expect(put).not.toHaveBeenCalled();
    // 3,200.00 every 3 months is 12,800.00 a year, short of the loan's 38,400.00: the server says so, as a new question.
    fireEvent.change(input('Amount'), { target: { value: '3200' } });
    fireEvent.change(select('Repeats'), { target: { value: 'm3' } });
    expect(screen.queryByText(SHORT)).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText(SHORT)).toBeTruthy();
    expect(put).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: 'Save anyway' }));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(put).toHaveBeenCalledTimes(1);
  });

  it('asks nothing when a different schedule’s yearly total still covers the repayments, by the server’s word', async () => {
    await followsLoan();
    const put = vi.spyOn(home(), 'setNeed');
    const preview = vi.spyOn(home(), 'previewNeed');
    const closed = vi.fn();
    await open(await category('homeloan'), closed);
    // 9,600.00 every 3 months is 38,400.00 a year, the loan's own yearly total.
    fireEvent.change(input('Amount'), { target: { value: '9600' } });
    fireEvent.change(select('Repeats'), { target: { value: 'm3' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(closed).toHaveBeenCalled());
    expect(put).toHaveBeenCalledTimes(1);
    expect(screen.queryByText(SHORT)).toBeNull();
    // The word came from a preview of exactly the body saved.
    expect(preview.mock.calls.some((c) => JSON.stringify(c[1]) === JSON.stringify(sent(put)))).toBe(true);
  });

  it('asks the server about the body being saved when its answer has not come yet, and warns on its word', async () => {
    await followsLoan();
    const put = vi.spyOn(home(), 'setNeed');
    await open(await category('homeloan'));
    fireEvent.change(input('Amount'), { target: { value: '3000' } });
    // Pressed before the debounced preview could answer.
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText(SHORT)).toBeTruthy();
    expect(put).not.toHaveBeenCalled();
  });
});

describe('Spending or Savings (owner, 27 December 2026; SPEC 4.46)', () => {
  const side = (name: string) => within(screen.getByRole('group', { name: 'For' })).getByRole('button', { name });

  it('a savings category opens on Savings, asking only how much and how often, and an unedited Save changes nothing', async () => {
    const before = await home().getNeed('buffer');
    const put = vi.spyOn(home(), 'setNeed');
    await open(await category('buffer'));
    expect(screen.getByRole('dialog', { name: 'What Rainy day saves' })).toBeTruthy();
    expect(side('Savings').getAttribute('aria-pressed')).toBe('true');
    expect(input('Save').value).toBe('200.00');
    expect([...select('How often').options].map((o) => o.textContent)).toEqual(['Each week', 'Each fortnight', 'Each month', 'No set amount']);
    for (const gone of ['Needed', 'Amount']) expect(screen.queryByLabelText(gone)).toBeNull();
    expect([...select('If money is short').options].map((o) => [o.textContent, o.selected])).toEqual([['Critical: put it away first', false], ['Flexible: put in what is left', true]]);
    expect(screen.getByText('A goal, never short. Funded only when you choose.')).toBeTruthy();
    expect(screen.queryAllByRole('radio')).toHaveLength(0);
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(put).toHaveBeenCalledTimes(1));
    expect(await home().getNeed('buffer')).toEqual(before);
  });

  it('a category becomes savings with one write, which closes the window; back on Spending the form is as it was', async () => {
    const put = vi.spyOn(home(), 'setNeed');
    const onClose = vi.fn();
    await open(await category('groceries'), onClose);
    const was = input('Amount').value;
    fireEvent.click(side('Savings'));
    fireEvent.change(input('Save'), { target: { value: '55' } });
    fireEvent.click(side('Spending'));
    expect(input('Amount').value).toBe(was);
    fireEvent.click(side('Savings'));
    expect(input('Save').value).toBe('55');
    fireEvent.change(select('How often'), { target: { value: 'fortnightly' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(onClose).toHaveBeenCalled());
    expect(put).toHaveBeenCalledTimes(1);
    expect(sent(put)).toMatchObject({ kind: 'fortnightly', amountCents: 5500, mode: 'setAside', priority: 'savings', byDate: null });
  });

  it('Critical is one choice, says what it does, and is saved', async () => {
    const put = vi.spyOn(home(), 'setNeed');
    await open(await category('buffer'));
    fireEvent.change(select('If money is short'), { target: { value: 'criticalSavings' } });
    expect(screen.getByText('Funded right after critical spending. The balance builds and never lowers the amount.')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(put).toHaveBeenCalled());
    expect(sent(put)).toMatchObject({ kind: 'monthly', amountCents: 20000, mode: 'setAside', priority: 'criticalSavings' });
  });

  it('no set amount takes the amount box away and keeps the category savings', async () => {
    const put = vi.spyOn(home(), 'setNeed');
    await open(await category('buffer'));
    fireEvent.change(select('How often'), { target: { value: 'none' } });
    expect(screen.queryByLabelText('Save')).toBeNull();
    // With no amount there is nothing to be critical about.
    expect(screen.queryByLabelText('If money is short')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(put).toHaveBeenCalled());
    expect(sent(put)).toMatchObject({ kind: 'none', priority: 'savings' });
  });

  it('is not asked of a loan’s repayment, a card’s payment category or the monthly buffer, which are never savings here', async () => {
    for (const id of ['homeloan', 'cardpay', 'monthly-buffer']) {
      await open(await category(id));
      expect(screen.queryByRole('group', { name: 'For' }), id).toBeNull();
      cleanup();
    }
  });

  it('says before Save that a need by a date is removed when the category becomes savings', async () => {
    await open(await category('insurance'));
    expect(screen.queryByText(/^Saving this removes the amount by a date/)).toBeNull();
    fireEvent.click(side('Savings'));
    expect(screen.getByText(/^Saving this removes the amount by a date/)).toBeTruthy();
  });
});
