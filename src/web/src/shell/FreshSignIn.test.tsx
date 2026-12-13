import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { ApiError } from '../api/api';

const reauthUrl = vi.hoisted(() => vi.fn((returnUrl: string) => `/api/auth/oidc/reauth/start?returnUrl=${encodeURIComponent(returnUrl)}`));
vi.mock('../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../api')>();
  return { ...real, useFixtures: false, api: { oidcReauthUrl: reauthUrl } };
});

const { FreshProof, useFreshSignIn } = await import('./FreshSignIn');

function Harness({ send, beforeLeave }: { send: (pw?: string) => Promise<string>; beforeLeave?: () => void }) {
  const fresh = useFreshSignIn();
  return (
    <>
      <button type="button" onClick={() => void fresh.run(send)}>Save</button>
      <FreshProof fresh={fresh} idPrefix="t" section="sso" step="edit" onRetry={() => void fresh.run(send, true)} beforeLeave={beforeLeave} />
    </>
  );
}

afterEach(cleanup);

describe('confirming it is you', () => {
  it('resends with the password typed in the box, then empties it', async () => {
    const send = vi.fn((pw?: string) => (pw ? Promise.resolve('ok') : Promise.reject(new ApiError(403, 'Enter your current password.', 'password'))));
    render(<Harness send={send} />);
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    const box = await screen.findByLabelText('Your current password');
    fireEvent.change(box, { target: { value: 'right' } });
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));
    await waitFor(() => expect(send).toHaveBeenCalledTimes(2));
    expect(send.mock.calls[1]).toEqual(['right']);
    await waitFor(() => expect(screen.queryByLabelText('Your current password')).toBeNull());
  });

  it('keeps the draft before going to the provider, and comes back to the same section and step', async () => {
    const send = vi.fn(() => Promise.reject(new ApiError(403, 'Sign in again with single sign-on.', 'oidc')));
    const beforeLeave = vi.fn();
    render(<Harness send={send} beforeLeave={beforeLeave} />);
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    const confirm = await screen.findByRole('button', { name: 'Confirm with single sign-on' });
    // The server's message says what to do; the note adds only what happens next.
    expect(screen.getByText('You come back here afterwards.')).toBeTruthy();
    fireEvent.click(confirm);
    expect(beforeLeave).toHaveBeenCalledOnce();
    expect(reauthUrl).toHaveBeenCalledWith('/settings?section=sso&step=edit');
    expect(beforeLeave.mock.invocationCallOrder[0]).toBeLessThan(reauthUrl.mock.invocationCallOrder[0] ?? 0);
  });
});
