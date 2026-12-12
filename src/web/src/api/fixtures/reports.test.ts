import { describe, expect, it } from 'vitest';
import { createFixtureApi } from '.';
import { ApiError } from '../api';
import { BAD_QUERY, dateWords, noAccountWords, REPORT_WORDS } from './reports';
import { householdSeed, SEED_ACCOUNTS } from './seed';

/** The server's report files, read from disk (Node's types are not in the client's build). */
async function serverSource(): Promise<string> {
  const nodeFs = 'node:fs';
  const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
  const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
  return [`${cwd}/../Api/Reports/ReportQuery.cs`, `${cwd}/../Api/Transactions/TransactionQueries.cs`].map((p) => fs.readFileSync(p, 'utf8')).join(' ');
}

const refusal = (p: Promise<unknown>) => p.then(() => null, (e: unknown) => (e instanceof ApiError ? [e.status, e.code, e.message] : e));
const home = () => createFixtureApi({ signedIn: true }).forBudget('b-home');

describe('fixture reports', () => {
  it('copies every refusal word from the server’s own source', async () => {
    const source = await serverSource();
    for (const words of Object.values(REPORT_WORDS)) expect(source, words).toContain(`"${words}"`);
    expect(source).toContain('$"{name} must be a date written yyyy-MM-dd."');
    expect(source).toContain('$"There is no account with id {id}."');
    expect(source).toContain(`BadQueryCode = "${BAD_QUERY}"`);
  });

  it('answers each tab with the recorded answer, built from the seed’s own accounts and categories', async () => {
    const b = home();
    const ids = SEED_ACCOUNTS.map((a) => a.id);
    const pl = await b.getReport('profit-loss', {});
    expect(pl.from).toBe('2026-01-01');
    expect(pl.to).toBe('2026-12-10');
    expect(pl.accountIds).toEqual(ids);
    const categoryIds = householdSeed().groups.flatMap((g) => g.categories.flatMap((c) => [c.id, ...(c.items ?? []).map((i) => i.id)]));
    const keys = pl.spending.groups.flatMap((g) => g.categories.flatMap((c) => [c.key, ...(c.items ?? []).map((i) => i.key)]));
    expect(keys.length).toBeGreaterThan(10);
    for (const k of keys) expect(categoryIds).toContain(k);
    expect(householdSeed().groups.map((g) => g.id)).toEqual(expect.arrayContaining(pl.spending.groups.map((g) => g.groupId)));
    const nw = await b.getReport('net-worth', {});
    expect(nw.accounts.map((a) => a.accountId)).toEqual(ids);
    const bal = await b.getReport('balances', {});
    expect(bal.accounts.map((a) => a.accountId)).toEqual(['everyday', 'bills', 'offset', 'card']);
    const sp = await b.getReport('spending', {});
    expect(sp.restCount).toBeGreaterThan(0);
    expect(sp.focus).toBeNull();
  });

  it('echoes the filters but changes no figure', async () => {
    const b = home();
    const plain = await b.getReport('profit-loss', {});
    const custom = await b.getReport('profit-loss', { range: 'custom', from: '2026-03-01', to: '2026-04-30', accounts: 'card,everyday' });
    expect([custom.from, custom.to]).toEqual(['2026-03-01', '2026-04-30']);
    expect(custom.accountIds).toEqual(['everyday', 'card']);
    expect(custom.net).toEqual(plain.net);
    expect((await b.getReport('net-worth', { accounts: '' })).accountIds).toEqual([]);
    expect((await b.getReport('net-worth', { range: 'last-month' })).from).toBe(plain.from);
  });

  it('answers Spending by payee and the recorded focus', async () => {
    const b = home();
    const payees = await b.getReport('spending', { by: 'payee' });
    expect(payees.items.some((i) => i.key.startsWith('payee-'))).toBe(true);
    const focused = await b.getReport('spending', { focus: 'groceries' });
    expect(focused.focus?.name).toBe('Groceries');
    expect(focused.focus?.months.length).toBe(12);
    expect((await b.getReport('spending', { focus: 'fuel' })).focus).toBeNull();
    expect((await b.getReport('spending', { by: 'payee', focus: 'groceries' })).focus).toBeNull();
  });

  it('refuses as the server does, in its words', async () => {
    const b = home();
    expect(await refusal(b.getReport('spending', { range: 'This-Month' }))).toEqual([400, BAD_QUERY, REPORT_WORDS.range]);
    expect(await refusal(b.getReport('spending', { range: 'last-month', from: '2026-01-01' }))).toEqual([400, BAD_QUERY, REPORT_WORDS.datesOnlyWithCustom]);
    expect(await refusal(b.getReport('spending', { range: 'custom', from: '2026-01-01' }))).toEqual([400, BAD_QUERY, REPORT_WORDS.customNeedsBoth]);
    expect(await refusal(b.getReport('spending', { range: 'custom', from: '2026-02-30', to: '2026-03-01' }))).toEqual([400, BAD_QUERY, dateWords('from')]);
    expect(await refusal(b.getReport('spending', { range: 'custom', from: '2026-03-02', to: '2026-03-01' }))).toEqual([400, BAD_QUERY, REPORT_WORDS.startAfterEnd]);
    expect(await refusal(b.getReport('spending', { range: 'custom', from: '2016-02-28', to: '2026-03-01' }))).toEqual([400, BAD_QUERY, REPORT_WORDS.tooFarApart]);
    expect(await refusal(b.getReport('spending', { range: 'custom', from: '2016-03-01', to: '2026-03-01' }))).toBeNull();
    expect(await refusal(b.getReport('spending', { by: 'Payee' }))).toEqual([400, BAD_QUERY, REPORT_WORDS.by]);
    expect(await refusal(b.getReport('balances', { accounts: 'everyday,nope' }))).toEqual([400, BAD_QUERY, noAccountWords('nope')]);
  });
});
