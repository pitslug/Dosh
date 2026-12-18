import { afterEach } from 'vitest';
import { configure } from '@testing-library/react';
import { resetHidesSending } from './budget/hideSending';
import { resetUpdateInstall } from './shell/updateInstall';

// Every findBy and waitFor waits up to 3 seconds, not Testing Library's 1. Pages that render whole sections against
// the invented server can take longer than a second to settle when the full suite runs in parallel on a loaded
// machine; a test that waits for the right state should not fail because the machine was busy.
configure({ asyncUtilTimeout: 3000 });

// The list of Returns on their way lives at module level for the whole page (`budget/hideSending.ts`): a test that
// leaves one behind must not make Hide do nothing in the next.
// So is what an Install left behind (`shell/updateInstall.ts`).
afterEach(() => { resetHidesSending(); resetUpdateInstall(); });
