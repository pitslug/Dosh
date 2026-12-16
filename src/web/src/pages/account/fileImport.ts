// Bank file import's words and the columns step's choices (docs/SPEC.md 4.31 "Web"; mockups/register.html, "Bank file import").
// Every count, date and problem comes from the server's preview; the client only words them and turns the selects above the
// columns into the columns it sends.
import type { BankFileColumns, BankFileDateOrder, FileImportPreview, FileImportResult } from '../../api/types';
import { shortDate, shortDateYear } from '../../dates';

export type ColumnChoice = 'date' | 'amount' | 'out' | 'in' | 'description' | 'note' | 'skip';
export const COLUMN_CHOICES: readonly ColumnChoice[] = ['date', 'amount', 'out', 'in', 'description', 'note', 'skip'];
export const COLUMN_CHOICE_NAME: Record<ColumnChoice, string> = {
  date: 'Date', amount: 'Amount', out: 'Out', in: 'In', description: 'Description', note: 'Note', skip: 'Leave out',
};
export const DATE_ORDERS: readonly [BankFileDateOrder, string][] = [
  ['dayMonthYear', 'day/month/year'], ['yearMonthDay', 'year-month-day'], ['monthDayYear', 'month/day/year'],
];

/** The mock-up's words for choices the selects can make but no columns can carry; anything else is the server's to judge. */
export const CHOOSE_DATE = 'Choose which column is Date.';
export const CHOOSE_DESCRIPTION = 'Choose which column is Description.';
export const CHOOSE_ONCE = 'Each choice can be used once.';

export const FILE_IMPORT_TEXT = {
  button: 'Import',
  buttonTitle: 'Import a bank file',
  chooseTitle: (account: string) => `Import a bank file into ${account}`,
  drop: 'Drop a CSV or OFX file here',
  or: 'or',
  choose: 'Choose a file',
  chooseNote: (account: string) => `Export it from your bank's website. Transactions already in ${account} are left out, so a file that overlaps an earlier one is fine.`,
  columnsTitle: 'Columns in this file',
  guessed: (account: string) => `These are a guess from the file. Check them; ${account} keeps them for its next import.`,
  saved: (account: string) => `${account}'s columns from last time. A change is kept for its next import.`,
  headings: 'First row is headings',
  dates: 'Dates',
  reverse: 'Reverse amounts',
  reverseNote: 'Tick Reverse amounts if your bank shows money out as a positive figure.',
  previewTitle: (account: string) => `Import into ${account}`,
  nothingTitle: 'Nothing new in this file',
  waitingNote: 'They come in waiting for approval, so you can look them over in the register. Your payee rules apply, and any that match a transaction you typed join it.',
  checking: 'Reading the file…',
  lost: 'No answer came back, so the import may or may not have happened. Preview again to see where things stand.',
  deletedLabel: 'Transactions you deleted',
} as const;

const plural = (n: number, one: string, many: string) => `${n} ${n === 1 ? one : many}`;

/** How many columns the step shows: the columns' width, else the widest of the first lines; 2 to 50. */
export function shownWidth(p: FileImportPreview): number {
  const widest = Math.max(0, ...p.firstLines.map((l) => l.length));
  return Math.min(50, Math.max(2, p.columns?.width ?? widest));
}

/** The select above each column, from the columns the server used. */
export function choicesOf(c: BankFileColumns | null, width: number): ColumnChoice[] {
  const choices = Array.from({ length: width }, (): ColumnChoice => 'skip');
  if (!c) return choices;
  const put = (i: number | null, what: ColumnChoice) => { if (i !== null && i >= 0 && i < width) choices[i] = what; };
  put(c.date, 'date'); put(c.amount, 'amount'); put(c.out, 'out'); put(c.in, 'in'); put(c.description, 'description'); put(c.note, 'note');
  return choices;
}

export interface ColumnOptions { hasHeadings: boolean; dateOrder: BankFileDateOrder; reverseAmounts: boolean }

/** The columns the selects make, `width` the number shown, or the mock-up's words for what columns cannot carry. */
export function columnsFrom(choices: readonly ColumnChoice[], o: ColumnOptions): { columns: BankFileColumns } | { problem: string } {
  const used = choices.filter((c) => c !== 'skip');
  if (new Set(used).size !== used.length) return { problem: CHOOSE_ONCE };
  const at = (what: ColumnChoice) => { const i = choices.indexOf(what); return i < 0 ? null : i; };
  const date = at('date'), description = at('description');
  if (date === null) return { problem: CHOOSE_DATE };
  if (description === null) return { problem: CHOOSE_DESCRIPTION };
  return {
    columns: {
      hasHeadings: o.hasHeadings, date, amount: at('amount'), out: at('out'), in: at('in'), description, note: at('note'),
      dateOrder: o.dateOrder, reverseAmounts: o.reverseAmounts, width: choices.length,
    },
  };
}

/** "Date, Amount, Description": the chosen columns in the file's order. */
export const columnsLine = (c: BankFileColumns): string =>
  choicesOf(c, c.width).filter((x) => x !== 'skip').map((x) => COLUMN_CHOICE_NAME[x]).join(', ');

/** "9 Dec to 15 Dec 2026", the year once when both share it. */
export function dateSpan(first: string, last: string): string {
  return first.slice(0, 4) === last.slice(0, 4) ? `${shortDate(first)} to ${shortDateYear(last)}` : `${shortDateYear(first)} to ${shortDateYear(last)}`;
}

/** "Reads all 10 rows, 9 Dec to 15 Dec 2026." */
export function readsLine(p: FileImportPreview): string {
  const span = p.firstDate && p.lastDate ? `, ${dateSpan(p.firstDate, p.lastDate)}` : '';
  return `Reads all ${plural(p.counts.rows, 'row', 'rows')}${span}.`;
}

/** The preview's sentence after the bold count: what is here and what was left out, in the server's figures. */
export function restLine(p: FileImportPreview): string {
  const { alreadyHere, skippedFeed, skippedZero } = p.counts;
  const feed = skippedFeed && p.feedThrough ? ` ${skippedFeed} left out: the bank feed brought ${skippedFeed === 1 ? 'it' : 'them'} (to ${shortDate(p.feedThrough)}).` : '';
  const zero = skippedZero ? ` ${skippedZero} left out: ${skippedZero === 1 ? 'its amount is' : 'their amounts are'} zero.` : '';
  return `${alreadyHere} already here.${feed}${zero}`;
}

/** The bold part: "{n} new transactions", or "Nothing new in this file." */
export const newCount = (p: FileImportPreview): string =>
  p.counts.new === 0 ? 'Nothing new in this file.' : plural(p.counts.new, 'new transaction', 'new transactions');

/** After the bold count: ", 9 Dec to 15 Dec 2026." (the file's first and last dates), or nothing when no row is new. */
export const newSpan = (p: FileImportPreview): string =>
  p.counts.new === 0 ? '' : p.firstDate && p.lastDate ? `, ${dateSpan(p.firstDate, p.lastDate)}.` : '.';

/** "All 4 of its transactions are already in Everyday." when every row is here; otherwise the counts. */
export const nothingLine = (p: FileImportPreview, account: string): string =>
  p.counts.alreadyHere === p.counts.rows ? `All ${p.counts.rows} of its transactions are already in ${account}.` : restLine(p);

/** What Import writes: the new rows, and the deleted ones while ticked. */
export const importCount = (p: FileImportPreview, back: boolean): number => p.counts.new + (back ? p.counts.deletedEarlier : 0);
export const importButton = (n: number): string => `Import ${plural(n, 'transaction', 'transactions')}`;
export const bringBack = (n: number): string => `Bring back ${n} you deleted`;
export const listedNote = (shown: number, all: number): string => `Showing the first ${shown} of ${all}.`;
/** Neither new rows nor deleted ones: the file holds nothing to import. */
export const nothingAtAll = (p: FileImportPreview): boolean => p.counts.new === 0 && p.counts.deletedEarlier === 0;

/** The toast after an import, from its answer. */
export function importedToast(r: FileImportResult): string {
  const n = r.imported + r.restored;
  const joined = r.matched ? `${plural(r.matched, 'transaction', 'transactions')} joined ${r.matched === 1 ? 'one' : 'ones'} you typed.` : '';
  if (n === 0) return joined || 'Nothing was imported.';
  const main = n === 1 ? "1 transaction imported. It's waiting for approval." : `${n} transactions imported. They're waiting for approval.`;
  return joined ? `${main} ${joined}` : main;
}
