import { useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { api } from '../api';
import type { Me } from '../api/types';
import { keys, useAuthConfig } from '../queries';
import { useToast } from '../ui/Toast';
import { FreshProof, settingsReturnUrl, useFreshSignIn } from './FreshSignIn';

/**
 * The one place "Connect single sign-on" starts. The server is moving this to
 * POST /auth/oidc/link/start returning { url }; that is what this sends, and the
 * browser then goes to the address it returns.
 */
async function connectSingleSignOn(currentPassword: string | undefined, returnUrl: string): Promise<string> {
  const { url } = await api.startOidcLink({ ...(currentPassword ? { currentPassword } : {}), returnUrl });
  return url;
}

/** Every user's own sign-in: whether single sign-on is connected, and connecting or disconnecting it. */
export function MySignIn({ me }: { me: Me }) {
  const { data: config } = useAuthConfig();
  // /auth/me does not say yet whether the account is connected; an administrator can read it from the people list.
  const { data: users } = useQuery({ queryKey: keys.users, queryFn: () => api.listUsers(), enabled: me.isAdmin && me.hasOidc === undefined });
  const listed = users?.find((u) => u.id === me.id);
  const connected = me.hasOidc ?? listed?.hasOidc;
  const hasPassword = me.hasPassword ?? listed?.hasPassword;
  const fresh = useFreshSignIn();
  const [action, setAction] = useState<'connect' | 'disconnect' | null>(null);
  const qc = useQueryClient();
  const toast = useToast();

  async function connect(withPassword = false) {
    setAction('connect');
    const url = await fresh.run((pw) => connectSingleSignOn(pw, settingsReturnUrl('me')), withPassword);
    if (url) window.location.assign(url);
  }
  async function disconnect(withPassword = false) {
    setAction('disconnect');
    const done = await fresh.run((pw) => api.unlinkOidc(pw ? { currentPassword: pw } : {}).then(() => true), withPassword);
    if (done) {
      toast('Single sign-on disconnected');
      setAction(null);
      // The server re-issued this session and ended the others: check it again.
      await Promise.all([qc.invalidateQueries({ queryKey: keys.me }), qc.invalidateQueries({ queryKey: keys.users })]);
    }
  }

  if (config && !config.oidcEnabled) {
    return <p className="note">Single sign-on is not set up on this server, so there is nothing to connect.</p>;
  }
  return (
    <>
      <p>
        {connected === true && <>Your account is connected to single sign-on. You can sign in with the {config?.oidcLabel ?? 'single sign-on'} button.</>}
        {connected === false && <>Your account is not connected to single sign-on.</>}
        {connected === undefined && <>Connect your account to sign in with the {config?.oidcLabel ?? 'single sign-on'} button, or disconnect it.</>}
      </p>
      {hasPassword === false && <p className="note">You have no password here, so single sign-on is your only way in and cannot be disconnected.</p>}
      <div className="btnrow">
        {connected !== true && <button type="button" className="btn blue" disabled={fresh.busy} onClick={() => void connect()}>Connect single sign-on</button>}
        {connected !== false && <button type="button" className="btn ghost" disabled={fresh.busy} onClick={() => void disconnect()}>Disconnect</button>}
      </div>
      <FreshProof fresh={fresh} idPrefix="mine" tab="me"
        onRetry={() => void (action === 'disconnect' ? disconnect(true) : connect(true))} />
    </>
  );
}
