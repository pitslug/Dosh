import type { KeyboardEvent } from 'react';
import { leftToSplitText, type LineForm } from '../../register/entry';
import type { ListSection } from '../../register/lists';
import type { LineField } from '../../register/logic';
import type { RegisterLayout } from '../../register/columns';
import { EntryCombo } from './EntryCombo';

export type { LineField };

/**
 * A split's lines beneath the add or edit row, as in the mock-up: each line's boxes under the row's own (owner, 2 December
 * 2026), its Category under Category, its note under Note, Out and In under Out and In, the Payee cell empty, and Remove;
 * then a closing row with Add line under the lines' Category boxes, and what is left to split under Out and In. The row's
 * buttons follow on a line of their own (`EntryRow`), so Tab runs row, lines, Add line, Save. Every row is `tr.editing`, which the no-running-total rule
 * leaves whole. Each line's boxes carry its key (`data-line` on Category, `data-line-memo`, `data-line-out`,
 * `data-line-in`) so the row can move the focus to them; the line a refusal is about (`invalidLine`) is marked and
 * pointed at the alert (`problemId`).
 */
export function SplitLines({ lines, sections, left, invalidLine, problemId, onLine, onChooseLine, onTakeLine, onAdd, onRemove, onKeyDown, readOnly, layout = 'account' }: {
  lines: LineForm[]; sections: (q: string | null) => ListSection[]; left: number | null; invalidLine?: number; problemId?: string;
  onLine: (index: number, field: LineField, value: string) => void; onChooseLine: (index: number, value: string) => void; onTakeLine?: (index: number, value: string) => void; onAdd: () => void; onRemove: (index: number) => void;
  onKeyDown: (e: KeyboardEvent) => void;
  /** The row is being saved. */
  readOnly?: boolean;
  /** All accounts: an Account column after Date, and no running total. */
  layout?: RegisterLayout;
}) {
  const all = layout === 'all';
  const last = all ? 1 : 2;
  return (
    <>
      {lines.map((l, i) => {
        const n = i + 1;
        const field = (k: LineField) => ({ readOnly, value: l[k], onChange: (e: { target: { value: string } }) => onLine(i, k, e.target.value) });
        const invalid = invalidLine === i;
        return (
          <tr key={l.key} className="editing split cur" onKeyDown={onKeyDown}>
            <td></td><td className="mk"></td><td></td><td></td>{all && <td></td>}
            <td>
              <EntryCombo placeholder="Category" aria-label={`Category, line ${n}`} data-line={l.key} listLabel="Categories" minWidth={300} readOnly={readOnly}
                value={l.category} onType={(v) => onLine(i, 'category', v)} onChoose={(v) => onChooseLine(i, v)} onTake={onTakeLine && ((v) => onTakeLine(i, v))} sections={sections}
                aria-invalid={invalid ? true : undefined} aria-describedby={invalid ? problemId : undefined} />
            </td>
            <td className="hide-s"><input type="text" className="ring" placeholder="Note" aria-label={`Note, line ${n}`} data-line-memo={l.key} {...field('memo')} /></td>
            <td><input type="text" className="ring" placeholder="0.00" aria-label={`Amount out, line ${n}`} inputMode="decimal" data-line-out={l.key} {...field('out')} /></td>
            <td><input type="text" className="ring" placeholder="0.00" aria-label={`Amount in, line ${n}`} inputMode="decimal" data-line-in={l.key} {...field('in')} /></td>
            <td colSpan={last}><button type="button" className="btn ghost" aria-label={`Remove line ${n}`} onClick={() => onRemove(i)}>Remove</button></td>
          </tr>
        );
      })}
      <tr className="editing split cur" onKeyDown={onKeyDown}>
        <td></td><td className="mk"></td><td></td><td></td>{all && <td></td>}
        <td>
          <button type="button" className="btn ghost" data-add-line onClick={onAdd}>Add line</button>
        </td>
        <td className="hide-s"></td>
        <td colSpan={2} className="still"><small>{leftToSplitText(left)}</small></td>
        <td colSpan={last}></td>
      </tr>
    </>
  );
}
