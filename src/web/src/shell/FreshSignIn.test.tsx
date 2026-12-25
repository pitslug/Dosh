import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { ApiError } from '../api/api';
import type { SignInProof } from '../api/types';

const reauthUrl = vi.hoisted(() => vi.fn((returnUrl: string) => `/api/auth/oidc/reauth/start?returnUrl=${encodeURIComponent(returnUrl)}`));
vi.mock('../api', async (importOriginal) => {
  const real = await importOriginal<typeof import('../api')>();
  return { ...real, useFixtures: false, api: { oidcReauthUrl: reauthUrl } };
});

const { FreshProof, useFreshSignIn } = await import('./FreshSignIn');

function Harness({ send, beforeLeave }: { send: (proof?: SignInProof) => Promise<string>; beforeLeave?: () => void }) {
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
    const send = vi.fn((proof?: SignInProof) => (proof ? Promise.resolve('ok') : Promise.reject(new ApiError(403, 'Enter your current password.', 'password'))));
    render(<Harness send={send} />);
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    const box = await screen.findByLabelText('Your current password');
    fireEvent.change(box, { target: { value: 'right' } });
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));
    await waitFor(() => expect(send).toHaveBeenCalledTimes(2));
    expect(send.mock.calls[1]).toEqual([{ password: 'right' }]);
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

  const codeBox = () => screen.findByLabelText('Code from your authenticator app') as Promise<HTMLInputElement>;
  const WRONG = 'That code is not right. Codes change every 30 seconds and work once.';

  it('asks for the code alone when the server asks for it: Confirm sends it, the sixth digit does not (SPEC 4.45)', async () => {
    const send = vi.fn((proof?: SignInProof) => (proof ? Promise.resolve('ok') : Promise.reject(new ApiError(403, 'Enter the code.', 'code'))));
    render(<Harness send={send} />);
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    const box = await codeBox();
    expect(document.activeElement).toBe(box);
    expect(screen.queryByLabelText('Your current password')).toBeNull();
    expect((screen.getByRole('button', { name: 'Confirm' }) as HTMLButtonElement).disabled).toBe(true);
    fireEvent.change(box, { target: { value: '123 456' } });
    expect(send).toHaveBeenCalledTimes(1);
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));
    await waitFor(() => expect(screen.queryByLabelText('Code from your authenticator app')).toBeNull());
    expect(send.mock.calls).toEqual([[undefined], [{ code: '123456' }]]);
  });

  it('a wrong code keeps the box, empties and marks it, and takes the focus back; typing takes the mark off', async () => {
    const send = vi.fn((proof?: SignInProof) => Promise.reject(proof ? new ApiError(403, WRONG, 'code', 'second_factor_wrong') : new ApiError(403, 'Enter the code.', 'code')));
    render(<Harness send={send} />);
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    fireEvent.change(await codeBox(), { target: { value: '000000' } });
    screen.getByRole('button', { name: 'Confirm' }).focus();
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));
    expect(await screen.findByText(new RegExp(WRONG.slice(0, 20)))).toBeTruthy();
    const box = await codeBox();
    expect(box.value).toBe('');
    expect(box.getAttribute('aria-invalid')).toBe('true');
    expect(document.getElementById(box.getAttribute('aria-describedby') ?? '')?.textContent).toContain(WRONG);
    await waitFor(() => expect(document.activeElement).toBe(box));
    fireEvent.change(box, { target: { value: '1' } });
    expect(box.getAttribute('aria-invalid')).toBeNull();
  });

  it.each([
    ['too many wrong codes', new ApiError(429, 'Too many. Use a backup code.', null, 'second_factor_tries')],
    ['lost keys', new ApiError(403, 'Lost keys. Use a backup code.', 'code', 'second_factor_unreadable')],
  ])('%s: the question stays open with the words in it, and a backup code finishes what was held', async (_, refusal) => {
    const send = vi.fn((proof?: SignInProof) => (proof?.code?.startsWith('abcd') ? Promise.resolve('ok') : Promise.reject(proof ? refusal : new ApiError(403, 'Enter the code.', 'code'))));
    render(<Harness send={send} />);
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    fireEvent.change(await codeBox(), { target: { value: '123456' } });
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));
    expect(await screen.findByText(new RegExp(refusal.message))).toBeTruthy();
    const box = await codeBox();
    expect(box.value).toBe('');
    expect(box.getAttribute('aria-invalid')).toBe('true');
    fireEvent.click(screen.getByRole('button', { name: 'Use a backup code' }));
    fireEvent.change(screen.getByLabelText('Backup code'), { target: { value: 'abcd-efgh-jkmn-pqrs' } });
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));
    await waitFor(() => expect(screen.queryByLabelText('Backup code')).toBeNull());
    expect(send).toHaveBeenLastCalledWith({ code: 'abcd-efgh-jkmn-pqrs' });
  });

  it('after a wrong code beside a password, both are asked for again, from the first box', async () => {
    const send = vi.fn((proof?: SignInProof) => Promise.reject(new ApiError(403, proof ? WRONG : 'Both.', 'password_and_code', proof ? 'second_factor_wrong' : null)));
    render(<Harness send={send} />);
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    fireEvent.change(await screen.findByLabelText('Your current password'), { target: { value: 'right' } });
    fireEvent.change(await codeBox(), { target: { value: '000000' } });
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));
    await screen.findByText(new RegExp(WRONG.slice(0, 20)));
    await waitFor(() => expect(document.activeElement).toBe(screen.getByLabelText('Your current password')));
    expect((await codeBox()).getAttribute('aria-invalid')).toBe('true');
  });

  it('asks for both together, and a backup code stands in for the code', async () => {
    const send = vi.fn((proof?: SignInProof) => (proof ? Promise.resolve('ok') : Promise.reject(new ApiError(403, 'Enter both.', 'password_and_code'))));
    render(<Harness send={send} />);
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    const pw = await screen.findByLabelText('Your current password');
    expect(document.activeElement).toBe(pw);
    fireEvent.change(pw, { target: { value: 'right' } });
    fireEvent.click(screen.getByRole('button', { name: 'Use a backup code' }));
    const box = screen.getByLabelText('Backup code') as HTMLInputElement;
    await waitFor(() => expect(document.activeElement).toBe(box));
    expect((pw as HTMLInputElement).value).toBe('right');
    expect((screen.getByRole('button', { name: 'Confirm' }) as HTMLButtonElement).disabled).toBe(true);
    fireEvent.change(box, { target: { value: 'abcd-efgh-jkmn-pqrs' } });
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));
    await waitFor(() => expect(send).toHaveBeenLastCalledWith({ password: 'right', code: 'abcd-efgh-jkmn-pqrs' }));
  });

  it.each(['the code box', 'its link'])('Escape on %s closes the question and sends nothing', async (where) => {
    const send = vi.fn(() => Promise.reject(new ApiError(403, 'Enter the code.', 'code')));
    render(<Harness send={send} />);
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    const box = await codeBox();
    fireEvent.keyDown(where === 'its link' ? screen.getByRole('button', { name: 'Use a backup code' }) : box, { key: 'Escape' });
    expect(screen.queryByLabelText('Code from your authenticator app')).toBeNull();
    expect(send).toHaveBeenCalledTimes(1);
  });
});
