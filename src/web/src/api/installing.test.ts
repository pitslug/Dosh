import { afterEach, expect, it, vi } from 'vitest';
import { api, fetchUntilInstalling } from '.';
import { resetUpdateInstall, startInstalling } from '../shell/updateInstall';

// SPEC 4.36: once this page has asked for an update it sends nothing and goes nowhere, whoever answers at the server's address.
afterEach(() => { resetUpdateInstall(); localStorage.clear(); vi.unstubAllGlobals(); });

it('sends requests until an update is asked for, and none after', async () => {
  const sent = vi.fn(async (..._: unknown[]) => new Response('[]', { status: 200 })); // eslint-disable-line @typescript-eslint/no-unused-vars
  vi.stubGlobal('fetch', sent);
  await api.listBudgets();
  expect(sent).toHaveBeenCalledOnce();

  startInstalling({ from: '1.0.0', to: '1.0.1' }, 'Dosh');
  let settled = false;
  const mark = () => { settled = true; };
  void api.listBudgets().then(mark, mark);
  void fetchUntilInstalling('/api/version').then(mark, mark);
  await new Promise((resolve) => setTimeout(resolve, 0));
  expect(sent).toHaveBeenCalledOnce();
  expect(settled).toBe(false);
});

it('does not leave for the sign-in page on a refusal that arrives after an update was asked for', async () => {
  const assign = vi.fn();
  vi.stubGlobal('location', { ...window.location, pathname: '/budget', search: '', assign });
  let answer: (r: Response) => void = () => {};
  const held = () => { vi.stubGlobal('fetch', () => new Promise<Response>((resolve) => { answer = resolve; })); return api.listBudgets().catch(() => {}); };

  const before = held();
  answer(new Response('', { status: 401 }));
  await before;
  expect(assign).toHaveBeenCalledOnce();

  const after = held();
  startInstalling({ from: '1.0.0', to: '1.0.1' }, 'Dosh');
  answer(new Response('', { status: 401 }));
  await after;
  expect(assign).toHaveBeenCalledOnce();
});
