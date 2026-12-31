import type { IsoDate } from '../../api/types';
import { monthShortYear, shortDateYear } from '../../dates';
import { useWidth } from '../../loanSimulator/useWidth';
import { formatMoney } from '../../money';
import { dayOf, DAY_MS, niceStep } from '../../reports/chartData';
import { axisMoney } from '../../reports/words';

/**
 * "Value over time" on a tracking account's page (mockups/tracking.html, `chartSvg`): the server's valuations, oldest first,
 * a straight line from each to the next and level from the last to today, a dot at each; value ticks at whole multiples of a nice step, labelled as the
 * reports label theirs (`axisMoney`), and a year along the bottom. It positions the server's figures and adds nothing up.
 */
export function ValueChart({ name, points, today }: { name: string; points: { date: IsoDate; cents: number }[]; today: IsoDate }) {
  const { ref, width: w } = useWidth();
  const first = points[0], last = points[points.length - 1];
  if (!first || !last) return null;
  const h = 220, L = 64, R = 14, T = 12, B = 26;
  const d0 = dayOf(first.date), d1 = Math.max(dayOf(today), dayOf(last.date));
  const cents = points.map((p) => p.cents);
  const lo = Math.min(...cents), hi = Math.max(...cents);
  const span = hi - lo || hi || 1;
  const step = Math.max(1, niceStep(span / 4));
  const k0 = Math.floor((lo - span * 0.1) / step), k1 = Math.ceil((hi + span * 0.05) / step);
  const y0 = k0 * step, y1 = Math.max(k1, k0 + 1) * step;
  const x = (d: number) => L + ((d - d0) / Math.max(1, d1 - d0)) * (w - L - R);
  const y = (c: number) => T + (1 - (c - y0) / (y1 - y0)) * (h - T - B);
  const ticks: number[] = [];
  for (let k = k0; k * step <= y1; k++) ticks.push(k * step);
  const firstYear = new Date(d0 * DAY_MS).getUTCFullYear() + 1, endYear = new Date(d1 * DAY_MS).getUTCFullYear();
  const every = Math.max(1, Math.ceil((endYear - firstYear + 1) / Math.max(2, Math.floor((w - L - R) / 70))));
  const years: number[] = [];
  for (let yr = firstYear; yr <= endYear; yr += every) years.push(yr);
  let path = `M${x(d0).toFixed(1)},${y(first.cents).toFixed(1)}`;
  for (const p of points.slice(1)) path += `L${x(dayOf(p.date)).toFixed(1)},${y(p.cents).toFixed(1)}`;
  path += `H${x(d1).toFixed(1)}`;
  return (
    <div ref={ref}>
      <svg viewBox={`0 0 ${w} ${h}`} width={w} height={h} role="img"
        aria-label={`Value of ${name} from ${monthShortYear(first.date)} to today: ${formatMoney(first.cents)} to ${formatMoney(last.cents)}.`}>
        {ticks.map((c) => (
          <g key={c}>
            <line className="grid" x1={L} x2={w - R} y1={y(c)} y2={y(c)} />
            <text className="lab" x={L - 8} y={y(c) + 4} textAnchor="end">{axisMoney(c, step)}</text>
          </g>
        ))}
        {years.map((yr) => <text key={yr} className="lab" x={x(Date.UTC(yr, 0, 1) / DAY_MS)} y={h - 6} textAnchor="middle">{yr}</text>)}
        <path className="val" d={path} />
        {points.map((p, i) => (
          <circle key={i} className="dot" cx={x(dayOf(p.date))} cy={y(p.cents)} r={4}>
            <title>{`${shortDateYear(p.date)}: ${formatMoney(p.cents)}`}</title>
          </circle>
        ))}
      </svg>
    </div>
  );
}
