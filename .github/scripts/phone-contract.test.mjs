import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import { above, broken, CONTRACT, oldestAppIn, refusal, serverNeededIn, unready } from './phone-contract.mjs';

const root = new URL('../../', import.meta.url);
const list = () => JSON.parse(readFileSync(new URL(CONTRACT, root), 'utf8'));
const GET = 'GET /budgets/{budget}/accounts', PATCH = 'PATCH /budgets/{budget}/transactions/{transaction}', LOGIN = 'POST /auth/login';
const changes = {
  'a call gone': (c) => { delete c.calls[GET]; },
  'a field gone': (c) => { delete c.calls[GET].answer['[].name']; },
  'a field that may now be empty': (c) => { c.calls[GET].answer['[].name'] = 'null or string'; },
  'a request gone': (c) => { c.calls[PATCH].bodies.pop(); },
  'a filter gone': (c) => { c.calls['GET /budgets/{budget}/transactions'].queries.pop(); },
  'a word gone': (c) => { c.words['account group'].pop(); },
  'an optional request gone': (c) => { c.calls[LOGIN].optional.bodies.pop(); },
  'an optional refusal gone': (c) => { c.calls[LOGIN].optional.refusals.pop(); },
};

for (const [name, change] of Object.entries(changes)) {
  test(`${name} fails until the oldest app is above the last release`, () => {
    const now = list();
    change(now);
    assert.equal(broken(list(), now).length, 1);
    assert.match(refusal({ old: list(), now, lastRelease: '1.2.0', oldestApp: '1.2.0', serverNeeded: '1.2.0' }), /relies on/);
    assert.match(refusal({ old: list(), now, lastRelease: '1.3.0', oldestApp: '1.2.0', serverNeeded: '1.2.0' }), /above 1\.3\.0/);
    assert.equal(refusal({ old: list(), now, lastRelease: '1.2.0', oldestApp: '1.3.0', serverNeeded: '1.2.0' }), null);
  });
}
test('anything added, and a field that can no longer be empty, is allowed once the app asks for the next server', () => {
  const now = list();
  now.calls['GET /new'] = {};
  now.calls[GET].answer['[].colour'] = 'string';
  now.calls[PATCH].bodies.push({ colour: 'red' });
  now.words['account group'].push('term');
  now.calls['GET /budgets/{budget}/transactions'].answer['transactions[].payeeName'] = 'string';
  assert.equal(refusal({ old: list(), now, lastRelease: '1.2.0', oldestApp: '1.2.0', serverNeeded: '1.3.0' }), null);
  const why = refusal({ old: list(), now, lastRelease: '1.2.0', oldestApp: '1.2.0', serverNeeded: '1.2.0' });
  assert.match(why, /Raise SERVER_NEEDED/);
  assert.match(why, /GET \/new/);
  assert.equal(refusal({ old: list(), now: list(), lastRelease: '1.2.0', oldestApp: '1.2.0', serverNeeded: '1.2.0' }), null);
});
test('what the app sends only once a server has asked for it is not what it relies on', () => {
  const old = list(), now = list();
  delete old.calls[LOGIN].optional; // the last release, from before two-step sign-in
  const judged = (of) => refusal({ old, now: of, lastRelease: '1.5.2', oldestApp: '1.2.0', serverNeeded: '1.3.0' });
  assert.equal(judged(now), null);
  // The same request without the mark would be: the mark is what lets it by, not the request.
  const { bodies } = now.calls[LOGIN].optional;
  now.calls[LOGIN].bodies.push(...bodies);
  assert.match(judged(now), /Raise SERVER_NEEDED/);
  assert.match(judged(now), /POST \/auth\/login sending .*"code"/);
});
test('an optional request that becomes one every server must take is new to the app, and one that becomes optional is still kept', () => {
  const old = list(), now = list();
  now.calls[LOGIN].bodies.push(...now.calls[LOGIN].optional.bodies.splice(0));
  assert.equal(broken(old, now).length, 0);
  assert.match(refusal({ old, now, lastRelease: '1.6.0', oldestApp: '1.2.0', serverNeeded: '1.3.0' }), /Raise SERVER_NEEDED/);
  assert.equal(refusal({ old: now, now: old, lastRelease: '1.6.0', oldestApp: '1.2.0', serverNeeded: '1.3.0' }), null);
});
test('the first release with a list has nothing to keep', () => assert.equal(refusal({ old: null, now: list(), lastRelease: '1.1.0', oldestApp: '1.2.0', serverNeeded: '1.2.0' }), null));
test('releases compare by number', () => {
  assert.equal(above('1.10.0', '1.9.9'), true);
  assert.equal(above('1.2.0', '1.2.0'), false);
  assert.throws(() => above('1.2.0-dev.1', '1.2.0'));
});
test('a release goes out only when its app and its server accept each other', () => {
  assert.equal(unready({ version: '1.2.0', oldestApp: '1.2.0', serverNeeded: '1.2.0' }), null);
  assert.match(unready({ version: '1.1.1', oldestApp: '1.2.0', serverNeeded: '1.0.0' }), /server would refuse/);
  assert.match(unready({ version: '1.1.1', oldestApp: '1.0.0', serverNeeded: '1.2.0' }), /app would refuse/);
  assert.match(unready({ version: '1.100.0', oldestApp: '1.2.0', serverNeeded: '1.2.0' }), /Android cannot number/);
});
test('both numbers are found where they are kept', () => {
  assert.match(oldestAppIn(readFileSync(new URL('src/Api/About/AboutFeature.cs', root), 'utf8')), /^\d+\.\d+\.\d+$/);
  assert.match(serverNeededIn(readFileSync(new URL('src/phone/src/versions.ts', root), 'utf8')), /^\d+\.\d+\.\d+$/);
});
