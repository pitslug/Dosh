import { useRef } from 'react';
import { HIDE_TEXT } from '../../labels';
import { AnchoredBox } from '../../ui/AnchoredBox';

/** The open name panel: which category, what is typed, the server's refusal, and whether Hide takes the focus when it opens. */
export interface NamePanelState { id: string; draft: string; err: string; focusHide: boolean }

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
  const input = useRef<HTMLInputElement>(null);
  const hide = useRef<HTMLButtonElement>(null);

  // The name box takes the focus, or Hide, coming back from its question.
  const focusFirst = () => {
    if (state.focusHide) hide.current?.focus();
    else { input.current?.focus(); input.current?.select(); }
  };

  return (
    <AnchoredBox at={anchor.querySelector<HTMLElement>('td.name, :scope > span') ?? anchor} inset={16} className="name-box" label={name}
      focusFirst={focusFirst} ownButton={nameButton} onEscape={onCancel} onAway={() => onCancel(true)}>
      <label htmlFor="np-name">Name</label>
      <input ref={input} id="np-name" value={state.draft} autoComplete="off"
        aria-invalid={state.err ? true : undefined} aria-describedby={state.err ? 'np-err' : undefined}
        onChange={(e) => onDraft(e.target.value)}
        onKeyDown={(e) => { if (e.key === 'Enter') { e.preventDefault(); if (!e.repeat) onOk(); } }} />
      {state.err && <span className="renameerr" id="np-err" role="alert">{state.err}</span>}
      <div className="btnrow">
        <button type="button" className="btn" onClick={onOk}>OK</button>
        <button type="button" className="btn ghost" onClick={() => onCancel()}>Cancel</button>
        <button ref={hide} type="button" className="btn ghost end" onClick={(e) => { if (e.detail > 1) return; onHide(); }}>Hide</button>
      </div>
      <p className="nplink"><a href="#" onClick={(e) => { e.preventDefault(); onEditCategories(); }}>{HIDE_TEXT.editCategories}</a></p>
    </AnchoredBox>
  );
}
