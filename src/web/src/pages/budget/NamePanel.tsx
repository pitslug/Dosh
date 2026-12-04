import { useEffect, useLayoutEffect, useRef, type KeyboardEvent } from 'react';
import { createPortal } from 'react-dom';
import { HIDE_TEXT } from '../../labels';

/** The open name panel: which category, what is typed, the server's refusal, and whether Hide takes the focus when it opens. */
export interface NamePanelState { id: string; draft: string; err: string; focusHide: boolean }

/** A held Enter or Space never sends or opens anything; stopping its default also stops the click. */
function holdRepeat(e: KeyboardEvent<HTMLElement>) {
  if (e.repeat && (e.key === 'Enter' || e.key === ' ')) { e.preventDefault(); e.stopPropagation(); }
}

/**
 * The name panel (owner, 4 December 2026; mockups/hidden.html): opened from the selected row's name, a small box under the
 * row in the move box's frame. The name in a box, OK, Cancel, Hide, and a quiet "Edit categories…" link. OK or Enter saves a
 * rename (`onOk`); Escape or Cancel closes it (`onCancel`); Hide saves a typed name first, then asks (`onHide`); the link
 * opens the Categories window at the category (`onEditCategories`). A refusal shows under the box, which stays. A click
 * elsewhere closes it (the click on the name button itself is that button's, which toggles the panel). The focus stays
 * inside while it is open.
 */
export function NamePanel({ name, state, anchor, nameButton, onDraft, onOk, onCancel, onHide, onEditCategories }: {
  name: string;
  state: NamePanelState;
  /** The row the panel opens under. */
  anchor: HTMLElement;
  /** The name button that opened it: a press on it is its own (it toggles the panel). */
  nameButton: () => HTMLElement | null;
  onDraft: (draft: string) => void;
  onOk: () => void;
  /** `keepFocus`: a click elsewhere put the focus there. */
  onCancel: (keepFocus?: boolean) => void;
  onHide: () => void;
  onEditCategories: () => void;
}) {
  const box = useRef<HTMLDivElement>(null);
  const input = useRef<HTMLInputElement>(null);
  const hide = useRef<HTMLButtonElement>(null);

  // Under the row's name, kept on screen; placed before it is shown, then the name box (or Hide, coming back from its
  // question) takes the focus. Once, as it opens.
  useLayoutEffect(() => {
    const el = box.current;
    if (!el) return;
    const r = (anchor.querySelector('td.name, :scope > span') ?? anchor).getBoundingClientRect(), b = el.getBoundingClientRect();
    const below = r.bottom + 6;
    el.style.top = `${below + b.height > window.innerHeight && r.top - 6 - b.height > 0 ? r.top - 6 - b.height : below}px`;
    el.style.left = `${Math.max(8, Math.min(r.left + 16, window.innerWidth - b.width - 8))}px`;
    el.style.visibility = 'visible';
    if (state.focusHide) hide.current?.focus();
    else { input.current?.focus(); input.current?.select(); }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const cancelNow = useRef(onCancel);
  cancelNow.current = onCancel;
  useEffect(() => {
    const down = (e: MouseEvent) => {
      const t = e.target as Node;
      if (box.current?.contains(t) || nameButton()?.contains(t)) return;
      cancelNow.current(true);
    };
    document.addEventListener('mousedown', down);
    return () => document.removeEventListener('mousedown', down);
  }, [nameButton]);

  function onKeyDown(e: KeyboardEvent<HTMLDivElement>) {
    e.stopPropagation();
    if (e.key === 'Escape') { e.preventDefault(); onCancel(); return; }
    if (e.key !== 'Tab') return;
    const stops = Array.from(box.current?.querySelectorAll<HTMLElement>('input, button, a') ?? []);
    const first = stops[0], last = stops[stops.length - 1];
    if (e.shiftKey && document.activeElement === first) { e.preventDefault(); last?.focus(); }
    else if (!e.shiftKey && document.activeElement === last) { e.preventDefault(); first?.focus(); }
  }

  return createPortal(
    <div ref={box} className="move-box name-box" role="dialog" aria-modal="true" aria-label={name}
      onKeyDown={onKeyDown} onKeyDownCapture={holdRepeat} style={{ visibility: 'hidden' }}>
      <label htmlFor="np-name">Name</label>
      <input ref={input} id="np-name" value={state.draft} autoComplete="off"
        aria-invalid={state.err ? true : undefined} aria-describedby={state.err ? 'np-err' : 'np-hint'}
        onChange={(e) => onDraft(e.target.value)}
        onKeyDown={(e) => { if (e.key === 'Enter') { e.preventDefault(); if (!e.repeat) onOk(); } }} />
      {state.err ? <span className="renameerr" id="np-err" role="alert">{state.err}</span> : <small className="hint" id="np-hint">{HIDE_TEXT.nameHint}</small>}
      <div className="btnrow">
        <button type="button" className="btn" onClick={onOk}>OK</button>
        <button type="button" className="btn ghost" onClick={() => onCancel()}>Cancel</button>
        <button ref={hide} type="button" className="btn ghost end" onClick={(e) => { if (e.detail > 1) return; onHide(); }}>Hide</button>
      </div>
      <p className="nplink"><a href="#" onClick={(e) => { e.preventDefault(); onEditCategories(); }}>{HIDE_TEXT.editCategories}</a></p>
    </div>,
    document.body,
  );
}
