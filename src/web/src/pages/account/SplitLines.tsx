import type { KeyboardEvent, ReactNode } from 'react';
import { stillToAssignText, type EntryOption, type LineForm } from '../../register/entry';

export type LineField = 'category' | 'memo' | 'out' | 'in';

/**
 * A split's lines beneath the add or edit row, as in the mock-up: each line's category in the Payee column, its
 * note, Out and In, and Remove; then a closing row with Add line, what is still to assign, and the row's buttons
 * (`actions`), so Tab runs row, lines, Add line, Save. Each line's Category box carries `data-line` (its key) so
 * the row can move the focus to it.
 */
export function SplitLines({ lines, lineOptions, listId, left, onLine, onAdd, onRemove, onKeyDown, actions }: {
  lines: LineForm[]; lineOptions: EntryOption[]; listId: string; left: number | null;
  onLine: (index: number, field: LineField, value: string) => void; onAdd: () => void; onRemove: (index: number) => void;
  onKeyDown: (e: KeyboardEvent) => void; actions: ReactNode;
}) {
  return (
    <>
      {lines.map((l, i) => {
        const n = i + 1;
        const field = (k: LineField) => ({ value: l[k], onChange: (e: { target: { value: string } }) => onLine(i, k, e.target.value) });
        return (
          <tr key={l.key} className="editing split" onKeyDown={onKeyDown}>
            <td></td><td></td>
            <td><input type="text" list={listId} autoComplete="off" placeholder="Category" aria-label={`Category, line ${n}`} data-line={l.key} {...field('category')} /></td>
            <td></td>
            <td className="hide-s"><input type="text" placeholder="Note" aria-label={`Note, line ${n}`} {...field('memo')} /></td>
            <td><input type="text" placeholder="0.00" aria-label={`Amount out, line ${n}`} inputMode="decimal" {...field('out')} /></td>
            <td><input type="text" placeholder="0.00" aria-label={`Amount in, line ${n}`} inputMode="decimal" {...field('in')} /></td>
            <td colSpan={2}><button type="button" className="btn ghost" aria-label={`Remove line ${n}`} onClick={() => onRemove(i)}>Remove</button></td>
          </tr>
        );
      })}
      <tr className="editing split" onKeyDown={onKeyDown}>
        <td></td><td></td>
        <td>
          <button type="button" className="btn ghost" data-add-line onClick={onAdd}>Add line</button>
          <datalist id={listId}>{lineOptions.map((o) => <option key={o.label} value={o.label} />)}</datalist>
        </td>
        <td><small>{stillToAssignText(left)}</small></td>
        <td className="hide-s"></td><td></td><td></td>
        <td colSpan={2}>{actions}</td>
      </tr>
    </>
  );
}
