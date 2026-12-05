import { describe, expect, it } from 'vitest';

// The client's one copy of the server's TransactionRules.PlainRowTakesNoCategory is `plainRowTakesNoCategory` in
// register/entry.ts (pinned to the server by plainRowTakesNoCategory.cases.json); the fixtures call it. Nothing else in
// the client may say it again as "a loan, and not a transfer". `!!t.transferAccountId` (is a transfer) is allowed.
const sources = import.meta.glob<string>(['/src/**/*.{ts,tsx}', '!/src/**/*.test.{ts,tsx}', '!/src/register/entry.ts'], { query: '?raw', import: 'default', eager: true });

const NOT_A_TRANSFER = String.raw`(?:(?<!!)!(?!!)\s*\(?\s*[\w.?]*\b(?:transferAccountId|to)\b(?![\w.?]*\s*[=!]==?)|\b(?:[\w.?]*transferAccountId|to)\s*===?\s*(?:null|undefined)\b)`;
const WINDOW = String.raw`[^;\n]{0,80}?`;
const restatesPlainRowRule = new RegExp(String.raw`'loan'${WINDOW}${NOT_A_TRANSFER}|${NOT_A_TRANSFER}${WINDOW}'loan'`);

describe('the plain-row rule is said once in the client', () => {
  it('finds the shapes it forbids, and not "is a transfer"', () => {
    expect(restatesPlainRowRule.test("groupOf(accountId) === 'loan' && !transferAccountId")).toBe(true);
    expect(restatesPlainRowRule.test("!t.transferAccountId && a.group === 'loan'")).toBe(true);
    expect(restatesPlainRowRule.test("group === 'loan' && to == null")).toBe(true);
    expect(restatesPlainRowRule.test("t.transferAccountId === null && group === 'loan'")).toBe(true);
    expect(restatesPlainRowRule.test("groupOf(t.accountId) === 'loan' && !!t.transferAccountId")).toBe(false);
    expect(restatesPlainRowRule.test("groupOf(t.accountId) === 'loan' && t.transferAccountId != null")).toBe(false);
    expect(restatesPlainRowRule.test("a?.group === 'loan' ? b : undefined")).toBe(false);
  });

  it('reads the client sources', () => {
    expect(Object.keys(sources)).toContain('/src/api/fixtures/index.ts');
  });

  it.each(Object.keys(sources))('%s does not restate it', (path) => {
    const match = restatesPlainRowRule.exec(sources[path] ?? '');
    expect(match?.[0] ?? null).toBeNull();
  });
});
