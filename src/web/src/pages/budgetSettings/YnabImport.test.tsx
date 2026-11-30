import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';

// Import from YNAB on Budget settings (SPEC 4.11, "Web client"). The whole app runs against the invented server, whose
// import calls are answered with invented data chosen by an obviously fake token. Nothing here reaches any real service.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID, FIXTURE_SECOND_BUDGET_ID } = await import('../../api/fixtures');
const { FIXTURE_YNAB_TOKENS: T, FIXTURE_YNAB_PLAN_NAME } = await import('../../api/fixtures/ynabImport');
const { reportBudgetGone } = await import('../../api/budgetGone');
const { App } = await import('../../App');
const { ApiError } = await import('../../api/api');

function Where() {
  const { pathname, search, hash } = useLocation();
  return <output data-testid="where">{pathname + search + hash}</output>;
}

function open(url = `/b/${FIXTURE_BUDGET_ID}/settings`) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[url]}><App /><Where /></MemoryRouter>
    </QueryClientProvider>,
  );
  return qc;
}
const fixtures = (viewer: 'admin' | 'member' = 'admin') => createFixtureApi({ signedIn: true, viewer, onBudgetNotFound: reportBudgetGone });
const home = () => server.api.forBudget(FIXTURE_BUDGET_ID);
const page = () => screen.findByRole('heading', { name: 'Budget settings', level: 1 });
const dialog = () => within(screen.getByRole('dialog', { name: 'Import from YNAB' }));
const tokenField = () => screen.queryByLabelText('YNAB personal access token') as HTMLInputElement | null;
const alertText = async () => (await dialog().findByRole('alert')).textContent;

async function openDialog() {
  await page();
  fireEvent.click(within(screen.getByRole('region', { name: 'Import from YNAB' })).getByRole('button', { name: 'Import from YNAB' }));
  return dialog();
}
function typeToken(value: string) {
  fireEvent.change(tokenField() as HTMLInputElement, { target: { value } });
}
/** Step 1 to the preview on screen. */
async function toPreview(token: string) {
  await openDialog();
  typeToken(token);
  fireEvent.click(dialog().getByRole('button', { name: 'Find my budgets' }));
  fireEvent.click(await dialog().findByRole('radio', { name: new RegExp(FIXTURE_YNAB_PLAN_NAME) }));
  fireEvent.click(dialog().getByRole('button', { name: 'Preview' }));
  await dialog().findByRole('heading', { name: 'What the import will do' });
}
const applyButton = () => dialog().getByRole('button', { name: 'Apply import' });

beforeEach(() => { sessionStorage.clear(); server.api = fixtures(); });
afterEach(() => { cleanup(); localStorage.clear(); });

describe('Import from YNAB', () => {
  it('walks the three steps: token and budget, the preview, then the result, all for the budget on screen', async () => {
    const other = vi.spyOn(server.api.forBudget(FIXTURE_SECOND_BUDGET_ID), 'ynabPlans');
    open();
    await openDialog();
    expect(dialog().getByText('Token and budget').closest('li')?.getAttribute('aria-current')).toBe('step');
    const field = tokenField() as HTMLInputElement;
    expect([field.type, field.getAttribute('autocomplete'), field.getAttribute('spellcheck')]).toEqual(['password', 'off', 'false']);
    typeToken(T.first);
    fireEvent.click(dialog().getByRole('button', { name: 'Find my budgets' }));
    fireEvent.click(await dialog().findByRole('radio', { name: new RegExp(FIXTURE_YNAB_PLAN_NAME) }));
    fireEvent.click(dialog().getByRole('button', { name: 'Preview' }));

    await dialog().findByRole('heading', { name: 'What the import will do' });
    expect(dialog().getByText('Preview').closest('li')?.getAttribute('aria-current')).toBe('step');
    expect(dialog().getByRole('table', { name: 'Counts by kind' })).toBeTruthy();
    expect(dialog().getByRole('heading', { name: 'Balances' })).toBeTruthy();
    expect(dialog().getByRole('heading', { name: 'Available this month' })).toBeTruthy();
    expect(dialog().getByText('Brought across without a category')).toBeTruthy();
    expect(dialog().getByText('Possible bills and pays')).toBeTruthy();

    fireEvent.click(applyButton());
    expect(await dialog().findByText(`Imported from ${FIXTURE_YNAB_PLAN_NAME} in YNAB.`)).toBeTruthy();
    expect(dialog().getByRole('heading', { name: 'What was done' })).toBeTruthy();
    expect(dialog().getByText('Done').closest('li')?.getAttribute('aria-current')).toBe('step');
    expect(other).not.toHaveBeenCalled();
  });

  it('collapses a long group of listed items and shows how many it holds', async () => {
    open();
    await toPreview(T.first);
    const group = dialog().getByText('Brought across without a category').closest("details") as HTMLDetailsElement;
    expect(group.open).toBe(false);
    expect(within(group).getByText(/^\d+$/).textContent).toBe(String(group.querySelectorAll('li').length));
  });

  it('applies with the planHash of the preview on screen', async () => {
    const preview = vi.spyOn(home(), 'ynabPreview');
    const apply = vi.spyOn(home(), 'ynabApply');
    open();
    await toPreview(T.first);
    const shown = await (preview.mock.results[0]?.value as Promise<{ planHash: string }>);
    fireEvent.click(applyButton());
    await waitFor(() => expect(apply).toHaveBeenCalledTimes(1));
    expect(apply.mock.calls[0]?.[0]).toEqual({ token: T.first, planId: expect.any(String), planHash: shown.planHash });
  });

  it('applies nothing on plan-changed: shows the server’s words and the new report, and needs a fresh Apply with the new hash', async () => {
    const apply = vi.spyOn(home(), 'ynabApply');
    open();
    await toPreview(T.changed);
    const before = dialog().getByRole('table', { name: 'Counts by kind' }).textContent;
    fireEvent.click(applyButton());
    expect(await alertText()).toBe('YNAB or this budget changed since the preview. Nothing was imported; read the new preview and apply again.');
    await waitFor(() => expect(dialog().getByRole('table', { name: 'Counts by kind' }).textContent).not.toBe(before));
    expect(dialog().queryByText(/^Imported from/)).toBeNull();
    expect(apply).toHaveBeenCalledTimes(1);
    const fresh = (await (apply.mock.results[0]?.value as Promise<unknown>).catch((e: { problem: { report: { planHash: string } } }) => e.problem.report.planHash)) as string;

    fireEvent.click(applyButton());
    expect(await dialog().findByText(`Imported from ${FIXTURE_YNAB_PLAN_NAME} in YNAB.`)).toBeTruthy();
    expect(apply).toHaveBeenCalledTimes(2);
    expect(apply.mock.calls[1]?.[0]).toMatchObject({ planHash: fresh });
  });

  it('shows a stop as a plain message with the server’s reason and nothing to apply', async () => {
    open();
    await openDialog();
    typeToken(T.stop);
    fireEvent.click(dialog().getByRole('button', { name: 'Find my budgets' }));
    fireEvent.click(await dialog().findByRole('radio', { name: new RegExp(FIXTURE_YNAB_PLAN_NAME) }));
    fireEvent.click(dialog().getByRole('button', { name: 'Preview' }));
    expect(await dialog().findByText('This budget in YNAB cannot be imported.')).toBeTruthy();
    expect(dialog().getByText(/its transactions add up to/)).toBeTruthy();
    expect(dialog().queryByRole('button', { name: 'Apply import' })).toBeNull();
    expect(tokenField()).toBeNull();
  });

  const refusals: [string, number, string, string | null][] = [
    ['a bad token', 400, 'That is not a YNAB personal access token. Paste the token exactly as YNAB shows it.', null],
    ['a refused token', 400, 'YNAB did not accept that token.', null],
    ['not an admin', 403, 'Only an admin can import.', null],
    ['a refused target', 409, 'This budget already has accounts, categories or transactions and was not imported from this source. Import into a new, empty budget.', null],
    ['another import running', 409, 'Another import is running. Try again when it has finished.', null],
    ['a clash', 409, 'This change clashed with another change saved at the same time. Nothing was saved; try again.', null],
    ['YNAB unreachable', 502, 'YNAB could not be reached.', null],
    ['the hourly limit', 503, "YNAB's hourly limit has been reached. Try again later.", null],
    ['a failure', 500, 'The import could not be completed.', null],
  ];
  it.each(refusals)('shows %s in the server’s words', async (_what, status, detail, code) => {
    vi.spyOn(home(), 'ynabPlans').mockRejectedValue(new ApiError(status, detail, null, code));
    open();
    await openDialog();
    typeToken(T.first);
    fireEvent.click(dialog().getByRole('button', { name: 'Find my budgets' }));
    expect(await alertText()).toBe(detail);
  });

  it('shows the server’s words when Apply is refused', async () => {
    vi.spyOn(home(), 'ynabApply').mockRejectedValue(new ApiError(409, 'This budget was imported from a different budget in YNAB. Import that one into a new, empty budget instead.'));
    open();
    await toPreview(T.first);
    fireEvent.click(applyButton());
    expect(await alertText()).toBe('This budget was imported from a different budget in YNAB. Import that one into a new, empty budget instead.');
  });

  it('empties the token when the dialog closes, after Apply, and on an error that is not a retry, and keeps it for a retry', async () => {
    open();
    await openDialog();
    typeToken(T.first);
    fireEvent.click(dialog().getByRole('button', { name: 'Cancel' }));
    expect(screen.queryByRole('dialog')).toBeNull();
    await openDialog();
    expect(tokenField()?.value).toBe('');
    cleanup();

    // A retry (YNAB unreachable) keeps it; a refusal that is not a retry empties it.
    const plans = vi.spyOn(home(), 'ynabPlans')
      .mockRejectedValueOnce(new ApiError(502, 'YNAB could not be reached.'))
      .mockRejectedValueOnce(new ApiError(400, 'YNAB did not accept that token.'));
    open();
    await openDialog();
    typeToken(T.first);
    fireEvent.click(dialog().getByRole('button', { name: 'Find my budgets' }));
    expect(await alertText()).toBe('YNAB could not be reached.');
    expect(tokenField()?.value).toBe(T.first);
    const find = dialog().getByRole('button', { name: 'Find my budgets' });
    find.focus();
    fireEvent.click(find);
    await waitFor(() => expect(plans).toHaveBeenCalledTimes(2));
    await waitFor(() => expect(tokenField()?.value).toBe(''));
    // The button pressed is now disabled, so the focus goes to the emptied field.
    expect(document.activeElement).toBe(tokenField());
    cleanup();

    // After Apply the field is gone with the step, and was emptied first.
    open();
    await toPreview(T.first);
    const field = tokenField() as HTMLInputElement;
    fireEvent.click(applyButton());
    await dialog().findByText(`Imported from ${FIXTURE_YNAB_PLAN_NAME} in YNAB.`);
    expect(field.value).toBe('');
    expect(tokenField()).toBeNull();
  });

  it('never keeps the token in the query cache, the mutation cache, storage, the address or the page', async () => {
    const token = 'fake-token-findable-q7x2';
    const qc = open();
    const everywhere = () => [
      JSON.stringify(qc.getQueryCache().getAll().map((q) => [q.queryKey, q.state.data, q.state.error?.message])),
      JSON.stringify(qc.getMutationCache().getAll().map((m) => [m.options.mutationKey, m.state.variables, m.state.data, m.state.context])),
      JSON.stringify({ ...localStorage }), JSON.stringify({ ...sessionStorage }),
      window.location.href, screen.getByTestId('where').textContent ?? '',
    ];
    await toPreview(token);
    // In the page, the token is only the field's value: no attribute or text carries it.
    expect(document.body.innerHTML).not.toContain(token);
    for (const place of everywhere()) expect(place).not.toContain(token);
    fireEvent.click(applyButton());
    await dialog().findByText(`Imported from ${FIXTURE_YNAB_PLAN_NAME} in YNAB.`);
    for (const place of [...everywhere(), document.body.innerHTML]) expect(place).not.toContain(token);
  });

  it('shows a member no import section', async () => {
    server.api = fixtures('member');
    open();
    await page();
    expect(screen.queryByRole('region', { name: 'Import from YNAB' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Import from YNAB' })).toBeNull();
  });

  it('sends one Apply for a double click', async () => {
    const apply = vi.spyOn(home(), 'ynabApply');
    open();
    await toPreview(T.first);
    // Both clicks land before React re-renders, so the button is still enabled for the second: only the guard stops it.
    const button = applyButton() as HTMLButtonElement;
    act(() => { button.click(); button.click(); });
    await dialog().findByText(`Imported from ${FIXTURE_YNAB_PLAN_NAME} in YNAB.`);
    expect(apply).toHaveBeenCalledTimes(1);
  });

  it('refreshes everything cached for the budget after Apply', async () => {
    const qc = open();
    await toPreview(T.first);
    const refresh = vi.spyOn(qc, 'invalidateQueries');
    fireEvent.click(applyButton());
    await dialog().findByText(`Imported from ${FIXTURE_YNAB_PLAN_NAME} in YNAB.`);
    expect(refresh).toHaveBeenCalledWith({ queryKey: ['b', FIXTURE_BUDGET_ID] });
  });

  it('offers the replace-allocations tick box only on a re-run', async () => {
    open();
    await toPreview(T.first);
    expect(dialog().queryByRole('checkbox', { name: /Also replace allocations with YNAB's/ })).toBeNull();
    cleanup();
    open();
    await toPreview(T.rerun);
    expect(dialog().getByText(new RegExp(`brought in from ${FIXTURE_YNAB_PLAN_NAME} before`))).toBeTruthy();
    expect(dialog().getByRole('checkbox', { name: /Also replace allocations with YNAB's/ })).toBeTruthy();
  });

  it('sends replaceAllocations only when ticked, previews again with it, and applies with that preview’s hash', async () => {
    const preview = vi.spyOn(home(), 'ynabPreview');
    const apply = vi.spyOn(home(), 'ynabApply');
    open();
    await toPreview(T.rerun);
    expect(preview.mock.calls[0]?.[0]).not.toHaveProperty('replaceAllocations');
    fireEvent.click(dialog().getByRole('checkbox', { name: /Also replace allocations with YNAB's/ }));
    await waitFor(() => expect(preview).toHaveBeenCalledTimes(2));
    expect(preview.mock.calls[1]?.[0]).toMatchObject({ replaceAllocations: true });
    const ticked = await (preview.mock.results[1]?.value as Promise<{ planHash: string }>);
    await waitFor(() => expect((dialog().getByRole('checkbox', { name: /Also replace allocations/ }) as HTMLInputElement).checked).toBe(true));
    await waitFor(() => expect((applyButton() as HTMLButtonElement).disabled).toBe(false));
    fireEvent.click(applyButton());
    await waitFor(() => expect(apply).toHaveBeenCalledTimes(1));
    expect(apply.mock.calls[0]?.[0]).toMatchObject({ replaceAllocations: true, planHash: ticked.planHash });
  });

  it('sends no replaceAllocations with an Apply when the box is not ticked', async () => {
    const apply = vi.spyOn(home(), 'ynabApply');
    open();
    await toPreview(T.rerun);
    fireEvent.click(applyButton());
    await waitFor(() => expect(apply).toHaveBeenCalledTimes(1));
    expect(apply.mock.calls[0]?.[0]).not.toHaveProperty('replaceAllocations');
  });
});
