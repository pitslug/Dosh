import { useEffect, useId, useLayoutEffect, useRef, useState, type KeyboardEvent } from 'react';
import { createPortal } from 'react-dom';
import type { HideAsk } from '../../budget/logic';
import { HIDE_TEXT } from '../../labels';
import { formatMoney } from '../../money';

/** A held Enter or Space never sends or opens anything; stopping its default also stops the click. */
function holdRepeat(e: KeyboardEvent<HTMLElement>) {
  if (e.repeat && (e.key === 'Enter' || e.key === ' ')) { e.preventDefault(); e.stopPropagation(); }
}

/**
 * Hide's question on the budget page (owner, 3 December 2026; mockups/budget.html `hideBox`): a small box under the row,
 * as the move and Fund boxes are. A category that holds money: "Return and hide" (`onReturn`, which resolves to a
 * refusal's words, shown here, or null once done) or Cancel. An overspent one: Cover overspending (`onCover`, the move box
 * in Cover) or Cancel. A category holding line items with money: the words and Cancel. Escape or Cancel closes it with the
 * focus back on the row; a click elsewhere closes it and leaves the focus where that click put it.
 */
export function HideBox({ name, ask, anchor, onClose, onReturn, onCover }: {
  name: string;
  ask: Exclude<HideAsk, { kind: 'now' }>;
  anchor: HTMLElement;
  onClose: (keepFocus?: boolean) => void;
  onReturn: () => Promise<string | null>;
  onCover: () => void;
}) {
  const id = useId();
  const box = useRef<HTMLDivElement>(null);
  const [error, setError] = useState('');
  // Two clicks before a render both see the box open; this ref sees the first. Cleared again by a refusal.
  const sending = useRef(false);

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

  useEffect(() => {
    const down = (e: MouseEvent) => {
      if (box.current?.contains(e.target as Node)) return;
      onClose(true);
    };
    document.addEventListener('mousedown', down);
    return () => document.removeEventListener('mousedown', down);
  }, [onClose]);

  async function go() {
    if (sending.current) return;
    sending.current = true;
    setError('');
    const refused = await onReturn();
    if (refused) { sending.current = false; setError(refused); }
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

  const words = ask.kind === 'return' ? HIDE_TEXT.holds(name, formatMoney(ask.cents))
    : ask.kind === 'overspent' ? HIDE_TEXT.overspent(name, formatMoney(ask.cents)) : HIDE_TEXT.items(name);
  return createPortal(
    <div ref={box} className="move-box hide-box" role="dialog" aria-modal="true" aria-labelledby={`${id}-t`} aria-describedby={`${id}-q`}
      onKeyDown={onKeyDown} onKeyDownCapture={holdRepeat} style={{ visibility: 'hidden' }}>
      <h2 id={`${id}-t`}>{HIDE_TEXT.title(name)}</h2>
      <p className="sub" id={`${id}-q`}>{words}</p>
      {error && <p className="move-err" role="alert">{error}</p>}
      <div className="btnrow">
        {ask.kind === 'return' && (
          <button type="button" className="btn" onClick={(e) => { if (e.detail > 1) return; void go(); }}>{HIDE_TEXT.go}</button>
        )}
        {ask.kind === 'overspent' && <button type="button" className="btn" onClick={onCover}>{HIDE_TEXT.cover}</button>}
        <button type="button" className="btn ghost" onClick={() => onClose()}>Cancel</button>
      </div>
    </div>,
    document.body,
  );
}
