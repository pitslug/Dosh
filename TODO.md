# Follow-ups

Open items found during the build that were not fixed in the slice that found them. One line each. Decisions that need the owner are marked **owner**.

- A ledger entry with a default date (0001-01-01) is accepted and stretches the month range to tens of thousands of months; reject it. `src/Engine/BudgetMaths/BudgetModel.cs:96`.
- The engine trusts that transfer legs arrive in equal and opposite pairs; a single leg silently removes cash from the budget. Check the pairing in the engine or guarantee it in the API with a test. `src/Engine/BudgetMaths/EntryEffects.cs:72`. An engine test now pins today's behaviour (`A_cash_to_card_transfer_arriving_as_the_cash_leg_alone...`); the fix rewrites it.
- **owner** A later month "has data" even if its only entries have no budget effect (loan interest), which can change an earlier month's Unallocated after the fact. Follows the spec wording. `src/Engine/BudgetMaths/BudgetCalculator.cs:59`.
- **owner** One card spending while another refunds in the same category can show the first card's payment category higher than the cash set aside for it; totals still conserve. `docs/SPEC.md` 2.4 step 4.
- A sign-in settings save can still commit between the single-sign-on callback's read of the settings version and the callback's own save, so that one round trip completes under the old settings. The database check of `docs/SPEC.md` 4.1d only narrows the window; the deeper fix is to make the callback's own save conditional on the version row. `src/Api/Auth/OidcSetup.cs`.
- Two own-password changes made at once from two sessions of the same person sign both sessions out: each re-issues with its own stamp and the later stamp wins. Fail-safe (the person signs in again), but surprising. `src/Api/Auth/AuthEndpoints.cs`.
- A password sign-in whose stored hash needs a re-hash also writes `PasswordHash`, so if an admin resets that password between the sign-in's read and its save, the old password's re-hash overwrites the reset (the session itself still dies on the stamp). Predates the sign-in hardening. Write the re-hash only if the hash read is still the stored one. `src/Api/Auth/AuthEndpoints.cs`.
- Shared API helpers (`ApiProblem`, `ApiErrorFilter`, `PatchBody`, `CentsText`) live in `src/Api/Accounts`; move them to `src/Api/Infrastructure`.
- Payment category groups are found by name; renaming "Credit card payments" makes the next card create a duplicate group. Mark them with a system kind. `src/Api/Categories/CategoryRules.cs:72`.
- Fund underfunded checks only the viewed month and today's month, so funding a past month can still push a month strictly between them below zero (`BudgetService.FundUnderfundedInTransactionAsync`).
- No test races two fund underfunded runs against each other; it is now the only money rule that rests on the serialisable transaction (a Postgres test).
- The import writes allocations in its own transaction at default isolation, so it is the one allocation writer that can race fund underfunded.
- On a loan closed here that was imported before plain loan rows stopped needing a category, each old Uncleared-and-waiting row is listed as "skipped: the account is closed here" on every import re-run until it is ticked (`ImportPlanner.LandPlain`). True, nothing is written, but it repeats.
- No endpoint deletes a category group. `src/Api/Categories`.
- The rule "a plain row outside the budget takes no category" is written in six places: `TransactionRules.TakesNoCategory`, `TransactionShape.Check`, `TransactionWriter.CanClearAsync`, the SQL narrowing in `AccountAttention.Candidates`, `ImportPlanner.AddPlain`, and on the web `plainRowTakesNoCategory` and the fixtures. Give it one predicate the shape check, bulk clear and the planner all call (the SQL narrowing and the client can only mirror it). `src/Api/Transactions/TransactionRules.cs`.
- Balancing rows on card and loan accounts created before `IsBalancing` existed are not marked, and uncategorised cleared rows from before the category rule can still be reconciled. Backfill by memo and account kind. `src/Api/Accounts/Reconciler.cs`.
- A line item funds by its own priority; a parent category has none. Decide whether a parent should set a default for its items. **owner**
- A sign-in settings form left open while another admin saves will overwrite their change; only two saves at the same instant are refused. Return a version from `GET /auth/settings` and require it on save. `src/Api/Auth/SignInSettingsEndpoints.cs`, `src/web`.
- Existing loans get their repayment bill only when the loan is next saved (open the account, Save). Add a one-off backfill at start-up if anyone else has loans from before this change. `src/Api/Scheduled/LoanRepaymentBill.cs`.
- A loan deleted of its bill on purpose, with no other need, gets the bill back the next time the loan is saved. Decide whether "no need at all" should stick. **owner**
- Reopening a closed loan switches its repayment bill on even if the owner had switched it off before closing. `src/Api/Accounts/AccountService.cs`.
- The web fixtures do not create a loan's repayment bill, so `npm run dev:fixtures` differs from the server there. `src/web/src/api/fixtures/index.ts`.
- A loan's `nextDue` is stored once and also sent back by the account window on every save, so the server has to work out whether it was really changed. Send it only when the owner edits it, or keep it only on the bill. `src/Api/Accounts/AccountService.cs`, `src/web/src/shell/AccountDialog.tsx`.
- The need window's loan warning does not work out whether a different schedule's yearly total still covers the repayments; it asks for a check. `src/web/src/budget/logic.ts`.
- A loan's schedule is held twice (`LoanTerms.NextDue` and its repayment need). Let the need be the only holder. `src/Api/Scheduled`, `src/Api/Accounts/LoanTerms.cs`.
- The funding options' Trim and Take back targets are worked out on the client by subtraction from figures on screen. Send each option's target allocation from the server. `src/web/src/budget/logic.ts`, `src/Api/Budget/BudgetMonthShaper.cs`.
- Fund to Needed and Trim back to Needed act on the month's Needed even when the panel shows a Week, Fortnight or Plan figure. Word them for the month in those views. `src/web/src/pages/budget/FundingOptions.tsx`.
- A card's payment category shows "Spent last month" for what was paid to the card. Leave it out or reword it there. `src/Api/Budget/BudgetMonthShaper.cs`.
- The funding averages count months from the earliest transaction of any kind, so a tracking-account row older than the budget's own data adds empty months and lowers them. `src/Api/Budget/BudgetComputation.cs`.
- "Last signed in" is the start of a session that can last up to 90 days, so an active person can look long gone. A "last seen" was left out of the sign-in hardening (`docs/SPEC.md` 4.1d) because it writes on the read path; if wanted, write it at most once an hour. `src/Api/Auth`.
- An invite inserted in the instant its creator is being demoted is missed by the demotion's clean-up. Accepting refuses it while the creator is not an admin, but it works again if they are re-promoted within its 7 days. Record an invite epoch on `User` that a demotion bumps and the invite must match. `src/Api/Auth/InviteService.cs`, `src/Api/Auth/UserEndpoints.cs`.
- No test proves the icon upload's memory bound when the body has no length; the read loop does bound it. `tests/Api.Tests/Auth/SignInIconTests.cs`.
- The import answers any database failure during apply as 409 `try-again`, including ones a retry cannot fix (a value too long, say). Narrow it to clashes. `src/Api/Import/ImportFeature.cs`.
- A loan or card imported before payment categories could be chosen (or with none chosen) keeps its history in an ordinary category beside its empty payment category, and the importer cannot be asked again for an account already here. Moving the rows and allocations across is by hand. `src/Api/Import/ImportPlanner.cs`.
- A YNAB category id that transactions use but the export does not list ("Removed category 1") is not offered as a payment category. `src/Api/Import/ImportPlanner.cs`.
- The cause of the loan accounts whose transactions did not add up to YNAB's balance at the first real import (YNAB's loan balance holding interest its transaction list does not) is inferred from one owner's data, not confirmed against YNAB's documentation. Check it there; if it holds, the warning could say so for loan accounts. `src/Api/Import/ImportPlanner.cs` (`ListUnbalanced`), `docs/SPEC.md` 4.11.
- The import's apply still scans the tracked rows once per written row in a few places: `ImportWriter` (`CollectAsync`, the created row's `Local.Single`, and `Hash`, which looks for each row's split lines), `TransactionWriter` (`FindImportedAsync`, `Current()` behind `OtherLegAsync` and `SplitLinesOfAsync`), `PayeeDirectory.CreateNew` and `IngestService`'s other-leg lookup; a re-run's updates and removals still query per row for their legs and lines. With change detection manual these are cheap (measured on the invented household, first import, Debug, sqlite: 1.2 s for 2,000 source rows, 6.7 s for 9,000, a little worse than linear; fitted, about 20 s at 20,000 rows and 80 s at 50,000), but they are quadratic in principle. Index the tracked rows by import id, pair and split parent once if larger imports need it. `src/Api/Import/ImportWriter.cs`, `src/Api/Transactions/TransactionWriter.cs`.
- Which categories hold line items is read once per import apply, so a line item another request adds under a category during the rows phase is not seen and a row may land on that category. The race existed before (the check was per row, not locked); the window is now the whole rows phase. `src/Api/Transactions/ImportLookups.cs`.
- A held row the import leaves unchanged still rises one revision (it is written at the first save to check the hold; a changed row rises two). That can make an undo step for that row stale though its content did not change. Pre-existing. `src/Api/Import/ImportWriter.cs` (`LoadAndHoldAsync`).
- An import's Apply is tied to its request: it runs only while the request is open, and the person sees nothing (no progress, and no outcome if the answer is lost) until it answers. A separate later piece: progress and outcome, without changing what the apply writes. `src/Api/Import/ImportFeature.cs`, `src/web`.
- **owner** A tracking account whose transactions do not add up is listed on the run that creates it, though its balance here is YNAB's figure and nothing needs correcting. Drop it from the list if it is only noise. `src/Api/Import/ImportPlanner.cs` (`ListUnbalanced`).
- `useBudgetGone` keeps its own set of budgets already handled and clears an entry when `GET /budgets` lists it again; deriving "already handled" from the list's contents would leave one source of truth. `src/web/src/shell/useBudgetGone.ts`.
- **owner** Register column resizing: Payee can be narrowed to 80 px, below what "Transfer: Home loan" needs, and Out and In to 80 px, where a six-figure amount is cut short with an ellipsis (its whole figure is the cell's title). The state column (152 px with the running total hidden) and Note have no handle. Decide whether any floor should be higher.
- **owner** Register: above phone width the columns are fixed by the header (owner, 1 December 2026: edit mode never changes column widths). With the running total hidden, the running-total column keeps no width and the state column widens to 152 px in every state, idle included, so an edit row's buttons fit there; check the look. At phone width (up to 760 px) the table still lays out from its contents and scrolls sideways, so entering edit mode there still moves columns (Date about 64 to 138 px). `mockups/assets/dosh.css`.
- **owner** Register at phone width: the split lines' Category boxes are narrow and the row's buttons sit off to the right, as for any edit row; the whole register table (about 616 px at a 375 px screen) scrolls sideways, editing or not. A clean fix is a phone layout for the register (stacked rows, or editing in a sheet), which needs a design decision first. `mockups/register.html`.
- **owner** Register: the edit row cannot empty a stored loan or tracking transfer's Category box (it is required, as on every row), though `PATCH` with `categoryId: null` from either leg clears it while uncleared. Decide whether the web should offer that. Undo step words ("transfer to Home loan") still say transfer for a payment. `src/web/src/register/undo.ts`.
- **owner** Register: a new payee whose name starts "Payment:" or "Transfer:" cannot be made from the register (bank-style names such as "Payment: BPAY"); the row refuses it as a mistyped account. `src/web/src/register/entry.ts` (`looksLikeTransfer`).
- **owner** Register: a redraw reads "Transfer from {loan}" in the list but "Payment: {loan}" in the edit row's Payee box, and undo labels still say "transfer" for a payment. `src/web/src/pages/account/RegisterRows.tsx`, `src/web/src/register/undo.ts`.
- `approveIfReady`: the toast can say "approved" when another tab approved the row; `ShapeFacts.LoadAsync` runs twice on a flagged save. `src/Api/Transactions`, `src/web/src/pages/account/EntryRow.tsx`.
- The approve decision for a loan-side leg can rest on the other leg's category, which is not held against a concurrent edit (same as the tick). `src/Api/Transactions/TransactionWriter.cs`.
- **owner** Needs by a date, top up: a payment still outstanding when the next cycle begins leaves its money counted towards the new cycle, so that month asks too little (for a cycle longer than a month, the whole cycle asks nothing and shows covered) and the line goes short when both land; the forward figures do not show it. Cannot be fixed without tying payments to occurrences, which `docs/SPEC.md` 4.15 removed. Watch it in the parallel-run month.
- **owner** Covering money for a need by a date (funded ahead, Runway) excludes all spending on the line in the cycle, not only the payment, so a line that also pays for other things looks better covered ahead than its cash is. `docs/SPEC.md` 2.2.
- **owner** Today a hidden category that still holds money leaves the budget page (its row is dropped; Fund underfunded, the Underfunded headline, the Runway and the coming-up strip skip it) while its figures stay in its group's totals and in Unallocated. Payment categories are guarded (no hide while one holds money in any month from today's on); the general rule is the "Hidden categories" idea below. `src/web/src/budget/logic.ts` (`visibleGroups`).
- **owner** The upgrade migration `HidePaymentCategoriesOfClosedAccounts` hid every closed account's payment category without the money check (SQL cannot work out Available); one that held money is still in the totals and can be shown again in Budget settings. Decide whether to look for any such category after upgrading. `src/Api/Data/Migrations`.
- A hand hide of a payment category racing a reopen of its account can leave an open account's payment category hidden: `Category` has no concurrency token, so the hide's check (account closed) can be stale when it saves. `src/Api/Categories/CategoryService.cs`, `src/Api/Accounts/AccountService.cs`.
- Changing a closed account with no transactions into a card or loan (`ChangeGroupAsync`) creates its payment category shown, though the account is closed. `src/Api/Accounts/AccountService.cs`.
- After a payment category is hidden, an allocation, an undo, or an edit on its closed account can still put money into it, out of sight; the money check runs only at hide time. `src/Api/Budget/BudgetService.cs`, `src/Api/Undo`, `src/Api/Transactions`.
- **owner** Instead of guarding at hide time, the budget page could show any hidden category whose row in the viewed month is not zero. That would cover the item above, let the guard go, and remove the upgrade caveat. `src/web/src/budget/logic.ts` (`visibleGroups`).

- The register's unlock prompt never wraps: `.reg td:nth-child(2) { white-space: nowrap; }` (the Date column rule) also reaches the prompt's spanning cell, so at 1000 px its words and buttons run past the cell (measured 1087 px of content in 920). Before this change too. `mockups/assets/dosh.css`.
- **owner** Register: Split (row menu, 2 December 2026) has the letter S inside the menu only, not as a register key like E, A, C and D: the keys line at 1440 px has about 50 px to spare and "S split" needs about 63 px, so it would wrap. Decide whether S should be a register key (and what leaves the line for it). `src/web/src/pages/account/RegisterRows.tsx` (`KeysLegend`).
- Register: Split from the row menu, chosen before the categories query has answered, gives line 1 an empty Category (the row's category has no label yet); Save then refuses "Choose a category for line 1." rather than losing it silently. Wait for the categories, or fill line 1 when they arrive. `src/web/src/pages/account/EntryRow.tsx` (`startSplit`).
- Register: a split's lines in the edit row are 32 px, not 33 px (the one-line height rule leaves out `tr.editing.split`, as before this change); the row above and the idle rows are 33 px. `mockups/assets/dosh.css`.
- Register: the edit row's keys line still says "Enter on an amount saves"; in a split, Enter on an amount moves down the lines and saves only from the last line once they add up (`docs/SPEC.md` 4.13). Reword if the line has room. `src/web/src/pages/account/RegisterRows.tsx`.
- The register's "Last reconciled 30 Nov" in the account header is not a transaction's date and keeps its short form; say if it should carry the year too. `src/web/src/pages/account/AccountHeader.tsx`.

## Undo and redo (4.14), left after review
- A bulk delete of one row is labelled "deleted 1"; it could name the row.
- `IsUndone` cannot see an undo and a redo that both finish inside another undo of the same allocation step; Postgres's serialisable transaction catches that, sqlite cannot interleave it.
- Undo by hand not yet tried for a reconcile, or at phone width against the real server.

## Updating and versions (owner, 1 December 2026)
- Take a database snapshot automatically before a new version applies a migration, so a one-click update is safe without a manual backup first.
- Show the running version at the bottom of the side panel. The build already carries its version for the start-up log line.
- An in-app "update available" notice for admins. Build just before the image goes public: a private image cannot be checked without a stored token. No update button inside the app: replacing its own container would need Docker access.
- A bulk action still runs payee memory one row at a time; setting a category on thousands of rows is slow. `src/Api/Transactions/TransactionWriter.cs`.

## Register entry (owner, 1 December 2026), left after the build
- After the Delete question closes, focus lands on the current row's keyboard-only Edit control, so Space there opens the row for editing instead of ticking it.
- An empty Date box takes today on Enter while the calendar is open and is refused while it is closed; pick one.
- Ctrl+Z and Ctrl+Y still act while the Delete question is open (their own listener); harmless, the server refuses a delete of a row that is gone.
- Approve in the row menu is offered on any waiting row and the server says when one still needs a category; the mock-up greyed it out. Decide which.

## Ideas from the owner (1 December 2026)
- **Hidden categories, kept out of the way.** For something no longer needed (a cancelled subscription) that cannot be deleted because transactions use it. A category can already be hidden in Budget settings and keeps its transactions; what is wanted is a "Hidden" group that collects them and sits at the bottom of the budget page, collapsed by default, so they can be found and brought back. Decide what a hidden category with money still in it shows. The owner wants hiding offered as a button in the category's editing panel (1 December 2026): clicking a category's name opens a small panel with the name to edit and Hide, Delete, Cancel and OK; hidden categories then collect in the Hidden group at the bottom of the budget page. Dosh's own buttons and wording. Needs a mock-up.
- **Update Payee Settings.** (owner, 2 December 2026) Once payees have their own window, decide what goes in it beyond today's rename, merge and delete: a category choice for each payee (follow its history, always use the owner's choice, or never fill), and renaming rules that turn text from the bank into a saved payee. Renaming rules have nothing to act on until bank sync or a bank file import brings raw text in. Dosh's own wording and look. Needs a mock-up. **owner**
- A need due on the 1st of a month is asked for only in that same month (its cycle begins the month after the previous date), so the money has to be assigned on the first day. Decide whether a need due in the first days of a month should be asked for in the month before. **owner**

## Left after the split and move batch (2 December 2026)
- The move box re-derives Move or Cover each render, so a background change taking Available across zero while the box is open turns a typed "20 to Fuel" into "Cover: 20 from Fuel". Pin the direction when the box opens, or close on a sign change (`src/web/src/pages/budget/MoveBox.tsx`).

## Left after the fortnightly need (2 December 2026)
- `whyText` in `src/web/src/budget/text.ts` works the weekly and fortnightly month figures out in the client, a second copy of the server's rounding rule; the server could supply the sentence's figures.
- A need by a date's amount (`ScheduledItemService`) has no upper bound before it is saved, unlike a need's (`ImportPlanner.MaxCents`).
- A row stored with an undefined kind or mode before enums had to be words (a `Needs` row whose `Kind` is not `Weekly`, `Fortnightly` or `Monthly`, or whose `Mode` is not `TopUp` or `SetAside`) still breaks every budget read of its budget (`BudgetSnapshot.BuildNeeds` throws). Find one with `SELECT "Id", "BudgetId", "Kind", "Mode" FROM "Needs" WHERE "Kind" NOT IN ('Weekly','Fortnightly','Monthly') OR "Mode" NOT IN ('TopUp','SetAside')`; the same holds for a scheduled item's `Mode` and `Pattern`, which the engine also reads.
- A person cannot change only the letter case of a twin category's name while the other twin exists (it is refused as a clash); rename the other first. Decide if that matters. **owner**

## Left after the one-name rule (2 December 2026)
- A card or loan may be named like an ordinary category, which makes its payment category a twin (the one-name rule never checks an account's name). Decide whether an account name is refused when a category has it. **owner**
- A moved category keeps its `sortOrder` number, so it may not land where expected in its new place; the tree breaks ties by name. Put it last in its new place.
- Name what is there (built 3 December 2026, SPEC 4.9) is not an undo step, like every category change; it is put back by hand (SPEC 4.9 says how). The ask's words say "transactions, allocations or a need" rather than the proposed "transactions", because a need alone also triggers it: confirm the words. A hidden category with history is refused rather than asked about. **owner**
- Bulk `clear` decides with `CanClearAsync` (`TransactionRules.StoredRowHasCategory`), not `TransactionShape.Check`, unlike bulk `setCategory` since 2 December 2026; it skips rather than refuses. Bring it under the one shape function, or record why it stays apart.

## Left after the budget windows (2 December 2026)
- The web fixtures do not have the mock-up's hidden Gym category (`mockups/assets/common.js`), so the "It is hidden." refusal shows in fixtures mode only after hiding a category first.
- A payee rename the server refused is sent again when the name box is left (the mock-up does the same); a refused category rename in the window does too. Harmless, but a second identical request.
- `src/web/src/ui/ContextMenu.tsx` imports `useCloseOnScroll` from `pages/account/floating.ts`; the floating helpers could move to `ui/`.
- A category moved with Move to lands last in its new place in the web fixtures, but the server keeps its `sortOrder` (ties broken by name); the two differ until the server puts a moved category last.

## Left after All accounts (server side)

- **A transfer found through its open leg counts with that leg's sign.** When a transfer's cash account is closed, a category filter finds it by its other leg, and the totals add that leg's own amount: a $300 loan repayment under its category then reads as $300 in, not out. One rule for which leg stands for a transfer and what signed amount its effect adds would fix both; at least say so in `docs/SPEC.md` 4.4 and pin it with a totals assertion.
- **One uncategorised cash-to-loan transfer counts as two to categorise**, because both legs are rows, though one choice clears both. **Owner**: count it once?
- **`RegisterRows.LoadAsync` tracks every category** on the non-search path (it lost `AsNoTracking`). Select id and name only.
- **`FullCategoryName` throws if called on rows loaded without `forSearch`.** Not reachable today; make it impossible by type, not by a flag.
## Left after fund a period (2 December 2026)
- Fund to Plan leaves a weekly need a cent short every third month (108.33 x 3 = 324.99 against 325.00), which shows as 0.01 overspent, and 8.34 short in a five-Friday month after only one four-Friday month (December 2027). Rounding the Plan month figure up for funding (108.34) would end the year 0.08 over instead. Decide. **owner**
- **`PeriodFunding.Run` rebuilds the history for the Plan path**, which no longer reads it for weekly, fortnightly and monthly needs. Wasted work only.

## Left after the monthly buffer (server side)

- **"Takes no funding" lives in two places**: the sign guard in `PeriodFunding.Run` and `BufferNeed.Underfunded`. One predicate on `Need` that both read would be the deeper form.
- **No database backstop for one buffer per budget.** The serialisable transaction and the rule's `several` answer cover it; a partial unique index would make it unreachable.
- **The buffer nomination race test** (Postgres-only) passes in CI but has not been proven by removing the guard once there.

## Left after All accounts (screen side)

- **The budget page has the same read-before-write join the registers had.** Allocate in month M, switch to M+1 while the write is in flight: the M+1 read began before the commit, invalidation joins it, and it lands as fresh. `refreshAfterWrite` cannot simply cancel budget keys, because `useAllocate` and `useMove` write the answer into the cache with `setQueryData` before refreshing and a reverting cancel would wipe it. Cancel before the `setQueryData`, or do not revert there.
- **Bulk recategorise skips transfers**, so a ticked loan repayment is not changed from the bar (the mock-up drew that it would). The bulk bar offers no Unallocated.
- **The side-panel dot on All accounts has no number**, because the client adds up no counts; the server could send one.

## Left after the budget table became month only (owner, 3 December 2026)

- **The Week, Fortnight and Year views of the budget table are removed from the screen.** Three definitions of the Week column in three days showed the table should not re-derive monthly figures per period. The server still reads those scales and `POST /budget/{month}/fund-period` still takes week and fortnight; nothing on screen uses them. Remove them from the API, or revive them for the idea below.
- **Fund by pay period** (idea, owner): someone paid weekly or fortnightly wants "how much do I put in from this pay". Not a table view and not a separate cadence setting: tie one funding button to the pays already set up in Income ("Fund until next pay"), which have real dates, so "which fortnight" is known. A 4-weekly cadence would need an anchor date of its own. Not built.

## Left after select everything matching (3 December 2026)

- **The count is the filter form's only fingerprint of the list shown**: a row leaving and another joining between the read on screen and the press keeps the count and passes. A hash of the matched ids and revisions, sent back with the request, would be stronger. `src/Api/Transactions/TransactionWriter.cs`, `src/web`.
- **The confirm does not say how many matched rows are reconciled**: the page knows that only for the rows loaded, and the client counts nothing. The server could send it with the list.

## Left after the need aggregate (server side)

- **The need write carries no revision.** An unedited Save from a window opened before another tab changed the schedule is safe (`keep`), but an edited one writes over the other tab's change. `scheduledItemId` only catches a replaced item. A stamp of the stored schedule echoed by the write would close it (no ids in the hash).
- **"Does not repeat"** (a one-off need by a date) is not built: its saving period is undefined in the engine (with today's rules it asks nothing until the due month, then everything). Its own engine package, with worked examples through `Scenario.Run`; then the window's Repeats gains the choice.
- **A deliberate `none` on a loan's payment category is undone by the next account save that sends `loan`.** Documented; check the web client does not send `loan` on a plain rename.
- **Rebuilding on `baseDue` when today is between the base date and the moved date** starts the schedule on a date already past, so the next date is next month's.

## Left after the need window (screen side)

- **The window composes what it says back from three sources** (the form, the read, the preview) and keeps them in step with keys. Deeper form: the preview answers with everything the sentence says for the body sent, so the client composes nothing.
- **The loan warning is confirmed by pressing Save again**, policed with `detail` and a timer. Deeper form: its own confirm state with its own control, so no press aimed at Save can land on the confirm. A quick deliberate second press within the double-click interval is ignored with no feedback.
- **A preview refusal about the amount can sit beside a corrected amount** for one round trip, because ready answers are matched without the amount. Key refused answers on the whole body.
- **The fixture answers `need_invalid` where the server gives the general bind refusal** for a malformed date or a non-integer months. The window cannot send these.

## Held for the month (review of 3 December 2026, advisories)

- **A need by a date asks for the whole shortfall in one month once its cycle was over-covered**, but spreads it over the months left otherwise. As briefed; a discontinuity the owner may notice.
- **`BillNeed.AllocationTarget` builds the cycle twice per call** (cost only).
- **The Plan box can show its tick with nothing ever allocated** (`FundingPair.tsx`, `met = adds <= 0`): a category holding more than the month figure plus Plan now has a Plan add of 0. The Now box already did this with a surplus. Against the rule that a tick is shown only when the figures prove the act happened; owner may notice.

## Payees: Delete unused (review of 3 December 2026, advisories)

- **The question's count is the list's, not what the server deletes**: a row deleted on another device meanwhile makes it delete one more. The toast says the true number. Deeper fix: send `expectedCount` and refuse on a difference, as the bulk filter does.
- **A payee set up with other names or a suggested category and no rows is swept too.** Owner's call whether the question should say so or leave those out.
- **The payee panel decides 'used' from `transactionCount > 0`**, which leaves split lines out and pre-empts the server; not reachable through the app (a line's payee always equals its parent's). Reading `unused` needs new words in three places.

## Bulk category change on past rows (owner, 3 December 2026: not critical)

- Moving past months' transactions to another category leaves their allocations behind, so the new category is overspent in each past month (taken from Unallocated) and the old one holds the money. An offer to move the allocations with them (per past month, the spending moved) would leave every month's Available and Unallocated as they were. Open: what counts as 'bulk' (any change to a row dated before this month would do it, one row included).

## Changes this month (review of 3 December 2026, advisories)

- **The 200-row cap gives a false opening line**: with more than 200 changes to one category in one month, the oldest shown row's before figure reads as 'before this list began'. Fix: read cap + 1 and, when the extra row exists, show no opening (or 'older changes not shown'); the fixture's `slice(0, 200)` mirrors it. No test covers the cap.
- **Order rests on the wall clock** (`AtTicks`): a clock stepped backwards between two writes shows false gap lines for a fully recorded history. Deeper fix: order by a database sequence.
- **The read's one snapshot is untested** (`RepeatableRead` in `AllocationMoves.ReadAsync`); sqlite cannot show it. A Postgres test that interleaves a write between the two reads would pin it.

## Fund it, below zero (review of 3 December 2026, advisories)

- **`belowZero` can write an allocation above `MaxMoveCents`**, which the PUT, the move and fund a period refuse. Not reachable with sane needs; use the fund-period refusal for consistency.
- **Focus drops to the body** after a press that funds everything (Fund it is unmounted at 0). **A double click on Fund it** opens the box and closes it again; ignore `detail > 1` in `press`, with a test.
- **`.fund-box .move-list li[role="option"] span:last-child`** matches every option's only span, so every option is weight 500; probably meant for a two-span row. Harmless.

## Fund it from a category (review of 3 December 2026, advisories)

- **Taking spare from a month can make the source underfunded in a later month** (**owner**): spare is judged against the viewed month's target only; the forward cap protects later Available, not later Underfunded. Worked case: 25.00 a week top up, November 700.00 allocated and unspent, December -600.00; view November, spare 100.00; take it and December reads Underfunded 100.00. Deeper fix: cap spare so no later data month's `Need.Underfunded` rises.
- **A top up need treats everything carried beyond the month figure as spare** (**owner**): a savings category set up as top up offers its whole built-up balance; set aside never does; a need by a date before its first cycle offers everything carried. Worth one line in the box or the need window.
- **A stale press can answer 'Nothing was underfunded.'** when the chosen source has itself become the only underfunded category since the read.
- **Cost with a far-future date**: the run now always reaches the last data month, so one transaction dated decades ahead makes every read walk those months for each need.
- **The fixtures' spare reads December's figures in every month** and only the buffer has later months, so no web test sees a forward cap on another category.

## Fixtures (review of 3 December 2026, round 1, advisories)

- **A fixture PATCH judges only the edited leg's state**; the server judges the stricter of the two legs (`TransactionShape.cs`). A cash leg uncleared with a cleared loan leg, PATCH `{ categoryId: null }`: the server refuses, the fixture accepts.
- **The fixture checks `approveIfReady` before `unlock`** and lacks the server's 'Send unlock on its own' refusal, so `{ unlock, approveIfReady, cleared }` answers different words.
- **Deleting a need by a date in the fixtures leaves its Needed** (`deleteScheduledItem` keeps `monthNeed`), so the leaf shows Needed above allocated while reading covered; the server reads 0.
- **The fixture's create skips the server's category checks** (income with a category, unknown category, a category with line items, a payment category on a card).
- **A test of Delete unused's names** catches the names not being loaded, not `RemoveRange` dropped: EF marks tracked rows on a cascade key Deleted as soon as the parent is removed, so the behaviour is the same either way. Its 'in its one save' is not checked as such.

## Web tests and fixture guard (review of 3 December 2026, round 1, advisories)

- **An Undo pressed straight after Fund it, before its refresh lands, can be followed by Fund it's 'Allocated…' toast**, because that toast comes after `await invalidate`. Cosmetic; the toast should not outlive an undo of its own write.
- **The fixture guard misses helper modules that import each other** and are reachable only from fixtures (the importer closure finds the least fixed point). A reachability check from the entries would close it; `MARKERS` is the backstop.
- **The need window's arming-timer test** leaves the toast and close after the confirming press to resolve after the test body; a `waitFor` on the window closing would avoid stray act warnings.
