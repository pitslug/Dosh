# Follow-ups

Open items found during the build that were not fixed in the slice that found them. One line each. Decisions that need the owner are marked **owner**.

- A sign-in settings save can still commit between the single-sign-on callback's read of the settings version and the callback's own save, so that one round trip completes under the old settings. The database check of `docs/SPEC.md` 4.1d only narrows the window; the deeper fix is to make the callback's own save conditional on the version row. `src/Api/Auth/OidcSetup.cs`.
- Two own-password changes made at once from two sessions of the same person sign both sessions out: each re-issues with its own stamp and the later stamp wins. Fail-safe (the person signs in again), but surprising. `src/Api/Auth/AuthEndpoints.cs`.
- A password sign-in whose stored hash needs a re-hash also writes `PasswordHash`, so if an admin resets that password between the sign-in's read and its save, the old password's re-hash overwrites the reset (the session itself still dies on the stamp). Predates the sign-in hardening. Write the re-hash only if the hash read is still the stored one. `src/Api/Auth/AuthEndpoints.cs`.
- Shared API helpers (`ApiProblem`, `ApiErrorFilter`, `PatchBody`, `CentsText`) live in `src/Api/Accounts`; move them to `src/Api/Infrastructure`.
- No test races two fund underfunded runs against each other; it is now the only money rule that rests on the serialisable transaction (a Postgres test).
- The import writes allocations in its own transaction at default isolation, so it is the one allocation writer that can race fund underfunded.
- On a loan closed here that was imported before plain loan rows stopped needing a category, each old Uncleared-and-waiting row is listed as "skipped: the account is closed here" on every import re-run until it is ticked (`ImportPlanner.LandPlain`). True, nothing is written, but it repeats.
- No endpoint deletes a category group. `src/Api/Categories`.
- The rule "a plain row outside the budget takes no category" is written in six places: `TransactionRules.TakesNoCategory`, `TransactionShape.Check`, `TransactionWriter.CanClearAsync`, the SQL narrowing in `AccountAttention.Candidates`, `ImportPlanner.AddPlain`, and on the web `plainRowTakesNoCategory` and the fixtures. Give it one predicate the shape check, bulk clear and the planner all call (the SQL narrowing and the client can only mirror it). `src/Api/Transactions/TransactionRules.cs`.
- Balancing rows on card and loan accounts created before `IsBalancing` existed are not marked, and uncategorised cleared rows from before the category rule can still be reconciled. Backfill by memo and account kind. `src/Api/Accounts/Reconciler.cs`.
- A sign-in settings form left open while another admin saves will overwrite their change; only two saves at the same instant are refused. Return a version from `GET /auth/settings` and require it on save. `src/Api/Auth/SignInSettingsEndpoints.cs`, `src/web`.
- Existing loans get their repayment bill only when the loan is next saved (open the account, Save). Add a one-off backfill at start-up if anyone else has loans from before this change. `src/Api/Scheduled/LoanRepaymentBill.cs`.
- A loan's `nextDue` is stored once and also sent back by the account window on every save, so the server has to work out whether it was really changed. Send it only when the owner edits it, or keep it only on the bill. `src/Api/Accounts/AccountService.cs`, `src/web/src/shell/AccountDialog.tsx`.
- The need window's loan warning does not work out whether a different schedule's yearly total still covers the repayments; it asks for a check. `src/web/src/budget/logic.ts`.
- A loan's schedule is held twice (`LoanTerms.NextDue` and its repayment need). Let the need be the only holder. `src/Api/Scheduled`, `src/Api/Accounts/LoanTerms.cs`.
- The funding options' Trim and Take back targets are worked out on the client by subtraction from figures on screen. Send each option's target allocation from the server. `src/web/src/budget/logic.ts`, `src/Api/Budget/BudgetMonthShaper.cs`.
- "Last signed in" is the start of a session that can last up to 90 days, so an active person can look long gone. A "last seen" was left out of the sign-in hardening (`docs/SPEC.md` 4.1d) because it writes on the read path; if wanted, write it at most once an hour. `src/Api/Auth`.
- An invite inserted in the instant its creator is being demoted is missed by the demotion's clean-up. Accepting refuses it while the creator is not an admin, but it works again if they are re-promoted within its 7 days. Record an invite epoch on `User` that a demotion bumps and the invite must match. `src/Api/Auth/InviteService.cs`, `src/Api/Auth/UserEndpoints.cs`.
- A loan or card imported before payment categories could be chosen (or with none chosen) keeps its history in an ordinary category beside its empty payment category, and the importer cannot be asked again for an account already here. Moving the rows and allocations across is by hand. `src/Api/Import/ImportPlanner.cs`.
- A YNAB category id that transactions use but the export does not list ("Removed category 1") is not offered as a payment category. `src/Api/Import/ImportPlanner.cs`.
- The cause of the loan accounts whose transactions did not add up to YNAB's balance at the first real import (YNAB's loan balance holding interest its transaction list does not) is inferred from one owner's data, not confirmed against YNAB's documentation. Check it there; if it holds, the warning could say so for loan accounts. `src/Api/Import/ImportPlanner.cs` (`ListUnbalanced`), `docs/SPEC.md` 4.11.
- The import's apply still scans the tracked rows once per written row in a few places: `ImportWriter` (`CollectAsync`, the created row's `Local.Single`, and `Hash`, which looks for each row's split lines), `TransactionWriter` (`FindImportedAsync`, `Current()` behind `OtherLegAsync` and `SplitLinesOfAsync`), `PayeeDirectory.CreateNew` and `IngestService`'s other-leg lookup; a re-run's updates and removals still query per row for their legs and lines. With change detection manual these are cheap (measured on the invented household, first import, Debug, sqlite: 1.2 s for 2,000 source rows, 6.7 s for 9,000, a little worse than linear; fitted, about 20 s at 20,000 rows and 80 s at 50,000), but they are quadratic in principle. Index the tracked rows by import id, pair and split parent once if larger imports need it. `src/Api/Import/ImportWriter.cs`, `src/Api/Transactions/TransactionWriter.cs`.
- Which categories hold line items is read once per import apply, so a line item another request adds under a category during the rows phase is not seen and a row may land on that category. The race existed before (the check was per row, not locked); the window is now the whole rows phase. `src/Api/Transactions/ImportLookups.cs`.
- A held row the import leaves unchanged still rises one revision (it is written at the first save to check the hold; a changed row rises two). That can make an undo step for that row stale though its content did not change. Pre-existing. `src/Api/Import/ImportWriter.cs` (`LoadAndHoldAsync`).
- An import's Apply is tied to its request: it runs only while the request is open, and the person sees nothing (no progress, and no outcome if the answer is lost) until it answers. A separate later piece: progress and outcome, without changing what the apply writes. `src/Api/Import/ImportFeature.cs`, `src/web`.
- **owner** A tracking account whose transactions do not add up is listed on the run that creates it, though its balance here is YNAB's figure and nothing needs correcting. Drop it from the list if it is only noise. `src/Api/Import/ImportPlanner.cs` (`ListUnbalanced`).
- `useBudgetGone` keeps its own set of budgets already handled and clears an entry when `GET /budgets` lists it again; deriving "already handled" from the list's contents would leave one source of truth. `src/web/src/shell/useBudgetGone.ts`.
- **owner** Register: above phone width the columns are fixed by the header (owner, 1 December 2026: edit mode never changes column widths). With the running total hidden, the running-total column keeps no width and the state column widens to 152 px in every state, idle included, so an edit row's buttons fit there; check the look. At phone width (up to 760 px) the table still lays out from its contents and scrolls sideways, so entering edit mode there still moves columns (Date about 64 to 138 px). `mockups/assets/dosh.css`.
- **owner** Register at phone width: the split lines' Category boxes are narrow and the row's buttons sit off to the right, as for any edit row; the whole register table (about 616 px at a 375 px screen) scrolls sideways, editing or not. A clean fix is a phone layout for the register (stacked rows, or editing in a sheet), which needs a design decision first. `mockups/register.html`.
- **owner** Register: the edit row cannot empty a stored loan or tracking transfer's Category box (it is required, as on every row), though `PATCH` with `categoryId: null` from either leg clears it while uncleared. Decide whether the web should offer that. Undo step words ("transfer to Home loan") still say transfer for a payment. `src/web/src/register/undo.ts`.
- The approve decision for a loan-side leg can rest on the other leg's category, which is not held against a concurrent edit (same as the tick). `src/Api/Transactions/TransactionWriter.cs`.
- **owner** Needs by a date, top up: a payment still outstanding when the next cycle begins leaves its money counted towards the new cycle, so that month asks too little (for a cycle longer than a month, the whole cycle asks nothing and shows covered) and the line goes short when both land; the forward figures do not show it. Cannot be fixed without tying payments to occurrences, which `docs/SPEC.md` 4.15 removed. Watch it in the parallel-run month.
- **owner** Covering money for a need by a date (funded ahead, Runway) excludes all spending on the line in the cycle, not only the payment, so a line that also pays for other things looks better covered ahead than its cash is. `docs/SPEC.md` 2.2.
- **owner** The upgrade migration `HidePaymentCategoriesOfClosedAccounts` hid every closed account's payment category without the money check (SQL cannot work out Available); one that held money is still in the totals and can be shown again in Budget settings. Decide whether to look for any such category after upgrading. `src/Api/Data/Migrations`.
- A hand hide of a payment category racing a reopen of its account can leave an open account's payment category hidden: `Category` has no concurrency token, so the hide's check (account closed) can be stale when it saves. `src/Api/Categories/CategoryService.cs`, `src/Api/Accounts/AccountService.cs`.
- After a payment category is hidden, an allocation, an undo, or an edit on its closed account can still put money into it, out of sight; the money check runs only at hide time. `src/Api/Budget/BudgetService.cs`, `src/Api/Undo`, `src/Api/Transactions`.

- The register's "Last reconciled 30 Nov" in the account header is not a transaction's date and keeps its short form; say if it should carry the year too. `src/web/src/pages/account/AccountHeader.tsx`.

## Undo and redo (4.14), left after review
- `IsUndone` cannot see an undo and a redo that both finish inside another undo of the same allocation step; Postgres's serialisable transaction catches that, sqlite cannot interleave it.
- Undo by hand not yet tried for a reconcile, or at phone width against the real server.

## Updating and versions (owner, 1 December 2026)
- Take a database snapshot automatically before a new version applies a migration, so a one-click update is safe without a manual backup first.
- Show the running version at the bottom of the side panel. The build already carries its version for the start-up log line.
- An in-app "update available" notice for admins. Build just before the image goes public: a private image cannot be checked without a stored token. No update button inside the app: replacing its own container would need Docker access.
- A bulk action still runs payee memory one row at a time; setting a category on thousands of rows is slow. `src/Api/Transactions/TransactionWriter.cs`.

## Register entry (owner, 1 December 2026), left after the build

## Ideas from the owner (1 December 2026)
- **Hidden categories, kept out of the way.** For something no longer needed (a cancelled subscription) that cannot be deleted because transactions use it. A category can already be hidden in Budget settings and keeps its transactions; what is wanted is a "Hidden" group that collects them and sits at the bottom of the budget page, collapsed by default, so they can be found and brought back. Decide what a hidden category with money still in it shows. The owner wants hiding offered as a button in the category's editing panel (1 December 2026): clicking a category's name opens a small panel with the name to edit and Hide, Delete, Cancel and OK; hidden categories then collect in the Hidden group at the bottom of the budget page. Dosh's own buttons and wording. Needs a mock-up.
- **Update Payee Settings.** (owner, 2 December 2026) Once payees have their own window, decide what goes in it beyond today's rename, merge and delete: a category choice for each payee (follow its history, always use the owner's choice, or never fill), and renaming rules that turn text from the bank into a saved payee. Renaming rules have nothing to act on until bank sync or a bank file import brings raw text in. Dosh's own wording and look. Needs a mock-up. **owner**

## Left after the split and move batch (2 December 2026)

## Left after the fortnightly need (2 December 2026)
- `whyText` in `src/web/src/budget/text.ts` works the weekly and fortnightly month figures out in the client, a second copy of the server's rounding rule; the server could supply the sentence's figures.
- A row stored with an undefined kind or mode before enums had to be words (a `Needs` row whose `Kind` is not `Weekly`, `Fortnightly` or `Monthly`, or whose `Mode` is not `TopUp` or `SetAside`) still breaks every budget read of its budget (`BudgetSnapshot.BuildNeeds` throws). Find one with `SELECT "Id", "BudgetId", "Kind", "Mode" FROM "Needs" WHERE "Kind" NOT IN ('Weekly','Fortnightly','Monthly') OR "Mode" NOT IN ('TopUp','SetAside')`; the same holds for a scheduled item's `Mode` and `Pattern`, which the engine also reads.
- A person cannot change only the letter case of a twin category's name while the other twin exists (it is refused as a clash); rename the other first. Decide if that matters. **owner**

## Left after the one-name rule (2 December 2026)
- Name what is there (built 3 December 2026, SPEC 4.9) is not an undo step, like every category change; it is put back by hand (SPEC 4.9 says how). The ask's words say "transactions, allocations or a need" rather than the proposed "transactions", because a need alone also triggers it: confirm the words. A hidden category with history is refused rather than asked about. **owner**

## Left after the budget windows (2 December 2026)

## Left after All accounts (server side)

- **A transfer found through its open leg counts with that leg's sign.** When a transfer's cash account is closed, a category filter finds it by its other leg, and the totals add that leg's own amount: a $300 loan repayment under its category then reads as $300 in, not out. One rule for which leg stands for a transfer and what signed amount its effect adds would fix both; SPEC 4.4 says so, and `AllAccountsTests.A_transfer_whose_cash_leg_is_on_a_closed_account_is_found_by_its_open_leg` and `AllAccountsTransferFilterTests` pin it; the fix rewrites them.
- **`FullCategoryName` throws if called on rows loaded without `forSearch`.** Not reachable today; make it impossible by type, not by a flag.
## Left after fund a period (2 December 2026)

## Left after the monthly buffer (server side)

- **"Takes no funding" lives in two places**: the sign guard in `PeriodFunding.Run` and `BufferNeed.Underfunded`. One predicate on `Need` that both read would be the deeper form.
- **The buffer nomination race test** (Postgres-only) passes in CI but has not been proven by removing the guard once there.

## Left after All accounts (screen side)

- **The budget page has the same read-before-write join the registers had.** Allocate in month M, switch to M+1 while the write is in flight: the M+1 read began before the commit, invalidation joins it, and it lands as fresh. `refreshAfterWrite` cannot simply cancel budget keys, because `useAllocate` and `useMove` write the answer into the cache with `setQueryData` before refreshing and a reverting cancel would wipe it. Cancel before the `setQueryData`, or do not revert there.
- **Bulk recategorise skips transfers**, so a ticked loan repayment is not changed from the bar (the mock-up drew that it would). The bulk bar offers no Unallocated.
- **The side-panel dot on All accounts has no number**, because the client adds up no counts; the server could send one.

## Left after the budget table became month only (owner, 3 December 2026)

- **Fund by pay period** (idea, owner): someone paid weekly or fortnightly wants "how much do I put in from this pay". Not a table view and not a separate cadence setting: tie one funding button to the pays already set up in Income ("Fund until next pay"), which have real dates, so "which fortnight" is known. A 4-weekly cadence would need an anchor date of its own. Not built.

## Left after select everything matching (3 December 2026)

- **The count is the filter form's only fingerprint of the list shown**: a row leaving and another joining between the read on screen and the press keeps the count and passes. A hash of the matched ids and revisions, sent back with the request, would be stronger. `src/Api/Transactions/TransactionWriter.cs`, `src/web`.
- **The confirm does not say how many matched rows are reconciled**: the page knows that only for the rows loaded, and the client counts nothing. The server could send it with the list.

## Left after the need aggregate (server side)

- **The need write carries no revision.** An unedited Save from a window opened before another tab changed the schedule is safe (`keep`), but an edited one writes over the other tab's change. `scheduledItemId` only catches a replaced item. A stamp of the stored schedule echoed by the write would close it (no ids in the hash).
- **"Does not repeat"** (a one-off need by a date) is not built: its saving period is undefined in the engine (with today's rules it asks nothing until the due month, then everything). Its own engine package, with worked examples through `Scenario.Run`; then the window's Repeats gains the choice.
- **Rebuilding on `baseDue` when today is between the base date and the moved date** starts the schedule on a date already past, so the next date is next month's.

## Left after the need window (screen side)

- **The window composes what it says back from three sources** (the form, the read, the preview) and keeps them in step with keys. Deeper form: the preview answers with everything the sentence says for the body sent, so the client composes nothing.
- **The loan warning is confirmed by pressing Save again**, policed with `detail` and a timer. Deeper form: its own confirm state with its own control, so no press aimed at Save can land on the confirm. A quick deliberate second press within the double-click interval is ignored with no feedback.
- **A preview refusal about the amount can sit beside a corrected amount** for one round trip, because ready answers are matched without the amount. Key refused answers on the whole body.

## Held for the month (review of 3 December 2026, advisories)

- **A need by a date asks for the whole shortfall in one month once its cycle was over-covered**, but spreads it over the months left otherwise. As briefed; a discontinuity the owner may notice.
- **`BillNeed.AllocationTarget` builds the cycle twice per call** (cost only).

## Payees: Delete unused (review of 3 December 2026, advisories)

- **The question's count is the list's, not what the server deletes**: a row deleted on another device meanwhile makes it delete one more. The toast says the true number. Deeper fix: send `expectedCount` and refuse on a difference, as the bulk filter does.

## Bulk category change on past rows (owner, 3 December 2026: not critical)

- Moving past months' transactions to another category leaves their allocations behind, so the new category is overspent in each past month (taken from Unallocated) and the old one holds the money. An offer to move the allocations with them (per past month, the spending moved) would leave every month's Available and Unallocated as they were. Open: what counts as 'bulk' (any change to a row dated before this month would do it, one row included).

## Changes this month (review of 3 December 2026, advisories)

- **Order rests on the wall clock** (`AtTicks`): a clock stepped backwards between two writes shows false gap lines for a fully recorded history. Deeper fix: order by a database sequence.
- **The read's one snapshot is untested** (`RepeatableRead` in `AllocationMoves.ReadAsync`); sqlite cannot show it. A Postgres test that interleaves a write between the two reads would pin it.

## Fund it, below zero (review of 3 December 2026, advisories)

## Fund it from a category (review of 3 December 2026, advisories)

- **Cost with a far-future date**: the run now always reaches the last data month, so one transaction dated decades ahead makes every read walk those months for each need.
- **The fixtures' spare reads December's figures in every month** and only the buffer has later months, so no web test sees a forward cap on another category.

## Fixtures (review of 3 December 2026, round 1, advisories)

## Web tests and fixture guard (review of 3 December 2026, round 1, advisories)

## Round two (review of 3 December 2026, advisories)

## Fixtures, leftovers (review of 3 December 2026, advisories; for the closing fixture package)

- **The fixture's `{ state }` path asks `needsCategory`, not the shape rule**, so a plain tracking row with no category clears there; the server answers 409 "Choose a category before clearing this transaction." Work out the stored row's shape `hasCategory` once and feed both paths.
- **`settleRepayment` takes the next due date from `firstDue`**, ignoring a weekend rule or offset (`datesFrom` applies them, as `ScheduledRules.NextDue` does); it also sets `monthNeed` as amount times repayments, ignoring a need the owner set aside.
- **`loan.nextDue` can go stale**: `updateScheduledItem` never recomputes `bill.nextDue` (or `monthNeed`).
- **Changing an account's kind to loan** in the fixtures creates no payment category and stores `loan` on a non-loan silently; the server creates the category and need, and refuses `loan` on a non-loan with 400.
- **The fixture's close refusal words** ("Bring the balance to zero first.") differ from the server's ("{name} has a balance of {amount}. An account can only be closed at zero."). `EditTransactionRequest` in `src/web/src/api/types.ts` lacks `cleared`, which the server accepts.

## Owner decisions, 3 December 2026 (being built)

- **Hiding a category that holds money asks to return its Available to Unallocated** (owner decision): built on branch `r4-hide-returns` (b6ae078, not merged) and backed out after its third blocked review, as agreed with the owner (two blocked reviews on the same package: stop patching). What it holds: a server `returnableCents` (the lowest Available from the month on, the buffer release's cap), a move refused with `return_changed` when that figure changed, the question and its words on the budget page and in the Categories window, the safety net showing hidden rows whose month is not zero, no funding on a hidden row's panel. The last review's blocker: a refusal's words live apart from the question's state, so a path that drops the question (Cover overspending, Show, another Hide) leaves them to appear under another category's box. Deeper fix before merging: keep the refusal inside the question's own state (`{ id, back, key, error }`). Its other notes: the window rechecks no other row's question after its re-read; Cancel leaves the words; window tests use fixed sleeps.

## Owner decisions, 3 December 2026 (settled, nothing to build)

- **Card refunds across cards stay as they are**: one card spending while another refunds in the same category can show the first card's payment category above the cash set aside; totals conserve (owner).
- **A top up need's built-up balance counts as spare, by design**: a real savings category is set aside, never top up (owner).
- **A parent category sets no priority for its line items** (owner).
- **"Payment:" and "Transfer:" stay refused as new payee names in the register**; name such a payee "BPAY Payment" (owner).
- **Split stays in the row menu only**, not on the keys line (owner).
- **Register column floors stay at 80 px** (owner). Widths are remembered per budget in the browser on that device.
- **Hide in the Categories window judges this month** (owner).

- **A need due on the 1st stays asked for in its own month.** Asking in the month before would make a need due on the 14th appear on the 14th; topping up on the 3rd or 4th covers the next 1st (owner).
- **No database backstop for one buffer per budget.** It would need two saves; the serialisable rule is enough (owner).

## Server leftovers (review of 3 December 2026, advisories)

- **A unique-index race in an import now answers 500**, where a fresh preview would succeed (a hand entry creating payee X while an apply plans payee X): treat a unique violation on the indexes an apply can race on as a clash (`try-again`).
- **The `older` line can hide a gap**: the 201st row is dropped without checking that it joins the oldest shown row; emit a gap line when it does not.
- **`averageSpentCents` is still offered on payment categories**, and the fixture does not null `lastMonthSpentCents` there.
- **Bulk clear makes one query per transfer leg** (`OtherLegAsync`); preload pairs by `TransferPairId`.
- **`skippedNoCategory` counts every shape refusal**, including rows already cleared; do the already-cleared check first and word SPEC to match.
- **The 201-write fixture test adds about 12 s to the web suite**; seed the move log in tests (as `importedTransfers` seeds transfers) or turn the fixture latency off for it.
- **The 'deleted 1' undo label** appears only when several rows were sent and the server deleted one (others reconciled or gone); naming it needs the bulk answer to return the deleted ids. The scheduled-item amount bound and the item-9 differences in the fixtures (a move to the place already held; `sortOrder` with a move) are not mirrored.

## Web leftovers (review of 3 December 2026, advisories)

- **Save-on-blur boxes are hand-rolled in each window** (`saving`, queue, refused name, closing, mounted flag). The Categories window drops a leave that arrives while its rename request is still in flight (Payees queues it). Deeper fix: one shared hook both windows use, whose replay asks the box open now what to send. Its review found: a queued save must not run after unmount, nor be dropped when another row's save succeeds.

## Owner decisions, 3 December 2026 (to build in the closing packages)

- **Only entries with a budget effect make a month "have data"**, so loan interest and other no-effect rows never move an earlier month's Unallocated. `src/Engine/BudgetMaths/BudgetCalculator.cs`.
- **An uncategorised transfer between cash and a loan counts once** in the "to categorise" figures and the side-panel dots.
- **Deleting a loan's repayment need sticks**: saving the loan does not recreate it (`LoanRepaymentBill.SyncAsync`); the owner can add it back in the need window.
- **A card or loan may not take a name a category already has** (create and rename), with words naming which.
- **Remove the Week, Fortnight and Year scales from the budget read**, keeping only what the Runway (`RUNWAY_SCALE`) and fund a period use.

## Money rules (reviews of 3 December 2026, advisories)

- **A lone transfer leg is not flagged in the register** (owner, 3 December 2026: a flag was built and backed out after two blocked reviews, because it offered a category the server refused). Its money shows in Uncategorised. For the refactor night: one rule for "lone" shared by the engine (which pairs by date, accounts and amount, `TransferPairing`) and the server (`TransferPairId`), for example `TransferPairId` on `LedgerEntry`, and a category written on a lone leg turning it into a plain row. Two card-leg gaps remain (a lone card leg to cash or to another card is still payment activity).
- **Spare's search scans every month to a far-future data month per step** (`Spare.LargestTakeLeavingLaterMonths`): one allocation dated decades ahead makes every budget read slow. Cap or memoise.
- **`planFundCents` is described as "the month figure Fund to Plan funds to"**, which is untrue for a need by a date (its Fund to Plan is Fund to Needed); the box is drawn only for weekly and fortnightly needs, so nothing on screen is wrong.

## Web closing package (review of 3 December 2026, advisories)

- **The Now box shows its Funded tick whenever nothing is left to add**, including a top up need whose carry covers the month with nothing allocated (no press happened). The owner decided Covered for the Plan box; ask whether the Now box gets the same. **owner**
- **Keys on a tick box reached by Tab act on the current row**, not the box's row (A, C, D, E, Enter, Delete); only the arrows read the box's row (`data-row`). Deeper fix: focusing a row's tick box makes it current (`onFocus` sets `cur`), one rule for every key, and the `data-row` read goes.
- **The fixtures send neither `approvedNow` nor `sourceUnderfundedCents`**; three tests (RegisterKeys, SaveApproves, SplitEntry) stand in with a `withApprovedNow` wrapper that rebuilds the old client rule. Add both fields to the fixtures, then delete the wrappers.
- **Mock-ups lag the words**: `mockups/register.html` still says money out of a card or loan reads "Transfer from Home loan"; `mockups/buffer.html` (`pairBox`) has no Covered state.
