import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import type { Account, VersionView } from '../api/types';
import type { Api } from '../api/api';
import { ApiError } from '../api/api';

// The panel reads the server's accounts and nothing else: no register, no rows. The counts here match no rows at all,
// so a dot can only come from the server's attentionCount.
const served = vi.hoisted(() => ({
  accounts: [] as Account[],
  version: undefined as VersionView | undefined,
  appName: 'Household Budget' as string | undefined,
  /** Install's answers, first first: a version for 202 (from 4.5.6), an answer, an error for a refusal, or 'hold' until `release`. */
  install: [] as (string | { from: string; version: string } | Error | 'hold')[],
  installs: 0,
  release: null as ((v: { from: string; version: string }) => void) | null,
  /** The installing screen's reads: null holds them for ever (the default); otherwise what they answer. */
  serverVersion: null as string | null,
  polls: 0,
  /** Check for updates (SPEC 4.36): the press's answers, first first (a since, or an error for a refusal). */
  check: [] as (string | Error)[],
  checks: 0,
  /** The version reads a check makes, first first: a read, or 'hold' for one that never answers. The last is repeated. */
  reads: [] as (VersionView | 'hold')[],
  readCount: 0,
  /** The signal each check read was given, in order. */
  signals: [] as (AbortSignal | undefined)[],
}));
vi.mock('../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../api')>();
  const api = {
    installUpdate: () => {
      served.installs++;
      const next = served.install.shift() ?? '4.6.0';
      if (next === 'hold') return new Promise<{ from: string; version: string }>((resolve) => { served.release = resolve; });
      if (next instanceof Error) return Promise.reject(next);
      return Promise.resolve(typeof next === 'string' ? { from: '4.5.6', version: next } : next);
    },
    checkForUpdates: () => {
      served.checks++;
      const next = served.check.shift() ?? '2026-12-19T01:00:00.000+00:00';
      return next instanceof Error ? Promise.reject(next) : Promise.resolve({ since: next });
    },
    getVersion: (signal?: AbortSignal) => {
      served.readCount++;
      served.signals.push(signal);
      const next = served.reads.length > 1 ? served.reads.shift() : served.reads[0];
      if (next === undefined || next === 'hold') return new Promise<VersionView>(() => {});
      return Promise.resolve(next);
    },
    serverAnswers: () => served.serverVersion === null ? new Promise<boolean>(() => {}) : Promise.resolve(true),
    pollVersion: () => {
      if (served.serverVersion === null) return new Promise<VersionView>(() => {});
      served.polls++;
      return Promise.resolve({ version: served.serverVersion } as VersionView);
    },
  } as unknown as Api;
  return { ...real, useFixtures: false, api };
});
vi.mock('../queries', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../queries')>()),
  useAccounts: () => ({ data: served.accounts }),
  useVersion: () => ({ data: served.version }),
  useAuthConfig: () => ({ data: served.appName === undefined ? undefined : { appName: served.appName } }),
}));

const { AccountsPanel, ACCOUNT_EDIT_HINT } = await import('./AccountsPanel');
const withHint = (d: string) => `${d} ${ACCOUNT_EDIT_HINT}`;
const { BudgetScope } = await import('../budgets/scope');
const { ToastProvider } = await import('../ui/Toast');
const { INSTALLING_KEY, installFailed, readInstall, resetUpdateInstall, startInstalling } = await import('./updateInstall');
const { CHECK_GIVE_UP_MS, CHECK_POLL_MS, CHECK_READ_MS, DOWNLOAD_GIVE_UP_MS, DOWNLOAD_POLL_MS, UP_TO_DATE_MS } = await import('./VersionCheck');

const account = (id: string, name: string, attentionCount: number, extra: Partial<Account> = {}): Account => ({
  id, budgetId: 'b1', name, group: 'cash', trackingKind: null, balanceCents: 1000, clearedBalanceCents: 1000, toApproveCents: 0, notClearedCents: 0, isClosed: false,
  hasTransactions: true, attentionCount, paymentCategoryId: null, lastReconciledAt: null, loan: null, bankFeed: null, bankFeedStopped: false, owingTodayCents: null, ...extra,
});

const edited = vi.fn();
const { QueryClient, QueryClientProvider } = await import('@tanstack/react-query');
let client = new QueryClient();
function show(accounts: Account[]) {
  served.accounts = accounts;
  client = new QueryClient({ defaultOptions: { queries: { gcTime: Infinity } } });
  // Someone who may change the budget: view only is ViewOnly.test.tsx's.
  client.setQueryData(['budgets'], [{ id: 'b1', name: 'Home', weekCountWeekday: 'friday', createdAt: '2026-01-01T00:00:00Z', canEdit: true }]);
  render(
    <QueryClientProvider client={client}>
    <ToastProvider>
      <MemoryRouter>
        <BudgetScope.Provider value="b1">
          <AccountsPanel activeId={undefined} onAdd={null} onEdit={edited} />
        </BudgetScope.Provider>
      </MemoryRouter>
    </ToastProvider>
    </QueryClientProvider>,
  );
}
const ATTENTION = 'Holds transactions to approve or categorise';
/** An account's link, found by its accessible name: the account's name and nothing else. */
const link = (name: string) => screen.getByRole('link', { name });
const row = (name: string) => link(name).closest('.acct') as HTMLElement;
const dotIn = (el: HTMLElement) => el.querySelector<HTMLElement>('.att');
/** A group's heading button, by the group's label at the start of its name. */
const heading = (label: string) => screen.getByRole('button', { name: new RegExp(`^. ${label}`) });

afterEach(() => {
  cleanup(); served.version = undefined; served.appName = 'Household Budget'; edited.mockClear(); vi.useRealTimers();
  served.install = []; served.installs = 0; served.release = null; served.serverVersion = null; served.polls = 0;
  served.check = []; served.checks = 0; served.reads = []; served.readCount = 0; served.signals = [];
  resetUpdateInstall(); sessionStorage.clear();
});

describe('the attention dot in the accounts panel', () => {
  it('names each account link by the account alone, and describes it with how many wait, singular and plural', () => {
    show([account('a1', 'Everyday', 1), account('a2', 'Savings', 2), account('a3', 'Bills', 0)]);
    expect(screen.getByRole('link', { name: 'Everyday', description: withHint('1 transaction to approve or categorise') })).toBeTruthy();
    expect(screen.getByRole('link', { name: 'Savings', description: withHint('2 transactions to approve or categorise') })).toBeTruthy();
    expect(screen.getByRole('link', { name: 'Bills', description: ACCOUNT_EDIT_HINT })).toBeTruthy();
  });

  it('keeps the dot itself out of what is read, with the same words as its tooltip, and none beside an account with nothing waiting', () => {
    show([account('a1', 'Everyday', 7), account('a2', 'Bills', 0)]);
    const dot = dotIn(row('Everyday'));
    expect(dot?.getAttribute('aria-hidden')).toBe('true');
    expect(dot?.getAttribute('title')).toBe('7 transactions to approve or categorise');
    expect(within(row('Everyday')).queryByRole('img')).toBeNull();
    expect(dotIn(row('Bills'))).toBeNull();
    // The count is read from a description outside the link, never as part of its name.
    const described = document.getElementById((link('Everyday').getAttribute('aria-describedby') ?? '').split(' ')[0] ?? '');
    expect(described?.textContent).toBe('7 transactions to approve or categorise');
    expect(described?.closest('a')).toBeNull();
  });

  it('puts the dot before the account name, in teal, placed in the row gutter so names stay in line', async () => {
    show([account('a1', 'Everyday', 3), account('a2', 'Bills', 0)]);
    const everyday = link('Everyday');
    const dot = dotIn(row('Everyday'));
    // Before the name in the link, so what is seen and the order in the page agree.
    expect(dot?.nextElementSibling).toBe(everyday.querySelector('.nm'));
    expect(everyday.firstElementChild).toBe(dot);
    // A CSS rule is checked from the file on disk.
    // Node's types are not in the client's build, hence the casts.
    const nodeFs = 'node:fs';
    const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
    const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
    const css = fs.readFileSync(`${cwd}/src/styles/tokens-and-layout.css`, 'utf8');
    expect(css).toMatch(/^\.att \{[^}]*background: var\(--now\)/m);
    expect(css).toMatch(/^\.acct-list \.acct \.att \{[^}]*position: absolute/m);
    expect(css).toMatch(/^\.acct-list \.acct \{[^}]*position: relative/m);
    // The edit pencil takes the dot's place while the row is pointed at or holds the focus: see 'the edit pencil' below.
    expect(css).not.toMatch(/^\.acct-list \.acct:hover \.att/m);
    // A long press on an account shows neither the browser's text selection nor its callout menu.
    expect(css).toMatch(/^@media \(pointer: coarse\) \{ \.acct-list \.acct a \{[^}]*-webkit-touch-callout: none;[^}]*user-select: none/m);
  });

  it('keeps one link per account that wraps the name and the dot, so the row is clickable across the same width', () => {
    show([account('a1', 'Everyday', 3), account('a2', 'Bills', 0)]);
    const everyday = link('Everyday');
    expect(everyday.getAttribute('href')).toBe('/b/b1/accounts/a1');
    expect(everyday.textContent).toBe('Everyday');
    expect(dotIn(row('Everyday'))?.closest('a')).toBe(everyday);
    expect(within(row('Everyday')).getAllByRole('link')).toHaveLength(1);
    // The same structure with or without a dot: the name sits in the link, the link fills the row's flexible part.
    expect(everyday.querySelector('.nm')?.textContent).toBe('Everyday');
    expect(link('Bills').firstElementChild?.textContent).toBe('Bills');
    expect(everyday.querySelector('.nm')?.className).toBe(link('Bills').firstElementChild?.className);
  });

  it('on a collapsed group heading, describes the group as holding transactions that wait, outside its name; not when open', () => {
    show([account('a1', 'Everyday', 2), account('c1', 'Visa', 0, { group: 'credit' })]);
    expect(dotIn(heading('Cash'))).toBeNull();
    expect(heading('Cash').hasAttribute('aria-describedby')).toBe(false);
    fireEvent.click(heading('Cash'));
    const cash = screen.getByRole('button', { name: /^. Cash/, description: ATTENTION });
    expect(cash.textContent).not.toContain(ATTENTION);
    expect(dotIn(cash)?.getAttribute('aria-hidden')).toBe('true');
    expect(dotIn(cash)?.getAttribute('title')).toBe(ATTENTION);
    fireEvent.click(heading('Credit cards'));
    expect(dotIn(heading('Credit cards'))).toBeNull();
    expect(heading('Credit cards').hasAttribute('aria-describedby')).toBe(false);
  });

  it('follows the same rule for closed accounts, whose group starts collapsed', () => {
    show([account('a1', 'Old savings', 1, { isClosed: true, balanceCents: 0 })]);
    expect(screen.getByRole('button', { name: /^. Closed/, description: ATTENTION })).toBeTruthy();
    fireEvent.click(heading('Closed'));
    expect(screen.getByRole('link', { name: 'Old savings', description: withHint('1 transaction to approve or categorise') })).toBeTruthy();
  });
});

describe('the red dot of a stopped bank feed (docs/SPEC.md 4.18)', () => {
  // An admin's account list carries the feed view; a member's carries only the flag.
  const stoppedView = { state: 'sharingStopped', words: 'Sharing was stopped at openfeed.', stopped: true, lastSyncAt: null,
    bank: { currentCents: null, availableCents: null, limitCents: null, unavailable: false } };
  const forAdmin = { bankFeedStopped: true, bankFeed: stoppedView } as Partial<Account>;
  const forMember = { bankFeedStopped: true, bankFeed: null } as Partial<Account>;
  const STOPPED = 'Bank feed stopped';
  const MEMBER = 'Bank feed stopped. An administrator can fix this.';
  const GROUP_FEED = 'Holds an account whose bank feed stopped';

  it('turns the same dot red, in the same place, described as stopped, outside the link’s name', () => {
    show([account('a1', 'Everyday', 0, forAdmin), account('a2', 'Bills', 2)]);
    const dot = dotIn(row('Everyday'));
    expect(dot?.className).toBe('att stop');
    expect(dot?.getAttribute('aria-hidden')).toBe('true');
    expect(dot?.getAttribute('title')).toBe(STOPPED);
    expect(link('Everyday').firstElementChild).toBe(dot);
    expect(screen.getByRole('link', { name: 'Everyday', description: withHint(STOPPED) })).toBeTruthy();
    // Teal while rows only wait.
    expect(dotIn(row('Bills'))?.className).toBe('att');
  });

  it('red wins over teal: one dot, both descriptions kept', () => {
    show([account('a1', 'Everyday', 3, forAdmin)]);
    expect(row('Everyday').querySelectorAll('.att')).toHaveLength(1);
    expect(dotIn(row('Everyday'))?.className).toBe('att stop');
    expect(dotIn(row('Everyday'))?.getAttribute('title')).toBe(`${STOPPED}. 3 transactions to approve or categorise`);
    expect(screen.getByRole('link', { name: 'Everyday', description: withHint(`${STOPPED} 3 transactions to approve or categorise`) })).toBeTruthy();
  });

  it('tells a member that an admin can fix it', () => {
    show([account('a1', 'Everyday', 0, forMember)]);
    expect(dotIn(row('Everyday'))?.getAttribute('title')).toBe(MEMBER);
    expect(screen.getByRole('link', { name: 'Everyday', description: withHint(MEMBER) })).toBeTruthy();
  });

  it('shows on a collapsed group’s heading the same way, red winning, with both descriptions', () => {
    show([account('a1', 'Everyday', 0, forAdmin), account('a2', 'Bills', 1)]);
    expect(dotIn(heading('Cash'))).toBeNull();
    fireEvent.click(heading('Cash'));
    const cash = screen.getByRole('button', { name: /^. Cash/, description: `${GROUP_FEED} ${ATTENTION}` });
    expect(dotIn(cash)?.className).toBe('att stop');
    expect(dotIn(cash)?.getAttribute('title')).toBe(`${GROUP_FEED}. ${ATTENTION}`);
    expect(cash.querySelectorAll('.att')).toHaveLength(1);
  });

  it('runs the full height of the page whatever its list holds, by the rule ported from the mock-up (owner, 19 December 2026)', async () => {
    // The version and the update box then sit at the window's foot, not under the last account.
    const nodeFs = 'node:fs';
    const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
    const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
    const rule = /^ {2}body\.app main\.shell > \.accounts \{[^}]*\}$/m;
    const mock = fs.readFileSync(`${cwd}/../../mockups/assets/dosh.css`, 'utf8').match(rule)?.[0];
    expect(mock).toContain('height: 100%');
    expect(fs.readFileSync(`${cwd}/src/styles/tokens-and-layout.css`, 'utf8').match(rule)?.[0]).toBe(mock);
  });

  it('is red by the rule ported from the mock-up', async () => {
    const nodeFs = 'node:fs';
    const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
    const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
    const css = fs.readFileSync(`${cwd}/src/styles/tokens-and-layout.css`, 'utf8');
    expect(css).toMatch(/^:root \{ --feed-stopped: var\(--over\); \}$/m);
    expect(css).toMatch(/^\.att\.stop \{ background: var\(--feed-stopped\); \}$/m);
  });
});

describe('the All accounts row', () => {
  it('is the first row under the Accounts heading, before every group, and marks itself current on its page', () => {
    served.accounts = [account('a1', 'Everyday', 0)];
    render(
      <QueryClientProvider client={new QueryClient()}>
        <MemoryRouter>
          <BudgetScope.Provider value="b1">
            <AccountsPanel activeId={undefined} allActive onAdd={null} onEdit={edited} />
          </BudgetScope.Provider>
        </MemoryRouter>
      </QueryClientProvider>,
    );
    const all = screen.getByRole('link', { name: 'All accounts' });
    expect(all.getAttribute('href')).toBe('/b/b1/accounts/all');
    expect(all.getAttribute('aria-current')).toBe('page');
    const heading = screen.getByRole('heading', { name: 'Accounts' });
    expect(heading.nextElementSibling).toBe(all.closest('.acct'));
    expect(all.closest('.acct')?.classList.contains('all')).toBe(true);
    expect(link('Everyday').getAttribute('aria-current')).toBeNull();
  });

  it('is not current on another page, and never carries a dot: each account that waits has its own (owner, 4 December 2026)', () => {
    show([account('a1', 'Everyday', 2), account('a2', 'Old', 3, { isClosed: true })]);
    const all = screen.getByRole('link', { name: 'All accounts' });
    expect(all.getAttribute('aria-current')).toBeNull();
    expect(all.hasAttribute('aria-describedby')).toBe(false);
    expect(all.querySelector('.att')).toBeNull();
    expect(link('Everyday').getAttribute('aria-describedby')).not.toBeNull();
  });
});

describe('the version at the bottom of the panel', () => {
  const css = async (file: string) => {
    // Node's types are not in the client's build, hence the casts.
    const nodeFs = 'node:fs';
    const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
    const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
    return fs.readFileSync(`${cwd}/${file}`, 'utf8');
  };

  const view = (v: Partial<VersionView>): VersionView => ({
    version: '4.5.6', latest: null, releaseUrl: null, installKind: 'server', canInstall: false, canCheck: false, lastCheck: null, ...v,
  });

  it('shows the version the server read gives, pinned at the foot of the panel below the scrolling list', () => {
    served.version = view({ version: '4.5.6-dev+0a1b2c3' });
    show([account('a1', 'Everyday', 0)]);
    const line = screen.getByText('Version 4.5.6-dev+0a1b2c3');
    expect(line.classList.contains('version')).toBe(true);
    const foot = line.parentElement as HTMLElement;
    expect(foot.className).toBe('acct-foot');
    // Only the link to report a problem or an idea comes after it.
    expect(line.nextElementSibling).toBe(foot.lastElementChild);
    expect(foot.lastElementChild?.textContent).toBe('Report a problem or idea');
    // Outside the list that scrolls, as the panel's last part.
    expect(foot.closest('.acct-scroll')).toBeNull();
    expect(foot.previousElementSibling?.className).toBe('acct-scroll');
    expect((foot.closest('.acct-list') as HTMLElement).lastElementChild).toBe(foot);
    expect(screen.getByRole('button', { name: '+ Add account' }).closest('.acct-scroll')).toBeTruthy();
  });

  // Report a problem or idea (SPEC 4.16, owner 25 December 2026).
  it('links to the page that takes reports, giving it the version and nothing about the budget', () => {
    served.version = view({ version: '4.5.6-dev.7+0a1b2c3' });
    show([account('a1', 'Everyday', 0)]);
    const report = screen.getByRole('link', { name: 'Report a problem or idea' });
    const url = new URL(report.getAttribute('href') as string);
    expect(url.origin + url.pathname).toBe('https://github.com/pitslug/Dosh/issues/new/choose');
    // A + left as it is would arrive as a space.
    expect([...url.searchParams]).toEqual([['version', '4.5.6-dev.7+0a1b2c3']]);
    expect(report.getAttribute('target')).toBe('_blank');
    // The page it is pressed on names the budget in its address, so that is never sent.
    expect(report.getAttribute('rel')).toBe('noreferrer');
  });

  it.each(['problem', 'idea'])('the %s form takes the version the link gives it, and says first that reports are public', async (name) => {
    const form = await css(`../../.github/ISSUE_TEMPLATE/${name}.yml`);
    expect(form).toMatch(/^ {4}id: version\r?$/m);
    const first = form.slice(form.indexOf('body:'), form.indexOf('- type:', form.indexOf('- type:') + 1));
    expect(first).toContain('- type: markdown');
    expect(first).toContain('This is public.');
    expect(first).toContain('real amounts');
  });

  it('shows no version line until the read has answered, and never one of its own', () => {
    show([account('a1', 'Everyday', 0)]);
    expect(document.querySelector('.acct-list .version')).toBeNull();
    expect(screen.queryByText(/^Version/)).toBeNull();
  });

  it('is styled by the rule ported from the mock-up, line for line', async () => {
    const rule = /^\.acct-list \.version \{[^}]*\}$/m;
    const mock = (await css('../../mockups/assets/dosh.css')).match(rule)?.[0];
    expect(mock).toBeTruthy();
    expect((await css('src/styles/tokens-and-layout.css')).match(rule)?.[0]).toBe(mock);
  });

  // Update available (SPEC 4.36, owner 18 December 2026): a box above the version while the read names a newer one.
  const releasePage = 'https://github.com/example-owner/example-app/releases/tag/v4.6.0';
  const box = () => document.querySelector<HTMLElement>('.acct-foot .update-box');

  it('shows no box while the read names no newer version', () => {
    served.version = view({});
    show([account('a1', 'Everyday', 0)]);
    expect(screen.getByText('Version 4.5.6')).toBeTruthy();
    expect(box()).toBeNull();
  });

  it('on a server, says a new version is available with a link to what is new, and no button and no instructions', () => {
    served.version = view({ latest: '4.6.0', releaseUrl: releasePage });
    show([account('a1', 'Everyday', 0)]);
    const b = box() as HTMLElement;
    expect(b.getAttribute('role')).toBe('status');
    expect(b.nextElementSibling?.textContent).toBe('Version 4.5.6');
    expect(b.querySelector('.ub-head')?.textContent).toBe('New version available: 4.6.0');
    expect(b.querySelector('.ub-head b')?.textContent).toBe('4.6.0');
    const link = within(b).getByRole('link', { name: "What's new" });
    expect(link.getAttribute('href')).toBe(releasePage);
    expect(link.getAttribute('target')).toBe('_blank');
    expect(link.getAttribute('rel')).toBe('noreferrer');
    expect(within(b).queryByRole('button')).toBeNull();
    expect(b.textContent).toBe("New version available: 4.6.0What's new");
  });

  it('on Windows, offers Install to someone the server says may install', () => {
    served.version = view({ latest: '4.6.0', releaseUrl: releasePage, installKind: 'windows', canInstall: true });
    show([account('a1', 'Everyday', 0)]);
    const b = box() as HTMLElement;
    expect(b.querySelector('.ub-head')?.textContent).toBe('New version available: 4.6.0');
    expect(within(b).getByRole('link', { name: "What's new" })).toBeTruthy();
    expect(within(b).getByRole('button', { name: 'Install' }).closest('.ub-acts')).toBeTruthy();
  });

  it('on Windows, offers no button to someone who may not install', () => {
    served.version = view({ latest: '4.6.0', releaseUrl: releasePage, installKind: 'windows', canInstall: false });
    show([account('a1', 'Everyday', 0)]);
    expect(within(box() as HTMLElement).queryByRole('button')).toBeNull();
    expect(within(box() as HTMLElement).getByRole('link', { name: "What's new" })).toBeTruthy();
  });

  it('on Windows, leaves out What\'s new for a test build the read gives no page for', () => {
    served.version = view({ latest: '4.6.0-test.3', installKind: 'windows', canInstall: true });
    show([account('a1', 'Everyday', 0)]);
    expect(box()?.querySelector('.ub-head')?.textContent).toBe('New version available: 4.6.0-test.3');
    expect(within(box() as HTMLElement).queryByRole('link')).toBeNull();
  });

  it('Install asks the server once, remembers the running and the answered version, and shows the screen for the answer', async () => {
    // The answer is the one authority on what installs: here newer than the cached read's latest.
    served.version = view({ latest: '4.6.0', releaseUrl: releasePage, installKind: 'windows', canInstall: true });
    served.install = ['4.6.1'];
    show([account('a1', 'Everyday', 0)]);
    await act(async () => { fireEvent.click(screen.getByRole('button', { name: 'Install' })); });

    expect(served.installs).toBe(1);
    expect(screen.getByRole('dialog', { name: 'Updating to 4.6.1' })).toBeTruthy();
    expect(JSON.parse(sessionStorage.getItem(INSTALLING_KEY) ?? 'null')).toEqual({ from: '4.5.6', to: '4.6.1' });
  });

  // Every fact the screen judges on comes from Install's answer (third review): the cached read's version is not the server's
  // own when another tab already updated it.
  it('judges on the answer\'s from, never the cached read\'s version: the server still on it is Closing, not installed', async () => {
    served.version = view({ version: '4.5.6', latest: '4.6.1', installKind: 'windows', canInstall: true });
    served.install = [{ from: '4.6.0', version: '4.6.1' }];
    served.serverVersion = '4.6.0';
    show([account('a1', 'Everyday', 0)]);
    await act(async () => { fireEvent.click(screen.getByRole('button', { name: 'Install' })); });
    await waitFor(() => expect(served.polls).toBeGreaterThan(0));
    await act(async () => { await Promise.resolve(); });

    expect(JSON.parse(sessionStorage.getItem(INSTALLING_KEY) ?? 'null')).toEqual({ from: '4.6.0', to: '4.6.1' });
    expect(document.querySelector('[aria-current="step"]')?.textContent).toBe('Closing Household Budget');
    expect(document.getElementById('toast')?.textContent).toBe('');
  });

  it('Install pressed again while the first is on its way asks nothing more', async () => {
    served.version = view({ latest: '4.6.0', installKind: 'windows', canInstall: true });
    served.install = ['hold'];
    show([account('a1', 'Everyday', 0)]);
    const install = screen.getByRole('button', { name: 'Install' });
    await act(async () => { fireEvent.click(install); });
    expect(install.getAttribute('aria-disabled')).toBe('true');
    await act(async () => { fireEvent.click(install); });
    expect(served.installs).toBe(1);
    expect(screen.queryByRole('dialog')).toBeNull();

    await act(async () => { served.release?.({ from: '4.5.6', version: '4.6.0' }); });
    expect(screen.getByRole('dialog', { name: 'Updating to 4.6.0' })).toBeTruthy();
  });

  it('a refused Install says the server\'s words and opens nothing', async () => {
    served.version = view({ latest: '4.6.0', installKind: 'windows', canInstall: true });
    served.install = [new ApiError(409, 'No update is ready to install.', null, 'update_not_ready')];
    show([account('a1', 'Everyday', 0)]);
    await act(async () => { fireEvent.click(screen.getByRole('button', { name: 'Install' })); });

    expect(document.getElementById('toast')?.textContent).toBe('No update is ready to install.');
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(sessionStorage.getItem(INSTALLING_KEY)).toBeNull();
    expect(screen.getByRole('button', { name: 'Install' }).getAttribute('aria-disabled')).toBeNull();
  });

  it('when the version did not install, says so in amber with Try again, which installs again', async () => {
    served.version = view({ latest: '4.6.0', installKind: 'windows', canInstall: true });
    startInstalling('4.5.6', '4.6.0');
    installFailed();
    show([account('a1', 'Everyday', 0)]);
    const b = box() as HTMLElement;
    expect(b.className).toBe('update-box warn');
    expect(b.querySelector('.ub-head')?.textContent).toBe('4.6.0 did not install');
    expect(b.textContent).not.toContain('New version available');
    await act(async () => { fireEvent.click(within(b).getByRole('button', { name: 'Try again' })); });

    expect(served.installs).toBe(1);
    expect(screen.getByRole('dialog', { name: 'Updating to 4.6.0' })).toBeTruthy();
  });

  it('when the installing screen closes on did not install, moves the focus to Try again', async () => {
    served.version = view({ latest: '4.6.0', installKind: 'windows', canInstall: true });
    startInstalling('4.5.6', '4.6.0');
    show([account('a1', 'Everyday', 0)]);
    expect(screen.getByRole('dialog', { name: 'Updating to 4.6.0' })).toBeTruthy();

    await act(async () => { installFailed(); });

    expect(screen.queryByRole('dialog')).toBeNull();
    expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Try again' }));
  });

  it('once the read no longer offers Install, a version that did not install shows the plain box, not amber with no button', () => {
    served.version = view({ latest: '4.6.0', releaseUrl: releasePage, installKind: 'windows', canInstall: false });
    startInstalling('4.5.6', '4.6.0');
    installFailed();
    show([account('a1', 'Everyday', 0)]);

    const b = box() as HTMLElement;
    expect(b.className).toBe('update-box');
    expect(b.querySelector('.ub-head')?.textContent).toBe('New version available: 4.6.0');
  });

  const record = JSON.stringify({ from: '4.5.6', to: '4.6.0' });

  it('after the page reloads on the new version, says so once and forgets what was installing', async () => {
    sessionStorage.setItem(INSTALLING_KEY, record);
    served.version = view({ version: '4.6.0' });
    show([account('a1', 'Everyday', 0)]);

    expect(document.getElementById('toast')?.textContent).toBe('Household Budget is now 4.6.0');
    expect(sessionStorage.getItem(INSTALLING_KEY)).toBeNull();
    expect(box()).toBeNull();
  });

  it('after the page reloads on a version newer than before, but not the one asked for, says it is now that version', () => {
    sessionStorage.setItem(INSTALLING_KEY, record);
    served.version = view({ version: '4.6.1' });
    show([account('a1', 'Everyday', 0)]);

    expect(document.getElementById('toast')?.textContent).toBe('Household Budget is now 4.6.1');
    expect(readInstall()).toEqual({ installing: null, failed: null });
  });

  // A reload while the old version still answers (a session that ended) resumes the screen, whose own rules judge.
  it('after the page reloads on the version before, resumes the installing screen rather than say did not install', () => {
    sessionStorage.setItem(INSTALLING_KEY, record);
    served.version = view({ latest: '4.6.0', installKind: 'windows', canInstall: true });
    show([account('a1', 'Everyday', 0)]);

    expect(screen.getByRole('dialog', { name: 'Updating to 4.6.0' })).toBeTruthy();
    expect(readInstall()).toEqual({ installing: { from: '4.5.6', to: '4.6.0' }, failed: null });
    expect(sessionStorage.getItem(INSTALLING_KEY)).toBe(record);
    expect(document.getElementById('toast')?.textContent).toBe('');
  });

  it('waits for the app name before saying the new version is in', () => {
    sessionStorage.setItem(INSTALLING_KEY, record);
    served.appName = undefined;
    served.version = view({ version: '4.6.0' });
    show([account('a1', 'Everyday', 0)]);

    expect(sessionStorage.getItem(INSTALLING_KEY)).toBe(record);
  });

  // Check for updates (SPEC 4.36, owner 19 December 2026): a circular arrow beside the version, for an administrator.
  describe('Check for updates', () => {
    const SINCE = '2026-12-19T01:00:00.000+00:00';
    const ended = (outcome: 'upToDate' | 'found' | 'failed' | 'downloading' | 'downloadFailed', at = '2026-12-19T01:00:00.000+00:00') => view({ canCheck: true, lastCheck: { at, outcome } });
    const older = ended('upToDate', '2026-12-19T00:59:59.999+00:00');
    const arrow = () => screen.getByRole('button', { name: 'Check for updates' });
    const said = () => document.querySelector<HTMLElement>('.acct-foot .version .vcheck-said');
    const press = async () => { await act(async () => { fireEvent.click(arrow()); await Promise.resolve(); }); };
    const pass = async (ms: number) => { await act(async () => { await vi.advanceTimersByTimeAsync(ms); }); };

    it('shows the arrow beside the version only to someone the server says may check, named and titled', () => {
      served.version = view({ canCheck: true });
      show([account('a1', 'Everyday', 0)]);
      const button = arrow();
      expect(button.getAttribute('title')).toBe('Check for updates');
      expect(button.className).toBe('vcheck');
      expect(button.parentElement?.className).toBe('version');
      expect(button.querySelector('svg')?.getAttribute('aria-hidden')).toBe('true');
      expect(said()).toBeNull();
      cleanup();
      served.version = view({ canCheck: false });
      show([account('a1', 'Everyday', 0)]);
      expect(screen.queryByRole('button', { name: 'Check for updates' })).toBeNull();
    });

    it('says Checking… with the arrow spinning and aria-disabled, keeping the focus, until a read whose check ended at or after since: Up to date', async () => {
      vi.useFakeTimers();
      served.version = view({ canCheck: true });
      served.check = [SINCE];
      served.reads = [older, ended('upToDate')];
      show([account('a1', 'Everyday', 0)]);
      arrow().focus();

      await press();
      expect(arrow().className).toBe('vcheck spinning');
      expect(arrow().getAttribute('aria-disabled')).toBe('true');
      expect(document.activeElement).toBe(arrow());
      expect(said()?.textContent).toBe('Checking…');
      expect(said()?.getAttribute('role')).toBe('status');
      expect(served.readCount).toBe(1);

      await pass(CHECK_POLL_MS);
      expect(served.readCount).toBe(2);
      expect(said()?.textContent).toBe('Up to date');
      expect(said()?.classList.contains('vcheck-fail')).toBe(false);
      expect(arrow().className).toBe('vcheck');
      expect(arrow().getAttribute('aria-disabled')).toBeNull();
      expect(document.activeElement).toBe(arrow());

      // It fades after a few seconds, and nothing more is read.
      await pass(UP_TO_DATE_MS);
      expect(said()).toBeNull();
      expect(served.readCount).toBe(2);
    });

    it('says the failure words in red when the check failed, and they stay', async () => {
      vi.useFakeTimers();
      served.version = view({ canCheck: true });
      served.reads = [ended('failed')];
      show([account('a1', 'Everyday', 0)]);

      await press();
      await pass(0);
      expect(said()?.textContent).toBe('Could not check for updates. Try again later.');
      expect(said()?.className).toBe('vcheck-said vcheck-fail');
      await pass(UP_TO_DATE_MS * 2);
      expect(said()?.textContent).toBe('Could not check for updates. Try again later.');
    });

    it('when a newer version is found, keeps the read as the version read (the box shows above) and says nothing beside the arrow', async () => {
      vi.useFakeTimers();
      served.version = view({ canCheck: true });
      const found = { ...ended('found'), latest: '4.6.0' };
      served.reads = [found];
      show([account('a1', 'Everyday', 0)]);

      await press();
      await pass(0);
      expect(client.getQueryData(['version'])).toEqual(found);
      expect(said()).toBeNull();
      expect(arrow().getAttribute('aria-disabled')).toBeNull();
    });

    it('a refused press says the server\'s words in red and reads nothing', async () => {
      vi.useFakeTimers();
      served.version = view({ canCheck: true });
      served.check = [new ApiError(409, 'Dosh is set not to check for updates.', null, 'update_check_off')];
      show([account('a1', 'Everyday', 0)]);

      await press();
      await pass(0);
      expect(said()?.textContent).toBe('Dosh is set not to check for updates.');
      expect(said()?.className).toBe('vcheck-said vcheck-fail');
      expect(served.readCount).toBe(0);
      expect(arrow().getAttribute('aria-disabled')).toBeNull();
    });

    it('makes one read at a time: a read with no answer by its deadline counts as nothing read, then the next is made', async () => {
      vi.useFakeTimers();
      served.version = view({ canCheck: true });
      served.reads = ['hold', ended('upToDate')];
      show([account('a1', 'Everyday', 0)]);

      await press();
      await pass(CHECK_READ_MS - 1);
      expect(served.readCount).toBe(1);
      expect(served.signals[0]?.aborted).toBe(false);
      await pass(1);
      // Its deadline aborts the read, so no read is left on its way when the next begins.
      expect(served.signals[0]?.aborted).toBe(true);
      expect(served.readCount).toBe(1);
      await pass(CHECK_POLL_MS);
      expect(served.readCount).toBe(2);
      expect(said()?.textContent).toBe('Up to date');
    });

    it('gives up with the failure words when no read carries the check within three minutes', async () => {
      vi.useFakeTimers();
      served.version = view({ canCheck: true });
      served.reads = [older];
      show([account('a1', 'Everyday', 0)]);

      await press();
      await pass(CHECK_GIVE_UP_MS - CHECK_POLL_MS);
      expect(said()?.textContent).toBe('Checking…');
      await pass(CHECK_POLL_MS * 2);
      expect(said()?.textContent).toBe('Could not check for updates. Try again later.');
      const reads = served.readCount;
      await pass(CHECK_POLL_MS * 5);
      expect(served.readCount).toBe(reads);
    });

    // Review, 19 December 2026: on Windows the tray downloads what it found before the box can show; the page waits for it.
    it('while the tray downloads what it found, says so with the arrow still spinning and reads every ten seconds until the box can show', async () => {
      vi.useFakeTimers();
      served.version = view({ canCheck: true, installKind: 'windows' });
      const found = { ...ended('found', '2026-12-19T01:03:00.000+00:00'), installKind: 'windows' as const, latest: '4.6.0', canInstall: true };
      served.reads = [ended('downloading'), ended('downloading', '2026-12-19T01:01:00.000+00:00'), found];
      show([account('a1', 'Everyday', 0)]);

      await press();
      await pass(0);
      expect(said()?.textContent).toBe('Update found. Downloading…');
      expect(said()?.classList.contains('vcheck-fail')).toBe(false);
      expect(arrow().className).toBe('vcheck spinning');
      expect(arrow().getAttribute('aria-disabled')).toBe('true');
      expect(served.readCount).toBe(1);

      await pass(DOWNLOAD_POLL_MS - 1);
      expect(served.readCount).toBe(1);
      await pass(1);
      expect(served.readCount).toBe(2);
      expect(said()?.textContent).toBe('Update found. Downloading…');

      await pass(DOWNLOAD_POLL_MS);
      expect(served.readCount).toBe(3);
      expect(client.getQueryData(['version'])).toEqual(found);
      expect(said()).toBeNull();
      expect(arrow().getAttribute('aria-disabled')).toBeNull();
    });

    it('says the download failed in red when the tray could not download it', async () => {
      vi.useFakeTimers();
      served.version = view({ canCheck: true, installKind: 'windows' });
      served.reads = [ended('downloading'), ended('downloadFailed', '2026-12-19T01:02:00.000+00:00')];
      show([account('a1', 'Everyday', 0)]);

      await press();
      await pass(DOWNLOAD_POLL_MS);
      expect(said()?.textContent).toBe('Could not download the update. Try again later.');
      expect(said()?.className).toBe('vcheck-said vcheck-fail');
      expect(arrow().getAttribute('aria-disabled')).toBeNull();
    });

    it('waits for a download as long as the tray may take, not three minutes, then says the download failed', async () => {
      vi.useFakeTimers();
      served.version = view({ canCheck: true, installKind: 'windows' });
      served.reads = [ended('downloading')];
      show([account('a1', 'Everyday', 0)]);

      await press();
      await pass(CHECK_GIVE_UP_MS * 2);
      expect(said()?.textContent).toBe('Update found. Downloading…');
      await pass(DOWNLOAD_GIVE_UP_MS);
      expect(said()?.textContent).toBe('Could not download the update. Try again later.');
      const reads = served.readCount;
      await pass(DOWNLOAD_POLL_MS * 3);
      expect(served.readCount).toBe(reads);
    });

    // Review, 19 December 2026 (advisory 5): a found check whose read gives no box is never left saying nothing.
    it('says the failure words when a check found a version but the read names none, so there is no box', async () => {
      vi.useFakeTimers();
      served.version = view({ canCheck: true });
      served.reads = [ended('found')];
      show([account('a1', 'Everyday', 0)]);

      await press();
      await pass(0);
      expect(said()?.textContent).toBe('Could not check for updates. Try again later.');
      expect(client.getQueryData(['version'])).toBeUndefined();
    });

    it('a press while it checks asks nothing more, and a held key does nothing', async () => {
      vi.useFakeTimers();
      served.version = view({ canCheck: true });
      served.reads = [older];
      show([account('a1', 'Everyday', 0)]);

      await press();
      await press();
      expect(served.checks).toBe(1);
      expect(fireEvent.keyDown(arrow(), { key: 'Enter', repeat: true })).toBe(false);
      expect(fireEvent.keyDown(arrow(), { key: ' ', repeat: true })).toBe(false);
      expect(fireEvent.keyDown(arrow(), { key: 'Enter' })).toBe(true);
    });

    it('reads nothing more once the panel has gone', async () => {
      vi.useFakeTimers();
      served.version = view({ canCheck: true });
      served.reads = [older];
      show([account('a1', 'Everyday', 0)]);

      await press();
      cleanup();
      const reads = served.readCount;
      await pass(CHECK_POLL_MS * 5);
      expect(served.readCount).toBe(reads);
      expect(served.signals.every((s) => s?.aborted)).toBe(true);
    });
  });

  it('styles the foot, the box and the installing screen by the rules ported from the mock-up, line for line', async () => {
    const mock = await css('../../mockups/assets/dosh.css');
    const port = await css('src/styles/tokens-and-layout.css');
    const block = /^\/\* The panel's foot[^\n]*\n(?:[^\n]*\n)*?\.us-slow \{[^}]*\}$/m;
    const rules = mock.match(block)?.[0];
    expect(rules).toBeTruthy();
    expect(port.replace(/\r\n/g, '\n').match(block)?.[0]).toBe(rules?.replace(/\r\n/g, '\n'));
  });
});

describe('editing an account from its row (no menu; owner, 8 December 2026)', () => {
  const noMenu = () => expect(screen.queryByRole('menu')).toBeNull();
  /** What had the focus the moment the dialog was asked for. */
  let focusAt: Element | null = null;
  const watch = () => edited.mockImplementation(() => { focusAt = document.activeElement; });

  it('opens the account dialog on a right-click anywhere on the row, the balance included, with the browser\'s own menu prevented', () => {
    watch();
    show([account('a1', 'Everyday', 0), account('a2', 'Bills', 0)]);
    expect(fireEvent.contextMenu(link('Bills'))).toBe(false);
    expect(edited).toHaveBeenCalledTimes(1);
    expect(edited).toHaveBeenCalledWith('a2');
    // The focus is on the link when the dialog is asked for, so the dialog gives it back there.
    expect(focusAt).toBe(link('Bills'));
    expect(fireEvent.contextMenu(row('Everyday').querySelector('b') as HTMLElement)).toBe(false);
    expect(edited).toHaveBeenLastCalledWith('a1');
    expect(focusAt).toBe(link('Everyday'));
    noMenu();
    edited.mockReset();
  });

  it('opens it from the Menu key and from Shift+F10 on the link, and only from those; a held key does nothing but is still taken from the browser', () => {
    show([account('a1', 'Everyday', 0)]);
    expect(fireEvent.keyDown(link('Everyday'), { key: 'Enter' })).toBe(true);
    expect(fireEvent.keyDown(link('Everyday'), { key: 'F10' })).toBe(true);
    expect(edited).not.toHaveBeenCalled();
    expect(fireEvent.keyDown(link('Everyday'), { key: 'ContextMenu', repeat: true })).toBe(false);
    expect(edited).not.toHaveBeenCalled();
    expect(fireEvent.keyDown(link('Everyday'), { key: 'ContextMenu' })).toBe(false);
    expect(edited).toHaveBeenCalledTimes(1);
    expect(fireEvent.keyDown(link('Everyday'), { key: 'F10', shiftKey: true })).toBe(false);
    expect(edited).toHaveBeenCalledTimes(2);
    expect(edited).toHaveBeenLastCalledWith('a1');
    noMenu();
  });

  it('opens it after a still touch of 500 ms; the lift is stopped so nothing opens twice, and the browser\'s own contextmenu is ignored', () => {
    vi.useFakeTimers();
    show([account('a1', 'Everyday', 0)]);
    const l = link('Everyday');
    fireEvent.touchStart(l, { touches: [{ clientX: 20, clientY: 30 }] });
    act(() => { vi.advanceTimersByTime(499); });
    expect(edited).not.toHaveBeenCalled();
    act(() => { vi.advanceTimersByTime(2); });
    expect(edited).toHaveBeenCalledTimes(1);
    expect(fireEvent.contextMenu(l)).toBe(false);   // the browser's own one, while the finger is down
    expect(fireEvent.touchEnd(l)).toBe(false);       // no click, no mouse events
    act(() => { vi.advanceTimersByTime(300); });
    fireEvent.contextMenu(l);                         // and one just after the lift
    expect(edited).toHaveBeenCalledTimes(1);
    vi.useRealTimers();
  });

  it('takes a contextmenu that comes before the timer, while the finger is down, as the long press: once', () => {
    vi.useFakeTimers();
    show([account('a1', 'Everyday', 0)]);
    const l = link('Everyday');
    fireEvent.touchStart(l, { touches: [{ clientX: 20, clientY: 30 }] });
    act(() => { vi.advanceTimersByTime(100); });
    fireEvent.contextMenu(l);
    expect(edited).toHaveBeenCalledTimes(1);
    act(() => { vi.advanceTimersByTime(600); });
    expect(edited).toHaveBeenCalledTimes(1);
    vi.useRealTimers();
  });

  it('does nothing when the touch moves, is lifted early or is cancelled; a short tap lets the click through', () => {
    vi.useFakeTimers();
    show([account('a1', 'Everyday', 0)]);
    const l = link('Everyday');
    fireEvent.touchStart(l, { touches: [{ clientX: 20, clientY: 30 }] });
    fireEvent.touchMove(l, { touches: [{ clientX: 20, clientY: 60 }] });
    act(() => { vi.advanceTimersByTime(800); });
    expect(edited).not.toHaveBeenCalled();
    fireEvent.touchStart(l, { touches: [{ clientX: 20, clientY: 30 }] });
    act(() => { vi.advanceTimersByTime(200); });
    expect(fireEvent.touchEnd(l)).toBe(true);   // a tap: the click is not prevented
    act(() => { vi.advanceTimersByTime(800); });
    fireEvent.touchStart(l, { touches: [{ clientX: 20, clientY: 30 }] });
    fireEvent.touchCancel(l);
    act(() => { vi.advanceTimersByTime(800); });
    expect(edited).not.toHaveBeenCalled();
    expect(l.getAttribute('href')).toBe('/b/b1/accounts/a1');
    fireEvent.click(l);
    expect(edited).not.toHaveBeenCalled();
    vi.useRealTimers();
  });

  it('clears the press timer when the panel goes away', () => {
    vi.useFakeTimers();
    show([account('a1', 'Everyday', 0)]);
    fireEvent.touchStart(link('Everyday'), { touches: [{ clientX: 20, clientY: 30 }] });
    expect(vi.getTimerCount()).toBeGreaterThan(0);
    cleanup();
    expect(vi.getTimerCount()).toBe(0);
    vi.useRealTimers();
  });

  it('cancels the press when a second finger lands', () => {
    vi.useFakeTimers();
    show([account('a1', 'Everyday', 0)]);
    const l = link('Everyday');
    fireEvent.touchStart(l, { touches: [{ clientX: 20, clientY: 30 }] });
    fireEvent.touchStart(l, { touches: [{ clientX: 20, clientY: 30 }, { clientX: 90, clientY: 30 }] });
    act(() => { vi.advanceTimersByTime(800); });
    expect(edited).not.toHaveBeenCalled();
    fireEvent.touchStart(l, { touches: [{ clientX: 20, clientY: 30 }] });
    fireEvent.touchMove(l, { touches: [{ clientX: 20, clientY: 30 }, { clientX: 90, clientY: 30 }] });
    act(() => { vi.advanceTimersByTime(800); });
    expect(edited).not.toHaveBeenCalled();
    vi.useRealTimers();
  });

  it('says what the link does: a dialog, described in words, and the link cannot be dragged', () => {
    show([account('a1', 'Everyday', 2)]);
    const l = link('Everyday');
    expect(l.getAttribute('draggable')).toBe('false');
    expect(l.getAttribute('aria-haspopup')).toBe('dialog');
    expect(ACCOUNT_EDIT_HINT).toBe('Right-click, long-press or press Shift+F10 to edit the account');
    expect(screen.getByRole('link', { name: 'Everyday', description: withHint('2 transactions to approve or categorise') })).toBeTruthy();
  });
});

describe('the edit pencil in the account row', () => {
  it('is a real button named for the account, out of the tab order, beside the link and not inside it', () => {
    show([account('a1', 'Everyday', 3)]);
    const pen = screen.getByRole('button', { name: 'Edit Everyday' });
    expect(pen.getAttribute('tabindex')).toBe('-1');
    expect(pen.classList.contains('pen')).toBe(true);
    expect(pen.parentElement).toBe(row('Everyday'));
    expect(link('Everyday').contains(pen)).toBe(false);
    // The dot keeps its words and stays hidden from what is read.
    expect(dotIn(row('Everyday'))?.getAttribute('aria-hidden')).toBe('true');
  });

  it('opens the account dialog when pressed, with the focus on the link first', () => {
    let at: Element | null = null;
    edited.mockImplementation(() => { at = document.activeElement; });
    show([account('a1', 'Everyday', 0), account('a2', 'Bills', 0)]);
    fireEvent.click(screen.getByRole('button', { name: 'Edit Bills' }));
    expect(edited).toHaveBeenCalledTimes(1);
    expect(edited).toHaveBeenCalledWith('a2');
    expect(at).toBe(link('Bills'));
    edited.mockReset();
  });

  it('is drawn in the dot\'s place only while the row is pointed at or holds the focus, only where hovering is possible, and never moves the row', async () => {
    const nodeFs = 'node:fs';
    const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
    const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
    for (const file of [`${cwd}/src/styles/tokens-and-layout.css`, `${cwd}/../../mockups/assets/dosh.css`]) {
      const css = fs.readFileSync(file, 'utf8');
      // Out of the flow in the left gutter, hidden by default, so the row's height and alignment never change.
      expect(css).toMatch(/^\.acct-list \.acct \.pen \{[^}]*position: absolute; left: 1px; top: 50%; transform: translateY\(-50%\); visibility: hidden;/m);
      const media = css.match(/@media \(hover: hover\) \{\s*\.acct-list \.acct:hover \.pen[\s\S]*?\n\}/);
      expect(media).not.toBeNull();
      // Pointed at, or the link has KEYBOARD focus (a sibling selector and the dot inside the link: no :has, no :focus-within, which a
      // click would leave on, hiding the dot; the Edit dialog also returns focus with focusVisible false where the browser supports it).
      expect(media?.[0]).toMatch(/\.acct-list \.acct:hover \.pen, \.acct-list \.acct a:focus-visible ~ \.pen \{ visibility: visible; \}/);
      expect(media?.[0]).toMatch(/\.acct-list \.acct:hover \.att, \.acct-list \.acct a:focus-visible \.att \{ visibility: hidden; \}/);
      expect(css).not.toMatch(/:focus-within/);
      // Nothing outside that media shows the pencil or hides the dot on hover (a touch screen must never get it stuck).
      expect(css).not.toMatch(/^\.acct-list \.acct:(hover|focus-within) \.(pen|att)/m);
    }
  });
});

describe('the side panel spacing and group headings', () => {
  it('draws group headings in capitals through CSS alone, keeping the stored words, and gives rows a little more room', async () => {
    show([account('a1', 'Everyday', 0)]);
    // The words are unchanged for screen readers and for anything reading text.
    expect(heading('Cash').textContent).toContain('Cash');
    expect(screen.queryByText(/CASH/)).toBeNull();
    const nodeFs = 'node:fs';
    const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
    const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
    for (const file of [`${cwd}/src/styles/tokens-and-layout.css`, `${cwd}/../../mockups/assets/dosh.css`]) {
      const css = fs.readFileSync(file, 'utf8');
      expect(css).toMatch(/^\.acct-list \.grp > span \{[^}]*text-transform: uppercase;[^}]*letter-spacing: \.06em/m);
      expect(css).toMatch(/^\.acct-list \.acct \{[^}]*padding: 7px 8px 7px 20px/m);
    }
  });
});

describe('the side panel stylesheet rules', () => {
  it('keeps the shared rules in the stylesheets: callout and selection off only for coarse pointers, the menu inside the window, the panel never hidden above phone width, its width a custom property', async () => {
    const nodeFs = 'node:fs';
    const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
    const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
    for (const file of [`${cwd}/src/styles/tokens-and-layout.css`, `${cwd}/../../mockups/assets/dosh.css`]) {
      const css = fs.readFileSync(file, 'utf8');
      // Only a touch screen loses text selection and the callout.
      expect(css).toMatch(/@media \(pointer: coarse\) \{ \.acct-list \.acct a \{[^}]*-webkit-touch-callout: none;[^}]*user-select: none/);
      expect(css).not.toMatch(/^\.acct-list \.acct a \{[^}]*user-select: none/m);
      // The floating menu scrolls inside the window.
      expect(css).toMatch(/^\.budgetmenu \{[^}]*max-height: [^;]*100vh[^;]*; overflow-y: auto;/m);
      // The panel never hides above phone width (owner, 8 December 2026): no 1100 px rule at all, and the only rules that name the
      // pane with display: none (there are none) could sit in the phone block. The page-top menu bar is for the phone alone.
      expect(css).not.toMatch(/max-width: 1100px/);
      expect(css).not.toMatch(/\.accounts\s*\{[^}]*display: none/);
      // Nothing left of the removed hide rules: the phone block no longer shows a pane that nothing hides.
      expect(css).not.toMatch(/\.shell\.three > \.accounts \{ display: block/);
      expect(css).not.toMatch(/\.shell\.budget > \.accounts/);
      expect(css).not.toMatch(/\.shell\.budget \{ grid-template-columns: minmax\(0, 1fr\)/m);
      expect(css).toMatch(/body\.app main\.shell > \.accounts \{ display: flex; flex-direction: column; overflow: visible; height: 100%; \}/);
      // Its width: one custom property, with the default beside it, and a handle drawn only above phone width.
      // One authority: the stylesheet only reads the property (the width shown is worked out in JS, usePanelWidth).
      expect(css).toMatch(/^\.shell\.side \{ grid-template-columns: var\(--panel-w, 264px\) minmax\(0, 1fr\); \}/m);
      expect(css).not.toMatch(/min\(var\(--(panel|detail)-w/);
      expect(css).toMatch(/^\.panelgrip \{ display: none; \}/m);
      expect(css).toMatch(/@media \(min-width: 761px\) \{[^@]*\.panelgrip \{ display: block; position: absolute;[^}]*cursor: col-resize;[^}]*touch-action: none;/);
      expect(css).toMatch(/\.shell\.side > \.accounts \{ position: relative; \}/);
    }
  });
});

describe('the account row: review fixes', () => {
  const pen = (name: string) => screen.getByRole('button', { name: `Edit ${name}` });

  it('swallows the browser\'s own contextmenu for as long as the Menu key is held, and a moment after it comes up, never longer', () => {
    vi.useFakeTimers();
    show([account('a1', 'Everyday', 0)]);
    fireEvent.keyDown(link('Everyday'), { key: 'ContextMenu' });
    expect(edited).toHaveBeenCalledTimes(1);
    // Held for seconds (key repeats are ignored for the dialog, not for the swallowing): the browser's menu is still kept away.
    act(() => { vi.advanceTimersByTime(4000); });
    fireEvent.keyDown(document.body, { key: 'ContextMenu', repeat: true });
    expect(fireEvent.contextMenu(document.body)).toBe(false);
    expect(edited).toHaveBeenCalledTimes(1);
    // The key comes up; the contextmenu some browsers raise right after it is swallowed too.
    fireEvent.keyUp(document.body, { key: 'ContextMenu' });
    act(() => { vi.advanceTimersByTime(50); });
    expect(fireEvent.contextMenu(document.body)).toBe(false);
    // A later real right-click is never swallowed.
    act(() => { vi.advanceTimersByTime(400); });
    expect(fireEvent.contextMenu(document.body)).toBe(true);
    // Shift+F10 the same: released by either key.
    fireEvent.keyDown(link('Everyday'), { key: 'F10', shiftKey: true });
    expect(fireEvent.contextMenu(document.body)).toBe(false);
    act(() => { vi.advanceTimersByTime(3000); });
    expect(fireEvent.contextMenu(document.body)).toBe(false);
    fireEvent.keyUp(document.body, { key: 'F10' });
    act(() => { vi.advanceTimersByTime(400); });
    expect(fireEvent.contextMenu(document.body)).toBe(true);
    expect(edited).toHaveBeenCalledTimes(2);
    act(() => { vi.runAllTimers(); });
    vi.useRealTimers();
  });

  it('tracks the held key by its code, and any key up that is not a tracked key held ends it, so no platform leaves right-clicks swallowed', () => {
    vi.useFakeTimers();
    show([account('a1', 'Everyday', 0)]);
    // The key is reported as one thing on the way down and another on the way up: the code still pairs them, or the unknown release clears.
    fireEvent.keyDown(link('Everyday'), { key: 'ContextMenu', code: 'ContextMenu' });
    expect(fireEvent.contextMenu(document.body)).toBe(false);
    fireEvent.keyUp(document.body, { key: 'Unidentified', code: 'ContextMenu' });
    act(() => { vi.advanceTimersByTime(400); });
    expect(fireEvent.contextMenu(document.body)).toBe(true);
    fireEvent.keyDown(link('Everyday'), { key: 'ContextMenu', code: 'ContextMenu' });
    expect(fireEvent.contextMenu(document.body)).toBe(false);
    fireEvent.keyUp(document.body, { key: 'Whatever', code: 'SomethingElse' });   // released under a code nothing tracked
    act(() => { vi.advanceTimersByTime(400); });
    expect(fireEvent.contextMenu(document.body)).toBe(true);
    // Shift+F10: Shift coming up first, then F10, ends it only with the last tracked key.
    fireEvent.keyDown(link('Everyday'), { key: 'F10', code: 'F10', shiftKey: true });
    expect(fireEvent.contextMenu(document.body)).toBe(false);
    fireEvent.keyUp(document.body, { key: 'F10', code: 'F10' });
    act(() => { vi.advanceTimersByTime(400); });
    expect(fireEvent.contextMenu(document.body)).toBe(true);
    act(() => { vi.runAllTimers(); });
    vi.useRealTimers();
  });

  it('stops swallowing when the window loses the focus with the key down (its key up will never come)', () => {
    show([account('a1', 'Everyday', 0)]);
    fireEvent.keyDown(link('Everyday'), { key: 'ContextMenu' });
    expect(fireEvent.contextMenu(document.body)).toBe(false);
    fireEvent.blur(window);
    expect(fireEvent.contextMenu(document.body)).toBe(true);
  });

  it('leaves the browser\'s menu alone when nothing key-opened the dialog, away from an account row', () => {
    show([account('a1', 'Everyday', 0)]);
    expect(fireEvent.contextMenu(document.body)).toBe(true);
    expect(edited).not.toHaveBeenCalled();
  });

  it('gives the pencil the dot\'s words as its title, so they can still be read while it stands in; no title when there is no dot', () => {
    show([account('a1', 'Everyday', 3), account('a2', 'Bills', 0), account('a3', 'Card', 2, { bankFeedStopped: true })]);
    expect(pen('Everyday').getAttribute('title')).toBe('3 transactions to approve or categorise');
    expect(pen('Everyday').getAttribute('title')).toBe(dotIn(row('Everyday'))?.getAttribute('title'));
    expect(pen('Card').getAttribute('title')).toBe(dotIn(row('Card'))?.getAttribute('title'));
    expect(pen('Card').getAttribute('title')).toContain('Bank feed stopped');
    expect(pen('Bills').hasAttribute('title')).toBe(false);
  });

  it('opens the dialog once on a right-click on the pencil itself', () => {
    show([account('a1', 'Everyday', 0)]);
    expect(fireEvent.contextMenu(pen('Everyday'))).toBe(false);
    expect(edited).toHaveBeenCalledTimes(1);
    expect(edited).toHaveBeenCalledWith('a1');
  });
});
