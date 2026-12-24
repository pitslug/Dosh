import { useRef } from 'react';
import { ApiError } from '../../api';
import type { SignInProof } from '../../api/types';
import { useToast } from '../../ui/Toast';
import { useFreshSignIn } from '../../shell/FreshSignIn';

type Send<T> = (proof?: SignInProof) => Promise<T>;

/**
 * A request the server may refuse for want of a fresh sign-in (SPEC 4.1a). `act` sends it; if the server asks for
 * proof, the request is held here, in memory only, until FreshProof's Confirm resends it (`retry`) or Cancel drops
 * it (`drop`). Any password inside the held request goes with it.
 */
export function useGuarded() {
  const fresh = useFreshSignIn();
  const pending = useRef<{ send: Send<unknown>; done: (v: unknown) => void; refused?: (e: unknown) => void } | null>(null);
  // Raised by `drop`: an answer to a request sent before the drop opens no proof box, since nothing is held to resend.
  const generation = useRef(0);

  async function send<T>(s: Send<T>, done: (v: T) => void, withProof: boolean, refused?: (e: unknown) => void): Promise<boolean> {
    const sentAt = generation.current;
    const r = await fresh.run(async (proof) => ({ v: await s(proof) }), withProof, (e) => {
      const askedForProof = e instanceof ApiError && e.status === 403 && !!e.freshSignIn;
      if (!askedForProof) pending.current = null;
      else if (sentAt !== generation.current) fresh.reset();
      refused?.(e);
    });
    if (!r) return false;
    pending.current = null;
    done(r.v);
    return true;
  }
  /** Sends `s`; `done` runs with its result; `refused` sees any refusal, the server's error included. */
  function act<T>(s: Send<T>, done: (v: T) => void, refused?: (e: unknown) => void): Promise<boolean> {
    pending.current = { send: s as Send<unknown>, done: done as (v: unknown) => void, refused };
    return send(s, done, false, refused);
  }
  async function retry(): Promise<boolean> {
    const p = pending.current;
    return p ? send(p.send, p.done, true, p.refused) : false;
  }
  /** Forget the held request and close the proof box. Call it as soon as the form the request came from is edited or cancelled, so Confirm only ever resends what the form shows. */
  function drop() { generation.current += 1; pending.current = null; fresh.reset(); }
  /** Whether a request is being held for a fresh sign-in (for tests and callers that need to know). */
  const holding = () => pending.current !== null;
  return { fresh, act, retry, drop, holding };
}

/** Copies text, or selects the box or the list it is shown in and says how to copy it by hand. */
export function useCopy() {
  const toast = useToast();
  return async (text: string, shownIn: string, what: string) => {
    try {
      await navigator.clipboard.writeText(text);
      toast(`${what} copied`);
    } catch {
      const el = document.getElementById(shownIn);
      if (el instanceof HTMLInputElement) { el.focus(); el.select(); } else if (el) window.getSelection()?.selectAllChildren(el);
      toast('Could not copy here. It is selected: press Ctrl+C.');
    }
  };
}
