import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, within, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';

// The register against the invented server, fresh for each test (owner, 1 December 2026: click to select, click again to edit).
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

/** A row found by its select box, whose name is the payee and amount. */
const rowOf = async (name: RegExp) => (await screen.findByRole('checkbox', { name })).closest('tr') as HTMLElement;
const fruit = () => rowOf(/^Select Corner Fruit Shop/);
const editRowOpen = (payee: string) => screen.queryByRole('textbox', { name: new RegExp(`^Amount out, ${payee}`) }) !== null;
const openRows = () => document.querySelectorAll('tbody tr.editing:not(.split)').length;
const currentRows = () => [...document.querySelectorAll('tbody tr.cur:not(.editing)')];

describe('clicking a row in the register', () => {
  it('makes a row that is not current the current row, and does not open it', async () => {
    open();
    const row = await fruit();
    fireEvent.click(row);
    expect(row.className).toContain('cur');
    expect(editRowOpen('Corner Fruit Shop')).toBe(false);
  });

  it('opens the current row for editing when it is clicked again', async () => {
    open();
    const row = await fruit();
    fireEvent.click(row);
    fireEvent.click(row);
    expect(await screen.findByRole('textbox', { name: /^Amount out, Corner Fruit Shop/ })).toBeTruthy();
    expect(openRows()).toBe(1);
  });

  it('opens a row that is not current exactly once on a double click', async () => {
    open();
    const row = await fruit();
    act(() => { fireEvent.click(row); fireEvent.click(row); fireEvent.doubleClick(row); });
    expect(await screen.findByRole('textbox', { name: /^Amount out, Corner Fruit Shop/ })).toBeTruthy();
    expect(openRows()).toBe(1);
    expect(screen.getAllByRole('button', { name: 'Save' })).toHaveLength(1);
  });

  it('does nothing on a double click event alone: the two clicks before it are what open the row', async () => {
    open();
    const row = await fruit();
    fireEvent.doubleClick(row);
    expect(editRowOpen('Corner Fruit Shop')).toBe(false);
  });

  it('does not open the current row when its select box is clicked, and still selects it', async () => {
    open();
    const row = await fruit();
    fireEvent.click(row);
    fireEvent.click(within(row).getByRole('checkbox'));
    expect(editRowOpen('Corner Fruit Shop')).toBe(false);
    expect(row.className).toContain('cur');
    expect((await screen.findByRole('toolbar', { name: /selected/i })).textContent).toContain('1 selected');
  });

  it('makes a row current from its select box without opening it, and a shift-click still selects a range', async () => {
    open();
    const row = await fruit();
    fireEvent.click(within(row).getByRole('checkbox'));
    expect(row.className).toContain('cur');
    expect(editRowOpen('Corner Fruit Shop')).toBe(false);
    const grocer = await rowOf(/^Select Harvest Lane Grocer, −\$167\.30/);
    fireEvent.click(within(grocer).getByRole('checkbox'), { shiftKey: true });
    expect(grocer.className).toContain('cur');
    expect(openRows()).toBe(0);
    const selected = (await screen.findByRole('toolbar', { name: /selected/i })).textContent ?? '';
    expect(selected).not.toContain('1 selected');
  });

  it('does not open the current row when its tick is clicked', async () => {
    open();
    const row = await fruit();
    fireEvent.click(row);
    fireEvent.click(within(row).getByRole('button', { name: /\. Corner Fruit Shop$/ }));
    expect(editRowOpen('Corner Fruit Shop')).toBe(false);
    expect(openRows()).toBe(0);
    expect(currentRows()).toEqual([row]);
  });

  it('does not open the current row, or change which row is current, when its category chooser is clicked', async () => {
    open();
    const grocer = await rowOf(/^Select Harvest Lane Grocer, −\$167\.30/);
    fireEvent.click(grocer);
    fireEvent.click(within(grocer).getByRole('combobox', { name: 'Category for Harvest Lane Grocer' }));
    expect(openRows()).toBe(0);
    expect(currentRows()).toEqual([grocer]);
    // On a row that is not current the chooser leaves the current row where it was, as before.
    const row = await fruit();
    fireEvent.click(row);
    fireEvent.click(within(grocer).getByRole('combobox', { name: 'Category for Harvest Lane Grocer' }));
    expect(currentRows()).toEqual([row]);
    expect(openRows()).toBe(0);
  });

  it('treats a split line as its parent: one click makes the parent current, a second opens the split', async () => {
    open();
    const parent = await rowOf(/^Select Harvest Lane Grocer, −\$257\.40/);
    const line = parent.nextElementSibling as HTMLElement;
    expect(line.className).toBe('split');
    fireEvent.click(line);
    expect(parent.className).toContain('cur');
    expect(openRows()).toBe(0);
    fireEvent.click(line);
    expect(await screen.findByRole('combobox', { name: /^Category, Harvest Lane Grocer/ })).toBeTruthy();
  });

  it('opens a reconciled row when the current row is clicked again, with no prompt (owner, 8 December 2026)', async () => {
    open();
    const row = await rowOf(/^Select Starting balance/);
    fireEvent.click(row);
    expect(openRows()).toBe(0);
    fireEvent.click(row);
    await waitFor(() => expect(openRows()).toBe(1));
    expect(screen.queryByRole('button', { name: 'Unlock and edit' })).toBeNull();
  });

  it('keeps an open edit row open when another row is clicked once, and switches to that row on a second click', async () => {
    open();
    const row = await fruit();
    fireEvent.click(row);
    fireEvent.click(row);
    await screen.findByRole('textbox', { name: /^Amount out, Corner Fruit Shop/ });
    const grocer = await rowOf(/^Select Harvest Lane Grocer, −\$167\.30/);
    fireEvent.click(grocer);
    expect(editRowOpen('Corner Fruit Shop')).toBe(true);
    fireEvent.click(grocer);
    expect(await screen.findByRole('textbox', { name: /^Amount out, Harvest Lane Grocer/ })).toBeTruthy();
    expect(editRowOpen('Corner Fruit Shop')).toBe(false);
  });

  it('does not count clicks inside an open edit row', async () => {
    open();
    const row = await fruit();
    fireEvent.click(row);
    fireEvent.click(row);
    const out = await screen.findByRole('textbox', { name: /^Amount out, Corner Fruit Shop/ });
    fireEvent.click(out);
    fireEvent.click(out.closest('tr') as HTMLElement);
    expect(openRows()).toBe(1);
    expect(editRowOpen('Corner Fruit Shop')).toBe(true);
  });
});

describe('the Edit control on each row', () => {
  it('is a button in the tab order with the payee and amount in its name, and pressing it opens the row', async () => {
    open();
    const edit = await screen.findByRole('button', { name: 'Edit Corner Fruit Shop, −$34.60' });
    expect(edit.tabIndex).toBe(0);
    expect(edit.getAttribute('aria-hidden')).toBeNull();
    expect(edit.className).toBe('rowedit');
    fireEvent.click(edit);
    expect(await screen.findByRole('textbox', { name: /^Amount out, Corner Fruit Shop/ })).toBeTruthy();
  });

  it('shows no visible Edit text in any row: the only Edit is the control, hidden until it has keyboard focus', async () => {
    open();
    await fruit();
    const editWords = [...document.querySelectorAll('tbody *')].filter((el) => el.children.length === 0 && /\bEdit\b/.test(el.textContent ?? ''));
    for (const el of editWords) expect(el.classList.contains('rowedit'), el.outerHTML).toBe(true);

    // jsdom does not lay out, so the rule is read from disk. Node's types are not in the client's build, hence the casts.
    const nodeFs = 'node:fs';
    const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
    const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
    const css = fs.readFileSync(`${cwd}/src/styles/app.css`, 'utf8');
    const rule = (selector: string) => {
      const at = css.indexOf(`${selector} {`);
      expect(at, selector).toBeGreaterThanOrEqual(0);
      return css.slice(at, css.indexOf('}', at));
    };
    const hidden = rule('.reg .rowedit');
    expect(hidden).toContain('position: absolute');
    expect(hidden).toContain('width: 1px');
    expect(hidden).toContain('clip-path: inset(50%)');
    const shown = rule('.reg .rowedit:focus-visible');
    expect(shown).toContain('clip-path: none');
    expect(shown).toContain('width: auto');
  });
});

describe('the keys legend', () => {
  it('keeps E for edit and names the row menu', async () => {
    open();
    expect(await screen.findByText(/edit$/, { selector: '.keys span' })).toBeTruthy();
    expect(screen.getByText(/edit$/, { selector: '.keys span' }).textContent).toContain('E');
    expect(screen.getByText('Right-click menu', { selector: '.keys span' })).toBeTruthy();
  });
});
