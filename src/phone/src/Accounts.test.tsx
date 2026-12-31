import { AppState, BackHandler, Keyboard, StyleSheet } from 'react-native';
import { focusManager } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react-native';
import { ApiError, type Api, type BudgetApi } from '../../web/src/api/api';
import { createFixtureApi, type FixtureOptions } from '../../web/src/api/fixtures';
import type { AllAccountsRow, Me, Transaction } from '../../web/src/api/types';
import { formatMoney } from '../../web/src/money';
import { missing, watched } from './contractWatch';
import { SignedIn } from './SignedIn';
import * as session from './session';

// Against the website's invented server, as SignedIn.test.tsx.
jest.mock('./session', () => ({ ...jest.requireActual<object>('./refused'), apiFor: jest.fn(), lastBudget: jest.fn(async () => null), rememberBudget: jest.fn(async () => undefined) }));
jest.mock('react-native-safe-area-context', () => ({ SafeAreaProvider: ({ children }: { children: React.ReactNode }) => children, useSafeAreaInsets: () => ({ top: 0, right: 0, bottom: 0, left: 0 }) }));

const ME: Me = { id: 'u1', username: 'alex', displayName: 'Alex', isAdmin: true, hasPassword: true, hasOidc: false, lastSignedInAt: null };
let api: Api, home: BudgetApi, id: string;
let heardBy: Parameters<typeof session.apiFor>[1] = {};
let appState: (state: 'active') => void = () => undefined;
/** What the app does with a press of Sign out: goes ahead (`going`), unless a test says it is turned away. */
let signingOut = (going: () => void) => going();

beforeEach(() => {
  jest.useFakeTimers({ now: new Date(2026, 11, 10, 9, 14), doNotFake: ['setTimeout', 'clearTimeout', 'setInterval', 'clearInterval', 'setImmediate', 'clearImmediate', 'queueMicrotask', 'nextTick', 'performance', 'requestAnimationFrame', 'cancelAnimationFrame'] });
  jest.mocked(session.lastBudget).mockResolvedValue(null);
  signingOut = (going) => going();
  const heard = new Set<(state: 'active') => void>();
  appState = (state) => { for (const f of heard) f(state); };
  jest.spyOn(AppState, 'addEventListener').mockImplementation((_, f) => { heard.add(f); return { remove: () => { heard.delete(f); } } as never; });
});
afterEach(() => { jest.useRealTimers(); jest.restoreAllMocks(); });

type Fed = Omit<NonNullable<FixtureOptions['fedRows']>[number], 'budgetId'>;
const HOME = (async () => (await createFixtureApi({ signedIn: true }).listBudgets())[0]!.id)();
async function open({ fed = [], ...options }: Omit<FixtureOptions, 'fedRows'> & { fed?: Fed[] } = {}, before: () => Promise<unknown> = async () => undefined, shows = 'Bills account') {
  id = await HOME;
  api = createFixtureApi({ signedIn: true, ...options, fedRows: fed.map((r) => ({ budgetId: id, ...r })) });
  const real = api.forBudget.bind(api), made = new Map<string, BudgetApi>();
  api.forBudget = (b) => { if (!made.has(b)) made.set(b, { ...real(b) }); return made.get(b)!; };
  home = api.forBudget(id);
  await before();
  jest.mocked(session.apiFor).mockImplementation((_, heard) => { heardBy = heard ?? {}; return watched(api); });
  await render(<SignedIn server="https://a.example" me={ME} onEnded={() => undefined} onSignOut={(going) => signingOut(going)} />);
  await screen.findByText('Groceries');
  await fireEvent.press(await screen.findByRole('tab', { name: /^Accounts/ }));
  await screen.findByText(shows);
}
const press = (name: string | RegExp, n = 0) => fireEvent.press(screen.getAllByText(name)[n]!);
/** The last thing drawn with these words: the one in the open sheet, not on the page behind it. */
const pick = (name: string) => press(name, screen.getAllByText(name).length - 1);
const button = (name: string | RegExp) => screen.getByRole('button', { name });
/** Types an amount given in dollars, the way the keypad takes it: the cents first, with a double nought where there is one. '<' is Delete. */
const type = async (dollars: string) => {
  const [whole = '', part = ''] = dollars.replace('<', '').split('.');
  const keys = dollars.startsWith('<') ? ['Delete'] : `${whole}${part.padEnd(2, '0')}`.replace(/^0+/, '').match(/00|\d/g) ?? [];
  for (const k of keys) await fireEvent.press(screen.getByRole('button', { name: k === '00' ? 'Double zero' : k }));
};
const rest = (ms = 200) => act(async () => { await new Promise((done) => setTimeout(done, ms)); });
const waiting = () => home.listAllTransactions({ attention: true, limit: 500 });
const all = async () => (await home.listAllTransactions({ limit: 500 })).transactions;
const toList = async (name: string | RegExp = 'All transactions') => { await press(name); await screen.findByLabelText('Search transactions'); await rest(); };
const FED = { accountId: 'everyday', date: '2026-12-10' };
const search = async (text: string) => { await fireEvent.changeText(screen.getByLabelText('Search transactions'), text); await rest(400); };

describe('the accounts', () => {
  it('shows every open account with its balance, and how many wait in each and in all', async () => {
    await open();
    const list = await home.listAccounts();
    for (const a of list.filter((x) => !x.isClosed)) {
      expect(a.group === 'tracking' ? screen.getByText(a.name)
        : button(new RegExp(`^${a.name}, ${formatMoney(a.balanceCents).replace(/[$.]/g, '\\$&')}${a.attentionCount ? `, ${a.attentionCount} to approve` : ''}`))).toBeTruthy();
    }
    for (const a of list.filter((x) => x.isClosed)) expect(screen.queryByText(a.name)).toBeNull();
    const n = (await waiting()).totalCount;
    expect(n).toBeGreaterThan(1);
    expect(screen.getByText(`${n} transactions to approve`)).toBeTruthy();
    expect(screen.getByRole('tab', { name: `Accounts, ${n} to approve` })).toBeTruthy();
  });
  it('reads a list again when it is opened again, so it has what the tab counts', async () => {
    await open(); await toList();
    await fireEvent.press(button('Back to accounts'));
    const read = jest.spyOn(home, 'listAllTransactions');
    await toList();
    expect(read).toHaveBeenCalledWith({ attention: true, limit: 100 });
    expect(read).toHaveBeenCalledWith({ attention: true, limit: 1 });
  });
  it('counts again on coming to Accounts, so the number on the tab is the one the list has', async () => {
    await open();
    const n = (await waiting()).totalCount, real = home.listAllTransactions.bind(home);
    await fireEvent.press(screen.getByRole('tab', { name: 'Budget' }));
    home.listAllTransactions = async (q) => { const r = await real(q); return q.attention && q.limit === 1 ? { ...r, totalCount: r.totalCount + 4 } : r; }; // the bank sent four more
    await fireEvent.press(screen.getByRole('tab', { name: /^Accounts/ }));
    expect(await screen.findByRole('tab', { name: `Accounts, ${n + 4} to approve` })).toBeTruthy();
  });
  it('opens no tracking account, and Android\'s Back goes from a list to the accounts to the budget', async () => {
    const back: Parameters<typeof BackHandler.addEventListener>[1][] = [];
    jest.spyOn(BackHandler, 'addEventListener').mockImplementation((_, f) => { back.push(f); return { remove: () => { back.splice(back.indexOf(f), 1); } }; });
    await open();
    expect(screen.queryByRole('button', { name: /^Super, Alex/ })).toBeNull();
    await toList('Offset');
    await act(async () => { expect(back.at(-1)!({} as never)).toBe(true); });
    expect(screen.getByText('All transactions')).toBeTruthy();
    await act(async () => { expect(back.at(-1)!({} as never)).toBe(true); });
    expect(await screen.findByText('Groceries')).toBeTruthy();
    expect(back).toHaveLength(0);
  });
});

describe('a list of transactions', () => {
  it('holds each waiting row once, at the top, and the rest under their days', async () => {
    await open({ fed: [{ ...FED, amountCents: -777, payeeName: 'Only Once' }] }); await toList();
    expect(screen.getByText('Ready to approve')).toBeTruthy();
    expect(screen.getAllByText('Only Once')).toHaveLength(1);
  });
  it('shows one account alone, its balance at the top', async () => {
    await open(); await toList('Credit card');
    const card = (await home.listAccounts()).find((a) => a.id === 'card')!;
    expect(screen.getAllByText(formatMoney(card.balanceCents)).length).toBeGreaterThan(0);
    expect(screen.queryByText('Evergas')).toBeNull();
  });
  it('searches what waits and the rest alike', async () => {
    await open(); await toList();
    await search('evergas');
    const found = (await home.listAllTransactions({ search: 'evergas', limit: 100 })).transactions;
    expect(found.length).toBeGreaterThan(0);
    expect(screen.getAllByText('Evergas')).toHaveLength(found.length);
    expect(screen.queryByText('Harvest Lane Grocer')).toBeNull();
    await search('no such thing');
    expect(screen.getByText('Nothing matches')).toBeTruthy();
  });
  it('asks for a hundred more near its end, of what waits too', async () => {
    await open({ fed: Array.from({ length: 130 }, (_, i) => ({ ...FED, amountCents: -100 - i, payeeName: `Shop ${i}` })) });
    const read = jest.spyOn(home, 'listAllTransactions');
    await toList();
    expect(read).toHaveBeenCalledWith({ attention: true, limit: 100 });
    let up = screen.getByLabelText('Search transactions').parent;
    while (up && !up.props.onScroll) up = up.parent;
    await act(async () => { up!.props.onLayout({ nativeEvent: { layout: { x: 0, y: 0, width: 400, height: 800 } } }); up!.props.onContentSizeChange?.(400, 100_000); });
    // The list draws itself a few rows at a time as it is scrolled, and asks for more once its last row is drawn.
    for (let n = 1; n <= 30 && !read.mock.calls.some(([q]) => q.limit === 200); n++) {
      await act(async () => { up!.props.onScroll({ nativeEvent: { contentOffset: { x: 0, y: 99_000 + n }, contentSize: { height: 100_000, width: 400 }, layoutMeasurement: { height: 800, width: 400 } }, timeStamp: n * 100 }); });
      await rest(60);
    }
    expect(read).toHaveBeenCalledWith({ attention: true, limit: 200 });
  });
});

/** Takes the category off what the bank feed filled in, so the row asks for one. */
const bare = (...names: string[]) => async () => {
  for (const t of (await waiting()).transactions.filter((x) => names.includes(x.payeeName!) && x.categoryId)) await home.updateTransaction(t.id, { categoryId: null });
};

describe('approving', () => {
  it('gives a category and approves in one press of a suggestion, and undoes it', async () => {
    await open(); // one of Harvest Lane Grocer's waits for a category
    await toList();
    const ask = jest.spyOn(home, 'updateTransaction');
    const chips = () => screen.queryAllByRole('button', { name: / for Harvest Lane Grocer$/ });
    expect(chips()).toHaveLength(3); // two suggestions and Other
    const category = String(chips()[0]!.props.accessibilityLabel).replace(' for Harvest Lane Grocer', '');
    await fireEvent.press(chips()[0]!);
    expect(await screen.findByText(`Approved in ${category}`)).toBeTruthy();
    expect(ask.mock.calls[0]![1]).toMatchObject({ approveIfReady: true });
    await waitFor(() => expect(chips()).toHaveLength(0));
    await press('Undo');
    await screen.findByText('Undone');
    await waitFor(() => expect(chips()).toHaveLength(3));
  });
  it('sends pay to Unallocated, which a card is never offered', async () => {
    await open({ fed: [{ ...FED, amountCents: 245000, payeeName: 'New employer' }, { ...FED, accountId: 'card', amountCents: 900, payeeName: 'Cashback' }] }, bare('New employer', 'Cashback'));
    await toList();
    const ask = jest.spyOn(home, 'updateTransaction');
    await fireEvent.press(button('Choose a category for Cashback'));
    expect(screen.queryByText('Unallocated')).toBeNull();
    expect(screen.queryByText('Credit card payment')).toBeNull(); // nor a payment category, which spending never goes to
    await fireEvent.press(button('Close'));
    await fireEvent.press(button('Choose a category for New employer'));
    await press('Unallocated');
    expect(await screen.findByText('Approved in Unallocated')).toBeTruthy();
    expect(ask).toHaveBeenCalledWith(expect.any(String), { isIncome: true, approveIfReady: true });
  });
  it('ticks one after another without being turned away, each sent once', async () => {
    await open({ fed: [1, 2, 3].map((n) => ({ ...FED, amountCents: -100 * n, payeeName: 'Corner Fruit Shop' })) });
    await toList();
    const real = home.updateTransaction.bind(home), order: string[] = [];
    let busy = 0, most = 0;
    home.updateTransaction = async (t, b) => { order.push(t); most = Math.max(most, ++busy); const r = await real(t, b); busy--; return r; };
    const ticks = () => screen.queryAllByRole('button', { name: 'Approve Corner Fruit Shop' }), n = ticks().length;
    expect(n).toBeGreaterThanOrEqual(3);
    for (const t of ticks().slice(0, 3)) { await fireEvent.press(t); await fireEvent.press(t); }
    await waitFor(() => expect(ticks()).toHaveLength(n - 3));
    expect(order).toHaveLength(3);
    expect(new Set(order).size).toBe(3);
    expect(most).toBe(1); // in turn
  });
  it('sends a row pressed twice in one instant once', async () => {
    await open({ fed: [{ ...FED, amountCents: -400, payeeName: 'Corner Fruit Shop' }] }); await toList();
    const ask = jest.spyOn(home, 'updateTransaction');
    const { onClick } = screen.getAllByRole('button', { name: 'Approve Corner Fruit Shop' })[0]!.props as { onClick: (e: unknown) => void };
    await act(async () => { onClick({ stopPropagation: () => undefined }); onClick({ stopPropagation: () => undefined }); });
    await screen.findByText('Corner Fruit Shop approved'); await rest(300);
    expect(ask).toHaveBeenCalledTimes(1);
  });
  it('waits for a save already on its way before it sends', async () => {
    await open({ fed: [{ ...FED, amountCents: -400, payeeName: 'Corner Fruit Shop' }] }); await toList();
    const create = home.createTransaction.bind(home), ask = jest.spyOn(home, 'updateTransaction');
    let letGo = () => undefined as void;
    const held = new Promise<void>((go) => { letGo = go; });
    home.createTransaction = async (b) => { const t = await create(b); await held; return t; };
    try {
      await fireEvent.press(button('Add transaction')); await type('7');
      await fireEvent.press(button('Category, choose')); await pick('Household');
      await fireEvent.press(button('Save')); await fireEvent.press(button('Close'));
      await fireEvent.press(screen.getAllByRole('button', { name: 'Approve Corner Fruit Shop' })[0]!);
      await rest(300);
      expect(ask).not.toHaveBeenCalled();
    } finally { letGo(); }
    await screen.findByText('Corner Fruit Shop approved');
    expect(ask).toHaveBeenCalledTimes(1);
  });
  it('passes over a suggested Unallocated on a card, in the list and in Add', async () => {
    await open({ fed: [{ ...FED, accountId: 'card', amountCents: 900, payeeName: 'Saltbush Kitchen' }] }, async () => {
      await bare('Saltbush Kitchen')();
      const real = home.searchPayees.bind(home);
      home.searchPayees = async (q) => (await real(q)).map((p) => (p.name === 'Saltbush Kitchen' ? { ...p, usedCategories: [{ ...p.usedCategories[0]!, categoryId: null }, ...p.usedCategories] } : p));
    });
    await toList('Credit card');
    expect(screen.queryByRole('button', { name: 'Unallocated for Saltbush Kitchen' })).toBeNull();
    expect(screen.getAllByRole('button', { name: / for Saltbush Kitchen$/ }).length).toBe(2);
    await fireEvent.press(button('Add transaction'));
    await fireEvent.press(button('Payee, choose')); await screen.findByText('Southern Mobile'); await pick('Saltbush Kitchen');
    expect(screen.queryByRole('button', { name: 'Category, Unallocated' })).toBeNull();
    const before = screen.queryAllByText('Unallocated').length;
    await fireEvent.press(button(/^Category, /)); await screen.findByLabelText('Search');
    expect(screen.queryAllByText('Unallocated')).toHaveLength(before);
  });
  it('approves all that are ready, and says how many the server left', async () => {
    await open({ fed: [1, 2].map((n) => ({ ...FED, amountCents: -100 * n, payeeName: 'Corner Fruit Shop' })) }); await toList();
    const n = Number(/\d+/.exec(String(screen.getByText(/^Approve all \d+$/).props.children))![0]);
    const real = home.bulkTransactions.bind(home);
    const bulk = jest.fn(async (b: Parameters<typeof real>[0]) => { const r = await real(b); return { ...r, changed: r.changed - 1 }; });
    home.bulkTransactions = bulk;
    await press(/^Approve all/);
    expect(await screen.findByText(`${n - 1} approved, 1 left as it was`)).toBeTruthy();
    expect(bulk.mock.calls[0]![0]).toMatchObject({ action: 'clear' });
    expect((bulk.mock.calls[0]![0] as { ids: string[] }).ids).toHaveLength(n);
  });
  it('shows the server\'s words when it refuses, and leaves the row to press again', async () => {
    await open(); await toList();
    home.updateTransaction = async () => { throw new ApiError(409, 'Someone changed this transaction. Look again.', null, null, { detail: 'x' }); };
    const ticks = () => screen.getAllByRole('button', { name: /^Approve (?!all)/ }), n = ticks().length;
    await fireEvent.press(ticks()[0]!);
    expect(await screen.findByText('Someone changed this transaction. Look again.')).toBeTruthy();
    await rest(400);
    expect(ticks()).toHaveLength(n);
    expect(ticks()[0]).toBeEnabled();
  });
  it('gives a transfer with a tracking account its category, Unallocated offered and splitting not', async () => {
    await open({ importedTransfers: [{ budgetId: await HOME, accountId: 'everyday', transferAccountId: 'super-a', date: '2026-12-10', amountCents: -5000 }] });
    await toList();
    const row = (await waiting()).transactions.find((t) => t.transferAccountId === 'super-a')!, ask = jest.spyOn(home, 'updateTransaction');
    await fireEvent.press(button('Choose a category for Transfer to Super, Alex'));
    expect(screen.queryByText('Split between categories')).toBeNull();
    expect(screen.getAllByText('Unallocated').length).toBeGreaterThan(0);
    await pick('Holiday');
    expect(await screen.findByText('Saved in Holiday')).toBeTruthy(); // an import's row, which waits for no approval
    expect(ask.mock.calls).toEqual([[row.id, { categoryId: 'holiday', approveIfReady: true }]]);
  });
  it('offers no category on a loan payment that keeps what it has, whose category is never chosen', async () => {
    await open({ importedTransfers: [{ budgetId: await HOME, accountId: 'everyday', transferAccountId: 'mortgage', date: '2026-12-10', amountCents: -5000 }] });
    const real = home.listAllTransactions.bind(home);
    home.listAllTransactions = async (q) => { const r = await real(q); return { ...r, transactions: r.transactions.map((t) => (t.tickGivesCategory ? { ...t, tickGivesCategory: false } : t)) }; };
    await toList();
    expect(button(/^Payment to Home loan, /)).toBeTruthy();
    expect(screen.queryByRole('button', { name: /category for Payment to Home loan/ })).toBeNull();
  });
});

describe('transfers and payments', () => {
  const add = () => fireEvent.press(button('Add transaction'));
  const FROM_EVERYDAY = ['Transfer to Bills account', 'Transfer to Offset', 'Payment to Credit card', 'Payment to Home loan', 'Transfer to Super, Alex', 'Transfer to Super, Jordan', 'Transfer to Home, valuation'];
  const transfers = async () => { await fireEvent.press(button(/^Payee, /)); await press('Transfer or payment'); };
  const pair = async (id: string) => { const rows = await all(), t = rows.find((x) => x.id === id)!; return { t, other: rows.find((x) => x.accountId === t.transferAccountId && x.transferAccountId === t.accountId && x.date === t.date && x.amountCents === -t.amountCents) }; };
  /** Opens one side of the transfer the test made: the newest by its words, so the first drawn. */
  const openOne = async (words: string) => { await toList(); await press(words); await screen.findByText('Edit transaction'); };

  it('adds a transfer to another account: every open account but this one is offered, and no category is asked', async () => {
    await open(); await toList('Everyday');
    const create = jest.spyOn(home, 'createTransaction');
    await add(); await type('600'); await transfers();
    for (const words of FROM_EVERYDAY) expect(button(new RegExp(`^${words}`))).toBeTruthy();
    expect(screen.queryByText('Transfer to Everyday')).toBeNull();
    expect(screen.queryByText(/Old savings/)).toBeNull();
    await pick('Transfer to Bills account');
    expect(button('Payee, Transfer to Bills account')).toBeTruthy();
    expect(screen.queryByLabelText(/^Category/)).toBeNull();
    await fireEvent.press(button('Save'));
    expect(await screen.findByText('$600.00 moved to Bills account')).toBeTruthy();
    expect(create.mock.calls).toEqual([[{ accountId: 'everyday', date: '2026-12-10', amountCents: -60000, transferAccountId: 'bills' }]]);
  });
  it('says from when money comes in, and goes with the way it is turned', async () => {
    await open(); await toList('Everyday');
    const create = jest.spyOn(home, 'createTransaction');
    await add(); await press('Money in'); await type('20'); await transfers(); await pick('Transfer from Offset');
    expect(button('Payee, Transfer from Offset')).toBeTruthy();
    await press('Money out'); expect(button('Payee, Transfer to Offset')).toBeTruthy();
    await press('Money in');
    await fireEvent.press(button('Save'));
    expect(await screen.findByText('$20.00 moved from Offset')).toBeTruthy();
    expect(create.mock.calls[0]![0]).toEqual({ accountId: 'everyday', date: '2026-12-10', amountCents: 2000, transferAccountId: 'offset' });
  });
  it('pays a card, the category it comes from shown and never sent', async () => {
    await open(); await toList('Everyday');
    const create = jest.spyOn(home, 'createTransaction');
    await add(); await type('100'); await transfers(); await pick('Payment to Credit card');
    expect(screen.getByLabelText(/^Category, Credit card payment/)).toBeTruthy();
    expect(screen.queryByRole('button', { name: /^Category/ })).toBeNull();
    await fireEvent.press(button('Save'));
    expect(await screen.findByText('$100.00 paid to Credit card')).toBeTruthy();
    expect(create.mock.calls[0]![0]).toEqual({ accountId: 'everyday', date: '2026-12-10', amountCents: -10000, transferAccountId: 'card' });
  });
  it('asks a transfer with a tracking account for a category', async () => {
    await open(); await toList('Everyday');
    const create = jest.spyOn(home, 'createTransaction');
    await add(); await type('50'); await transfers(); await pick('Transfer to Super, Alex');
    expect(button('Save')).toBeDisabled();
    await fireEvent.press(button('Category, choose'));
    expect(screen.queryByText('Split between categories')).toBeNull();
    await pick('Holiday');
    await fireEvent.press(button('Save'));
    expect(await screen.findByText('$50.00 moved to Super, Alex')).toBeTruthy();
    expect(create.mock.calls[0]![0]).toEqual({ accountId: 'everyday', date: '2026-12-10', amountCents: -5000, transferAccountId: 'super-a', categoryId: 'holiday' });
  });
  it('finds an account by typing it, beside the payees and a new one', async () => {
    await open(); await toList('Everyday');
    await add();
    await fireEvent.press(button('Payee, choose')); await screen.findByText('Harvest Lane Grocer');
    await fireEvent.changeText(screen.getByLabelText('Search payees'), 'off');
    expect(screen.getByText('Transfer to Offset')).toBeTruthy();
    // The accounts first, so that a new payee is not made by a press meant for one.
    expect(screen.getAllByText(/^(Transfer to|Add “)/).map((x) => x.props.children)).toEqual(['Transfer to Offset', 'Add “off”']);
    expect(screen.queryByText('Transfer or payment')).toBeNull();
    await pick('Transfer to Offset');
    expect(button('Payee, Transfer to Offset')).toBeTruthy();
  });
  it('makes no payee of words that name a transfer to nowhere', async () => {
    await open(); await add();
    await fireEvent.press(button('Payee, choose')); await screen.findByText('Harvest Lane Grocer');
    for (const typed of ['Transfer: Nowhere', 'Payment: Credit card', 'transfer to offset']) {
      await fireEvent.changeText(screen.getByLabelText('Search payees'), typed);
      expect(screen.queryByText(/^Add “/)).toBeNull();
    }
  });
  it('drops the payee\'s category when a transfer is chosen, and goes back to a payee with its own', async () => {
    await open(); await toList('Everyday');
    const create = jest.spyOn(home, 'createTransaction');
    await add(); await type('9');
    await fireEvent.press(button('Payee, choose')); await screen.findByText('Corner Fruit Shop'); await pick('Corner Fruit Shop');
    expect(button('Category, Groceries')).toBeTruthy();
    await transfers(); await pick('Transfer to Super, Alex');
    expect(button('Category, choose')).toBeTruthy(); // Groceries was the payee's, not the person's
    await fireEvent.press(button(/^Payee, /)); await pick('Corner Fruit Shop');
    expect(button('Category, Groceries')).toBeTruthy();
    await fireEvent.press(button('Save')); await screen.findByText('$9.00 taken from Groceries');
    expect(create.mock.calls[0]![0]).toEqual({ accountId: 'everyday', date: '2026-12-10', amountCents: -900, payeeName: 'Corner Fruit Shop', categoryId: 'groceries' });
  });
  it('leaves the other account out of the accounts to choose from', async () => {
    await open(); await toList('Everyday');
    await add(); await transfers(); await pick('Transfer to Offset');
    await fireEvent.press(button('Account, Everyday'));
    expect(screen.getByRole('button', { name: /^Bills account/ })).toBeTruthy();
    expect(screen.queryByRole('button', { name: /^Offset/ })).toBeNull();
  });
  it('shows the server\'s words for a transfer it refuses', async () => {
    await open(); await toList('Credit card');
    await add(); await type('5'); await transfers(); await pick('Transfer to Home loan');
    await fireEvent.press(button('Save'));
    expect(await screen.findByText('A card can only transfer to or from a cash account or another card, not a loan or tracking account.')).toBeTruthy();
    expect(screen.getByText('Add transaction')).toBeTruthy();
  });
  it('changes a transfer\'s amount from either side, and both sides follow', async () => {
    let made = '';
    await open({}, async () => { made = (await home.createTransaction({ accountId: 'everyday', date: '2026-12-10', amountCents: -12300, transferAccountId: 'bills' })).id; });
    const ask = jest.spyOn(home, 'updateTransaction'), { other } = await pair(made);
    await openOne('Transfer from Everyday');
    await fireEvent.press(button(/^Amount, /)); await type('150');
    await fireEvent.press(button('Save'));
    await waitFor(() => expect(ask.mock.calls).toEqual([[other!.id, { amountCents: 15000 }]]));
    expect((await pair(made)).t.amountCents).toBe(-15000);
  });
  it('turns a transfer to another account, and the side it leaves goes with it', async () => {
    let made = '';
    await open({}, async () => { made = (await home.createTransaction({ accountId: 'everyday', date: '2026-12-10', amountCents: -12300, transferAccountId: 'bills' })).id; });
    const ask = jest.spyOn(home, 'updateTransaction');
    await openOne('Transfer to Bills account');
    await transfers(); await pick('Transfer to Offset');
    await fireEvent.press(button('Save')); await screen.findByText(/^Saved/);
    const [, body] = ask.mock.calls[0]!;
    expect(body).toMatchObject({ transferAccountId: 'offset' });
    expect((await pair(made)).other?.accountId).toBe('offset');
  });
  it('makes a transfer an ordinary transaction by a saved payee only, with a category', async () => {
    let made = '';
    await open({}, async () => { made = (await home.createTransaction({ accountId: 'everyday', date: '2026-12-10', amountCents: -12300, transferAccountId: 'bills' })).id; });
    await openOne('Transfer to Bills account');
    await fireEvent.press(button(/^Payee, /)); await screen.findByText('Corner Fruit Shop');
    await fireEvent.changeText(screen.getByLabelText('Search payees'), 'Somewhere New');
    expect(screen.queryByText(/^Add “/)).toBeNull();
    await fireEvent.changeText(screen.getByLabelText('Search payees'), 'corner fruit'); await pick('Corner Fruit Shop');
    expect(button('Category, Groceries')).toBeTruthy();
    await fireEvent.press(button('Save')); await screen.findByText(/^Saved/);
    expect((await pair(made)).t).toMatchObject({ transferAccountId: null, payeeName: 'Corner Fruit Shop', categoryId: 'groceries' });
  });
  it('changes the category of a transfer with a tracking account from the other side too, and sends it alone', async () => {
    let made = '';
    await open({}, async () => { made = (await home.createTransaction({ accountId: 'everyday', date: '2026-12-10', amountCents: -12300, transferAccountId: 'super-a', categoryId: 'holiday' })).id; });
    const ask = jest.spyOn(home, 'updateTransaction'), { other } = await pair(made);
    await openOne('Transfer from Everyday');
    await fireEvent.press(button('Category, Holiday')); await pick('Groceries');
    await fireEvent.press(button('Save')); await screen.findByText('Saved.');
    expect(ask.mock.calls).toEqual([[other!.id, { categoryId: 'groceries' }]]);
    expect((await pair(made)).t.transferCategory?.categoryId).toBe('groceries');
  });
  it('sends nothing when a transfer or a payment is opened and saved as it was', async () => {
    await open({}, async () => {
      await home.createTransaction({ accountId: 'everyday', date: '2026-12-10', amountCents: -12300, transferAccountId: 'super-a', categoryId: 'holiday' });
      await home.createTransaction({ accountId: 'everyday', date: '2026-12-10', amountCents: -12400, transferAccountId: 'mortgage' });
    });
    const ask = jest.spyOn(home, 'updateTransaction');
    await openOne('Transfer to Super, Alex'); await fireEvent.press(button('Save')); await rest();
    await fireEvent.changeText(screen.getByLabelText('Search transactions'), ''); await rest(400);
    await press('Payment to Home loan'); await screen.findByText('Edit transaction');
    expect(screen.getByLabelText(/^Category, Home loan repayment/)).toBeTruthy();
    await fireEvent.press(button('Save')); await rest();
    expect(screen.queryByText('Edit transaction')).toBeNull();
    expect(ask).not.toHaveBeenCalled();
  });
  it('says what saving gives a loan payment stored with another category', async () => {
    await open({ importedTransfers: [{ budgetId: await HOME, accountId: 'everyday', transferAccountId: 'mortgage', date: '2026-12-10', amountCents: -5000, categoryId: 'holiday' }] });
    await toList(); await press('Payment to Home loan'); await screen.findByText('Edit transaction');
    expect(screen.getByText('Was Holiday. Save gives it Home loan repayment.')).toBeTruthy();
    const ask = jest.spyOn(home, 'updateTransaction');
    await fireEvent.press(button('Save')); await screen.findByText(/^Saved/);
    expect(ask.mock.calls).toEqual([[expect.any(String), {}]]); // the server gives it on any write
    expect((await all()).find((t) => t.transferAccountId === 'mortgage' && t.amountCents === -5000)!.transferCategory?.categoryName).toMatch(/Home loan repayment$/);
  });
  it('gives a loan\'s own row no category when a payee takes the place of its payment', async () => {
    let made = '';
    await open({}, async () => { made = (await home.createTransaction({ accountId: 'everyday', date: '2026-12-10', amountCents: -12300, transferAccountId: 'mortgage' })).id; });
    const ask = jest.spyOn(home, 'updateTransaction'), { other } = await pair(made);
    await openOne('Payment from Everyday');
    await fireEvent.press(button(/^Payee, /)); await screen.findByText('Corner Fruit Shop'); await pick('Corner Fruit Shop');
    expect(screen.queryByLabelText(/^Category/)).toBeNull();
    await fireEvent.press(button('Save')); await screen.findByText(/^Saved/);
    expect(ask.mock.calls).toEqual([[other!.id, { payeeName: 'Corner Fruit Shop', transferAccountId: null, categoryId: null, isIncome: false }]]);
  });
  it('shows the category of the card a payment is moved to', async () => {
    await open({}, async () => {
      await home.createAccount({ name: 'Second card', group: 'credit', openingCents: 0, asAt: '2026-12-01' });
      await home.createTransaction({ accountId: 'everyday', date: '2026-12-10', amountCents: -12300, transferAccountId: 'card' });
    });
    await openOne('Payment from Everyday');
    expect(screen.getByLabelText(/^Category, Credit card payment/)).toBeTruthy();
    await fireEvent.press(button('Account, Credit card')); await pick('Second card');
    expect(screen.queryByLabelText(/^Category, Credit card payment/)).toBeNull();
    expect(screen.getByLabelText(/^Category, Second card.*available/)).toBeTruthy();
  });
  it('drops a split when a transfer is chosen', async () => {
    await open(); await toList('Everyday');
    const create = jest.spyOn(home, 'createTransaction');
    await add(); await type('10');
    await fireEvent.press(button('Category, choose')); await press('Split between categories');
    for (const [n, name] of [['first', 'Groceries'], ['second', 'Household']] as const) { await fireEvent.press(button(new RegExp(`^.*, ${n} category of the split(,|$)`))); await pick(name); }
    await type('4'); await fireEvent.press(button('Done'));
    expect(button(/^Category, Split: /)).toBeTruthy();
    await transfers(); await pick('Transfer to Bills account');
    expect(screen.queryByLabelText(/^Category/)).toBeNull();
    await fireEvent.press(button('Save')); await screen.findByText('$10.00 moved to Bills account');
    expect(create.mock.calls[0]![0]).toEqual({ accountId: 'everyday', date: '2026-12-10', amountCents: -1000, transferAccountId: 'bills' });
  });
  it('keeps a category the person chose for a transfer that takes one', async () => {
    await open(); await toList('Everyday');
    const create = jest.spyOn(home, 'createTransaction');
    await add(); await type('10');
    await fireEvent.press(button('Category, choose')); await pick('Holiday');
    await transfers(); await pick('Transfer to Super, Alex');
    expect(button('Category, Holiday')).toBeTruthy();
    await fireEvent.press(button('Save')); await screen.findByText('$10.00 moved to Super, Alex');
    expect(create.mock.calls[0]![0]).toMatchObject({ transferAccountId: 'super-a', categoryId: 'holiday' });
  });
  it('offers only accounts to a tracking account\'s side, which holds nothing but transfers, and Unallocated from its other side', async () => {
    await open({}, async () => { await home.createTransaction({ accountId: 'everyday', date: '2026-12-10', amountCents: -12300, transferAccountId: 'super-a', categoryId: 'holiday' }); });
    await openOne('Transfer from Everyday');
    await fireEvent.press(button('Category, Holiday'));
    expect(screen.getByText('Unallocated')).toBeTruthy();
    await pick('Holiday');
    await fireEvent.press(button(/^Payee, /));
    expect(screen.getByText('Transfer or payment')).toBeTruthy();
    expect(screen.getByText('Transfer from Bills account')).toBeTruthy();
    expect(screen.queryByLabelText('Search payees')).toBeNull();
  });
  it('cannot be saved once the other account has closed, not even as spending from the category chosen', async () => {
    let made = '';
    await open({}, async () => { made = (await home.createAccount({ name: 'Shares', group: 'tracking', trackingKind: 'other', openingCents: 0, asAt: '2026-12-01' })).id; });
    await toList('Everyday');
    await add(); await type('10'); await transfers(); await pick('Transfer to Shares');
    await fireEvent.press(button('Category, choose')); await pick('Holiday');
    expect(button('Save')).toBeEnabled();
    await home.closeAccount(made);
    jest.setSystemTime(new Date(2026, 11, 10, 9, 20));
    await act(async () => { focusManager.setFocused(false); focusManager.setFocused(true); });
    await waitFor(() => expect(button('Save')).toBeDisabled());
    expect(button('Payee, choose')).toBeTruthy();
  });
  it('leaves out an account of a kind it does not know', async () => {
    await open({}, async () => {
      const real = home.listAccounts.bind(home);
      home.listAccounts = async () => (await real()).map((a) => (a.id === 'offset' ? { ...a, group: 'crypto' as never } : a));
    });
    await toList('Everyday'); await add(); await transfers();
    expect(screen.getByText('Transfer to Bills account')).toBeTruthy();
    expect(screen.queryByText(/ to Offset$/)).toBeNull();
  });
  it('turns a waiting bank transaction into a card payment and approves it', async () => {
    await open({ fed: [{ ...FED, amountCents: -7700, payeeName: 'CARD PAYMENT 0417' }] });
    const row = (await waiting()).transactions.find((t) => t.payeeName === 'CARD PAYMENT 0417')!, ask = jest.spyOn(home, 'updateTransaction');
    await toList(); await press('CARD PAYMENT 0417'); await screen.findByText('Edit transaction');
    await transfers(); await pick('Payment to Credit card');
    await fireEvent.press(button('Save and approve'));
    expect(await screen.findByText('Saved and approved. CARD PAYMENT 0417 will come in as Payment: Credit card.')).toBeTruthy();
    expect(ask.mock.calls).toEqual([[row.id, { transferAccountId: 'card', approveIfReady: true }]]);
  });
  it('deletes both sides, named as the list names it', async () => {
    let made = '';
    await open({}, async () => { made = (await home.createTransaction({ accountId: 'everyday', date: '2026-12-10', amountCents: -12300, transferAccountId: 'bills' })).id; });
    const { other } = await pair(made);
    await openOne('Transfer to Bills account');
    await press('Delete transaction');
    expect(await screen.findByText('Transfer to Bills account deleted')).toBeTruthy();
    expect((await all()).filter((t) => [made, other!.id].includes(t.id))).toHaveLength(0);
  });
  it('only shows a transfer with a closed account', async () => {
    let row = '';
    await open({}, async () => {
      row = (await home.createTransaction({ accountId: 'everyday', date: '2026-12-10', amountCents: -12300, transferAccountId: 'bills' })).id;
      const real = home.listAccounts.bind(home);
      home.listAccounts = async () => (await real()).map((a) => (a.id === 'bills' ? { ...a, isClosed: true } : a));
    }, 'Offset');
    expect(row).toBeTruthy();
    await toList(); await press('Transfer to another account');
    expect(await screen.findByText('A transfer with a closed account is changed on the website.')).toBeTruthy();
    expect(screen.queryByText('Edit transaction')).toBeNull();
  });
});

describe('adding', () => {
  const add = () => fireEvent.press(button('Add transaction'));
  it('saves what was typed, the payee\'s usual category filled in, to the account on screen', async () => {
    await open(); await toList('Credit card');
    const before = (await all()).length, create = jest.spyOn(home, 'createTransaction');
    await add(); await type('23.45');
    expect(button('Save')).toBeDisabled();
    await fireEvent.press(button('Payee, choose'));
    await fireEvent.changeText(screen.getByLabelText('Search payees'), 'corner');
    await pick('Corner Fruit Shop');
    expect(button('Category, Groceries')).toBeTruthy();
    expect(button('Account, Credit card')).toBeTruthy();
    await fireEvent.changeText(screen.getByLabelText('Note'), 'plums');
    await fireEvent.press(button('Save'));
    expect(await screen.findByText('$23.45 taken from Groceries')).toBeTruthy();
    expect(create).toHaveBeenCalledWith({ accountId: 'card', date: '2026-12-10', amountCents: -2345, payeeName: 'Corner Fruit Shop', memo: 'plums', categoryId: 'groceries' });
    expect(await all()).toHaveLength(before + 1);
    await press('Undo'); await screen.findByText('Undone');
    expect(await all()).toHaveLength(before);
  });
  it('adds a payee by a new name, on a day chosen from the calendar, and keeps a category chosen by hand', async () => {
    await open();
    const create = jest.spyOn(home, 'createTransaction');
    await add(); await type('5');
    await fireEvent.press(button('Category, choose'));
    await fireEvent.changeText(screen.getByLabelText('Search'), 'fuel'); await pick('Fuel');
    await fireEvent.press(button('Payee, choose'));
    await fireEvent.changeText(screen.getByLabelText('Search payees'), 'Harvest Lane Grocer');
    expect(screen.queryByText(/^Add “/)).toBeNull(); // while the payees are read, or after
    await screen.findByText('Harvest Lane Grocer');
    expect(screen.queryByText(/^Add “/)).toBeNull();
    await pick('Harvest Lane Grocer');
    expect(button('Category, Fuel')).toBeTruthy();
    await fireEvent.press(button('Payee, Harvest Lane Grocer'));
    await fireEvent.changeText(screen.getByLabelText('Search payees'), ' Roadside Stall '); await press('Add “Roadside Stall”');
    await fireEvent.press(button('Date, Today')); await fireEvent.press(button('Month before')); await fireEvent.press(button(/28 November 2026/));
    await fireEvent.press(button('Save'));
    await screen.findByText('$5.00 taken from Fuel');
    expect(create).toHaveBeenCalledWith({ accountId: expect.any(String), date: '2026-11-28', amountCents: -500, payeeName: 'Roadside Stall', categoryId: 'fuel' });
  });
  it('takes money in to Unallocated on a cash account, and drops that choice for a card', async () => {
    await open(); await toList('Everyday');
    const create = jest.spyOn(home, 'createTransaction');
    const toUnallocated = async () => { await fireEvent.press(button('Category, choose')); await pick('Unallocated'); };
    await add(); await press('Money in'); await type('100'); await toUnallocated();
    expect(button('Category, Unallocated')).toBeTruthy();
    await fireEvent.press(button('Account, Everyday')); await pick('Credit card');
    expect(button('Category, choose')).toBeTruthy();
    await fireEvent.press(button('Account, Credit card')); await pick('Everyday'); await toUnallocated();
    await fireEvent.press(button('Save'));
    expect(await screen.findByText('$100.00 added to Unallocated')).toBeTruthy();
    expect(create).toHaveBeenCalledWith({ accountId: 'everyday', date: '2026-12-10', amountCents: 10000, isIncome: true });
  });
  it('keeps the form and says to check the list when no answer comes, and sends it once', async () => {
    await open();
    const create = jest.fn(async (): Promise<Transaction> => { throw new TypeError('Network request failed'); });
    home.createTransaction = create;
    await add(); await type('7'); await fireEvent.press(button('Category, choose')); await pick('Household');
    await fireEvent.press(button('Save'));
    expect(await screen.findByText('No answer from your server. Check the list before saving again.')).toBeTruthy();
    expect(screen.getByText('$7.00')).toBeTruthy();
    expect(create).toHaveBeenCalledTimes(1);
  });
});

describe('changing a transaction', () => {
  const find = async (f: (t: AllAccountsRow) => boolean) => (await all()).find(f)!;
  const plain = (t: AllAccountsRow) => t.state === 'cleared' && !!t.categoryId && !t.transferAccountId && !t.splits.length && !t.isStartingBalance;
  /** Opens one row's form: found by its payee, then by its place among that payee's rows, which the list keeps in the server's order. */
  async function edit(t: AllAccountsRow) {
    await toList(); await search(t.payeeName!);
    const same = (await home.listAllTransactions({ search: t.payeeName!, limit: 100 })).transactions.filter((x) => !x.countsForAttention && x.payeeName === t.payeeName);
    await press(t.payeeName!, screen.getAllByText(t.payeeName!).length - same.length + same.findIndex((x) => x.id === t.id));
    await screen.findByText('Edit transaction');
  }
  it('sends only what was changed, from the row as it was opened', async () => {
    await open();
    const t = await find(plain), ask = jest.spyOn(home, 'updateTransaction');
    await edit(t);
    await fireEvent.press(button(/^Category, /)); await pick('Holiday');
    await fireEvent.press(button('Save'));
    expect(await screen.findByText('Saved.')).toBeTruthy();
    expect(ask.mock.calls).toEqual([[t.id, { categoryId: 'holiday' }]]);
  });
  it('types a new amount over the saved one, and moves the transaction to another account', async () => {
    await open();
    const t = await find((x) => plain(x) && x.accountId === 'everyday' && x.amountCents < 0), ask = jest.spyOn(home, 'updateTransaction');
    await edit(t);
    await fireEvent.press(button(/^Amount, /));
    await type('42.5');
    expect(screen.getByText('$42.50')).toBeTruthy();
    await fireEvent.press(button('Account, Everyday')); await pick('Credit card');
    await fireEvent.press(button('Save'));
    expect(await screen.findByText('Saved.')).toBeTruthy();
    expect(ask.mock.calls).toEqual([[t.id, { amountCents: -4250, accountId: 'card' }]]);
  });
  it('takes a figure off the saved amount with Delete', async () => {
    await open();
    const t = await find((x) => plain(x) && x.amountCents < 0);
    await edit(t);
    const shown = formatMoney(-t.amountCents);
    expect(screen.getByText(`−${shown}`)).toBeTruthy(); // said with more than its colour
    await fireEvent.press(button(`Amount, ${shown}, money out`));
    await fireEvent.press(button('Delete'));
    expect(screen.getByText(formatMoney(Math.floor(-t.amountCents / 10)))).toBeTruthy();
  });
  it('keeps what was typed while the list is read again, and sends the difference from the row as it was opened', async () => {
    await open();
    const t = await find(plain);
    await edit(t);
    await fireEvent.changeText(screen.getByLabelText('Note'), 'from the phone');
    await home.updateTransaction(t.id, { categoryId: 'holiday' }); // someone else, meanwhile
    await act(async () => { focusManager.setFocused(false); focusManager.setFocused(true); }); await rest(400);
    expect(screen.getByLabelText('Note').props.value).toBe('from the phone');
    const ask = jest.spyOn(home, 'updateTransaction');
    await fireEvent.press(button('Save'));
    await screen.findByText('Saved.');
    expect(ask.mock.calls).toEqual([[t.id, { memo: 'from the phone' }]]); // never their category put back
    expect((await find((x) => x.id === t.id)).categoryId).toBe('holiday');
  });
  it('asks no category of a loan\'s own row', async () => {
    let loan = '';
    await open({}, async () => {
      loan = (await home.listAccounts()).find((a) => a.group === 'loan' && !a.isClosed)!.id;
      await home.createTransaction({ accountId: loan, date: '2026-12-09', amountCents: -1500, payeeName: 'Loan fee' });
    });
    await toList(); await search('Loan fee'); await press('Loan fee');
    await screen.findByText('Edit transaction');
    expect(screen.queryByRole('button', { name: /^Category, / })).toBeNull();
    expect(button(/^Account, /)).toBeDisabled();
    const ask = jest.spyOn(home, 'updateTransaction');
    await fireEvent.changeText(screen.getByLabelText('Note'), 'yearly');
    await fireEvent.press(button('Save'));
    await screen.findByText('Saved.');
    expect(ask.mock.calls[0]![1]).toEqual({ memo: 'yearly' });
  });
  it('leaves alone a category a loan\'s own row already has, which this form does not show', async () => {
    let loan = '', id = '';
    await open({}, async () => {
      loan = (await home.listAccounts()).find((a) => a.group === 'loan' && !a.isClosed)!.id;
      id = (await home.createTransaction({ accountId: loan, date: '2026-12-09', amountCents: -1500, payeeName: 'Loan fee' })).id;
      const real = home.listAllTransactions.bind(home);
      home.listAllTransactions = async (q) => { const r = await real(q); return { ...r, transactions: r.transactions.map((t) => (t.id === id ? { ...t, categoryId: 'groceries', categoryName: 'Groceries' } : t)) }; };
    });
    await toList(); await search('Loan fee'); await press('Loan fee');
    const ask = jest.spyOn(home, 'updateTransaction');
    await fireEvent.changeText(screen.getByLabelText('Note'), 'yearly');
    await fireEvent.press(button('Save')); await screen.findByText('Saved.');
    expect(ask.mock.calls[0]![1]).toEqual({ memo: 'yearly' });
  });
  it('sends nothing when nothing was changed', async () => {
    await open();
    const ask = jest.spyOn(home, 'updateTransaction');
    await edit(await find(plain));
    await fireEvent.press(button('Save'));
    await waitFor(() => expect(screen.queryByText('Edit transaction')).toBeNull());
    expect(ask).not.toHaveBeenCalled();
  });
  it('approves a waiting one as it saves, though nothing was changed', async () => {
    await open({ fed: [{ ...FED, amountCents: -16730, payeeName: 'Corner Fruit Shop' }] }); await toList();
    const ask = jest.spyOn(home, 'updateTransaction');
    await fireEvent.press(button(/^Corner Fruit Shop, −\$167\.30, /));
    await fireEvent.press(button('Approve'));
    expect(await screen.findByText('Corner Fruit Shop approved')).toBeTruthy();
    expect(ask.mock.calls[0]![1]).toEqual({ approveIfReady: true });
  });
  it('opens a stored one as it is: the keys and Money out or in come only when its amount is pressed', async () => {
    await open({ fed: [{ ...FED, amountCents: -16730, payeeName: 'Corner Fruit Shop' }] }); await toList();
    await fireEvent.press(button(/^Corner Fruit Shop, −\$167\.30, /));
    expect(screen.queryByRole('button', { name: 'Double zero' })).toBeNull();
    expect(screen.queryByText('Money in')).toBeNull();
    expect(button('Approve')).toBeEnabled();
    await fireEvent.press(button('Amount, $167.30, money out'));
    expect(button('Double zero')).toBeTruthy();
    expect(screen.getByText('Money in')).toBeTruthy();
    expect(button('Approve')).toBeTruthy(); // nothing is changed yet
    await type('9');
    expect(button('Save and approve')).toBeEnabled();
    await fireEvent.press(button('Amount, $9.00, money out'));
    expect(screen.queryByRole('button', { name: 'Double zero' })).toBeNull();
  });
  it('opens one that still needs a category too, which is given there', async () => {
    await open({ fed: [{ ...FED, amountCents: -1250, payeeName: 'New Corner Shop' }] }); await toList();
    expect(button('Choose a category for New Corner Shop')).toBeTruthy();
    const ask = jest.spyOn(home, 'updateTransaction');
    await fireEvent.press(button(/^New Corner Shop, −\$12\.50, /));
    expect(screen.getByText('Edit transaction')).toBeTruthy();
    expect(button('Approve')).toBeDisabled();
    await fireEvent.press(button('Category, choose')); await pick('Household');
    await fireEvent.press(button('Save and approve'));
    expect(await screen.findByText('Saved and approved.')).toBeTruthy();
    expect(ask.mock.calls[0]![1]).toEqual({ categoryId: 'household', approveIfReady: true });
  });
  it('says Save and approve as soon as anything is changed', async () => {
    await open({ fed: [{ ...FED, amountCents: -16730, payeeName: 'Corner Fruit Shop' }] }); await toList();
    await fireEvent.press(button(/^Corner Fruit Shop, −\$167\.30, /));
    await fireEvent.changeText(screen.getByLabelText('Note'), 'plums');
    expect(button('Save and approve')).toBeTruthy();
    await fireEvent.changeText(screen.getByLabelText('Note'), '');
    expect(button('Approve')).toBeTruthy();
  });
  it('shows the keys at once when adding, where the amount is what is typed first', async () => {
    await open();
    await fireEvent.press(button('Add transaction'));
    expect(button('Double zero')).toBeTruthy();
    expect(screen.getByText('Money in')).toBeTruthy();
    expect(screen.queryByRole('button', { name: /^Amount, / })).toBeNull();
  });
  it('deletes one, which can be undone', async () => {
    await open();
    const t = await find(plain);
    await edit(t);
    await press('Delete transaction');
    expect(await screen.findByText(`${t.payeeName} deleted`)).toBeTruthy();
    expect((await all()).some((x) => x.id === t.id)).toBe(false);
    await press('Undo'); await screen.findByText('Undone');
    expect((await all()).some((x) => x.id === t.id)).toBe(true);
  });
  it('gives a reconciled one a new category and nothing else', async () => {
    await open();
    const t = await find((x) => x.state === 'reconciled' && !!x.categoryId && !x.transferAccountId && !x.splits.length), ask = jest.spyOn(home, 'updateTransaction');
    await edit(t);
    for (const name of [/^Payee, /, /^Account, /, /^Date, /]) expect(button(name)).toBeDisabled();
    expect(screen.getByLabelText('Note').props.editable).toBe(false);
    for (const gone of ['Delete transaction', 'Money in']) expect(screen.queryByText(gone)).toBeNull();
    expect(screen.queryByRole('button', { name: 'Double zero' })).toBeNull();
    expect(screen.getByText('The rest is changed on the website.')).toBeTruthy();
    await fireEvent.press(button(/^Category, /)); await pick('Holiday');
    await fireEvent.press(button('Save'));
    await screen.findByText('Saved.');
    expect(ask.mock.calls).toEqual([[t.id, { categoryId: 'holiday' }]]);
    expect((await find((x) => x.id === t.id)).state).toBe('reconciled');
  });
  it('shows a split that mixes money in and out to look at, with no way to change it here', async () => {
    await open({}, async () => {
      await home.createTransaction({ accountId: 'everyday', date: '2026-12-09', amountCents: -1000, payeeName: 'Mixed Shop', splits: [{ categoryId: 'groceries', amountCents: -1500 }, { categoryId: 'household', amountCents: 500 }] });
    });
    await toList(); await search('Mixed Shop'); await press('Mixed Shop');
    expect(await screen.findByText('This split is changed on the website.')).toBeTruthy();
    expect(screen.getByText('−$15.00')).toBeTruthy();
    expect(screen.queryByText('Save')).toBeNull();
  });
});

describe('splitting', () => {
  const line = (n: string) => button(new RegExp(`^.*, ${n} category of the split(,|$)`));
  const amount = (name: string) => screen.getByRole('button', { name: new RegExp(`^Amount for ${name}, `) });
  const choose = async (n: string, name: string) => { await fireEvent.press(line(n)); expect(screen.getByText(`Split: ${n} category`)).toBeTruthy(); await pick(name); };
  const spy = () => jest.spyOn(home, 'updateTransaction');
  /** Opens the split screen of a waiting $167.30 with no category, from the list's Other. */
  async function fromList() {
    await open({ fed: [{ ...FED, amountCents: -16730, payeeName: 'New Corner Shop' }] }); await toList();
    await fireEvent.press(button('Choose a category for New Corner Shop'));
    await press('Split between categories');
    expect(screen.getByText('Split New Corner Shop')).toBeTruthy();
  }
  it('gives the first category what the others leave, approves, and can be undone', async () => {
    await fromList();
    expect(screen.getAllByText('Choose a category').length).toBeGreaterThanOrEqual(2);
    expect(button('Done')).toBeDisabled();
    await choose('first', 'Groceries');
    expect(screen.queryByRole('button', { name: 'Double zero' })).toBeNull(); // nothing to type for the one that takes the rest
    await choose('second', 'Household'); await type('30');
    expect(amount('Groceries')).toHaveAccessibleName('Amount for Groceries, $137.30');
    const ask = spy();
    await fireEvent.press(button('Done'));
    expect(button('Category, Split: Groceries, Household')).toBeTruthy();
    expect(ask).not.toHaveBeenCalled();
    await fireEvent.press(button('Save and approve'));
    expect(await screen.findByText('Saved and approved.')).toBeTruthy();
    expect(ask.mock.calls[0]![1]).toEqual({ splits: [{ categoryId: 'groceries', amountCents: -13730 }, { categoryId: 'household', amountCents: -3000 }], approveIfReady: true });
    await press('Undo'); await screen.findByText('Undone');
    expect((await waiting()).transactions.some((t) => t.payeeName === 'New Corner Shop' && !t.splits.length)).toBe(true);
  });
  it('says what is left once the first amount is typed too, and adds it to the one being typed', async () => {
    await fromList();
    await choose('first', 'Groceries'); await choose('second', 'Household'); await type('30');
    await fireEvent.press(amount('Groceries')); await type('100');
    expect(screen.getByText('$37.30 left to split')).toBeTruthy();
    expect(button('Done')).toBeDisabled();
    await press('Add to Groceries');
    expect(amount('Groceries')).toHaveAccessibleName('Amount for Groceries, $137.30');
    expect(screen.queryByText(/left to split$/)).toBeNull();
    expect(button('Done')).toBeEnabled();
    await fireEvent.press(button('5')); // starts the amount again
    expect(amount('Groceries')).toHaveAccessibleName('Amount for Groceries, $0.05');
  });
  it('says when the others come to too much', async () => {
    await fromList();
    await choose('first', 'Groceries'); await choose('second', 'Household'); await type('200');
    expect(screen.getByText('$32.70 too much')).toBeTruthy();
    expect(button('Done')).toBeDisabled();
  });
  it('leaves the transaction as it was when the split is closed', async () => {
    await fromList();
    await choose('first', 'Groceries');
    await fireEvent.press(button('Close'));
    expect(button('Category, choose')).toBeTruthy();
    expect(button('Approve')).toBeDisabled();
  });
  it('starts from the category it has, takes a third, and goes back to one when the others are removed', async () => {
    await open(); await toList('Everyday');
    await fireEvent.press(button('Add transaction')); await type('50');
    await fireEvent.press(button('Category, choose')); await pick('Fuel');
    await fireEvent.press(button('Category, Fuel')); await press('Split between categories');
    expect(amount('Fuel')).toHaveAccessibleName('Amount for Fuel, $50.00');
    await choose('second', 'Household'); await type('10');
    await press('Add a category'); await pick('Holiday'); await type('5');
    expect(amount('Fuel')).toHaveAccessibleName('Amount for Fuel, $35.00');
    await fireEvent.press(button('Remove Fuel')); // the next one takes the rest
    expect(amount('Household')).toHaveAccessibleName('Amount for Household, $45.00');
    await fireEvent.press(button('Remove Household'));
    expect(button('Category, Holiday')).toBeTruthy();
    const create = jest.spyOn(home, 'createTransaction');
    await fireEvent.press(button('Save')); await screen.findByText('$50.00 taken from Holiday');
    expect(create.mock.calls[0]![0]).toEqual({ accountId: 'everyday', date: '2026-12-10', amountCents: -5000, categoryId: 'holiday' });
  });
  it('adds a split, money in as well as out, and asks for the amount first', async () => {
    await open(); await toList('Everyday');
    await fireEvent.press(button('Add transaction'));
    await fireEvent.press(button('Category, choose'));
    expect(screen.getByText('Enter the amount first')).toBeTruthy();
    await fireEvent.press(button('Close'));
    await press('Money in'); await type('20');
    await fireEvent.press(button('Category, choose')); await press('Split between categories');
    await choose('first', 'Groceries');
    await fireEvent.press(line('second')); expect(screen.queryByRole('button', { name: 'Unallocated' })).toBeNull(); await pick('Household'); await type('8');
    await fireEvent.press(button('Done'));
    const create = jest.spyOn(home, 'createTransaction');
    await fireEvent.press(button('Save'));
    expect(await screen.findByText('$20.00 added to Groceries and Household')).toBeTruthy();
    expect(create.mock.calls[0]![0]).toMatchObject({ amountCents: 2000, splits: [{ categoryId: 'groceries', amountCents: 1200 }, { categoryId: 'household', amountCents: 800 }] });
    expect(create.mock.calls[0]![0]).not.toHaveProperty('categoryId');
  });
  async function stored(amounts: [string, number, string?][]) {
    let id = '';
    await open({}, async () => { id = (await home.createTransaction({ accountId: 'everyday', date: '2026-12-09', amountCents: amounts.reduce((n, a) => n + a[1], 0), payeeName: 'Split Shop', splits: amounts.map(([categoryId, amountCents, memo]) => ({ categoryId, amountCents, ...(memo && { memo }) })) })).id; });
    await toList(); await search('Split Shop'); await press('Split Shop');
    await screen.findByText('Edit transaction');
    return id;
  }
  it('changes a stored split and keeps the notes its lines have', async () => {
    await stored([['groceries', -3000, 'fruit'], ['household', -1000, 'soap']]);
    const ask = spy();
    await fireEvent.press(button('Category, Split: Groceries, Household'));
    await fireEvent.press(amount('Household')); await type('15');
    expect(screen.getByText('$5.00 too much')).toBeTruthy();
    await fireEvent.press(amount('Groceries')); await type('25');
    await fireEvent.press(button('Done')); await fireEvent.press(button('Save')); await screen.findByText('Saved.');
    expect(ask.mock.calls[0]![1]).toEqual({ splits: [{ categoryId: 'groceries', amountCents: -2500, memo: 'fruit' }, { categoryId: 'household', amountCents: -1500, memo: 'soap' }] });
  });
  it('sends no lines when only something else of a split was changed, and nothing at all when nothing was', async () => {
    const id = await stored([['groceries', -3000, 'fruit'], ['household', -1000]]);
    const ask = spy();
    await fireEvent.press(button('Category, Split: Groceries, Household')); await fireEvent.press(button('Done'));
    await fireEvent.changeText(screen.getByLabelText('Note'), 'weekly');
    await fireEvent.press(button('Save')); await screen.findByText('Saved.');
    expect(ask.mock.calls).toEqual([[id, { memo: 'weekly' }]]);
  });
  it('will not save a stored split whose whole was changed until its lines add up again', async () => {
    await stored([['groceries', -3000], ['household', -1000]]);
    await fireEvent.press(button('Amount, $40.00, money out')); await type('45');
    expect(screen.getByText('$5.00 left')).toBeTruthy();
    expect(button('Save')).toBeDisabled();
    await fireEvent.press(button('Category, Split: Groceries, Household'));
    await fireEvent.press(amount('Groceries')); await press('Add to Groceries'); await fireEvent.press(button('Done'));
    const ask = spy();
    await fireEvent.press(button('Save')); await screen.findByText('Saved.');
    expect(ask.mock.calls[0]![1]).toEqual({ amountCents: -4500, splits: [{ categoryId: 'groceries', amountCents: -3500 }, { categoryId: 'household', amountCents: -1000 }] });
  });
  it('makes a stored split one category again', async () => {
    await stored([['groceries', -3000], ['household', -1000]]);
    await fireEvent.press(button('Category, Split: Groceries, Household')); await fireEvent.press(button('Remove Household'));
    const ask = spy();
    await fireEvent.press(button('Save')); await screen.findByText('Saved.');
    expect(ask.mock.calls[0]![1]).toEqual({ splits: [], categoryId: 'groceries' });
  });
  it('sends nothing when a split is opened, looked at and saved as it was', async () => {
    await stored([['groceries', -3000, 'fruit'], ['household', -1000]]);
    const ask = spy();
    await fireEvent.press(button('Category, Split: Groceries, Household')); await fireEvent.press(button('Done'));
    await fireEvent.press(button('Save'));
    await waitFor(() => expect(screen.queryByText('Edit transaction')).toBeNull());
    expect(ask).not.toHaveBeenCalled();
  });
  it('shows the note a line has, which taking the line away would lose', async () => {
    await stored([['groceries', -3000, 'fruit'], ['household', -1000, 'soap']]);
    await fireEvent.press(button('Category, Split: Groceries, Household'));
    for (const note of ['fruit', 'soap']) expect(screen.getByText(note)).toBeTruthy();
    expect(line('second')).toHaveAccessibleName(/^Household, second category of the split, .* available, soap$/);
  });
  it('is not offered on a reconciled transaction, whose lines the server keeps', async () => {
    await open();
    const t = (await all()).find((x) => x.state === 'reconciled' && !!x.categoryId && !x.transferAccountId && !x.splits.length)!;
    await toList(); await search(t.payeeName!);
    const at = (await home.listAllTransactions({ search: t.payeeName!, limit: 100 })).transactions.filter((x) => !x.countsForAttention && x.payeeName === t.payeeName);
    await press(t.payeeName!, screen.getAllByText(t.payeeName!).length - at.length + at.findIndex((x) => x.id === t.id));
    await fireEvent.press(button(/^Category, /));
    expect(screen.getByText('Living')).toBeTruthy();
    expect(screen.queryByText('Split between categories')).toBeNull();
  });
  it('is not offered from the list for a row the form cannot hold, and waits for an amount on one of nothing', async () => {
    await open({ loneLegs: [{ budgetId: await HOME, accountId: 'everyday', transferAccountId: 'super-a', date: '2026-12-10', amountCents: -5000, state: 'uncleared' }], fed: [{ ...FED, amountCents: 0, payeeName: 'Nothing Shop' }] });
    await toList();
    await fireEvent.press(button(/^(Choose a|Another) category for .*Super, Alex/));
    expect(screen.queryByText('Split between categories')).toBeNull();
    await fireEvent.press(button('Close'));
    await fireEvent.press(button('Choose a category for Nothing Shop'));
    expect(screen.getByText('Enter the amount first')).toBeTruthy();
  });
  it('says when the others leave the first category nothing', async () => {
    await fromList();
    await choose('first', 'Groceries'); await choose('second', 'Household'); await type('167.3');
    expect(screen.getByText('Nothing left for Groceries')).toBeTruthy();
    expect(button('Done')).toBeDisabled();
  });
  it('takes a figure off what is left when Delete is pressed on the first category, which then has its own', async () => {
    await fromList();
    await choose('first', 'Groceries'); await choose('second', 'Household'); await type('30');
    await fireEvent.press(amount('Groceries')); await fireEvent.press(button('Delete'));
    expect(amount('Groceries')).toHaveAccessibleName('Amount for Groceries, $13.73');
    expect(screen.getByText('$123.57 left to split')).toBeTruthy();
  });
  it('goes back a step at a time with Android\'s Back', async () => {
    const back: Parameters<typeof BackHandler.addEventListener>[1][] = [];
    jest.spyOn(BackHandler, 'addEventListener').mockImplementation((_, f) => { back.push(f); return { remove: () => { back.splice(back.indexOf(f), 1); } }; });
    await fromList();
    const press1 = () => act(async () => { expect(back.at(-1)!({} as never)).toBe(true); });
    await fireEvent.press(line('first')); await press1();
    expect(screen.getByText('Split New Corner Shop')).toBeTruthy();
    await press1(); expect(screen.getByText('Edit transaction')).toBeTruthy();
    await press1(); expect(screen.queryByText('Edit transaction')).toBeNull();
  });
  it('names a line whose category was hidden since, and still saves it as it is', async () => {
    const id = await stored([['fuel', -3000], ['household', -1000]]);
    await fireEvent.press(button('Close'));
    await home.hideCategory('2026-12', 'fuel');
    await act(async () => { focusManager.setFocused(false); focusManager.setFocused(true); }); jest.setSystemTime(new Date(2026, 11, 10, 9, 20));
    await act(async () => { focusManager.setFocused(false); focusManager.setFocused(true); }); await rest(500);
    await press('Split Shop');
    expect(button('Category, Split: Fuel, Household')).toBeTruthy();
    await fireEvent.changeText(screen.getByLabelText('Note'), 'x');
    const ask = spy();
    await fireEvent.press(button('Save')); await screen.findByText('Saved.');
    expect(ask.mock.calls).toEqual([[id, { memo: 'x' }]]);
  });
});

describe('someone who may only view', () => {
  it('sees the lists and nothing that changes them', async () => {
    let give: Parameters<NonNullable<FixtureOptions['giveAccess']>>[0] = () => undefined;
    await open({ viewer: 'member', giveAccess: (g) => { give = g; }, fed: [{ ...FED, amountCents: -500, payeeName: 'To Look At' }] });
    await act(async () => { give(id, 'view'); heardBy?.onBudgetViewOnly?.(id, 'You can view this budget.'); });
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Add transaction' })).toBeNull());
    expect(screen.queryByText(/to approve$/)).toBeNull();
    await toList();
    expect(screen.queryByRole('button', { name: /^Approve/ })).toBeNull();
    expect(screen.queryByText(/^Approve all/)).toBeNull();
    expect(screen.queryByRole('button', { name: /category for / })).toBeNull();
    await fireEvent.press(button(/^To Look At, /));
    expect(button('Close')).toBeTruthy();
    expect(screen.queryByText('Edit transaction')).toBeNull();
    expect(screen.queryByText(/on the website\.$/)).toBeNull();
  });
});

// Each found by the review of step 3 (docs/SPEC.md 4.41).
describe('what could go wrong', () => {
  /** Holds every change to a transaction until it is let go, in the order they were asked. */
  function holdEdits() {
    const real = home.updateTransaction.bind(home), sent: [string, unknown][] = [], go: (() => void)[] = [];
    home.updateTransaction = async (t, b) => { sent.push([t, b]); await new Promise<void>((done) => { go.push(done); }); return real(t, b); };
    return { sent, letGo: () => act(async () => { go.splice(0).forEach((f) => f()); }) };
  }
  const tick = (name: string) => screen.getByRole('button', { name: `Approve ${name}` });

  it('finds its approvals still marked when the page is left and opened again, so a category is never given twice', async () => {
    await open({ fed: [{ ...FED, amountCents: -400, payeeName: 'First Row' }, { ...FED, amountCents: -500, payeeName: 'Second Row' }] }, async () => {
      const t = (await waiting()).transactions.find((x) => x.payeeName === 'First Row')!;
      await home.updateTransaction(t.id, { categoryId: 'household' });
    });
    await toList();
    const { sent, letGo } = holdEdits();
    try {
      await fireEvent.press(tick('First Row'));
      await fireEvent.press(button('Choose a category for Second Row')); await pick('Fuel');
      await fireEvent.press(button('Back to accounts')); await toList();
      expect(tick('First Row')).toBeDisabled();
      expect(button('Choose a category for Second Row')).toBeDisabled();
      await fireEvent.press(button(/^Second Row, /));
      expect(screen.queryByText('Edit transaction')).toBeNull();
      expect(sent).toHaveLength(1);
      await letGo(); await waitFor(() => expect(sent).toHaveLength(2));
    } finally { await letGo(); await rest(); await letGo(); }
    expect(await screen.findByText('Approved in Fuel')).toBeTruthy();
    await rest(400);
    expect(sent.map(([, b]) => b)).toEqual([{ state: 'cleared' }, { categoryId: 'fuel', approveIfReady: true }]);
  });
  it('sends nothing that still waits once the person has signed out', async () => {
    await open({ fed: [1, 2].map((n) => ({ ...FED, amountCents: -100 * n, payeeName: 'Corner Fruit Shop' })) }); await toList();
    const { sent, letGo } = holdEdits();
    const ticks = screen.getAllByRole('button', { name: 'Approve Corner Fruit Shop' });
    await fireEvent.press(ticks[0]!); await fireEvent.press(ticks[1]!);
    await screen.unmount();
    await letGo(); await rest(300);
    expect(sent).toHaveLength(1);
  });
  it('sends nothing more from the moment Sign out is pressed, though the server has not answered that yet', async () => {
    await open({ fed: [1, 2].map((n) => ({ ...FED, amountCents: -100 * n, payeeName: 'Corner Fruit Shop' })) }); await toList();
    const { sent, letGo } = holdEdits();
    const ticks = screen.getAllByRole('button', { name: 'Approve Corner Fruit Shop' });
    await fireEvent.press(ticks[0]!); await fireEvent.press(ticks[1]!);
    await fireEvent.press(screen.getByRole('tab', { name: 'Budget' }));
    await fireEvent.press(button(/^Family|budgets and signing out/)); await press('Sign out');
    await letGo(); await rest(300);
    expect(sent).toHaveLength(1);
  });
  it('goes on sending approvals when a press of Sign out is turned away', async () => {
    await open({ fed: [1, 2].map((n) => ({ ...FED, amountCents: -100 * n, payeeName: 'Corner Fruit Shop' })) }); await toList();
    signingOut = () => undefined; // the app is busy with something else, and does nothing with the press
    const { sent, letGo } = holdEdits();
    try {
      const ticks = screen.getAllByRole('button', { name: 'Approve Corner Fruit Shop' });
      await fireEvent.press(ticks[0]!); await fireEvent.press(ticks[1]!);
      await fireEvent.press(screen.getByRole('tab', { name: 'Budget' }));
      await fireEvent.press(button(/^Family|budgets and signing out/)); await press('Sign out');
      await letGo(); await waitFor(() => expect(sent).toHaveLength(2));
    } finally { await letGo(); }
  });
  it.each([['saved', /^Category, /], ['deleted', null]] as const)('keeps a row it %s through its form unpressable until the list has been read again', async (_, change) => {
    await open({ fed: [{ ...FED, amountCents: -400, payeeName: 'New Corner Shop' }] }); await toList();
    await fireEvent.press(button(/^New Corner Shop, /));
    await screen.findByText('Edit transaction');
    if (change) { await fireEvent.press(button(change)); await pick('Holiday'); }
    const real = home.listAllTransactions.bind(home), give = jest.spyOn(home, 'updateTransaction');
    let letGo = () => undefined as void;
    const held = new Promise<void>((go) => { letGo = go; });
    home.listAllTransactions = async (q) => { const r = await real(q); await held; return r; };
    try {
      await fireEvent.press(change ? button('Save and approve') : screen.getByText('Delete transaction'));
      await waitFor(() => expect(screen.queryByText('Edit transaction')).toBeNull()); await rest();
      // Its chips, whichever the payee's categories now offer.
      const chips = screen.getAllByRole('button', { name: / for New Corner Shop$/ });
      for (const chip of chips) { expect(chip).toBeDisabled(); await fireEvent.press(chip); }
      expect(screen.queryByText('Category')).toBeNull();
      await fireEvent.press(button(/^New Corner Shop, /));
      expect(screen.queryByText('Edit transaction')).toBeNull();
      expect(give).toHaveBeenCalledTimes(change ? 1 : 0);
    } finally { letGo(); }
    await waitFor(() => expect(screen.queryAllByRole('button', { name: / for New Corner Shop$/ }).length).toBe(0));
  });
  it('lets a row its form could not change be pressed again at once', async () => {
    await open({ fed: [{ ...FED, amountCents: -400, payeeName: 'New Corner Shop' }] }); await toList();
    home.updateTransaction = async () => { throw new ApiError(400, 'That category cannot be used here.', null, null, { detail: 'x' }); };
    await fireEvent.press(button(/^New Corner Shop, /));
    await fireEvent.press(button(/^Category, /)); await pick('Holiday');
    await fireEvent.press(button('Save and approve'));
    expect(await screen.findByText('That category cannot be used here.')).toBeTruthy();
    await fireEvent.press(button('Close'));
    await waitFor(() => expect(screen.queryByText('Edit transaction')).toBeNull());
    for (const chip of screen.getAllByRole('button', { name: / for New Corner Shop$/ })) expect(chip).not.toBeDisabled();
  });
  it.each([['those that wait', true], ['all of them', undefined]])('draws an approved row once, when the read of %s lands last', async (_, last) => {
    await open({ fed: [1, 2, 3].map((n) => ({ ...FED, amountCents: -100 * n, payeeName: `Shop ${n}` })) }, async () => {
      for (const t of (await waiting()).transactions.filter((x) => /^Shop/.test(x.payeeName!))) await home.updateTransaction(t.id, { categoryId: 'household' });
    });
    await toList();
    const real = home.listAllTransactions.bind(home), complained = jest.spyOn(console, 'error').mockImplementation(() => undefined);
    let letGo = () => undefined as void;
    const held = new Promise<void>((go) => { letGo = go; });
    home.listAllTransactions = async (q) => { const r = await real(q); if (q.limit === 100 && q.attention === last) await held; return r; };
    try {
      await fireEvent.press(tick('Shop 2')); await screen.findByText('Shop 2 approved'); await rest(400);
      expect(screen.queryAllByText('Shop 2').length).toBeLessThanOrEqual(1);
    } finally { letGo(); }
    await rest(400);
    expect(screen.getAllByText('Shop 2')).toHaveLength(1);
    expect(screen.queryByRole('button', { name: 'Approve Shop 2' })).toBeNull();
    expect(complained.mock.calls.filter(([m]) => /same key/.test(String(m)))).toHaveLength(0);
  });
  it('opens nothing that writes between one approval and the next', async () => {
    await open({ fed: [1, 2].map((n) => ({ ...FED, amountCents: -100 * n, payeeName: 'Corner Fruit Shop' })) }); await toList();
    const { sent, letGo } = holdEdits();
    try {
      const ticks = screen.getAllByRole('button', { name: 'Approve Corner Fruit Shop' });
      await fireEvent.press(ticks[0]!); await fireEvent.press(ticks[1]!);
      for (let n = 1; n <= 2; n++) {
        await waitFor(() => expect(sent).toHaveLength(n));
        await fireEvent.press(button('Add transaction')); expect(screen.queryByText('Add transaction')).toBeNull();
        await press('Evergas'); expect(screen.queryByText('Edit transaction')).toBeNull();
        expect(screen.getByText('Your last change is still being saved.')).toBeTruthy();
        await letGo();
      }
    } finally { await letGo(); }
    await rest(400);
    await fireEvent.press(button('Add transaction')); expect(screen.getByText('Add transaction')).toBeTruthy();
  });
  it('keeps a row marked until the list has been read again', async () => {
    await open({ fed: [{ ...FED, amountCents: -400, payeeName: 'Corner Fruit Shop' }] }); await toList();
    const real = home.listAllTransactions.bind(home);
    let letGo = () => undefined as void;
    const held = new Promise<void>((go) => { letGo = go; });
    home.listAllTransactions = async (q) => { const r = await real(q); await held; return r; };
    try {
      await fireEvent.press(tick('Corner Fruit Shop'));
      await screen.findByText('Corner Fruit Shop approved'); await rest();
      expect(tick('Corner Fruit Shop')).toBeDisabled();
    } finally { letGo(); }
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Approve Corner Fruit Shop' })).toBeNull());
  });
  it('fills in and saves no category while the budget has not been read', async () => {
    await open({}, async () => {
      const real = home.searchPayees.bind(home);
      home.searchPayees = async (q) => (await real(q)).map((p) => ({ ...p, usedCategories: [...p.usedCategories, { ...p.usedCategories[0]!, categoryId: null }] }));
    });
    const create = jest.spyOn(home, 'createTransaction');
    home.getBudget = async () => { throw new TypeError('Network request failed'); };
    jest.setSystemTime(new Date(2027, 0, 1, 9, 0)); // a new month, which cannot be read
    await act(async () => { appState('active'); }); await rest(900);
    await fireEvent.press(button('Add transaction')); await type('5');
    await fireEvent.press(button('Payee, choose')); await screen.findByText('Corner Fruit Shop'); await pick('Corner Fruit Shop');
    expect(button('Category, choose')).toBeTruthy();
    expect(button('Save')).toBeDisabled();
    expect(create).not.toHaveBeenCalled();
  });
  it('saves no category that was hidden while the form was open', async () => {
    await open();
    await fireEvent.press(button('Add transaction')); await type('5');
    await fireEvent.press(button('Category, choose')); await pick('Fuel');
    expect(button('Save')).toBeEnabled();
    const real = home.getBudget.bind(home);
    home.getBudget = async (...a) => { const m = await real(...a); return { ...m, groups: m.groups.map((g) => ({ ...g, categories: g.categories.map((c) => (c.id === 'fuel' ? { ...c, isHidden: true } : c)) })) }; };
    jest.setSystemTime(new Date(2026, 11, 10, 9, 20));
    await act(async () => { focusManager.setFocused(false); focusManager.setFocused(true); });
    await waitFor(() => expect(button('Category, choose')).toBeTruthy());
    expect(button('Save')).toBeDisabled();
  });
  it('keeps the rows it has when a longer list cannot be read, under the words for it', async () => {
    await open({ fed: Array.from({ length: 130 }, (_, i) => ({ ...FED, amountCents: -100 - i, payeeName: `Shop ${i}` })) });
    await toList();
    const real = home.listAllTransactions.bind(home);
    home.listAllTransactions = async (q) => { if (q.search) throw new TypeError('Network request failed'); return real(q); };
    const rows = () => screen.queryAllByText(/^Shop \d+$/).length, before = rows();
    expect(before).toBeGreaterThan(0);
    await fireEvent.changeText(screen.getByLabelText('Search transactions'), 'shop'); await rest(1600);
    expect(await screen.findByText("Can't reach your server.")).toBeTruthy();
    expect(rows()).toBe(before);
  });
  it('shows the waiting rows in their days when only the read of them fails', async () => {
    await open({ fed: [{ ...FED, amountCents: -777, payeeName: 'Only Once' }] });
    const real = home.listAllTransactions.bind(home);
    home.listAllTransactions = async (q) => { if (q.attention && q.limit === 100) throw new ApiError(500, 'Something went wrong.', null, null, { detail: 'x' }); return real(q); };
    await press('All transactions'); await rest(500);
    expect(screen.getAllByText('Only Once')).toHaveLength(1);
  });
  it('shows an account of a kind it does not know, and opens its transactions to look at', async () => {
    await open({}, async () => {
      const real = home.listAccounts.bind(home);
      home.listAccounts = async () => (await real()).map((a) => (a.id === 'everyday' ? { ...a, group: 'term' as never } : a));
    });
    expect(screen.getByText('Other')).toBeTruthy();
    await toList('Everyday');
    await fireEvent.press(screen.getAllByText('Evergas')[0]!);
    expect(await screen.findByText('This transaction is changed on the website.')).toBeTruthy();
    expect(screen.queryByText('Delete transaction')).toBeNull();
  });
  it('approves a row of nothing, and asks for an amount on a new one', async () => {
    await open({ fed: [{ ...FED, amountCents: 0, payeeName: 'Corner Fruit Shop' }] }); await toList();
    await fireEvent.press(button(/^Corner Fruit Shop, \$0\.00, /));
    await fireEvent.press(button('Approve'));
    expect(await screen.findByText('Corner Fruit Shop approved')).toBeTruthy();
    await fireEvent.press(button('Add transaction'));
    await fireEvent.press(button('Category, choose')); await pick('Household');
    expect(button('Save')).toBeDisabled();
  });
  it.each([['nothing was changed', false, 'Not approved. Open it again to check it.'], ['it was changed', true, 'Saved, not approved.']])('says a row its form sends is not approved when %s and the server leaves it waiting', async (_, changing, words) => {
    await open({ fed: [{ ...FED, amountCents: -16730, payeeName: 'Corner Fruit Shop' }] }); await toList();
    const real = home.updateTransaction.bind(home);
    home.updateTransaction = async (t, b) => ({ ...(await real(t, { ...b, approveIfReady: false })), approvedNow: false });
    await fireEvent.press(button(/^Corner Fruit Shop, −\$167\.30, /));
    if (changing) { await fireEvent.press(button(/^Category, /)); await pick('Holiday'); }
    await fireEvent.press(button(changing ? 'Save and approve' : 'Approve'));
    expect(await screen.findByText(words)).toBeTruthy();
    expect(screen.queryByText('Saved.')).toBeNull();
  });
  it('says a row is saved, not approved, when the server leaves it waiting', async () => {
    await open(); await toList();
    const real = home.updateTransaction.bind(home);
    home.updateTransaction = async (t, b) => ({ ...(await real(t, { ...b, approveIfReady: false })), approvedNow: false });
    await fireEvent.press(screen.getAllByRole('button', { name: / for Harvest Lane Grocer$/ })[0]!);
    expect(await screen.findByText(/^Saved in /)).toBeTruthy();
    expect(screen.queryByText(/^Approved in /)).toBeNull();
  });
  it('takes a transfer whose other side is missing as the ordinary row it is', async () => {
    await open({ loneLegs: [{ budgetId: await HOME, accountId: 'everyday', transferAccountId: 'super-a', date: '2026-12-10', amountCents: -5000, state: 'uncleared' }] });
    await toList();
    const lone = (await waiting()).transactions.find((t) => t.loneLeg)!;
    expect(lone).toBeTruthy();
    const ask = jest.spyOn(home, 'updateTransaction');
    await fireEvent.press(button(/^(Choose a|Another) category for .*Super, Alex/)); await pick('Household');
    await waitFor(() => expect(ask).toHaveBeenCalledWith(lone.id, { categoryId: 'household', approveIfReady: true }));
  });
  it('ticks a loan payment whose category the server gives it', async () => {
    const loan = (await (await createFixtureApi({ signedIn: true }).forBudget(await HOME)).listAccounts()).find((a) => a.group === 'loan' && !a.isClosed)!;
    await open({ importedTransfers: [{ budgetId: await HOME, accountId: 'everyday', transferAccountId: loan.id, date: '2026-12-10', amountCents: -5000 }] });
    await toList();
    const row = (await waiting()).transactions.find((t) => t.tickGivesCategory)!;
    expect(row).toBeTruthy();
    const ask = jest.spyOn(home, 'updateTransaction');
    await fireEvent.press(button(new RegExp(`^Approve .*${loan.name}`)));
    await waitFor(() => expect(ask).toHaveBeenCalledWith(row.id, { state: 'cleared' }));
    await screen.findByText(/ approved$/);
  });
  it('makes room for the phone\'s keyboard, and puts the keypad away meanwhile', async () => {
    const heard: [string, (e: never) => void][] = [];
    const tell = (name: string, e: object) => act(async () => { heard.forEach(([on, f]) => { if (on === name) f(e as never); }); });
    const away = jest.spyOn(Keyboard, 'dismiss');
    const up = jest.spyOn(Keyboard, 'metrics').mockReturnValue({ height: 250 } as never); // left up by a search
    jest.spyOn(Keyboard, 'addListener').mockImplementation((name, f) => { heard.push([name, f as never]); return { remove: () => undefined } as never; });
    await open();
    await fireEvent.press(button('Add transaction'));
    const foot = () => StyleSheet.flatten(screen.getByTestId('sheet').props.style as never) as { paddingBottom: number };
    expect(foot().paddingBottom).toBe(250);
    expect(away).toHaveBeenCalledTimes(1);
    up.mockReturnValue(undefined);
    await tell('keyboardDidShow', { endCoordinates: { height: 300 } });
    expect(foot().paddingBottom).toBe(300);
    expect(screen.queryByRole('button', { name: 'Double zero' })).toBeNull();
    await tell('keyboardDidHide', {});
    expect(foot().paddingBottom).toBe(0);
    expect(button('Double zero')).toBeTruthy();
  });
});

it('asks its server for nothing, and reads nothing, that contract.json does not list', () => expect(missing()).toEqual([]));
