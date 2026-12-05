import { useEffect, useRef } from 'react';
import { useWindowClosing } from './BudgetWindows';

/**
 * What a box would send now. `pending` returns null when there is nothing to send: the box is closed, or still holds what
 * the server has.
 */
export interface SaveOnBlurRules<K extends string, A> {
  /** What the box for `key` holds now that differs from what the server has, or null. Asked again by every replay. */
  pending: (key: K) => string | null;
  /** Sends `value` for `key`; resolves on the server's yes. Called synchronously by `enter` and `leave`. */
  write: (key: K, value: string) => Promise<A>;
  /** The server said yes to `value`; `left` says whether leaving the box sent it (Enter did otherwise). */
  saved: (key: K, value: string, answer: A, left: boolean) => void;
  /** The server refused `value` (or the request was lost): leaving the box while it still holds it sends nothing again. */
  refused: (key: K, value: string, error: unknown) => void;
  /** Enter or leaving the box found nothing to send (`pending` gave null). */
  nothing?: (key: K, left: boolean) => void;
}

/** What one press came to. `busy`: a save for the key was on its way, so the press is queued behind it as a leave. */
export type SaveOutcome = 'nothing' | 'held' | 'busy' | 'saved' | 'refused';

export interface SaveOnBlur<K extends string> {
  /** Enter (or a choice in a list): sends what the box holds, even the value the server last refused. */
  enter: (key: K) => Promise<SaveOutcome>;
  /** Leaving the box: sends what it holds, unless the window is closing by Escape or it holds the value last refused. */
  leave: (key: K) => Promise<SaveOutcome>;
  /** A press that a save on its way would swallow: run now, or once that save is saved; dropped if it is refused. */
  after: (key: K, work: () => void) => void;
  /** Whether a save for `key` is on its way. */
  sending: (key: K) => boolean;
  /** Marks `value` as the name last refused for `key` (a refusal kept from before this box was drawn). */
  markRefused: (key: K, value: string) => void;
  /** Forgets the name last refused for `key`: its box is opened afresh. */
  forget: (key: K) => void;
}

interface Slot { sending: boolean; leaveQueued: boolean; work: (() => void) | null; refused: string | null }

/**
 * The one save-on-blur rule for every box in a window (AGENTS, Web windows): a box saves on Enter and on leaving it. One save
 * per key is on its way at a time. Enter or a leave while it is on its way is queued (as a leave, so the value just refused
 * is not sent again), and its replay asks the box open now what to send, so it never sends a value older than what the box
 * holds and a second press of the same value sends nothing; a press behind it (`after`) runs once it is saved and is
 * dropped if it is refused. Each key queues for itself, so another key's answer never drops or runs a key's queue. Queued
 * work belongs to the component: when it unmounts, nothing queued runs. The answer's own `saved` or `refused` still runs,
 * so a late refusal can mark its row.
 */
export function useSaveOnBlur<K extends string, A = unknown>(rules: SaveOnBlurRules<K, A>): SaveOnBlur<K> {
  const closing = useWindowClosing();
  const rulesRef = useRef(rules);
  rulesRef.current = rules;
  const slots = useRef(new Map<K, Slot>());
  const mounted = useRef(true);
  useEffect(() => {
    mounted.current = true;
    const all = slots.current;
    return () => {
      mounted.current = false;
      for (const s of all.values()) { s.leaveQueued = false; s.work = null; }
    };
  }, []);

  const slot = (key: K): Slot => {
    let s = slots.current.get(key);
    if (!s) { s = { sending: false, leaveQueued: false, work: null, refused: null }; slots.current.set(key, s); }
    return s;
  };

  /** After an answer: the queued leave first (it asks the box what to send now), then the press behind it. */
  const drain = (key: K) => {
    const s = slot(key);
    if (!mounted.current) { s.leaveQueued = false; s.work = null; return; }
    if (s.leaveQueued) {
      s.leaveQueued = false;
      void send(key, true);
      // A new save is on its way: the press waits behind that one too.
      if (s.sending) return;
    }
    const work = s.work;
    s.work = null;
    work?.();
  };

  // Everything up to `write` runs synchronously, so `sending` is true as soon as this returns its promise.
  async function send(key: K, left: boolean): Promise<SaveOutcome> {
    const s = slot(key);
    const r = rulesRef.current;
    if (s.sending) {
      s.leaveQueued = true;
      return 'busy';
    }
    const value = r.pending(key);
    if (value === null) { r.nothing?.(key, left); return 'nothing'; }
    if (left && value === s.refused) return 'held';
    s.sending = true;
    let answer: { ok: true; value: A } | { ok: false; error: unknown };
    try {
      answer = { ok: true, value: await r.write(key, value) };
    } catch (error) {
      answer = { ok: false, error };
    }
    s.sending = false;
    if (answer.ok) {
      s.refused = null;
      rulesRef.current.saved(key, value, answer.value, left);
    } else {
      s.refused = value;
      s.work = null;
      rulesRef.current.refused(key, value, answer.error);
    }
    const outcome: SaveOutcome = answer.ok ? 'saved' : 'refused';
    drain(key);
    return outcome;
  }

  return {
    enter: (key) => send(key, false),
    leave: (key) => (closing() ? Promise.resolve<SaveOutcome>('nothing') : send(key, true)),
    after: (key, work) => {
      const s = slot(key);
      if (s.sending) s.work = work; else work();
    },
    sending: (key) => slot(key).sending,
    markRefused: (key, value) => { slot(key).refused = value; },
    forget: (key) => { slot(key).refused = null; },
  };
}
