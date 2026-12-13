// The loan simulator's boxes (docs/SPEC.md 4.27, "The inputs") and the one body they are sent as, for a run and for a
// save. The boxes hold text as typed; money is read only with `parseAmountEntry`, rates and percentages only with
// `parseRateBasisPoints` (its signed form for every growth, so a minus gets the server's range words rather than ours). Nothing here judges a figure: an empty box is
// sent as null and the server says what it needs. The only words of its own are for text no parser can read.
import type { SimFrequency, SimulationInputs, SimulationStart } from '../api/types';
import { parseAmountEntry, parseRateBasisPoints, parseSignedRateBasisPoints } from '../money';

export interface MoneyEntry { date: string; amount: string }
export interface RateEntry { date: string; rate: string; fromLoan: boolean }
export type ListKind = 'lumps' | 'redraws' | 'rates';

export interface SimForm {
  balance: string; rate: string; freq: SimFrequency; start: string; first: string;
  by: 'term' | 'minimum'; termYears: string; termMonths: string; minimum: string;
  offset: string; offsetMonthly: string; repayment: string;
  lumps: MoneyEntry[]; rates: RateEntry[];
  advanced: boolean;
  repGrowth: string; offGrowth: string;
  bonus: string; bonusDate: string; bonusGrowth: string; bonusTo: 'loan' | 'offset';
  redraws: MoneyEntry[];
  /** The property tracking account the value was copied from ('' for Typed in, SPEC 4.27). */
  propFrom: string; propValue: string; propGrowth: string;
  wdAmt: string; wdLvr: string; wdDate: string;
  drOn: boolean; drShare: string; drFixed: string; drLvr: string; drRate: string; drYield: string; drGrowth: string; drTax: string;
}

/** The growth the simulator takes for a property, in basis points (SPEC 4.27): a linked account's growth outside it is not copied. */
export const PROPERTY_GROWTH_MIN_BP = -2_000;
export const PROPERTY_GROWTH_MAX_BP = 2_000;

/** Cents as a box shows them: "650,000.00", "-1,500.00". */
export function moneyEntry(cents: number): string {
  const abs = Math.abs(cents);
  const dollars = String(Math.floor(abs / 100)).replace(/\B(?=(\d{3})+(?!\d))/g, ',');
  return (cents < 0 ? '-' : '') + dollars + '.' + String(abs % 100).padStart(2, '0');
}
/** Basis points as a box shows them: "6.10", "-2.50". */
export function rateEntry(bp: number): string {
  const abs = Math.abs(bp);
  return (bp < 0 ? '-' : '') + Math.floor(abs / 100) + '.' + String(abs % 100).padStart(2, '0');
}

/** The Advanced boxes of a new scenario, as the mock-up starts them. */
const ADVANCED_BLANK = {
  repGrowth: '0', offGrowth: '0', bonus: '', bonusDate: '', bonusGrowth: '0', bonusTo: 'loan' as const, redraws: [] as MoneyEntry[],
  propFrom: '', propValue: '', propGrowth: '4', wdAmt: '', wdLvr: '80', wdDate: '',
  drOn: false, drShare: '100', drFixed: '0', drLvr: '80', drRate: '', drYield: '4', drGrowth: '4', drTax: '32.5',
};

/** New from your own figures: 30 years monthly, from today. */
export function blankForm(today: string): SimForm {
  return {
    balance: '', rate: '', freq: 'monthly', start: today, first: '', by: 'term', termYears: '30', termMonths: '0', minimum: '',
    offset: '0.00', offsetMonthly: '0.00', repayment: '', lumps: [], rates: [], advanced: false, ...ADVANCED_BLANK,
  };
}

const money = (c: number | null | undefined) => (c === null || c === undefined ? '' : moneyEntry(c));
const rate = (bp: number | null | undefined) => (bp === null || bp === undefined ? '' : rateEntry(bp));

/** The boxes for stored or started inputs. A part left null starts as a new scenario's would. */
export function formOf(i: SimulationInputs): SimForm {
  const b = i.bonus, p = i.property, h = i.headroom, r = i.recycling;
  return {
    balance: money(i.balanceCents), rate: rate(i.rateBasisPoints), freq: i.frequency ?? 'monthly', start: i.startDate ?? '', first: i.firstRepayment ?? '',
    by: i.termMonths !== null ? 'term' : 'minimum',
    termYears: i.termMonths !== null ? String(Math.floor(i.termMonths / 12)) : '', termMonths: i.termMonths !== null ? String(i.termMonths % 12) : '',
    minimum: money(i.minimumCents), offset: money(i.offsetCents), offsetMonthly: money(i.offsetMonthlyCents), repayment: money(i.repaymentCents),
    lumps: (i.lumpSums ?? []).map((e) => ({ date: e.date ?? '', amount: money(e.cents) })),
    rates: (i.rateChanges ?? []).map((e) => ({ date: e.date ?? '', rate: rate(e.rateBasisPoints), fromLoan: e.fromLoan })),
    advanced: i.advanced ?? false,
    repGrowth: rate(i.repaymentGrowthBp), offGrowth: rate(i.offsetGrowthBp),
    ...(b ? { bonus: money(b.cents), bonusDate: b.firstDate ?? '', bonusGrowth: rate(b.growthBp), bonusTo: b.to }
      : { bonus: '', bonusDate: '', bonusGrowth: ADVANCED_BLANK.bonusGrowth, bonusTo: 'loan' as const }),
    redraws: (i.redraws ?? []).map((e) => ({ date: e.date ?? '', amount: money(e.cents) })),
    ...(p ? { propFrom: p.accountId ?? '', propValue: money(p.valueCents), propGrowth: rate(p.growthBp) }
      : { propFrom: '', propValue: '', propGrowth: ADVANCED_BLANK.propGrowth }),
    ...(h ? { wdAmt: money(h.cents), wdLvr: rate(h.maxLvrBp), wdDate: h.byDate ?? '' } : { wdAmt: '', wdLvr: ADVANCED_BLANK.wdLvr, wdDate: '' }),
    ...(r ? { drOn: r.on, drShare: rate(r.shareBp), drFixed: money(r.fixedYearCents), drLvr: rate(r.maxLvrBp), drRate: rate(r.rateBasisPoints),
      drYield: rate(r.yieldBp), drGrowth: rate(r.growthBp), drTax: rate(r.taxBp) }
      : { drOn: false, drShare: ADVANCED_BLANK.drShare, drFixed: ADVANCED_BLANK.drFixed, drLvr: ADVANCED_BLANK.drLvr, drRate: '',
        drYield: ADVANCED_BLANK.drYield, drGrowth: ADVANCED_BLANK.drGrowth, drTax: ADVANCED_BLANK.drTax }),
  };
}

class Unreadable { constructor(readonly words: string) {} }

/**
 * Reads boxes. `counts` false (a box Simple leaves out, recycling's while it is off): text it cannot read is sent as null
 * and refuses nothing, so nothing hidden changes an answer or a refusal.
 */
function reader(counts: boolean) {
  const read = <T,>(text: string, box: string, parse: (t: string) => T | null): T | null => {
    const t = text.trim();
    if (!t) return null;
    const v = parse(t);
    if (v === null && counts) throw new Unreadable(`The ${box} could not be read.`);
    return v;
  };
  return {
    money: (text: string, box: string) => read(text, box, (t) => parseAmountEntry(t, 0)),
    rate: (text: string, box: string) => read(text, box, parseRateBasisPoints),
    signed: (text: string, box: string) => read(text, box, parseSignedRateBasisPoints),
  };
}

const wholeNumber = (t: string) => (/^\d{1,4}$/.test(t.trim()) ? Number.parseInt(t.trim(), 10) : null);

/** The body for the boxes, or the words for the first box no parser can read. */
export function bodyOf(f: SimForm): { body: SimulationInputs } | { unreadable: string } {
  try {
    const all = reader(true), adv = reader(f.advanced);
    const rec = reader(f.advanced && f.drOn), room = reader(f.advanced && f.propValue.trim() !== '');
    const bonusCounts = reader(f.advanced && f.bonus.trim() !== '');
    let termMonths: number | null = null;
    if (f.by === 'term' && (f.termYears.trim() || f.termMonths.trim())) {
      const y = f.termYears.trim() ? wholeNumber(f.termYears) : 0, m = f.termMonths.trim() ? wholeNumber(f.termMonths) : 0;
      if (y === null || m === null) throw new Unreadable('The remaining term could not be read.');
      termMonths = y * 12 + m;
    }
    const dated = (list: MoneyEntry[], box: string, r: ReturnType<typeof reader>) => list
      .filter((e) => e.date || e.amount.trim())
      .map((e) => ({ date: e.date || null, cents: r.money(e.amount, box) }));
    return {
      body: {
        balanceCents: all.money(f.balance, 'balance owing'),
        rateBasisPoints: all.rate(f.rate, 'interest rate'),
        frequency: f.freq,
        startDate: f.start || null,
        firstRepayment: f.first || null,
        termMonths,
        minimumCents: f.by === 'minimum' ? all.money(f.minimum, 'minimum repayment') : null,
        offsetCents: all.money(f.offset, 'offset balance'),
        offsetMonthlyCents: all.money(f.offsetMonthly, 'offset money each month'),
        repaymentCents: all.money(f.repayment, 'repayment'),
        lumpSums: dated(f.lumps, 'lump sum', all),
        rateChanges: f.rates.filter((e) => e.date || e.rate.trim())
          .map((e) => ({ date: e.date || null, rateBasisPoints: all.rate(e.rate, 'rate change'), fromLoan: e.fromLoan })),
        advanced: f.advanced,
        repaymentGrowthBp: adv.signed(f.repGrowth, 'repayment growth'),
        offsetGrowthBp: adv.signed(f.offGrowth, 'offset money growth'),
        bonus: f.bonus.trim() ? {
          cents: bonusCounts.money(f.bonus, 'bonus'), firstDate: f.bonusDate || null, growthBp: bonusCounts.signed(f.bonusGrowth, 'bonus growth'), to: f.bonusTo,
        } : null,
        redraws: dated(f.redraws, 'redraw', adv),
        property: f.propValue.trim()
          // The account is checked only in Advanced, so it is sent only there; Simple keeps it in the form (SPEC 4.27).
          ? { valueCents: adv.money(f.propValue, 'property value'), growthBp: adv.signed(f.propGrowth, 'property growth'), accountId: f.advanced && f.propFrom ? f.propFrom : null } : null,
        headroom: { cents: room.money(f.wdAmt, 'amount to take out'), maxLvrBp: room.rate(f.wdLvr, 'max LVR'), byDate: f.wdDate || null },
        recycling: {
          on: f.drOn, shareBp: rec.rate(f.drShare, 'share recycled'), fixedYearCents: rec.money(f.drFixed, 'amount recycled each year'),
          maxLvrBp: rec.rate(f.drLvr, 'recycling max LVR'), rateBasisPoints: rec.rate(f.drRate, 'investment split rate'),
          yieldBp: rec.rate(f.drYield, 'income yield'), growthBp: rec.signed(f.drGrowth, 'portfolio growth'), taxBp: rec.rate(f.drTax, 'tax rate'),
        },
      },
    };
  } catch (e) {
    if (e instanceof Unreadable) return { unreadable: e.words };
    throw e;
  }
}

/** What Refresh may change, in the order its toast names them. */
export type RefreshedField = 'balance' | 'rate' | 'start date' | 'first repayment' | 'offset balance' | 'property value' | 'rate changes';

/**
 * Refresh (SPEC 4.27). From the loan (`start`, null when the scenario did not start from one): the start's balance, rate,
 * start date, first repayment (none included) and offset balance, and its rate changes in place of those marked from the
 * loan; a box the start could not fill stays as it was. The minimum, the term, how often and the monthly offset figure are
 * filled only when a scenario starts, so a minimum typed over the loan's repayment stays. From a linked property
 * (`propertyCents`, the account's value as its valuations read now): the value only, never the growth, which is the
 * person's once set. A box whose figure is the same keeps its text.
 */
export function refreshed(f: SimForm, start: SimulationStart | null, propertyCents?: number | null): { form: SimForm; changed: RefreshedField[] } {
  const next = { ...f }, changed: RefreshedField[] = [];
  const sameMoney = (text: string, cents: number) => parseAmountEntry(text.trim(), 0) === cents;
  const s = start?.inputs ?? null;
  if (start && s) {
    if (s.balanceCents !== null && !sameMoney(f.balance, s.balanceCents)) { next.balance = moneyEntry(s.balanceCents); changed.push('balance'); }
    if (!start.missing.includes('rate') && s.rateBasisPoints !== null && parseRateBasisPoints(f.rate.trim()) !== s.rateBasisPoints) {
      next.rate = rateEntry(s.rateBasisPoints); changed.push('rate');
    }
    if (s.startDate !== null && f.start !== s.startDate) { next.start = s.startDate; changed.push('start date'); }
    if (f.first !== (s.firstRepayment ?? '')) { next.first = s.firstRepayment ?? ''; changed.push('first repayment'); }
    if (!start.missing.includes('offset') && s.offsetCents !== null && !sameMoney(f.offset, s.offsetCents)) {
      next.offset = moneyEntry(s.offsetCents); changed.push('offset balance');
    }
  }
  if (propertyCents !== undefined && propertyCents !== null && !sameMoney(f.propValue, propertyCents)) {
    next.propValue = moneyEntry(propertyCents); changed.push('property value');
  }
  if (s) {
    const fromLoan = (s.rateChanges ?? []).map((r) => ({ date: r.date ?? '', rate: rate(r.rateBasisPoints), fromLoan: true }));
    const key = (list: RateEntry[]) => JSON.stringify(list.map((r) => [r.date, parseRateBasisPoints(r.rate.trim())]));
    if (key(f.rates.filter((r) => r.fromLoan)) !== key(fromLoan)) {
      next.rates = [...f.rates.filter((r) => !r.fromLoan), ...fromLoan].sort((a, b) => a.date.localeCompare(b.date));
      changed.push('rate changes');
    }
  }
  return { form: next, changed };
}

/** "Balance and rate refreshed from Home loan." or "Nothing has changed on Home loan." (`loan` may name the property account too). */
export function refreshWords(changed: readonly string[], loan: string): string {
  if (!changed.length) return `Nothing has changed on ${loan}.`;
  const list = changed.length > 1 ? `${changed.slice(0, -1).join(', ')} and ${changed[changed.length - 1]}` : changed[0] ?? '';
  return `${list.charAt(0).toUpperCase()}${list.slice(1)} refreshed from ${loan}.`;
}
