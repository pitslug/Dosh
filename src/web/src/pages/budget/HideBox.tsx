import { useEffect, useId, useLayoutEffect, useRef, type KeyboardEvent } from 'react';
import { createPortal } from 'react-dom';
import { hideWords, type HideAsk } from '../../budget/logic';
import { HIDE_TEXT } from '../../labels';

/** A held Enter or Space never sends or opens anything; stopping its default also stops the click. */
function holdRepeat(e: KeyboardEvent<HTMLElement>) {
  if (e.repeat && (e.key === 'Enter' || e.key === ' ')) { e.preventDefault(); e.stopPropagation(); }
}

/**
 * Hide's question on the budget page (owner, 3 and 4 December 2026; mockups/hidden.html): a small box under the row, as the
 * move and Fund boxes are. A category that holds money, or has anything allocated later: "Return to Unallocated, then hide"
 * (`onReturn`, which resolves to a refusal's words, shown here as `error`, or null once done) or Cancel. An overspent one:
 * Cover overspending (`onCover`, the move box in Cover) or Cancel. A category holding line items with money: the words and
 * Cancel. Escape or Cancel calls `onClose` (the row menu then puts the focus back on the row, or goes back to the name panel
 * the question came from); a click elsewhere closes it and leaves the focus where that click put it. While its hide is on
 * its way (`sending`) the button reads busy and a click elsewhere leaves it open; Escape and Cancel still close it (the row
 * menu says the hide is still on its way, and it completes). When what it asks changes kind (a newer read) and the focused
 * button went with it, the focus goes to its first button; focus the person put elsewhere stays.
 */
export function HideBox({ name, ask, error, sending, anchor, onClose, onReturn, onCover }: {
  name: string;
  /** Its Return and hide is on its way. */
  sending: boolean;
  /** A refusal of this question's Return and hide, in the server's words: part of the question's own state, so it goes with it. */
  error: string;
  ask: Exclude<HideAsk, { kind: 'now' }>;
  anchor: HTMLElement;
  onClose: (keepFocus?: boolean) => void;
  onReturn: () => Promise<string | null>;
  onCover: () => void;
}) {
  const id = useId();
  const box = useRef<HTMLDivElement>(null);
  // Two clicks before a render both see the box open; this ref sees the first. Cleared again by a refusal.
  const pressed = useRef(false);

  // Under the row's name, kept on screen; placed before it is shown, then its first button takes the focus.
  useLayoutEffect(() => {
    const el = box.current;
    if (!el) return;
    const r = (anchor.querySelector('td.name, :scope > span') ?? anchor).getBoundingClientRect(), b = el.getBoundingClientRect();
    const below = r.bottom + 6;
    el.style.top = `${below + b.height > window.innerHeight && r.top - 6 - b.height > 0 ? r.top - 6 - b.height : below}px`;
    el.style.left = `${Math.max(8, Math.min(r.left, window.innerWidth - b.width - 8))}px`;
    el.style.visibility = 'visible';
    el.querySelector<HTMLElement>('button')?.focus();
  }, [anchor]);

  const sendingNow = useRef(sending);
  sendingNow.current = sending;
  useEffect(() => {
    const down = (e: MouseEvent) => {
      if (box.current?.contains(e.target as Node) || sendingNow.current) return;
      onClose(true);
    };
    document.addEventListener('mousedown', down);
    return () => document.removeEventListener('mousedown', down);
  }, [onClose]);

  // A newer read can change what is asked (an overspent answer has no Return button). Only when the focused button went
  // with it (the focus fell to the page) does the focus move to the box's first button.
  useEffect(() => {
    const el = box.current, now = document.activeElement;
    if (el && (!now || now === document.body || !now.isConnected)) el.querySelector<HTMLElement>('button')?.focus();
  }, [ask.kind]);

  async function go() {
    if (pressed.current) return;
    pressed.current = true;
    const refused = await onReturn();
    if (refused) pressed.current = false;
  }

  function onKeyDown(e: KeyboardEvent<HTMLDivElement>) {
    e.stopPropagation();
    if (e.key === 'Escape') { e.preventDefault(); onClose(); return; }
    if (e.key !== 'Tab') return;
    const stops = Array.from(box.current?.querySelectorAll<HTMLElement>('button') ?? []);
    const first = stops[0], last = stops[stops.length - 1];
    if (e.shiftKey && document.activeElement === first) { e.preventDefault(); last?.focus(); }
    else if (!e.shiftKey && document.activeElement === last) { e.preventDefault(); first?.focus(); }
  }

  const words = hideWords(name, ask);
  return createPortal(
    <div ref={box} className="move-box hide-box name-box" role="dialog" aria-modal="true" aria-labelledby={`${id}-t`} aria-describedby={`${id}-q`}
      onKeyDown={onKeyDown} onKeyDownCapture={holdRepeat} style={{ visibility: 'hidden' }}>
      <h2 id={`${id}-t`}>{HIDE_TEXT.title(name)}</h2>
      <p className="sub" id={`${id}-q`}>{words.main}</p>
      {words.later && <p className="sub">{words.later}</p>}
      {error && <p className="move-err" role="alert">{error}</p>}
      <div className="btnrow">
        {ask.kind === 'return' && (
          <button type="button" className="btn" aria-disabled={sending || undefined} onClick={(e) => { if (e.detail > 1) return; void go(); }}>{HIDE_TEXT.go}</button>
        )}
        {ask.kind === 'overspent' && <button type="button" className="btn" onClick={onCover}>{HIDE_TEXT.cover}</button>}
        <button type="button" className="btn ghost" onClick={() => onClose()}>Cancel</button>
      </div>
    </div>,
    document.body,
  );
}
