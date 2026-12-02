import { useLayoutEffect, useRef } from 'react';
import type { BudgetCategory } from '../../api/types';

/** Rename's box, open on one category: what is typed, the server's refusal, and whether the name starts selected. */
export interface Renaming { id: string; draft: string; err: string; select: boolean }

/**
 * Rename's box in place of a category's name (mockups/budget.html): Enter or leaving it saves, Escape puts the name back.
 * A refusal shows under it in the server's words and the box stays. Neither widens the column: the box has a percentage
 * width and the refusal none of its own (tokens-and-layout.css, `.rowrename`).
 */
export function RenameBox({ c, r, onDraft, onSave, onCancel }: { c: BudgetCategory; r: Renaming; onDraft: (v: string) => void; /** Saves; `byEnter` is false when the box was left, so the focus stays where the person put it. */
  onSave: (byEnter: boolean) => void; onCancel: () => void }) {
  const box = useRef<HTMLInputElement>(null);
  useLayoutEffect(() => {
    const el = box.current;
    if (!el) return;
    el.focus();
    if (r.select) el.select(); else el.setSelectionRange(el.value.length, el.value.length);
    // Once, as the box opens.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);
  return (
    <>
      <input ref={box} className="rowrename" value={r.draft} autoComplete="off" aria-label={`Name of ${c.name}. Enter saves, Escape puts it back.`}
        aria-invalid={r.err ? true : undefined} aria-describedby={r.err ? 'rn-err' : undefined}
        onChange={(e) => onDraft(e.target.value)}
        onClick={(e) => e.stopPropagation()}
        onKeyDown={(e) => {
          if (e.key === 'Enter') { e.preventDefault(); e.stopPropagation(); if (!e.repeat) onSave(true); }
          else if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); onCancel(); }
          else if (e.key === ' ') e.stopPropagation();
        }}
        onBlur={() => onSave(false)} />
      {r.err && <span className="renameerr" id="rn-err" role="alert">{r.err}</span>}
    </>
  );
}
