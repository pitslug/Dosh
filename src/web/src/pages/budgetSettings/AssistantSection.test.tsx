import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api, BudgetApi } from '../../api/api';
import type { AssistantKeyMade } from '../../api/types';
import type { FixtureOptions } from '../../api/fixtures';

// Budget settings' AI assistant (docs/SPEC.md 4.40, "In the client"; mockups/budget-settings.html), in the whole app
// against the invented server, fresh for each test. A test may replace one budget call (`server.budget`).
const server = vi.hoisted(() => ({ api: null as unknown as Api, budget: {} as Record<string, unknown> }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const forBudget = (id: string) => {
    const made = server.api.forBudget(id) as unknown as Record<string, unknown>;
    return new Proxy(made, { get: (t, key: string) => (key in server.budget ? server.budget[key] : t[key]) });
  };
  const api = new Proxy({}, { get: (_t, key: string) => (key === 'forBudget' ? forBudget : (server.api as unknown as Record<string, unknown>)[key]) }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi, FIXTURE_BUDGET_ID } = await import('../../api/fixtures');
const { App } = await import('../../App');
const { ApiError } = await import('../../api/api');
const { keys } = await import('../../queries');

const B = FIXTURE_BUDGET_ID;
const SETTINGS = `/b/${B}/settings`;
const LOST = "The key may have been made, but it can't be shown. Make a new key.";
const UNKNOWN = "The server can't be reached, so this may or may not have been saved. Reload the page to see.";
const CHANGED = 'This was changed while you were looking at it. Nothing was saved.';

function Where() {
  const { pathname, search } = useLocation();
  return <output data-testid="where">{pathname + search}</output>;
}
function start(assistant?: FixtureOptions['assistant'], viewer: 'admin' | 'member' = 'admin') {
  server.api = createFixtureApi({ signedIn: true, viewer, assistant });
}
function open(url = SETTINGS, qc = new QueryClient({ defaultOptions: { queries: { retry: false } } })) {
  render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[url]}><App /><Where /></MemoryRouter>
    </QueryClientProvider>,
  );
  return qc;
}
const real = () => server.api.forBudget(B);
/** Replaces one call with a spy over the invented server's own, so what was sent can be read. */
function watch(name: 'makeAssistantKey' | 'setAssistantPayees' | 'setAssistantChanges' | 'turnOffAssistant' | 'getAssistant') {
  const spy = vi.fn((...args: unknown[]) => (real()[name] as (...a: unknown[]) => Promise<unknown>)(...args));
  server.budget[name] = spy;
  return spy;
}
const section = async () => within(await screen.findByRole('region', { name: 'AI assistant' }));
const button = (name: string) => screen.findByRole('button', { name });
const focused = (id: string) => waitFor(() => expect(document.activeElement?.id).toBe(id));
const tick = () => screen.findByRole<HTMLInputElement>('checkbox', { name: /^Include payees and notes/ });
const changeTick = () => screen.findByRole<HTMLInputElement>('checkbox', { name: /^Let it categorise and approve/ });
const RECONNECT = 'It can categorise and approve. You may have to reconnect it.';
const NEEDS_PAYEES = 'Include payees and notes first.';
const NEEDS_PAYEES_REFUSED = 'The assistant can categorise and approve only while it reads payees and notes. Include them first.';
const keyBox = () => screen.getByLabelText<HTMLInputElement>('Key');
async function confirm() {
  fireEvent.change(await screen.findByLabelText('Your current password'), { target: { value: 'right' } });
  fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));
}
const settled = (qc: QueryClient) => waitFor(() => expect(qc.isFetching()).toBe(0));

beforeEach(() => { sessionStorage.clear(); server.budget = {}; start(); });
afterEach(() => { cleanup(); localStorage.clear(); vi.unstubAllGlobals(); });

describe('AI assistant in budget settings', () => {
  it('is off until a key is made: what it does, the payees tick and Turn on, between the bank feed and the import', async () => {
    open();
    const s = await section();
    expect(s.getByText("Lets an AI assistant you use, such as Claude, answer questions about this budget. It can read the budget, accounts, balances, transactions and reports, and can't change anything. What it reads goes to the company that runs the assistant.")).toBeTruthy();
    expect((await tick()).checked).toBe(false);
    expect(s.getByText("Off, it can't see them, or the names of your pays.")).toBeTruthy();
    expect(s.getByRole('button', { name: 'Turn on' })).toBeTruthy();
    expect(s.queryByText('Connection')).toBeNull();
    const regions = screen.getAllByRole('region').map((r) => document.getElementById(r.getAttribute('aria-labelledby') ?? '')?.textContent);
    const at = regions.indexOf('AI assistant');
    expect(regions[at - 1]).toBe('Bank feed connections');
    expect(regions[at + 1]).toMatch(/^Import/);
  });

  it('is not drawn, or read, for a member', async () => {
    start({ on: {} }, 'member');
    const read = watch('getAssistant');
    const qc = open();
    await screen.findByRole('heading', { name: 'Budget settings', level: 1 });
    await settled(qc);
    expect(screen.queryByRole('region', { name: 'AI assistant' })).toBeNull();
    expect(read).not.toHaveBeenCalled();
  });

  it('Turn on asks for a fresh sign-in, then shows the key once with the focus on it', async () => {
    const make = watch('makeAssistantKey');
    open();
    fireEvent.click(await tick());
    fireEvent.click(await button('Turn on'));
    await focused('ai-on-current');
    expect(screen.getByRole('form', { name: /^Confirm it is you\./ }).textContent).toContain('Anyone who has the key can read this budget without signing in.');
    expect(make).toHaveBeenLastCalledWith({ replaces: null, includePayees: true, mayChange: false });
    await confirm();
    await focused('ai-key');
    expect(make).toHaveBeenLastCalledWith({ replaces: null, includePayees: true, mayChange: false, currentPassword: 'right' });
    expect(make).toHaveBeenCalledTimes(2);
    const { key } = (await make.mock.results[1]?.value) as AssistantKeyMade;
    const s = await section();
    expect(keyBox().value).toBe(key);
    expect(s.getByLabelText<HTMLInputElement>('Address').value).toBe('https://budget.example.net/mcp');
    expect(s.getByRole('button', { name: 'Copy key' })).toBeTruthy();
    expect(s.getByRole('button', { name: 'Copy address' })).toBeTruthy();
    expect(s.getByText('On').className).toBe('pill on');
    expect(s.getByText((_, el) => el?.tagName === 'P' && el.textContent === "Copy the key now: it isn't shown again. The assistant sends it as Authorization: Bearer.")).toBeTruthy();
    expect(s.getByText('Made 10 December 2026 by Alex. It stops working if Alex stops being an administrator. Not used yet.')).toBeTruthy();
    expect((await tick()).checked).toBe(true);
  });

  it('a wrong password is said in the box, with the focus back in it', async () => {
    open();
    fireEvent.click(await button('Turn on'));
    fireEvent.change(await screen.findByLabelText('Your current password'), { target: { value: 'wrong' } });
    const confirmIt = screen.getByRole('button', { name: 'Confirm' });
    confirmIt.focus();
    fireEvent.click(confirmIt);
    expect(await screen.findByText(/That is not your current password\./)).toBeTruthy();
    await focused('ai-on-current');
  });

  it('keeps the key on the page only: not in the query or mutation cache, storage or the address, and gone once the page is left', async () => {
    const make = watch('makeAssistantKey');
    const qc = open();
    fireEvent.click(await button('Turn on'));
    await confirm();
    await focused('ai-key');
    await settled(qc);
    const { key } = (await make.mock.results[1]?.value) as AssistantKeyMade;
    expect(keyBox().value).toBe(key);
    expect(qc.getQueryData(keys.assistant(B))).toMatchObject({ madeBy: 'Alex' });
    expect(JSON.stringify(qc.getQueryCache().getAll().map((q) => [q.queryKey, q.state]))).not.toContain(key);
    expect(qc.getMutationCache().getAll()).toHaveLength(0);
    expect(JSON.stringify([{ ...localStorage }, { ...sessionStorage }])).not.toContain(key);
    expect(screen.getByTestId('where').textContent).toBe(SETTINGS);
    cleanup();
    open(SETTINGS, qc);
    expect(await button('New key')).toBeTruthy();
    expect(screen.queryByLabelText('Key')).toBeNull();
    expect(document.body.innerHTML).not.toContain(key);
  });

  it('says what the address can be used for in the server’s words: a note on the internet, a warning anywhere else', async () => {
    for (const reach of ['internet', 'network', 'computer', 'http'] as const) {
      start({ reach, on: { lastUsedOn: '2026-12-09' } });
      const view = await real().getAssistant();
      open();
      const s = await section();
      expect((await s.findByText(view.addressWords)).className).toBe(reach === 'internet' ? 'note' : 'warnbox');
      expect(s.getByLabelText<HTMLInputElement>('Address').value).toBe(view.address);
      expect(s.getByText(/Last used 9 December 2026\.$/)).toBeTruthy();
      cleanup();
    }
  });

  it('New key asks first, then for a fresh sign-in, and leaves the payees setting to the server', async () => {
    start({ on: { includePayees: true } });
    const before = (await real().getAssistant()).keyId;
    const make = watch('makeAssistantKey');
    open();
    fireEvent.click(await button('New key'));
    await focused('ai-keep');
    expect(screen.getByRole('group', { name: 'Make a new key? The old key stops working at once.' })).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Keep it' }));
    await focused('ai-ask-key');
    expect(make).not.toHaveBeenCalled();

    fireEvent.click(await button('New key'));
    fireEvent.click(await button('Make a new key'));
    await focused('ai-new-current');
    expect(screen.getByRole('form').textContent).toContain('Anyone who has the new key can read this budget without signing in.');
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    await focused('ai-keep');
    expect(screen.queryByLabelText('Your current password')).toBeNull();

    fireEvent.click(await button('Make a new key'));
    await confirm();
    await focused('ai-key');
    expect(make).toHaveBeenLastCalledWith({ replaces: before, currentPassword: 'right' });
    expect(screen.queryByRole('button', { name: 'Keep it' })).toBeNull();
    const first = keyBox().value;

    fireEvent.click(await button('New key'));
    fireEvent.click(await button('Make a new key'));
    await confirm();
    await waitFor(() => expect(keyBox().value).not.toBe(first));
    expect(document.body.innerHTML).not.toContain(first);
  });

  it('turning payees on asks for a fresh sign-in; turning them off does not, and Cancel puts the tick back', async () => {
    start({ on: {} });
    const keyId = (await real().getAssistant()).keyId;
    const put = watch('setAssistantPayees');
    open();
    fireEvent.click(await tick());
    await focused('ai-payees-current');
    expect((await tick()).checked).toBe(true);
    expect(screen.getByRole('form').textContent).toContain('Anyone who has the key will be able to read payees and notes too.');
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    await focused('ai-payees');
    expect((await tick()).checked).toBe(false);

    fireEvent.click(await tick());
    await confirm();
    expect(await screen.findByText('It can read payees and notes')).toBeTruthy();
    await focused('ai-payees');
    expect(put).toHaveBeenLastCalledWith({ keyId, includePayees: true, currentPassword: 'right' });
    expect((await tick()).checked).toBe(true);

    fireEvent.click(await tick());
    expect(await screen.findByText("It can't read payees or notes now")).toBeTruthy();
    expect(put).toHaveBeenLastCalledWith({ keyId, includePayees: false });
    expect(screen.queryByLabelText('Your current password')).toBeNull();
    expect((await tick()).checked).toBe(false);
    await focused('ai-payees');
  });

  // React commits at once under an input event (jsdom keeps the last one as window.event), and later with none: both ways.
  it.each([['at once', false], ['later', true]])('puts the focus back on the tick only once it is no longer disabled, committing %s', async (_how, noEvent) => {
    start({ on: { includePayees: true } });
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    server.budget.setAssistantPayees = async (...a: Parameters<BudgetApi['setAssistantPayees']>) => { const v = await real().setAssistantPayees(...a); await held; return v; };
    open();
    const box = await tick();
    fireEvent.click(box);
    await waitFor(() => expect(box.disabled).toBe(true));
    const whileDisabled: boolean[] = [];
    const focus = vi.spyOn(box, 'focus').mockImplementation(() => { whileDisabled.push(box.disabled); HTMLElement.prototype.focus.call(box); });
    try {
      if (noEvent) vi.stubGlobal('event', undefined);
      release();
      await focused('ai-payees');
      expect(whileDisabled).toEqual([false]);
    } finally { release(); focus.mockRestore(); }
  });

  it('a change of the tick drops a request held for a fresh sign-in, before there is a key', async () => {
    const make = watch('makeAssistantKey');
    open();
    fireEvent.click(await button('Turn on'));
    fireEvent.change(await screen.findByLabelText('Your current password'), { target: { value: 'right' } });
    fireEvent.click(await tick());
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Confirm' })).toBeNull());
    expect(make).toHaveBeenCalledTimes(1);
    fireEvent.click(await button('Turn on'));
    await confirm();
    await focused('ai-key');
    expect(make).toHaveBeenLastCalledWith({ replaces: null, includePayees: true, mayChange: false, currentPassword: 'right' });
  });

  it('a change of the tick drops a request held for a fresh sign-in, with a key', async () => {
    start({ on: {} });
    const put = watch('setAssistantPayees');
    open();
    fireEvent.click(await button('New key'));
    fireEvent.click(await button('Make a new key'));
    await focused('ai-new-current');
    fireEvent.click(await tick());
    await focused('ai-payees-current');
    expect(screen.queryByText('Make a new key?')).toBeNull();
    expect(screen.getAllByRole('button', { name: 'Confirm' })).toHaveLength(1);
    // Payees being confirmed: unticking drops it and sends nothing.
    fireEvent.click(await tick());
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Confirm' })).toBeNull());
    expect((await tick()).checked).toBe(false);
    expect(put).toHaveBeenCalledTimes(1);
  });

  it('Turn off asks first, needs no sign-in, and leaves the form as it started with the focus on the heading', async () => {
    start({ on: { includePayees: true } });
    const off = watch('turnOffAssistant');
    open();
    fireEvent.click(await button('Turn off'));
    await focused('ai-keep');
    const ask = within(screen.getByRole('group', { name: 'Turn it off? The key stops working at once.' }));
    fireEvent.click(ask.getByRole('button', { name: 'Keep it' }));
    await focused('ai-ask-off');
    fireEvent.click(await button('Turn off'));
    fireEvent.click(await button('Turn off'));
    expect(await screen.findByText('AI assistant turned off')).toBeTruthy();
    await focused('ai-title');
    expect(await button('Turn on')).toBeTruthy();
    expect((await tick()).checked).toBe(false);
    expect(off).toHaveBeenCalledTimes(1);
  });

  it('the second click of a double click answers no question, and a held Enter does nothing', async () => {
    start({ on: {} });
    const make = watch('makeAssistantKey');
    const off = watch('turnOffAssistant');
    open();
    const held = (el: HTMLElement) => expect(fireEvent.keyDown(el, { key: 'Enter', repeat: true })).toBe(false);
    for (const [ask, yes] of [['New key', 'Make a new key'], ['Turn off', 'Turn off']] as const) {
      held(await button(ask));
      fireEvent.click(await button(ask));
      held(await button(yes));
      held(await button('Keep it'));
      fireEvent.click(await button(yes), { detail: 2 });
      fireEvent.click(await button('Keep it'), { detail: 2 });
      expect(screen.getByRole('button', { name: 'Keep it' })).toBeTruthy();
      fireEvent.click(await button('Keep it'), { detail: 1 });
    }
    expect(make).not.toHaveBeenCalled();
    expect(off).not.toHaveBeenCalled();
    cleanup();
    start();
    open();
    held(await button('Turn on'));
  });

  it('changed meanwhile: says so in the server’s words and shows what there is now', async () => {
    start({ on: {} });
    const old = (await real().getAssistant()).keyId;
    open();
    fireEvent.click(await button('New key'));
    await real().makeAssistantKey({ replaces: old, currentPassword: 'right' });
    await real().turnOffAssistant();
    fireEvent.click(await button('Make a new key'));
    const s = await section();
    expect(await s.findByText(CHANGED)).toBeTruthy();
    expect(await button('Turn on')).toBeTruthy();
    expect(s.getByRole('alert').textContent).toBe(CHANGED);
    await focused('ai-title');
  });

  it('a key replaced elsewhere leaves the page, with a request held for the old one', async () => {
    const qc = open();
    fireEvent.click(await button('Turn on'));
    await confirm();
    await focused('ai-key');
    fireEvent.click(await button('New key'));
    fireEvent.click(await button('Make a new key'));
    await screen.findByLabelText('Your current password');
    const { keyId } = await real().getAssistant();
    await real().makeAssistantKey({ replaces: keyId, currentPassword: 'right' });
    await act(async () => { await qc.invalidateQueries({ queryKey: keys.assistant(B) }); });
    await waitFor(() => expect(screen.queryByLabelText('Key')).toBeNull());
    expect(screen.queryByLabelText('Your current password')).toBeNull();
    expect(screen.queryByRole('button', { name: 'Keep it' })).toBeNull();
  });

  it('payees being confirmed for a key replaced elsewhere are dropped, and the tick shows what is stored', async () => {
    start({ on: {} });
    const put = watch('setAssistantPayees');
    const qc = open();
    fireEvent.click(await tick());
    await screen.findByLabelText('Your current password');
    const { keyId } = await real().getAssistant();
    await real().makeAssistantKey({ replaces: keyId, currentPassword: 'right' });
    await act(async () => { await qc.invalidateQueries({ queryKey: keys.assistant(B) }); });
    await waitFor(() => expect(screen.queryByLabelText('Your current password')).toBeNull());
    expect((await tick()).checked).toBe(false);
    expect(put).toHaveBeenCalledTimes(1);
  });

  it('a key whose answer was lost is never claimed as shown: it reads again and says to make a new one', async () => {
    for (const lost of [new TypeError('Failed to fetch'), new ApiError(502, 'The server answered 502.')]) {
      start();
      server.budget.makeAssistantKey = async (...a: Parameters<BudgetApi['makeAssistantKey']>) => { await real().makeAssistantKey(...a); throw lost; };
      open();
      fireEvent.click(await button('Turn on'));
      await confirm();
      const s = await section();
      expect(await s.findByText(LOST)).toBeTruthy();
      expect(await button('New key')).toBeTruthy();
      expect(s.queryByLabelText('Key')).toBeNull();
      cleanup();
    }
  });

  it('a request that never arrived says so, and nothing about a key', async () => {
    server.budget.makeAssistantKey = () => Promise.reject(new TypeError('Failed to fetch'));
    const qc = open();
    fireEvent.click(await button('Turn on'));
    const s = await section();
    expect(await s.findByText('Could not reach the server. Try again.')).toBeTruthy();
    await settled(qc);
    expect(s.queryByText(LOST)).toBeNull();
    await focused('ai-on');
  });

  it('a change whose answer and re-read were both lost is never shown as not made', async () => {
    const failed = () => Promise.reject(new TypeError('Failed to fetch'));
    for (const change of ['payees', 'key', 'off'] as const) {
      server.budget = {};
      start({ on: {} });
      const qc = open();
      await button('New key');
      await settled(qc);
      const asked = { currentPassword: 'right' };
      server.budget.setAssistantPayees = async (b: Parameters<BudgetApi['setAssistantPayees']>[0]) => { await real().setAssistantPayees({ ...b, ...asked }); server.budget.getAssistant = failed; return failed(); };
      server.budget.makeAssistantKey = async (b: Parameters<BudgetApi['makeAssistantKey']>[0]) => { await real().makeAssistantKey({ ...b, ...asked }); server.budget.getAssistant = failed; return failed(); };
      server.budget.turnOffAssistant = async () => { await real().turnOffAssistant(); server.budget.getAssistant = failed; return failed(); };
      if (change === 'payees') fireEvent.click(await tick());
      else {
        fireEvent.click(await button(change === 'key' ? 'New key' : 'Turn off'));
        fireEvent.click(await button(change === 'key' ? 'Make a new key' : 'Turn off'));
      }
      const s = await section();
      expect(await s.findByText(UNKNOWN), change).toBeTruthy();
      expect(s.queryByText(/Try again\./)).toBeNull();
      cleanup();
    }
  });

  it('nothing can be pressed while it reads again after a lost answer, so what it then says about the key is not lost', async () => {
    const qc = open();
    await button('Turn on');
    await settled(qc);
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    let reading = false;
    const make = vi.fn(async (b: Parameters<BudgetApi['makeAssistantKey']>[0]) => {
      await real().makeAssistantKey({ ...b, currentPassword: 'right' });
      server.budget.getAssistant = async () => { const v = await real().getAssistant(); reading = true; await held; return v; };
      throw new TypeError('Failed to fetch');
    });
    server.budget.makeAssistantKey = make;
    try {
      fireEvent.click(await button('Turn on'));
      await waitFor(() => expect(reading).toBe(true));
      expect((await button('Turn on') as HTMLButtonElement).disabled).toBe(true);
      expect((await tick()).disabled).toBe(true);
      fireEvent.click(await button('Turn on'));
      expect(make).toHaveBeenCalledTimes(1);
      await act(async () => { release(); await held; });
      expect(await (await section()).findByText(LOST)).toBeTruthy();
      await waitFor(() => expect((screen.getByRole('button', { name: 'New key' }) as HTMLButtonElement).disabled).toBe(false));
    } finally { release(); }
  });

  it('Cancel while Confirm is on its way keeps the focus on the page', async () => {
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    const qc = open();
    fireEvent.click(await button('Turn on'));
    const password = await waitFor(() => { const el = document.getElementById('ai-on-current'); if (!el) throw new Error('no proof box yet'); return el; });
    server.budget.makeAssistantKey = async (b: Parameters<BudgetApi['makeAssistantKey']>[0]) => { await held; return real().makeAssistantKey(b); };
    try {
      fireEvent.change(password, { target: { value: 'wrong' } });
      fireEvent.click(await button('Confirm'));
      const cancel = screen.getByRole<HTMLButtonElement>('button', { name: 'Cancel' });
      expect(cancel.disabled).toBe(false);
      fireEvent.click(cancel);
      await act(async () => { release(); await held; });
      await settled(qc);
      await focused('ai-on');
    } finally { release(); }
  });

  it('a Turn off whose answer was lost but which worked reads as turned off', async () => {
    start({ on: {} });
    server.budget.turnOffAssistant = async () => { await real().turnOffAssistant(); throw new TypeError('Failed to fetch'); };
    open();
    fireEvent.click(await button('Turn off'));
    fireEvent.click(await button('Turn off'));
    expect(await screen.findByText('AI assistant turned off')).toBeTruthy();
    expect((await section()).queryByRole('alert')).toBeNull();
  });

  it('a read begun before the key was made never lands over it', async () => {
    const qc = open();
    await button('Turn on');
    await settled(qc);
    let release: () => void = () => undefined;
    const held = new Promise<void>((r) => { release = r; });
    let reads = 0;
    server.budget.getAssistant = async () => { const v = await real().getAssistant(); if (++reads === 1) await held; return v; };
    try {
      void qc.invalidateQueries({ queryKey: keys.assistant(B) });
      await waitFor(() => expect(reads).toBe(1));
      server.budget.makeAssistantKey = (body: Parameters<BudgetApi['makeAssistantKey']>[0]) => real().makeAssistantKey({ ...body, currentPassword: 'right' });
      fireEvent.click(await button('Turn on'));
      await focused('ai-key');
      await waitFor(() => expect(reads).toBe(2));
      await act(async () => { release(); await held; });
      await settled(qc);
      expect(keyBox().value).toBeTruthy();
    } finally { release(); }
  });

  it('single sign-on: the focus goes to its button, and the round trip comes back to this budget’s settings', async () => {
    server.budget.makeAssistantKey = () => Promise.reject(new ApiError(403, 'Sign in again with single sign-on to make this change.', 'oidc'));
    const away = vi.spyOn(server.api, 'oidcReauthUrl').mockReturnValue('#');
    open();
    fireEvent.click(await button('Turn on'));
    const go = await button('Confirm with single sign-on');
    await waitFor(() => expect(document.activeElement).toBe(go));
    fireEvent.click(go);
    expect(away).toHaveBeenCalledWith(SETTINGS);
  });

  // SPEC 4.42: the second tick.
  it('categorise and approve is off and unavailable until payees are included, and says why', async () => {
    const make = watch('makeAssistantKey');
    open();
    const s = await section();
    const box = await changeTick();
    expect(box.checked).toBe(false);
    expect(box.disabled).toBe(true);
    expect(s.getByText(NEEDS_PAYEES)).toBeTruthy();
    fireEvent.click(await tick());
    await waitFor(() => expect(box.disabled).toBe(false));
    expect(s.getByText('Only bank transactions waiting for approval. It never replaces a category. All accounts shows what it changed.')).toBeTruthy();
    fireEvent.click(box);
    expect((await changeTick()).checked).toBe(true);
    // Unticking payees takes it with them, before there is a key as after.
    fireEvent.click(await tick());
    await waitFor(() => expect(box.disabled).toBe(true));
    expect(box.checked).toBe(false);
    fireEvent.click(await tick());
    fireEvent.click(await changeTick());
    fireEvent.click(await button('Turn on'));
    await confirm();
    await focused('ai-key');
    expect(make).toHaveBeenLastCalledWith({ replaces: null, includePayees: true, mayChange: true, currentPassword: 'right' });
    expect((await changeTick()).checked).toBe(true);
  });

  it('with a key, payees off leaves it unavailable', async () => {
    start({ on: {} });
    open();
    const box = await changeTick();
    expect(box.disabled).toBe(true);
    expect(box.checked).toBe(false);
  });

  it('a request to turn it on held for a fresh sign-in is dropped when payees go off, or it is turned on, elsewhere', async () => {
    for (const elsewhere of ['payees off', 'turned on'] as const) {
      start({ on: { includePayees: true } });
      const put = watch('setAssistantChanges');
      const qc = open();
      fireEvent.click(await changeTick());
      await focused('ai-change-current');
      const keyId = (await real().getAssistant()).keyId ?? '';
      if (elsewhere === 'payees off') await real().setAssistantPayees({ keyId, includePayees: false });
      else await real().setAssistantChanges({ keyId, mayChange: true, currentPassword: 'right' });
      await act(async () => { await qc.invalidateQueries({ queryKey: keys.assistant(B) }); });
      await waitFor(() => expect(screen.queryByLabelText('Your current password'), elsewhere).toBeNull());
      expect((await changeTick()).checked).toBe(elsewhere === 'turned on');
      expect(put).toHaveBeenCalledTimes(1);
      cleanup();
    }
  });

  it('turning it on asks for a fresh sign-in and says it may have to be reconnected; turning it off does not ask', async () => {
    start({ on: { includePayees: true } });
    const keyId = (await real().getAssistant()).keyId;
    const put = watch('setAssistantChanges');
    open();
    fireEvent.click(await changeTick());
    await focused('ai-change-current');
    expect((await changeTick()).checked).toBe(true);
    expect(screen.getByRole('form').textContent).toContain('Anyone who has the key will be able to give categories to bank transactions that are waiting, and approve them.');
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    await focused('ai-change');
    expect((await changeTick()).checked).toBe(false);

    fireEvent.click(await changeTick());
    await confirm();
    expect(await screen.findByText(RECONNECT)).toBeTruthy();
    await focused('ai-change');
    expect(put).toHaveBeenLastCalledWith({ keyId, mayChange: true, currentPassword: 'right' });
    expect((await changeTick()).checked).toBe(true);
    const s = await section();
    expect(s.getByText("Lets an AI assistant you use, such as Claude, answer questions about this budget. It can read the budget, accounts, balances, transactions and reports, and can give a category to bank transactions that are waiting, and approve them. It can't change anything else. What it reads goes to the company that runs the assistant.")).toBeTruthy();

    fireEvent.click(await changeTick());
    expect(await screen.findByText("It can't change anything now")).toBeTruthy();
    expect(put).toHaveBeenLastCalledWith({ keyId, mayChange: false });
    expect(screen.queryByLabelText('Your current password')).toBeNull();
    expect((await changeTick()).checked).toBe(false);
    await focused('ai-change');
  });

  it('turning payees off turns it off too, as the server answers', async () => {
    start({ on: { includePayees: true, mayChange: true } });
    open();
    expect((await changeTick()).checked).toBe(true);
    fireEvent.click(await tick());
    expect(await screen.findByText("It can't read payees or notes now")).toBeTruthy();
    const box = await changeTick();
    await waitFor(() => expect(box.disabled).toBe(true));
    expect(box.checked).toBe(false);
  });

  it('payees turned off elsewhere: the refusal is said in the server’s words, and the tick shows what is stored', async () => {
    start({ on: { includePayees: true } });
    const qc = open();
    const keyId = (await real().getAssistant()).keyId ?? '';
    await changeTick();
    await settled(qc);
    await real().setAssistantPayees({ keyId, includePayees: false });
    fireEvent.click(await changeTick());
    const s = await section();
    expect(await s.findByText(NEEDS_PAYEES_REFUSED, { selector: '[role="alert"]' })).toBeTruthy();
    // Read again: payees are off now, so the tick is unavailable once nothing is on its way.
    await settled(qc);
    await waitFor(async () => expect((await tick()).checked).toBe(false));
    const box = await changeTick();
    expect(box.disabled).toBe(true);
    expect(box.checked).toBe(false);
    // Not the tick that is now unavailable: the one that would make it available.
    await focused('ai-payees');
  });

  it('a change of either tick drops a request held for a fresh sign-in for the other', async () => {
    start({ on: { includePayees: true } });
    const put = watch('setAssistantChanges');
    open();
    fireEvent.click(await changeTick());
    await focused('ai-change-current');
    fireEvent.click(await tick());
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Confirm' })).toBeNull());
    expect(put).toHaveBeenCalledTimes(1);
  });

  it('a refused round trip says why, once', async () => {
    open(`${SETTINGS}?error=oidc_failed`);
    expect(await (await section()).findByText('Single sign-on did not complete. Try again.')).toBeTruthy();
    await focused('ai-title');
    await waitFor(() => expect(screen.getByTestId('where').textContent).toBe(SETTINGS));
  });
});
