import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, useLocation, useNavigate } from 'react-router-dom';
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
const { FIXTURE_YNAB_TOKENS: T, FIXTURE_YNAB_PLAN_NAME, FIXTURE_YNAB_PLAN_ID } = await import('../../api/fixtures/ynabImport');
const { reportBudgetGone } = await import('../../api/budgetGone');
const { App } = await import('../../App');
const { ApiError } = await import('../../api/api');

function Where() {
  const { pathname, search, hash } = useLocation();
  return <output data-testid="where">{pathname + search + hash}</output>;
}
/** Moves the page to the other budget's settings, as following a link would. */
function Elsewhere() {
  const go = useNavigate();
  return <button type="button" onClick={() => go(`/b/${FIXTURE_SECOND_BUDGET_ID}/settings`)}>go to the other budget</button>;
}

function open(url = `/b/${FIXTURE_BUDGET_ID}/settings`) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[url]}><App /><Where /><Elsewhere /></MemoryRouter>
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
    expect(dialog().getByText('Possible needs by a date and pays')).toBeTruthy();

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
    expect(dialog().getByText(/the export holds none of its transactions/)).toBeTruthy();
    expect(dialog().queryByRole('button', { name: 'Apply import' })).toBeNull();
    expect(tokenField()).toBeNull();
  });

  it('shows accounts that do not add up in YNAB as a warning above Apply, which stays enabled, and again once applied', async () => {
    open();
    await toPreview(T.unbalanced);
    const warning = dialog().getByRole('group', { name: 'Accounts that do not add up in YNAB' });
    expect(warning.className).toBe('warnbox');
    const lines = within(warning).getAllByRole('listitem').map((li) => li.textContent);
    expect(lines).toEqual([
      "Bayview Home Loan's transactions add up to -$412,380.55, but YNAB shows -$413,291.20: $910.65 apart. It will be brought across as its transactions stand, so its balance here will be -$412,380.55. Reconcile it after the import to correct the difference. YNAB adds a loan's interest to its balance without listing it as a transaction, so on a loan the gap is usually that interest.",
      "Old Ute Loan's transactions add up to $0.00, but YNAB shows -$84.10: $84.10 apart. It will be brought across as its transactions stand, at $0.00, and closed; nothing needs correcting. YNAB adds a loan's interest to its balance without listing it as a transaction, so on a loan the gap is usually that interest.",
    ]);
    // Above the Apply button, and the Apply button is not held back by it.
    expect(warning.compareDocumentPosition(applyButton()) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(applyButton()).toHaveProperty('disabled', false);

    fireEvent.click(applyButton());
    expect(await dialog().findByText(`Imported from ${FIXTURE_YNAB_PLAN_NAME} in YNAB.`)).toBeTruthy();
    // The result speaks of what was done.
    expect(within(dialog().getByRole('group', { name: 'Accounts that do not add up in YNAB' })).getAllByRole('listitem').map((li) => li.textContent)).toEqual([
      "Bayview Home Loan's transactions add up to -$412,380.55, but YNAB shows -$413,291.20: $910.65 apart. It was brought across as its transactions stand, so its balance here is -$412,380.55. Reconcile it to correct the difference. YNAB adds a loan's interest to its balance without listing it as a transaction, so on a loan the gap is usually that interest.",
      "Old Ute Loan's transactions add up to $0.00, but YNAB shows -$84.10: $84.10 apart. It was brought across as its transactions stand, at $0.00, and closed; nothing needs correcting. YNAB adds a loan's interest to its balance without listing it as a transaction, so on a loan the gap is usually that interest.",
    ]);
  });

  it('shows no such warning when every account adds up', async () => {
    open();
    await toPreview(T.first);
    expect(dialog().queryByRole('group', { name: 'Accounts that do not add up in YNAB' })).toBeNull();
  });

  // [what, status, detail, code, whether the token stays for a retry]
  const refusals: [string, number, string, string | null, boolean][] = [
    ['a bad token', 400, 'That is not a YNAB personal access token. Paste the token exactly as YNAB shows it.', null, false],
    ['a refused token', 400, 'YNAB did not accept that token.', null, false],
    ['not an admin', 403, 'Only an administrator can import.', null, false],
    ['a refused target', 409, 'This budget already has accounts, categories or transactions and was not imported from this source. Import into a new, empty budget.', null, false],
    ['another import running', 409, 'Another import is running. Try again when it has finished.', 'import-busy', true],
    ['a clash', 409, 'This change clashed with another change saved at the same time. Nothing was saved; try again.', 'try-again', true],
    ['an uncoded 409', 409, 'Something else was refused.', null, false],
    ['an unknown 409 code', 409, 'Something new was refused.', 'something-new', false],
    ['YNAB unreachable', 502, 'YNAB could not be reached.', null, true],
    ['an unreadable answer', 502, "YNAB's answer could not be read.", 'source-unreadable', false],
    ['an answer too large', 502, "YNAB's answer is too large to import.", 'source-too-large', false],
    ['the hourly limit', 503, "YNAB's hourly limit has been reached. Try again later.", null, true],
    ['a failure', 500, 'The import could not be completed.', null, false],
  ];
  it.each(refusals)('shows %s in the server’s words, and keeps the token only for a retry', async (_what, status, detail, code, kept) => {
    vi.spyOn(home(), 'ynabPlans').mockRejectedValue(new ApiError(status, detail, null, code));
    open();
    await openDialog();
    typeToken(T.first);
    fireEvent.click(dialog().getByRole('button', { name: 'Find my budgets' }));
    expect(await alertText()).toBe(detail);
    expect(tokenField()?.value).toBe(kept ? T.first : '');
  });

  it('keeps the token when no answer comes at all', async () => {
    vi.spyOn(home(), 'ynabPlans').mockRejectedValue(new TypeError('Failed to fetch'));
    open();
    await openDialog();
    typeToken(T.first);
    fireEvent.click(dialog().getByRole('button', { name: 'Find my budgets' }));
    expect(await alertText()).toBe('Could not reach the server. Try again.');
    expect(tokenField()?.value).toBe(T.first);
  });

  it('keeps the token on plan-changed, so the new report can be applied', async () => {
    open();
    await toPreview(T.changed);
    fireEvent.click(applyButton());
    await alertText();
    expect(tokenField()?.value).toBe(T.changed);
  });

  it('empties the token on Escape and on a click on the veil', async () => {
    open();
    await openDialog();
    typeToken(T.first);
    const first = tokenField() as HTMLInputElement;
    fireEvent.keyDown(screen.getByRole('dialog'), { key: 'Escape' });
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(first.value).toBe('');
    await openDialog();
    typeToken(T.first);
    const second = tokenField() as HTMLInputElement;
    const veil = screen.getByRole('dialog').parentElement as HTMLElement;
    fireEvent.mouseDown(veil);
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(second.value).toBe('');
  });

  it('empties the token field when the dialog is taken off the page for any reason', async () => {
    open();
    await openDialog();
    typeToken(T.first);
    const field = tokenField() as HTMLInputElement;
    cleanup();
    expect(field.value).toBe('');
  });

  it('closes the dialog and empties the token when the page moves to another budget', async () => {
    const other = vi.spyOn(server.api.forBudget(FIXTURE_SECOND_BUDGET_ID), 'ynabPlans');
    open();
    await openDialog();
    typeToken(T.first);
    const field = tokenField() as HTMLInputElement;
    fireEvent.click(screen.getByRole('button', { name: 'go to the other budget' }));
    await screen.findByText(/^Settings for Trying things out,/);
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(field.value).toBe('');
    expect(other).not.toHaveBeenCalled();
  });

  it('sends a fresh preview after Back, and Apply sends that preview’s hash, never the earlier one', async () => {
    const real = home().ynabPreview.bind(home());
    let n = 0;
    const preview = vi.spyOn(home(), 'ynabPreview').mockImplementation(async (body) => ({ ...(await real(body)), planHash: `hash-${++n}` }));
    const apply = vi.spyOn(home(), 'ynabApply').mockImplementation(async (body) => ({ ...(await real(body)), applied: true }));
    open();
    await toPreview(T.first);
    fireEvent.click(dialog().getByRole('button', { name: 'Back' }));
    fireEvent.click(await dialog().findByRole('button', { name: 'Preview' }));
    await waitFor(() => expect(preview).toHaveBeenCalledTimes(2));
    await dialog().findByRole('heading', { name: 'What the import will do' });
    fireEvent.click(applyButton());
    await waitFor(() => expect(apply).toHaveBeenCalledTimes(1));
    expect(apply.mock.calls[0]?.[0]).toMatchObject({ planHash: 'hash-2' });
  });

  it('applies the plan that was previewed, named as it was, even if the choice is touched while the preview is on its way', async () => {
    const real = home().ynabPreview.bind(home());
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    const preview = vi.spyOn(home(), 'ynabPreview').mockImplementation(async (body) => { await held; return real(body); });
    const apply = vi.spyOn(home(), 'ynabApply');
    open();
    await openDialog();
    typeToken(T.first);
    fireEvent.click(dialog().getByRole('button', { name: 'Find my budgets' }));
    const ours = await dialog().findByRole('radio', { name: new RegExp(FIXTURE_YNAB_PLAN_NAME) }) as HTMLInputElement;
    fireEvent.click(ours);
    fireEvent.click(dialog().getByRole('button', { name: 'Preview' }));
    const other = dialog().getByRole('radio', { name: /Old flat share/ }) as HTMLInputElement;
    expect(other.disabled).toBe(true);
    fireEvent.click(other);
    release();
    await dialog().findByRole('heading', { name: 'What the import will do' });
    expect(dialog().getByText(`From ${FIXTURE_YNAB_PLAN_NAME} in YNAB. Nothing has been imported yet.`)).toBeTruthy();
    const shown = await (preview.mock.results[0]?.value as Promise<{ planHash: string }>);
    fireEvent.click(applyButton());
    await waitFor(() => expect(apply).toHaveBeenCalledTimes(1));
    expect(apply.mock.calls[0]?.[0]).toMatchObject({ planId: ours.value, planHash: shown.planHash });
    expect(await dialog().findByText(`Imported from ${FIXTURE_YNAB_PLAN_NAME} in YNAB.`)).toBeTruthy();
  });

  it('moves the focus to the dialog’s heading on each new step, and on plan-changed, never leaving it on Apply', async () => {
    open();
    await openDialog();
    typeToken(T.changed);
    fireEvent.click(dialog().getByRole('button', { name: 'Find my budgets' }));
    fireEvent.click(await dialog().findByRole('radio', { name: new RegExp(FIXTURE_YNAB_PLAN_NAME) }));
    const previewButton = dialog().getByRole('button', { name: 'Preview' });
    previewButton.focus();
    fireEvent.click(previewButton);
    await dialog().findByRole('heading', { name: 'What the import will do' });
    const heading = dialog().getByRole('heading', { name: 'Import from YNAB', level: 2 });
    await waitFor(() => expect(document.activeElement).toBe(heading));
    const apply = applyButton();
    apply.focus();
    fireEvent.click(apply);
    await alertText();
    await waitFor(() => expect(document.activeElement).toBe(heading));
  });

  it('leaves the focus where it is when the next Apply clears the plan-changed notice', async () => {
    open();
    await toPreview(T.changed);
    fireEvent.click(applyButton());
    await alertText();
    const heading = dialog().getByRole('heading', { name: 'Import from YNAB', level: 2 });
    await waitFor(() => expect(document.activeElement).toBe(heading));
    const real = home().ynabApply.bind(home());
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    vi.spyOn(home(), 'ynabApply').mockImplementation(async (body) => { await held; return real(body); });
    const apply = applyButton();
    apply.focus();
    fireEvent.click(apply);
    // The notice is gone as the Apply starts; that alone moves nothing.
    await waitFor(() => expect(dialog().queryByText(/changed since the preview/)).toBeNull());
    expect(document.activeElement).toBe(apply);
    release();
    await dialog().findByText(`Imported from ${FIXTURE_YNAB_PLAN_NAME} in YNAB.`);
  });

  it('gives up on an Apply that gets no answer within 5 minutes: says it may have been applied, offers only Preview again, and can then be closed', async () => {
    open();
    await toPreview(T.first);
    const seen: (AbortSignal | undefined)[] = [];
    vi.spyOn(home(), 'ynabApply').mockImplementation((_body, signal) => {
      seen.push(signal);
      return new Promise((_resolve, reject) => signal?.addEventListener('abort', () => reject(new DOMException('The operation was aborted.', 'AbortError'))));
    });
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      fireEvent.click(applyButton());
      expect((dialog().getByRole('button', { name: 'Cancel' }) as HTMLButtonElement).disabled).toBe(true);
      await act(async () => { await vi.advanceTimersByTimeAsync(5 * 60 * 1000 - 1000); });
      expect(screen.getByRole('dialog')).toBeTruthy();
      expect(dialog().queryByText(/may or may not have been applied/)).toBeNull();
      await act(async () => { await vi.advanceTimersByTimeAsync(1000); });
      expect(dialog().getByText('No answer came back, so the import may or may not have been applied. Preview again to see where things stand.')).toBeTruthy();
      expect(seen[0]?.aborted).toBe(true);
      expect(dialog().queryByRole('button', { name: 'Apply import' })).toBeNull();
      expect(dialog().getByRole('button', { name: 'Preview again' })).toBeTruthy();
      const cancel = dialog().getByRole('button', { name: 'Cancel' }) as HTMLButtonElement;
      expect(cancel.disabled).toBe(false);
      fireEvent.click(cancel);
      expect(screen.queryByRole('dialog')).toBeNull();
    } finally {
      vi.useRealTimers();
    }
  });

  it('goes to the stop when Apply is answered import-stopped, with nothing to apply', async () => {
    vi.spyOn(home(), 'ynabApply').mockRejectedValue(new ApiError(409, 'Everyday no longer adds up in YNAB.', null, 'import-stopped'));
    open();
    await toPreview(T.first);
    fireEvent.click(applyButton());
    expect(await dialog().findByText('This budget in YNAB cannot be imported.')).toBeTruthy();
    expect(dialog().getByText('Everyday no longer adds up in YNAB.')).toBeTruthy();
    expect(dialog().queryByRole('button', { name: 'Apply import' })).toBeNull();
    expect(dialog().queryByRole('heading', { name: 'What the import will do' })).toBeNull();
  });

  it('says an Apply with no answer may have been applied, and offers only Preview again', async () => {
    const preview = vi.spyOn(home(), 'ynabPreview');
    const qc = open();
    await toPreview(T.noAnswer);
    const refresh = vi.spyOn(qc, 'invalidateQueries');
    fireEvent.click(applyButton());
    expect(await dialog().findByText('No answer came back, so the import may or may not have been applied. Preview again to see where things stand.')).toBeTruthy();
    // It may have been applied, so everything that would change is read again.
    expect(refresh).toHaveBeenCalledWith({ queryKey: ['b', FIXTURE_BUDGET_ID] });
    expect(refresh).toHaveBeenCalledWith({ queryKey: ['budgets'] });
    expect(dialog().queryByRole('button', { name: 'Apply import' })).toBeNull();
    expect(tokenField()?.value).toBe(T.noAnswer);
    fireEvent.click(dialog().getByRole('button', { name: 'Preview again' }));
    await waitFor(() => expect(preview).toHaveBeenCalledTimes(2));
    expect(await dialog().findByRole('button', { name: 'Apply import' })).toBeTruthy();
    expect(dialog().queryByText(/may or may not have been applied/)).toBeNull();
  });

  it('says please wait while it finds the budgets, previews and applies, and only then', async () => {
    const WAIT = 'Please wait…';
    const gates: (() => void)[] = [];
    const hold = <A extends unknown[], R>(real: (...a: A) => Promise<R>) => async (...a: A) => {
      const answer = await real(...a);
      await new Promise<void>((r) => { gates.push(r); });
      return answer;
    };
    /** The wait is said while the request is held, then gone once it is answered. */
    async function heldThenAnswered(n: number) {
      expect((await dialog().findByText(WAIT)).getAttribute('role')).toBe('status');
      await waitFor(() => expect(gates.length).toBe(n));
      gates[n - 1]?.();
      await waitFor(() => expect(dialog().queryByText(WAIT)).toBeNull());
    }
    const ynabPlans = home().ynabPlans.bind(home());
    vi.spyOn(home(), 'ynabPlans').mockImplementation(hold(ynabPlans));
    const ynabPreview = home().ynabPreview.bind(home());
    vi.spyOn(home(), 'ynabPreview').mockImplementation(hold(ynabPreview));
    const ynabApply = home().ynabApply.bind(home());
    vi.spyOn(home(), 'ynabApply').mockImplementation(hold(ynabApply));
    open();
    await openDialog();
    typeToken(T.first);
    expect(dialog().queryByText(WAIT)).toBeNull();

    fireEvent.click(dialog().getByRole('button', { name: 'Find my budgets' }));
    await heldThenAnswered(1);
    fireEvent.click(await dialog().findByRole('radio', { name: new RegExp(FIXTURE_YNAB_PLAN_NAME) }));
    fireEvent.click(dialog().getByRole('button', { name: 'Preview' }));
    await heldThenAnswered(2);
    await dialog().findByRole('heading', { name: 'What the import will do' });
    fireEvent.click(applyButton());
    await heldThenAnswered(3);
    expect(await dialog().findByText(`Imported from ${FIXTURE_YNAB_PLAN_NAME} in YNAB.`)).toBeTruthy();
  });

  it('cannot be closed while an Apply is on its way: not by Cancel, Escape or the veil', async () => {
    const real = home().ynabApply.bind(home());
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    vi.spyOn(home(), 'ynabApply').mockImplementation(async (body) => { await held; return real(body); });
    open();
    await toPreview(T.first);
    fireEvent.click(applyButton());
    const cancel = dialog().getByRole('button', { name: 'Cancel' }) as HTMLButtonElement;
    expect(cancel.disabled).toBe(true);
    fireEvent.click(cancel);
    fireEvent.keyDown(screen.getByRole('dialog'), { key: 'Escape' });
    fireEvent.mouseDown(screen.getByRole('dialog').parentElement as HTMLElement);
    expect(screen.getByRole('dialog')).toBeTruthy();
    release();
    expect(await dialog().findByText(`Imported from ${FIXTURE_YNAB_PLAN_NAME} in YNAB.`)).toBeTruthy();
  });

  it('after a first import, goes from the token straight to the preview of the budget it came from, offering no choice', async () => {
    const plans = vi.spyOn(home(), 'ynabPlans');
    const preview = vi.spyOn(home(), 'ynabPreview');
    open();
    await toPreview(T.first);
    fireEvent.click(applyButton());
    await dialog().findByText(`Imported from ${FIXTURE_YNAB_PLAN_NAME} in YNAB.`);
    const sourceId = preview.mock.calls[0]?.[0].planId;
    fireEvent.click(dialog().getByRole('button', { name: 'Close' }));
    // The budget list now names the plan it came from.
    await waitFor(async () => expect((await server.api.listBudgets()).find((b) => b.id === FIXTURE_BUDGET_ID)?.importSourceId).toBe(sourceId));

    await openDialog();
    await waitFor(() => expect(dialog().getByText(/^Imported from YNAB before\./)).toBeTruthy());
    expect(dialog().queryByRole('button', { name: 'Find my budgets' })).toBeNull();
    typeToken(T.first);
    fireEvent.click(dialog().getByRole('button', { name: 'Preview' }));
    expect(dialog().getByText('Please wait…')).toBeTruthy();
    await dialog().findByRole('heading', { name: 'What the import will do' });
    expect(plans).toHaveBeenCalledTimes(2);
    expect(preview.mock.calls[1]?.[0]).toMatchObject({ planId: sourceId });
    expect(dialog().queryByRole('radio')).toBeNull();
    expect(dialog().queryByRole('button', { name: 'Back' })).toBeNull();
    expect(dialog().getByText('This run brings across what changed in YNAB since the last import, and leaves alone anything changed or reconciled here.')).toBeTruthy();
  });

  it('says plainly when the token cannot read the budget this one came from, and offers nothing else', async () => {
    const base = server.api;
    server.api = new Proxy(base, {
      get: (t, key: string) => key === 'listBudgets'
        ? async () => (await base.listBudgets()).map((b) => (b.id === FIXTURE_BUDGET_ID ? { ...b, importSourceId: FIXTURE_YNAB_PLAN_ID } : b))
        : (t as unknown as Record<string, unknown>)[key],
    });
    const preview = vi.spyOn(home(), 'ynabPreview');
    open();
    await openDialog();
    await waitFor(() => expect(dialog().getByText(/^Imported from YNAB before\./)).toBeTruthy());
    typeToken(T.otherAccount);
    fireEvent.click(dialog().getByRole('button', { name: 'Preview' }));
    expect(await alertText()).toBe('This token cannot read the budget in YNAB that Household was brought in from. Use a token from the YNAB account it came from.');
    expect(preview).not.toHaveBeenCalled();
    expect(dialog().queryByRole('radio')).toBeNull();
    expect(tokenField()?.value).toBe('');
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
    const nowhere = () => { for (const place of [...everywhere(), document.body.innerHTML]) expect(place).not.toContain(token); };
    const real = home().ynabPreview.bind(home());
    vi.spyOn(home(), 'ynabPlans').mockRejectedValueOnce(new ApiError(502, 'YNAB could not be reached.'));
    vi.spyOn(home(), 'ynabPreview').mockRejectedValueOnce(new ApiError(409, 'Another import is running. Try again when it has finished.', null, 'import-busy'));
    const apply = vi.spyOn(home(), 'ynabApply');

    // A retry on finding the plans, then on the preview.
    await openDialog();
    typeToken(token);
    fireEvent.click(dialog().getByRole('button', { name: 'Find my budgets' }));
    await alertText();
    nowhere();
    fireEvent.click(dialog().getByRole('button', { name: 'Find my budgets' }));
    fireEvent.click(await dialog().findByRole('radio', { name: new RegExp(FIXTURE_YNAB_PLAN_NAME) }));
    fireEvent.click(dialog().getByRole('button', { name: 'Preview' }));
    await alertText();
    nowhere();
    fireEvent.click(dialog().getByRole('button', { name: 'Preview' }));
    await dialog().findByRole('heading', { name: 'What the import will do' });
    // In the page, the token is only the field's value: no attribute or text carries it.
    nowhere();

    // plan-changed, then a refusal that empties the field, then the token pasted again and applied.
    const planId = (await home().ynabPlans(T.first))[0]?.id ?? '';
    const fresh = await real({ token: T.first, planId });
    apply.mockRejectedValueOnce(new ApiError(409, 'It changed.', null, 'plan-changed', { detail: 'It changed.', code: 'plan-changed', report: fresh }));
    apply.mockRejectedValueOnce(new ApiError(500, 'The import could not be completed.'));
    fireEvent.click(applyButton());
    await alertText();
    nowhere();
    fireEvent.click(applyButton());
    await waitFor(() => expect(tokenField()?.value).toBe(''));
    nowhere();
    typeToken(token);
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
    expect(dialog().getByText('This run brings across what changed in YNAB since the last import, and leaves alone anything changed or reconciled here.')).toBeTruthy();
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

  // ---------- choosing a payment category (SPEC 4.11, "Choosing a payment category")

  const chooser = (account: string) => dialog().getByRole('combobox', { name: account }) as HTMLSelectElement;
  const choose = (account: string, categoryId: string) => fireEvent.change(chooser(account), { target: { value: categoryId } });
  const LOAN = 'Car loan (loan)';
  const CARD = 'Harbour Store card (card)';

  it('shows no payment categories when there is nothing to choose, and one choice per new loan or card when there is', async () => {
    open();
    await toPreview(T.rerun);
    expect(dialog().queryByRole('group', { name: 'Payment categories' })).toBeNull();
    expect(dialog().queryByRole('combobox')).toBeNull();
    cleanup();
    open();
    await toPreview(T.first);
    // The selects sit in a fieldset whose legend is the section's heading.
    expect(within(dialog().getByRole('group', { name: 'Payment categories' })).getAllByRole('combobox')).toHaveLength(2);
    const loan = chooser(LOAN);
    expect(loan.value).toBe('');
    expect([...loan.options].map((o) => o.text)).toEqual([
      'None: its payment category starts empty', 'Car repayments', 'Rent', 'Groceries', 'Store card fund (hidden in YNAB)',
    ]);
    expect([...loan.querySelectorAll('optgroup')].map((g) => g.label)).toEqual(['Bills', 'Everyday', 'Old things']);
    expect(chooser(CARD)).toBeTruthy();
    expect(dialog().getByText(/^If you set money aside for this loan or card in an ordinary YNAB category, choose it:/).textContent).toBe(
      "If you set money aside for this loan or card in an ordinary YNAB category, choose it: its transactions and allocations come across in the account's "
      + 'payment category. Card spending in it comes across without a category.');
  });

  it('says nothing about card spending when no card is offered', async () => {
    const real = home().ynabPreview.bind(home());
    vi.spyOn(home(), 'ynabPreview').mockImplementation(async (body) => {
      const report = await real(body);
      return { ...report, paymentChoices: report.paymentChoices.filter((c) => c.kind === 'loan') };
    });
    open();
    await toPreview(T.first);
    const note = dialog().getByText(/^If you set money aside for this loan or card/);
    expect(note.textContent).not.toContain('Card spending');
  });

  it('disables the choices while the token field is empty', async () => {
    open();
    await toPreview(T.first);
    expect(chooser(LOAN).disabled).toBe(false);
    typeToken('');
    expect([chooser(LOAN).disabled, chooser(CARD).disabled]).toEqual([true, true]);
    typeToken(T.first);
    expect(chooser(LOAN).disabled).toBe(false);
  });

  const CHOICES_GONE = 'Those payment category choices no longer fit what is in YNAB. Choose again.';
  const refusedChoice = () => new ApiError(400, "Choose payment categories from the preview's lists. Preview again.", null, 'payment-choice-refused');

  it('recovers from a preview refused for its choices: previews again with none, keeps the token and says so', async () => {
    const preview = vi.spyOn(home(), 'ynabPreview');
    open();
    await toPreview(T.first);
    preview.mockRejectedValueOnce(refusedChoice());
    choose(LOAN, 'fx-cat-rent');
    await waitFor(() => expect(preview).toHaveBeenCalledTimes(3));
    expect(preview.mock.calls[1]?.[0]).toMatchObject({ paymentCategories: [{ accountId: 'fx-acct-car-loan', categoryId: 'fx-cat-rent' }] });
    expect(preview.mock.calls[2]?.[0]).not.toHaveProperty('paymentCategories');
    expect(await dialog().findByText(CHOICES_GONE)).toBeTruthy();
    expect(tokenField()?.value).toBe(T.first);
    await waitFor(() => expect(chooser(LOAN).value).toBe(''));
    expect(dialog().queryByText("Choose payment categories from the preview's lists. Preview again.")).toBeNull();
  });

  it('recovers from an Apply refused for its choices: previews again with none, keeps the token and says so', async () => {
    const preview = vi.spyOn(home(), 'ynabPreview');
    const apply = vi.spyOn(home(), 'ynabApply');
    open();
    await toPreview(T.first);
    choose(LOAN, 'fx-cat-rent');
    await waitFor(() => expect(chooser(LOAN).value).toBe('fx-cat-rent'));
    await waitFor(() => expect((applyButton() as HTMLButtonElement).disabled).toBe(false));
    apply.mockRejectedValueOnce(refusedChoice());
    fireEvent.click(applyButton());
    await waitFor(() => expect(preview).toHaveBeenCalledTimes(3));
    expect(preview.mock.calls[2]?.[0]).not.toHaveProperty('paymentCategories');
    expect(await dialog().findByText(CHOICES_GONE)).toBeTruthy();
    expect(tokenField()?.value).toBe(T.first);
    await waitFor(() => expect(chooser(LOAN).value).toBe(''));
    expect(applyButton()).toBeTruthy();
  });

  it('previews again at once with the whole set of choices, and Apply sends exactly the choices of the preview on screen', async () => {
    const preview = vi.spyOn(home(), 'ynabPreview');
    const apply = vi.spyOn(home(), 'ynabApply');
    open();
    await toPreview(T.first);
    expect(preview.mock.calls[0]?.[0]).not.toHaveProperty('paymentCategories');

    choose(LOAN, 'fx-cat-car-repayments');
    await waitFor(() => expect(preview).toHaveBeenCalledTimes(2));
    expect(preview.mock.calls[1]?.[0]).toMatchObject({ planId: FIXTURE_YNAB_PLAN_ID, paymentCategories: [{ accountId: 'fx-acct-car-loan', categoryId: 'fx-cat-car-repayments' }] });
    await waitFor(() => expect(chooser(LOAN).value).toBe('fx-cat-car-repayments'));

    choose(CARD, 'fx-cat-store-fund');
    await waitFor(() => expect(preview).toHaveBeenCalledTimes(3));
    const both = [{ accountId: 'fx-acct-car-loan', categoryId: 'fx-cat-car-repayments' }, { accountId: 'fx-acct-store-card', categoryId: 'fx-cat-store-fund' }];
    expect(preview.mock.calls[2]?.[0].paymentCategories).toEqual(both);
    const last = await (preview.mock.results[2]?.value as Promise<{ planHash: string }>);
    await waitFor(() => expect((applyButton() as HTMLButtonElement).disabled).toBe(false));

    fireEvent.click(applyButton());
    await waitFor(() => expect(apply).toHaveBeenCalledTimes(1));
    expect(apply.mock.calls[0]?.[0]).toMatchObject({ planHash: last.planHash, paymentCategories: both });
  });

  it('sends no choices once every account is back to none', async () => {
    const preview = vi.spyOn(home(), 'ynabPreview');
    open();
    await toPreview(T.first);
    choose(LOAN, 'fx-cat-rent');
    await waitFor(() => expect(preview).toHaveBeenCalledTimes(2));
    await waitFor(() => expect(chooser(LOAN).value).toBe('fx-cat-rent'));
    choose(LOAN, '');
    await waitFor(() => expect(preview).toHaveBeenCalledTimes(3));
    expect(preview.mock.calls[2]?.[0]).not.toHaveProperty('paymentCategories');
  });

  it('disables a category already chosen for another account', async () => {
    open();
    await toPreview(T.first);
    choose(LOAN, 'fx-cat-car-repayments');
    await waitFor(() => expect(chooser(LOAN).value).toBe('fx-cat-car-repayments'));
    const card = [...chooser(CARD).options];
    expect(card.filter((o) => o.disabled).map((o) => o.value)).toEqual(['fx-cat-car-repayments']);
    expect([...chooser(LOAN).options].filter((o) => o.disabled)).toHaveLength(0);
  });

  it('disables every choice while a request is on its way and after a lost Apply; Preview again resends them, and an Apply that landed offers nothing', async () => {
    const preview = vi.spyOn(home(), 'ynabPreview');
    open();
    await toPreview(T.noAnswer);
    choose(LOAN, 'fx-cat-car-repayments');
    expect(chooser(LOAN).disabled).toBe(true);
    await waitFor(() => expect(chooser(LOAN).disabled).toBe(false));
    await waitFor(() => expect((applyButton() as HTMLButtonElement).disabled).toBe(false));
    fireEvent.click(applyButton());
    await dialog().findByText(/may or may not have been applied/);
    expect([chooser(LOAN).disabled, chooser(CARD).disabled]).toEqual([true, true]);
    fireEvent.click(dialog().getByRole('button', { name: 'Preview again' }));
    await waitFor(() => expect(preview).toHaveBeenCalledTimes(3));
    expect(preview.mock.calls[2]?.[0]).toMatchObject({ paymentCategories: [{ accountId: 'fx-acct-car-loan', categoryId: 'fx-cat-car-repayments' }] });
    // The fixture applied it before the answer was lost: the choice is already in effect, so nothing is offered or refused.
    await dialog().findByRole('button', { name: 'Apply import' });
    expect(dialog().queryByRole('group', { name: 'Payment categories' })).toBeNull();
    expect(dialog().queryByText(CHOICES_GONE)).toBeNull();
  });

  it('after a lost Apply that never landed, Preview again keeps the choices on screen', async () => {
    const preview = vi.spyOn(home(), 'ynabPreview');
    vi.spyOn(home(), 'ynabApply').mockRejectedValueOnce(new TypeError('Failed to fetch'));
    open();
    await toPreview(T.first);
    choose(LOAN, 'fx-cat-car-repayments');
    await waitFor(() => expect(chooser(LOAN).value).toBe('fx-cat-car-repayments'));
    await waitFor(() => expect((applyButton() as HTMLButtonElement).disabled).toBe(false));
    fireEvent.click(applyButton());
    await dialog().findByText(/may or may not have been applied/);
    fireEvent.click(dialog().getByRole('button', { name: 'Preview again' }));
    await waitFor(() => expect(preview).toHaveBeenCalledTimes(3));
    expect(preview.mock.calls[2]?.[0]).toMatchObject({ paymentCategories: [{ accountId: 'fx-acct-car-loan', categoryId: 'fx-cat-car-repayments' }] });
    await dialog().findByRole('button', { name: 'Apply import' });
    expect(chooser(LOAN).value).toBe('fx-cat-car-repayments');
  });
});
