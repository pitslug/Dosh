// Money is integer cents everywhere. Nothing in this module uses floating point
// for an amount: sums are evaluated as exact fractions of BigInts and rounded
// to whole cents once, at the end.

const MINUS = '−';
const dollarsFormat = new Intl.NumberFormat('en-AU', { maximumFractionDigits: 0 });

/** Formats cents as en-AU dollars with a real minus sign, e.g. −$45.50. */
export function formatMoney(cents: number, wholeDollars = false): string {
  const negative = cents < 0;
  const abs = Math.abs(cents);
  const dollars = dollarsFormat.format(Math.floor(abs / 100));
  const fraction = wholeDollars ? '' : '.' + String(abs % 100).padStart(2, '0');
  return (negative ? MINUS + '$' : '$') + dollars + fraction;
}

/** Cents as a plain amount for an input box, e.g. 160000 -> "1600.00". */
export function centsToEntry(cents: number): string {
  const abs = Math.abs(cents);
  return (cents < 0 ? '-' : '') + Math.floor(abs / 100) + '.' + String(abs % 100).padStart(2, '0');
}

// ---------- "type a sum" ----------

interface Fraction { n: bigint; d: bigint } // d is always > 0

type Token = { kind: 'num'; value: Fraction } | { kind: 'op'; op: '+' | '-' | '*' | '/' | '(' | ')' };

const ALLOWED = /^[\d.+\-*/()]+$/;
const NUMBER = /^(\d+\.?\d*|\.\d+)/;

function fractionFromDecimal(text: string): Fraction {
  const [whole = '', frac = ''] = text.split('.');
  return { n: BigInt((whole || '0') + frac), d: 10n ** BigInt(frac.length) };
}

function tokenise(text: string): Token[] | null {
  const out: Token[] = [];
  let i = 0;
  while (i < text.length) {
    const ch = text.charAt(i);
    if ('+-*/()'.includes(ch)) {
      out.push({ kind: 'op', op: ch as '+' | '-' | '*' | '/' | '(' | ')' });
      i++;
      continue;
    }
    const m = NUMBER.exec(text.slice(i));
    if (!m) return null;
    out.push({ kind: 'num', value: fractionFromDecimal(m[0]) });
    i += m[0].length;
  }
  return out;
}

const add = (a: Fraction, b: Fraction): Fraction => ({ n: a.n * b.d + b.n * a.d, d: a.d * b.d });
const sub = (a: Fraction, b: Fraction): Fraction => ({ n: a.n * b.d - b.n * a.d, d: a.d * b.d });
const mul = (a: Fraction, b: Fraction): Fraction => ({ n: a.n * b.n, d: a.d * b.d });
function div(a: Fraction, b: Fraction): Fraction | null {
  if (b.n === 0n) return null;
  const sign = b.n < 0n ? -1n : 1n;
  return { n: a.n * b.d * sign, d: a.d * b.n * sign };
}

/** Recursive-descent evaluator: expr = term (+|- term)*, term = unary (*|/ unary)*, unary = -unary | primary. */
function evaluate(tokens: Token[]): Fraction | null {
  let pos = 0;
  const peekOp = (): string | null => {
    const t = tokens[pos];
    return t && t.kind === 'op' ? t.op : null;
  };

  function primary(): Fraction | null {
    const t = tokens[pos];
    if (!t) return null;
    if (t.kind === 'num') { pos++; return t.value; }
    if (t.op !== '(') return null;
    pos++;
    const inner = expr();
    if (inner === null || peekOp() !== ')') return null;
    pos++;
    return inner;
  }
  function unary(): Fraction | null {
    if (peekOp() === '-') {
      pos++;
      const v = unary();
      return v === null ? null : { n: -v.n, d: v.d };
    }
    return primary();
  }
  function term(): Fraction | null {
    let left = unary();
    while (left !== null) {
      const op = peekOp();
      if (op !== '*' && op !== '/') break;
      pos++;
      const right = unary();
      if (right === null) return null;
      left = op === '*' ? mul(left, right) : div(left, right);
    }
    return left;
  }
  function expr(): Fraction | null {
    let left = term();
    while (left !== null) {
      const op = peekOp();
      if (op !== '+' && op !== '-') break;
      pos++;
      const right = term();
      if (right === null) return null;
      left = op === '+' ? add(left, right) : sub(left, right);
    }
    return left;
  }

  const result = expr();
  return result !== null && pos === tokens.length ? result : null;
}

/** Rounds a fraction of dollars to whole cents, half away from zero. */
function toCents(value: Fraction): number | null {
  const negative = value.n < 0n;
  const num = (negative ? -value.n : value.n) * 100n;
  let q = num / value.d;
  if ((num % value.d) * 2n >= value.d) q += 1n;
  const cents = negative ? -q : q;
  if (cents > BigInt(Number.MAX_SAFE_INTEGER) || cents < -BigInt(Number.MAX_SAFE_INTEGER)) return null;
  return Number(cents);
}

/** Longest text read as an amount. Longer input is refused, so deep nesting cannot exhaust the parser. */
export const MAX_ENTRY_LENGTH = 64;

/**
 * Commas are allowed only as thousands separators: one to three digits, then
 * groups of exactly three, before any decimal point. "1,250.50" is fine;
 * "1,5" or "12,34" is refused rather than read as 15 or 1234.
 */
function commasAreThousands(text: string): boolean {
  const numbers = text.match(/[\d,]*\.?\d*/g) ?? [];
  return numbers.every((n) => !n.includes(',') || /^\d{1,3}(,\d{3})+(\.\d*)?$/.test(n));
}

/**
 * "Type a sum" into an amount. A leading operator applies to the current
 * amount ("+23.15" adds, "-10" takes away, "*2" doubles, "/2" halves); anything
 * else replaces it ("450", "400+50"). Returns integer cents, or null when the
 * text cannot be read.
 */
export function parseAmountEntry(text: string, currentCents: number): number | null {
  if (text.length > MAX_ENTRY_LENGTH) return null;
  const spaced = text.replace(/[$\s]/g, '').replace(/^=/, '');
  if (!commasAreThousands(spaced)) return null;
  const cleaned = spaced.replace(/,/g, '');
  if (!cleaned || !ALLOWED.test(cleaned)) return null;
  const tokens = tokenise(cleaned);
  if (!tokens) return null;
  if ('+-*/'.includes(cleaned.charAt(0))) {
    if (!Number.isSafeInteger(currentCents)) return null;
    tokens.unshift({ kind: 'num', value: { n: BigInt(currentCents), d: 100n } });
  }
  const value = evaluate(tokens);
  return value === null ? null : toCents(value);
}

/** Reads a yearly interest rate such as "5.50" or "5.5%" into basis points (550). */
export function parseRateBasisPoints(text: string): number | null {
  if (text.length > MAX_ENTRY_LENGTH) return null;
  const cleaned = text.replace(/[\s%]/g, '');
  if (!/^(\d+(\.\d{0,2})?|\.\d{1,2})$/.test(cleaned)) return null;
  const value = fractionFromDecimal(cleaned);
  return toCents(value);
}

/**
 * The signed form of `parseRateBasisPoints`, for a growth that may be negative (SPEC 4.27): a leading minus (or the real
 * minus sign) before a rate it reads, so "-2.5%" is -250. Nothing else is read differently.
 */
export function parseSignedRateBasisPoints(text: string): number | null {
  const m = /^\s*[-\u2212]/.exec(text);
  if (!m) return parseRateBasisPoints(text);
  const bp = parseRateBasisPoints(text.slice(m[0].length));
  return bp === null ? null : bp === 0 ? 0 : -bp;
}
