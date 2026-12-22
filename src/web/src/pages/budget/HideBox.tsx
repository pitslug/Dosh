import { useEffect, useId, useRef } from 'react';
import { hideWords, type HideAsk } from '../../budget/logic';
import { HIDE_TEXT } from '../../labels';
import { AnchoredBox } from '../../ui/AnchoredBox';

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
  /** Its hide is on its way. */
  sending: boolean;
  /** A refusal of this question's hide, in the server's words: part of the question's own state, so it goes with it. */
  error: string;
  ask: Exclude<HideAsk, { kind: 'now' }>;
  anchor: HTMLElement;
  onClose: (keepFocus?: boolean) => void;
  onReturn: () => Promise<string | null>;
  onCover: () => void;
}) {
  const id = useId();
  const buttons = useRef<HTMLDivElement>(null);
  // Two clicks before a render both see the box open; this ref sees the first. Cleared again by a refusal.
  const pressed = useRef(false);

  // A newer read can change what is asked (an overspent answer has no Return button). Only when the focused button went
  // with it (the focus fell to the page) does the focus move to the box's first button.
  useEffect(() => {
    const el = buttons.current, now = document.activeElement;
    if (el && (!now || now === document.body || !now.isConnected)) el.querySelector<HTMLElement>('button')?.focus();
  }, [ask.kind]);

  async function go() {
    if (pressed.current) return;
    pressed.current = true;
    const refused = await onReturn();
    if (refused) pressed.current = false;
  }

  const words = hideWords(name, ask);
  return (
    <AnchoredBox at={anchor.querySelector<HTMLElement>('td.name, :scope > span') ?? anchor} className="hide-box name-box" labelledBy={`${id}-t`} describedBy={`${id}-q`}
      focusFirst={() => buttons.current?.querySelector('button')?.focus()} onEscape={onClose} onAway={() => { if (!sending) onClose(true); }}>
      <h2 id={`${id}-t`}>{HIDE_TEXT.title(name)}</h2>
      <p className="sub" id={`${id}-q`}>{words.main}</p>
      {words.later && <p className="sub">{words.later}</p>}
      {error && <p className="move-err" role="alert">{error}</p>}
      <div className="btnrow" ref={buttons}>
        {ask.kind === 'return' && (
          <button type="button" className="btn" aria-disabled={sending || undefined} onClick={(e) => { if (e.detail > 1) return; void go(); }}>{HIDE_TEXT.go}</button>
        )}
        {ask.kind === 'overspent' && <button type="button" className="btn" onClick={onCover}>{HIDE_TEXT.cover}</button>}
        <button type="button" className="btn ghost" onClick={() => onClose()}>Cancel</button>
      </div>
    </AnchoredBox>
  );
}
