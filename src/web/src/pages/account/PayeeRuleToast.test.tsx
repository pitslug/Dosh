import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';

// Changing the payee of a waiting bank row from its provisional payee makes a payee rule (SPEC 4.12, "Made automatically"); the
// register words its toast only from the answer's `ruleMade`. The whole app against the invented server, fresh for each test.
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

const RAW = 'INVENTED MART 5434 NOWHERE';
const fed = (date: string, amountCents: number) => ({ budgetId: FIXTURE_BUDGET_ID, accountId: 'everyday', date, amountCents, payeeName: RAW });
const serve = (rows: ReturnType<typeof fed>[]) => { server.api = createFixtureApi({ signedIn: true, fedRows: rows }); };
beforeEach(() => { sessionStorage.clear(); });
afterEach(() => { cleanup(); localStorage.clear(); });

const type = (el: HTMLElement, value: string) => fireEvent.change(el, { target: { value } });
const listOf = (input: HTMLElement) => {
  if (input.getAttribute('aria-expanded') !== 'true') fireEvent.focus(input);
  const list = document.getElementById(input.getAttribute('aria-controls') ?? '');
  return [...(list?.querySelectorAll('[role="option"]') ?? [])].map((o) => o.getAttribute('data-label') ?? '');
};
const rowOf = async (name: RegExp) => (await screen.findByRole('checkbox', { name })).closest('tr') as HTMLElement;
const clickTwice = async (name: RegExp) => { const row = await rowOf(name); fireEvent.click(row); fireEvent.click(row); };
const toastText = () => document.getElementById('toast')?.textContent;

/** Opens the waiting row of −$12.34 and saves it with another payee and a category. */
async function renameWaitingRow(payeeName: string) {
  open();
  await clickTwice(/^Select INVENTED MART 5434 NOWHERE, −\$12\.34/);
  const payee = await screen.findByRole('combobox', { name: /^Payee, / });
  type(payee, payeeName);
  const category = await screen.findByRole('combobox', { name: /^Category, / });
  await waitFor(() => expect(listOf(category)).toContain('Living: Groceries'));
  type(category, 'Living: Groceries');
  fireEvent.click(screen.getByRole('button', { name: 'Save' }));
}

describe('The register’s toast after making a waiting bank row a payment', () => {
  it('says the payee will come in as that payment from now on, from the answer', async () => {
    serve([fed('2026-12-08', -1234)]);
    open();
    await clickTwice(/^Select INVENTED MART 5434 NOWHERE, −\$12\.34/);
    const payee = await screen.findByRole('combobox', { name: /^Payee, / });
    await waitFor(() => expect(listOf(payee)).toContain('Payment: Credit card'));
    type(payee, 'Payment: Credit card');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));

    await waitFor(() => expect(toastText()).toBe('Saved and approved. INVENTED MART 5434 NOWHERE will come in as Payment: Credit card from now on.'));
  });
});

describe('The register’s toast after a change of payee on a waiting bank row', () => {
  it('says the rule made and how many more waiting rows moved, from the answer', async () => {
    serve([fed('2026-12-07', -2000), fed('2026-12-08', -1234), fed('2026-12-06', -500)]);

    await renameWaitingRow('Harvest Lane Grocer');

    await waitFor(() => expect(toastText()).toBe(
      'Saved and approved. Rows named INVENTED MART 5434 NOWHERE will use Harvest Lane Grocer. 2 more waiting rows moved.'));
  });

  it('leaves out the moved rows when no other row waited', async () => {
    serve([fed('2026-12-08', -1234)]);

    await renameWaitingRow('Harvest Lane Grocer');

    await waitFor(() => expect(toastText()).toBe('Saved and approved. Rows named INVENTED MART 5434 NOWHERE will use Harvest Lane Grocer.'));
  });
});
