import { visibleGroups } from '../../web/src/budget/logic';
import type { BudgetGroup } from '../../web/src/api/types';
import { followedCopy, missing, noteSignIn, watch } from './contractWatch';

// What the recorder sees decides what the server has to keep (docs/SPEC.md 4.41), so it must miss nothing.
const of = (name: string) => missing().filter((m) => m.startsWith(`${name} reading `)).map((m) => m.slice(name.length + 9)).sort();

describe('the recorder', () => {
  it('notes a field when it is read, at its place in the answer, and no other', () => {
    const a = watch('GET /a', { list: [{ id: 'x', other: 1 }], not: 2 });
    expect(a.list[0]!.id).toBe('x');
    expect(of('GET /a')).toEqual(['list: array', 'list[].id: string']);
  });
  it('counts a copy as reading every field, since what is read of the copy cannot be seen', () => {
    const a = watch('GET /b', { name: 'x', cents: 1, inner: { id: 'y', unread: 2 } });
    const copy = { ...a };
    expect(copy.inner.id).toBe('y');
    expect(of('GET /b')).toEqual(['cents: number', 'inner.id: string', 'inner: object', 'name: string']);
  });
  it('notes what is read of a month put in the cache, and only that', () => {
    const month = watch('POST /c', { month: '2026-12', unread: 1, undoStepId: 's', fund: { cents: 3 } });
    const kept = followedCopy({ ...month, undoStepId: null });
    expect(kept.month).toBe('2026-12');
    expect(kept.fund.cents).toBe(3);
    expect(of('POST /c')).toEqual(['fund.cents: number', 'fund: object', 'month: string']);
  });
  it('notes what is read of the groups without their hidden categories', () => {
    const item = { id: 'i', name: 'Item', isHidden: false, items: [] }, category = { id: 'c', name: 'Category', isHidden: false, items: [item], priority: 'flexible' };
    const data = watch('GET /d', { groups: [{ id: 'g', name: 'Group', systemKind: null, categories: [category] }] as unknown as BudgetGroup[] });
    const shown = visibleGroups(data.groups);
    expect(shown[0]!.name).toBe('Group');
    expect(shown[0]!.categories[0]!.name).toBe('Category');
    const read = of('GET /d');
    expect(read).toEqual(expect.arrayContaining(['groups[].name: string', 'groups[].categories[].name: string']));
    expect(read).not.toContain('groups[].systemKind: null');
    expect(read).not.toContain('groups[].id: string');
    expect(read).not.toContain('groups[].categories[].priority: string');
  });
  it('marks a sign-in with a code as optional, with the refusals it was answered with, and never as what every server must take', async () => {
    const before = missing();
    const answers = [new Response('{"code":"a_new_refusal"}', { status: 401 }), new Response('{}', { status: 401 }), new Response(null, { status: 204 })];
    for (const extra of [{}, { code: '481516' }, { code: '481516', other: 'x' }]) await noteSignIn(JSON.stringify({ username: 'alex', password: 'pw', ...extra }), async () => answers.shift()!);
    expect(missing().filter((m) => !before.includes(m))).toEqual([
      'POST /auth/login sending, optionally, {"username":"{username}","password":"{password}","code":"{code}","other":"x"}',
      'POST /auth/login refused with a_new_refusal',
    ]);
  });
});
