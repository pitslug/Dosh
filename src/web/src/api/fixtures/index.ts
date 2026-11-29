// An in-memory implementation of the API, for development and review before
// the server exists. It follows the contract's rules closely enough to drive
// every screen; it is not the engine and its budget figures are canned.
import { ApiError, type Api } from '../api';
import type {
  Account, AuthConfig, BudgetCategory, BudgetGroup, BudgetMonth, CategoryGroup, CategoryItem, Figures, Mode, Need,
  Payee, Scale, ScheduledItem, Transaction, UserSummary,
} from '../types';
import { orderRegister } from '../../register/logic';
import { addDays, parseIso, toIso } from '../../dates';
import {
  FIXTURE_FUNDED_WEEKS, FIXTURE_MONTH, FIXTURE_TODAY, FIXTURE_UNALLOCATED, FIXTURE_WEEKS_IN_MONTH, SEED_ACCOUNTS, SEED_GROUPS,
  seedScheduledItems, seedTransactions, type SeedCategory, type SeedGroup, type SeedLeaf, type SeedTransaction,
} from './seed';

/** Integer division rounded half away from zero. */
function roundDiv(a: number, b: number): number {
  const q = Math.floor(Math.abs(a) / b), r = Math.abs(a) % b;
  const v = r * 2 >= b ? q + 1 : q;
  return a < 0 ? -v : v;
}

const DIVISOR: Record<Scale, number> = { week: 52, fortnight: 26, month: 12, year: 1 };
const clone = <T>(v: T): T => structuredClone(v);
const wait = <T>(v: T): Promise<T> => new Promise((resolve) => setTimeout(() => resolve(clone(v)), 60));
const fail = (status: number, detail: string): Promise<never> =>
  new Promise((_, reject) => setTimeout(() => reject(new ApiError(status, detail)), 60));

export type SignInCase = 'both' | 'password' | 'sso' | 'setup';
export const SIGN_IN_CASES: [SignInCase, string][] = [
  ['both', 'Password and single sign-on'], ['password', 'Password only'], ['sso', 'Single sign-on only'], ['setup', 'First run'],
];
const CASE_KEY = 'fixtures-sign-in-case';
const SIGNED_IN_KEY = 'fixtures-signed-in';

function store(): Storage | null {
  try { return window.sessionStorage; } catch { return null; }
}
export function getSignInCase(): SignInCase {
  const v = store()?.getItem(CASE_KEY);
  return v === 'password' || v === 'sso' || v === 'setup' ? v : 'both';
}
export function setSignInCase(v: SignInCase): void { store()?.setItem(CASE_KEY, v); }

export interface FixtureOptions { onUnauthorised?: () => void; signedIn?: boolean }

export function createFixtureApi(options: FixtureOptions = {}): Api {
  const groups: SeedGroup[] = clone(SEED_GROUPS);
  let scheduled: ScheduledItem[] = seedScheduledItems();
  let txns: SeedTransaction[] = seedTransactions();
  const accounts = clone(SEED_ACCOUNTS);
  let unallocated = FIXTURE_UNALLOCATED;
  let signedIn = options.signedIn ?? store()?.getItem(SIGNED_IN_KEY) === 'yes';
  let weekCountWeekday: BudgetMonth['weekCountWeekday'] = 'friday';
  const payees = new Map<string, Payee>();
  const imported = new Map<string, string>();
  const tombstones = new Set<string>();
  let nextId = 1000;
  const newId = (prefix: string) => `${prefix}${++nextId}`;

  const setSignedIn = (v: boolean) => { signedIn = v; store()?.setItem(SIGNED_IN_KEY, v ? 'yes' : 'no'); };
  const onUnauthorised = options.onUnauthorised ?? (() => { /* the app shell redirects */ });

  for (const tx of txns) {
    if (tx.payeeName && !tx.isStartingBalance && !tx.transferAccountId && !tx.isIncome) {
      const key = tx.payeeName.toLowerCase();
      const p = payees.get(key) ?? { id: newId('p'), name: tx.payeeName, lastCategoryId: null };
      if (tx.categoryId) p.lastCategoryId = tx.categoryId;
      payees.set(key, p);
      tx.payeeId = p.id;
    }
  }

  // ---------- helpers ----------
  const allLeaves = (): SeedLeaf[] => groups.flatMap((g) => g.categories.flatMap((c) => c.items ?? (c.leaf ? [c.leaf] : [])));
  const leafById = (id: string) => allLeaves().find((l) => l.id === id);
  const categoryName = (id: string | null | undefined): string | null => {
    if (!id) return null;
    for (const g of groups) for (const c of g.categories) {
      if (c.id === id) return c.name;
      const item = c.items?.find((i) => i.id === id);
      if (item) return item.name;
    }
    return null;
  };
  const topLevel = (accountId: string) => txns.filter((t) => t.accountId === accountId);
  const accountView = (id: string): Account => {
    const a = accounts.find((x) => x.id === id);
    if (!a) throw new ApiError(404, 'There is no such account.');
    const rows = topLevel(id);
    const balance = a.group === 'tracking' ? a.valuation ?? 0 : rows.reduce((s, t) => s + t.amountCents, 0);
    const cleared = a.group === 'tracking' ? balance : rows.filter((t) => t.state !== 'uncleared').reduce((s, t) => s + t.amountCents, 0);
    return {
      id: a.id, name: a.name, group: a.group, trackingKind: a.trackingKind, balanceCents: balance, clearedBalanceCents: cleared,
      isClosed: a.isClosed, hasTransactions: rows.length > 0, paymentCategoryId: a.paymentCategoryId, lastReconciledAt: a.lastReconciledAt, loan: a.loan,
    };
  };
  const requireSignIn = <T>(fn: () => T | Promise<T>): Promise<T> => {
    if (!signedIn) { onUnauthorised(); return fail(401, 'Sign in first.'); }
    try {
      const v = fn();
      return v instanceof Promise ? v : wait(v);
    } catch (e) {
      return e instanceof ApiError ? fail(e.status, e.message) : Promise.reject(e);
    }
  };
  const txView = (t: SeedTransaction): Omit<Transaction, 'runningBalanceCents'> => ({
    ...t, categoryName: categoryName(t.categoryId),
    splits: t.splits.map((s) => ({ ...s, categoryName: categoryName(s.categoryId) ?? s.categoryName })),
  });
  const findTx = (id: string) => {
    const t = txns.find((x) => x.id === id);
    if (!t) throw new ApiError(404, 'There is no such transaction.');
    return t;
  };
  const seedAccount = (id: string) => {
    const a = accounts.find((x) => x.id === id);
    if (!a) throw new ApiError(404, 'There is no such account.');
    return a;
  };
  // categoriesView is defined further down; this only runs once setup is complete.
  const groupView = (id: string): CategoryGroup => {
    const g = categoriesView().find((x) => x.id === id);
    if (!g) throw new ApiError(404, 'There is no such group.');
    return g;
  };
  const needsCategory = (t: SeedTransaction) => !t.categoryId && !t.transferAccountId && !t.splits.length && !t.isIncome && !t.isStartingBalance;
  const rememberPayee = (name: string, categoryId: string | null) => {
    const key = name.toLowerCase();
    const p = payees.get(key) ?? { id: newId('p'), name, lastCategoryId: null };
    if (categoryId) p.lastCategoryId = categoryId;
    payees.set(key, p);
    return p;
  };

  // ---------- budget figures (canned, scaled the way the mock-up scales them) ----------
  const needOf = (l: SeedLeaf): Need => {
    if (!l.need) return null;
    if (l.need.kind === 'bill') return { kind: 'bill', scheduledItemId: 'si-' + l.id };
    return { kind: l.need.kind, amountCents: l.need.kind === 'weekly' ? l.need.perWeek : l.need.perMonth };
  };
  const annual = (l: SeedLeaf): number => {
    if (!l.need) return 0;
    if (l.need.kind === 'weekly') return l.need.perWeek * 52;
    if (l.need.kind === 'monthly') return l.need.perMonth * 12;
    return roundDiv(l.need.amount * 12, l.need.everyMonths);
  };
  const nowNeed = (l: SeedLeaf, scale: Scale): number => {
    if (scale === 'year') return annual(l);
    if (scale === 'month') return l.monthNeed;
    const weeks = scale === 'week' ? 1 : 2;
    if (l.need?.kind === 'weekly') return l.need.perWeek * weeks;
    return roundDiv(l.monthNeed * weeks, FIXTURE_WEEKS_IN_MONTH);
  };
  const leafFigures = (l: SeedLeaf, scale: Scale): Figures => ({
    neededCents: nowNeed(l, scale),
    planCents: roundDiv(annual(l), DIVISOR[scale]),
    allocatedCents: l.allocated,
    activityCents: -l.spent,
    availableCents: l.available,
    underfundedCents: Math.max(0, l.monthNeed - l.allocated),
    fundedWeeks: l.need ? l.cover : null,
    status: l.available < 0 ? 'overspent' : l.allocated < l.monthNeed ? 'short' : 'covered',
  });
  const sumFigures = (list: Figures[]): Figures => {
    const sum = (k: 'neededCents' | 'planCents' | 'allocatedCents' | 'activityCents' | 'availableCents' | 'underfundedCents') => list.reduce((t, f) => t + f[k], 0);
    const weeks = list.map((f) => f.fundedWeeks).filter((w): w is number => w !== null);
    const f: Figures = {
      neededCents: sum('neededCents'), planCents: sum('planCents'), allocatedCents: sum('allocatedCents'), activityCents: sum('activityCents'),
      availableCents: sum('availableCents'), underfundedCents: sum('underfundedCents'), fundedWeeks: weeks.length ? Math.min(...weeks) : null, status: 'covered',
    };
    f.status = list.some((x) => x.status === 'overspent') ? 'overspent' : list.some((x) => x.status === 'short') ? 'short' : 'covered';
    return f;
  };
  const budgetLeaf = (l: SeedLeaf, scale: Scale): BudgetCategory =>
    ({ id: l.id, name: l.name, kind: l.kind, need: needOf(l), dueDate: l.dueDate ?? null, figures: leafFigures(l, scale), items: [] });
  const budgetCategory = (c: SeedCategory, scale: Scale): BudgetCategory => {
    if (c.leaf) return budgetLeaf(c.leaf, scale);
    const items = (c.items ?? []).map((l) => budgetLeaf(l, scale));
    return { id: c.id, name: c.name, kind: 'normal', need: null, dueDate: null, figures: sumFigures(items.map((i) => i.figures)), items };
  };
  const budget = (month: string, scale: Scale, mode: Mode): BudgetMonth => {
    const bgroups: BudgetGroup[] = groups.map((g) => {
      const categories = g.categories.map((c) => budgetCategory(c, scale));
      return { id: g.id, name: g.name, totals: sumFigures(categories.map((c) => c.figures)), categories };
    });
    return {
      month, scale, mode, unallocatedCents: unallocated,
      incomeCents: txns.filter((t) => t.isIncome && t.date.startsWith(month)).reduce((s, t) => s + t.amountCents, 0),
      fundedAhead: { weeks: FIXTURE_FUNDED_WEEKS, until: toIso(addDays(parseIso(FIXTURE_TODAY), FIXTURE_FUNDED_WEEKS * 7)) },
      weeksInMonth: FIXTURE_WEEKS_IN_MONTH, weekCountWeekday,
      pays: scheduled.filter((s) => s.kind === 'pay' && s.isActive && s.nextDue)
        .map((s) => ({ scheduledItemId: s.id, name: s.name, amountCents: s.amountCents, nextDate: s.nextDue ?? '' })),
      groups: bgroups,
    };
  };

  const categoriesView = (): CategoryGroup[] => groups.map((g, gi) => ({
    id: g.id, name: g.name, sortOrder: gi,
    categories: g.categories.map((c, ci) => {
      const item = (l: SeedLeaf, i: number): CategoryItem => ({ id: l.id, name: l.name, kind: l.kind, sortOrder: i, isHidden: false, need: needOf(l) });
      return c.leaf ? { ...item(c.leaf, ci), items: [] }
        : { id: c.id, name: c.name, kind: 'normal' as const, sortOrder: ci, isHidden: false, need: null, items: (c.items ?? []).map(item) };
    }),
  }));

  const users: UserSummary[] = [{ id: 'u1', username: 'alex', displayName: 'Alex', isAdmin: true, isDisabled: false, hasPassword: true, hasOidc: false }];

  const reconcileNow = (accountId: string) => {
    let locked = 0;
    for (const t of topLevel(accountId)) if (t.state === 'cleared') { t.state = 'reconciled'; locked++; }
    const a = accounts.find((x) => x.id === accountId);
    if (a) a.lastReconciledAt = `${FIXTURE_TODAY}T12:00:00`;
    return locked;
  };

  return {
    // ---------- 4.1 ----------
    getAuthConfig: () => {
      const c = getSignInCase();
      const config: AuthConfig = {
        appName: 'Dosh', passwordEnabled: c !== 'sso', oidcEnabled: c === 'both' || c === 'sso', oidcLabel: 'Single sign-on', needsSetup: c === 'setup',
      };
      return wait(config);
    },
    setup: (body) => {
      if (getSignInCase() !== 'setup') return fail(409, 'This instance is already set up.');
      if (body.password.length < 10) return fail(400, 'Use a password of at least 10 characters.');
      const owner = users[0];
      if (owner) Object.assign(owner, { username: body.username, displayName: body.displayName });
      setSignInCase('both');
      setSignedIn(true);
      return wait(undefined);
    },
    login: (body) => {
      // Any username works; the password "wrong" shows the refusal message.
      if (!body.username || body.password === 'wrong') return fail(401, 'That username and password do not match.');
      setSignedIn(true);
      return wait(undefined);
    },
    logout: () => { setSignedIn(false); return wait(undefined); },
    getMe: () => requireSignIn(() => {
      const u = users[0];
      if (!u) throw new ApiError(401, 'Sign in first.');
      return { id: u.id, username: u.username, displayName: u.displayName, isAdmin: u.isAdmin };
    }),
    oidcStartUrl: (returnUrl) => {
      // No provider in fixtures: signing in by SSO lands straight back in the app.
      setSignedIn(true);
      return returnUrl.startsWith('/') && !returnUrl.startsWith('//') ? returnUrl : '/';
    },
    listUsers: () => requireSignIn(() => users),
    createUser: (body) => requireSignIn(() => {
      const u: UserSummary = { id: newId('u'), username: body.username, displayName: body.displayName, isAdmin: body.isAdmin, isDisabled: false, hasPassword: !!body.password, hasOidc: false };
      users.push(u);
      return u;
    }),
    updateUser: (id, body) => requireSignIn(() => {
      const u = users.find((x) => x.id === id);
      if (!u) throw new ApiError(404, 'There is no such user.');
      Object.assign(u, { ...body, hasPassword: u.hasPassword || !!body.password });
      delete (u as { password?: string }).password;
      return u;
    }),

    // ---------- 4.2 ----------
    listAccounts: () => requireSignIn(() => accounts.map((a) => accountView(a.id))),
    createAccount: (body) => requireSignIn(() => {
      const id = newId('acct');
      let paymentCategoryId: string | null = null;
      if (body.group === 'credit' || body.group === 'loan') {
        paymentCategoryId = newId('cat');
        const debt = groups.find((g) => g.id === 'debt');
        debt?.categories.push({ id: paymentCategoryId, name: `${body.name} payment`, leaf: {
          id: paymentCategoryId, name: `${body.name} payment`, kind: body.group === 'credit' ? 'cardPayment' : 'loanPayment',
          need: body.loan ? { kind: 'monthly', perMonth: body.loan.repaymentCents } : null,
          monthNeed: body.loan?.repaymentCents ?? 0, allocated: 0, spent: 0, available: 0, cover: 0,
        } });
      }
      accounts.push({
        id, name: body.name, group: body.group, trackingKind: body.trackingKind ?? null, isClosed: false, paymentCategoryId,
        lastReconciledAt: null, loan: body.loan ?? null, valuation: body.group === 'tracking' ? body.openingCents : undefined,
      });
      if (body.group !== 'tracking' && body.openingCents !== 0) {
        txns.push({ id: newId('t'), accountId: id, date: body.asAt, amountCents: body.openingCents, payeeId: null, payeeName: 'Starting balance',
          categoryId: null, categoryName: null, memo: null, state: 'cleared', needsApproval: false, isIncome: false, isStartingBalance: true,
          transferAccountId: null, splits: [] });
      }
      return accountView(id);
    }),
    updateAccount: (id, body) => requireSignIn(() => {
      const a = accounts.find((x) => x.id === id);
      if (!a) throw new ApiError(404, 'There is no such account.');
      if (body.group && body.group !== a.group && topLevel(id).length) throw new ApiError(409, 'The kind cannot change once the account has transactions.');
      if (body.name !== undefined) a.name = body.name;
      if (body.group) a.group = body.group;
      if (body.trackingKind !== undefined) a.trackingKind = body.trackingKind;
      if (body.loan) a.loan = body.loan;
      return accountView(id);
    }),
    closeAccount: (id) => requireSignIn(() => {
      const view = accountView(id);
      if (view.balanceCents !== 0) throw new ApiError(409, 'Bring the balance to zero first.');
      seedAccount(id).isClosed = true;
      return accountView(id);
    }),
    reopenAccount: (id) => requireSignIn(() => {
      accountView(id);
      seedAccount(id).isClosed = false;
      return accountView(id);
    }),
    reconcileAccount: (id, body) => requireSignIn(() => {
      let cleared = accountView(id).clearedBalanceCents;
      if (cleared !== body.bankBalanceCents && body.addBalancingTransaction) {
        txns.push({ id: newId('t'), accountId: id, date: FIXTURE_TODAY, amountCents: body.bankBalanceCents - cleared, payeeId: null,
          payeeName: 'Balancing transaction', categoryId: null, categoryName: null, memo: null, state: 'cleared', needsApproval: false,
          isIncome: true, isStartingBalance: false, transferAccountId: null, splits: [] });
        cleared = body.bankBalanceCents;
      }
      if (cleared !== body.bankBalanceCents) return { reconciled: false, differenceCents: body.bankBalanceCents - cleared, lockedCount: 0 };
      return { reconciled: true, differenceCents: 0, lockedCount: reconcileNow(id) };
    }),

    // ---------- 4.3 ----------
    listCategories: () => requireSignIn(categoriesView),
    createCategoryGroup: (body) => requireSignIn(() => {
      const g: SeedGroup = { id: newId('g'), name: body.name, categories: [] };
      groups.push(g);
      return groupView(g.id);
    }),
    updateCategoryGroup: (id, body) => requireSignIn(() => {
      const g = groups.find((x) => x.id === id);
      if (!g) throw new ApiError(404, 'There is no such group.');
      g.name = body.name;
      return groupView(id);
    }),
    createCategory: (body) => requireSignIn(() => {
      const g = groups.find((x) => x.id === body.groupId);
      if (!g) throw new ApiError(404, 'There is no such group.');
      const leaf: SeedLeaf = { id: newId('cat'), name: body.name, kind: 'normal', need: null, monthNeed: 0, allocated: 0, spent: 0, available: 0, cover: 0 };
      const parent = body.parentId ? g.categories.find((c) => c.id === body.parentId) : undefined;
      if (parent) {
        if (parent.leaf) { parent.items = [{ ...parent.leaf, id: newId('cat') }]; delete parent.leaf; }
        parent.items = [...(parent.items ?? []), leaf];
      } else g.categories.push({ id: leaf.id, name: leaf.name, leaf });
      return { id: leaf.id, name: leaf.name, kind: 'normal', sortOrder: 0, isHidden: false, need: null, items: [] };
    }),
    updateCategory: (id, body) => requireSignIn(() => {
      const leaf = leafById(id);
      if (!leaf) throw new ApiError(404, 'There is no such category.');
      leaf.name = body.name;
      return { id, name: leaf.name, kind: leaf.kind, sortOrder: 0, isHidden: false, need: needOf(leaf), items: [] };
    }),
    deleteCategory: (id) => requireSignIn(() => {
      const leaf = leafById(id);
      if (!leaf) throw new ApiError(404, 'There is no such category.');
      if (leaf.kind !== 'normal') throw new ApiError(409, 'A payment category belongs to its account and cannot be deleted.');
      if (leaf.allocated || txns.some((t) => t.categoryId === id)) throw new ApiError(409, 'This category has transactions or allocations.');
      for (const g of groups) g.categories = g.categories.filter((c) => c.id !== id).map((c) => (c.items ? { ...c, items: c.items.filter((i) => i.id !== id) } : c));
    }),
    setNeed: (id, body) => requireSignIn(() => {
      const leaf = leafById(id);
      if (!leaf) throw new ApiError(404, 'There is no such category.');
      leaf.need = body === null ? null : body.kind === 'weekly' ? { kind: 'weekly', perWeek: body.amountCents } : { kind: 'monthly', perMonth: body.amountCents };
      leaf.monthNeed = body === null ? 0 : body.kind === 'weekly' ? body.amountCents * FIXTURE_WEEKS_IN_MONTH : body.amountCents;
    }),
    listScheduledItems: () => requireSignIn(() => scheduled),
    createScheduledItem: (body) => requireSignIn(() => {
      const item: ScheduledItem = { ...body, id: newId('si'), nextDue: body.schedule.anchor };
      scheduled.push(item);
      return item;
    }),
    updateScheduledItem: (id, body) => requireSignIn(() => {
      const item = scheduled.find((s) => s.id === id);
      if (!item) throw new ApiError(404, 'There is no such scheduled item.');
      Object.assign(item, body);
      return item;
    }),
    deleteScheduledItem: (id) => requireSignIn(() => { scheduled = scheduled.filter((s) => s.id !== id); }),

    // ---------- 4.4 ----------
    getRegister: (accountId, q) => requireSignIn(() => {
      accountView(accountId);
      const ordered = orderRegister(topLevel(accountId).map(txView));
      const transactions = ordered.filter((t) =>
        (q.includeReconciled !== false || t.state !== 'reconciled') && (!q.from || t.date >= q.from) && (!q.to || t.date <= q.to));
      const horizon = toIso(addDays(parseIso(FIXTURE_TODAY), 31));
      const expected = scheduled
        .filter((s) => s.isActive && s.accountId === accountId && s.nextDue && s.nextDue >= FIXTURE_TODAY && s.nextDue <= horizon)
        .map((s) => ({ scheduledItemId: s.id, date: s.nextDue ?? '', name: s.name,
          amountCents: s.kind === 'bill' ? -s.amountCents : s.amountCents, categoryId: s.categoryId }));
      return { transactions, expected };
    }),
    createTransaction: (body) => requireSignIn(() => {
      accountView(body.accountId);
      const payee = body.payeeName ? rememberPayee(body.payeeName, body.categoryId ?? null) : null;
      const t: SeedTransaction = {
        id: newId('t'), accountId: body.accountId, date: body.date, amountCents: body.amountCents, payeeId: payee?.id ?? null, payeeName: payee?.name ?? null,
        categoryId: body.categoryId ?? null, categoryName: null, memo: body.memo ?? null, state: body.cleared ? 'cleared' : 'uncleared',
        needsApproval: false, isIncome: body.isIncome ?? false, isStartingBalance: false, transferAccountId: body.transferAccountId ?? null,
        splits: (body.splits ?? []).map((s) => ({ id: newId('s'), categoryId: s.categoryId, categoryName: '', amountCents: s.amountCents, memo: s.memo ?? null })),
      };
      txns.push(t);
      return { ...txView(t), runningBalanceCents: 0 };
    }),
    updateTransaction: (id, body) => requireSignIn(() => {
      const t = findTx(id);
      if ('unlock' in body) {
        if (t.state === 'reconciled') t.state = 'cleared';
      } else if (t.state === 'reconciled') {
        throw new ApiError(409, 'Reconciled. Unlock it first to change it.');
      } else if ('state' in body) {
        if (body.state === 'reconciled') throw new ApiError(400, 'A transaction is reconciled by reconciling its account.');
        if (body.state === 'cleared' && needsCategory(t)) throw new ApiError(400, 'Choose a category first. It cannot be approved without one.');
        t.state = body.state;
        if (body.state === 'cleared') t.needsApproval = false;
      } else {
        if (body.date !== undefined) t.date = body.date;
        if (body.amountCents !== undefined) t.amountCents = body.amountCents;
        if (body.memo !== undefined) t.memo = body.memo;
        if (body.isIncome !== undefined) t.isIncome = body.isIncome;
        if (body.categoryId !== undefined) { t.categoryId = body.categoryId; if (body.categoryId) t.isIncome = false; }
        if (body.payeeName !== undefined) { const p = rememberPayee(body.payeeName, t.categoryId); t.payeeId = p.id; t.payeeName = p.name; }
        else if (t.payeeName && t.categoryId) rememberPayee(t.payeeName, t.categoryId);
      }
      return { ...txView(t), runningBalanceCents: 0 };
    }),
    deleteTransaction: (id) => requireSignIn(() => {
      const t = findTx(id);
      if (t.state === 'reconciled') throw new ApiError(409, 'Reconciled. Unlock it first to change it.');
      for (const [importId, txId] of imported) if (txId === id) { tombstones.add(`${t.accountId}|${importId}`); imported.delete(importId); }
      txns = txns.filter((x) => x.id !== id);
    }),
    bulkTransactions: (body) => requireSignIn(() => {
      let changed = 0, skippedReconciled = 0, skippedNoCategory = 0;
      const remove = new Set<string>();
      for (const id of body.ids) {
        const t = txns.find((x) => x.id === id);
        if (!t) continue;
        if (t.state === 'reconciled') { skippedReconciled++; continue; }
        switch (body.action) {
          case 'clear':
            if (t.state === 'uncleared' && needsCategory(t)) { skippedNoCategory++; continue; }
            t.state = 'cleared'; t.needsApproval = false; break;
          case 'unclear': t.state = 'uncleared'; break;
          case 'setCategory':
            if (t.transferAccountId || t.splits.length) continue;
            t.categoryId = body.categoryId ?? null; t.isIncome = false; break;
          case 'delete': remove.add(id); break;
        }
        changed++;
      }
      txns = txns.filter((x) => !remove.has(x.id));
      return { changed, skippedReconciled, skippedNoCategory };
    }),
    searchPayees: (query) => requireSignIn(() => {
      const q = query.trim().toLowerCase();
      const list = [...payees.values()];
      const prefix = list.filter((p) => p.name.toLowerCase().startsWith(q));
      const rest = list.filter((p) => !p.name.toLowerCase().startsWith(q) && p.name.toLowerCase().includes(q));
      return [...prefix, ...rest].sort((a, b) => Number(!a.name.toLowerCase().startsWith(q)) - Number(!b.name.toLowerCase().startsWith(q)) || a.name.localeCompare(b.name)).slice(0, 20);
    }),

    // ---------- 4.5 ----------
    ingest: (accountId, body) => requireSignIn(() => {
      accountView(accountId);
      let created = 0, duplicates = 0;
      const results = body.transactions.map((row) => {
        if (tombstones.has(`${accountId}|${row.importId}`)) { duplicates++; return { importId: row.importId, status: 'previouslyDeleted' as const, transactionId: null }; }
        const existing = imported.get(row.importId);
        if (existing) { duplicates++; return { importId: row.importId, status: 'duplicate' as const, transactionId: existing }; }
        const p = rememberPayee(row.payeeName, null);
        const t: SeedTransaction = { id: newId('t'), accountId, date: row.date, amountCents: row.amountCents, payeeId: p.id, payeeName: p.name,
          categoryId: p.lastCategoryId, categoryName: null, memo: row.memo ?? null, state: 'uncleared', needsApproval: true, isIncome: false,
          isStartingBalance: false, transferAccountId: null, splits: [] };
        txns.push(t);
        imported.set(row.importId, t.id);
        created++;
        return { importId: row.importId, status: 'created' as const, transactionId: t.id };
      });
      return { created, duplicates, results };
    }),

    // ---------- 4.6 ----------
    getBudget: (month, scale, mode) => requireSignIn(() => budget(month, scale, mode)),
    setAllocation: (month, id, allocatedCents) => requireSignIn(() => {
      const leaf = leafById(id);
      if (!leaf) throw new ApiError(404, 'There is no such category.');
      if (month === FIXTURE_MONTH) {
        const delta = allocatedCents - leaf.allocated;
        leaf.allocated = allocatedCents; leaf.available += delta; unallocated -= delta;
      }
      return budget(month, 'month', 'now');
    }),
    fundUnderfunded: (month, categoryIds) => requireSignIn(() => {
      let left = Math.max(0, unallocated), moved = 0;
      const funded: { categoryId: string; amountCents: number }[] = [];
      for (const l of allLeaves()) {
        if (!left) break;
        if (categoryIds && !categoryIds.includes(l.id)) continue;
        const short = Math.max(0, l.monthNeed - l.allocated);
        if (!short) continue;
        const give = Math.min(short, left);
        l.allocated += give; l.available += give; left -= give; moved += give;
        funded.push({ categoryId: l.id, amountCents: give });
      }
      unallocated -= moved;
      return { allocatedCents: moved, funded, month: budget(month, 'month', 'now') };
    }),
    getRunway: () => requireSignIn(() => ({ periods: [], rows: [], fundedUntil: toIso(addDays(parseIso(FIXTURE_TODAY), FIXTURE_FUNDED_WEEKS * 7)) })),

    // ---------- 4.7 ----------
    getSettings: () => requireSignIn(() => ({ weekCountWeekday })),
    updateSettings: (body) => requireSignIn(() => { weekCountWeekday = body.weekCountWeekday; return { weekCountWeekday }; }),
  };
}
