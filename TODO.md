# Follow-ups

Open items found during the build that were not fixed in the slice that found them. One line each. Decisions that need the owner are marked **owner**.

- Shared API helpers (`ApiProblem`, `ApiErrorFilter`, `PatchBody`, `CentsText`) live in `src/Api/Accounts`; move them to `src/Api/Infrastructure`.
- No endpoint deletes a category group. `src/Api/Categories`.
- The rule "a plain row outside the budget takes no category" is written in six places: `TransactionRules.TakesNoCategory`, `TransactionShape.Check`, `TransactionWriter.CanClearAsync`, the SQL narrowing in `AccountAttention.Candidates`, `ImportPlanner.AddPlain`, and on the web `plainRowTakesNoCategory` and the fixtures. Give it one predicate the shape check, bulk clear and the planner all call (the SQL narrowing and the client can only mirror it). `src/Api/Transactions/TransactionRules.cs`.
- Balancing rows on card and loan accounts created before `IsBalancing` existed are not marked, and uncategorised cleared rows from before the category rule can still be reconciled. Backfill by memo and account kind. `src/Api/Accounts/Reconciler.cs`.
- A loan's `nextDue` is stored once and also sent back by the account window on every save, so the server has to work out whether it was really changed. Send it only when the owner edits it, or keep it only on the bill. `src/Api/Accounts/AccountService.cs`, `src/web/src/shell/AccountDialog.tsx`.
- A loan's schedule is held twice (`LoanTerms.NextDue` and its repayment need). Let the need be the only holder. `src/Api/Scheduled`, `src/Api/Accounts/LoanTerms.cs`.
- The funding options' Trim and Take back targets are worked out on the client by subtraction from figures on screen. Send each option's target allocation from the server. `src/web/src/budget/logic.ts`, `src/Api/Budget/BudgetMonthShaper.cs`.
- "Last signed in" is the start of a session that can last up to 90 days, so an active person can look long gone. A "last seen" was left out of the sign-in hardening (`docs/SPEC.md` 4.1d) because it writes on the read path; if wanted, write it at most once an hour. `src/Api/Auth`.
- A loan or card imported before payment categories could be chosen (or with none chosen) keeps its history in an ordinary category beside its empty payment category, and the importer cannot be asked again for an account already here. Moving the rows and allocations across is by hand. `src/Api/Import/ImportPlanner.cs`.
- The cause of the loan accounts whose transactions did not add up to YNAB's balance at the first real import (YNAB's loan balance holding interest its transaction list does not) is inferred from one owner's data, not confirmed against YNAB's documentation. Check it there; if it holds, the warning could say so for loan accounts. `src/Api/Import/ImportPlanner.cs` (`ListUnbalanced`), `docs/SPEC.md` 4.11.
- The import's apply still scans the tracked rows once per written row in a few places: `ImportWriter` (`CollectAsync`, the created row's `Local.Single`, and `Hash`, which looks for each row's split lines), `TransactionWriter` (`FindImportedAsync`, `Current()` behind `OtherLegAsync` and `SplitLinesOfAsync`), `PayeeDirectory.CreateNew` and `IngestService`'s other-leg lookup; a re-run's updates and removals still query per row for their legs and lines. With change detection manual these are cheap (measured on the invented household, first import, Debug, sqlite: 1.2 s for 2,000 source rows, 6.7 s for 9,000, a little worse than linear; fitted, about 20 s at 20,000 rows and 80 s at 50,000), but they are quadratic in principle. Index the tracked rows by import id, pair and split parent once if larger imports need it. `src/Api/Import/ImportWriter.cs`, `src/Api/Transactions/TransactionWriter.cs`.
- An import's Apply is tied to its request: it runs only while the request is open, and the person sees nothing (no progress, and no outcome if the answer is lost) until it answers. A separate later piece: progress and outcome, without changing what the apply writes. `src/Api/Import/ImportFeature.cs`, `src/web`.
- `useBudgetGone` keeps its own set of budgets already handled and clears an entry when `GET /budgets` lists it again; deriving "already handled" from the list's contents would leave one source of truth. `src/web/src/shell/useBudgetGone.ts`.
- **owner** Register at phone width: the split lines' Category boxes are narrow and the row's buttons sit off to the right, as for any edit row; the whole register table (about 616 px at a 375 px screen) scrolls sideways, editing or not. A clean fix is a phone layout for the register (stacked rows, or editing in a sheet), which needs a design decision first. `mockups/register.html`.
- **owner** Needs by a date, top up: a payment still outstanding when the next cycle begins leaves its money counted towards the new cycle, so that month asks too little (for a cycle longer than a month, the whole cycle asks nothing and shows covered) and the line goes short when both land; the forward figures do not show it. Cannot be fixed without tying payments to occurrences, which `docs/SPEC.md` 4.15 removed. Watch it in the parallel-run month.

## Undo and redo (4.14), left after review
- Undo by hand not yet tried for a reconcile, or at phone width against the real server.

## Updating and versions (owner, 1 December 2026)
- Take a database snapshot automatically before a new version applies a migration, so a one-click update is safe without a manual backup first.
- Show the running version at the bottom of the side panel. The build already carries its version for the start-up log line.
- An in-app "update available" notice for admins. Build just before the image goes public: a private image cannot be checked without a stored token. No update button inside the app: replacing its own container would need Docker access.
- A bulk action still runs payee memory one row at a time; setting a category on thousands of rows is slow. `src/Api/Transactions/TransactionWriter.cs`.

## Ideas from the owner (1 December 2026)
- **Hidden categories, kept out of the way.** For something no longer needed (a cancelled subscription) that cannot be deleted because transactions use it. A category can already be hidden in Budget settings and keeps its transactions; what is wanted is a "Hidden" group that collects them and sits at the bottom of the budget page, collapsed by default, so they can be found and brought back. Decide what a hidden category with money still in it shows. The owner wants hiding offered as a button in the category's editing panel (1 December 2026): clicking a category's name opens a small panel with the name to edit and Hide, Delete, Cancel and OK; hidden categories then collect in the Hidden group at the bottom of the budget page. Dosh's own buttons and wording. Needs a mock-up. Owner, 4 December 2026: build it straight after Return and hide.
- **Update Payee Settings.** (owner, 2 December 2026) Once payees have their own window, decide what goes in it beyond today's rename, merge and delete: a category choice for each payee (follow its history, always use the owner's choice, or never fill), and renaming rules that turn text from the bank into a saved payee. Renaming rules have nothing to act on until bank sync or a bank file import brings raw text in. Dosh's own wording and look. Needs a mock-up. Owner, 4 December 2026: build the category choice and renaming rules together with bank sync or a bank file import.

## Left after All accounts (server side)

- **`FullCategoryName` throws if called on rows loaded without `forSearch`.** Not reachable today; make it impossible by type, not by a flag.

## Left after the monthly buffer (server side)

- **"Takes no funding" lives in two places**: the sign guard in `PeriodFunding.Run` and `BufferNeed.Underfunded`. One predicate on `Need` that both read would be the deeper form.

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

- **"Does not repeat"** (a one-off need by a date) is not built: its saving period is undefined in the engine (with today's rules it asks nothing until the due month, then everything). Its own engine package, with worked examples through `Scenario.Run`; then the window's Repeats gains the choice.

## Left after the need window (screen side)

- **The window composes what it says back from three sources** (the form, the read, the preview) and keeps them in step with keys. Deeper form: the preview answers with everything the sentence says for the body sent, so the client composes nothing.
- **The loan warning is confirmed by pressing Save again**, policed with `detail` and a timer. Deeper form: its own confirm state with its own control, so no press aimed at Save can land on the confirm. A quick deliberate second press within the double-click interval is ignored with no feedback.

## Held for the month (review of 3 December 2026, advisories)

- **A need by a date asks for the whole shortfall in one month once its cycle was over-covered**, but spreads it over the months left otherwise. As briefed; a discontinuity the owner may notice.
- **`BillNeed.AllocationTarget` builds the cycle twice per call** (cost only).

## Bulk category change on past rows (owner, 3 December 2026: not critical)

- Moving past months' transactions to another category leaves their allocations behind, so the new category is overspent in each past month (taken from Unallocated) and the old one holds the money. An offer to move the allocations with them (per past month, the spending moved) would leave every month's Available and Unallocated as they were. Open: what counts as 'bulk' (any change to a row dated before this month would do it, one row included).

## Fund it from a category (review of 3 December 2026, advisories)

- **Cost with a far-future date**: the run now always reaches the last data month, so one transaction dated decades ahead makes every read walk those months for each need.
- **The fixtures' spare reads December's figures in every month** and only the buffer has later months, so no web test sees a forward cap on another category.

## Owner decisions, 3 December 2026 (being built)

- **Hiding a category that holds money asks to return its Available to Unallocated** (owner decision): built on branch `r4-hide-returns` (b6ae078, not merged) and backed out after its third blocked review, as agreed with the owner (two blocked reviews on the same package: stop patching). What it holds: a server `returnableCents` (the lowest Available from the month on, the buffer release's cap), a move refused with `return_changed` when that figure changed, the question and its words on the budget page and in the Categories window, the safety net showing hidden rows whose month is not zero, no funding on a hidden row's panel. The last review's blocker: a refusal's words live apart from the question's state, so a path that drops the question (Cover overspending, Show, another Hide) leaves them to appear under another category's box. Deeper fix before merging: keep the refusal inside the question's own state (`{ id, back, key, error }`). Its other notes: the window rechecks no other row's question after its re-read; Cancel leaves the words; window tests use fixed sleeps.

## Owner decisions, 3 December 2026 (settled, nothing to build)

- **An imported cash-loan transfer waiting for approval keeps two dots** (cash account to categorise, loan account to approve): each account shows what its own row waits for (owner, 4 December 2026).
- **The import keeps listing a tracking account whose transactions do not add up** (owner, 4 December 2026).
- **Covering money for a need by a date stays as it is** (owner, 4 December 2026).
- **No check for a payment category the old upgrade hid with money in it** (owner, 4 December 2026); show it again in Budget settings if noticed.
- **The register's state column at 152 px with the running total hidden is accepted** (owner, 4 December 2026).
- **A case-only rename beside a twin stays refused** until the other twin is renamed (owner, 4 December 2026).
- **Name what is there stays as built**: not undoable, its words name every trigger, a hidden category with history is refused (owner, 4 December 2026).

- **Card refunds across cards stay as they are**: one card spending while another refunds in the same category can show the first card's payment category above the cash set aside; totals conserve (owner).
- **A top up need's built-up balance counts as spare, by design**: a real savings category is set aside, never top up (owner).
- **A parent category sets no priority for its line items** (owner).
- **"Payment:" and "Transfer:" stay refused as new payee names in the register**; name such a payee "BPAY Payment" (owner).
- **Split stays in the row menu only**, not on the keys line (owner).
- **Register column floors stay at 80 px** (owner). Widths are remembered per budget in the browser on that device.
- **Hide in the Categories window judges this month** (owner).

- **A need due on the 1st stays asked for in its own month.** Asking in the month before would make a need due on the 14th appear on the 14th; topping up on the 3rd or 4th covers the next 1st (owner).
- **No database backstop for one buffer per budget.** It would need two saves; the serialisable rule is enough (owner).
- **A need rebuilt from its base date while today sits between the base date and the moved date starts on the date already past**, so its next date is next month's; kept as is (owner, 4 December 2026).
- **A loan's repayment need deleted before the start-up backfill existed comes back once** at the first start-up of this version, since nothing marked it deleted then; accepted (owner, 4 December 2026).

## Server leftovers (review of 3 December 2026, advisories)

- **Fixture differences from the server**: the scheduled-item amount bound and the item-9 differences (a move to the place already held; `sortOrder` with a move) are not mirrored.

## Web leftovers (review of 3 December 2026, advisories)

- **Save-on-blur boxes are hand-rolled in each window** (`saving`, queue, refused name, closing, mounted flag). The Categories window drops a leave that arrives while its rename request is still in flight (Payees queues it). Deeper fix: one shared hook both windows use, whose replay asks the box open now what to send. Its review found: a queued save must not run after unmount, nor be dropped when another row's save succeeds.

## Money rules (reviews of 3 December 2026, advisories)

- **A lone transfer leg is not flagged in the register** (owner, 3 December 2026: a flag was built and backed out after two blocked reviews, because it offered a category the server refused). Its money shows in Uncategorised. For the refactor night: one rule for "lone" shared by the engine (which pairs by date, accounts and amount, `TransferPairing`) and the server (`TransferPairId`), for example `TransferPairId` on `LedgerEntry`, and a category written on a lone leg turning it into a plain row. Two card-leg gaps remain (a lone card leg to cash or to another card is still payment activity).
- **Spare's search scans every month to a far-future data month per step** (`Spare.LargestTakeLeavingLaterMonths`): one allocation dated decades ahead makes every budget read slow. Cap or memoise.
- **`planFundCents` is described as "the month figure Fund to Plan funds to"**, which is untrue for a need by a date (its Fund to Plan is Fund to Needed); the box is drawn only for weekly and fortnightly needs, so nothing on screen is wrong.

## Server closing package (review of 4 December 2026, advisories)

- **No test approves the loan leg end to end** after a category is picked on it (`approveIfReady` or the tick), through the API or the fixtures.
- **Each budget read classifies every entry twice** (`DataMonths` and `Calculate`) and builds `ToEngineInputs()` twice; correct, slower on large budgets.
- **`FortnightlyNeedTests`' fund-period loop accepts 200 or 400**, failing only on a 500.

## Owner decisions, 4 December 2026 (to build)

- **Return and hide, next session**: finish branch `r4-hide-returns` with the deeper fix (the refusal kept inside the question's own state), review, merge. Then the Hidden categories group.
- **The Now box reads "Covered"** when nothing is left to add and nothing is allocated this month, as the Plan box does; the tick only when an allocation did it.
- **The register's edit row may empty a stored transfer's Category box** between cash and a loan or tracking account while the row is uncleared, as the server allows (`PATCH categoryId: null` from either leg).
