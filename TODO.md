# Follow-ups

Open items found during the build that were not fixed in the slice that found them. One line each. Decisions that need the owner are marked **owner**.

## Open

- **Fewer password prompts (owner, 22 December 2026).** The owner thinks the app asks for a password too often. Review which actions take `FreshSignIn.RequireAsync` and how long a fresh sign-in lasts, and propose fewer asks without weakening the invariant that a stolen session cookie alone cannot become lasting access. **owner**
- **Track shares (owner, 25 December 2026: parked until someone wants it, the owner included).** An Investment tracking account lists what is owned, one line a purchase (code, date, units, price paid), and sales the same way; each share shows its units, average price, latest price, value and gain, with a chart of its price against the average paid, and the total is saved as the account's value each day, so net worth follows. ASX only, no dividends at first (the page says so), no tax reports, forecasts or advice. Prices must be free and automatic, never typed (owner). EODHD's free plan answered for an ASX fund on 23 December 2026: closing prices the same day; its pages say 20 calls a day (one call gives one share its whole history, so 20 shares, owned or watched) and one year of history. Each person brings their own key. To settle first: its terms are personal use only and bar showing its data to others, so ask whether a shared budget is allowed; whether dividends are on the free plan; `docs/PRIVACY.md` needs a sentence, as the price service sees which shares are held. A watchlist comes later, so prices are stored apart from what is owned.

## Settled (owner, 21 December 2026: agreed or accepted; listed only when the owner asks)

- The Windows app (tray app at sign-in; owner, 17 December 2026). Its bank feed set-up is done: `docs/PRIVACY.md` on GitHub is the one privacy notice, the server's `/privacy` page and operator fields are gone, and Settings shows the public key to paste into openfeed beside the key address (`docs/SPEC.md` 4.17). Connecting a bank from the Windows app works: openfeed accepts the `http://127.0.0.1:<port>` return address (owner, 19 December 2026, on 0.11.4-test.4).
- Install from the web page (one-click update), a known limit accepted (19 December 2026; loses no data): SPEC 4.35's "the tray never acts after the server has said no" rests on the 0.5 s between the tray's 1.5 s freshness and the server's 2 s wait, the floor of a file-plus-events exchange. Leave the timing as it is; replace the exchange with a duplex named pipe only if it ever matters, and do not add more steps.
- Install from the web page, cosmetic and accepted (review, 19 December 2026): a menu-started Restart to update opens no browser tab once a page's Install was answered taken during it, even if that page never got its 202 (its caller left, or the answer was lost on the way).
- Needs by a date, top up: the half-way date (owner, 21 December 2026; `docs/SPEC.md` 2.2 and 4.15 "The half-way date"). Accepted leftovers, pinned by `BillNeedHalfWayDateTests` (`A_payment_half_a_cycle_late_still_leaves_the_line_short`, `Spending_after_the_half_way_date_is_not_asked_for_again`, `A_date_paid_before_the_half_way_date_is_asked_for_again_never_short`) and `A_monthly_need_late_payment_leaves_the_line_short_once`: a payment half a cycle late or more (every late payment of a monthly need) still leaves the line short once; other spending from the line after the half-way date is not asked for again; a date paid half a cycle early or more is asked for again (never short). Watch them in the parallel-run month.
- UI text review (owner, 13 December 2026), **not applied:** R44 (the disabled Import button stays for manual bank import), B21 (S14 used instead) and S60 (a second "Current password" box would clash on the change-password form).
- Loan simulator (4.27): Back and Forward (and Sign out) leave the simulator with changes not saved without asking: only a link in the app asks (`src/web/src/loanSimulator/LoanSimulatorPage.tsx` holds the router's push while there are changes). The app's `BrowserRouter` is not a data router, so React Router's `useBlocker` is not available; moving `src/web/src/main.tsx` to `createBrowserRouter` with `useBlocker` would cover Back and Forward too and replace the hold. Also: a move the app makes in code (a `navigate` push) while another of the page's questions is open, or a save is on its way, is dropped without a word (for example `AccountDialog.tsx` opening a new account's page after Add account); a blocker would hold it with the rest.
- Reports (4.28), **parked** (owner, 21 December 2026). An interest-only view of loans in Profit and loss and Spending, as a switch on the page (owner, 12 December 2026: maybe; whole repayment stays the rule). Tried and reverted the same day: a whole transfer with a loan would count nothing and the loan's own rows (interest, fees) would count under the loan, with conservation over Cash, Credit and Loan. Known costs: a transfer between a loan and a tracking account must still give a line or conservation breaks, and a repayment on both accounts as plain rows (all history a bank feed Link or Move brings in, which 4.24 never pairs) shows the whole repayment in its category and minus it under the loan, so a lump sum still swings the month.
- Same-date tracking valuations: of several on one date, the pick is the one with the greatest id (`AccountBalances.Latest`, `src/Api/Accounts/AccountBalances.cs`), and ids are random Guids, so a correction entered the same day may lose to the value it corrects. Not a regression: the side panel's old pick was as arbitrary. Since 13 December 2026 an add or an edit onto a date that already has a valuation is 409 `valuation_date_taken` (`docs/SPEC.md` 4.29), and an account's first valuation is its only one (by hand or by import), so twins come only from data stored before then.
- Every All accounts read loads and sorts every transaction in the budget (`TransactionQueries.MatchAsync`, `src/Api/Transactions/TransactionQueries.cs`), and each 100-row growth step repeats it (up to 50 times to reach 5,000 rows). By design: no SQL narrowing sits in front of the rules (AGENTS, All accounts), so it is fine at today's sizes and will first be felt at tens of thousands of rows. Cheap gain when it is: skip the banner counts and the sort when only `limit` grew, or cache the matched list per fingerprint.
- Stored amounts sent before amounts were bounded (12 December 2026) can still make `GET /accounts` fail: `AccountBalances.ForAccountsAsync` sums in SQL, and an overflow there is the provider's own error (sqlite's integer overflow, a Postgres numeric too large for a long), not mapped to words; so can a reconcile of such an account (`Reconciler` adds the settled rows with LINQ's checked `Sum`, a bare 500). Only rows someone sent through the API or ingest beyond 1,000,000,000,000 cents can cause either; the budget read and the reports answer 409 with words. If it is ever seen, remove the rows; map it only if it recurs.
- **Drag and drop to reorder** (owner, 14 December 2026: after 1.0.0; 17 December 2026: set aside; 21 December 2026: built in the Categories window only, `docs/SPEC.md` 4.32 "Drag to reorder": groups, categories and line items, same level only, a drop in its own list one order write with `from`, into another list the existing move, landing last; mouse and touch only, the keyboard keeps ↑, ↓ and Move to…). Left: the budget page (List and Runway) and the side panel's accounts (within their group, one `PUT /accounts/order`), each with a mock-up first; no layout change while dragging moves a figure.

## Owner decisions, 3 December 2026 (settled, nothing to build)

- **Merge a bank row with a row from the YNAB import (or HTTP ingest): parked permanently** (owner, 21 December 2026: expects it never to be a problem). Merge accepts only a row typed in Dosh, so days where an import and the bank feed overlap stay doubled; the proposal of 8 December 2026 (the bank row survives with the imported row's payee, category or split and memo, the imported row deleted with a tombstone, one undo step) is not built.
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










