import { afterEach, vi } from 'vitest';
import { configure } from '@testing-library/react';
import { resetHidesSending } from './budget/hideSending';
import { resetUpdateInstall } from './shell/updateInstall';

// Today is the fixtures' day in every test. Their figures are for one month (December 2026), so a page that opened on the
// computer's own month passed only while that month lasted: every budget page test failed on 1 January 2027. Only the pages'
// `today()` is held; Date itself, which timers and caches read, runs on. A test of the clock itself imports it with
// `vi.importActual`.
vi.mock('./clock', async (importOriginal) => {
  const { FIXTURE_TODAY } = await import('./api/fixtures/seed');
  const { parseIso } = await import('./dates');
  return { ...(await importOriginal<typeof import('./clock')>()), today: () => parseIso(FIXTURE_TODAY) };
});

// Every findBy and waitFor waits up to 3 seconds, not Testing Library's 1. Pages that render whole sections against
// the invented server can take longer than a second to settle when the full suite runs in parallel on a loaded
// machine; a test that waits for the right state should not fail because the machine was busy.
configure({ asyncUtilTimeout: 3000 });

// The list of Returns on their way lives at module level for the whole page (`budget/hideSending.ts`): a test that
// leaves one behind must not make Hide do nothing in the next.
// So is what an Install left behind (`shell/updateInstall.ts`).
afterEach(() => { resetHidesSending(); resetUpdateInstall(); });
