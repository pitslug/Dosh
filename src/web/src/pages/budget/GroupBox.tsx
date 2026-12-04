import { useEffect, useLayoutEffect, useRef, type KeyboardEvent } from 'react';
import { createPortal } from 'react-dom';
import type { BudgetGroup } from '../../api/types';
import { groupHideWords, type GroupHideAsk } from '../../budget/logic';
import { GROUP_TEXT, HIDE_TEXT } from '../../labels';

/**
 * The open group panel: which group, what is typed, the server's refusal (under the box, or in the question), and its step:
 * the name box, or Hide's question. What the question asks is never held: it is judged on every render from the newest read.
 */
export interface GroupPanelState { id: string; draft: string; err: string; step: 'name' | 'ask'; focusHide: boolean }
type PanelState = GroupPanelState;

/** A held Enter or Space never sends or opens anything; stopping its default also stops the click. */
function holdRepeat(e: KeyboardEvent<HTMLElement>) {
  if (e.repeat && (e.key === 'Enter' || e.key === ' ')) { e.preventDefault(); e.stopPropagation(); }
}
/** The box itself, in the move box's frame under the group's heading; the focus stays inside while it is open. */
export function GroupBox({ group, state, ask, anchor, nameButton, onDraft, onOk, onCancel, onBack, onHide, onReturn, onDelete }: {
  group: BudgetGroup; state: PanelState; ask: GroupHideAsk | null; anchor: HTMLElement; nameButton: () => HTMLElement | null;
  onDraft: (draft: string) => void; onOk: () => void; onCancel: (keepFocus?: boolean) => void; onBack: () => void;
  onHide: () => void; onReturn: () => void; onDelete: () => void;
}) {
  const box = useRef<HTMLDivElement>(null);
  const input = useRef<HTMLInputElement>(null);
  const hide = useRef<HTMLButtonElement>(null);
  const first = useRef<HTMLButtonElement>(null);
  const shows = group.categories.some((c) => !c.isHidden);
  const mayDelete = group.categories.length === 0 && group.systemKind === null;

  useLayoutEffect(() => {
    const el = box.current;
    if (!el) return;
    const r = (anchor.querySelector('td') ?? anchor).getBoundingClientRect(), b = el.getBoundingClientRect();
    const below = r.bottom + 6;
    el.style.top = `${below + b.height > window.innerHeight && r.top - 6 - b.height > 0 ? r.top - 6 - b.height : below}px`;
    el.style.left = `${Math.max(8, Math.min(r.left + 16, window.innerWidth - b.width - 8))}px`;
    el.style.visibility = 'visible';
    if (state.step === 'ask') first.current?.focus();
    else if (state.focusHide && hide.current) hide.current.focus();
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
    if (e.key === 'Escape') { e.preventDefault(); if (state.step === 'ask') onBack(); else onCancel(); return; }
    if (e.key !== 'Tab') return;
    const stops = Array.from(box.current?.querySelectorAll<HTMLElement>('input, button') ?? []);
    const firstStop = stops[0], last = stops[stops.length - 1];
    if (e.shiftKey && document.activeElement === firstStop) { e.preventDefault(); last?.focus(); }
    else if (!e.shiftKey && document.activeElement === last) { e.preventDefault(); firstStop?.focus(); }
  }

  if (state.step === 'ask' && ask && ask.kind !== 'now') {
    const words = groupHideWords(group.name, ask);
    return createPortal(
      <div ref={box} className="move-box name-box group-box" role="dialog" aria-modal="true" aria-labelledby="gp-t" aria-describedby="gp-q"
        onKeyDown={onKeyDown} onKeyDownCapture={holdRepeat} style={{ visibility: 'hidden' }}>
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
      </div>,
      document.body,
    );
  }

  return createPortal(
    <div ref={box} className="move-box name-box group-box" role="dialog" aria-modal="true" aria-label={GROUP_TEXT.panelLabel(group.name)}
      onKeyDown={onKeyDown} onKeyDownCapture={holdRepeat} style={{ visibility: 'hidden' }}>
      <label htmlFor="gp-name">{GROUP_TEXT.nameLabel}</label>
      <input ref={input} id="gp-name" value={state.draft} autoComplete="off"
        aria-invalid={state.err ? true : undefined} aria-describedby={state.err ? 'gp-err' : 'gp-hint'}
        onChange={(e) => onDraft(e.target.value)}
        onKeyDown={(e) => { if (e.key === 'Enter') { e.preventDefault(); if (!e.repeat) onOk(); } }} />
      {state.err ? <span className="renameerr" id="gp-err" role="alert">{state.err}</span> : <small className="hint" id="gp-hint">{HIDE_TEXT.nameHint}</small>}
      <div className="btnrow">
        <button type="button" className="btn" onClick={onOk}>OK</button>
        <button type="button" className="btn ghost" onClick={() => onCancel()}>Cancel</button>
        {shows && <button ref={hide} type="button" className="btn ghost end" onClick={(e) => { if (e.detail > 1) return; onHide(); }}>Hide</button>}
        {mayDelete && <button type="button" className={'btn ghost' + (shows ? '' : ' end')} onClick={(e) => { if (e.detail > 1) return; onDelete(); }}>Delete</button>}
      </div>
    </div>,
    document.body,
  );
}
