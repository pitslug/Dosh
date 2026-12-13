import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';

// The register's keyboard tips (owner, 1 December 2026; mockups/register.html): one line, for the register or for the row
// being edited, never both, in one grid cell so opening a row never moves the table; the legend's shorter sentence; and
// the tick box without the browser's margins, which drew an ellipsis after it.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');

function open() {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[`/b/${FIXTURE_BUDGET_ID}/accounts/everyday`]}>
        <App />
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

beforeEach(() => { sessionStorage.clear(); server.api = createFixtureApi({ signedIn: true }); });
afterEach(() => { cleanup(); localStorage.clear(); });

const read = async (path: string) => {
  const nodeFs = 'node:fs';
  const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
  const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
  return fs.readFileSync(`${cwd}/${path}`, 'utf8');
};
/** Each tip as text; key caps side by side read as one ("CtrlZ"), as the mock-up draws them. */
const words = (set: Element) => [...set.children].map((s) => s.textContent?.replace(/\s+/g, ' ').trim());

describe('the keyboard tips', () => {
  it('show the register\'s keys, and the edit row\'s while a row is open, in one place', async () => {
    open();
    const tips = await waitFor(() => { const t = document.querySelector('.reg .keys.tips'); if (!t) throw new Error('no tips'); return t; });
    const [register, row] = [...tips.querySelectorAll('.tipset')];
    expect(register?.getAttribute('aria-label')).toBe('Register keys');
    expect(register?.getAttribute('role')).toBe('note');
    expect(words(register as Element)).toEqual([
      '↑↓ move', 'Space select', 'E edit', 'N new', 'A approve', 'C clear', 'D duplicate', 'Del delete', 'R reconcile', 'CtrlZ undo', '/ search', 'Right-click menu',
    ]);
    expect(row?.className).toBe('tipset off');
    expect(row?.getAttribute('aria-hidden')).toBe('true');
    expect(words(row as Element)).toEqual(['Enter Tab next', 'ShiftTab back', 'Enter in Out or In (in a split, the last line): save', 'CtrlEnter save', 'Esc cancel', '+− day']);

    fireEvent.click(screen.getByRole('button', { name: /Add transaction/ }));
    await screen.findByRole('button', { name: 'Save' });
    expect(register?.className).toBe('tipset off');
    expect(register?.getAttribute('aria-hidden')).toBe('true');
    expect(row?.className).toBe('tipset');
    expect(row?.getAttribute('aria-label')).toBe('Keys in the row being edited');
    expect(within(row as HTMLElement).getAllByText((_, el) => el?.tagName === 'KBD').length).toBeGreaterThan(0);
  });

  it('keep the same height either way: both sets share one grid cell and the one not in use is hidden, not removed', async () => {
    const client = await read('src/styles/tokens-and-layout.css');
    for (const line of ['.keys.tips { display: grid; }', '.tipset { grid-area: 1 / 1; display: flex; flex-wrap: wrap; gap: 6px 14px; }', '.tipset.off { visibility: hidden; }']) {
      expect(client).toContain(line);
    }
  });
});

describe('the legend', () => {
  it('has no sentence about bold rows: the To approve entry says it', async () => {
    open();
    await screen.findByText('Southern Mobile');
    expect(screen.queryByText(/Bold rows came from the bank/)).toBeNull();
    expect(screen.queryByText(/Every transaction needs a category\. Bold rows/)).toBeNull();
  });
});

describe('the tick box', () => {
  it('has no margin, so it fits its 40 px cell and no ellipsis follows it', async () => {
    const client = await read('src/styles/tokens-and-layout.css');
    expect(client).toContain('.reg input[type=checkbox] { width: 16px; height: 16px; margin: 0; accent-color: var(--ink); vertical-align: middle; }');
    expect(await read('src/styles/app.css')).not.toMatch(/\.reg input\[type=checkbox\][^{]*\{[^}]*margin/);
  });
});
