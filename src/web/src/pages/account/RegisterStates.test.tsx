import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';

// What a transaction's state means (owner, 11 December 2026; SPEC 4.20; mockups/register.html, all-accounts.html): four
// symbols with their words and legend on both registers, and the header's balance line. The whole app against the invented
// server, fresh each test.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID, FIXTURE_SECOND_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');

function open(path: string) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[path]}>
        <App />
      </MemoryRouter>
    </QueryClientProvider>,
  );
}
const everyday = `/b/${FIXTURE_BUDGET_ID}/accounts/everyday`;
const everything = `/b/${FIXTURE_BUDGET_ID}/accounts/all`;

beforeEach(() => { sessionStorage.clear(); server.api = createFixtureApi({ signedIn: true }); });
afterEach(() => { cleanup(); localStorage.clear(); });

const rowOf = async (label: RegExp) => (await screen.findByRole('checkbox', { name: label })).closest('tr') as HTMLTableRowElement;
/** A row's state control: its words (before the payee), its class and what is drawn in it. */
const stateOf = (row: HTMLTableRowElement) => {
  const b = row.querySelector('button.st') as HTMLButtonElement;
  return { words: b.getAttribute('aria-label')?.split('.')[0], title: b.title, className: b.className, text: b.textContent, padlock: !!b.querySelector('svg') };
};
const line = () => {
  const sum = document.querySelector('.acct-head .sum') as HTMLElement;
  return { label: sum.getAttribute('aria-label'), words: [...sum.children].map((c) => c.textContent) };
};
const read = async (path: string) => {
  const nodeFs = 'node:fs';
  const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
  const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
  return fs.readFileSync(`${cwd}/${path}`, 'utf8');
};

describe.each([['an account', everyday], ['All accounts', everything]])('on %s', (_name, path) => {
  it('each state has its own symbol and words', async () => {
    open(path);
    expect(stateOf(await rowOf(/^Select Harvest Lane Grocer, −\$167\.30/))).toEqual({
      words: 'To approve', title: 'To approve. From the bank. Choose a category, then tick to approve.', className: 'st a', text: '', padlock: false });
    expect(stateOf(await rowOf(/^Select Evergas/))).toMatchObject({ words: 'To approve', title: 'To approve. From the bank. Tick to approve.', className: 'st a' });
    expect(stateOf(await rowOf(/^Select Corner Fruit Shop/))).toEqual({ words: 'Not cleared', title: 'Not cleared', className: 'st u', text: '✓', padlock: false });
    expect(stateOf(await rowOf(/^Select Coastline Fuel/))).toEqual({ words: 'Cleared', title: 'Cleared', className: 'st c', text: '✓', padlock: false });
    const locked = [...document.querySelectorAll<HTMLButtonElement>('.reg tbody button.st.r')][0]?.closest('tr') as HTMLTableRowElement;
    expect(stateOf(locked)).toMatchObject({ words: 'Reconciled', className: 'st r', padlock: true });
    expect((await rowOf(/^Select Evergas/)).className).toContain('fresh');
  });

  it('the legend names the four', async () => {
    open(path);
    await rowOf(/^Select Evergas/);
    const legend = document.querySelector('.reg .keys:not(.tips)') as HTMLElement;
    const entries = [...legend.children].slice(0, 4);
    expect(entries.map((s) => [s.querySelector('.st')?.className, s.lastChild?.textContent])).toEqual([
      ['st u', 'Not at the bank yet'], ['st a', 'From the bank, for you to approve'], ['st c', 'Cleared'], ['st r', 'Reconciled'],
    ]);
    expect(entries[1]?.querySelector('.st')?.textContent).toBe('');
  });
});

describe('the header’s balance line', () => {
  it('reads cleared, to approve, not cleared and balance, then leaves out To approve while nothing waits', async () => {
    open(everyday);
    await rowOf(/^Select Evergas/);
    expect(line()).toEqual({ label: 'Cleared plus to approve plus not cleared equals balance',
      words: ['Cleared$5,263.10', '+', 'To approve−$351.10', '+', 'Not cleared−$99.60', '=', 'Balance$4,812.40'] });
    cleanup();

    // The trial budget's card has nothing waiting.
    open(`/b/${FIXTURE_SECOND_BUDGET_ID}/accounts/tr-card`);
    await waitFor(() => expect(document.querySelector('.acct-head .sum')).toBeTruthy());
    expect(line().label).toBe('Cleared plus not cleared equals balance');
    expect(line().words.filter((w) => w?.startsWith('To approve'))).toEqual([]);
    expect(line().words).toHaveLength(5);
  });

  it('takes its figures from the server, working none out', async () => {
    const real = server.api;
    server.api = new Proxy(real, { get: (t, key: string) => key !== 'forBudget' ? (t as unknown as Record<string, unknown>)[key]
      : (id: string) => new Proxy(real.forBudget(id), { get: (b, k: string) => k !== 'listAccounts' ? (b as unknown as Record<string, unknown>)[k]
        : async () => (await b.listAccounts()).map((a) => ({ ...a, toApproveCents: 1234, notClearedCents: 5678 })) }) });
    open(everyday);
    await rowOf(/^Select Evergas/);
    expect(line().words).toEqual(expect.arrayContaining(['To approve$12.34', 'Not cleared$56.78']));
  });
});

it('ticking a cleared bank row puts it back to To approve', async () => {
  open(`/b/${FIXTURE_SECOND_BUDGET_ID}/accounts/tr-spending`);
  const tick = async (want: string) => {
    const row = await rowOf(/^Select Kingfisher Craft Supplies/);
    await waitFor(() => expect(stateOf(row).words).toBe(want));
    fireEvent.click(within(row).getByRole('button', { name: new RegExp(`^${want}\\.`) }));
  };
  await tick('To approve');
  await tick('Cleared');
  await waitFor(async () => expect(stateOf(await rowOf(/^Select Kingfisher Craft Supplies/)).words).toBe('To approve'));
  // The toast says what happened, from the answer.
  await waitFor(() => expect(document.querySelector('#toast')?.textContent).toBe('Marked not cleared, so it waits for approval again'));
  // Still a match, so its link icon is back.
  expect(within(await rowOf(/^Select Kingfisher Craft Supplies/)).getByRole('button', { name: 'Matched with a bank transaction' })).toBeTruthy();
});

describe('the To approve symbol', () => {
  it('is an amber circle with a dot painted from its own centre, in the mock-up and here line for line', async () => {
    const client = await read('src/styles/tokens-and-layout.css'), mockup = await read('../../mockups/assets/dosh.css');
    for (const rule of [
      '.st.a { border-color: var(--short); background: radial-gradient(circle, var(--short) 3.6px, transparent 4.4px); }',
      '.keys .st.a { background: radial-gradient(circle, var(--short) 3.1px, transparent 3.9px); }',
    ]) { expect(client).toContain(rule); expect(mockup).toContain(rule); }
    // A separate dot box beside a 1.5px border landed half a pixel off centre at some screen scales.
    expect(client).not.toContain('.st.a::after');
    expect(mockup).not.toContain('.st.a::after');
  });
});
