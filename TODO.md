# Follow-ups

Open items found during the build that were not fixed in the slice that found them. One line each. Decisions that need the owner are marked **owner**.

- Funded ahead, week 0 starts on Monday and includes days already gone, so it understates slightly (the safe direction). `src/Engine/Needs/FundedAhead.cs:50`.
- A ledger entry with a default date (0001-01-01) is accepted and stretches the month range to tens of thousands of months; reject it. `src/Engine/BudgetMaths/BudgetModel.cs:96`.
- The engine trusts that transfer legs arrive in equal and opposite pairs; a single leg silently removes cash from the budget. Check the pairing in the engine or guarantee it in the API with a test. `src/Engine/BudgetMaths/EntryEffects.cs:72`.
- **owner** A later month "has data" even if its only entries have no budget effect (loan interest), which can change an earlier month's Unallocated after the fact. Follows the spec wording. `src/Engine/BudgetMaths/BudgetCalculator.cs:59`.
- **owner** One card spending while another refunds in the same category can show the first card's payment category higher than the cash set aside for it; totals still conserve. `docs/SPEC.md` 2.4 step 4.
- Missing engine tests: cash-to-Tracking transfer with a category, Tracking sale flagged income, categorised card starting balance, single-leg cash-to-card transfer. `tests/Engine.Tests/BudgetMaths`.
- A sign-in settings save can still commit between the single-sign-on callback's read of the settings version and the callback's own save, so that one round trip completes under the old settings. The database check of `docs/SPEC.md` 4.1d only narrows the window; the deeper fix is to make the callback's own save conditional on the version row. `src/Api/Auth/OidcSetup.cs`.
- Two own-password changes made at once from two sessions of the same person sign both sessions out: each re-issues with its own stamp and the later stamp wins. Fail-safe (the person signs in again), but surprising. `src/Api/Auth/AuthEndpoints.cs`.
- A password sign-in whose stored hash needs a re-hash also writes `PasswordHash`, so if an admin resets that password between the sign-in's read and its save, the old password's re-hash overwrites the reset (the session itself still dies on the stamp). Predates the sign-in hardening. Write the re-hash only if the hash read is still the stored one. `src/Api/Auth/AuthEndpoints.cs`.
- The key-file mode tests (`tests/Api.Tests/Auth/KeyFileModeTests.cs`) are skipped on Windows and had not yet run anywhere when they landed; check their first CI run. `src/Api/Auth/DataProtectionSetup.cs`.
- Session pruning reads every `Session` row in the instance after each sign-in. Fine for a household; filter by age and user in SQL (narrowing only, ages still compared in memory) if instances grow. `src/Api/Auth/SessionStore.cs`.
- Shared API helpers (`ApiProblem`, `ApiErrorFilter`, `PatchBody`, `CentsText`) live in `src/Api/Accounts`; move them to `src/Api/Infrastructure`.
- Database atomicity of an ingest batch relies on a single `SaveChanges` and has no failure-injection test. `tests/Api.Tests/Ingest`.
- Deployment note: if the app ever listens on a Unix socket, the forwarded-headers middleware trusts the first hop; only safe behind a proxy that appends the client address. `src/Api/Auth/ForwardedHeadersSetup.cs`.
- Payment category groups are found by name; renaming "Credit card payments" makes the next card create a duplicate group. Mark them with a system kind. `src/Api/Categories/CategoryRules.cs:72`.
- Creating a bill does not link transactions that already exist; offer to link recent matching ones. `src/Api/Scheduled`.
- Occurrence matching ignores amounts, so two bills in one category can be linked the wrong way round. `src/Api/Scheduled/OccurrenceMatcher.cs`.
- A pay is matched to income by a plain substring of its name, so a pay called "Pay" also matches a "PayPal" refund; a pay with no account matches income on any account. `src/Api/Scheduled/OccurrenceMatcher.cs:85`.
- Fund underfunded on a past month uses that month's Unallocated, which can push later months negative; two requests at once can both spend the same Unallocated. `src/Api/Budget/BudgetService.cs:49`.
- Matching issues queries per row, so a large import is slow. Batch them. `src/Api/Scheduled/OccurrenceMatcher.cs`, `src/Api/Ingest/IngestFeature.cs`.
- Funded ahead uses paid-through as at the end of the current month, not today, so payments dated later this month count as made. `src/Api/Budget/BudgetComputation.cs:57`.
- No database unique index on (scheduled item, occurrence date), so two concurrent requests could both settle one occurrence. `src/Api/Scheduled`.
- An empty budget reports "Funded ahead 104 weeks" (the cap); show a dash when no category has a need. `src/web`, `src/Engine/Needs/FundedAhead.cs`.
- No endpoint deletes a category group, and none lists transactions needing a category across accounts (the client reads every register). `src/Api/Categories`, `src/Api/Transactions`.
- `docs/SPEC.md` 4.3 table predates the built shapes for settings, groups, categories and `need`; 4.8 and 4.9 are correct. Tidy the table.
- Switching a category between a plain need and a bill is two calls from the client; if the second fails the first has already removed the old one. Add one server call that replaces a category's need atomically. `src/web/src/pages/budget/NeedDialog.tsx:58`, `src/Api/Categories`.
- GitHub Actions warns that the actions used target Node 20; move to their newer major versions. `.github/workflows/ci.yml`.
- `vite build` refuses to bundle fixtures; say so in `docs/DEPLOY.md` or a web README.
- Balancing rows on card and loan accounts created before `IsBalancing` existed are not marked, and uncategorised cleared rows from before the category rule can still be reconciled. Backfill by memo and account kind. `src/Api/Accounts/Reconciler.cs`.
- Paid-through is the latest settled occurrence, so once a later occurrence is paid an earlier unpaid one is forgotten. Track settled occurrences individually. `src/Api/Scheduled/Settlements.cs`.
- A line item funds by its own priority; a parent category has none. Decide whether a parent should set a default for its items. **owner**
- A sign-in settings form left open while another admin saves will overwrite their change; only two saves at the same instant are refused. Return a version from `GET /auth/settings` and require it on save. `src/Api/Auth/SignInSettingsEndpoints.cs`, `src/web`.
- Existing loans get their repayment bill only when the loan is next saved (open the account, Save). Add a one-off backfill at start-up if anyone else has loans from before this change. `src/Api/Scheduled/LoanRepaymentBill.cs`.
- An explicit link (`scheduledItemId`) sent for a transfer entered from the loan's side is refused, because the category is on the cash leg. Apply it to the carrying leg. `src/Api/Transactions/TransactionWriter.cs`.
- A loan deleted of its bill on purpose, with no other need, gets the bill back the next time the loan is saved. Decide whether "no need at all" should stick. **owner**
- Reopening a closed loan switches its repayment bill on even if the owner had switched it off before closing. `src/Api/Accounts/AccountService.cs`.
- Loan payment categories created before 30 November 2026 stay Important; only new ones start Critical.
- The web fixtures do not create a loan's repayment bill, so `npm run dev:fixtures` differs from the server there. `src/web/src/api/fixtures/index.ts`.
- When a bill's schedule or start date moves, payments are not matched again to the new occurrences: one that was unlinked, or one whose link is now before the start date and so counts for nothing, leaves the moved occurrence showing unpaid, and editing the payment keeps the old link. Re-run the matcher over both kinds. `src/Api/Scheduled/ScheduledRules.cs`, `src/Api/Scheduled/OccurrenceMatcher.cs`.
- Switching any bill back on (need window, Active) counts every occurrence since it was last paid as owed. A loan reopened does not, since its start moves to today; give a bill switched back on by hand the same choice. `src/Api/Scheduled/ScheduledItemService.cs`.
- A loan's `nextDue` is stored once and also sent back by the account window on every save, so the server has to work out whether it was really changed. Send it only when the owner edits it, or keep it only on the bill. `src/Api/Accounts/AccountService.cs`, `src/web/src/shell/AccountDialog.tsx`.
- The need window's loan warning does not work out whether a different schedule's yearly total still covers the repayments; it asks for a check. `src/web/src/budget/logic.ts`.
- `ScheduledItem.StartDate` means both where the schedule begins and the date nothing is owed before, and a loan's schedule is held twice (`LoanTerms.NextDue` and its bill). Three reviews each found a path where that bit. Keep an owed-from date apart from the schedule start, and let the bill be the only holder of a loan's schedule. `src/Api/Scheduled`, `src/Api/Accounts/LoanTerms.cs`.
- The funding options' Trim and Take back targets are worked out on the client by subtraction from figures on screen. Send each option's target allocation from the server. `src/web/src/budget/logic.ts`, `src/Api/Budget/BudgetMonthShaper.cs`.
- Fund to Needed and Trim back to Needed act on the month's Needed even when the panel shows a Week, Fortnight or Plan figure. Word them for the month in those views. `src/web/src/pages/budget/FundingOptions.tsx`.
- A card's payment category shows "Spent last month" for what was paid to the card. Leave it out or reword it there. `src/Api/Budget/BudgetMonthShaper.cs`.
- The funding averages count months from the earliest transaction of any kind, so a tracking-account row older than the budget's own data adds empty months and lowers them. `src/Api/Budget/BudgetComputation.cs`.
- "Last signed in" is the start of a session that can last up to 90 days, so an active person can look long gone. A "last seen" was left out of the sign-in hardening (`docs/SPEC.md` 4.1d) because it writes on the read path; if wanted, write it at most once an hour. `src/Api/Auth`.
- `mockups/settings.html` still shows an invite link as a path, a copy-again note and the inviter's name; `docs/SPEC.md` 4.1b wins. Bring the mock-up into line.
- An invite inserted in the instant its creator is being demoted is missed by the demotion's clean-up. Accepting refuses it while the creator is not an admin, but it works again if they are re-promoted within its 7 days. Record an invite epoch on `User` that a demotion bumps and the invite must match. `src/Api/Auth/InviteService.cs`, `src/Api/Auth/UserEndpoints.cs`.
- The button icon check refuses SVGs saved as UTF-16, with an `xml-stylesheet` instruction or a namespaced root (`svg:svg`), and accepts entity declarations inside a doctype (browsers cap their expansion; only an admin can upload). Widen or tighten if a real file trips it. `src/Api/Auth/ImageKinds.cs`.
- No test proves the icon upload's memory bound when the body has no length; the read loop does bound it. `tests/Api.Tests/Auth/SignInIconTests.cs`.
- `useBudgetGone` handles a budget once per page address, so a budget removed, given back and removed again while the person stays on one page is not picked up the second time until they change page. Clear the handled id when `GET /budgets` lists it again. `src/web/src/shell/useBudgetGone.ts`.
- `POST /users` (temporary password) takes no `budgetIds`, and an invite's budgets cannot be changed after it is made; the client says so on both forms. `src/Api/Auth/UserEndpoints.cs`, `InviteEndpoints.cs`.
- The import answers any database failure during apply as 409 `try-again`, including ones a retry cannot fix (a value too long, say). Narrow it to clashes. `src/Api/Import/ImportFeature.cs`.
- A loan or card imported before payment categories could be chosen (or with none chosen) keeps its history in an ordinary category beside its empty payment category, and the importer cannot be asked again for an account already here. Moving the rows and allocations across is by hand. `src/Api/Import/ImportPlanner.cs`.
- A YNAB category id that transactions use but the export does not list ("Removed category 1") is not offered as a payment category. `src/Api/Import/ImportPlanner.cs`.
- No supported Postgres version is written down; the migrations use `gen_random_uuid()`, which needs 13 or later (CI runs 17). Say so in the deployment notes.
- Payees: no test covers keyboard row navigation in the table, and Delete is hidden from the cached transaction count rather than left to the server. `src/web/src/pages/budgetSettings/Payees.tsx`.
- The Runway's first cell uses needs as at the month's last day, while the coming-up strip and `nextDue` use paid-through now, so a payment dated after this month and linked to an earlier occurrence shows as overdue in the Runway but not in the strip. `src/Api/Budget/BudgetComputation.cs`.
- Register: a single-category row on a hidden category opens with an empty Category box and is refused before saving, because hidden categories are not offered (split lines show theirs as "Name (hidden)"). Do the same for the row. `src/web/src/pages/account/EntryRow.tsx`, `src/web/src/register/entry.ts`.
- Register: with the running total hidden, an edit row's buttons sit in a column of their own past In (the header's eighth cell is hidden, the row's is not). Check the look with the owner. `mockups/assets/dosh.css`.
- Fixtures ignore `transferAccountId` on `PATCH /transactions`, so a row turned into or out of a transfer (and a split turned into one) does nothing in fixtures mode. `src/web/src/api/fixtures/index.ts`.
- Register at phone width: the split lines' Category boxes are narrow and the row's buttons sit off to the right, as for any edit row; the table scrolls sideways. `mockups/register.html`.

## Undo and redo (4.14), left after review
- A bulk delete of one row is labelled "deleted 1"; it could name the row.
- `IsUndone` cannot see an undo and a redo that both finish inside another undo of the same allocation step; Postgres's serialisable transaction catches that, sqlite cannot interleave it.
- Undo by hand not yet tried for a reconcile, or at phone width against the real server.
- Step 5 refuses undoing a change on an account closed since; a hand tick on a transfer whose other account closed is allowed, undo of it is too (context rows are exempt), but this pair has no test.

## Updating and versions (owner, 1 December 2026)
- Take a database snapshot automatically before a new version applies a migration, so a one-click update is safe without a manual backup first.
- Show the running version at the bottom of the side panel. The build already carries its version for the start-up log line.
- An in-app "update available" notice for admins. Build just before the image goes public: a private image cannot be checked without a stored token. No update button inside the app: replacing its own container would need Docker access.
- A bulk action still runs bill matching and payee memory one row at a time; setting a category on thousands of rows is slow. `src/Api/Transactions/TransactionWriter.cs`.
