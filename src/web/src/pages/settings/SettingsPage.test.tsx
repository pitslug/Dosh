import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { Api } from '../../api/api';

// The page runs against the invented server, fresh for each test.
const server = vi.hoisted(() => ({ api: null as unknown as Api }));
vi.mock('../../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../../api')>();
  const api = new Proxy({}, { get: (_t, key: string) => (server.api as unknown as Record<string, unknown>)[key] }) as Api;
  return { ...real, useFixtures: false, api };
});

const { createFixtureApi } = await import('../../api/fixtures');
const { ToastProvider } = await import('../../ui/Toast');
const { UndoProvider } = await import('../../shell/UndoProvider');
const { SettingsPage } = await import('./SettingsPage');
const { FIXTURE_TODAY } = await import('../../api/fixtures/seed');
const { ApiError } = await import('../../api');

function open(url: string) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <ToastProvider><UndoProvider>
        <MemoryRouter initialEntries={[url]}>
          <Routes>
            <Route path="/settings" element={<SettingsPage />} />
            <Route path="/login" element={<p>Sign-in page</p>} />
          </Routes>
        </MemoryRouter>
      </UndoProvider></ToastProvider>
    </QueryClientProvider>,
  );
  return qc;
}
const panel = () => within(document.getElementById('ppanel') as HTMLElement);
const type = (el: HTMLElement, value: string) => fireEvent.change(el, { target: { value } });

beforeEach(() => {
  sessionStorage.clear();
  server.api = createFixtureApi({ signedIn: true, viewer: 'admin' });
});
afterEach(cleanup);

describe('settings page', () => {
  it('signs out everywhere from your own account: one request, then the sign-in page, and the session is gone (SPEC 4.1d)', async () => {
    const everywhere = vi.spyOn(server.api, 'logoutEverywhere');
    open('/settings?section=people');
    expect(await screen.findByText('Signs you out on every device, this one included.')).toBeTruthy();
    const button = panel().getByRole('button', { name: 'Sign out everywhere' });
    act(() => { fireEvent.click(button); fireEvent.click(button); }); // a double click posts once
    expect(await screen.findByText('Sign-in page')).toBeTruthy();
    expect(everywhere).toHaveBeenCalledTimes(1);
    await expect(server.api.getMe()).rejects.toMatchObject({ status: 401 });
  });

  it('notes beside Last signed in that a session lasts at most 90 days', async () => {
    open('/settings?section=people');
    expect(await screen.findByRole('columnheader', { name: /^Last signed in.*a session lasts at most 90 days$/ })).toBeTruthy();
  });

  it('shows the day each person last used the app beside Last signed in, in the table, and the panel names only the username', async () => {
    // Jordan last used the app two days before the fixtures' day; the words are built here, not by the code under test.
    const [y = 0, m = 1, d = 1] = FIXTURE_TODAY.split('-').map(Number);
    const twoDaysBefore = new Date(Date.UTC(y, m - 1, d - 2));
    const months = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
    const shown = `${twoDaysBefore.getUTCDate()} ${months[twoDaysBefore.getUTCMonth()]} ${twoDaysBefore.getUTCFullYear()}`;
    open('/settings?section=people');
    expect(await screen.findByRole('columnheader', { name: 'Last used' })).toBeTruthy();
    const headers = screen.getAllByRole('columnheader').map((h) => h.textContent ?? '');
    expect(headers.findIndex((h) => h.startsWith('Last used'))).toBe(headers.findIndex((h) => h.startsWith('Last signed in')) + 1);
    const jordanRow = (await screen.findByRole('button', { name: 'Jordan' })).closest('tr') as HTMLElement;
    expect(within(jordanRow).getByText(shown)).toBeTruthy();
    fireEvent.click(within(jordanRow).getByRole('button', { name: 'Jordan' }));
    expect(await panel().findByRole('heading', { name: /^Jordan/ })).toBeTruthy();
    expect(panel().getByText('jordan', { selector: '.ptitle small' })).toBeTruthy();
    expect(panel().queryByText(/Last used:|Last signed in:/)).toBeNull();
  });

  it('keeps your own last sign-in under your name, so a sign-in you did not make shows, and nothing else there', async () => {
    open('/settings?section=people');
    await screen.findByRole('button', { name: 'Jordan' });
    const sub = panel().getByText(/^alex\. Last signed in: .+\.$/, { selector: '.ptitle small' });
    expect(sub.textContent).not.toMatch(/Signs in with|Last used/);
  });

  it('names every control: the section list and each person’s row button, with the selected one marked', async () => {
    open('/settings?section=people');
    expect(await screen.findByRole('button', { name: /^Budget/ })).toBeTruthy();
    expect(screen.getByRole('button', { name: /^Users/ }).getAttribute('aria-current')).toBe('page');
    expect(screen.getByRole('button', { name: /^Single sign-on/ })).toBeTruthy();
    const jordan = await screen.findByRole('button', { name: 'Jordan' });
    expect(screen.getByRole('button', { name: 'Alex' }).getAttribute('aria-current')).toBe('true');
    fireEvent.click(jordan);
    expect(jordan.getAttribute('aria-current')).toBe('true');
    expect(await panel().findByText('Has connected Single sign-on.')).toBeTruthy();
  });

  it('shows an invite link only straight after it is made, and forgets it once another row is selected', async () => {
    open('/settings?section=people');
    fireEvent.click(await screen.findByRole('button', { name: '+ Add a user' }));
    type(screen.getByLabelText('Their name'), 'Robin');
    fireEvent.click(screen.getByRole('button', { name: 'Create invite link' }));
    type(await screen.findByLabelText('Your current password'), 'right');
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));
    const link = (await screen.findByLabelText('Invite link for Robin')) as HTMLInputElement;
    expect(link.value).toMatch(/\/join#[A-Za-z0-9_-]{20,}$/);
    // The warning that matters comes first, and stays on screen.
    expect(panel().getByText(/^Shown only now: copy it before you leave\. Works once, expires .+\. Anyone holding it can join as Robin\.$/)).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Alex' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Robin' }));
    expect(await panel().findByText('Shown once, when made. If it was lost, make a new link.')).toBeTruthy();
    expect(screen.queryByLabelText('Invite link for Robin')).toBeNull();
  });

  it('drops a new password held for proof when the reset form is cancelled, so Confirm cannot set it', async () => {
    const update = vi.spyOn(server.api, 'updateUser');
    open('/settings?section=people');
    fireEvent.click(await screen.findByRole('button', { name: 'Jordan' }));
    fireEvent.click(await panel().findByRole('button', { name: 'Give them a password' }));
    type(panel().getByLabelText('New password for Jordan'), 'new-password-1');
    fireEvent.click(panel().getByRole('button', { name: 'Set password' }));
    expect(await panel().findByLabelText('Your current password')).toBeTruthy();
    const cancels = panel().getAllByRole('button', { name: 'Cancel' });
    fireEvent.click(cancels[0] as HTMLElement); // the reset form's own Cancel, not the proof box's
    expect(panel().queryByLabelText('Your current password')).toBeNull();
    expect(panel().queryByLabelText('New password for Jordan')).toBeNull();
    expect(update).toHaveBeenCalledTimes(1);
  });

  it('drops a held request when its form is edited: Confirm only ever sends what the form shows', async () => {
    const create = vi.spyOn(server.api, 'createInvite');
    open('/settings?section=people');
    fireEvent.click(await screen.findByRole('button', { name: '+ Add a user' }));
    type(screen.getByLabelText('Their name'), 'Robin');
    fireEvent.click(screen.getByRole('button', { name: 'Create invite link' }));
    expect(await screen.findByLabelText('Your current password')).toBeTruthy();
    type(screen.getByLabelText('Their name'), 'Robyn');
    expect(screen.queryByLabelText('Your current password')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Create invite link' }));
    type(await screen.findByLabelText('Your current password'), 'right');
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));
    expect(await screen.findByLabelText('Invite link for Robyn')).toBeTruthy();
    expect(create.mock.calls.map((c) => c[0].displayName)).toEqual(['Robin', 'Robyn', 'Robyn']);
  });

  it('sends the typed current password with your new one first, and the proof box’s on the resend', async () => {
    const update = vi.spyOn(server.api, 'updateMe');
    open('/settings?section=people');
    await screen.findByRole('button', { name: 'Alex' });
    fireEvent.click(await panel().findByRole('button', { name: 'Change password' }));
    type(panel().getByLabelText('Current password'), 'wrong');
    type(panel().getByLabelText('New password'), 'new-password-1');
    type(panel().getByLabelText('New password again'), 'new-password-1');
    fireEvent.click(panel().getByRole('button', { name: 'Change password' }));
    type(await panel().findByLabelText('Your current password'), 'right');
    fireEvent.click(panel().getByRole('button', { name: 'Confirm' }));
    await waitFor(() => expect(update).toHaveBeenCalledTimes(2));
    expect(update.mock.calls).toEqual([
      [{ password: 'new-password-1', currentPassword: 'wrong' }],
      [{ password: 'new-password-1', currentPassword: 'right' }],
    ]);
  });

  it('disables the last administrator’s Role box, described by why', async () => {
    open('/settings?section=people');
    await screen.findByRole('button', { name: 'Alex' });
    const box = (await panel().findByRole('combobox', { name: 'Role' })) as HTMLSelectElement;
    expect(box.disabled).toBe(true);
    expect(box.value).toBe('admin');
    const why = document.getElementById(box.getAttribute('aria-describedby') ?? '');
    expect(why?.textContent).toBe('You are the only administrator. Make someone else one first.');
    expect(panel().queryByRole('button', { name: 'Change role' })).toBeNull();
  });

  const PNG = new Uint8Array([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 0, 0, 0, 0x0d]);
  const choose = (input: HTMLElement, file: File) => fireEvent.change(input, { target: { files: [file] } });

  it('Button icon in step 1: offers only the four kinds, uploads the raw file, and previews it on a button like the real one', async () => {
    const upload = vi.spyOn(server.api, 'uploadSignInIcon');
    open('/settings?section=sso');
    const input = (await screen.findByLabelText('Choose an image')) as HTMLInputElement;
    expect(input.type).toBe('file');
    expect(input.accept).toBe('image/png,image/jpeg,image/webp,image/svg+xml,.png,.jpg,.jpeg,.webp,.svg');
    const group = within(screen.getByRole('group', { name: 'Button icon' }));
    expect(document.querySelector('.iconpick img')).toBeNull();
    // A misleading name and type: the kind comes from the bytes.
    const file = new File([PNG], 'icon.svg', { type: 'image/svg+xml' });
    choose(input, file);
    await waitFor(() => expect(document.querySelector('.iconpick .preview img')).toBeTruthy());
    expect(upload).toHaveBeenCalledWith(file);
    const img = document.querySelector('.iconpick .preview img') as HTMLImageElement;
    expect(img.getAttribute('src')).toMatch(/^data:image\/png;base64,/);
    expect(img.getAttribute('alt')).toBe('');
    expect(group.getByText('Single sign-on')).toBeTruthy(); // the preview carries the button's label
    expect(await screen.findByLabelText('Choose another image')).toBeTruthy();
    expect((await server.api.getAuthConfig()).oidcIconUrl).toBe(img.getAttribute('src'));
  });

  it('the wizard says once that nothing changes before step 2, and a locked step shows its own line', async () => {
    open('/settings?section=sso');
    expect(await screen.findByText('Let people sign in through your own identity provider. Nothing changes until step 2 is saved.')).toBeTruthy();
    expect(screen.queryByText(/Nothing is saved until step 2/)).toBeNull();
    await waitFor(() => expect(document.getElementById('step-2')?.textContent).toBe('Step 2. Test the connectionCheck this server can reach the provider'));
    expect(screen.queryByText(/Available after step/)).toBeNull();
    expect(screen.getByText('PNG, JPEG, WebP or SVG, up to 64 KB. Saved when chosen.')).toBeTruthy();
  });

  it('Button icon: a refused file shows the server’s own words and leaves no icon', async () => {
    open('/settings?section=sso');
    choose(await screen.findByLabelText('Choose an image'), new File(['just some notes'], 'notes.png', { type: 'image/png' }));
    expect((await screen.findByRole('alert')).textContent).toBe('Use a PNG, JPEG, WebP or SVG image.');
    expect(document.querySelector('.iconpick img')).toBeNull();
  });

  it('Button icon: Remove takes it away, and needs no fresh sign-in', async () => {
    open('/settings?section=sso');
    choose(await screen.findByLabelText('Choose an image'), new File([PNG], 'icon.png'));
    fireEvent.click(await screen.findByRole('button', { name: 'Remove' }));
    await waitFor(() => expect(document.querySelector('.iconpick img')).toBeNull());
    expect(screen.queryByLabelText('Your current password')).toBeNull();
    expect((await server.api.getAuthConfig()).oidcIconUrl).toBeNull();
  });

  it('Button icon appears in the summary once single sign-on is set up', async () => {
    sessionStorage.setItem('fixtures-sign-in-setup', 'environment');
    open('/settings?section=sso');
    expect(await screen.findByRole('button', { name: 'Test connection' })).toBeTruthy();
    choose(screen.getByLabelText('Choose an image'), new File(['<svg xmlns="http://www.w3.org/2000/svg"/>'], 'icon.txt'));
    await waitFor(() => expect(document.querySelector('.summary .iconpick .preview img')?.getAttribute('src')).toMatch(/^data:image\/svg\+xml;/));
  });

  it('shows the icon on your own Connect button', async () => {
    await server.api.uploadSignInIcon(new File([PNG], 'icon.png'));
    open('/settings?section=people');
    await screen.findByRole('button', { name: 'Alex' });
    const connect = await panel().findByRole('button', { name: 'Connect Single sign-on' });
    expect(connect.querySelector('img')?.getAttribute('src')).toMatch(/^data:image\/png;base64,/);
  });

  it('uses what a round trip brought back once: leaving the section and coming back opens it afresh', async () => {
    sessionStorage.setItem('fixtures-sign-in-setup', 'environment');
    open('/settings?section=sso&step=3&error=oidc_failed');
    expect(await screen.findByRole('heading', { name: /Step 3\. Connect your own account/ })).toBeTruthy();
    expect(screen.getByText(/Single sign-on did not complete/)).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: /^Users/ }));
    fireEvent.click(await screen.findByRole('button', { name: /^Single sign-on/ }));
    expect(await screen.findByRole('button', { name: 'Test connection' })).toBeTruthy();
    expect(screen.queryByRole('heading', { name: /Step 3/ })).toBeNull();
    expect(screen.queryByText(/Single sign-on did not complete/)).toBeNull();
  });
});

describe('budgets in Settings (SPEC 4.10)', () => {
  const card = (name: string) => screen.findByRole('article', { name });

  it('lists every budget with a link to its own Budget settings, and edits neither its weekday nor its name', async () => {
    const update = vi.spyOn(server.api.forBudget('b-trial'), 'updateSettings');
    open('/settings?section=budget');
    const household = await card('Household');
    const second = await card('Trying things out');
    expect(within(household).getByRole('link', { name: 'Budget settings for Household' }).getAttribute('href')).toBe('/b/b-home/settings');
    expect(within(second).getByRole('link', { name: 'Budget settings for Trying things out' }).getAttribute('href')).toBe('/b/b-trial/settings');
    expect(screen.queryByLabelText('Week counted by')).toBeNull();
    expect(screen.queryByRole('combobox')).toBeNull();
    expect(screen.queryByRole('button', { name: /^Rename/ })).toBeNull();
    expect(update).not.toHaveBeenCalled();
  });

  it('lets an administrator create a budget', async () => {
    const create = vi.spyOn(server.api, 'createBudget');
    open('/settings?section=budget');
    fireEvent.click(await screen.findByRole('button', { name: '+ New budget' }));
    type(screen.getByLabelText('Name'), 'Holiday house');
    fireEvent.click(screen.getByRole('button', { name: 'Create budget' }));
    expect(await card('Holiday house')).toBeTruthy();
    expect(create).toHaveBeenCalledWith('Holiday house');
    expect(await screen.findByText('Holiday house created. It is empty: add its accounts first.')).toBeTruthy();
  });

  it('starts a budget from another: Start from shows both ticks on, sends from, and words the toast from what was copied (SPEC 4.43)', async () => {
    const create = vi.spyOn(server.api, 'createBudget');
    open('/settings?section=budget');
    fireEvent.click(await screen.findByRole('button', { name: '+ New budget' }));
    type(screen.getByLabelText('Name'), 'Holiday house');
    const from = screen.getByLabelText('Start from') as HTMLSelectElement;
    expect(from.value).toBe('');
    expect(screen.getByText('No accounts, categories or transactions.')).toBeTruthy();
    expect(screen.queryByRole('checkbox')).toBeNull();
    await screen.findByRole('option', { name: 'Trying things out' });
    fireEvent.change(from, { target: { value: 'b-trial' } });
    expect(screen.getByText('No accounts, money or transactions come across.')).toBeTruthy();
    const cats = screen.getByRole('checkbox', { name: 'Its categories, needs and pays' }) as HTMLInputElement;
    const payees = screen.getByRole('checkbox', { name: 'Its payees and payee rules' }) as HTMLInputElement;
    expect([cats.checked, payees.checked]).toEqual([true, true]);
    fireEvent.click(screen.getByRole('button', { name: 'Create budget' }));
    expect(await card('Holiday house')).toBeTruthy();
    expect(create).toHaveBeenCalledWith('Holiday house', { budgetId: 'b-trial', categories: true, payees: true });
    expect(await screen.findByText("Holiday house created with Trying things out's categories and payees. Add its accounts next.")).toBeTruthy();
  });

  it('sends only the tick left on, and no from at all with both off or nothing chosen', async () => {
    const create = vi.spyOn(server.api, 'createBudget');
    open('/settings?section=budget');
    fireEvent.click(await screen.findByRole('button', { name: '+ New budget' }));
    type(screen.getByLabelText('Name'), 'Payees too');
    await screen.findByRole('option', { name: 'Household' });
    fireEvent.change(screen.getByLabelText('Start from'), { target: { value: 'b-home' } });
    fireEvent.click(screen.getByRole('checkbox', { name: 'Its categories, needs and pays' }));
    fireEvent.click(screen.getByRole('button', { name: 'Create budget' }));
    expect(await card('Payees too')).toBeTruthy();
    expect(create).toHaveBeenLastCalledWith('Payees too', { budgetId: 'b-home', categories: false, payees: true });
    expect(await screen.findByText("Payees too created with Household's payees. Add its accounts next.")).toBeTruthy();

    fireEvent.click(await screen.findByRole('button', { name: '+ New budget' }));
    type(screen.getByLabelText('Name'), 'Neither');
    await screen.findByRole('option', { name: 'Household' });
    fireEvent.change(screen.getByLabelText('Start from'), { target: { value: 'b-home' } });
    fireEvent.click(screen.getByRole('checkbox', { name: 'Its categories, needs and pays' }));
    fireEvent.click(screen.getByRole('checkbox', { name: 'Its payees and payee rules' }));
    fireEvent.click(screen.getByRole('button', { name: 'Create budget' }));
    expect(await card('Neither')).toBeTruthy();
    expect(create).toHaveBeenLastCalledWith('Neither');
  });

  it('says how many needs and pays could not be copied', async () => {
    const created = { id: 'b-new', name: 'Copied', weekCountWeekday: 'friday' as const, createdAt: '2026-12-10T00:00:00Z', canEdit: true,
      copied: { groups: 2, categories: 5, needs: 3, pays: 1, payees: 0, rules: 0, leftOut: 2 } };
    vi.spyOn(server.api, 'createBudget').mockResolvedValue(created);
    open('/settings?section=budget');
    fireEvent.click(await screen.findByRole('button', { name: '+ New budget' }));
    type(screen.getByLabelText('Name'), 'Copied');
    await screen.findByRole('option', { name: 'Household' });
    fireEvent.change(screen.getByLabelText('Start from'), { target: { value: 'b-home' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create budget' }));
    expect(await screen.findByText("Copied created with Household's categories. Add its accounts next. 2 couldn't be copied.")).toBeTruthy();
  });

  it('reads the budget list again after a name-taken refusal, since a lost answer may have made the budget', async () => {
    open('/settings?section=budget');
    await card('Household');
    const list = vi.spyOn(server.api, 'listBudgets');
    fireEvent.click(await screen.findByRole('button', { name: '+ New budget' }));
    type(screen.getByLabelText('Name'), 'household');
    await screen.findByRole('option', { name: 'Trying things out' });
    fireEvent.change(screen.getByLabelText('Start from'), { target: { value: 'b-trial' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create budget' }));
    expect(await screen.findByText('Another budget already has that name.')).toBeTruthy();
    await waitFor(() => expect(list).toHaveBeenCalled());
  });

  it('opens the create form for the budget menu’s New budget, and takes ?new=1 out of the address', async () => {
    let search = '';
    function Where() { search = useLocation().search; return null; }
    const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={qc}><ToastProvider><UndoProvider><MemoryRouter initialEntries={['/settings?section=budget&new=1']}>
        <Routes><Route path="/settings" element={<><SettingsPage /><Where /></>} /></Routes>
      </MemoryRouter></UndoProvider></ToastProvider></QueryClientProvider>,
    );
    expect(await screen.findByRole('heading', { name: 'New budget' })).toBeTruthy();
    await waitFor(() => expect(search).toBe('?section=budget'));
    expect(screen.queryByRole('button', { name: '+ New budget' })).toBeNull();
  });

  it('deletes a budget only with its name typed exactly and a fresh sign-in, and shows the server’s refusal otherwise', async () => {
    const remove = vi.spyOn(server.api, 'deleteBudget');
    open('/settings?section=budget');
    const second = await card('Trying things out');
    fireEvent.click(within(second).getByRole('button', { name: 'Delete Trying things out' }));
    const confirm = within(second).getByLabelText(/to confirm/);
    const go = within(second).getByRole('button', { name: 'Delete budget' });
    expect(go.hasAttribute('disabled')).toBe(true);
    type(confirm, 'trying things out');
    fireEvent.click(go);
    // The server checks the name, and its words are shown.
    expect((await within(second).findByRole('alert')).textContent).toContain('exactly as it is shown');
    type(confirm, 'Trying things out');
    fireEvent.click(go);
    type(await within(second).findByLabelText('Your current password'), 'right');
    fireEvent.click(within(second).getByRole('button', { name: 'Confirm' }));
    await waitFor(() => expect(screen.queryByRole('article', { name: 'Trying things out' })).toBeNull());
    expect(remove).toHaveBeenLastCalledWith('b-trial', { confirmName: 'Trying things out', currentPassword: 'right' });
    expect(await card('Household')).toBeTruthy();
  });

  it('drops a delete held for a fresh sign-in when the typed name changes', async () => {
    const remove = vi.spyOn(server.api, 'deleteBudget');
    open('/settings?section=budget');
    const second = await card('Trying things out');
    fireEvent.click(within(second).getByRole('button', { name: 'Delete Trying things out' }));
    type(within(second).getByLabelText(/to confirm/), 'Trying things out');
    fireEvent.click(within(second).getByRole('button', { name: 'Delete budget' }));
    expect(await within(second).findByLabelText('Your current password')).toBeTruthy();
    type(within(second).getByLabelText(/to confirm/), 'Trying things ou');
    expect(within(second).queryByLabelText('Your current password')).toBeNull();
    expect(remove).toHaveBeenCalledTimes(1);
  });

  it('has no Budgets section for a member, who has nothing to do there: Your account opens instead', async () => {
    server.api = createFixtureApi({ signedIn: true, viewer: 'member' });
    open('/settings?section=budget');
    expect(await screen.findByRole('heading', { name: 'Your account', level: 1 })).toBeTruthy();
    const sections = screen.getByRole('navigation', { name: 'Settings sections' });
    expect(within(sections).getAllByRole('button').map((b) => b.querySelector('span')?.textContent)).toEqual(['Your account']);
    expect(screen.queryByRole('article', { name: 'Household' })).toBeNull();
    expect(screen.queryByRole('button', { name: '+ New budget' })).toBeNull();
    expect(screen.queryByLabelText('Week counted by')).toBeNull();
  });
});

describe('the access to each budget (SPEC 4.10 and 4.39)', () => {
  const box = (group: HTMLElement, budget: string) => within(group).getByLabelText(budget) as HTMLSelectElement;
  const jordan = async () => {
    fireEvent.click(await screen.findByRole('button', { name: 'Jordan' }));
    return panel().findByRole('group', { name: 'Budgets Jordan can use' });
  };
  const save = () => fireEvent.click(panel().getByRole('button', { name: 'Save budgets' }));

  it('is a choice of No access, View only or Can edit for each budget, showing what is stored; choosing sends nothing', async () => {
    const set = vi.spyOn(server.api, 'setUserBudgets');
    open('/settings?section=people');
    const group = await jordan();
    expect([...box(group, 'Household').options].map((o) => o.textContent)).toEqual(['No access', 'View only', 'Can edit']);
    expect([box(group, 'Household').value, box(group, 'Trying things out').value]).toEqual(['edit', '']);
    expect((panel().getByRole('button', { name: 'Save budgets' }) as HTMLButtonElement).disabled).toBe(true);
    type(box(group, 'Household'), 'view');
    type(box(group, 'Trying things out'), 'edit');
    expect(set).not.toHaveBeenCalled();
    fireEvent.click(panel().getByRole('button', { name: 'Undo changes' }));
    expect([box(group, 'Household').value, box(group, 'Trying things out').value]).toEqual(['edit', '']);
    expect(set).not.toHaveBeenCalled();
  });

  it('asks for a fresh sign-in to give someone more, in words naming what they gain, and sends the whole choice', async () => {
    const set = vi.spyOn(server.api, 'setUserBudgets');
    open('/settings?section=people');
    const group = await jordan();
    type(box(group, 'Household'), 'view');
    type(box(group, 'Trying things out'), 'edit');
    save();
    const password = await panel().findByLabelText('Your current password');
    // What falls is not named.
    expect(panel().getByRole('alert').textContent).toBe('Confirm it is you. Jordan will be able to see and change everything in Trying things out. Enter your current password to make this change.');
    type(password, 'right');
    fireEvent.click(panel().getByRole('button', { name: 'Confirm' }));
    await waitFor(() => expect(set).toHaveBeenLastCalledWith('u2', {
      budgets: [{ budgetId: 'b-home', access: 'view' }, { budgetId: 'b-trial', access: 'edit' }], currentPassword: 'right',
    }));
    await waitFor(() => expect((panel().getByRole('button', { name: 'Save budgets' }) as HTMLButtonElement).disabled).toBe(true));
    // The proof box went with the focus in it: it goes to the first choice, once that can take it.
    await waitFor(() => expect(document.activeElement).toBe(box(panel().getByRole('group', { name: 'Budgets Jordan can use' }), 'Household')));
    expect(box(panel().getByRole('group', { name: 'Budgets Jordan can use' }), 'Household').value).toBe('view');
  });

  it('names a budget that goes from view only to can edit, and one given to view', async () => {
    open('/settings?section=people');
    fireEvent.click(await screen.findByRole('button', { name: 'Morgan' }));
    const group = await panel().findByRole('group', { name: 'Budgets Morgan can use' });
    type(box(group, 'Household'), 'edit');
    type(box(group, 'Trying things out'), 'view');
    save();
    await panel().findByLabelText('Your current password');
    expect(panel().getByRole('alert').textContent).toContain('Morgan will be able to see and change everything in Household, and see everything in Trying things out.');
  });

  it('reduces and takes away access with no fresh sign-in', async () => {
    const set = vi.spyOn(server.api, 'setUserBudgets');
    open('/settings?section=people');
    type(box(await jordan(), 'Household'), 'view');
    save();
    await waitFor(() => expect(set).toHaveBeenCalledWith('u2', { budgets: [{ budgetId: 'b-home', access: 'view' }] }));
    // Saved and drawn: the choice is what is stored, with nothing to undo.
    await screen.findByText("Jordan's budgets saved");
    await waitFor(() => expect(panel().queryByRole('button', { name: 'Undo changes' })).toBeNull());
    type(box(panel().getByRole('group', { name: 'Budgets Jordan can use' }), 'Household'), '');
    save();
    await waitFor(() => expect(set).toHaveBeenLastCalledWith('u2', { budgets: [] }));
    expect(panel().queryByLabelText('Your current password')).toBeNull();
    expect(set).toHaveBeenCalledTimes(2);
  });

  it('drops a held change when a choice changes, and locks the choices while one is on its way', async () => {
    const set = vi.spyOn(server.api, 'setUserBudgets');
    open('/settings?section=people');
    const group = await jordan();
    type(box(group, 'Trying things out'), 'edit');
    save();
    expect((group as HTMLFieldSetElement).disabled).toBe(true);
    expect(await panel().findByLabelText('Your current password')).toBeTruthy();
    expect((group as HTMLFieldSetElement).disabled).toBe(false);
    type(box(group, 'Household'), '');
    expect(panel().queryByLabelText('Your current password')).toBeNull();
    expect(set).toHaveBeenCalledTimes(1);
  });

  it('forgets the choice, and a change held for proof, when what is stored changes underneath it', async () => {
    const qc = open('/settings?section=people');
    const group = await jordan();
    type(box(group, 'Trying things out'), 'edit');
    save();
    await panel().findByLabelText('Your current password');
    act(() => { qc.setQueryData<{ id: string }[]>(['users'], (old) => old?.map((u) => (u.id === 'u2' ? { ...u, budgets: [{ budgetId: 'b-home', access: 'view' }] } : u))); });
    await waitFor(() => expect(box(panel().getByRole('group', { name: 'Budgets Jordan can use' }), 'Household').value).toBe('view'));
    expect(box(panel().getByRole('group', { name: 'Budgets Jordan can use' }), 'Trying things out').value).toBe('');
    expect(panel().queryByLabelText('Your current password')).toBeNull();
  });

  it('says each of a member’s own budgets with its access', async () => {
    server.api = createFixtureApi({ signedIn: true, viewer: 'member', giveAccess: (give) => give('b-trial', 'view') });
    open('/settings?section=people');
    expect(await screen.findByText('You can use Household (can edit), Trying things out (view only).')).toBeTruthy();
  });

  it('says your own panel, as an administrator, sees every budget', async () => {
    open('/settings?section=people');
    await screen.findByRole('button', { name: 'Jordan' });
    expect(await panel().findByText('Every budget, as an administrator.')).toBeTruthy();
    expect(panel().queryByRole('group', { name: /Budgets .* can use/ })).toBeNull();
  });

  it('says another administrator sees every budget, with no tick list', async () => {
    await server.api.updateUser('u2', { isAdmin: true, currentPassword: 'right' });
    open('/settings?section=people');
    fireEvent.click(await screen.findByRole('button', { name: 'Jordan' }));
    expect(await panel().findByText('Every budget, as an administrator.')).toBeTruthy();
    expect(panel().queryByText(/If they stop being one/)).toBeNull();
    expect(panel().queryByRole('group', { name: 'Budgets Jordan can use' })).toBeNull();
    expect(panel().queryByRole('button', { name: 'Save budgets' })).toBeNull();
  });

  it('after you stop being an administrator, reads your budgets again and drops every budget’s cached data', async () => {
    await server.api.updateUser('u2', { isAdmin: true, currentPassword: 'right' });
    const qc = open('/settings?section=people');
    qc.setQueryData(['b', 'b-trial', 'accounts'], []);
    qc.setQueryData(['b', 'b-home', 'budget', '2026-12', 'month', 'now'], {});
    await waitFor(() => expect(qc.getQueryData<{ id: string }[]>(['budgets'])?.map((b) => b.id)).toEqual(['b-home', 'b-trial']));
    fireEvent.change(await panel().findByRole('combobox', { name: 'Role' }), { target: { value: 'member' } });
    fireEvent.click(panel().getByRole('button', { name: 'Change role' }));
    // Alex, now a member, has been given no budget.
    await waitFor(() => expect(qc.getQueryData(['budgets'])).toEqual([]));
    // The focus does not fall to the page: it goes to the heading of the member's own panel, once that has drawn.
    await waitFor(() => expect(document.activeElement?.id).toBe('pp-title'));
    expect(document.activeElement?.closest('.ppanel.solo')).toBeTruthy();
    expect(qc.getQueryData(['b', 'b-trial', 'accounts'])).toBeUndefined();
    expect(qc.getQueryData(['b', 'b-home', 'budget', '2026-12', 'month', 'now'])).toBeUndefined();
  });

  it('sends the access chosen on the invite form with the invite, and lists it on the invited person', async () => {
    const create = vi.spyOn(server.api, 'createInvite');
    open('/settings?section=people');
    fireEvent.click(await screen.findByRole('button', { name: '+ Add a user' }));
    type(screen.getByLabelText('Their name'), 'Robin');
    const group = await screen.findByRole('group', { name: 'Budgets they can use' });
    type(box(group, 'Trying things out'), 'view');
    fireEvent.click(screen.getByRole('button', { name: 'Create invite link' }));
    type(await screen.findByLabelText('Your current password'), 'right');
    expect(screen.getByRole('alert').textContent).toContain('Robin will be able to see everything in Trying things out.');
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));
    await waitFor(() => expect(create).toHaveBeenLastCalledWith({ displayName: 'Robin', isAdmin: false, budgets: [{ budgetId: 'b-trial', access: 'view' }], currentPassword: 'right' }));
    expect(await panel().findByText('Trying things out (view only).')).toBeTruthy();
  });
});

describe('Users and Role (SPEC 4.1b)', () => {
  const role = () => panel().findByRole('combobox', { name: 'Role' }) as Promise<HTMLSelectElement>;
  const choose = (box: HTMLElement, value: 'admin' | 'member') => fireEvent.change(box, { target: { value } });
  const HINT = 'An administrator can add users and change sign-in, and sees every budget.';

  it('calls the section Users on screen, keeps its address word, and names the add form a user', async () => {
    open('/settings?section=people');
    expect(await screen.findByRole('heading', { name: 'Users', level: 1 })).toBeTruthy();
    expect(screen.getByRole('button', { name: /^Users/ }).getAttribute('aria-current')).toBe('page');
    expect(screen.getByText('Select a user to change their role or how they sign in.')).toBeTruthy();
    expect(screen.getByRole('table', { name: 'Users' })).toBeTruthy();
    expect(screen.getByRole('complementary', { name: 'Selected user' })).toBeTruthy();
    expect(screen.queryByText(/People/)).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: '+ Add a user' }));
    expect(await screen.findByRole('heading', { name: 'Add a user' })).toBeTruthy();
    expect(screen.getByRole('complementary', { name: 'Add a user' })).toBeTruthy();
    const pwMode = screen.getByLabelText(/Give them a username and temporary password/) as HTMLInputElement;
    await waitFor(() => expect(pwMode.disabled).toBe(false));
    fireEvent.click(pwMode);
    expect(screen.getByRole('button', { name: 'Add user' })).toBeTruthy();
  });

  it('links to Users from the single sign-on summary', async () => {
    sessionStorage.setItem('fixtures-sign-in-setup', 'environment');
    open('/settings?section=sso');
    fireEvent.click(await screen.findByRole('button', { name: 'See Users' }));
    expect(await screen.findByRole('heading', { name: 'Users', level: 1 })).toBeTruthy();
  });

  it('sends nothing when the Role box changes; Change role and Cancel appear only while the choice differs', async () => {
    const update = vi.spyOn(server.api, 'updateUser');
    open('/settings?section=people');
    fireEvent.click(await screen.findByRole('button', { name: 'Jordan' }));
    const box = await role();
    expect(box.value).toBe('member');
    expect([...box.options].map((o) => o.textContent)).toEqual(['Administrator', 'Member']);
    expect(panel().getByText(HINT)).toBeTruthy();
    expect(panel().queryByRole('button', { name: 'Change role' })).toBeNull();
    choose(box, 'admin');
    expect(panel().getByRole('button', { name: 'Change role' })).toBeTruthy();
    expect(panel().getByRole('button', { name: 'Cancel' })).toBeTruthy();
    choose(box, 'member');
    expect(panel().queryByRole('button', { name: 'Change role' })).toBeNull();
    expect(panel().queryByRole('button', { name: 'Cancel' })).toBeNull();
    expect(update).not.toHaveBeenCalled();
  });

  it('Cancel puts the stored role back and leaves the focus on the box', async () => {
    open('/settings?section=people');
    fireEvent.click(await screen.findByRole('button', { name: 'Jordan' }));
    const box = await role();
    choose(box, 'admin');
    fireEvent.click(panel().getByRole('button', { name: 'Cancel' }));
    expect(box.value).toBe('member');
    expect(document.activeElement).toBe(box);
    expect(panel().queryByRole('button', { name: 'Change role' })).toBeNull();
  });

  it('Change role makes someone an administrator with a fresh sign-in, then shows the stored role', async () => {
    const update = vi.spyOn(server.api, 'updateUser');
    open('/settings?section=people');
    fireEvent.click(await screen.findByRole('button', { name: 'Jordan' }));
    choose(await role(), 'admin');
    fireEvent.click(panel().getByRole('button', { name: 'Change role' }));
    type(await panel().findByLabelText('Your current password'), 'right');
    fireEvent.click(panel().getByRole('button', { name: 'Confirm' }));
    expect(await screen.findByText('Jordan is now an administrator')).toBeTruthy();
    expect(update.mock.calls).toEqual([['u2', { isAdmin: true }], ['u2', { isAdmin: true, currentPassword: 'right' }]]);
    await waitFor(() => expect(panel().getByText('Every budget, as an administrator.')).toBeTruthy());
    const box = await role();
    expect(box.value).toBe('admin');
    expect(panel().queryByRole('button', { name: 'Change role' })).toBeNull();
    expect(document.activeElement).toBe(box);
  });

  it('Change role makes an administrator a member, saying first that it cancels their invite links', async () => {
    await server.api.updateUser('u2', { isAdmin: true, currentPassword: 'right' });
    const update = vi.spyOn(server.api, 'updateUser');
    open('/settings?section=people');
    fireEvent.click(await screen.findByRole('button', { name: 'Jordan' }));
    const box = await role();
    expect(box.value).toBe('admin');
    choose(box, 'member');
    expect(panel().getByText('Making them a member also cancels any invite links they made.')).toBeTruthy();
    expect(panel().queryByText(HINT)).toBeNull();
    fireEvent.click(panel().getByRole('button', { name: 'Change role' }));
    expect(await screen.findByText('Jordan is no longer an administrator')).toBeTruthy();
    expect(update).toHaveBeenCalledWith('u2', { isAdmin: false });
    await waitFor(async () => expect((await role()).value).toBe('member'));
    expect(panel().queryByRole('button', { name: 'Change role' })).toBeNull();
  });

  it('drops a role change held for a fresh sign-in when the choice changes', async () => {
    const update = vi.spyOn(server.api, 'updateUser');
    open('/settings?section=people');
    fireEvent.click(await screen.findByRole('button', { name: 'Jordan' }));
    const box = await role();
    choose(box, 'admin');
    fireEvent.click(panel().getByRole('button', { name: 'Change role' }));
    expect(await panel().findByLabelText('Your current password')).toBeTruthy();
    choose(box, 'member');
    expect(panel().queryByLabelText('Your current password')).toBeNull();
    choose(box, 'admin');
    expect(panel().queryByLabelText('Your current password')).toBeNull();
    expect(update).toHaveBeenCalledTimes(1);
  });

  it('shows a member their own role in words, with no box', async () => {
    server.api = createFixtureApi({ signedIn: true, viewer: 'member' });
    open('/settings?section=people');
    expect(await screen.findByRole('heading', { name: 'Your account', level: 1 })).toBeTruthy();
    const row = (await panel().findByText('Role', { selector: '.lbl' })).closest('.prow') as HTMLElement;
    expect(within(row).getByText('Member.')).toBeTruthy();
    expect(panel().queryByRole('combobox')).toBeNull();
  });

  it('has a Role box on the Add form, Member first and chosen; Administrator sends isAdmin', async () => {
    const create = vi.spyOn(server.api, 'createInvite');
    open('/settings?section=people');
    fireEvent.click(await screen.findByRole('button', { name: '+ Add a user' }));
    const box = screen.getByLabelText('Role') as HTMLSelectElement;
    expect([...box.options].map((o) => o.textContent)).toEqual(['Member', 'Administrator']);
    expect(box.value).toBe('member');
    expect(screen.getByText(HINT)).toBeTruthy();
    expect(await screen.findByRole('group', { name: 'Budgets they can use' })).toBeTruthy();
    type(screen.getByLabelText('Their name'), 'Robin');
    choose(box, 'admin');
    expect(screen.getByText('Every budget, as an administrator.')).toBeTruthy();
    expect(screen.queryByRole('group', { name: 'Budgets they can use' })).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Create invite link' }));
    type(await screen.findByLabelText('Your current password'), 'right');
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));
    await waitFor(() => expect(create).toHaveBeenLastCalledWith({ displayName: 'Robin', isAdmin: true, budgets: [], currentPassword: 'right' }));
  });

  /** A promise the test releases, for an answer held in flight. */
  function hold() {
    let release = () => {};
    const gate = new Promise<void>((r) => { release = r; });
    return { gate, release: () => release() };
  }

  it('locks the Role box and Cancel while Change role is on its way', async () => {
    const h = hold();
    const real = server.api.updateUser.bind(server.api);
    vi.spyOn(server.api, 'updateUser').mockImplementationOnce(async (id, body) => { await h.gate; return real(id, body); });
    open('/settings?section=people');
    fireEvent.click(await screen.findByRole('button', { name: 'Jordan' }));
    const box = await role();
    choose(box, 'admin');
    fireEvent.click(panel().getByRole('button', { name: 'Change role' }));
    try {
      await waitFor(() => expect(box.disabled).toBe(true));
      expect((panel().getByRole('button', { name: 'Cancel' }) as HTMLButtonElement).disabled).toBe(true);
    } finally { h.release(); }
    expect(await panel().findByLabelText('Your current password')).toBeTruthy();
    expect(box.disabled).toBe(false);
  });

  it('opens no proof box for a request dropped while it was on its way (Display name)', async () => {
    const h = hold();
    const update = vi.spyOn(server.api, 'updateMe').mockImplementationOnce(async () => {
      await h.gate;
      throw new ApiError(403, 'Enter your current password to make this change.', 'password');
    });
    open('/settings?section=people');
    await screen.findByRole('button', { name: 'Jordan' });
    const name = panel().getByLabelText('Display name');
    type(name, 'Alexandra');
    fireEvent.click(within(name.closest('form') as HTMLElement).getByRole('button', { name: 'Save' }));
    try {
      await waitFor(() => expect(update).toHaveBeenCalledTimes(1));
      type(name, 'Alexis'); // drops the request on its way
    } finally { h.release(); }
    await waitFor(() => expect(update.mock.results[0]?.type).toBe('return'));
    await act(async () => { await update.mock.results[0]?.value.catch(() => undefined); });
    expect(panel().queryByLabelText('Your current password')).toBeNull();
  });

  it('a role choice drops only the role’s held request, not a password reset held in the same panel', async () => {
    const update = vi.spyOn(server.api, 'updateUser');
    open('/settings?section=people');
    fireEvent.click(await screen.findByRole('button', { name: 'Jordan' }));
    fireEvent.click(await panel().findByRole('button', { name: 'Give them a password' }));
    type(panel().getByLabelText('New password for Jordan'), 'new-password-1');
    fireEvent.click(panel().getByRole('button', { name: 'Set password' }));
    expect(await panel().findByLabelText('Your current password')).toBeTruthy();
    choose(await role(), 'admin');
    expect(panel().getByLabelText('Your current password')).toBeTruthy();
    type(panel().getByLabelText('Your current password'), 'right');
    fireEvent.click(panel().getByRole('button', { name: 'Confirm' }));
    await waitFor(() => expect(update).toHaveBeenLastCalledWith('u2', { password: 'new-password-1', currentPassword: 'right' }));
  });

  it('forgets a choice once the stored role changes underneath it', async () => {
    const qc = open('/settings?section=people');
    fireEvent.click(await screen.findByRole('button', { name: 'Jordan' }));
    const box = await role();
    choose(box, 'admin');
    expect(panel().getByRole('button', { name: 'Change role' })).toBeTruthy();
    const flip = (isAdmin: boolean) => act(() => {
      qc.setQueryData<{ id: string; isAdmin: boolean }[]>(['users'], (old) => old?.map((u) => (u.id === 'u2' ? { ...u, isAdmin } : u)));
    });
    // Each flip is drawn before the next (the cache tells its readers on a timer).
    flip(true);
    await panel().findByText('Every budget, as an administrator.');
    flip(false);
    await panel().findByRole('group', { name: 'Budgets Jordan can use' });
    expect(box.value).toBe('member');
    expect(panel().queryByRole('button', { name: 'Change role' })).toBeNull();
  });

  it('shows the new role as soon as the server says yes, before the list is read again', async () => {
    open('/settings?section=people');
    fireEvent.click(await screen.findByRole('button', { name: 'Jordan' }));
    const box = await role();
    vi.spyOn(server.api, 'listUsers').mockImplementation(() => new Promise(() => {})); // a refetch never lands
    choose(box, 'admin');
    fireEvent.click(panel().getByRole('button', { name: 'Change role' }));
    type(await panel().findByLabelText('Your current password'), 'right');
    fireEvent.click(panel().getByRole('button', { name: 'Confirm' }));
    expect(await screen.findByText('Jordan is now an administrator')).toBeTruthy();
    expect(box.value).toBe('admin');
    expect(panel().queryByRole('button', { name: 'Change role' })).toBeNull();
    expect(panel().getByText('Every budget, as an administrator.')).toBeTruthy();
  });

  it('the row’s Cancel drops a role change held for a fresh sign-in', async () => {
    const update = vi.spyOn(server.api, 'updateUser');
    open('/settings?section=people');
    fireEvent.click(await screen.findByRole('button', { name: 'Jordan' }));
    choose(await role(), 'admin');
    fireEvent.click(panel().getByRole('button', { name: 'Change role' }));
    expect(await panel().findByLabelText('Your current password')).toBeTruthy();
    fireEvent.click(panel().getAllByRole('button', { name: 'Cancel' })[0] as HTMLElement); // the row's, not the proof box's
    expect(panel().queryByLabelText('Your current password')).toBeNull();
    expect(panel().queryByRole('button', { name: 'Change role' })).toBeNull();
    expect(update).toHaveBeenCalledTimes(1);
  });

  it('stepping down yourself sends isAdmin false, and a refusal shows the server’s words on the Role row', async () => {
    await server.api.updateUser('u2', { isAdmin: true, currentPassword: 'right' });
    const update = vi.spyOn(server.api, 'updateUser');
    open('/settings?section=people');
    await screen.findByRole('button', { name: 'Jordan' });
    const box = await role();
    await waitFor(() => expect(box.disabled).toBe(false));
    // Jordan stops being an administrator elsewhere, so the server now refuses Alex's step-down.
    await server.api.updateUser('u2', { isAdmin: false });
    choose(box, 'member');
    fireEvent.click(panel().getByRole('button', { name: 'Change role' }));
    const row = box.closest('.prow') as HTMLElement;
    expect((await within(row).findByRole('alert')).textContent)
      .toBe('There must always be at least one enabled administrator. Make someone else an administrator first.');
    expect(update).toHaveBeenLastCalledWith('u1', { isAdmin: false });
  });

  /**
   * Releases a held answer as a real network answer arrives: with no event under way. jsdom keeps the last click as
   * `window.event`, which makes React commit at once; without it React commits later, as in a browser.
   */
  async function releaseWithNoEvent(release: () => void, until: () => unknown) {
    vi.stubGlobal('event', undefined);
    try {
      release();
      await waitFor(until);
      await act(async () => { await new Promise((r) => setTimeout(r, 20)); });
    } finally { vi.unstubAllGlobals(); }
  }

  it('after Change role the focus ends on the Role box, once it is enabled again (first send)', async () => {
    await server.api.updateUser('u2', { isAdmin: true, currentPassword: 'right' });
    const h = hold();
    const real = server.api.updateUser.bind(server.api);
    vi.spyOn(server.api, 'updateUser').mockImplementationOnce(async (id, body) => { await h.gate; return real(id, body); });
    open('/settings?section=people');
    fireEvent.click(await screen.findByRole('button', { name: 'Jordan' }));
    const box = await role();
    choose(box, 'member');
    const change = panel().getByRole('button', { name: 'Change role' });
    change.focus();
    fireEvent.click(change);
    await waitFor(() => expect(box.disabled).toBe(true));
    await releaseWithNoEvent(h.release, () => expect(screen.getByText('Jordan is no longer an administrator')).toBeTruthy());
    expect(box.disabled).toBe(false);
    expect(document.activeElement).toBe(box);
  });

  it('after Change role the focus ends on the Role box, once it is enabled again (resend after proof)', async () => {
    const h = hold();
    const real = server.api.updateUser.bind(server.api);
    const update = vi.spyOn(server.api, 'updateUser').mockImplementation(async (id, body) => {
      if (body.currentPassword) await h.gate;
      return real(id, body);
    });
    open('/settings?section=people');
    fireEvent.click(await screen.findByRole('button', { name: 'Jordan' }));
    const box = await role();
    choose(box, 'admin');
    fireEvent.click(panel().getByRole('button', { name: 'Change role' }));
    type(await panel().findByLabelText('Your current password'), 'right');
    fireEvent.click(panel().getByRole('button', { name: 'Confirm' }));
    await waitFor(() => expect(update).toHaveBeenCalledTimes(2));
    await releaseWithNoEvent(h.release, () => expect(screen.getByText('Jordan is now an administrator')).toBeTruthy());
    expect(box.disabled).toBe(false);
    expect(document.activeElement).toBe(box);
  });

  it('typing a new password does not swallow a Turn back on that is on its way', async () => {
    await server.api.updateUser('u2', { isDisabled: true });
    const h = hold();
    const real = server.api.updateUser.bind(server.api);
    vi.spyOn(server.api, 'updateUser').mockImplementationOnce(async (id, body) => { await h.gate; return real(id, body); });
    open('/settings?section=people');
    fireEvent.click(await screen.findByRole('button', { name: 'Jordan' }));
    fireEvent.click(await panel().findByRole('button', { name: 'Turn back on' }));
    fireEvent.click(panel().getByRole('button', { name: 'Give them a password' }));
    try {
      type(panel().getByLabelText('New password for Jordan'), 'new-password-1');
    } finally { h.release(); }
    type(await panel().findByLabelText('Your current password'), 'right');
    fireEvent.click(panel().getByRole('button', { name: 'Confirm' }));
    expect(await screen.findByText('Jordan turned back on')).toBeTruthy();
    expect((panel().getByLabelText('New password for Jordan') as HTMLInputElement).value).toBe('new-password-1');
  });

  it('drops a role change held for proof once the stored role changes, so Confirm cannot send it', async () => {
    const update = vi.spyOn(server.api, 'updateUser');
    const qc = open('/settings?section=people');
    fireEvent.click(await screen.findByRole('button', { name: 'Jordan' }));
    choose(await role(), 'admin');
    fireEvent.click(panel().getByRole('button', { name: 'Change role' }));
    expect(await panel().findByLabelText('Your current password')).toBeTruthy();
    act(() => {
      qc.setQueryData<{ id: string; isAdmin: boolean }[]>(['users'], (old) => old?.map((u) => (u.id === 'u2' ? { ...u, isAdmin: true } : u)));
    });
    await panel().findByText('Every budget, as an administrator.');
    expect(panel().queryByLabelText('Your current password')).toBeNull();
    expect(panel().queryByRole('button', { name: 'Confirm' })).toBeNull();
    expect(update).toHaveBeenCalledTimes(1);
  });
});
