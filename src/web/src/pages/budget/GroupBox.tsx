import { useRef } from 'react';
import type { BudgetGroup } from '../../api/types';
import { groupHideWords, type GroupHideAsk } from '../../budget/logic';
import { GROUP_TEXT, HIDE_TEXT } from '../../labels';
import { AnchoredBox } from '../../ui/AnchoredBox';

/**
 * The open group panel: which group, what is typed, the server's refusal (under the box, or in the question), and its step:
 * the name box, or Hide's question. What the question asks is never held: it is judged on every render from the newest read.
 */
export interface GroupPanelState { id: string; draft: string; err: string; step: 'name' | 'ask'; focusHide: boolean }
type PanelState = GroupPanelState;

/** The box itself, in the move box's frame under the group's heading; the focus stays inside while it is open. */
export function GroupBox({ group, state, ask, anchor, nameButton, onDraft, onOk, onCancel, onBack, onHide, onReturn, onDelete }: {
  group: BudgetGroup; state: PanelState; ask: GroupHideAsk | null; anchor: HTMLElement; nameButton: () => HTMLElement | null;
  onDraft: (draft: string) => void; onOk: () => void; onCancel: (keepFocus?: boolean) => void; onBack: () => void;
  onHide: () => void; onReturn: () => void; onDelete: () => void;
}) {
  const input = useRef<HTMLInputElement>(null);
  const hide = useRef<HTMLButtonElement>(null);
  const first = useRef<HTMLButtonElement>(null);
  const shows = group.categories.some((c) => !c.isHidden);
  const mayDelete = group.categories.length === 0 && group.systemKind === null;

  const frame = {
    at: anchor.querySelector('td') ?? anchor, inset: 16, className: 'name-box group-box', ownButton: nameButton,
    onEscape: () => { if (state.step === 'ask') onBack(); else onCancel(); }, onAway: () => onCancel(true),
    focusFirst: () => {
      if (state.step === 'ask') first.current?.focus();
      else if (state.focusHide && hide.current) hide.current.focus();
      else { input.current?.focus(); input.current?.select(); }
    },
  };

  if (state.step === 'ask' && ask && ask.kind !== 'now') {
    const words = groupHideWords(group.name, ask);
    return (
      <AnchoredBox {...frame} labelledBy="gp-t" describedBy="gp-q">
        <h2 id="gp-t">{HIDE_TEXT.title(group.name)}</h2>
        <p className="sub" id="gp-q">{words.main}</p>
        {words.later && <p className="sub">{words.later}</p>}
        {state.err && <p className="sub renameerr" role="alert">{state.err}</p>}
        <div className="btnrow">
          {ask.kind === 'return' && (
            <button ref={first} type="button" className="btn" onClick={(e) => { if (e.detail > 1) return; onReturn(); }}>{HIDE_TEXT.go}</button>
          )}
          <button ref={ask.kind === 'return' ? undefined : first} type="button" className="btn ghost" onClick={onBack}>Cancel</button>
        </div>
      </AnchoredBox>
    );
  }

  return (
    <AnchoredBox {...frame} label={GROUP_TEXT.panelLabel(group.name)}>
      <label htmlFor="gp-name">{GROUP_TEXT.nameLabel}</label>
      <input ref={input} id="gp-name" value={state.draft} autoComplete="off"
        aria-invalid={state.err ? true : undefined} aria-describedby={state.err ? 'gp-err' : undefined}
        onChange={(e) => onDraft(e.target.value)}
        onKeyDown={(e) => { if (e.key === 'Enter') { e.preventDefault(); if (!e.repeat) onOk(); } }} />
      {state.err && <span className="renameerr" id="gp-err" role="alert">{state.err}</span>}
      <div className="btnrow">
        <button type="button" className="btn" onClick={onOk}>OK</button>
        <button type="button" className="btn ghost" onClick={() => onCancel()}>Cancel</button>
        {shows && <button ref={hide} type="button" className="btn ghost end" onClick={(e) => { if (e.detail > 1) return; onHide(); }}>Hide</button>}
        {mayDelete && <button type="button" className={'btn ghost' + (shows ? '' : ' end')} onClick={(e) => { if (e.detail > 1) return; onDelete(); }}>Delete</button>}
      </div>
    </AnchoredBox>
  );
}
