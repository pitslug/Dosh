// Small pieces the four reports share, ported from mockups/reports.html.
import type { ReactNode } from 'react';
import { exact, REPORT_TEXT, wholeMoney } from './words';

/** A figure cell: whole dollars, the exact figure in its title; "–" for zero, and for an average with no whole months. */
export function Fig({ c }: { c: number | null }) {
  if (c === null) return <td className="z" title={REPORT_TEXT.noWholeMonths}>–</td>;
  return <td className={c === 0 ? 'z' : undefined} title={exact(c)}>{c === 0 ? '–' : wholeMoney(c)}</td>;
}

/** A legend: a swatch per series ('line' and 'dash' draw a line), its words beside it. */
export function Legend({ items, testId }: { items: [color: string, text: string, kind?: 'line' | 'dash'][]; testId?: string }) {
  return (
    <div className="rlegend" data-testid={testId}>
      {items.map(([color, text, kind]) => (
        <span key={text}>
          <i className={'sw' + (kind ? ' ln' + (kind === 'dash' ? ' dash' : '') : '')} style={kind ? { borderColor: color } : { background: color }} aria-hidden="true" />
          {text}
        </span>
      ))}
    </div>
  );
}

export function Nothing({ children }: { children: ReactNode }) {
  return <section className="pane nothing">{children}</section>;
}
