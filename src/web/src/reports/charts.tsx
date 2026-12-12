// The reports' charts, ported from mockups/reports.html: inline SVG at the box's own width, thin marks, 2px lines, a recessive
// grid and one axis. Figures are positioned only; every tip shows the server's figures, and nothing here adds anything up.
import { useState, type ReactNode } from 'react';
import type { BalancePoint, IsoDate } from '../api/types';
import { useWidth } from '../loanSimulator/useWidth';
import { C, DAY_MS, dayOf, nearestDate, valueOn } from './chartData';
import { longDate, monthShortYear } from '../dates';
import { formatMoney } from '../money';
import { axisMoney, wholeMoney } from './words';

export type TipRow = { key: string; value: string; color?: string; line?: boolean };

function niceStep(x: number) { const p = 10 ** Math.floor(Math.log10(x)), f = x / p; return (f < 1.5 ? 1 : f < 3.5 ? 2 : f < 7.5 ? 5 : 10) * p; }
function yScale(vals: number[], top: number, bottom: number) {
  let lo = Math.min(0, ...vals), hi = Math.max(0, ...vals);
  if (hi === lo) hi = lo + 10000;
  const step = niceStep((hi - lo) / 5);
  lo = Math.floor(lo / step) * step; hi = Math.ceil(hi / step) * step;
  const sy = (v: number) => top + ((hi - v) / (hi - lo)) * (bottom - top);
  const ticks: number[] = [];
  for (let v = lo; v <= hi + step / 2; v += step) ticks.push(v);
  return { sy, ticks };
}
/** An axis figure with a real minus sign: "−$12k". */
const axis = (c: number) => (c < 0 ? '−' : '') + axisMoney(Math.abs(c));

function Grid({ Y, x0, x1 }: { Y: ReturnType<typeof yScale>; x0: number; x1: number }) {
  return (
    <>
      {Y.ticks.map((v) => (
        <g key={v}>
          <line x1={x0} x2={x1} y1={Y.sy(v)} y2={Y.sy(v)} stroke="var(--line)" strokeWidth={1} />
          <text x={x0 - 8} y={Y.sy(v) + 4} textAnchor="end">{axis(v)}</text>
        </g>
      ))}
      <line x1={x0} x2={x1} y1={Y.sy(0)} y2={Y.sy(0)} stroke="var(--muted)" strokeOpacity={0.6} />
    </>
  );
}

/** A bar from the axis with a 4px rounded end away from it. */
function barPath(x: number, w: number, y0: number, y1: number) {
  const up = y1 < y0, h = Math.abs(y1 - y0), r = Math.min(4, w / 2, h);
  if (h < 0.5) return '';
  if (up) return `M${x} ${y0}V${y1 + r}Q${x} ${y1} ${x + r} ${y1}H${x + w - r}Q${x + w} ${y1} ${x + w} ${y1 + r}V${y0}Z`;
  return `M${x} ${y0}V${y1 - r}Q${x} ${y1} ${x + r} ${y1}H${x + w - r}Q${x + w} ${y1} ${x + w} ${y1 - r}V${y0}Z`;
}

interface Hover { left: number; top: number; flip: boolean }
function hoverAt(e: React.MouseEvent, box: HTMLElement | null): Hover | null {
  const r = box?.getBoundingClientRect();
  if (!r) return null;
  const left = e.clientX - r.left;
  return { left, top: Math.max(0, e.clientY - r.top - 24), flip: left > r.width * 0.6 };
}
function Tip({ at, title, rows }: { at: Hover; title: ReactNode; rows: TipRow[] }) {
  return (
    <div className="rtip on" role="status" style={at.flip ? { right: `calc(100% - ${at.left - 14}px)`, top: at.top } : { left: at.left + 14, top: at.top }}>
      <div className="t">{title}</div>
      {rows.map((r) => (
        <div key={r.key}>
          <span className="k">{r.color && <i className={'sw' + (r.line ? ' ln' : '')} style={r.line ? { borderColor: r.color } : { background: r.color }} />}{r.key}</span>
          <span>{r.value}</span>
        </div>
      ))}
    </div>
  );
}

export interface Column { label: string; year: string; title: ReactNode }

/** Columns of bars (slot 0, 1, ... side by side; a negative value hangs below the axis), with an optional line and dashed level. */
export function ColumnChart({ label, height, cols, bars, line, level, rows, onPick }: {
  label: string; height: number; cols: Column[];
  bars: { slot: number; color: string; vals: number[] }[];
  line?: { color: string; vals: number[] }; level?: number | null;
  rows: (i: number) => TipRow[]; onPick?: (i: number) => void;
}) {
  const { ref, width: W } = useWidth();
  const [hover, setHover] = useState<{ i: number; at: Hover } | null>(null);
  const H = height, m = { t: 12, r: 12, b: 34, l: 58 };
  const n = Math.max(1, cols.length), pw = W - m.l - m.r, bw = pw / n;
  const vals = bars.flatMap((s) => s.vals).concat(line ? line.vals : []).concat(level != null ? [level] : []);
  const Y = yScale(vals, m.t, H - m.b), slots = Math.max(...bars.map((s) => s.slot)) + 1;
  const w = Math.max(3, Math.min(22, (bw * 0.62 - 2 * (slots - 1)) / slots)), groupW = w * slots + 2 * (slots - 1);
  const cx = (i: number) => m.l + bw * i + bw / 2;
  const every = bw < 30 ? Math.ceil(30 / bw) : 1;
  return (
    <div className="chart" ref={ref}>
      <svg viewBox={`0 0 ${W} ${H}`} width={W} height={H} role="img" aria-label={label}>
        <Grid Y={Y} x0={m.l} x1={W - m.r} />
        {cols.map((_c, i) => (
          <g key={i} className={'col' + (hover?.i === i ? ' on' : '')} style={onPick ? { cursor: 'pointer' } : undefined}
            onMouseMove={(e) => { const at = hoverAt(e, ref.current); if (at) setHover({ i, at }); }} onMouseLeave={() => setHover(null)}
            onClick={onPick ? () => onPick(i) : undefined}>
            <rect className="band" x={m.l + bw * i} y={m.t} width={bw} height={H - m.b - m.t} />
            {bars.map((s) => <path key={s.slot + s.color} d={barPath(+(cx(i) - groupW / 2 + s.slot * (w + 2)).toFixed(1), +w.toFixed(1), Y.sy(0), Y.sy(s.vals[i] ?? 0))} fill={s.color} />)}
          </g>
        ))}
        {cols.map((c, i) => n > 24
          ? c.year && <text key={i} x={cx(i)} y={H - m.b + 16} textAnchor="middle">{c.year}</text>
          : i % every === 0 && (
            <g key={i}>
              <text x={cx(i)} y={H - m.b + 16} textAnchor="middle">{c.label}</text>
              {c.year && <text x={cx(i)} y={H - m.b + 29} textAnchor="middle">{c.year}</text>}
            </g>
          ))}
        {level != null && <line x1={m.l} x2={W - m.r} y1={Y.sy(level)} y2={Y.sy(level)} stroke={C.net} strokeWidth={2} strokeDasharray="5 4" />}
        {line && (
          <g pointerEvents="none">
            <path d={line.vals.map((v, i) => `${i ? 'L' : 'M'}${cx(i).toFixed(1)} ${Y.sy(v).toFixed(1)}`).join(' ')} fill="none" stroke={line.color} strokeWidth={2} strokeLinejoin="round" />
            {line.vals.map((v, i) => <circle key={i} cx={cx(i)} cy={Y.sy(v)} r={4} fill={line.color} stroke="var(--surface)" strokeWidth={2} />)}
          </g>
        )}
      </svg>
      {hover && cols[hover.i] && <Tip at={hover.at} title={cols[hover.i]?.title} rows={rows(hover.i)} />}
    </div>
  );
}

export interface Bar { key: string | null; name: string; cents: number; on?: boolean; tip: TipRow[] }

/** Horizontal bars, longest first, each labelled by name with its figure at its end; a bar with no key (the rest) is not chosen. */
export function BarList({ label, items, onPick }: { label: string; items: Bar[]; onPick: (key: string) => void }) {
  const { ref, width: W } = useWidth();
  const [hover, setHover] = useState<{ i: number; at: Hover } | null>(null);
  const rowH = 26, H = items.length * rowH + 6, lw = Math.min(230, Math.round(W * 0.32)), vw = 78;
  const max = Math.max(...items.map((x) => x.cents), 1), bwMax = W - lw - vw - 8;
  return (
    <div className="chart" ref={ref}>
      <svg viewBox={`0 0 ${W} ${H}`} width={W} height={H} role="img" aria-label={label}>
        {items.map((x, i) => {
          const y = 3 + i * rowH, len = Math.max(2, (x.cents / max) * bwMax), r = Math.min(4, len / 2), end = lw + len;
          const name = x.name.length > 34 ? x.name.slice(0, 33) + '…' : x.name;
          const key = x.key;
          return (
            <g key={key ?? 'rest'} className={'col' + (key ? ' hbar' : '') + (x.on ? ' on' : '')}
              onMouseMove={(e) => { const at = hoverAt(e, ref.current); if (at) setHover({ i, at }); }} onMouseLeave={() => setHover(null)}
              onClick={key ? () => onPick(key) : undefined}>
              <rect className="band" x={0} y={y} width={W} height={rowH - 2} rx={4} />
              <text className="lbl" x={lw - 10} y={y + 16} textAnchor="end">{name}</text>
              <path d={`M${lw} ${y + 4}H${(end - r).toFixed(1)}Q${end.toFixed(1)} ${y + 4} ${end.toFixed(1)} ${y + 4 + r}V${y + rowH - 6 - r}Q${end.toFixed(1)} ${y + rowH - 6} ${(end - r).toFixed(1)} ${y + rowH - 6}H${lw}Z`}
                fill={key ? C.out : 'var(--muted)'} stroke={x.on ? C.net : undefined} strokeWidth={x.on ? 2 : undefined} />
              <text className="val" x={end + 6} y={y + 16}>{wholeMoney(x.cents)}</text>
            </g>
          );
        })}
        <line x1={lw} x2={lw} y1={0} y2={H} stroke="var(--muted)" strokeOpacity={0.6} />
      </svg>
      {hover && items[hover.i] && <Tip at={hover.at} title={items[hover.i]?.name} rows={items[hover.i]?.tip ?? []} />}
    </div>
  );
}

export interface Series { name: string; color: string; points: BalancePoint[] }

/**
 * Stepped lines over days, from the opening day (the first point, the day before `from`) to `to`, with a hover line that snaps
 * to the nearest day on which any drawn line has a point: the tip is dated by that day and shows each line's balance on it.
 */
export function StepChart({ label, height, from, to, series }: { label: string; height: number; from: IsoDate; to: IsoDate; series: Series[] }) {
  const { ref, width: W } = useWidth();
  const [hover, setHover] = useState<{ date: IsoDate; at: Hover } | null>(null);
  const H = height, m = { t: 12, r: 18, b: 28, l: 64 };
  const dates = [...new Set(series.flatMap((s) => s.points.map((p) => p.date)))].sort();
  const x0 = Math.min(dayOf(from) - 1, ...dates.map(dayOf)), x1 = Math.max(dayOf(to), x0 + 1), pw = W - m.l - m.r;
  const sx = (day: number) => m.l + ((day - x0) / (x1 - x0)) * pw;
  const Y = yScale(series.flatMap((s) => s.points.map((p) => p.cents)), m.t, H - m.b);
  // Month ticks along the bottom, thinned to fit.
  const ticks: { x: number; text: string }[] = [];
  const start = new Date(x0 * DAY_MS);
  for (let k = 0; ; k++) {
    const t = Date.UTC(start.getUTCFullYear(), start.getUTCMonth() + k + 1, 1) / DAY_MS;
    if (t > x1) break;
    const iso = new Date(t * DAY_MS).toISOString().slice(0, 10), mo = Number(iso.slice(5, 7));
    ticks.push({ x: sx(t), text: mo === 1 || !ticks.length ? monthShortYear(iso) : monthShortYear(iso).slice(0, 3) });
  }
  const every = Math.ceil(ticks.length / Math.max(1, Math.floor(pw / 52)));
  const path = (p: BalancePoint[]) => {
    const [first, ...rest] = p;
    if (!first) return '';
    let d = `M${sx(dayOf(first.date)).toFixed(1)} ${Y.sy(first.cents).toFixed(1)}`;
    for (const q of rest) d += `H${sx(dayOf(q.date)).toFixed(1)}V${Y.sy(q.cents).toFixed(1)}`;
    return d;
  };
  const hx = hover ? sx(dayOf(hover.date)) : 0;
  return (
    <div className="chart" ref={ref}>
      <svg viewBox={`0 0 ${W} ${H}`} width={W} height={H} role="img" aria-label={label}>
        <Grid Y={Y} x0={m.l} x1={W - m.r} />
        {ticks.map((t, i) => i % every === 0 && (
          <g key={t.text + i}>
            <line x1={t.x} x2={t.x} y1={H - m.b} y2={H - m.b + 4} stroke="var(--line)" />
            <text x={t.x} y={H - m.b + 17} textAnchor="middle">{t.text}</text>
          </g>
        ))}
        {series.map((s) => <path key={s.name + s.color} d={path(s.points)} fill="none" stroke={s.color} strokeWidth={2} strokeLinejoin="round" />)}
        {hover && (
          <g pointerEvents="none">
            <line className="xh" x1={hx} x2={hx} y1={m.t} y2={H - m.b} stroke="var(--muted)" strokeDasharray="2 3" />
            {series.map((s) => <circle key={s.name + s.color} cx={hx} cy={Y.sy(valueOn(s.points, hover.date))} r={4} fill={s.color} stroke="var(--surface)" strokeWidth={2} />)}
          </g>
        )}
        <rect className="hit" x={m.l} y={m.t} width={pw} height={H - m.b - m.t} fill="transparent" onMouseLeave={() => setHover(null)}
          onMouseMove={(e) => {
            const svg = e.currentTarget.closest('svg'), r = svg?.getBoundingClientRect();
            if (!r || !r.width) return;
            const px = ((e.clientX - r.left) / r.width) * W, day = x0 + ((px - m.l) / pw) * (x1 - x0);
            const date = nearestDate(dates, day), at = hoverAt(e, ref.current);
            if (date && at) setHover({ date, at });
          }} />
      </svg>
      {hover && (
        <Tip at={hover.at} title={<>{longDate(hover.date)}{hover.date < from && <span className="k"> (start)</span>}</>}
          rows={series.map((s) => ({ key: s.name, value: formatMoney(valueOn(s.points, hover.date)), color: s.color, line: true }))} />
      )}
    </div>
  );
}
