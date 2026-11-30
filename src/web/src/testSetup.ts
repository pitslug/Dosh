import { configure } from '@testing-library/react';

// Every findBy and waitFor waits up to 3 seconds, not Testing Library's 1. Pages that render whole sections against
// the invented server can take longer than a second to settle when the full suite runs in parallel on a loaded
// machine; a test that waits for the right state should not fail because the machine was busy.
configure({ asyncUtilTimeout: 3000 });
