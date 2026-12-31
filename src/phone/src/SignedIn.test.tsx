import { AppState, BackHandler, StyleSheet } from 'react-native';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react-native';
import { ApiError, type Api, type BudgetApi } from '../../web/src/api/api';
import { createFixtureApi, type FixtureOptions } from '../../web/src/api/fixtures';
import type { BudgetMonth, Me } from '../../web/src/api/types';
import { findCategory, leaves } from '../../web/src/budget/logic';
import { formatMoney } from '../../web/src/money';
import { missing, watched } from './contractWatch';
import { SignedIn } from './SignedIn';
import * as session from './session';

// The website's invented server: the same rules, figures and words as the real one's (its own tests compare them).
jest.mock('./session', () => ({ ...jest.requireActual<object>('./refused'), apiFor: jest.fn(), lastBudget: jest.fn(async () => null), rememberBudget: jest.fn(async () => undefined) }));
jest.mock('react-native-safe-area-context', () => ({ SafeAreaProvider: ({ children }: { children: React.ReactNode }) => children, useSafeAreaInsets: () => ({ top: 0, right: 0, bottom: 0, left: 0 }) }));

const MONTH = '2026-12';
const ME: Me = { id: 'u1', username: 'alex', displayName: 'Alex', isAdmin: true, hasPassword: true, hasOidc: false, lastSignedInAt: null };
let api: Api, home: BudgetApi, ended: jest.Mock, signedOut: jest.Mock;
const now = () => home.getBudget(MONTH, 'month', 'now');
const of = (m: BudgetMonth, id: string) => findCategory(m.groups, id)!.figures;

beforeEach(() => {
  jest.useFakeTimers({ now: new Date(2026, 11, 10, 9, 14), doNotFake: ['setTimeout', 'clearTimeout', 'setInterval', 'clearInterval', 'setImmediate', 'clearImmediate', 'queueMicrotask', 'nextTick', 'performance', 'requestAnimationFrame', 'cancelAnimationFrame'] });
  jest.mocked(session.lastBudget).mockResolvedValue(null);
  jest.mocked(session.rememberBudget).mockReset().mockResolvedValue(undefined);
});
afterEach(() => { jest.useRealTimers(); jest.restoreAllMocks(); });

async function open(options: FixtureOptions = {}, before: () => Promise<unknown> = async () => undefined) {
  api = createFixtureApi({ signedIn: true, ...options });
  const real = api.forBudget.bind(api), made = new Map<string, BudgetApi>();
  api.forBudget = (id) => { if (!made.has(id)) made.set(id, { ...real(id) }); return made.get(id)!; };
  home = api.forBudget((await api.listBudgets())[0]!.id);
  await before();
  ended = jest.fn(); signedOut = jest.fn();
  jest.mocked(session.apiFor).mockImplementation((_, heard) => { heardBy = heard ?? {}; return watched(api); });
  await render(<SignedIn server="https://a.example" me={ME} onEnded={ended} onSignOut={signedOut} />);
  await screen.findByText('Groceries');
}
let heardBy: Parameters<typeof session.apiFor>[1] = {};
const press = (name: string | RegExp, n = 0) => fireEvent.press(screen.getAllByText(name)[n]!);
/** Types an amount given in dollars, the way the keypad takes it: the cents first, with a double nought where there is one. '<' is Delete. */
const type = async (dollars: string) => {
  const [whole = '', part = ''] = dollars.replace('<', '').split('.');
  const keys = dollars.startsWith('<') ? ['Delete'] : `${whole}${part.padEnd(2, '0')}`.replace(/^0+/, '').match(/00|\d/g) ?? [];
  for (const k of keys) await fireEvent.press(screen.getByRole('button', { name: k === '00' ? 'Double zero' : k }));
};
const settled = () => act(async () => { await new Promise((done) => setTimeout(done, 150)); });

describe('the budget', () => {
  it('shows every category the server sent with its own Available, line items only when their category is opened', async () => {
    await open();
    const m = await now();
    for (const c of m.groups.flatMap((g) => g.categories).filter((x) => !x.isHidden)) expect(screen.getAllByText(formatMoney(c.figures.availableCents)).length).toBeGreaterThan(0);
    expect(screen.getByText(formatMoney(m.unallocatedCents))).toBeTruthy();
    expect(screen.getByText('Dec 2026')).toBeTruthy();
    expect(screen.queryByText('Electricity')).toBeNull();
    await press('Utilities');
    expect(screen.getByText('Electricity')).toBeTruthy();
    expect(screen.queryByText('Available · 4 line items')).toBeNull(); // it opens, and has no card
  });
  it('leaves hidden categories out', async () => {
    await open();
    expect(screen.getByText('Holiday')).toBeTruthy();
    await home.hideCategory('2026-12', 'holiday');
    expect((await now()).groups.flatMap((g) => g.categories).find((c) => c.id === 'holiday')?.isHidden).toBe(true);
    await screen.unmount();
    await render(<SignedIn server="https://a.example" me={ME} onEnded={ended} onSignOut={signedOut} />);
    await screen.findByText('Groceries');
    expect(screen.queryByText('Holiday')).toBeNull();
  });
  it('opens a card with the category\'s figures and its transactions, and Android\'s Back closes it', async () => {
    const back: Parameters<typeof BackHandler.addEventListener>[1][] = [];
    jest.spyOn(BackHandler, 'addEventListener').mockImplementation((_, f) => { back.push(f); return { remove: () => { back.splice(back.indexOf(f), 1); } }; });
    await open();
    const f = of(await now(), 'groceries');
    await press('Groceries');
    expect(await screen.findByText('Available · $400 a week')).toBeTruthy();
    for (const cents of [f.monthNeededCents, f.allocatedCents, -f.activityCents]) expect(screen.getAllByText(formatMoney(cents)).length).toBeGreaterThan(0);
    expect((await screen.findAllByText(/Harvest Lane Grocer/)).length).toBeGreaterThan(0);
    await act(async () => { expect(back.at(-1)!({} as never)).toBe(true); });
    expect(screen.queryByText('Available · $400 a week')).toBeNull();
    expect(back).toHaveLength(0);
  });
});

describe('moving money', () => {
  it('covers an overspend from Unallocated in two presses, and undoes it', async () => {
    await open();
    const before = await now();
    const short = -of(before, 'eating').availableCents;
    expect(short).toBeGreaterThan(0);
    const move = jest.spyOn(home, 'moveMoney');
    await press('Cover it');
    await press(`Move ${formatMoney(short)}`);
    expect(await screen.findByText(`Moved ${formatMoney(short)} from Unallocated to Eating out`)).toBeTruthy();
    expect(move).toHaveBeenCalledWith(MONTH, { fromCategoryId: null, toCategoryId: 'eating', amountCents: short }, 'month', 'now');
    await waitFor(() => expect(screen.getByText(formatMoney(before.unallocatedCents - short))).toBeTruthy());
    expect(screen.queryByText('Cover it')).toBeNull();
    await press('Undo');
    expect(await screen.findByText('Undone')).toBeTruthy();
    expect((await now()).unallocatedCents).toBe(before.unallocatedCents);
    expect(await screen.findByText('Cover it')).toBeTruthy();
  });
  it('starts from the category when it has enough, and the double arrow turns it round', async () => {
    await open();
    await press('Groceries');
    await press('Move money');
    expect(screen.getByRole('button', { name: /^From Groceries, / })).toBeTruthy();
    await fireEvent.press(screen.getByRole('button', { name: 'Swap From and To' }));
    expect(screen.getByRole('button', { name: /^To Groceries, / })).toBeTruthy();
    await fireEvent.press(screen.getByRole('button', { name: 'From choose a category' }));
    expect(screen.queryByRole('button', { name: /^Groceries/ })).toBeNull(); // never to itself
    await fireEvent.changeText(screen.getByLabelText('Search'), 'fuel');
    await press('Fuel', -1 + screen.getAllByText('Fuel').length);
    await type('12.50');
    const move = jest.spyOn(home, 'moveMoney');
    await press('Move $12.50');
    expect(await screen.findByText('Moved $12.50 from Fuel to Groceries')).toBeTruthy();
    expect(move).toHaveBeenCalledWith(MONTH, { fromCategoryId: 'fuel', toCategoryId: 'groceries', amountCents: 1250 }, 'month', 'now');
  });
  it('starts from Unallocated and goes to the category when it is short, though it holds money', async () => {
    await open();
    const f = of(await now(), 'household');
    expect([f.status, f.availableCents > 0]).toEqual(['short', true]);
    await press('Household', screen.getAllByText('Household').length - 1); // the first is the budget's own name
    await press('Move money');
    expect(screen.getByRole('button', { name: /^From Unallocated, / })).toBeTruthy();
    expect(screen.getByRole('button', { name: /^To Household, / })).toBeTruthy();
    expect(screen.getByText('$0.00')).toBeTruthy(); // how much is for the person to say
  });
  it('fills in what the category money goes to is overspent by, and lets a typed amount be', async () => {
    await open();
    const short = formatMoney(-of(await now(), 'eating').availableCents);
    const to = async (name: string) => { await fireEvent.press(screen.getByRole('button', { name: /^To / })); await press(name, screen.getAllByText(name).length - 1); };
    await press('Groceries'); await press('Move money');
    await to('Eating out');
    expect(screen.getByRole('button', { name: `Move ${short}` })).toBeTruthy();
    await to('Fuel'); // the amount was for the other one
    expect(screen.getByRole('button', { name: 'Move' })).toBeTruthy();
    await to('Eating out');
    await fireEvent.press(screen.getByRole('button', { name: 'Swap From and To' }));
    expect(screen.getByRole('button', { name: 'Move' })).toBeTruthy(); // Groceries is not overspent
    await fireEvent.press(screen.getByRole('button', { name: 'Swap From and To' }));
    expect(screen.getByRole('button', { name: `Move ${short}` })).toBeTruthy();
    await type('12.50'); // takes the place of the amount filled in
    expect(screen.getByRole('button', { name: 'Move $12.50' })).toBeTruthy();
    await to('Fuel'); await to('Eating out');
    expect(screen.getByRole('button', { name: 'Move $12.50' })).toBeTruthy();
    for (let i = 0; i < 4; i++) await type('<');
    await to('Fuel'); await to('Eating out'); // nothing is typed now
    expect(screen.getByRole('button', { name: `Move ${short}` })).toBeTruthy();
  });
  it('fills in nothing for Unallocated, however far below zero', async () => {
    await open({}, async () => {
      const real = home.getBudget.bind(home);
      home.getBudget = async (...a) => ({ ...(await real(...a)), unallocatedCents: -9900 });
    });
    await press('Groceries'); await press('Move money');
    await fireEvent.press(screen.getByRole('button', { name: /^To / })); await press('Unallocated', screen.getAllByText('Unallocated').length - 1);
    expect(screen.getByRole('button', { name: /^To Unallocated, −\$99\.00/ })).toBeTruthy();
    expect(screen.getByRole('button', { name: 'Move' })).toBeTruthy();
  });
  it('sends nothing until there is an amount and both ends, and once for two presses', async () => {
    await open();
    const move = jest.spyOn(home, 'moveMoney');
    await press('Groceries'); await press('Move money');
    await press('Move');
    await type('5');
    await press('Move $5.00');
    expect(move).not.toHaveBeenCalled();
    await fireEvent.press(screen.getByRole('button', { name: 'To choose a category' }));
    await press('Fuel', -1 + screen.getAllByText('Fuel').length);
    const go = screen.getByRole('button', { name: 'Move $5.00' });
    await act(async () => { go.props.onClick?.(); fireEvent.press(go); fireEvent.press(go); });
    expect(await screen.findByText('Moved $5.00 from Groceries to Fuel')).toBeTruthy();
    expect(move).toHaveBeenCalledTimes(1);
  });
  it('keeps the sheet and says the server\'s words when it refuses', async () => {
    await open();
    home.moveMoney = async () => { throw new ApiError(409, 'Utilities holds line items. Move money to one of them.', null, null, null); };
    await press('Cover it'); await press(/^Move \$/);
    expect(await screen.findByText('Utilities holds line items. Move money to one of them.')).toBeTruthy();
    expect(screen.getByText('Cover Eating out')).toBeTruthy();
  });
  it('keeps the sheet, reads the figures again and sends nothing twice when no answer comes', async () => {
    await open();
    const real = home.moveMoney.bind(home);
    const ask = jest.fn(async (...a: Parameters<typeof real>): Promise<BudgetMonth> => { await real(...a); throw new TypeError('Network request failed'); });
    home.moveMoney = ask;
    const read = jest.spyOn(home, 'getBudget');
    await press('Cover it'); await press(/^Move \$/);
    expect(await screen.findByText('No answer from your server. Check your budget before trying again.')).toBeTruthy();
    expect(ask).toHaveBeenCalledTimes(1);
    expect(read).toHaveBeenCalled();
    await waitFor(() => expect(screen.getByRole('button', { name: 'To Eating out, $0.00 available' })).toBeTruthy()); // it had been saved
    expect(screen.getByRole('button', { name: 'Move' })).toBeDisabled(); // nothing is short now, so nothing is filled in
  });
  it('keeps a typed amount when the figures are read again', async () => {
    await open();
    const real = home.moveMoney.bind(home);
    home.moveMoney = async (...a) => { await real(...a); throw new TypeError('Network request failed'); };
    await press('Cover it'); await type('5'); await press('Move $5.00');
    await screen.findByText('No answer from your server. Check your budget before trying again.');
    await waitFor(() => expect(screen.getByRole('button', { name: 'To Eating out, −$40.50 available' })).toBeTruthy());
    expect(screen.getByRole('button', { name: 'Move $5.00' })).toBeEnabled();
  });
});

describe('allocating', () => {
  it('funds at once when Unallocated covers it all, with the server\'s words', async () => {
    await open();
    const m = await now();
    const kind = m.fund.underfundedCents === m.fund.fromUnallocatedCents ? 'Fund underfunded' : 'Fund until next pay';
    const total = kind === 'Fund underfunded' ? m.fund.underfundedCents : m.fund.untilPay!.totalCents;
    await press('Allocate');
    await press(kind);
    expect(await screen.findByText(new RegExp(`^Allocated ${formatMoney(total).replace(/[$.]/g, '\\$&')} across `))).toBeTruthy();
    expect((await now()).unallocatedCents).toBe(m.unallocatedCents - total);
    expect(screen.queryByText('One category')).toBeNull();
  });
  it('funds until next pay when that is the one pressed', async () => {
    await open();
    const pay = (await now()).fund.untilPay!;
    expect(pay.totalCents).toBe(pay.fromUnallocatedCents);
    const until = jest.spyOn(home, 'fundUntilPay'), month = jest.spyOn(home, 'fundUnderfunded');
    await press('Allocate'); await press('Fund until next pay');
    expect(await screen.findByText(/^Allocated .*, through /)).toBeTruthy();
    expect(until).toHaveBeenCalledWith(MONTH, 'now', false, undefined);
    expect(month).not.toHaveBeenCalled();
  });
  it('asks where the money comes from when Unallocated falls short, and never takes it below zero unless that is chosen', async () => {
    await open();
    const first = await now();
    await home.moveMoney(MONTH, { fromCategoryId: null, toCategoryId: 'holiday', amountCents: first.unallocatedCents - 1000 }, 'month', 'now');
    await screen.unmount();
    await render(<SignedIn server="https://a.example" me={ME} onEnded={ended} onSignOut={signedOut} />);
    await screen.findByText('$10.00');
    const m = await now();
    expect(m.fund.underfundedCents).toBeGreaterThan(m.fund.fromUnallocatedCents);
    const fund = jest.spyOn(home, 'fundUnderfunded');
    await press('Allocate'); await press('Fund underfunded');
    expect(await screen.findByText('Take it from')).toBeTruthy();
    expect(fund).not.toHaveBeenCalled();
    expect(screen.getByText('Funds $10.00')).toBeTruthy();
    const spare = leaves(m.groups).find((c) => !c.isHidden && (c.funding?.spareCents ?? 0) >= m.fund.underfundedCents)!;
    await press(new RegExp(`${spare.name}$`), screen.getAllByText(new RegExp(`${spare.name}$`)).length - 1);
    await press('Fund');
    await waitFor(() => expect(fund).toHaveBeenCalledWith(MONTH, undefined, 'month', 'now', false, spare.id));
    expect(await screen.findByText(new RegExp(`from ${spare.name}`))).toBeTruthy();
    expect((await now()).unallocatedCents).toBe(1000);
  });
  it('takes Unallocated below zero when the person chooses it', async () => {
    await open();
    const first = await now();
    await home.moveMoney(MONTH, { fromCategoryId: null, toCategoryId: 'holiday', amountCents: first.unallocatedCents }, 'month', 'now');
    await screen.unmount();
    await render(<SignedIn server="https://a.example" me={ME} onEnded={ended} onSignOut={signedOut} />);
    await screen.findAllByText('$0.00');
    await settled();
    await press('Allocate'); await press('Fund underfunded');
    await screen.findByText('Take it from');
    const fund = jest.spyOn(home, 'fundUnderfunded');
    await press('Fund'); // nothing is chosen to begin with
    expect(fund).not.toHaveBeenCalled();
    await press('All of it from Unallocated'); await press('Fund');
    await waitFor(() => expect(fund).toHaveBeenCalledWith(MONTH, undefined, 'month', 'now', true, undefined));
    await waitFor(async () => expect((await now()).unallocatedCents).toBeLessThan(0));
  });
  it('funds until next pay from a category, or below zero, as chosen', async () => {
    await open();
    const first = await now();
    await home.moveMoney(MONTH, { fromCategoryId: null, toCategoryId: 'holiday', amountCents: first.unallocatedCents }, 'month', 'now');
    await screen.unmount();
    await render(<SignedIn server="https://a.example" me={ME} onEnded={ended} onSignOut={signedOut} />);
    await screen.findAllByText('$0.00');
    const until = jest.spyOn(home, 'fundUntilPay').mockImplementation(async () => { throw new ApiError(409, 'Not now.', null, null, { detail: 'x' }); });
    const spare = leaves((await now()).groups).find((c) => !c.isHidden && (c.funding?.spareCents ?? 0) > 0)!;
    await press('Allocate'); await press('Fund until next pay');
    await screen.findByText('Take it from');
    await press(new RegExp(`${spare.name}$`), screen.getAllByText(new RegExp(`${spare.name}$`)).length - 1); await press('Fund');
    expect(until).toHaveBeenLastCalledWith(MONTH, 'now', false, spare.id);
    await screen.findByText('Not now.');
    await press('All of it from Unallocated'); await press('Fund');
    await waitFor(() => expect(until).toHaveBeenLastCalledWith(MONTH, 'now', true, undefined));
  });
  it('gives one category money from Unallocated', async () => {
    await open();
    await press('Allocate'); await press('One category');
    expect(screen.getByRole('button', { name: /^From Unallocated, / })).toBeTruthy();
    expect(screen.getByRole('button', { name: 'To choose a category' })).toBeTruthy();
  });
});

describe('who may do what, and which budget', () => {
  it('draws nothing that changes a budget the person may only view', async () => {
    let give: Parameters<NonNullable<FixtureOptions['giveAccess']>>[0] = () => undefined;
    await open({ viewer: 'member', giveAccess: (g) => { give = g; } });
    const id = (await api.listBudgets())[0]!.id;
    await act(async () => { give(id, 'view'); heardBy?.onBudgetViewOnly?.(id, 'You can view this budget.'); });
    await waitFor(() => expect(screen.queryByText('Allocate')).toBeNull());
    expect(screen.queryByText('Cover it')).toBeNull();
    await press('Groceries');
    await screen.findByText('Recent');
    expect(screen.queryByText('Move money')).toBeNull();
  });
  it('changes budget from its name, remembers it, and opens that one next time', async () => {
    await open();
    const [first, second] = await api.listBudgets();
    await press(first!.name);
    await press(second!.name);
    await waitFor(() => expect(screen.queryByText('Groceries')).toBeNull());
    expect(session.rememberBudget).toHaveBeenCalledWith(second!.id);
    jest.mocked(session.lastBudget).mockResolvedValue(second!.id);
    await screen.unmount();
    await render(<SignedIn server="https://a.example" me={ME} onEnded={ended} onSignOut={signedOut} />);
    expect(await screen.findByText(second!.name)).toBeTruthy();
    expect(screen.queryByText(first!.name)).toBeNull();
  });
  it('signs out from the same place, and tells sign-in when the session has ended', async () => {
    await open();
    await press((await api.listBudgets())[0]!.name);
    await press('Sign out');
    expect(signedOut).toHaveBeenCalledTimes(1);
    heardBy?.onUnauthorised?.();
    expect(ended).toHaveBeenCalledTimes(1);
  });
});

describe('when the server does not answer', () => {
  it('keeps the figures on screen under the words, and Try again brings them up to date', async () => {
    await open();
    const real = home.getBudget.bind(home);
    home.getBudget = async () => { throw new TypeError('Network request failed'); };
    await act(async () => { await home.moveMoney(MONTH, { fromCategoryId: null, toCategoryId: 'fuel', amountCents: 100 }, 'month', 'now'); });
    await press('Cover it'); await press(/^Move \$/);
    expect(await screen.findByText("Can't reach your server.", undefined, { timeout: 3000 })).toBeTruthy();
    expect(screen.getByText('Groceries')).toBeTruthy();
    home.getBudget = real;
    await press('Try again');
    await waitFor(() => expect(screen.queryByText("Can't reach your server.")).toBeNull());
  });
});

/** A write held on its way until the test lets it answer. */
function hold(name: 'moveMoney' | 'fundUntilPay' | 'undoStep') {
  const real = (home[name] as (...a: unknown[]) => Promise<unknown>).bind(home);
  const go: (() => void)[] = [];
  const asked = jest.fn((...a: unknown[]) => new Promise((done, fail) => { go.push(() => { real(...a).then(done, fail); }); }));
  (home as unknown as Record<string, unknown>)[name] = asked;
  return { asked, answer: async () => { await act(async () => { go.shift()?.(); await new Promise((done) => setTimeout(done, 200)); }); } };
}
const STILL = 'Your last change is still being saved.';

describe('a change still on its way', () => {
  it('cannot be sent again by going round through the list of categories', async () => {
    await open();
    const { asked, answer } = hold('moveMoney');
    await press('Cover it'); await press(/^Move \$/);
    // Each is switched off itself, not only covered: a screen reader's press goes round a cover.
    for (const name of [/^From Unallocated, /, /^To Eating out, /, 'Swap From and To', '1', 'Delete']) expect(screen.getByRole('button', { name })).toBeDisabled();
    await fireEvent.press(screen.getByRole('button', { name: /^To Eating out, / }));
    expect(screen.queryByLabelText('Search')).toBeNull();
    await type('1');
    await press(/^Move \$/);
    expect(asked).toHaveBeenCalledTimes(1);
    await answer();
    expect(await screen.findByText(/^Moved /)).toBeTruthy();
  });
  it('keeps everything else that moves money shut until it is done, and says why', async () => {
    await open();
    const { asked, answer } = hold('moveMoney');
    await press('Cover it'); await press(/^Move \$/);
    await fireEvent.press(screen.getByRole('button', { name: 'Close' }));
    for (const name of ['Cover it', 'Allocate']) {
      await press(name);
      expect(screen.getByText(STILL)).toBeTruthy();
      expect(screen.queryByRole('button', { name: 'Close' })).toBeNull();
    }
    await press('Groceries'); // a card is only to look at
    await screen.findByText('Recent');
    await press('Move money');
    expect(screen.queryByLabelText('Swap From and To')).toBeNull();
    expect(screen.getByText(STILL)).toBeTruthy();
    await answer();
    expect(screen.queryByText(STILL)).toBeNull(); // the words go when the change is done
    await press('Move money');
    expect(screen.getByRole('button', { name: 'Swap From and To' })).toBeTruthy();
    expect(asked).toHaveBeenCalledTimes(1);
    expect(of(await now(), 'eating').availableCents).toBe(0); // covered once, not twice
  });
  it('does not open One category while Allocate is funding', async () => {
    await open();
    const { asked, answer } = hold('fundUntilPay');
    await press('Allocate'); await press('Fund until next pay');
    expect(asked).toHaveBeenCalledTimes(1);
    await press('One category');
    expect(screen.queryByLabelText('Swap From and To')).toBeNull();
    await answer();
    expect(await screen.findByText(/^Allocated /)).toBeTruthy();
  });
  it('says nothing about saving to someone who may only view', async () => {
    let give: Parameters<NonNullable<FixtureOptions['giveAccess']>>[0] = () => undefined;
    await open({ viewer: 'member', giveAccess: (g) => { give = g; } });
    const { answer } = hold('moveMoney');
    await press('Cover it'); await press(/^Move \$/);
    await fireEvent.press(screen.getByRole('button', { name: 'Close' }));
    const id = (await api.listBudgets())[0]!.id;
    await act(async () => { give(id, 'view'); heardBy?.onBudgetViewOnly?.(id, 'You can view this budget.'); });
    await waitFor(() => expect(screen.queryByText('Allocate')).toBeNull());
    await press('Groceries'); await screen.findByText('Recent');
    expect(screen.queryByText(STILL)).toBeNull();
    await answer();
  });
  it('tells the person it was refused, though they had opened other pages meanwhile', async () => {
    await open();
    let refuse: () => void = () => undefined;
    home.moveMoney = () => new Promise((_, no) => { refuse = () => no(new ApiError(409, 'That category was deleted.', null, null, { detail: 'x' })); });
    await press('Cover it'); await press(/^Move \$/);
    await fireEvent.press(screen.getByRole('button', { name: 'Close' }));
    await press('Groceries'); await screen.findByText('Recent');
    await act(async () => { refuse(); await new Promise((done) => setTimeout(done, 50)); });
    await press('Move money');
    await fireEvent.press(screen.getByRole('button', { name: 'Close' }));
    expect(screen.getByText('That category was deleted.')).toBeTruthy();
  });
  it('is said to be undoing at once, and is undone once', async () => {
    await open();
    await press('Cover it'); await press(/^Move \$/);
    await screen.findByText(/^Moved /);
    const { asked, answer } = hold('undoStep');
    await press('Undo');
    expect(screen.getByText('Undoing…')).toBeTruthy();
    await answer();
    expect(await screen.findByText('Undone')).toBeTruthy();
    expect(asked).toHaveBeenCalledTimes(1);
  });
  it('is undone again when only the answer was lost', async () => {
    await open();
    const before = (await now()).unallocatedCents;
    await press('Cover it'); await press(/^Move \$/);
    await screen.findByText(/^Moved /);
    const real = home.undoStep.bind(home); let first = true;
    home.undoStep = async (id) => { if (first) { first = false; throw new TypeError('Network request failed'); } return real(id); };
    await press('Undo');
    expect(await screen.findByText('Undone')).toBeTruthy();
    expect((await now()).unallocatedCents).toBe(before);
  });
});

describe('the message', () => {
  it('goes as soon as a sheet opens, so it never covers a button', async () => {
    await open();
    await press('Cover it'); await press(/^Move \$/);
    await screen.findByText(/^Moved /);
    await press('Groceries');
    expect(screen.queryByText(/^Moved /)).toBeNull();
    await fireEvent.press(screen.getByRole('button', { name: 'Close' }));
    expect(screen.queryByText(/^Moved /)).toBeNull();
  });
});

describe('the turn of a month', () => {
  let wake: (state: string) => void;
  beforeEach(() => {
    const heard: ((state: string) => void)[] = [];
    jest.spyOn(AppState, 'addEventListener').mockImplementation(((_: string, f: (state: string) => void) => { heard.push(f); return { remove: () => undefined }; }) as never);
    wake = (state) => { for (const f of heard) f(state); };
  });
  const newYear = () => act(async () => { wake('background'); jest.setSystemTime(new Date(2027, 0, 1, 8, 0)); wake('active'); await new Promise((done) => setTimeout(done, 250)); });
  it('closes a sheet for good, so a move begun in December is never sent to January', async () => {
    await open();
    await press('Cover it');
    const move = jest.spyOn(home, 'moveMoney');
    await newYear();
    expect(await screen.findByText('Jan 2027')).toBeTruthy();
    expect(screen.queryByText('Cover Eating out')).toBeNull();
    expect(move).not.toHaveBeenCalled();
  });
  it('shows January to someone who opens the app again on the first', async () => {
    await open();
    await newYear();
    expect(await screen.findByText('Jan 2027')).toBeTruthy();
    expect(screen.queryByText('Dec 2026')).toBeNull();
  });
  it('is noticed with the app left open', async () => {
    const ticks: (() => void)[] = [];
    const real = global.setInterval;
    jest.spyOn(global, 'setInterval').mockImplementation(((f: () => void, ms: number) => { if (ms !== 60_000) return real(f, ms); ticks.push(f); return real(() => undefined, 1e9); }) as never);
    await open();
    jest.setSystemTime(new Date(2027, 0, 1, 0, 0, 30));
    await act(async () => { for (const f of ticks) f(); await new Promise((done) => setTimeout(done, 250)); });
    expect(await screen.findByText('Jan 2027')).toBeTruthy();
  });
  it('reads the figures again on returning to the app, once they are old', async () => {
    await open();
    const read = jest.spyOn(home, 'getBudget');
    await act(async () => { wake('background'); jest.setSystemTime(new Date(2026, 11, 10, 9, 20)); wake('active'); await new Promise((done) => setTimeout(done, 250)); });
    expect(read).toHaveBeenCalled();
  });
});

describe('another month', () => {
  const turn = (way: 'before' | 'after') => fireEvent.press(screen.getByRole('button', { name: `Month ${way}` }));
  const at = (month: string) => home.getBudget(month, 'month', 'now');
  it('turns by the arrows, says where it is, and comes back with This month', async () => {
    await open();
    expect(screen.queryByText('This month')).toBeNull();
    await turn('after');
    expect(await screen.findByText(formatMoney(of(await at('2027-01'), 'groceries').availableCents))).toBeTruthy();
    expect(screen.getByText('Jan 2027').props).toMatchObject({ accessibilityLabel: 'January 2027', accessibilityLiveRegion: 'polite' });
    expect(screen.getByText('Looking ahead to January')).toBeTruthy();
    expect(screen.getByText(formatMoney((await at('2027-01')).unallocatedCents))).toBeTruthy();
    await press('This month');
    expect(screen.getByText('Dec 2026')).toBeTruthy();
    await turn('before'); await settled();
    expect(screen.getByText('Nov 2026')).toBeTruthy();
    expect(screen.getByText('Looking back at November')).toBeTruthy();
    await turn('after'); await settled();
    expect(screen.queryByText(/^Looking/)).toBeNull();
  });
  it('never shows one month\'s figures under another\'s name while that one is read, and keeps the page where it was', async () => {
    await open();
    await press('Utilities');
    const december = await now(), real = home.getBudget;
    let answer = () => undefined as void;
    const held = new Promise<void>((go) => { answer = go; });
    home.getBudget = async (...a) => { const m = await real(...a); await held; return m; };
    try {
      await turn('after');
      expect(screen.getByText('Jan 2027')).toBeTruthy();
      expect(screen.getByText('Groceries')).toBeTruthy();
      expect(screen.getByText('Electricity')).toBeTruthy(); // what was opened stays open
      expect(screen.queryByText(/\$/)).toBeNull();
      expect(screen.queryByText(formatMoney(december.unallocatedCents))).toBeNull();
      expect(screen.queryByText('Cover it')).toBeNull();
      expect(screen.getByRole('button', { name: 'Allocate' })).toBeDisabled();
      await press('Groceries');
      expect(screen.queryByText('Move money')).toBeNull();
    } finally { await act(async () => { answer(); await new Promise((done) => setTimeout(done, 50)); }); }
    expect(await screen.findByText(formatMoney((await real('2027-01', 'month', 'now')).unallocatedCents))).toBeTruthy();
    expect(screen.getByText('Electricity')).toBeTruthy();
  });
  it('shows no figures, and why, when it cannot be read', async () => {
    await open();
    const real = home.getBudget;
    home.getBudget = async (m, ...a) => { if (m !== MONTH) throw new ApiError(500, 'Something went wrong.', null); return real(m, ...a); };
    await turn('after');
    expect(await screen.findByText('Something went wrong.')).toBeTruthy();
    expect(screen.queryByText(/\$/)).toBeNull();
    expect(screen.queryByText('Groceries')).toBeNull(); // nor names that will get none
    await press('This month');
    expect(await screen.findByText(formatMoney((await now()).unallocatedCents))).toBeTruthy();
  });
  it('moves and funds in the month on screen, and leaves Fund until next pay to this one', async () => {
    await open();
    await turn('after'); await settled();
    const move = jest.spyOn(home, 'moveMoney'), fund = jest.spyOn(home, 'fundUnderfunded');
    await press('Allocate');
    expect(screen.queryByText('Fund until next pay')).toBeNull();
    expect(screen.getByText('Everything short in January')).toBeTruthy();
    await press('One category');
    expect(screen.getByText('Allocate in January')).toBeTruthy();
    await fireEvent.press(screen.getByRole('button', { name: 'To choose a category' }));
    await press('Groceries', -1 + screen.getAllByText('Groceries').length);
    await type('5');
    await press('Move $5.00');
    await waitFor(() => expect(move).toHaveBeenCalledWith('2027-01', { fromCategoryId: null, toCategoryId: 'groceries', amountCents: 500 }, 'month', 'now'));
    expect(await screen.findByText('Moved $5.00 from Unallocated to Groceries')).toBeTruthy();
    expect(screen.getByText('Jan 2027')).toBeTruthy();
    await settled();
    await press('Allocate'); await press('Fund underfunded');
    expect(screen.getByText('January')).toBeTruthy(); // where the money comes from is asked for that month by name
    await fireEvent.press(screen.getByRole('radio', { name: /All of it from Unallocated|Takes Unallocated below zero/ }));
    await press('Fund');
    await waitFor(() => expect(fund).toHaveBeenCalledWith('2027-01', undefined, 'month', 'now', true, undefined));
  });
  it('stays while the person looks at Accounts, and adds transactions as ever', async () => {
    await open();
    await turn('after'); await settled();
    await fireEvent.press(screen.getByRole('tab', { name: /^Accounts/ }));
    const read = jest.spyOn(home, 'getBudget');
    await fireEvent.press(screen.getByRole('button', { name: 'Add transaction' }));
    await fireEvent.press(screen.getByRole('button', { name: /^Category, / }));
    const december = of(await now(), 'eating').availableCents;
    expect(december).not.toBe(of(await at('2027-01'), 'eating').availableCents);
    expect((await screen.findAllByText(formatMoney(december))).length).toBeGreaterThan(0); // what it holds now, not in January
    read.mockRestore();
    await fireEvent.press(screen.getAllByRole('button', { name: 'Close' }).at(-1)!);
    await fireEvent.press(screen.getAllByRole('button', { name: 'Close' }).at(-1)!);
    await fireEvent.press(screen.getByRole('tab', { name: 'Budget' }));
    expect(screen.getByText('Jan 2027')).toBeTruthy();
  });
  it('is this one again when the app is opened on another day, and not before', async () => {
    const heard: ((state: string) => void)[] = [];
    jest.spyOn(AppState, 'addEventListener').mockImplementation(((_: string, f: (state: string) => void) => { heard.push(f); return { remove: () => undefined }; }) as never);
    const back = (to: Date) => act(async () => { for (const f of heard) f('background'); jest.setSystemTime(to); for (const f of heard) f('active'); await new Promise((done) => setTimeout(done, 250)); });
    await open();
    await turn('after'); await settled();
    await back(new Date(2026, 11, 10, 23, 50));
    expect(screen.getByText('Jan 2027')).toBeTruthy();
    await press('Allocate');
    await back(new Date(2026, 11, 11, 7, 0));
    expect(screen.getByText('Dec 2026')).toBeTruthy();
    expect(screen.queryByText('One category')).toBeNull(); // a sheet belongs to its month
    await turn('after'); await settled();
    expect(screen.queryByText('One category')).toBeNull(); // and closed for good
  });
  it('stays when the person was only away a moment, though the day turned while they were looking', async () => {
    const heard: ((state: string) => void)[] = [];
    jest.spyOn(AppState, 'addEventListener').mockImplementation(((_: string, f: (state: string) => void) => { heard.push(f); return { remove: () => undefined }; }) as never);
    const be = (state: string) => act(async () => { for (const f of heard) f(state); await new Promise((done) => setTimeout(done, 50)); });
    await open();
    jest.setSystemTime(new Date(2026, 11, 11, 0, 10));
    await turn('after'); await settled();
    await be('inactive'); await be('background'); jest.setSystemTime(new Date(2026, 11, 11, 0, 11)); await be('active');
    expect(screen.getByText('Jan 2027')).toBeTruthy();
  });
  it('is followed again once the person turns back to this one', async () => {
    const ticks: (() => void)[] = [];
    const real = global.setInterval;
    jest.spyOn(global, 'setInterval').mockImplementation(((f: () => void, ms: number) => { if (ms !== 60_000) return real(f, ms); ticks.push(f); return real(() => undefined, 1e9); }) as never);
    await open();
    await turn('after'); await turn('before'); await settled();
    jest.setSystemTime(new Date(2027, 0, 1, 0, 0, 30));
    await act(async () => { for (const f of ticks) f(); await new Promise((done) => setTimeout(done, 250)); });
    expect(screen.getByText('Jan 2027')).toBeTruthy();
    expect(screen.queryByText(/^Looking/)).toBeNull();
  });
  it('names the year once the month alone could be taken for another', async () => {
    await open();
    for (let i = 0; i < 5; i++) await turn('after');
    expect(screen.getByText('Looking ahead to May')).toBeTruthy();
    await turn('after'); await settled();
    expect(screen.getByText('Looking ahead to June 2027')).toBeTruthy();
    await press('Allocate');
    expect(screen.getByText('Everything short in June 2027')).toBeTruthy();
  });
  it('is not said to be refreshing because the one before it still is', async () => {
    await open();
    const real = home.getBudget, pulling = () => {
      let up = screen.getByText('Groceries').parent;
      while (up && !up.props.refreshControl) up = up.parent;
      return (up!.props.refreshControl as { props: { refreshing: boolean; onRefresh: () => void } }).props;
    };
    let answer = () => undefined as void;
    const held = new Promise<void>((go) => { answer = go; });
    home.getBudget = async (m, ...a) => { if (m === MONTH) await held; return real(m, ...a); };
    try {
      await act(async () => { pulling().onRefresh(); });
      expect(pulling().refreshing).toBe(true);
      await turn('after'); await settled();
      expect(pulling().refreshing).toBe(false);
    } finally { await act(async () => { answer(); await new Promise((done) => setTimeout(done, 50)); }); }
    expect(pulling().refreshing).toBe(false);
  });
  it('becomes this month, with nothing more to say, when its first day comes', async () => {
    const ticks: (() => void)[] = [];
    const real = global.setInterval;
    jest.spyOn(global, 'setInterval').mockImplementation(((f: () => void, ms: number) => { if (ms !== 60_000) return real(f, ms); ticks.push(f); return real(() => undefined, 1e9); }) as never);
    await open();
    await turn('after'); await settled();
    expect(screen.getByText('Looking ahead to January')).toBeTruthy();
    await press('Allocate');
    jest.setSystemTime(new Date(2027, 0, 1, 0, 0, 30));
    await act(async () => { for (const f of ticks) f(); await new Promise((done) => setTimeout(done, 250)); });
    expect(screen.getByText('Jan 2027', { includeHiddenElements: true })).toBeTruthy();
    expect(screen.queryByText(/^Looking/, { includeHiddenElements: true })).toBeNull();
    expect(screen.getByText('One category')).toBeTruthy(); // the month on screen did not change, so neither did its sheet
  });
});

describe('what the list names and offers', () => {
  it('treats a proxy\'s own error as no answer: the change may have been saved', async () => {
    await open();
    const real = home.moveMoney.bind(home);
    home.moveMoney = async (...a) => { await real(...a); throw new ApiError(504, 'The server answered 504.'); };
    await press('Cover it'); await press(/^Move \$/);
    expect(await screen.findByText('No answer from your server. Check your budget before trying again.')).toBeTruthy();
    expect(await screen.findByRole('button', { name: 'To Eating out, $0.00 available' })).toBeTruthy();
  });
  it('gives a category whose line items are all hidden no card and no place in the lists', async () => {
    await open();
    for (const i of (await now()).groups.flatMap((g) => g.categories).find((c) => c.id === 'utilities')!.items) await home.hideCategory('2026-12', i.id);
    await screen.unmount();
    await render(<SignedIn server="https://a.example" me={ME} onEnded={ended} onSignOut={signedOut} />);
    await press(await screen.findByText('Utilities') && 'Utilities');
    expect(screen.queryByText('Recent')).toBeNull();
    await press('Groceries'); await press('Move money');
    await fireEvent.press(screen.getByRole('button', { name: 'To choose a category' }));
    await fireEvent.changeText(screen.getByLabelText('Search'), 'utilities');
    expect(screen.getByText('Nothing matches')).toBeTruthy();
  });
  it('chooses Unallocated to cover an overspend only while it holds enough', async () => {
    await open();
    const m = await now();
    await home.moveMoney(MONTH, { fromCategoryId: null, toCategoryId: 'holiday', amountCents: m.unallocatedCents - 1000 }, 'month', 'now');
    await screen.unmount();
    await render(<SignedIn server="https://a.example" me={ME} onEnded={ended} onSignOut={signedOut} />);
    await screen.findByText('$10.00');
    await press('Cover it');
    expect(screen.getByRole('button', { name: 'From choose a category' })).toBeTruthy();
    expect(screen.getByText(formatMoney(-of(m, 'eating').availableCents))).toBeTruthy();
  });
  it('names at most three overspent categories above the list', async () => {
    await open();
    for (const id of ['groceries', 'fuel', 'holiday', 'gifts']) { const f = of(await now(), id); await home.moveMoney(MONTH, { fromCategoryId: id, toCategoryId: null, amountCents: f.availableCents + 100 }, 'month', 'now'); }
    await screen.unmount();
    await render(<SignedIn server="https://a.example" me={ME} onEnded={ended} onSignOut={signedOut} />);
    await screen.findByText('Groceries');
    expect(screen.getAllByText('Cover it')).toHaveLength(3);
  });
  it('leaves Fund until next pay out when the server gives none', async () => {
    await open();
    const real = home.getBudget.bind(home);
    home.getBudget = async (...a) => { const m = await real(...a); return { ...m, fund: { ...m.fund, untilPay: null } }; };
    await screen.unmount();
    await render(<SignedIn server="https://a.example" me={ME} onEnded={ended} onSignOut={signedOut} />);
    await screen.findByText('Groceries');
    await press('Allocate');
    expect(screen.getByText('Fund underfunded')).toBeTruthy();
    expect(screen.queryByText('Fund until next pay')).toBeNull();
  });
  it('gives every category\'s card one height', async () => {
    await open();
    const heights: unknown[] = [];
    for (const name of ['Groceries', 'Fuel', 'Holiday']) {
      await press(name); await screen.findByText('Recent');
      heights.push(StyleSheet.flatten(screen.getByTestId('sheet').props.style).height);
      await fireEvent.press(screen.getByRole('button', { name: 'Close' }));
    }
    expect(heights[0]).toBeGreaterThan(0);
    expect(new Set(heights).size).toBe(1);
  });
  it('puts a late answer about one budget into that budget, not the one now on screen', async () => {
    await open();
    const [first, second] = await api.listBudgets();
    const real = home.getBudget.bind(home); let late: () => void = () => undefined;
    home.getBudget = (...a) => new Promise((done) => { late = () => { void real(...a).then(done); }; });
    await press('Cover it'); await press(/^Move \$/);
    await screen.findByText(/^Moved /); // saved; the figures are being read again, and that read is held
    await press(first!.name); await press(second!.name);
    const shown = formatMoney((await api.forBudget(second!.id).getBudget(MONTH, 'month', 'now')).unallocatedCents);
    expect(await screen.findByText(shown)).toBeTruthy();
    await act(async () => { late(); await new Promise((done) => setTimeout(done, 200)); });
    expect(screen.getByText(shown)).toBeTruthy();
    expect(screen.queryByText('Groceries')).toBeNull();
  });
});

it('asks its server for nothing, and reads nothing, that contract.json does not list', () => expect(missing()).toEqual([]));
