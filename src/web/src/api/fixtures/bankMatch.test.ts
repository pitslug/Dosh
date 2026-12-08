import { describe, expect, it } from 'vitest';
import { createFixtureApi, FIXTURE_SECOND_BUDGET_ID, INGEST_BANK_FEED_REFUSAL, OTHER_LEG_RECONCILED, MERGE_CODE, MERGE_TEXT, UNMATCH_CODE, UNMATCH_TEXT } from '.';

// Matching bank rows with typed ones (SPEC 4.19) in the invented server: the trial budget's Spending account holds a proposed
// match (Kingfisher Craft Supplies) and a pair Merge joins (Paperbark Bakery, typed, and the bank's PAPERBARK BAKERY 7).

/** The server's words (src/Api/Transactions/BankMatchWriter.cs), read from disk (Node's types are not in the client's build). */
async function serverSource(file = 'Transactions/BankMatchWriter.cs'): Promise<string> {
  const nodeFs = 'node:fs';
  const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
  const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
  return fs.readFileSync(`${cwd}/../Api/${file}`, 'utf8');
}

const trial = () => createFixtureApi({ signedIn: true }).forBudget(FIXTURE_SECOND_BUDGET_ID);
const rows = async (api: ReturnType<typeof trial>) => (await api.getRegister('tr-spending', {})).transactions;
const named = async (api: ReturnType<typeof trial>, payee: string) => {
  const t = (await rows(api)).find((r) => r.payeeName === payee);
  if (!t) throw new Error(`no ${payee}`);
  return t;
};

describe('fixture bank matches', () => {
  it('copies every word and code from the server’s own source, as one whole string literal there', async () => {
    const source = await serverSource();
    for (const words of [...Object.values(MERGE_TEXT), UNMATCH_TEXT]) expect(source, words).toContain(`"${words}"`);
    expect(await serverSource('Transactions/TransactionRules.cs')).toContain(`"${OTHER_LEG_RECONCILED}"`);
    for (const code of [MERGE_CODE, UNMATCH_CODE]) expect(source, code).toContain(`"${code}"`);
  });

  it('refuses a bank-feed: import id on the ingest endpoint with the server’s words, and imports nothing', async () => {
    expect(await serverSource('Ingest/IngestFeature.cs')).toContain(`"${INGEST_BANK_FEED_REFUSAL}"`);
    const api = trial();
    const before = (await rows(api)).length;
    await expect(api.ingest('tr-spending', { source: 'testbank', transactions: [
      { importId: 'plain-1', date: '2026-12-09', amountCents: -100, payeeName: 'Invented Shop' },
      { importId: 'bank-feed:forged', date: '2026-12-09', amountCents: -100, payeeName: 'Invented Shop' },
    ] })).rejects.toMatchObject({ status: 400, message: `Transaction 2: ${INGEST_BANK_FEED_REFUSAL} Nothing was imported.` });
    expect((await rows(api)).length).toBe(before);
  });

  it('marks a match still waiting as proposed and names each row’s part in a merge', async () => {
    const api = trial();
    expect(await named(api, 'Kingfisher Craft Supplies')).toMatchObject({ proposedMatch: true, matchRole: null, date: '2026-12-08', needsApproval: true });
    expect(await named(api, 'PAPERBARK BAKERY 7')).toMatchObject({ proposedMatch: false, matchRole: 'bank' });
    expect(await named(api, 'Paperbark Bakery')).toMatchObject({ proposedMatch: false, matchRole: 'typed' });
    expect(await named(api, 'Starting balance')).toMatchObject({ matchRole: null });
  });

  it('approving a proposed match accepts it; it can no longer be unmatched', async () => {
    const api = trial();
    const t = await named(api, 'Kingfisher Craft Supplies');
    await api.updateTransaction(t.id, { state: 'cleared' });
    expect(await named(api, 'Kingfisher Craft Supplies')).toMatchObject({ proposedMatch: false, needsApproval: false });
    await expect(api.unmatchTransaction(t.id)).rejects.toMatchObject({ status: 409, code: UNMATCH_CODE, message: UNMATCH_TEXT });
  });

  it('unmatch puts the typed row back and the bank row on its own, waiting with a provisional payee; undo and redo follow', async () => {
    const api = trial();
    const t = await named(api, 'Kingfisher Craft Supplies');
    const answer = await api.unmatchTransaction(t.id);
    expect(answer).toMatchObject({ id: t.id, proposedMatch: false, date: '2026-12-07', needsApproval: false, state: 'uncleared', matchRole: 'typed' });
    expect(await named(api, 'KINGFISHER CRAFT 042')).toMatchObject({ date: '2026-12-08', amountCents: -1890, memo: 'EFTPOS 0042', needsApproval: true, matchRole: 'bank' });

    await api.undoStep(answer.undoStepId ?? '');
    expect(await named(api, 'Kingfisher Craft Supplies')).toMatchObject({ proposedMatch: true, date: '2026-12-08' });
    expect((await rows(api)).some((r) => r.payeeName === 'KINGFISHER CRAFT 042')).toBe(false);
    await api.redoStep(answer.undoStepId ?? '');
    expect(await named(api, 'Kingfisher Craft Supplies')).toMatchObject({ proposedMatch: false, date: '2026-12-07' });
  });

  it('merge makes the typed row the match and the bank row goes; undo puts both back', async () => {
    const api = trial();
    const typed = await named(api, 'Paperbark Bakery');
    const bank = await named(api, 'PAPERBARK BAKERY 7');
    const answer = await api.mergeTransactions({ bankId: bank.id, typedId: typed.id });
    expect(answer).toMatchObject({ id: typed.id, proposedMatch: true, date: '2026-12-09', needsApproval: true, state: 'uncleared', categoryName: 'Food and drink' });
    expect((await rows(api)).some((r) => r.id === bank.id)).toBe(false);

    await api.undoStep(answer.undoStepId ?? '');
    expect(await named(api, 'PAPERBARK BAKERY 7')).toMatchObject({ id: bank.id, matchRole: 'bank' });
    expect(await named(api, 'Paperbark Bakery')).toMatchObject({ proposedMatch: false, date: '2026-12-05', state: 'cleared' });
  });

  it('refuses a merge or an unmatch that would move a reconciled other leg’s date', async () => {
    const api = trial();
    const bank = await named(api, 'PAPERBARK BAKERY 7');
    // A payment to the store card typed long before, its card side then cleared and reconciled.
    const typed = await api.createTransaction({ accountId: 'tr-spending', date: '2026-11-20', amountCents: -1850, transferAccountId: 'tr-card', cleared: true });
    const card = (await api.getRegister('tr-card', {})).transactions.find((t) => t.amountCents === 1850);
    if (!card) throw new Error('no card side');
    await api.updateTransaction(card.id, { state: 'cleared' });
    const cleared = (await api.listAccounts()).find((a) => a.id === 'tr-card')?.clearedBalanceCents ?? 0;
    await api.reconcileAccount('tr-card', { bankBalanceCents: cleared, addBalancingTransaction: false });
    await expect(api.mergeTransactions({ bankId: bank.id, typedId: typed.id })).rejects.toMatchObject({ status: 409, message: OTHER_LEG_RECONCILED });

    // Kingfisher's match, made a transfer's leg by hand for the test, its other side reconciled: Unmatch refuses too.
    const fresh = trial();
    const k = await named(fresh, 'Kingfisher Craft Supplies');
    await fresh.updateTransaction(k.id, { transferAccountId: 'tr-card', categoryId: null });
    const side = (await fresh.getRegister('tr-card', {})).transactions.find((t) => t.amountCents === 1890);
    if (!side) throw new Error('no card side');
    await fresh.updateTransaction(side.id, { state: 'cleared' });
    const balance = (await fresh.listAccounts()).find((a) => a.id === 'tr-card')?.clearedBalanceCents ?? 0;
    await fresh.reconcileAccount('tr-card', { bankBalanceCents: balance, addBalancingTransaction: false });
    await expect(fresh.unmatchTransaction(k.id)).rejects.toMatchObject({ status: 409, message: OTHER_LEG_RECONCILED });
  });

  it('unmatch keeps a date the person changed after the match', async () => {
    const api = trial();
    const k = await named(api, 'Kingfisher Craft Supplies');
    await api.updateTransaction(k.id, { date: '2026-12-09' });
    expect(await api.unmatchTransaction(k.id)).toMatchObject({ date: '2026-12-09', needsApproval: false, proposedMatch: false });
  });

  it('refuses a pair that does not qualify with the server’s words, the first rule broken', async () => {
    const api = trial();
    const typed = await named(api, 'Paperbark Bakery');
    const bank = await named(api, 'PAPERBARK BAKERY 7');
    const proposed = await named(api, 'Kingfisher Craft Supplies');
    const other = await named(api, 'Casual work');
    const refusal = (message: string) => ({ status: 400, code: MERGE_CODE, message });
    await expect(api.mergeTransactions({ bankId: typed.id, typedId: typed.id })).rejects.toMatchObject(refusal(MERGE_TEXT.notBank));
    await expect(api.mergeTransactions({ bankId: proposed.id, typedId: typed.id })).rejects.toMatchObject(refusal(MERGE_TEXT.bankIsMatch));
    await expect(api.mergeTransactions({ bankId: bank.id, typedId: proposed.id })).rejects.toMatchObject(refusal(MERGE_TEXT.typedImported));
    await expect(api.mergeTransactions({ bankId: bank.id, typedId: other.id })).rejects.toMatchObject(refusal(MERGE_TEXT.amounts));
    await api.updateTransaction(bank.id, { categoryId: 'tr-food' });
    await api.updateTransaction(bank.id, { state: 'cleared' });
    await expect(api.mergeTransactions({ bankId: bank.id, typedId: typed.id })).rejects.toMatchObject(refusal(MERGE_TEXT.bankApproved));
  });
});
