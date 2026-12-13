import { useEffect, useRef } from 'react';
import { Seg } from '../../ui/Seg';
import { RANGES, type RegisterView } from './useRegisterView';

/** The floating Filter window. Changes apply straight away. */
export function FilterPanel({ view, onChange, onClose, columnsChanged, onResetColumns }: {
  view: RegisterView; onChange: (patch: Partial<RegisterView>) => void; onClose: () => void;
  /** Column widths are the budget's, not this account's view: Reset columns is offered only while one differs. */
  columnsChanged: boolean; onResetColumns: () => void;
}) {
  const ref = useRef<HTMLDivElement>(null);
  const close = useRef(onClose);
  useEffect(() => { close.current = onClose; });

  useEffect(() => {
    ref.current?.querySelector<HTMLElement>('button[aria-pressed="true"], button')?.focus();
    // A click anywhere outside the window and its button closes it.
    const outside = (e: MouseEvent) => {
      if (e.target instanceof Node && !ref.current?.parentElement?.contains(e.target)) close.current();
    };
    document.addEventListener('mousedown', outside);
    return () => document.removeEventListener('mousedown', outside);
  }, []);

  function setMonth(which: 'from' | 'to', value: string) {
    if (!value) return;
    const patch: Partial<RegisterView> = { [which]: value, range: 'custom' };
    const other = which === 'from' ? view.to : view.from;
    if ((which === 'from' && value > other) || (which === 'to' && value < other)) patch[which === 'from' ? 'to' : 'from'] = value;
    onChange(patch);
  }

  const box = (k: 'showRec' | 'showRun' | 'showNote', label: string) => (
    <label><input type="checkbox" checked={view[k]} onChange={(e) => onChange({ [k]: e.target.checked })} /> {label}</label>
  );

  return (
    <div className="viewpanel" role="dialog" aria-label="Filter transactions" ref={ref}
      onKeyDown={(e) => { if (e.key === 'Escape') { e.stopPropagation(); onClose(); } }}>
      <Seg label="Dates" options={RANGES} value={view.range} onChange={(range) => onChange({ range })} />
      <div className="vrow">
        <label>From <input type="month" value={view.from} onChange={(e) => setMonth('from', e.target.value)} /></label>
        <label>To <input type="month" value={view.to} onChange={(e) => setMonth('to', e.target.value)} /></label>
      </div>
      <div className="vrow">
        <span role="group" aria-label="Show" style={{ display: 'inline-flex', flexWrap: 'wrap', gap: '8px 20px', alignItems: 'center' }}>
          <span aria-hidden="true">Show</span>
          {box('showRec', 'Reconciled')}
          {box('showRun', 'Running total')}
          {box('showNote', 'Notes')}
        </span>
        <button type="button" className="btn ghost" disabled={!columnsChanged} onClick={onResetColumns}>Reset columns</button>
        <button type="button" className="btn ghost" style={{ marginLeft: 'auto' }} onClick={onClose}>Close</button>
      </div>
    </div>
  );
}
