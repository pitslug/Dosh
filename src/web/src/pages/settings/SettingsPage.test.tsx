import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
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
const { SettingsPage } = await import('./SettingsPage');

function open(url: string) {
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <ToastProvider>
        <MemoryRouter initialEntries={[url]}>
          <Routes>
            <Route path="/settings" element={<SettingsPage />} />
            <Route path="/login" element={<p>Sign-in page</p>} />
          </Routes>
        </MemoryRouter>
      </ToastProvider>
    </QueryClientProvider>,
  );
}
const panel = () => within(document.getElementById('ppanel') as HTMLElement);
const type = (el: HTMLElement, value: string) => fireEvent.change(el, { target: { value } });

beforeEach(() => {
  sessionStorage.clear();
  server.api = createFixtureApi({ signedIn: true, viewer: 'admin' });
});
afterEach(cleanup);

describe('settings page', () => {
  it('names every control: the section list and each person’s row button, with the selected one marked', async () => {
    open('/settings?section=people');
    expect(await screen.findByRole('button', { name: /^Budget/ })).toBeTruthy();
    expect(screen.getByRole('button', { name: /^People/ }).getAttribute('aria-current')).toBe('page');
    expect(screen.getByRole('button', { name: /^Single sign-on/ })).toBeTruthy();
    const jordan = await screen.findByRole('button', { name: 'Jordan' });
    expect(screen.getByRole('button', { name: 'Alex' }).getAttribute('aria-current')).toBe('true');
    fireEvent.click(jordan);
    expect(jordan.getAttribute('aria-current')).toBe('true');
    expect(await panel().findByText('Has connected Single sign-on.')).toBeTruthy();
  });

  it('shows an invite link only straight after it is made, and forgets it once another row is selected', async () => {
    open('/settings?section=people');
    fireEvent.click(await screen.findByRole('button', { name: '+ Add a person' }));
    type(screen.getByLabelText('Their name'), 'Robin');
    fireEvent.click(screen.getByRole('button', { name: 'Create invite link' }));
    type(await screen.findByLabelText('Your current password'), 'right');
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));
    const link = (await screen.findByLabelText('Invite link for Robin')) as HTMLInputElement;
    expect(link.value).toMatch(/\/join#[A-Za-z0-9_-]{20,}$/);
    fireEvent.click(screen.getByRole('button', { name: 'Alex' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Robin' }));
    expect(await panel().findByText(/The link was shown once/)).toBeTruthy();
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
    fireEvent.click(await screen.findByRole('button', { name: '+ Add a person' }));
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

  it('leaves the last administrator’s buttons to the server, and shows its refusal', async () => {
    open('/settings?section=people');
    await screen.findByRole('button', { name: 'Alex' });
    const stepDown = await panel().findByRole('button', { name: 'Stop being an administrator' });
    expect((stepDown as HTMLButtonElement).disabled).toBe(false);
    expect(panel().getByText(/You are the only administrator/)).toBeTruthy();
    fireEvent.click(stepDown);
    expect((await panel().findByRole('alert')).textContent).toMatch(/at least one enabled administrator/);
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
    fireEvent.click(screen.getByRole('button', { name: /^People/ }));
    fireEvent.click(await screen.findByRole('button', { name: /^Single sign-on/ }));
    expect(await screen.findByRole('button', { name: 'Test connection' })).toBeTruthy();
    expect(screen.queryByRole('heading', { name: /Step 3/ })).toBeNull();
    expect(screen.queryByText(/Single sign-on did not complete/)).toBeNull();
  });
});
