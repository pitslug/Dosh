import { BackHandler } from 'react-native';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react-native';
import { ApiError, type Api, type BudgetApi } from '../../web/src/api/api';
import { createFixtureApi, type FixtureOptions } from '../../web/src/api/fixtures';
import type { BudgetMonth, Me } from '../../web/src/api/types';
import { findCategory, leaves } from '../../web/src/budget/logic';
import { formatMoney } from '../../web/src/money';
import { SignedIn } from './SignedIn';
import * as session from './session';

// The website's invented server: the same rules, figures and words as the real one's (its own tests compare them).
jest.mock('./session', () => ({ apiFor: jest.fn(), lastBudget: jest.fn(async () => null), rememberBudget: jest.fn(async () => undefined) }));
jest.mock('react-native-safe-area-context', () => ({ SafeAreaProvider: ({ children }: { children: React.ReactNode }) => children, useSafeAreaInsets: () => ({ top: 0, right: 0, bottom: 0, left: 0 }) }));

const MONTH = '2026-12';
const ME: Me = { id: 'u1', username: 'alex', displayName: 'Alex', isAdmin: true, hasPassword: true, hasOidc: false, lastSignedInAt: null };
let api: Api, home: BudgetApi, ended: jest.Mock, signedOut: jest.Mock;
const now = () => home.getBudget(MONTH, 'month', 'now');
const of = (m: BudgetMonth, id: string) => findCategory(m.groups, id)!.figures;

beforeEach(() => {
  jest.useFakeTimers({ now: new Date(2026, 11, 10, 9, 14), doNotFake: ['setTimeout', 'clearTimeout', 'setInterval', 'clearInterval', 'setImmediate', 'clearImmediate', 'queueMicrotask', 'nextTick', 'performance', 'requestAnimationFrame', 'cancelAnimationFrame'] });
  jest.mocked(session.lastBudget).mockResolvedValue(null);
  jest.mocked(session.rememberBudget).mockClear();
});
afterEach(() => jest.useRealTimers());

async function open(options: FixtureOptions = {}) {
  api = createFixtureApi({ signedIn: true, ...options });
  const real = api.forBudget.bind(api), made = new Map<string, BudgetApi>();
  api.forBudget = (id) => { if (!made.has(id)) made.set(id, { ...real(id) }); return made.get(id)!; };
  home = api.forBudget((await api.listBudgets())[0]!.id);
  ended = jest.fn(); signedOut = jest.fn();
  jest.mocked(session.apiFor).mockImplementation((_, heard) => { heardBy = heard ?? {}; return api; });
  await render(<SignedIn server="https://a.example" me={ME} onEnded={ended} onSignOut={signedOut} />);
  await screen.findByText('Groceries');
}
let heardBy: Parameters<typeof session.apiFor>[1] = {};
const press = (name: string | RegExp, n = 0) => fireEvent.press(screen.getAllByText(name)[n]!);
const type = async (keys: string) => { for (const k of keys) await fireEvent.press(screen.getByRole('button', { name: k === '.' ? 'Point' : k === '<' ? 'Delete' : k })); };
const settled = () => act(async () => { await new Promise((done) => setTimeout(done, 150)); });

describe('the budget', () => {
  it('shows every category the server sent with its own Available, line items only when their category is opened', async () => {
    await open();
    const m = await now();
    for (const c of m.groups.flatMap((g) => g.categories).filter((x) => !x.isHidden)) expect(screen.getAllByText(formatMoney(c.figures.availableCents)).length).toBeGreaterThan(0);
    expect(screen.getByText(formatMoney(m.unallocatedCents))).toBeTruthy();
    expect(screen.getByText('December 2026')).toBeTruthy();
    expect(screen.queryByText('Electricity')).toBeNull();
    await press('Utilities');
    expect(screen.getByText('Electricity')).toBeTruthy();
    expect(screen.queryByText('Available · 4 line items')).toBeNull(); // it opens, and has no card
  });
  it('leaves hidden categories out', async () => {
    await open();
    expect(screen.getByText('Holiday')).toBeTruthy();
    await home.updateCategory('holiday', { isHidden: true });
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
    expect(screen.getByText('$0')).toBeTruthy(); // how much is for the person to say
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
