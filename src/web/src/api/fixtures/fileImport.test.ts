import { describe, expect, it } from 'vitest';
import { createFixtureApi, FIXTURE_BUDGET_ID, type FixtureOptions } from '.';
import type { ApiError } from '../api';
import {
  FILE_CHANGED_TEXT, FILE_CHOOSE_AMOUNT_TEXT, FILE_CLOSED_TEXT, FILE_FEED_BUSY_TEXT, FILE_GUESS_FAILED_TEXT, FILE_HASH_TEXT, FILE_KIND_TEXT,
  FILE_MANY_TEXT, FILE_NO_ROWS_TEXT, FILE_NO_SUCH_COLUMN_TEXT, FILE_NONE_TEXT, FILE_ONE_COLUMN_TEXT, FILE_ONE_THING_TEXT, FILE_TOO_LARGE_TEXT,
  FILE_UNREADABLE_TEXT, FILE_WIDTH_TEXT,
} from './fileImport';

// The invented server's bank file import (docs/SPEC.md 4.31): its words checked against the server's files on disk, and its
// answers in the server's shapes, statuses and codes.

async function serverSource(): Promise<string> {
  const nodeFs = 'node:fs';
  const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
  const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
  return ['FileImport/FileImportFeature.cs', 'FileImport/BankFileRead.cs', 'FileImport/BankFileReader.cs', 'FileImport/CsvRows.cs', 'FileImport/OfxReader.cs', 'BankFeed/BankFeedConnectEndpoints.cs']
    .map((f) => fs.readFileSync(`${cwd}/../Api/${f}`, 'utf8')).join(' ');
}

const CSV = '07/12/2026,"-42.10",BANKSIA BAKERY SEAVIEW\n08/12/2026,"-6.50",PIER COFFEE CO\n08/12/2026,"-6.50",PIER COFFEE CO\n09/12/2026,"0.00",FEE REVERSAL\n09/12/2026,"1250.00",SALARY WATTLE WORKS\n';
const OFX = `OFXHEADER:100
<OFX><BANKMSGSRSV1><STMTTRNRS><STMTRS><CURDEF>AUD<BANKTRANLIST>
<STMTTRN><DTPOSTED>20261207<TRNAMT>-42.10<NAME>BANKSIA BAKERY SEAVIEW</STMTTRN>
<STMTTRN><DTPOSTED>20261208<TRNAMT>-6.50<NAME>PIER COFFEE CO<MEMO>CARD 0000</STMTTRN>
</BANKTRANLIST></STMTRS></STMTTRNRS></BANKMSGSRSV1></OFX>`;
const file = (text: string, name = 'export.csv') => new File([text], name);
const budget = (options: FixtureOptions = {}) => createFixtureApi({ signedIn: true, viewer: 'admin', ...options }).forBudget(FIXTURE_BUDGET_ID);
const refusal = async (p: Promise<unknown>) => {
  const e = await p.then(() => { throw new Error('answered'); }, (x: ApiError) => x);
  return { status: e.status, code: e.code, message: e.message };
};

describe('fixture bank file import', () => {
  it('copies every word from the server’s own source, as one whole string literal there', async () => {
    const source = await serverSource();
    for (const words of [FILE_KIND_TEXT, FILE_CLOSED_TEXT, FILE_CHANGED_TEXT, FILE_TOO_LARGE_TEXT, FILE_NONE_TEXT, FILE_HASH_TEXT, FILE_UNREADABLE_TEXT,
      FILE_ONE_COLUMN_TEXT, FILE_NO_ROWS_TEXT, FILE_MANY_TEXT, FILE_GUESS_FAILED_TEXT, FILE_CHOOSE_AMOUNT_TEXT, FILE_ONE_THING_TEXT,
      FILE_NO_SUCH_COLUMN_TEXT, FILE_WIDTH_TEXT, FILE_FEED_BUSY_TEXT]) {
      expect(source, words).toContain(words.includes('"') ? words : `"${words}"`);
    }
    for (const words of ['not Australian dollars. Only Australian dollar accounts can be imported.', 'in this file could not be read: ',
      'is not a date in ', 'has no date.', 'has no amount.', 'is not an amount.', 'columns, more than the ']) expect(source, words).toContain(words);
    for (const code of ['file_too_large', 'file_unreadable', 'file_no_rows', 'file_currency', 'file_many_accounts', 'file_account_kind', 'file_import_changed', 'bank_feed_busy']) {
      expect(source, code).toContain(`"${code}"`);
    }
  });

  it('guesses a first CSV’s columns and counts its rows, zero rows skipped, without listing the new ones', async () => {
    const b = budget();
    const p = await b.previewFileImport('bills', { file: file(CSV) });
    expect(p).toMatchObject({
      format: 'csv', columnsGuessed: true, columnsProblem: null, firstDate: '2026-12-07', lastDate: '2026-12-09', feedThrough: null, deleted: [],
      columns: { hasHeadings: false, date: 0, amount: 1, out: null, in: null, description: 2, note: null, dateOrder: 'dayMonthYear', reverseAmounts: false, width: 3 },
      counts: { rows: 5, new: 4, alreadyHere: 0, deletedEarlier: 0, skippedZero: 1, skippedFeed: 0 },
    });
    expect(p.firstLines[0]).toEqual(['07/12/2026', '-42.10', 'BANKSIA BAKERY SEAVIEW']);
    expect(p.planHash).toBeTruthy();
  });

  it('imports with the plan, saves the columns, and a second preview finds everything here', async () => {
    const b = budget();
    const p = await b.previewFileImport('bills', { file: file(CSV) });
    const r = await b.importFile('bills', { file: file(CSV), planHash: p.planHash ?? '', restoreDeleted: false });
    expect(r).toEqual({ imported: 4, restored: 0, matched: 0, alreadyHere: 0, skippedFeed: 0, skippedZero: 1 });
    const again = await b.previewFileImport('bills', { file: file(CSV) });
    expect(again).toMatchObject({ columnsGuessed: false, counts: { new: 0, alreadyHere: 4 } });
    const rows = (await b.getRegister('bills', {})).transactions.filter((t) => t.needsApproval);
    expect(rows.map((t) => t.amountCents).sort((x, y) => x - y)).toEqual([-4210, -650, -650, 125000]);
  });

  it('offers a deleted row back only when asked, and removes its tombstone when it comes back', async () => {
    const b = budget();
    const p = await b.previewFileImport('bills', { file: file(CSV) });
    await b.importFile('bills', { file: file(CSV), planHash: p.planHash ?? '', restoreDeleted: false });
    const coffee = (await b.getRegister('bills', {})).transactions.find((t) => t.amountCents === -650);
    await b.deleteTransaction(coffee?.id ?? '');
    const back = await b.previewFileImport('bills', { file: file(CSV) });
    expect(back.counts).toMatchObject({ new: 0, alreadyHere: 3, deletedEarlier: 1 });
    expect(back.deleted).toEqual([{ date: '2026-12-08', payeeText: 'PIER COFFEE CO', amountCents: -650 }]);
    expect(await b.importFile('bills', { file: file(CSV), planHash: back.planHash ?? '', restoreDeleted: false })).toMatchObject({ imported: 0, restored: 0 });
    expect(await b.importFile('bills', { file: file(CSV), planHash: back.planHash ?? '', restoreDeleted: true })).toMatchObject({ imported: 0, restored: 1 });
    expect((await b.previewFileImport('bills', { file: file(CSV) })).counts).toMatchObject({ alreadyHere: 4, deletedEarlier: 0 });
  });

  it('skips a linked account’s rows up to the feed’s newest posted date', async () => {
    const b = budget({ fileImport: { feedThrough: { everyday: '2026-12-08' } } });
    const p = await b.previewFileImport('everyday', { file: file(CSV) });
    expect(p.counts).toMatchObject({ new: 1, skippedFeed: 3 });
    expect(p.feedThrough).toBe('2026-12-08');
  });

  it('reads an OFX file whatever its name, with no columns', async () => {
    const p = await budget().previewFileImport('card', { file: file(OFX, 'statement.csv') });
    expect(p).toMatchObject({ format: 'ofx', columns: null, firstLines: [], counts: { rows: 2 } });
  });

  it('refuses an OFX file whose every row is zero, as the server does', async () => {
    const zero = OFX.replace('<TRNAMT>-42.10', '<TRNAMT>0.00').replace('<TRNAMT>-6.50', '<TRNAMT>-0.00');
    expect(await refusal(budget().previewFileImport('card', { file: file(zero) }))).toEqual({ status: 400, code: 'file_no_rows', message: FILE_NO_ROWS_TEXT });
  });

  it('answers columns that cannot read with words and no plan', async () => {
    const b = budget({ fileImport: { columns: { bills: { hasHeadings: false, date: 0, amount: 1, out: null, in: null, description: 2, note: null, dateOrder: 'yearMonthDay', reverseAmounts: false, width: 3 } } } });
    const p = await b.previewFileImport('bills', { file: file(CSV) });
    expect(p.columnsProblem).toBe('Line 1: "07/12/2026" is not a date in year-month-day.');
    expect(p.planHash).toBeNull();
    const amountless = await b.previewFileImport('bills', { file: file(CSV), columns: { hasHeadings: false, date: 0, amount: null, out: null, in: null, description: 2, note: null, dateOrder: 'dayMonthYear', reverseAmounts: false, width: 3 } });
    expect(amountless.columnsProblem).toBe(FILE_CHOOSE_AMOUNT_TEXT);
  });

  it('refuses as the server does', async () => {
    const b = budget({ fileImport: { changedOnce: true } });
    expect(await refusal(b.previewFileImport('home', { file: file(CSV) }))).toEqual({ status: 400, code: 'file_account_kind', message: FILE_KIND_TEXT });
    expect(await refusal(b.previewFileImport('bills', { file: file('just one column\n') }))).toEqual({ status: 400, code: 'file_unreadable', message: FILE_ONE_COLUMN_TEXT });
    expect(await refusal(b.previewFileImport('bills', { file: file(OFX.replace('<CURDEF>AUD', '<CURDEF>NZD')) })))
      .toEqual({ status: 400, code: 'file_currency', message: 'This file is in NZD, not Australian dollars. Only Australian dollar accounts can be imported.' });
    expect(await refusal(b.importFile('bills', { file: file(CSV), planHash: '', restoreDeleted: false }))).toEqual({ status: 400, code: null, message: FILE_HASH_TEXT });
    const p = await b.previewFileImport('bills', { file: file(CSV) });
    expect(await refusal(b.importFile('bills', { file: file(CSV), planHash: p.planHash ?? '', restoreDeleted: false }))).toEqual({ status: 409, code: 'file_import_changed', message: FILE_CHANGED_TEXT });
    expect(await refusal(b.importFile('bills', { file: file(CSV), planHash: 'stale', restoreDeleted: false }))).toEqual({ status: 409, code: 'file_import_changed', message: FILE_CHANGED_TEXT });
    const spare = await b.createAccount({ name: 'Spare cash', group: 'cash', openingCents: 0, asAt: '2026-12-10' });
    await b.closeAccount(spare.id);
    expect(await refusal(b.previewFileImport(spare.id, { file: file(CSV) }))).toEqual({ status: 400, code: 'file_account_kind', message: FILE_CLOSED_TEXT });
  });

  it('answers bank_feed_busy on a linked account while a pull holds it', async () => {
    const b = budget({ fileImport: { feedBusy: true, feedThrough: { everyday: null } } });
    const p = await b.previewFileImport('everyday', { file: file(CSV) });
    expect(await refusal(b.importFile('everyday', { file: file(CSV), planHash: p.planHash ?? '', restoreDeleted: false }))).toEqual({ status: 409, code: 'bank_feed_busy', message: FILE_FEED_BUSY_TEXT });
  });
});
