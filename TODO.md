# Follow-ups

Open items found during the build that were not fixed in the slice that found them. One line each. Decisions that need the owner are marked **owner**.

- The Windows app (tray app at sign-in; owner, 17 December 2026). Its bank feed set-up is done: `docs/PRIVACY.md` on GitHub is the one privacy notice, the server's `/privacy` page and operator fields are gone, and Settings shows the public key to paste into openfeed beside the key address (`docs/SPEC.md` 4.17). Connecting a bank from the Windows app works: openfeed accepts the `http://127.0.0.1:<port>` return address (owner, 19 December 2026, on 0.11.4-test.4).
- The tray's own behaviour (server state, Quit and Restart to update, a chosen folder's copy, update checks) lives in `src/Tray`, which has no tests: its rules are covered only by moving pieces into `Tray.Rules` or by source guards (third review of the menu change, 18 December 2026). Moving that state machine into `Tray.Rules` behind interfaces would let behaviour tests replace the guards. **owner**: worth doing before 1.0.0? Also: a backup folder chosen and then quit before its copy runs gets its first copy only under the 24-hour rule (`copyAsked` is in memory); storing the folder the last copy went to beside `LastBackupAt` would fix that.

- Install from the web page (one-click update), left after its fourth review (19 December 2026; none loses data): SPEC 4.35's "the tray never acts after the server has said no" holds only inside the 0.5 s between the tray's 1.5 s freshness and the server's 2 s wait, the floor of a file-plus-events exchange (replace with a duplex named pipe if it ever matters; do not add more steps); an aborted request at `UpdateAskGate.WaitAsync` may log a 500, and a mid-wait cancel holds the gate the full 2 s; `A_request_cancelled_while_waiting…` cancels before the ask; `Two_installs_at_once…` reaches its 1 s bound on every pass; stale comments (`UpdateInstall.cs` 202 body, `UpdateState.WriteTaken`); a page Install answered `taken` during a menu-started restart also opens a tab.
- Focus after a gone opener (`shell/focusHome.ts`, 19 December 2026): first match wins even if it cannot take focus (All accounts' `h1` has no `tabIndex`, so the chain never reaches `.budgetname` there); the Getting started card's re-home keeps a ref after a blur to nothing and does not skip while a window is open; the `.mpick`/`.budgetname` branches are untested, and `mockups/assets/windows.js` still falls back to the menu button.
- An import's Apply is tied to its request: it runs only while the request is open, and the person sees nothing (no progress, and no outcome if the answer is lost) until it answers. A separate later piece: progress and outcome, without changing what the apply writes. `src/Api/Import/ImportFeature.cs`, `src/web`.
- Needs by a date, top up: a payment still outstanding when the next cycle begins leaves its money counted towards the new cycle, so that month asks too little (for a cycle longer than a month, the whole cycle asks nothing and shows covered) and the line goes short when both land; the forward figures do not show it. Cannot be fixed without tying payments to occurrences, which `docs/SPEC.md` 4.15 removed. Watch it in the parallel-run month. (owner, 5 December 2026: keep watching.)


- Merge a bank row with a row from the YNAB import (or HTTP ingest): today Merge accepts only a row typed in Dosh, so the days where the import and the bank feed overlap stay doubled. Proposed (8 December 2026): the bank row survives and takes the imported row's payee, category or split and memo; the imported row is deleted with a tombstone so a re-run never brings it back; one undo step, no Unmatch. Owner, 8 December 2026: an edge case, leave for now.

## UI text review (owner, 13 December 2026), left for later
- **Months apart in the need window.** The pay form now says "Months apart" and "Weeks apart" (review row B41), but the need window's custom repeat and its server refusal still say "Every how many months" (`mockups/need-window.html`, `CategoryNeedService.cs`). Make the two forms match, with the refusal's fixture and pinned tests.
- **Not applied:** R44 (the disabled Import button stays for manual bank import), B21 (S14 used instead) and S60 (a second "Current password" box would clash on the change-password form).
- **Categories window buttons.** Each row carries up to eight buttons; moving the rarer ones into a menu would save more room than any wording change. Needs a mock-up first.

## Loan simulator (4.27), left after review
- The balance chart's tip after your strategy has ended shows its last offset and interest-so-far under the minimum line's later date; the balance (0) is right, those two rows are loose.
- After a delete whose follow-on open fails, the picker opens but the focus is not put on it.
- Leaving the page in the app (a link) with changes not saved does not ask; only closing or reloading the tab does (the browser's own question).

## Reports (4.28), ideas
- An interest-only view of loans in Profit and loss and Spending, as a switch on the page (owner, 12 December 2026: maybe; whole repayment stays the rule). Tried and reverted the same day: a whole transfer with a loan would count nothing and the loan's own rows (interest, fees) would count under the loan, with conservation over Cash, Credit and Loan. Known costs: a transfer between a loan and a tracking account must still give a line or conservation breaks, and a repayment on both accounts as plain rows (all history a bank feed Link or Move brings in, which 4.24 never pairs) shows the whole repayment in its category and minus it under the loan, so a lump sum still swings the month.

## 0.9.0 review, left for later
- Same-date tracking valuations: of several on one date, the pick is the one with the greatest id (`AccountBalances.Latest`, `src/Api/Accounts/AccountBalances.cs`), and ids are random Guids, so a correction entered the same day may lose to the value it corrects. Not a regression: the side panel's old pick was as arbitrary. Since 13 December 2026 an add or an edit onto a date that already has a valuation is 409 `valuation_date_taken` (`docs/SPEC.md` 4.29), and an account's first valuation is its only one (by hand or by import), so twins come only from data stored before then.
- The loan simulator's loan picker shows Owing from the side panel's balance (every row, future-dated included; `src/web/src/loanSimulator/LoanSimulatorPage.tsx`), while Start from this loan fills in the balance from rows dated today or earlier (`src/Api/LoanSimulator/LoanSimulatorStart.cs`), so a future-dated repayment makes the two figures differ. Pick one rule for both (probably the start's, with the picker saying "as at today").
- Every All accounts read loads and sorts every transaction in the budget (`TransactionQueries.MatchAsync`, `src/Api/Transactions/TransactionQueries.cs`), and each 100-row growth step repeats it (up to 50 times to reach 5,000 rows). By design: no SQL narrowing sits in front of the rules (AGENTS, All accounts), so it is fine at today's sizes and will first be felt at tens of thousands of rows. Cheap gain when it is: skip the banner counts and the sort when only `limit` grew, or cache the matched list per fingerprint.
- Spare money of a need by a date is judged month by month up to the last data month (`Spare.LargestTakeLeavingLaterMonths`, `src/Engine/Needs/Spare.cs`): its cycle, and with weekly dates or a weekend rule its number of dates, can differ in every month of a stretch with no data, so each month is looked up (about 1 KB a month). Only a need by a date that is a source of spare money, in a budget with a far-dated row, feels it: one row in 2206 costs about 2.4 MB more per read. Weekly, fortnightly and monthly needs judge a stretch at one month. A cheaper exact rule would judge each cycle once and need the largest number of dates in a month over the stretch.
- A kind change away from Tracking leaves the account's `Valuation` rows stored (`ChangeGroupAsync` in `src/Api/Accounts/AccountService.cs` removes loan terms and rates, not valuations). Nothing reads them on a cash, card or loan account, but they come back as the account's value if it is changed back to Tracking. Fix later by removing them with the kind change (or refusing the change while any exist).
- Stored amounts sent before amounts were bounded (12 December 2026) can still make `GET /accounts` fail: `AccountBalances.ForAccountsAsync` sums in SQL, and an overflow there is the provider's own error (sqlite's integer overflow, a Postgres numeric too large for a long), not mapped to words; so can a reconcile of such an account (`Reconciler` adds the settled rows with LINQ's checked `Sum`, a bare 500). Only rows someone sent through the API or ingest beyond 1,000,000,000,000 cents can cause either; the budget read and the reports answer 409 with words. If it is ever seen, remove the rows; map it only if it recurs.

## Undo and redo (4.14), left after review
- Undo by hand not yet tried for a reconcile against the real server (desktop).

## Updating and versions (owner, 1 December 2026)

## Ideas from the owner (1 December 2026)
- **Plan on the Runway and the Board** (owner, 15 December 2026: after 1.0.0, a question). In Plan the Runway fills every week with the same averaged figure, which says nothing a date can, and the Board's tiles only change their line to 'Averages $X a month'. Decide whether Plan belongs to List alone (Now/Plan hidden or switched to Now on the other layouts), which would remove a feature, so not before 1.0.0.
- **Drag and drop to reorder** (owner, 14 December 2026: after 1.0.0; 17 December 2026: set aside, maybe never: nested categories make it harder than it is worth and an order is rarely changed. The one-write reorder and account order were built instead, `docs/SPEC.md` 4.32. If it comes back: a grip on hover, the List layout only, same level only). Today categories and groups move by the ↑ and ↓ buttons in the Categories window, and accounts by the ↑ and ↓ buttons in the Accounts window, each press one order write (`docs/SPEC.md` 4.32). Wanted: drag a category or line item within and between groups, and a group, on the budget page (List and Runway) and in the Categories window; drag an account within its group in the side panel. A drop would be one of the order writes 4.32 built (one serialisable save, the whole list), never several PATCHes, which a failure could leave half done (as the ↑/↓ buttons' PATCHes once could); a drop between groups is the existing move, with its rules (payment groups, line items, 'Name what is there'). The ↑/↓ buttons stay as the keyboard way; no layout change while dragging moves a figure. Needs a mock-up and a SPEC section first.
- **View only, per budget** (owner, 14 December 2026: after 1.0.0; for showing a financial planner). Not a third role beside Administrator and Member: a member's access to each budget becomes *can edit* or *view only*. The server refuses every write from a view-only member in one place (default deny: a budget route that writes is refused unless marked safe for a viewer), with a sweep test over every route as `IsolationSweepTests` does for budgets, so a new write endpoint is refused by default rather than remembered; the client hides the write controls but is never the guard. Open: whether undo, Download CSV, the loan simulator's saved scenarios and the bank feed's Sync now count as writes (a scenario save does; CSV does not). Needs a mock-up and a SPEC section first.
- **Start a new budget from this one** (owner, 14 December 2026: after 1.0.0). A copy, never a wipe in place: a new budget gets this one's category groups, categories and needs, payees and payee rules, and its open accounts, each with a starting balance of today's balance; closed accounts and all history stay behind in the old budget, which keeps its reports and is deleted later, if wanted, by the existing Delete in app Settings (admin, fresh sign-in, name typed, `docs/SPEC.md` 4.10). Rejected: clearing history in the budget itself, which would need exceptions to the reconciled lock, the import-id tombstones and budget deletion being the only remover of reconciled rows, and would lose the reports' history. Not 'Fresh Start' or 'Clean Start' (too close to another app's term). Open: the bank feed connection is one grant per budget, so moving a linked account's feed to the new budget needs its own step; pays, needs by a date and loan terms need a rule each (copy as set up, start dates from today). Needs a mock-up and a SPEC section first.
- **A standalone PC app** (owner, 12 December 2026: an idea for after 1.0.0, with its own version numbers at first). The server packaged as a Windows program on sqlite, which first needs real sqlite upgrades and a copy before each one (today sqlite builds its schema only when it makes the file). Bank feed by a full sync each time it is opened: each person registers their own openfeed app (openfeed has no public clients; one shared registration is against its terms and capped at 5 users unverified), pastes the public key at registration (no hosted address needed), and the app takes the consent return on a 127.0.0.1 address (openfeed's docs are silent; owner: try it, assume acceptable, keys and tokens on encrypted local storage). An unused refresh token's life is unstated, so an app opened rarely may need reconnecting more often.
- **Update Payee Settings.** (owner, 2 December 2026) Once payees have their own window, decide what goes in it beyond today's rename, merge and delete: a category choice for each payee (follow its history, always use the owner's choice, or never fill), and renaming rules that turn text from the bank into a saved payee. Renaming rules have nothing to act on until bank sync or a bank file import brings raw text in. Dosh's own wording and look. Needs a mock-up. Owner, 4 December 2026: build the category choice and renaming rules together with bank sync or a bank file import. Renaming rules built in v0.6.0 (SPEC 4.12 "Payee rules", 8 December 2026); the category choice (most used or last used, no stored category) built 8 December 2026 (SPEC 4.12 "The payee's category").







## Left after the budget table became month only (owner, 3 December 2026)




## Left after the need aggregate (server side)






## Bulk category change on past rows (owner, 3 December 2026: not critical)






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
- **A loan payment always uses the loan's payment category**, both directions, fixed in the register; stored rows keep theirs until a hand write, which never changes a reconciled cash leg or a closed loan's row; a tracking transfer keeps a chosen category; the edit row never empties a transfer's category (owner, 4 December 2026; built).
- **Every category change on a reconciled row asks first**, and the row stays reconciled (owner, 4 December 2026; built).
- **Hidden categories leave the budget table for the Hidden list; hiding clears a category out from the viewed month on (its Available and every later allocation back to Unallocated); the name panel on the selected row's name** (owner, 4 December 2026; built).
- **Groups: clicking a group's name opens a panel to rename it, hide the whole group, or delete it when empty; categories can be merged into another** (owner, 4 December 2026; built).
- **A closed loan's uncategorised payment may take its hidden payment category** ("Use {name} (hidden)"); the money shows in the Hidden list with its Available (owner, 4 December 2026).
- **A need by a date that was funded early and then had money taken out mid-cycle asks for the whole gap in that month**, not spread over the months left; accepted as built (owner, 5 December 2026).
- **No phone layout work in the web app**: a phone app will be built separately (owner, 5 December 2026).










