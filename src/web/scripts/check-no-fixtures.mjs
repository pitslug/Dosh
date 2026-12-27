// Run after `vite build` (part of `npm run build`): fails if anything from the
// invented fixtures reached the production bundle. Fixtures are development data
// with no real sign-in, so they must never ship. The first guard is the `no-fixtures-in-build` plugin in vite.config.ts,
// which reads the module graph; this word list is the second.
import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join } from 'node:path';

// Text that exists only in src/api/fixtures: invented payees (one from each fixture budget), the fixture storage keys,
// a preview label, a fixture invite token, the second fixture budget's id, the import fixture's fake token and plan,
// the invented payees' other names and unused payee, the undo journal's stale-reconcile words, and the import fixture's
// unbalanced token and invented loan, the one-name refusal the fixture answers as the server does, the monthly buffer's
// Needed-amount refusal (the client never shows it unprompted), and the fixture version.
const MARKERS = [
  // Savings (SPEC 4.46): the server's refusals, which the client only shows from an answer.
  'not an amount by a date.', 'Savings is always set aside, never topped up.', 'Only an ordinary category can be savings.',
  // Two-step sign-in (SPEC 4.45): the preview's backup code, and the server's refusals, which the client only shows from an answer.
  'fxtr-bkup-c0de-0000', 'Codes change every 30 seconds and work once.', 'Too many wrong codes. Use a backup code', 'this server has lost the key that protects them',
  'If this app has no box for it, update the app.', 'Turn yours off in your own settings.', 'Two-step sign-in is for people who sign in with a password.',
  // A password anyone would try first (SPEC 4.1): the server's refusals, which the client only shows from an answer.
  'This password is too easy to guess',
  // The AI assistant's changes (SPEC 4.42): the seeded marks' bank import ids, and the server's refusals the client never sends.
  // Hide as the one way to hide (owner, 21 December 2026): the server's refusal of a patch that hides, which the client never sends.
  'A category is hidden with Hide, which gives back',
  'bank-feed:assistant-', 'markIds must name 1 to 5,000 marks.', 'mayChange is required: true or false.', 'mayChange needs includePayees', 'mayChange is not taken with replaces',
  // A new budget from another (SPEC 4.43): the server's refusals the fixtures answer, which the client only shows from an answer.
  'Choose the budget to start from.', 'Choose what to keep from the other budget',
  // View only, per budget (SPEC 4.39): the preview's label, the invented viewer, and the server's words the client only ever shows
  // from an answer.
  'View as a viewer', 'morgan', 'This page is from before an update.', 'Name each budget once only.',
  'Each budget needs its id and its access', 'Say which budgets: budgets is required',
  // The reports (SPEC 4.28): invented payees and payee keys from the recorded answers, and the server's refusals the fixtures
  // answer, which the client only ever shows from an answer.
  'Skyways Airline', 'Sparkle Cleaning', 'Gearbox Mechanics', 'payee-harvest-lane-grocer', 'Dates need the Custom range.',
  'A custom range needs both from and to.', 'Choose dates no more than 10 years apart.', 'by must be category or payee.',
  'month must be a month, as yyyy-MM.',
  // The loan simulator (SPEC 4.27): the server's refusals the fixtures answer, which the client only ever shows from an answer.
  'A budget keeps at most 50 scenarios.', 'Another scenario was being saved at the same moment.', 'This scenario was changed elsewhere.',
  'There is already a scenario called', 'Only a loan can be simulated.', 'This loan has nothing owing.', 'A scenario starts from a loan in this budget.',
  'The balance owing must be more than', "A scenario's name can be at most 80 characters.",
  // A tracking account keeps its kind (SPEC 4.29): the server's refusal, which the client only shows from an answer.
  'A tracking account cannot change kind. Close it',
'has been reconciled again since, so this cannot be','Harvest Lane Grocer', 'fixtures-sign-in-case', 'fixtures-sign-in-setup', 'Fixed by the server', 'fixtures-viewer', 'fixture-invite-for-sam',
  'Kingfisher Craft Supplies', 'b-trial', 'fake-token-stop', 'Pinecone Lane household',
  'fake-token-busy', 'fake-token-clash', 'fake-token-unreadable', 'fake-token-too-large', 'fake-token-no-answer', 'fake-token-other-account',
  'HARVEST LANE GROCER 0417', 'Harvest Lane Gr Bayside', 'STHN MOBILE PTY', 'Driftwood Picture Framers', 'Bayside Rewards card',
  'fx-acct-store-card', 'Harbour Store card', 'fake-token-unbalanced', 'Bayview Home Loan', 'Names are used once.',
  'Bayside Aquatic Centre', 'Swimming lessons, term 4', 'the buffer works out its own.',
  // The monthly buffer's and fund-period's refusals the fixtures answer as the server does, and the buffer's seed id.
  'monthly-buffer', 'so it takes no need by a date.', 'so it cannot hold line items.', 'or none, before hiding it.', 'so it cannot be the monthly buffer.',
  'before making it the monthly buffer.', 'Storage unit', 'Gym locker', 'Read the need again before saving.', 'need by a date needs the id it was read with.',
  'scale is required: week, fortnight or month.', 'scale must be week, fortnight or month.', 'scale must be month or week.', 'This would take an allocation beyond',
  // The bulk filter form's refusals the fixtures answer as the server does.
  'Narrow the filters first.', 'Check it again before changing them.', 'Tick the rows instead.', 'expectedCount is required with filter',
  // Fund underfunded from a category: the refusal the fixtures answer as the server does.
  'or below zero, not both.',
  // The second budget's hidden category (the mock-up's Gym).
  'tr-gym',
  // The sign-in settings save's version refusals the fixtures answer as the server does.
  'the whole number the settings were read with.', 'while you were editing them. Reload and try again.',
  // The version the fixtures answer for GET /version, and the update preview's storage key and invented repository (SPEC 4.36).
  '9.9.9-fixtures', 'fixtures-update', 'fixture-owner/fixture-app',
  // Install's refusals the fixtures answer as the server does (SPEC 4.36); the client shows only the answer's words.
  'Only the Windows app installs updates from here.', 'No update is ready to install.',
  // Check for updates' refusal the fixtures answer as the server does (SPEC 4.36, owner 19 December 2026).
  ' is set not to check for updates.',
  // Matching bank rows with typed ones (SPEC 4.19): the trial budget's bank words, and the merge refusals the client only shows
  // from the server's answer.
  'KINGFISHER CRAFT 042', 'PAPERBARK BAKERY 7', 'did not come from a bank feed.', 'it came from an import or a bank feed.',
  // Payee rules (SPEC 4.12): the clash refusal the fixtures answer as the server does; the client only shows a refusal's words.
  'Another rule already uses this text.',
  // The suggested list (SPEC 4.38): a name only the fixtures and the server hold, and the refusal the client only shows from an answer.
  'Phone and internet', 'so the suggested list was not added.', '2026-11-01T00:00:00.000Z',
  // Payments from the bank (SPEC 4.24): the setting's refusal, shown only from the server's answer.
  'Choose an open card or loan.',
  // The bank feed: the preview state's storage key and a label, the invented address and key set, and the server's words
  // the client only ever shows from the GET or a refusal, so a copy in the build means the client kept one.
  'fixtures-bank-feed', 'Address not public', 'budget.example.net', 'fixture-kid-', 'fixture-modulus-', 'Set DATA_DIR to a kept volume first.',
  'stops every bank connection made with the old ones until each is made again.', 'A key you pasted into openfeed must be pasted again.',
  'The bank feed keys can no longer be read.', 'or paste the public key into openfeed instead.', 'To clear them, send both empty.',
  // Bank feed step 2 (docs/SPEC.md 4.18): the invented banks, accounts, ids and preview label, and the server's state words
  // and refusals, which the client only ever shows from an answer, so a copy in the build means the client kept one.
  'Example Bank', 'Bills Saver', 'Low Rate Card', 'Rewards Card', 'ba-4410', 'Set up, IDs saved', 'app-3f6c2a9e-0b41-4d7a-9c55-1e8f20d4b7a6',
  'Waiting for sharing to be agreed at openfeed.', 'Reconnect needed.', 'Sharing was stopped at openfeed.', 'openfeed credits ran out.',
  'Not updating since', 'There is no bank connection with that id.', 'Only cash accounts and cards can take a bank feed',
  'Only an open account can take a bank feed.', 'This account already has a bank feed.', 'already feeds an account in this budget.',
  'or create the account without a bank feed.', 'The start date cannot be after today.', 'Choose it again from the list, or connect the bank again.',
  'Only an administrator can manage bank feeds.', 'leave openingCents out.', 'Set up the bank feed in Settings first.', 'Return to a page of this budget.',
  'This bank feed is already being updated.', 'That account has no bank feed.', 'Copy both from openfeed', 'Send both the client ID and the App ID.',
  // The top-up address comes from the server's link view; the server's kind-change refusal.
  'app.openfeed.au', 'Stop the feed before changing its kind.', 'The start date can only move earlier.',
  'so the start date cannot move earlier.', 'cannot reach its bank account just now.',
  // The AI assistant (SPEC 4.40): the invented key and address, and the server's words the client only ever shows from an answer.
  // The invented key is caught by 'opens_nothing': its prefix 'sample_' is also React Native's list code (sample_count).
  'opens_nothing', '192.168.1.20', 'so this address must work away from home.', 'This address only works on',
  'need an HTTPS address with no port', 'Only an administrator can manage the AI assistant.', 'This was changed while you were looking at it.',
  'includePayees is required: true or false.', 'includePayees is not taken with replaces',
  // A loan's rates and its bank's figures (SPEC 4.25): refusals the client only ever shows from an answer.
  'Only a loan account has rates.', 'A loan keeps at least one rate.', 'A loan rate must be between', 'There is no such rate on this loan.', 'Only a loan account has loan details.',
  'openfeed did not answer.',
  // Bank file import (SPEC 4.31): the server's refusals and column words the fixtures answer, which the client only ever shows
  // from an answer.
  'Choose a CSV or OFX file exported from your bank.', 'This file has no transactions.', 'Export one account at a time.',
  'not Australian dollars.', 'The columns could not be worked out from this file.', 'Choose which column is the Amount, or which are Out and In.',
  'Each column can be chosen for one thing only.', 'This account changed since the preview.', 'Reopen it before importing a file.',
  'A bank file goes into a cash account', 'Preview the file first: planHash is required.', 'A file can be read with 2 to 50 columns.'];
// The website's build by default; the phone version's export when a folder is named (docs/SPEC.md 4.44).
const dist = process.argv[2] ?? new URL('../dist/', import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, '$1');

function files(dir) {
  return readdirSync(dir).flatMap((name) => {
    const path = join(dir, name);
    return statSync(path).isDirectory() ? files(path) : [path];
  });
}

const found = [];
for (const file of files(dist)) {
  if (!/\.(js|css|html|map|json|txt)$/.test(file)) continue;
  const text = readFileSync(file, 'utf8');
  for (const marker of MARKERS) if (text.includes(marker)) found.push(`${file}: "${marker}"`);
}

if (found.length) {
  console.error('Fixture data found in the production build:\n' + found.join('\n'));
  process.exit(1);
}
console.log(`No fixture data in ${dist}.`);
