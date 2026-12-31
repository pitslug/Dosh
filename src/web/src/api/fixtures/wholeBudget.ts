// The invented server's whole-budget figures (SPEC 4.46), from the month the fixtures have already built: the server's shape,
// levels, order and whole-dollar shares (WholeBudget, WholeDollars). Simplified: what each category spent is its month figure, and the
// averages are the seed's own invented ones, since the fixtures hold about a month of transactions.
import { isSavings } from '../../budget/logic';
import type { BudgetCategory, BudgetGroup, Cents, Id, IsoMonth, WholeBudget, WholeBudgetFigures, WholeBudgetLevel, WholeBudgetLevelName } from '../types';

export interface FixtureAverages { months: number; incomeCents: Cents; /** Any category left out averages its plan. */ byCategory: Record<Id, Cents> }

type Three = [month: number, plan: number, average: number];
interface Row { categoryId: Id | null; name: string; f: Three }

const round = (cents: number) => Math.sign(cents) * Math.round(Math.abs(cents) / 100) * 100 || 0;
const add = (rows: Three[]): Three => rows.reduce<Three>((t, r) => [t[0] + r[0], t[1] + r[1], t[2] + r[2]], [0, 0, 0]);

/** As WholeDollars.Split: each part rounded down to the dollar, then the missing dollars to the largest remainders, ties in order. */
export function splitDollars(total: number, parts: number[]): number[] {
  const down = parts.map((p) => Math.floor(p / 100) * 100);
  let missing = (total - down.reduce((t, d) => t + d, 0)) / 100;
  for (const { i } of parts.map((p, i) => ({ i, left: p - (down[i] ?? 0) })).sort((a, b) => b.left - a.left || a.i - b.i)) {
    if (missing-- <= 0) break;
    down[i] = (down[i] ?? 0) + 100;
  }
  return down;
}

export function wholeBudgetView({ groups, month, currentMonth, incomeCents, planPayCents, hasPay, uncategorisedCents, averages }: {
  groups: BudgetGroup[]; month: IsoMonth; currentMonth: IsoMonth; incomeCents: Cents; planPayCents: Cents; hasPay: boolean; uncategorisedCents: Cents;
  averages: FixtureAverages | undefined;
}): WholeBudget {
  const leaves: { c: BudgetCategory; hidden: boolean }[] = groups.flatMap((g) => g.categories)
    .flatMap((c) => (c.items.length ? c.items.map((i) => ({ c: i, hidden: c.isHidden || i.isHidden })) : [{ c, hidden: c.isHidden }]));
  const levelOf = (c: BudgetCategory): WholeBudgetLevelName => (isSavings(c.priority) ? 'savings' : !c.need || c.need.kind === 'buffer' ? 'noNeed' : c.priority);
  const three = (c: BudgetCategory): Three => [
    isSavings(c.priority) ? c.figures.allocatedCents : c.kind === 'cardPayment' ? 0 : -c.figures.activityCents,
    c.figures.planCents, averages ? averages.byCategory[c.id] ?? c.figures.planCents : 0];
  const rowsOf = (level: WholeBudgetLevelName): Row[] => {
    const mine = leaves.filter((l) => levelOf(l.c) === level);
    const rows: Row[] = mine.filter((l) => !l.hidden).map((l) => ({ categoryId: l.c.id, name: l.c.name, f: three(l.c) }))
      .sort((a, b) => b.f[1] - a.f[1] || b.f[2] - a.f[2] || a.name.toLowerCase().localeCompare(b.name.toLowerCase()));
    if (level === 'noNeed') rows.push({ categoryId: null, name: 'Uncategorised', f: [-uncategorisedCents, 0, 0] });
    rows.push({ categoryId: null, name: 'Hidden categories', f: add(mine.filter((l) => l.hidden).map((l) => three(l.c))) });
    return rows;
  };
  const figures = ([m, p, a]: Three): WholeBudgetFigures => ({ monthCents: m, planCents: p, averageCents: averages ? a : null });
  const shared = (names: WholeBudgetLevelName[]): { total: Three; levels: WholeBudgetLevel[] } => {
    const rows = names.map(rowsOf);
    const columns = ([0, 1, 2] as const).map((k) => {
      const sums = rows.map((r) => add(r.map((x) => x.f))[k]);
      const total = round(sums.reduce((t, s) => t + s, 0));
      const byLevel = splitDollars(total, sums);
      return { total, byLevel, byRow: rows.map((r, l) => splitDollars(byLevel[l] ?? 0, r.map((x) => x.f[k]))) };
    });
    const pick = (of: (c: (typeof columns)[number]) => number | undefined): Three => columns.map((c) => of(c) ?? 0) as Three;
    const levels = names.map((level, l) => ({
      level, ...figures(pick((c) => c.byLevel[l])),
      items: (rows[l] ?? []).map((r, i) => ({ categoryId: r.categoryId, name: r.name, f: pick((c) => c.byRow[l]?.[i]) }))
        .filter((i) => i.f.some((x) => x !== 0)).map(({ f, ...i }) => ({ ...i, ...figures(f) })),
    }));
    return { total: pick((c) => c.total), levels: levels.filter((l) => l.items.length) };
  };
  const spend = shared(['critical', 'important', 'flexible', 'noNeed']), save = shared(['savings']);
  const make: Three = [round(incomeCents), round(planPayCents), round(averages?.incomeCents ?? 0)];
  const left = (k: 0 | 1 | 2) => make[k] - spend.total[k] - save.total[k];
  const statuses = leaves.filter((l) => !l.hidden).map((l) => l.c.figures.status);
  return {
    make: { ...figures(make), planCents: hasPay ? make[1] : null },
    spend: figures(spend.total), levels: spend.levels, save: save.levels[0] ?? null,
    // Part-way through a month, bills still to come would read as money left.
    leftOver: { monthCents: month < currentMonth ? left(0) : null, planCents: hasPay ? left(1) : null, averageCents: averages ? left(2) : null },
    averageMonths: averages?.months ?? 0,
    overspentCount: statuses.filter((s) => s === 'overspent').length, shortCount: statuses.filter((s) => s === 'short').length,
  };
}
