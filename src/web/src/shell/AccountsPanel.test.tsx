import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import type { Account } from '../api/types';

// The panel reads the server's accounts and nothing else: no register, no rows. The counts here match no rows at all,
// so a dot can only come from the server's attentionCount.
const served = vi.hoisted(() => ({ accounts: [] as Account[], version: undefined as { version: string } | undefined }));
vi.mock('../queries', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../queries')>()),
  useAccounts: () => ({ data: served.accounts }),
  useVersion: () => ({ data: served.version }),
}));

const { AccountsPanel, ACCOUNT_MENU_HINT } = await import('./AccountsPanel');
const withHint = (d: string) => `${d} ${ACCOUNT_MENU_HINT}`;
const { BudgetScope } = await import('../budgets/scope');

const account = (id: string, name: string, attentionCount: number, extra: Partial<Account> = {}): Account => ({
  id, budgetId: 'b1', name, group: 'cash', trackingKind: null, balanceCents: 1000, clearedBalanceCents: 1000, isClosed: false,
  hasTransactions: true, attentionCount, paymentCategoryId: null, lastReconciledAt: null, loan: null, bankFeed: null, bankFeedStopped: false, ...extra,
});

const edited = vi.fn();
function show(accounts: Account[]) {
  served.accounts = accounts;
  render(
    <MemoryRouter>
      <BudgetScope.Provider value="b1">
        <AccountsPanel activeId={undefined} onAdd={null} onEdit={edited} />
      </BudgetScope.Provider>
    </MemoryRouter>,
  );
}
const ATTENTION = 'Holds transactions to approve or categorise';
/** An account's link, found by its accessible name: the account's name and nothing else. */
const link = (name: string) => screen.getByRole('link', { name });
const row = (name: string) => link(name).closest('.acct') as HTMLElement;
const dotIn = (el: HTMLElement) => el.querySelector<HTMLElement>('.att');
/** A group's heading button, by the group's label at the start of its name. */
const heading = (label: string) => screen.getByRole('button', { name: new RegExp(`^. ${label}`) });

afterEach(() => { cleanup(); served.version = undefined; edited.mockClear(); vi.useRealTimers(); });

describe('the attention dot in the accounts panel', () => {
  it('names each account link by the account alone, and describes it with how many wait, singular and plural', () => {
    show([account('a1', 'Everyday', 1), account('a2', 'Savings', 2), account('a3', 'Bills', 0)]);
    expect(screen.getByRole('link', { name: 'Everyday', description: withHint('1 transaction to approve or categorise') })).toBeTruthy();
    expect(screen.getByRole('link', { name: 'Savings', description: withHint('2 transactions to approve or categorise') })).toBeTruthy();
    expect(screen.getByRole('link', { name: 'Bills', description: ACCOUNT_MENU_HINT })).toBeTruthy();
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
    // The pencil is gone (the account menu replaced it): no rule for it, and the dot stays put on every device.
    expect(css).not.toMatch(/\.pen\b/);
    expect(css).not.toMatch(/\.acct:hover \.att \{ visibility: hidden/);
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
  const MEMBER = 'Bank feed stopped. An admin can fix this.';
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
      <MemoryRouter>
        <BudgetScope.Provider value="b1">
          <AccountsPanel activeId={undefined} allActive onAdd={null} onEdit={edited} />
        </BudgetScope.Provider>
      </MemoryRouter>,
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

  it('shows the version the server read gives, as the last thing in the panel, below Add account', () => {
    served.version = { version: '4.5.6-dev+0a1b2c3' };
    show([account('a1', 'Everyday', 0)]);
    const line = screen.getByText('Version 4.5.6-dev+0a1b2c3');
    expect(line.classList.contains('version')).toBe(true);
    const panel = line.closest('.acct-scroll') as HTMLElement; // the list under the budget name (it scrolls, the menu floats)
    expect(panel.lastElementChild).toBe(line);
    expect(line.previousElementSibling).toBe(screen.getByRole('button', { name: '+ Add account' }));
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
});

describe('the account menu (replaces the edit pencil)', () => {
  const menu = () => screen.queryByRole('menu');
  const editItem = () => screen.getByRole('menuitem', { name: /Edit account/ });

  it('has no pencil button', () => {
    show([account('a1', 'Everyday', 0)]);
    expect(screen.queryByRole('button', { name: 'Edit Everyday' })).toBeNull();
    expect(menu()).toBeNull();
  });

  it('opens on a right-click with one item, Edit account..., that opens the account dialog', () => {
    show([account('a1', 'Everyday', 0), account('a2', 'Bills', 0)]);
    expect(fireEvent.contextMenu(link('Bills'))).toBe(false); // the browser's own menu is prevented
    expect(screen.getByRole('menu', { name: 'Actions for Bills' })).toBeTruthy();
    expect(screen.getAllByRole('menuitem')).toHaveLength(1);
    fireEvent.click(editItem());
    expect(edited).toHaveBeenCalledWith('a2');
    expect(menu()).toBeNull();
  });

  it('opens from the Menu key and from Shift+F10 on a focused link, and only from those', () => {
    show([account('a1', 'Everyday', 0)]);
    expect(fireEvent.keyDown(link('Everyday'), { key: 'Enter' })).toBe(true);
    expect(fireEvent.keyDown(link('Everyday'), { key: 'F10' })).toBe(true);
    expect(menu()).toBeNull();
    expect(fireEvent.keyDown(link('Everyday'), { key: 'ContextMenu' })).toBe(false);
    expect(menu()).not.toBeNull();
    cleanup();
    show([account('a1', 'Everyday', 0)]);
    expect(fireEvent.keyDown(link('Everyday'), { key: 'F10', shiftKey: true })).toBe(false);
    expect(menu()).not.toBeNull();
    fireEvent.keyDown(editItem(), { key: 'Enter' });
    expect(edited).toHaveBeenCalledWith('a1');
  });

  it('does not open from a held Menu key, though the key is still taken from the browser', () => {
    show([account('a1', 'Everyday', 0)]);
    expect(fireEvent.keyDown(link('Everyday'), { key: 'ContextMenu', repeat: true })).toBe(false);
    expect(menu()).toBeNull();
  });

  it('chooses with E, the letter its item shows, once', () => {
    show([account('a1', 'Everyday', 0)]);
    fireEvent.keyDown(link('Everyday'), { key: 'ContextMenu' });
    expect(editItem().getAttribute('aria-keyshortcuts')).toBe('E');
    fireEvent.keyDown(editItem(), { key: 'e' });
    expect(edited).toHaveBeenCalledTimes(1);
    expect(edited).toHaveBeenCalledWith('a1');
  });

  it('chooses nothing on a held Enter or letter, and Escape closes it', () => {
    show([account('a1', 'Everyday', 0)]);
    fireEvent.keyDown(link('Everyday'), { key: 'ContextMenu' });
    expect(fireEvent.keyDown(editItem(), { key: 'Enter', repeat: true })).toBe(false);
    expect(fireEvent.keyDown(editItem(), { key: 'e', repeat: true })).toBe(false);
    expect(edited).not.toHaveBeenCalled();
    fireEvent.keyDown(editItem(), { key: 'Escape' });
    expect(menu()).toBeNull();
  });

  it('opens after a still touch of 500 ms, and the lift that follows is stopped so nothing opens twice', () => {
    vi.useFakeTimers();
    show([account('a1', 'Everyday', 0)]);
    const l = link('Everyday');
    fireEvent.touchStart(l, { touches: [{ clientX: 20, clientY: 30 }] });
    act(() => { vi.advanceTimersByTime(499); });
    expect(menu()).toBeNull();
    act(() => { vi.advanceTimersByTime(2); });
    expect(menu()).not.toBeNull();
    // It sits just below the row (the row's own box is all zero in jsdom, so its bottom is 0), not at the finger.
    expect((menu() as HTMLElement).style.top).toBe('8px');
    // The finger lifting is prevented, so no click (no navigation) and no mouse events follow.
    expect(fireEvent.touchEnd(l)).toBe(false);
    expect(menu()).not.toBeNull();
    act(() => { vi.runAllTimers(); });
    vi.useRealTimers();
  });

  it('does not open when the touch moves, is lifted early or is cancelled; a short tap lets the click through', () => {
    vi.useFakeTimers();
    show([account('a1', 'Everyday', 0)]);
    const l = link('Everyday');
    fireEvent.touchStart(l, { touches: [{ clientX: 20, clientY: 30 }] });
    fireEvent.touchMove(l, { touches: [{ clientX: 20, clientY: 60 }] });
    act(() => { vi.advanceTimersByTime(800); });
    expect(menu()).toBeNull();
    fireEvent.touchStart(l, { touches: [{ clientX: 20, clientY: 30 }] });
    act(() => { vi.advanceTimersByTime(200); });
    expect(fireEvent.touchEnd(l)).toBe(true); // a tap: the click is not prevented
    act(() => { vi.advanceTimersByTime(800); });
    expect(menu()).toBeNull();
    fireEvent.touchStart(l, { touches: [{ clientX: 20, clientY: 30 }] });
    fireEvent.touchCancel(l);
    act(() => { vi.advanceTimersByTime(800); });
    expect(menu()).toBeNull();
    expect(link('Everyday').getAttribute('href')).toBe('/b/b1/accounts/a1');
    fireEvent.click(l);
    expect(menu()).toBeNull();
    expect(edited).not.toHaveBeenCalled();
    vi.useRealTimers();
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

describe('the account menu: review fixes', () => {
  const menu = () => screen.queryByRole('menu') as HTMLElement | null;

  it('puts the focus back on the account link before the dialog opens, so closing the dialog returns there', () => {
    let at: Element | null = null;
    edited.mockImplementation(() => { at = document.activeElement; });
    show([account('a1', 'Everyday', 0)]);
    fireEvent.contextMenu(link('Everyday'));
    fireEvent.click(screen.getByRole('menuitem', { name: /Edit account/ }));
    expect(edited).toHaveBeenCalledWith('a1');
    expect(at).toBe(link('Everyday'));
    edited.mockReset();
  });

  it('says the menu exists: every account link is a menu button with a hidden description of how to open it', () => {
    show([account('a1', 'Everyday', 2)]);
    const l = link('Everyday');
    expect(l.getAttribute('aria-haspopup')).toBe('menu');
    expect(ACCOUNT_MENU_HINT).toBe('Right-click, long-press or press Shift+F10 for Edit account');
    expect(screen.getByRole('link', { name: 'Everyday', description: withHint('2 transactions to approve or categorise') })).toBeTruthy();
  });

  it('opens on a right-click anywhere on the row, the balance included, and the link cannot be dragged', () => {
    show([account('a1', 'Everyday', 0)]);
    expect(link('Everyday').getAttribute('draggable')).toBe('false');
    expect(fireEvent.contextMenu(row('Everyday').querySelector('b') as HTMLElement)).toBe(false);
    expect(screen.getByRole('menu', { name: 'Actions for Everyday' })).toBeTruthy();
  });

  it('ignores the browser\'s own contextmenu after a long press: it neither reopens nor moves the menu', () => {
    vi.useFakeTimers();
    show([account('a1', 'Everyday', 0)]);
    const l = link('Everyday');
    fireEvent.touchStart(l, { touches: [{ clientX: 20, clientY: 30 }] });
    act(() => { vi.advanceTimersByTime(501); });
    expect(menu()?.style.top).toBe('8px');
    expect(fireEvent.contextMenu(l, { clientX: 40, clientY: 300 })).toBe(false);
    expect(menu()?.style.top).toBe('8px');
    // A contextmenu that comes first, while the finger is still down, is the long press: it opens below the row, once.
    fireEvent.keyDown(menu() as HTMLElement, { key: 'Escape' });
    expect(menu()).toBeNull();
    act(() => { vi.advanceTimersByTime(2000); });
    fireEvent.touchStart(l, { touches: [{ clientX: 20, clientY: 30 }] });
    act(() => { vi.advanceTimersByTime(100); });
    fireEvent.contextMenu(l, { clientX: 40, clientY: 300 });
    expect(menu()?.style.top).toBe('8px');
    act(() => { vi.advanceTimersByTime(600); });
    expect(menu()?.style.top).toBe('8px');
    expect(screen.getAllByRole('menu')).toHaveLength(1);
    vi.useRealTimers();
  });

  it('ignores a contextmenu that arrives just after the finger lifted from a long press', () => {
    vi.useFakeTimers();
    show([account('a1', 'Everyday', 0)]);
    const l = link('Everyday');
    fireEvent.touchStart(l, { touches: [{ clientX: 20, clientY: 30 }] });
    act(() => { vi.advanceTimersByTime(501); });
    fireEvent.touchEnd(l);
    act(() => { vi.advanceTimersByTime(300); });
    fireEvent.contextMenu(l, { clientX: 40, clientY: 300 });
    expect(menu()?.style.top).toBe('8px');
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
    expect(menu()).toBeNull();
    fireEvent.touchStart(l, { touches: [{ clientX: 20, clientY: 30 }] });
    fireEvent.touchMove(l, { touches: [{ clientX: 20, clientY: 30 }, { clientX: 90, clientY: 30 }] });
    act(() => { vi.advanceTimersByTime(800); });
    expect(menu()).toBeNull();
    vi.useRealTimers();
  });

  it('keeps the shared rules in the stylesheets: callout and selection off only for coarse pointers, the menu inside the window, the pane hidden on the budget page', async () => {
    const nodeFs = 'node:fs';
    const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
    const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
    for (const file of [`${cwd}/src/styles/tokens-and-layout.css`, `${cwd}/../../mockups/assets/dosh.css`]) {
      const css = fs.readFileSync(file, 'utf8');
      // 7: only a touch screen loses text selection and the callout.
      expect(css).toMatch(/@media \(pointer: coarse\) \{ \.acct-list \.acct a \{[^}]*-webkit-touch-callout: none;[^}]*user-select: none/);
      expect(css).not.toMatch(/^\.acct-list \.acct a \{[^}]*user-select: none/m);
      // 6: the floating menu scrolls inside the window.
      expect(css).toMatch(/^\.budgetmenu \{[^}]*max-height: [^;]*100vh[^;]*; overflow-y: auto;/m);
      // 1: no rule that names the pane in the fixed frame may set display (it would outrank the hide rules); the flex column
      // that holds the menu is at zero specificity, and the hide rules stay for the budget page and the three-column pages.
      for (const m of css.matchAll(/body\.app main\.shell > \.accounts \{([^}]*)\}/g)) expect(m[1]).not.toMatch(/display/);
      expect(css).toMatch(/:where\(body\.app main\.shell\) > \.accounts \{ display: flex; flex-direction: column; \}/);
      expect(css).toMatch(/@media \(max-width: 1100px\) \{\s*\.shell\.budget \{[^}]*\}\s*\.shell\.budget > \.accounts \{ display: none; \}/);
      expect(css).toMatch(/\.shell\.three > \.accounts \{ display: none; \}/);
    }
  });
});
