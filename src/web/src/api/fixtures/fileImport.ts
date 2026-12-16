// The invented server's bank file import (docs/SPEC.md 4.31): src/Api/FileImport's preview and import, with their statuses,
// codes and words (pinned by fileImport.test.ts, which reads the server's files). The reading is minimal but in the server's
// shape: the format judged from the text, never the name; a CSV split into cells with quotes, its columns guessed once per
// account and saved by the first import; an OFX's STMTTRN rows; a row named by its account, date, amount and occurrence; a
// row held in a tombstone offered back; a linked account's rows up to the feed's newest posted date skipped.
import { ApiError } from '../api';
import { takesBankFeed } from '../../bankFeed/logic';
import type { AccountGroup, BankFileColumns, BankFileDateOrder, FileImportPreview, FileImportPreviewRequest, FileImportRequest, FileImportResult, IsoDate } from '../types';

// FileImportService.cs
export const FILE_KIND_TEXT = 'A bank file goes into a cash account, a card or a loan, not a tracking account.';
export const FILE_CLOSED_TEXT = 'This account is closed. Reopen it before importing a file.';
export const FILE_CHANGED_TEXT = 'This account changed since the preview. Preview again.';
export const FILE_TOO_LARGE_TEXT = 'A file can be at most 5 MB.';
export const FILE_NONE_TEXT = 'Choose a file to import.';
export const FILE_HASH_TEXT = 'Preview the file first: planHash is required.';
// BankFileReader.cs, OfxReader.cs
export const FILE_UNREADABLE_TEXT = 'This file could not be read. Choose a CSV or OFX file exported from your bank.';
export const FILE_ONE_COLUMN_TEXT = 'This file could not be read: its first line has only one column. Choose a CSV or OFX file exported from your bank.';
export const FILE_NO_ROWS_TEXT = 'This file has no transactions.';
export const FILE_MANY_TEXT = 'This file holds more than one account. Export one account at a time.';
export const fileCurrencyText = (currency: string) => `This file is in ${currency}, not Australian dollars. Only Australian dollar accounts can be imported.`;
export const FILE_GUESS_FAILED_TEXT = 'The columns could not be worked out from this file. Choose which column is which.';
// CsvRows.cs
export const FILE_CHOOSE_AMOUNT_TEXT = 'Choose which column is the Amount, or which are Out and In.';
export const FILE_ONE_THING_TEXT = 'Each column can be chosen for one thing only.';
export const FILE_NO_SUCH_COLUMN_TEXT = "Each chosen column must be one of the file's columns.";
export const FILE_WIDTH_TEXT = 'A file can be read with 2 to 50 columns.';
// BankFeedConnectEndpoints.cs
export const FILE_FEED_BUSY_TEXT = 'This bank feed is already being updated.';

export const FILE_CODES = {
  tooLarge: 'file_too_large', unreadable: 'file_unreadable', noRows: 'file_no_rows', currency: 'file_currency',
  manyAccounts: 'file_many_accounts', accountKind: 'file_account_kind', changed: 'file_import_changed', busy: 'bank_feed_busy',
} as const;

const MAX_BYTES = 5 * 1024 * 1024;
const MAX_CENTS = 1_000_000_000_000;
const MAX_DELETED_LISTED = 500;

/** Tests only: where the bank file import starts. */
export interface FixtureFileImportSeed {
  /** Saved columns, by account id, as a first import leaves them. */
  columns?: Record<string, BankFileColumns>;
  /** A linked account's newest posted date, by account id (default: the day before its last pull). */
  feedThrough?: Record<string, IsoDate | null>;
  /**
   * The next import answers 409 file_import_changed, as when the account changed since the preview; with `savedColumns`,
   * another import saved those columns for the account meanwhile.
   */
  changedOnce?: boolean | { savedColumns: BankFileColumns };
  /** A pull holds the linked account's connection: an import answers 409 bank_feed_busy. */
  feedBusy?: boolean;
}

export interface FileRow { line: number; date: IsoDate; amountCents: number; payeeText: string; memo: string }

interface Deps {
  account: (id: string) => { group: AccountGroup; isClosed: boolean } | undefined;
  /** The linked account's newest posted date, or null (not linked). */
  newestPosted: (accountId: string) => IsoDate | null;
  linked: (accountId: string) => boolean;
  stored: (accountId: string, importId: string) => boolean;
  tombstoned: (accountId: string, importId: string) => boolean;
  /** Adds the row through the fed path; `restoring` removes its tombstone in the same write. */
  add: (accountId: string, importId: string, row: FileRow, restoring: boolean) => void;
}

interface Read {
  format: 'csv' | 'ofx'; rows: FileRow[]; zero: number; columns: BankFileColumns | null; guessed: boolean; problem: string | null; firstLines: string[][];
}

const bad = (words: string, code: string | null = null) => new ApiError(400, words, null, code);
const clean = (text: string) => text.replace(/[\s\p{Cc}]+/gu, ' ').trim();
const shown = (text: string) => clean(text).slice(0, 40);
const ORDER_WORDS: Record<BankFileDateOrder, string> = { dayMonthYear: 'day/month/year', yearMonthDay: 'year-month-day', monthDayYear: 'month/day/year' };

/** BankFileValues: digits with an optional sign, `$` and thousands commas, at most two decimals (more when all zero), or brackets for money out. */
function readAmount(text: string): number | 'no' | 'beyond' {
  let s = text.trim().replace(/\$/g, '').replace(/,/g, '');
  let sign = 1;
  if (/^\(.*\)$/.test(s)) { sign = -1; s = s.slice(1, -1).trim(); }
  if (s.startsWith('-')) { sign = -sign; s = s.slice(1); } else if (s.startsWith('+')) s = s.slice(1);
  const m = /^(\d+)(?:\.(\d+))?$/.exec(s);
  if (!m) return 'no';
  const fraction = (m[2] ?? '').replace(/0+$/, '');
  if (fraction.length > 2 && !/^\d{2}0*$/.test(m[2] ?? '')) return 'no';
  const whole = m[1] ?? '0';
  if (whole.length > 13) return 'beyond';
  const cents = Number(whole) * 100 + Number((m[2] ?? '').slice(0, 2).padEnd(2, '0'));
  if (cents > MAX_CENTS) return 'beyond';
  return sign * cents;
}

function readDate(text: string, order: BankFileDateOrder): IsoDate | null {
  const parts = text.trim().split(/[/.-]/);
  if (parts.length !== 3 || parts.some((p) => !/^\d+$/.test(p))) return null;
  const [a, b, c] = parts.map(Number) as [number, number, number];
  const [y, m, d] = order === 'yearMonthDay' ? [a, b, c] : order === 'monthDayYear' ? [c, a, b] : [c, b, a];
  if (y < 1900 || y > 2999 || m < 1 || m > 12 || d < 1 || d > new Date(y, m, 0).getDate()) return null;
  return `${String(y).padStart(4, '0')}-${String(m).padStart(2, '0')}-${String(d).padStart(2, '0')}`;
}

/** RFC 4180 cells of one line. */
function cells(line: string): string[] {
  const out: string[] = [];
  let cell = '', quoted = false, i = 0;
  while (i < line.length) {
    const ch = line[i];
    if (quoted) {
      if (ch === '"' && line[i + 1] === '"') { cell += '"'; i += 2; continue; }
      if (ch === '"') { quoted = false; i++; continue; }
      cell += ch; i++; continue;
    }
    if (ch === '"' && cell.trim() === '') { quoted = true; cell = ''; i++; continue; }
    if (ch === ',') { out.push(cell); cell = ''; i++; continue; }
    cell += ch; i++;
  }
  out.push(cell);
  return out;
}

const linesOf = (text: string) => text.split(/\r\n|\n|\r/).map((t, i) => ({ n: i + 1, t })).filter((l) => l.t.trim() !== '');

/** CsvRows.Problem: words for columns that could never read any file. */
function columnsProblem(c: BankFileColumns): string | null {
  if (c.width < 2 || c.width > 50) return FILE_WIDTH_TEXT;
  if ((c.amount !== null) === (c.out !== null || c.in !== null)) return FILE_CHOOSE_AMOUNT_TEXT;
  const chosen = [c.date, c.amount, c.out, c.in, c.description, c.note].filter((x): x is number => x !== null);
  if (chosen.some((i) => i < 0 || i >= c.width)) return FILE_NO_SUCH_COLUMN_TEXT;
  if (new Set(chosen).size !== chosen.length) return FILE_ONE_THING_TEXT;
  return null;
}

/** The lines under the columns: the rows, or the words for the first line that does not read. */
function under(lines: { n: number; t: string }[], c: BankFileColumns): { rows: FileRow[]; zero: number; problem: string | null } {
  const problem = columnsProblem(c);
  if (problem) return { rows: [], zero: 0, problem };
  const data = c.hasHeadings ? lines.slice(1) : lines;
  if (data.length === 0) throw bad(FILE_NO_ROWS_TEXT, FILE_CODES.noRows);
  const rows: FileRow[] = [];
  let zero = 0;
  const fail = (words: string) => ({ rows: [], zero: 0, problem: words });
  for (const { n, t } of data) {
    let cs = cells(t);
    if (cs.length < c.width) return fail(cs.length === 1 ? `Line ${n} has only 1 column.` : `Line ${n} has only ${cs.length} columns.`);
    if (cs.length > c.width) {
      if (c.description !== c.width - 1) return fail(`Line ${n} has ${cs.length} columns, more than the ${c.width} chosen.`);
      cs = [...cs.slice(0, c.width - 1), cs.slice(c.width - 1).join(',')];
    }
    const dateText = cs[c.date] ?? '';
    if (!dateText.trim()) return fail(`Line ${n} has no date.`);
    const date = readDate(dateText, c.dateOrder);
    if (!date) return fail(`Line ${n}: "${shown(dateText)}" is not a date in ${ORDER_WORDS[c.dateOrder]}.`);
    let cents: number;
    if (c.amount !== null) {
      const text = cs[c.amount] ?? '';
      if (!text.trim()) return fail(`Line ${n} has no amount.`);
      const a = readAmount(text);
      if (typeof a !== 'number') return fail(`Line ${n}: "${shown(text)}" is not an amount.`);
      cents = c.reverseAmounts ? -a : a;
    } else {
      const read = (i: number | null) => (i === null || !(cs[i] ?? '').trim() ? null : readAmount(cs[i] ?? ''));
      const out = read(c.out), into = read(c.in);
      if (out === null && into === null) return fail(`Line ${n} has no amount in Out or In.`);
      if (typeof out === 'string') return fail(`Line ${n}: "${shown(cs[c.out ?? 0] ?? '')}" is not an amount.`);
      if (typeof into === 'string') return fail(`Line ${n}: "${shown(cs[c.in ?? 0] ?? '')}" is not an amount.`);
      if (out && into) return fail(`Line ${n} has an amount in both Out and In.`);
      cents = (into ?? 0) - Math.abs(out ?? 0);
    }
    if (cents === 0) { zero++; continue; }
    rows.push({ line: n, date, amountCents: cents, payeeText: clean(cs[c.description] ?? '').slice(0, 100), memo: c.note === null ? '' : clean(cs[c.note] ?? '').slice(0, 500) });
  }
  if (rows.length === 0) throw bad(FILE_NO_ROWS_TEXT, FILE_CODES.noRows);
  return { rows, zero, problem: null };
}

/** A minimal CsvGuess: the date column, the amount column, the longest text; headings when the first line's do not read. */
function guess(lines: { n: number; t: string }[]): { columns: BankFileColumns; ok: boolean } {
  const width = Math.min(Math.min(...lines.map((l) => cells(l.t).length)), 50);
  for (const headings of [false, true]) {
    const data = (headings ? lines.slice(1) : lines).map((l) => cells(l.t));
    if (data.length === 0) continue;
    const column = (i: number) => data.map((r) => r[i] ?? '');
    const all = Array.from({ length: width }, (_, i) => i);
    let date = -1, order: BankFileDateOrder = 'dayMonthYear';
    for (const i of all) {
      const o = (['dayMonthYear', 'yearMonthDay', 'monthDayYear'] as const).find((x) => column(i).every((v) => readDate(v, x)));
      if (o) { date = i; order = o; break; }
    }
    const amount = all.find((i) => i !== date && column(i).every((v) => typeof readAmount(v) === 'number'));
    const text = all.filter((i) => i !== date && i !== amount)
      .sort((a, b) => column(b).join('').length - column(a).join('').length)[0];
    if (date >= 0 && amount !== undefined && text !== undefined) {
      const columns: BankFileColumns = { hasHeadings: headings, date, amount, out: null, in: null, description: text, note: null, dateOrder: order, reverseAmounts: false, width };
      if (under(lines, columns).problem === null) return { columns, ok: true };
    }
  }
  return { columns: { hasHeadings: false, date: 0, amount: 1, out: null, in: null, description: 2, note: null, dateOrder: 'dayMonthYear', reverseAmounts: false, width: Math.max(width, 3) }, ok: false };
}

function readCsv(text: string, given: BankFileColumns | null): Read {
  const lines = linesOf(text);
  if (lines.length === 0) throw bad(FILE_NO_ROWS_TEXT, FILE_CODES.noRows);
  if (cells(lines[0]?.t ?? '').length < 2) throw bad(FILE_ONE_COLUMN_TEXT, FILE_CODES.unreadable);
  const firstLines = lines.slice(0, 5).map((l) => cells(l.t).slice(0, 50).map((c) => clean(c).slice(0, 100)));
  const base = { format: 'csv' as const, firstLines };
  if (given) {
    const r = under(lines, given);
    return { ...base, rows: r.rows, zero: r.zero, columns: given, guessed: false, problem: r.problem };
  }
  const g = guess(lines);
  if (!g.ok) return { ...base, rows: [], zero: 0, columns: g.columns, guessed: true, problem: FILE_GUESS_FAILED_TEXT };
  const r = under(lines, g.columns);
  return { ...base, rows: r.rows, zero: r.zero, columns: g.columns, guessed: true, problem: r.problem };
}

const element = (block: string, name: string) => {
  const m = new RegExp(`<${name}>([^<\\r\\n]*)`, 'i').exec(block);
  return m ? clean(m[1] ?? '') : '';
};

/** A minimal OfxReader: CURDEF, one statement, each STMTTRN's DTPOSTED, TRNAMT, NAME and MEMO. */
function readOfx(text: string): Read {
  const statements = (text.match(/<(STMTRS|CCSTMTRS)>/gi) ?? []).length;
  if (statements > 1) throw bad(FILE_MANY_TEXT, FILE_CODES.manyAccounts);
  const currency = element(text, 'CURDEF');
  if (currency && currency.toUpperCase() !== 'AUD') throw bad(fileCurrencyText(currency), FILE_CODES.currency);
  const blocks = text.split(/<STMTTRN>/i).slice(1);
  const rows: FileRow[] = [];
  let zero = 0;
  blocks.forEach((block, i) => {
    const place = i + 1;
    const fail = (what: string) => bad(`Transaction ${place} in this file could not be read: ${what}`, FILE_CODES.unreadable);
    const posted = element(block, 'DTPOSTED');
    if (!posted) throw fail('it has no date.');
    const date = /^\d{8}/.test(posted) ? readDate(`${posted.slice(0, 4)}-${posted.slice(4, 6)}-${posted.slice(6, 8)}`, 'yearMonthDay') : null;
    if (!date) throw fail(`"${shown(posted)}" is not a date.`);
    const amountText = element(block, 'TRNAMT');
    if (!amountText) throw fail('it has no amount.');
    const cents = readAmount(amountText);
    if (typeof cents !== 'number') throw fail(`"${shown(amountText)}" is not an amount.`);
    if (cents === 0) { zero++; return; }
    const name = element(block, 'NAME'), memo = element(block, 'MEMO');
    rows.push({ line: place, date, amountCents: cents, payeeText: (name || memo).slice(0, 100), memo: name ? memo.slice(0, 500) : '' });
  });
  // As OfxReader: a file with no row that is not zero has no transactions.
  if (rows.length === 0) throw bad(FILE_NO_ROWS_TEXT, FILE_CODES.noRows);
  return { format: 'ofx', rows, zero, columns: null, guessed: false, problem: null, firstLines: [] };
}

/** FNV-1a over the plan's text, as base 36: stands in for the server's SHA-256. */
function hashOf(text: string): string {
  let h = 0x811c9dc5;
  for (let i = 0; i < text.length; i++) { h ^= text.charCodeAt(i); h = Math.imul(h, 0x01000193) >>> 0; }
  return h.toString(36);
}

async function textOf(file: Blob): Promise<string> {
  if (typeof file.text === 'function') return file.text();
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(String(reader.result));
    reader.onerror = () => reject(reader.error);
    reader.readAsText(file);
  });
}

export function fixtureFileImport(d: Deps, seed: FixtureFileImportSeed = {}) {
  const saved = new Map<string, BankFileColumns>(Object.entries(seed.columns ?? {}));
  let changedOnce = seed.changedOnce ?? false;

  const requireAccount = (id: string) => {
    const a = d.account(id);
    if (!a) throw new ApiError(404, `There is no account with id ${id}.`);
    if (!takesBankFeed(a.group)) throw bad(FILE_KIND_TEXT, FILE_CODES.accountKind);
    if (a.isClosed) throw bad(FILE_CLOSED_TEXT, FILE_CODES.accountKind);
  };

  async function plan(accountId: string, req: FileImportPreviewRequest) {
    if (!req.file) throw bad(FILE_NONE_TEXT);
    if (req.file.size > MAX_BYTES) throw bad(FILE_TOO_LARGE_TEXT, FILE_CODES.tooLarge);
    const text = (await textOf(req.file)).replace(/^\uFEFF/, '');
    if (text.includes('\0')) throw bad(FILE_UNREADABLE_TEXT, FILE_CODES.unreadable);
    const ofx = /^\s*OFXHEADER/i.test(text) || /<OFX[\s>]/i.test(text);
    const read = ofx ? readOfx(text) : readCsv(text, req.columns ?? saved.get(accountId) ?? null);
    const through = seed.feedThrough && accountId in seed.feedThrough ? seed.feedThrough[accountId] ?? null : d.newestPosted(accountId);
    const seen = new Map<string, number>();
    const planned = read.rows.map((row) => {
      const key = `${row.date}|${row.amountCents}`;
      const occurrence = (seen.get(key) ?? 0) + 1;
      seen.set(key, occurrence);
      const importId = `file:${accountId}|${key}|${occurrence}`;
      const fate = through !== null && row.date <= through ? 'feed' as const
        : d.stored(accountId, importId) ? 'here' as const : d.tombstoned(accountId, importId) ? 'deleted' as const : 'new' as const;
      return { row, importId, fate };
    });
    const count = (f: string) => planned.filter((p) => p.fate === f).length;
    const dates = planned.map((p) => p.row.date).sort();
    const counts = { rows: planned.length + read.zero, new: count('new'), alreadyHere: count('here'), deletedEarlier: count('deleted'), skippedZero: read.zero, skippedFeed: count('feed') };
    const hashText = [accountId, JSON.stringify(read.columns), ...planned.filter((p) => p.fate === 'new' || p.fate === 'deleted').map((p) => `${p.fate} ${p.importId} ${p.row.amountCents}`)].join('\n');
    const preview: FileImportPreview = {
      format: read.format, columns: read.columns, columnsGuessed: read.guessed, columnsProblem: read.problem, firstLines: read.firstLines,
      firstDate: dates[0] ?? null, lastDate: dates[dates.length - 1] ?? null, counts, feedThrough: counts.skippedFeed > 0 ? through : null,
      deleted: planned.filter((p) => p.fate === 'deleted').slice(0, MAX_DELETED_LISTED).map((p) => ({ date: p.row.date, payeeText: p.row.payeeText, amountCents: p.row.amountCents })),
      planHash: read.problem === null ? hashOf(hashText) : null,
    };
    return { read, planned, preview };
  }

  return {
    async preview(accountId: string, req: FileImportPreviewRequest): Promise<FileImportPreview> {
      requireAccount(accountId);
      return (await plan(accountId, req)).preview;
    },

    async importFile(accountId: string, req: FileImportRequest): Promise<FileImportResult> {
      requireAccount(accountId);
      if (!req.file) throw bad(FILE_NONE_TEXT);
      if (!req.planHash?.trim()) throw bad(FILE_HASH_TEXT);
      if (seed.feedBusy && d.linked(accountId)) throw new ApiError(409, FILE_FEED_BUSY_TEXT, null, FILE_CODES.busy);
      const { read, planned, preview } = await plan(accountId, req);
      if (changedOnce) {
        if (typeof changedOnce === 'object') saved.set(accountId, changedOnce.savedColumns);
        changedOnce = false;
        throw new ApiError(409, FILE_CHANGED_TEXT, null, FILE_CODES.changed);
      }
      if (preview.planHash === null || preview.planHash !== req.planHash.trim()) throw new ApiError(409, FILE_CHANGED_TEXT, null, FILE_CODES.changed);
      let imported = 0, restored = 0;
      for (const p of planned) {
        if (p.fate === 'new') { d.add(accountId, p.importId, p.row, false); imported++; }
        else if (p.fate === 'deleted' && req.restoreDeleted) { d.add(accountId, p.importId, p.row, true); restored++; }
      }
      if (read.format === 'csv' && read.columns) saved.set(accountId, read.columns);
      return { imported, restored, matched: 0, alreadyHere: preview.counts.alreadyHere, skippedFeed: preview.counts.skippedFeed, skippedZero: preview.counts.skippedZero };
    },
  };
}
