import { describe, expect, it } from 'vitest';
import { createFixtureApi, FIXTURE_BUDGET_ID, FIXTURE_SECOND_BUDGET_ID, type FixtureOptions } from '.';

const admin = (assistant?: FixtureOptions['assistant']) => createFixtureApi({ signedIn: true, viewer: 'admin', assistant });
const home = (assistant?: FixtureOptions['assistant']) => admin(assistant).forBudget(FIXTURE_BUDGET_ID);
const CHANGED = 'This was changed while you were looking at it. Nothing was saved.';
const pw = { proof: { password: 'right' } };

/** A file of the repository, from disk (Node's types are not in the client's build, hence the casts). */
async function file(path: string): Promise<string> {
  const nodeFs = 'node:fs';
  const fs = (await import(/* @vite-ignore */ nodeFs)) as { readFileSync(path: string, encoding: string): string };
  const cwd = (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
  return fs.readFileSync(`${cwd}/../../${path}`, 'utf8');
}
const mockup = () => file('mockups/budget-settings.html');

describe('fixture AI assistant (SPEC 4.40)', () => {
  it('copies every word from the server’s own source, as one whole string literal there', async () => {
    const source = (await file('src/Api/Assistant/AssistantEndpoints.cs')) + (await file('src/Api/Assistant/AssistantAddress.cs'))
      + (await file('src/Api/Assistant/AssistantChecked.cs'));
    const said: string[] = [CHANGED, 'Only an administrator can manage the AI assistant.', 'assistant_changed'];
    for (const reach of ['internet', 'network', 'computer', 'http'] as const) said.push((await home({ reach }).getAssistant()).addressWords);
    const refusal = (p: Promise<unknown>) => p.then(() => '', (e: Error) => e.message);
    said.push(await refusal(home().makeAssistantKey({ replaces: null, ...pw })));
    const b = home({ on: {} });
    said.push(await refusal(b.makeAssistantKey({ replaces: (await b.getAssistant()).keyId, includePayees: true, ...pw })));
    // SPEC 4.42: the second tick's refusals and Checked's.
    said.push(await refusal(home().makeAssistantKey({ replaces: null, includePayees: true, ...pw })));
    said.push(await refusal(b.makeAssistantKey({ replaces: (await b.getAssistant()).keyId, mayChange: true, ...pw })));
    said.push(await refusal(home().makeAssistantKey({ replaces: null, includePayees: false, mayChange: true, ...pw })));
    const off = home({ on: { includePayees: false } });
    said.push(await refusal(off.setAssistantChanges({ keyId: (await off.getAssistant()).keyId ?? 'none', mayChange: true, ...pw })));
    said.push(await refusal(off.assistantChecked({ markIds: [] })), 'assistant_needs_payees');
    for (const words of said) expect(source, words).toContain(`"${words}"`);
  });

  it('starts off, with no key, and says what the address can be used for in the mock-up’s words', async () => {
    expect(await home().getAssistant()).toEqual({
      keyId: null, address: 'https://budget.example.net/mcp', addressWords: "Claude's website and apps connect over the internet, so this address must work away from home.",
      reach: 'internet', includePayees: false, mayChange: false, madeOn: null, madeBy: null, lastUsedOn: null,
    });
    const page = await mockup();
    for (const reach of ['internet', 'network', 'computer'] as const) {
      const view = await home({ reach }).getAssistant();
      expect(view.reach).toBe(reach);
      expect(page).toContain(`['${view.address}', "${view.addressWords}"]`);
    }
    expect((await home({ reach: 'http' }).getAssistant()).addressWords).toBe("Claude's website and apps need an HTTPS address with no port number, so they can't use this one.");
  });

  it('makes a key only with a fresh sign-in, gives it once, and keeps the stored setting when it replaces one', async () => {
    const b = home();
    await expect(b.makeAssistantKey({ replaces: null, includePayees: true, mayChange: false })).rejects.toMatchObject({ status: 403, freshSignIn: 'password' });
    const first = await b.makeAssistantKey({ replaces: null, includePayees: true, mayChange: false, ...pw });
    expect(first.assistant).toMatchObject({ includePayees: true, madeOn: '2026-12-10', madeBy: 'Alex', lastUsedOn: null });
    expect(await b.getAssistant()).toEqual(first.assistant);
    expect(JSON.stringify(await b.getAssistant())).not.toContain(first.key);
    const second = await b.makeAssistantKey({ replaces: first.assistant.keyId, ...pw });
    expect(second.key).not.toBe(first.key);
    expect(second.assistant.keyId).not.toBe(first.assistant.keyId);
    expect(second.assistant.includePayees).toBe(true);
  });

  it('refuses a write that names another key than the working one, and a setting where none is taken', async () => {
    const b = home();
    const stale = { status: 409, code: 'assistant_changed', message: CHANGED };
    await expect(b.makeAssistantKey({ replaces: 'gone', ...pw })).rejects.toMatchObject(stale);
    await expect(b.makeAssistantKey({ replaces: null, ...pw })).rejects.toMatchObject({ status: 400 });
    const { assistant } = await b.makeAssistantKey({ replaces: null, includePayees: false, mayChange: false, ...pw });
    await expect(b.makeAssistantKey({ replaces: null, includePayees: false, mayChange: false, ...pw })).rejects.toMatchObject(stale);
    await expect(b.makeAssistantKey({ replaces: assistant.keyId, includePayees: false, ...pw })).rejects.toMatchObject({ status: 400 });
    await expect(b.setAssistantPayees({ keyId: 'gone', includePayees: false })).rejects.toMatchObject(stale);
  });

  it('asks for a fresh sign-in to turn payees on, and for nothing to turn them or the key off', async () => {
    const b = home({ on: {} });
    const keyId = (await b.getAssistant()).keyId ?? '';
    await expect(b.setAssistantPayees({ keyId, includePayees: true })).rejects.toMatchObject({ status: 403, freshSignIn: 'password' });
    expect((await b.setAssistantPayees({ keyId, includePayees: true, ...pw })).includePayees).toBe(true);
    expect((await b.setAssistantPayees({ keyId, includePayees: false })).includePayees).toBe(false);
    await b.turnOffAssistant();
    await b.turnOffAssistant();
    expect((await b.getAssistant()).keyId).toBeNull();
  });

  it('is one key a budget, for an administrator only', async () => {
    const api = admin({ on: {} });
    expect((await api.forBudget(FIXTURE_BUDGET_ID).getAssistant()).keyId).not.toBeNull();
    expect((await api.forBudget(FIXTURE_SECOND_BUDGET_ID).getAssistant()).keyId).toBeNull();
    const member = createFixtureApi({ signedIn: true, viewer: 'member' }).forBudget(FIXTURE_BUDGET_ID);
    const forbidden = { status: 403, message: 'Only an administrator can manage the AI assistant.' };
    await expect(member.getAssistant()).rejects.toMatchObject(forbidden);
    await expect(member.makeAssistantKey({ replaces: null, includePayees: false, mayChange: false, ...pw })).rejects.toMatchObject(forbidden);
    await expect(member.setAssistantPayees({ keyId: 'x', includePayees: false })).rejects.toMatchObject(forbidden);
    await expect(member.turnOffAssistant()).rejects.toMatchObject(forbidden);
  });
});
