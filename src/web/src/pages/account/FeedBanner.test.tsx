import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';
import type { Account } from '../../api/types';
import type { FixtureOptions } from '../../api/fixtures';

// The strip at the top of an account's page while its bank feed has stopped (docs/SPEC.md 4.18, "Web client"), in the
// whole app against the invented server, fresh for each test. The Credit card's feed starts stopped, Everyday's working.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');
const { FeedBanner } = await import('./FeedBanner');
const { keys } = await import('../../queries');

const B = FIXTURE_BUDGET_ID;
const MEMBER_WORDS = 'Bank feed stopped. An administrator can fix this.';
const start = (extra: FixtureOptions = {}) => { server.api = createFixtureApi({ signedIn: true, ...extra }); };
let qc: QueryClient;
async function open(id: string) {
  qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[`/b/${B}/accounts/${id}`]}><App /></MemoryRouter>
    </QueryClientProvider>,
  );
  // The header is drawn from the account list, so from here the strip is there or it is not.
  await waitFor(() => { if (!document.querySelector('.acct-head h1')) throw new Error('no account yet'); });
}
const strip = () => document.querySelector<HTMLElement>('.feedstop');
const theStrip = () => { const el = strip(); if (!el) throw new Error('no strip'); return within(el); };
const fix = () => theStrip().getByRole('button', { name: 'Fix…' });
const heading = () => document.querySelector('.acct-head h1');

beforeEach(() => { sessionStorage.clear(); start(); });
afterEach(() => { cleanup(); localStorage.clear(); });

describe('the strip over an account whose bank feed has stopped', () => {
  it('tells an admin why, in the server\'s words, between the figures and the tools', async () => {
    await open('card');
    expect(strip()?.textContent).toContain('Bank feed stopped. Sharing was stopped at openfeed.');
    expect(strip()?.getAttribute('role')).toBe('status');
    expect(strip()?.previousElementSibling?.classList.contains('sum')).toBe(true);
    expect(strip()?.nextElementSibling?.classList.contains('toolrow')).toBe(true);
  });

  it('is above the to-do banner when both are there', async () => {
    start({ bankFeedLinks: { everydayLink: 'notUpdating' } });
    await open('everyday');
    const todo = await waitFor(() => { const el = document.querySelector('.todo'); if (!el) throw new Error('no to-do banner yet'); return el; });
    expect(strip()?.nextElementSibling).toBe(todo);
    expect(todo.nextElementSibling?.classList.contains('toolrow')).toBe(true);
  });

  it('shows the words of a feed that is only not updating', async () => {
    start({ bankFeedLinks: { everydayLink: 'notUpdating' } });
    await open('everyday');
    expect(strip()?.textContent).toMatch(/Bank feed stopped\. Not updating since \d{1,2} \w+ \d{4}, /);
  });

  it('is there for a loan, and Fix bank feed… opens its dialog at the Bank feed box', async () => {
    start({ bankFeed: { keys: 'ready', clientId: 'app-3f6c2a9e-0b41-4d7a-9c55-1e8f20d4b7a6', appId: '3f6c2a9e-0b41-4d7a-9c55-1e8f20d4b7a6' }, bankFeedLinks: { syncStops: 'sharingStopped' } });
    const b = server.api.forBudget(B);
    const choice = (await b.listBankAccounts())[0];
    if (!choice) throw new Error('no bank account');
    await b.linkBank('mortgage', { connectionId: choice.connectionId, bankAccountId: choice.bankAccountId, startDate: '2026-12-01' });
    await b.syncBank('mortgage');
    await open('mortgage');
    expect(strip()?.textContent).toContain('Bank feed stopped. Sharing was stopped at openfeed.');
    fireEvent.click(fix());
    const dialog = await screen.findByRole('dialog', { name: 'Edit Home loan' });
    const box = within(await within(dialog).findByRole('group', { name: 'Bank feed' }));
    expect(box.getByRole('button', { name: 'Reconnect' })).toBeTruthy();
  });

  it('tells a member only that an admin can fix it, with no button', async () => {
    start({ viewer: 'member' });
    await open('card');
    expect(strip()?.textContent).toBe(MEMBER_WORDS);
    expect(theStrip().queryByRole('button')).toBeNull();
  });

  it('is not there while the feed works, or on an account with no feed', async () => {
    await open('everyday');
    expect(strip()).toBeNull();
    cleanup();
    await open('bills');
    expect(strip()).toBeNull();
  });

  it('is not there on a closed account, whose dialog has no bank feed to fix', async () => {
    const card = (await server.api.forBudget(B).listAccounts()).find((a) => a.id === 'card') as Account;
    const { rerender } = render(<FeedBanner account={card} />, { wrapper: ({ children }) => <QueryClientProvider client={new QueryClient()}>{children}</QueryClientProvider> });
    expect(strip()).not.toBeNull();
    rerender(<FeedBanner account={{ ...card, isClosed: true }} />);
    expect(strip()).toBeNull();
  });
});

describe('Fix bank feed…', () => {
  it('opens this account\'s dialog, with its Bank feed box, and gives the focus back when it closes', async () => {
    await open('card');
    // A click alone, with no focus: not every browser focuses a button that is clicked.
    fireEvent.click(fix());
    const dialog = await screen.findByRole('dialog', { name: /Edit/ });
    expect((within(dialog).getByLabelText('Name') as HTMLInputElement).value).toBe(heading()?.textContent);
    expect(await within(dialog).findByRole('button', { name: 'Reconnect' })).toBeTruthy();
    fireEvent.keyDown(dialog, { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(document.activeElement).toBe(fix());
  });

  it('leaves the strip gone and the focus on the account\'s name when the feed is put right in the dialog', async () => {
    start({ bankFeedLinks: { everydayLink: 'notUpdating' } });
    await open('everyday');
    fix().focus();
    fireEvent.click(fix());
    const dialog = await screen.findByRole('dialog', { name: /Edit/ });
    fireEvent.click(await within(dialog).findByRole('button', { name: 'Sync now' }));
    await waitFor(() => expect(strip()).toBeNull());
    fireEvent.keyDown(dialog, { key: 'Escape' });
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(document.activeElement).toBe(heading());
  });

  it('moves the focus to the account\'s name when the feed comes right while the button holds it', async () => {
    await open('card');
    fix().focus();
    act(() => {
      qc.setQueryData<Account[]>(keys.accounts(B), (all) => all?.map((a) => (a.id === 'card' ? { ...a, bankFeedStopped: false } : a)));
    });
    await waitFor(() => expect(strip()).toBeNull());
    expect(document.activeElement).toBe(heading());
  });

  it('leaves the focus where it is when the strip goes and the button did not hold it', async () => {
    await open('card');
    const search = screen.getByRole('searchbox', { name: 'Search' });
    search.focus();
    act(() => {
      qc.setQueryData<Account[]>(keys.accounts(B), (all) => all?.map((a) => (a.id === 'card' ? { ...a, bankFeedStopped: false } : a)));
    });
    await waitFor(() => expect(strip()).toBeNull());
    expect(document.activeElement).toBe(search);
  });
});

describe('the strip\'s style', () => {
  it('is ported from the mock-up line for line', async () => {
    const nodeFs = 'node:fs';
    const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
    const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
    const lines = (path: string) => fs.readFileSync(`${cwd}/${path}`, 'utf8').split(/\r?\n/).filter((l) => l.includes('.feedstop') || l.startsWith('.titlerow h1'));
    const mock = lines('../../mockups/assets/dosh.css');
    expect(mock).toHaveLength(4);
    expect(lines('src/styles/tokens-and-layout.css')).toEqual(mock);
  });
});
