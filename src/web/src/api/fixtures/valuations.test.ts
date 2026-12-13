import { describe, expect, it } from 'vitest';
import { createFixtureApi, FIXTURE_BUDGET_ID } from '.';
import { annualRateBp } from './growth';
import { AFTER_TODAY_TEXT, BELOW_NOTHING_TEXT, ONLY_VALUATION_TEXT, VALUATION_BELOW_ZERO, VALUATION_DATE_AFTER_TODAY, VALUATION_DATE_TAKEN } from './valuations';

/** The server's valuation files, read from disk (Node's types are not in the client's build). */
async function serverSource(): Promise<string> {
  const nodeFs = 'node:fs';
  const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
  const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
  return [`${cwd}/../Api/Valuations/ValuationsFeature.cs`, `${cwd}/../Api/Accounts/AccountService.cs`, `${cwd}/../Api/Infrastructure/AmountBounds.cs`, `${cwd}/../Api/Accounts/DateBounds.cs`]
    .map((p) => fs.readFileSync(p, 'utf8')).join(' ');
}

describe('the fixtures’ valuation words', () => {
  it('are copied from the server’s own source', async () => {
    const source = await serverSource();
    for (const words of [AFTER_TODAY_TEXT, BELOW_NOTHING_TEXT, ONLY_VALUATION_TEXT, 'There is no valuation with id {id}.',
      'There is already a valuation on {date.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}. Edit that one instead.',
      'date is required.', 'amountCents is required.', 'date cannot be empty.', 'amountCents cannot be empty.', 'is beyond the largest amount the app can hold.']) {
      expect(source, words).toContain(`${words}"`);
    }
    for (const subject of ['"The value"', '"The opening figure"', `"${VALUATION_DATE_TAKEN}"`, `"${VALUATION_DATE_AFTER_TODAY}"`, `"${VALUATION_BELOW_ZERO}"`]) expect(source).toContain(subject);
    // DateBounds.Check's words, which the fixtures fill with the field and the bounds.
    expect(source).toContain('$"{field} must be between {Min:yyyy-MM-dd} and {Max:yyyy-MM-dd}."');
    expect(source).toContain('new(1900, 1, 1)');
    expect(source).toContain('new(2999, 12, 31)');
  });
});

// A tracking account's history (docs/SPEC.md 4.29) as the invented server answers it: every field the real one answers, worked
// out by the server's rules, and its refusals in its status, code and words (ValuationService, AccountService).
const home = () => createFixtureApi({ signedIn: true }).forBudget(FIXTURE_BUDGET_ID);

const AFTER_TODAY = 'A valuation cannot be dated after today.';
const BELOW_NOTHING = 'A value cannot be below $0.00.';
/** The codes the page marks a box by (SPEC 4.29); every other refusal here has none. */
const CODES: Record<string, string> = { [AFTER_TODAY]: 'valuation_date_after_today', [BELOW_NOTHING]: 'valuation_below_zero' };

describe('the valuations read', () => {
  it('answers the home’s history newest first, each with its change and growth from the one before', async () => {
    const h = await home().getValuations('home');
    expect(h.valuations.map((v) => [v.date, v.amountCents, v.changeCents])).toEqual([
      ['2026-09-30', 78_000_000, 1_800_000],
      ['2026-03-31', 76_200_000, 1_200_000],
      ['2025-12-31', 75_000_000, 1_200_000],
      ['2024-06-30', 73_800_000, 2_600_000],
      ['2022-06-30', 71_200_000, 7_200_000],
      ['2020-06-30', 64_000_000, 3_000_000],
      ['2018-05-14', 61_000_000, null],
    ]);
    const growth = h.valuations.map((v) => v.growthBp);
    expect(growth.at(-1)).toBeNull();
    h.valuations.slice(0, -1).forEach((v, i) => {
      const older = h.valuations[i + 1];
      expect(v.growthBp).toBe(older ? annualRateBp(older.amountCents, v.amountCents, older.date, v.date) : null);
    });
    expect(h.valuations[0]?.growthBp).toBe(annualRateBp(76_200_000, 78_000_000, '2026-03-31', '2026-09-30'));
  });

  it('answers the value today, a year ago and the growth since the first valuation', async () => {
    const h = await home().getValuations('home');
    expect({ ...h, valuations: undefined }).toEqual({
      valueCents: 78_000_000, latestDate: '2026-09-30',
      yearAgo: { date: '2025-12-10', valueCents: 73_800_000 }, yearChangeCents: 4_200_000,
      growthBp: 298, growthSince: '2018-05-14', valuations: undefined,
    });
  });

  it('keeps the side panel’s value the latest valuation', async () => {
    const api = home();
    const balance = async (id: string) => (await api.listAccounts()).find((a) => a.id === id)?.balanceCents;
    expect(await balance('home')).toBe(78_000_000);
    expect(await balance('super-a')).toBe(8_420_000);
    expect(await balance('super-j')).toBe(6_175_000);
  });

  it('a single valuation has no growth and nothing a year ago when it is newer than that', async () => {
    const api = home();
    const made = await api.createAccount({ name: 'Shares', group: 'tracking', trackingKind: 'investment', asAt: '2026-06-01', openingCents: 500_000 });
    const h = await api.getValuations(made.id);
    expect(h).toMatchObject({ valueCents: 500_000, latestDate: '2026-06-01', yearAgo: null, yearChangeCents: null, growthBp: null, growthSince: null });
    expect(h.valuations).toEqual([{ id: expect.any(String) as string, date: '2026-06-01', amountCents: 500_000, changeCents: null, growthBp: null }]);
  });

  it('refuses an account that is not a tracking account, as before', async () => {
    await expect(home().getValuations('everyday')).rejects.toMatchObject({ status: 409, message: 'Everyday is not a tracking account. Only tracking accounts hold valuations.' });
  });
});

describe('adding and editing a valuation', () => {
  it('edits one in place: a field left out stays as stored', async () => {
    const api = home();
    const before = await api.getValuations('home');
    const latest = before.valuations[0];
    if (!latest) throw new Error('missing');
    const edited = await api.editValuation(latest.id, { amountCents: 79_000_000 });
    expect(edited).toEqual({ id: latest.id, date: '2026-09-30', amountCents: 79_000_000 });
    const moved = await api.editValuation(latest.id, { date: '2026-10-15' });
    expect(moved).toEqual({ id: latest.id, date: '2026-10-15', amountCents: 79_000_000 });
    const after = await api.getValuations('home');
    expect(after).toMatchObject({ valueCents: 79_000_000, latestDate: '2026-10-15' });
    expect((await api.listAccounts()).find((a) => a.id === 'home')?.balanceCents).toBe(79_000_000);
  });

  it('one valuation a day: an add or a move onto a date that has one is refused with the date in its words', async () => {
    const api = home();
    await expect(api.addValuation('home', { date: '2026-03-31', amountCents: 1 }))
      .rejects.toMatchObject({ status: 409, code: 'valuation_date_taken', message: 'There is already a valuation on 31 Mar 2026. Edit that one instead.' });
    const latest = (await api.getValuations('home')).valuations[0];
    if (!latest) throw new Error('missing');
    await expect(api.editValuation(latest.id, { date: '2025-12-31' }))
      .rejects.toMatchObject({ status: 409, code: 'valuation_date_taken', message: 'There is already a valuation on 31 Dec 2025. Edit that one instead.' });
    // Keeping its own date is no clash.
    await expect(api.editValuation(latest.id, { date: '2026-09-30', amountCents: 1 })).resolves.toMatchObject({ amountCents: 1 });
    expect((await api.getValuations('home')).valuations).toHaveLength(7);
  });

  it.each([
    ['dated after today', { date: '2026-12-11', amountCents: 100 }, AFTER_TODAY],
    ['below $0.00', { date: '2026-12-01', amountCents: -1 }, BELOW_NOTHING],
    ['beyond the largest amount', { date: '2026-12-01', amountCents: 1_000_000_000_001 }, 'The value is beyond the largest amount the app can hold.'],
    ['outside the dates the app holds', { date: '1899-12-31', amountCents: 100 }, 'date must be between 1900-01-01 and 2999-12-31.'],
  ])('refuses an add %s, in the server’s words, and adds nothing', async (_, body, words) => {
    const api = home();
    await expect(api.addValuation('home', body)).rejects.toMatchObject({ status: 400, message: words, code: CODES[words] ?? null });
    expect((await api.getValuations('home')).valuations).toHaveLength(7);
  });

  it.each([
    ['dated after today', { date: '2026-12-11' }, AFTER_TODAY],
    ['below $0.00', { amountCents: -1 }, BELOW_NOTHING],
    ['emptied date', { date: null }, 'date cannot be empty.'],
    ['emptied value', { amountCents: null }, 'amountCents cannot be empty.'],
  ])('refuses an edit %s, in the server’s words, and changes nothing', async (_, body, words) => {
    const api = home();
    const latest = (await api.getValuations('home')).valuations[0];
    if (!latest) throw new Error('missing');
    await expect(api.editValuation(latest.id, body as never)).rejects.toMatchObject({ status: 400, message: words, code: CODES[words] ?? null });
    expect((await api.getValuations('home')).valuations[0]).toEqual(latest);
  });

  it('an edit of a valuation that is not there is 404 in the server’s words', async () => {
    await expect(home().editValuation('gone', { amountCents: 1 })).rejects.toMatchObject({ status: 404, message: 'There is no valuation with id gone.' });
  });

  it('never deletes the last valuation', async () => {
    const api = home();
    const made = await api.createAccount({ name: 'Car', group: 'tracking', trackingKind: 'other', asAt: '2026-06-01', openingCents: 500_000 });
    const [only] = (await api.getValuations(made.id)).valuations;
    if (!only) throw new Error('missing');
    await expect(api.deleteValuation(only.id))
      .rejects.toMatchObject({ status: 409, message: "This is the account's only valuation, and its value comes from it. Add another before deleting this one." });
  });
});

describe('a new tracking account’s first valuation', () => {
  it.each([
    ['dated after today', { asAt: '2026-12-11', openingCents: 100 }, AFTER_TODAY],
    ['below $0.00', { asAt: '2026-12-01', openingCents: -100 }, BELOW_NOTHING],
    ['beyond the largest amount', { asAt: '2026-12-01', openingCents: 1_000_000_000_001 }, 'The opening figure is beyond the largest amount the app can hold.'],
  ])('is refused %s, as a valuation is, and no account is made', async (_, body, words) => {
    const api = home();
    const count = (await api.listAccounts()).length;
    await expect(api.createAccount({ name: 'Boat', group: 'tracking', trackingKind: 'other', ...body })).rejects.toMatchObject({ status: 400, message: words, code: CODES[words] ?? null });
    expect((await api.listAccounts()).length).toBe(count);
  });
});
