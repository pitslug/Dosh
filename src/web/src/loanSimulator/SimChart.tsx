import { useEffect, useRef, useState } from 'react';
import type { IsoDate } from '../api/types';
import { axisMoney, monthText } from './words';

/** One line of a chart: the server's points, drawn as they are. */
export interface ChartLine<P> {
  points: readonly P[];
  value: (p: P) => number;
  color: string;
  dash?: boolean;
  area?: boolean;
  end?: boolean;
  marks?: { date: IsoDate; value: number; label: string }[];
}

const DAY_MS = 86_400_000;
const dayOf = (iso: IsoDate) => { const [y = 1970, m = 1, d = 1] = iso.split('-').map(Number); return Date.UTC(y, m - 1, d) / DAY_MS; };
const isoOf = (day: number) => new Date(day * DAY_MS).toISOString().slice(0, 10);
function niceStep(x: number) { const p = 10 ** Math.floor(Math.log10(x)), f = x / p; return (f < 1.5 ? 1 : f < 3.5 ? 2 : f < 7.5 ? 5 : 10) * p; }


/** The box's own width, so the chart's text keeps its size; a fixed width where nothing can measure it (tests). */
function useWidth() {
  const ref = useRef<HTMLDivElement>(null);
  const [width, setWidth] = useState(720);
  useEffect(() => {
    const el = ref.current;
    if (!el || typeof ResizeObserver === 'undefined') return;
    const ro = new ResizeObserver(() => { if (el.clientWidth) setWidth(Math.max(300, Math.round(el.clientWidth))); });
    ro.observe(el);
    return () => ro.disconnect();
  }, []);
  return { ref, width };
}

/**
 * An inline SVG line chart in the mock-up's style: thin lines, a recessive grid, a dashed hover line with a tip. Dates
 * and figures are positioned only; the tip shows the server's figures at the point under the pointer, titled with that
 * point's own date (never the date under the pointer, which may be in another month).
 */
export function SimChart<P extends { date: IsoDate }>({ label, height, lines, tip }: {
  label: string; height: number; lines: ChartLine<P>[];
  /** The figures at the point under the pointer, and that point's own date, which titles the tip. */
  tip: (iso: IsoDate) => { date: IsoDate; rows: [string, string][] } | null;
}) {
  const { ref, width: W } = useWidth();
  const [hover, setHover] = useState<{ px: number; iso: IsoDate; left: number; top: number; flip: boolean } | null>(null);
  const H = height, m = { t: 14, r: 18, b: 28, l: 56 };
  const drawn = lines.flatMap((l) => {
    const first = l.points[0], last = l.points.at(-1);
    return first && last ? [{ ...l, first, last }] : [];
  });
  if (!drawn.length) return null;
  const x0 = Math.min(...drawn.map((l) => dayOf(l.first.date)));
  let x1 = Math.max(...drawn.map((l) => dayOf(l.last.date)));
  if (x1 <= x0) x1 = x0 + 1;
  let yMax = 100;
  for (const l of drawn) for (const p of l.points) yMax = Math.max(yMax, l.value(p));
  for (const l of drawn) for (const mk of l.marks ?? []) yMax = Math.max(yMax, mk.value);
  yMax *= 1.06;
  const pw = W - m.l - m.r, ph = H - m.t - m.b;
  const sx = (day: number) => m.l + ((day - x0) / (x1 - x0)) * pw;
  const sy = (v: number) => m.t + (1 - v / yMax) * ph;
  const step = niceStep(yMax / 5);
  const grid: number[] = [];
  for (let v = 0; v <= yMax; v += step) grid.push(v);
  const firstYear = new Date(x0 * DAY_MS).getUTCFullYear(), lastYear = new Date(x1 * DAY_MS).getUTCFullYear();
  const years = (x1 - x0) / 365.25, every = [1, 2, 5, 10].find((e) => years / e <= Math.max(2, pw / 56)) ?? 10;
  const ticks: { year: number; x: number }[] = [];
  for (let y = firstYear + 1; y <= lastYear; y++) {
    if (y % every) continue;
    const day = Date.UTC(y, 0, 1) / DAY_MS;
    if (day >= x0 && day <= x1) ticks.push({ year: y, x: sx(day) });
  }
  const shown = hover ? tip(hover.iso) : null;
  const path = (l: ChartLine<P>) => l.points.map((p, i) => `${i ? 'L' : 'M'}${sx(dayOf(p.date)).toFixed(1)} ${sy(l.value(p)).toFixed(1)}`).join(' ');

  return (
    <div className="chart" ref={ref}>
      <svg viewBox={`0 0 ${W} ${H}`} width={W} height={H} role="img" aria-label={label}>
        {grid.map((v) => (
          <g key={v}>
            <line x1={m.l} x2={W - m.r} y1={sy(v)} y2={sy(v)} stroke="var(--line)" strokeWidth={1} />
            <text x={m.l - 8} y={sy(v) + 4} textAnchor="end">{axisMoney(v)}</text>
          </g>
        ))}
        {ticks.map((t) => (
          <g key={t.year}>
            <line x1={t.x} x2={t.x} y1={H - m.b} y2={H - m.b + 4} stroke="var(--line)" />
            <text x={t.x} y={H - m.b + 18} textAnchor="middle">{t.year}</text>
          </g>
        ))}
        <line x1={m.l} x2={W - m.r} y1={sy(0)} y2={sy(0)} stroke="var(--muted)" strokeOpacity={0.5} />
        {drawn.map((l, i) => {
          const d = path(l), { first, last } = l;
          return (
            <g key={i}>
              {l.area && <path d={`M${sx(dayOf(first.date)).toFixed(1)} ${sy(0).toFixed(1)} L${d.slice(1)} L${sx(dayOf(last.date)).toFixed(1)} ${sy(0).toFixed(1)} Z`} fill={l.color} opacity={0.08} />}
              <path d={d} fill="none" stroke={l.color} strokeWidth={2} strokeLinejoin="round" strokeDasharray={l.dash ? '5 4' : undefined} />
              {l.end && <circle cx={sx(dayOf(last.date))} cy={sy(l.value(last))} r={4} fill="var(--surface)" stroke={l.color} strokeWidth={2} />}
              {(l.marks ?? []).map((mk) => {
                const cx = sx(dayOf(mk.date)), right = cx > W * 0.7;
                return (
                  <g key={mk.label}>
                    <circle cx={cx} cy={sy(mk.value)} r={5} fill={l.color} stroke="var(--surface)" strokeWidth={2} />
                    <text className="mk" x={cx + (right ? -8 : 8)} y={sy(mk.value) - 9} textAnchor={right ? 'end' : 'start'}>{mk.label}</text>
                  </g>
                );
              })}
            </g>
          );
        })}
        {hover && <line className="xh" x1={hover.px} x2={hover.px} y1={m.t} y2={H - m.b} stroke="var(--muted)" strokeDasharray="2 3" />}
        <rect className="hit" x={m.l} y={m.t} width={pw} height={ph} fill="transparent" onMouseLeave={() => setHover(null)}
          onMouseMove={(e) => {
            const svg = e.currentTarget.closest('svg'), r = svg?.getBoundingClientRect();
            if (!r || !r.width) return;
            const px = ((e.clientX - r.left) / r.width) * W;
            const day = Math.round(x0 + ((px - m.l) / pw) * (x1 - x0));
            const left = e.clientX - r.left;
            setHover({ px, iso: isoOf(day), left, top: Math.max(0, e.clientY - r.top - 20), flip: left > r.width * 0.6 });
          }} />
      </svg>
      {hover && shown && (
        <div className="simtip on" style={hover.flip ? { right: `calc(100% - ${hover.left - 12}px)`, top: hover.top } : { left: hover.left + 12, top: hover.top }}>
          <div className="t">{monthText(shown.date)}</div>
          {shown.rows.map(([k, v]) => <div key={k}><span className="k">{k}</span><span>{v}</span></div>)}
        </div>
      )}
    </div>
  );
}
