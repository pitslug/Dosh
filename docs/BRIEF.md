# Dosh: project brief

Status: planning complete, no code written. This brief hands the project from a planning conversation to Claude Code. It records what was decided and what is still open. Everything in section 3 has been confirmed by the owner.

Date: 29 November 2026

## 1. What Dosh is

A self-hosted, envelope-style budgeting app for one household per instance, running in Docker on a home server. Built first for one household, but written so anyone can self-host it. It follows the YNAB method (every dollar gets a job, credit card payment categories, reconciliation) and adds things YNAB and Actual Budget do not do well:

- Bills and pay as first-class scheduled items, each at its own cadence
- A budget you can view at any time scale (week, fortnight, month, year)
- Australian banking as the default case
- Later: net worth tracking (super, mortgage and home equity, shares)

It is a hobby build. There is no deadline. Quality of the engine and the UI matters more than speed. If nobody else ever uses it, that is fine; if it becomes a credible alternative to Actual over time, good.

## 2. Ground rules

1. **Written from scratch.** Not a fork of Actual Budget. Actual and YNAB may be read for ideas and behaviour. No code is copied from Actual. No screens, wording, terminology, palette or iconography are copied from YNAB.
2. **Own terminology.** Dosh names its own concepts. Do not reuse YNAB product terms in the UI.
3. **Mock-ups before engine work.** The UI is the differentiator. See section 9.
4. **Net worth features are schema hooks only in v1.** No screens for them until the budget has been used for a full month.
5. **Australian English** in UI text and docs. Currency is AUD only in v1.
6. **The name.** "Dosh" is fine for private use and a source repo. Two unrelated money apps already use the name (a US cashback app and a NZ payments wallet), so revisit before any app store listing. Keep the name out of code identifiers where a rename would be painful; one config value for the display name.

## 3. Architecture decisions

Confirmed by the owner:

| # | Decision |
|---|---|
| A1 | Server-authoritative. One database, a plain API, thin clients. No local-first or CRDT sync. |
| A2 | Offline support is entry-only: a client may queue new transactions and post them when back online. Not needed in v1 (web only), but the API must not preclude it. |
| A3 | A single ingest API from day one. Every import path (YNAB import, bank file import, later a feeder or script) posts transactions through the same endpoint with a de-duplication key. |
| A4 | Money is stored as integer cents. Transactions are the source of truth. Category balances and account balances are calculated, never stored as editable numbers. |
| A5 | v1 is web only. Native apps come later, Android first, then iPhone. |
| A6 | No live bank sync in v1. |
| A7 | Backend: ASP.NET Core API, Postgres, Docker Compose, deployable behind a reverse proxy (the owner uses Traefik). The owner has a C# background and will review the code. |
| A8 | Web client: React with TypeScript. Headless UI primitives plus Dosh's own design tokens, not a stock component library. |
| A9 | Sign-in: two options, both in v1. Built-in username and password, and generic OIDC. See 3.1. |
| A10 | The budget period is the calendar month. Pay-cycle awareness comes from the pay and scale features (sections 6 and 7), not from changing the period. Reason: two incomes on different cycles, so no single pay period fits, and calendar months keep the YNAB import clean. |
| A11 | Later mobile client in React Native (Expo), sharing types and API client with the web app. |
| A12 | YNAB import goes through the YNAB API first, with the export file as fallback. See 8.2. |

### 3.1 Sign-in

Dosh may be used by other people, so sign-in is not tied to one identity provider.

- **Username and password** works out of the box with no external dependency. Hash with a current password-hashing algorithm (Argon2id or equivalent). Never log or return credentials.
- **Generic OIDC** is configured through settings (issuer URL, client ID, client secret, scopes). Any standards-compliant provider must work. Nothing in the code may name or special-case a provider.
- The owner will sign in through OIDC using his own Pocket-ID instance. That is his deployment choice, not a product dependency.
- An instance can enable either method or both. An admin can disable password sign-in once OIDC is working.
- Users and OIDC are set up in the app's admin settings, not only in the container's environment (owner, 30 November 2026). A person is linked to single sign-on by signing in and connecting their own account; nothing matches on username or email.
- One instance serves one household: a small number of users. It can hold several budgets (owner, 30 November 2026): for example one imported from YNAB, one for testing and later a clean start. Each budget is completely separate. An admin sees every budget and chooses, on each person's row in People, which budgets that person can see; a budget someone cannot see behaves as if it did not exist. Only an admin creates, renames or deletes a budget, and deleting one needs its name typed and a fresh sign-in. The rules are in `docs/SPEC.md` 4.10.

**Settings page and invites (owner, 30 November 2026).** Settings is a page with three sections: Budget, People and Single sign-on. People is a table (name, role, password, single sign-on, last signed in, status); selecting a row opens that person in a side panel, and a member sees only their own account. A person is added by a one-time invite link that lasts seven days; they choose a username and sign in with single sign-on or set a password. Anyone can change their own display name, and their own password with their current one. Single sign-on is set up in four guided steps. The rules are in `docs/SPEC.md` 4.1b.

## 4. v1 scope

In:

1. Accounts, transactions, reconciliation
2. Budget page: category groups, categories, assign money, rollover
3. Credit cards, using the payment-category model
4. Loans in the budget (mortgage and personal loans)
5. Bills (scheduled expenses that drive targets)
6. Pay (scheduled income)
7. Targets, including weekly targets
8. Scale toggle with Plan and Now modes
9. Import: YNAB data, and bank export files (CSV and OFX)
10. Responsive layout, usable in a phone browser
11. Budgeting forward into future months, and the funded-ahead measure (5.4)
12. Nested categories (5.4)

Out of v1 (see section 11): native apps, offline entry queue, live bank feeds, cash-flow timeline, net worth screens, reports, rules, shares.

## 5. Core engine

### 5.1 Accounts

Every account has a **kind**, not just an on/off budget flag:

- `cash` (transaction accounts, savings, offset): feeds the budget
- `credit_card`: feeds the budget through a payment category
- `loan` (mortgage, personal loan): debt account with a payment category
- `property`, `super`, `investment`: tracking only, schema hooks for later

Decided with the owner, 30 November 2026, from the mock-up:

- **Side panel grouping.** Accounts are grouped as Cash, Credit cards, Loans, Tracking and Closed, each group with its total and collapsible. Property, super and investment accounts all sit under Tracking. Closed is collapsed by default.
- **Adding an account** asks for a name, a kind, and an opening figure with an "as at" date. For budget accounts the opening figure is saved as a starting transaction, so the no-stored-balance invariant holds. For tracking accounts it is the first entry in the valuation series (section 10).
- A credit card or loan creates its system-owned payment category when the account is added. A loan also captures rate, repayment amount, how often, next repayment date and an optional linked offset account. Changing the rate adds to the rate history from a given date; it never rewrites earlier repayments.
- **Editing.** The name can change, and a loan's terms in its own Loan details window (`docs/SPEC.md` 4.25). The kind cannot change once the account has transactions. The balance is not editable; the fix for a wrong balance is to reconcile.
- **Closing, not deleting.** An account with history is closed and hidden, never deleted (deleting its whole budget is the one exception, `docs/SPEC.md` 4.10). It can only be closed at a zero balance and can be reopened.

### 5.2 Transactions

- Date, amount in cents, payee, category, memo, cleared state
- Splits across categories
- Transfers between accounts as a linked pair
- States: uncleared, cleared, reconciled. Each has its own symbol in the register (owner, 29 November 2026; 11 December 2026): an empty grey circle for entered but not yet at the bank, an amber circle with a dot for waiting for approval, a green tick in a green circle outline for cleared, a green padlock in the same circle for reconciled. Dosh's own symbols, not YNAB's letter-in-a-circle. An uncleared transaction is never reconciled.
- An `import_id` used for de-duplication (section 8)
- **Register layout** (owner, 29 November 2026): the left-hand column is a selection box, so any number of transactions can be selected whatever their state and acted on together (approve, mark cleared or not cleared, change category, delete). The state symbol sits at the right-hand end of the row, after the running total. Bulk actions never change a reconciled transaction without an unlock, except changing its category, which changes no balance (owner, 2 December 2026; section 12).
- **Filter on the register** (owner, 30 November 2026), a floating window opened from a Filter button: date range presets (this month, last month, last 3 months, this year, last year, all dates) plus a custom from and to month; toggles to show or hide reconciled transactions, the running total and the notes column. Changes apply straight away, and the choice is remembered per account. The running total stays the true account balance whatever is filtered out.
- **Account page layout** (owner, 30 November 2026): the accounts side panel runs from the top of the page, with the account name beside it. Reconcile sits top right, above the figures, in dark blue. The figures read as a sum, cleared plus to approve (while anything waits) plus not cleared equals balance (owner, 11 December 2026). Below them, Add transaction, Undo and Redo on the left; Search, Filter and Import on the right (short labels with icons).
- **Undo and redo** (owner, 30 November 2026) on the account page, by button and Ctrl+Z / Ctrl+Y, covering every change to transactions including a reconcile; and on the budget page for allocations (owner, 1 December 2026). It is for reversing a recent mistake, so each page offers only the last 5 changes. Because the server is authoritative (A1), the server keeps a journal of each register change and undoes or redoes one step when the client asks (owner, 1 December 2026; `docs/SPEC.md` 4.14). Undo history is each person's own and lasts for the session. Imports, payee merges and changes made outside the register are not undoable.
- **Remembered payees** (owner, 30 November 2026): every payee used before is offered as the user types (typing "Woo" offers Woolworths), and choosing one fills in the category it last had. Payees are their own table, not free text on the transaction.
- **Default order** (owner, 29 November 2026): newest at the top. Uncleared transactions always sit above cleared and reconciled ones, whatever their date. The register holds only real transactions: needs by a date and pay never appear in it (owner, 1 December 2026, section 6). The running total follows the displayed order from the bottom up, so the top settled row shows the cleared balance and the top uncleared row shows the account balance.
- **Approving.** A transaction that arrives from the bank (import, and later the feeder) waits for approval. Approving it marks it cleared. There is no separate approve button: clicking the row's tick approves and clears in one action. Saving such a row from its edit row approves and clears it too, once it has a category (owner, 1 December 2026: "If I edit an import row then click save, it should clear"); without one it is saved and still waits. Choosing a category from the row's quick list or the bulk bar does not approve it. **Everything needs a category, whichever way it arrived** (owner, 30 November 2026): a transaction cannot be entered by hand or ticked without one; the same holds for bulk actions, which skip uncategorised rows and say so. A row on a loan that is not a transfer is the exception (owner, 1 December 2026): it never changes the budget, so it takes no category (an inheritance paid straight into the home loan, interest added), whether typed in, imported or ticked. A tracking account has no register and its rows are never flagged as needing one. A transfer between a cash account and a loan still needs one, since that is money leaving the budget; a credit card's rows need one like any other. The account page shows a banner counting transactions to approve and to categorise, with a filter to show only those. A transaction typed in by hand has nothing to approve and is cleared by hand. Confirmed by the owner. (Merging a hand-entered transaction with the same one arriving from the bank is a later feature, section 11.)
- The account register shows a **running total** column (owner, 29 November 2026): the account balance after each transaction, derived, never stored.

### 5.3 Reconciliation

Flow decided by the owner, 29 November 2026 (he likes how his current app does it; the behaviour is kept, the wording and look are Dosh's own):

1. Hit reconcile. Dosh shows the cleared balance and asks whether the bank shows the same.
2. Yes: every cleared transaction is locked as reconciled. Done in one click.
3. No: enter the bank's balance. Dosh shows the difference, and the user either goes looking (ticking and unticking transactions, with the difference updating live) or adds a balancing transaction for the difference.

Reconciling is something done to the **account**, not to transactions (owner, 29 November 2026). If the balance agrees, the account is reconciled and everything behind that balance is settled in one go; the user is never asked to lock transactions. As soon as the cleared balance equals the bank's figure, including part-way through going looking, the account is reconciled without a further confirmation. Transactions the bank has not shown yet (uncleared) are not part of the agreed balance and stay open. A reconciled transaction is marked with a small green padlock in the same style as the cleared tick.

Reconcile has no page of its own (owner, 29 November 2026). It runs as a panel on the account page, above the register, so "going looking" happens in the same list the user already works in.

Reconciled transactions need a deliberate action (an unlock) to edit, except to change their category: a category changes budget figures, never a balance, so it may change on a reconciled transaction without an unlock (owner, 2 December 2026; section 12).

### 5.4 Budget

- Category groups and categories
- Assign money per category per month
- Available = carried over + assigned + activity; rolls into the next month
- One prominent figure for money not yet assigned
- **Priority** (owner, 30 November 2026): every category with a need has one of three priorities. When money is short, the most critical are funded first: "if you run out, I want it to be Netflix, not the mortgage." Since 27 December 2026 a category may be savings instead: money put away each week, fortnight or month, always set aside and shown apart from spending. Since 1 January 2027 savings is critical (the amount must go in, funded straight after critical spending) or flexible (a goal, funded only by choice, with whatever is left).
- **Allocating beyond Unallocated is allowed** (owner, 1 December 2026, replacing the 30 November rule that refused it): a typed or quick-option allocation is never refused for want of money. Unallocated may go below zero, and the negative figure at the top of the budget page is the warning: "the big red -ve number at the top of the screen says enough." Allocating to a later month before that month's pay arrives comes off the current month. Only Fund underfunded stops at zero by default; since 3 December 2026 the person may choose to fund everything and take Unallocated below zero.
- **Fund underfunded** (owner, 30 November 2026): the Underfunded figure shows the total still needed this month; Fund it tops up every underfunded category, most critical first. When Unallocated covers it all it funds at once; otherwise it asks: from Unallocated as far as it goes, from a category's spare money (what it holds beyond its own need without leaving any later month below zero), or all of it, taking Unallocated below zero (owner, 3 December 2026). Below zero is never the default.
- **Fund until next pay** (owner, 6 December 2026): someone paid weekly or fortnightly wants to know what to put in from this pay. One headline button, tied to the pays set up in Income: from today through the day before the soonest pay after today, it funds every category's need as Fund this week would, through that date, most critical first, from the same choices as Fund it. Only in this month. `docs/SPEC.md` 2.3.
- **Funding options on each category** (owner, 30 November 2026). The category panel has **Fund to Needed** always in view; under it **Fund shortfall** (owner, 2 December 2026), shown when it would add something, which adds whichever is larger, what the need still asks this month or what the category is overspent by, so the need is met and Available is not below zero; and a collapsed **More funding options** menu with: Allocated last month, Spent last month, Average allocated, Average spent (averages over the three months before the one viewed, fewer if the budget is younger), then Trim back to Needed, Take back what is left, and Clear this month's allocation. Each shows its figure and sets the month's allocation in one click. They are ordinary allocations, so like a typed one they may take Unallocated below zero.
- **Type a sum into the allocated amount** (owner, 29 November 2026, "crucial"): click the allocated figure and type `+23.15` to add to what is there, `-10` to take away, or a plain amount to replace it. Parsed to integer cents, no floating point.
- **Move money from the Available figure** (owner, 2 December 2026: "When I click on a number I want a move box to show up. I also want to be able to move in prior months. I'm still cleaning up November, and I want to cover some overspends."). Clicking a category's Available figure opens a small box: Move (the whole Available, to Unallocated or another category) or, when it is overspent, Cover (the overspend, from Unallocated or another category). It works in any month on screen, past months included, and is one step to undo. A move is two ordinary allocation changes saved together, so like any allocation it is never refused for want of money.
- Overspending behaviour must be defined and tested explicitly (cash overspending versus credit overspending)

Added by the owner, 29 November 2026:

- **Budgeting forward.** Money can be assigned to future months. Required, not optional (see 6.4 for why the owner's pay needs it).
- **Funded-ahead measure.** A headline figure answering "with the cash I have, how many weeks forward from today am I covered?" It walks forward week by week through bills and targets until the money runs out. The owner regards this as an important measure, so it moves into v1 from the "days-of-buffer" idea in section 11. Exact definition to be settled when the engine is designed.
- **Nested categories.** A category can hold line items, for example a "Utilities" category under a "Bills" group containing electricity, gas and water. Shape confirmed by the owner from the mock-ups: three levels at most (group, category, line item); money is allocated and spent at the lowest level only; a parent shows the sum of its children and can be collapsed.

### 5.5 Credit cards

Keep the YNAB model, confirmed by the owner:

- Each card account has a system-owned payment category. It cannot be deleted while the card exists, but it may be hidden while the card is closed: closing the card hides it (unless it still holds money this month or a later one) and reopening shows it (owner, 1 December 2026; `docs/SPEC.md` 4.8)
- Spending on the card from a funded category moves that amount of available money into the card's payment category
- Paying the card is a transfer, funded from the payment category. The register calls it a payment ("Payment: Credit card" in Payee, "Payment to Credit card" in the list) and shows the card's payment category beside it, read-only, on both registers (owner, 1 December 2026)
- Refunds and returns reverse the movement
- Unfunded card spending becomes debt and does not move money

Build this into the core calculation from the start. It is painful to retrofit. Study the behaviour, write the test cases first, then the code.

### 5.6 Loans

Same shape as credit cards:

- Each loan is a debt account with its own payment category in the budget. As for a card, it may be hidden while the loan is closed: closing a paid-off loan hides it and reopening shows it (owner, 1 December 2026)
- The repayment is budgeted cash; the loan balance is not budget money
- The repayment shows as Needed without anything being set up (owner, 30 November 2026). Adding a loan creates its repayment as a need by a date on the loan's payment category, from the amount, how often and the next date, at Critical priority. A repayment (a transfer from a cash account to the loan, with the loan's category) is spending from that category like any other; it is not matched to the need (owner, 1 December 2026, section 6). The register calls it a payment ("Payment: Home loan"). A loan payment always uses the loan's payment category, in both directions, a payment into the loan and a redraw out of it alike: it is fixed, shown greyed and never chosen (owner, 4 December 2026; until then a redraw went to Unallocated). A stored loan payment keeps what it holds until a hand write, which may give it the payment category, never on a reconciled row or a closed loan. Its category shows on both registers.
- The owner can override both, after a warning: a lower amount, a different schedule, a plain weekly or monthly amount, nothing at all, or a lower priority ("it could be a loan to a parent or friend that's a bit more flexible"). Whatever the owner changed is left alone when the loan's terms are edited later; what they did not change follows the terms.
- Each payment splits into interest and principal using the loan's rate
- Loan terms are stored as data: rate history, repayment schedule, and (for a mortgage) a linked offset account

Storing the terms now is what makes payoff projections and LVR tracking cheap later.

## 6. Bills, pay and targets

This is the main departure from YNAB and the centre of the product.

**Decided by the owner, 1 December 2026: a need by a date is not a scheduled bill.** "On the budget view I set a 'need' by a 'date' - for example Netflix needs $28 by the 15th. That only impacts the budget/runway tabs. It should NOT automatically schedule a bill." Scheduled bills never land exactly on the day and then have to be merged with the real transaction from the bank sync; scheduling suits accounts without bank sync. So a need by a date, and pay, drive the budget and Runway pages by date and by what has been allocated, and are never matched to transactions. Scheduled transactions on an account, which do not affect the budget, and matching them with bank arrivals are later features (section 11). This replaces the expected transactions, matching and paid-through dates described before. Details: `docs/SPEC.md` 4.15.

### 6.1 Recurrence engine (shared)

Bills and pay both use one recurrence engine. A rule is a **base pattern plus a day offset**:

- Every N weeks from an anchor date (weekly, fortnightly)
- Monthly on day N
- Monthly on the nth or last given weekday
- Every N months, yearly
- Plus an offset in days applied to the result

The offset is a hard requirement. Standard calendar recurrence rules cannot express the owner's pay day on their own.

The engine should cover every common pay and bill pattern, not just the owner's (owner, 29 November 2026): weekly, fortnightly, every four weeks, same day every month, last day of the month, twice a month, and offset rules like the owner's.

Additions accepted by the owner, 30 November 2026:

- **Last day of the month** as its own pattern, and "monthly on day N" clamps to the last day in shorter months (the 31st becomes the 30th or 28th).
- **Weekend adjustment:** an optional rule per schedule to move a date that lands on a weekend to the previous or next weekday. Common for Australian salaries and direct debits. Public holidays are out of scope for v1.

Required test cases:

- **"The Wednesday after the last Friday of the month"** = last Friday of the month, plus 5 days. This sometimes lands in the following calendar month (last Friday 27 November 2026 gives Wednesday 2 December 2026). Gaps between pays are 4 or 5 weeks.
- **Fortnightly from an anchor date.** Some calendar months contain three pays.
- Monthly on the 14th (a subscription)
- Every 6 months (council rates)

### 6.2 Needs by a date (formerly bills)

A need by a date is: a name, an amount, a recurrence, a start date, a mode, on a category. The UI says "need" and "by a date", not "bill" (owner, 1 December 2026).

From it the app derives **the set-aside**: the amount still to allocate divided by the months left in its cycle, including this one, so a six-monthly need is fully funded on time. With **add every month** (set aside) it is judged by what has been **allocated** towards it in its cycle, never by what is left after spending (owner, 1 December 2026: "Shouldn't Dosh calculate this based on what I've assigned and what's available excluding any payments"), so paying early, late or on the day changes nothing. With **top up** (owner, 21 December 2026, replacing the 1 December rule for top up on a cycle of more than one month) it is judged by the money on its line, turning on the half-way date between the cycle's two dates: money that leaves the line before that date (normally the last date's payment made late, or other spending) is asked for again over the months left; money that leaves from it on (normally this date's payment, on time or early) is not asked for twice. What is still missing is spread again over the months left at each month's start, never mid-month, so if nothing was spent last time there is nothing to top up (Gas 300.00 every three months by the 28th, March's paid on 3 April, before the half-way date of 13 May: April asks nothing, May and June 150.00 each). A monthly need by a date, and one that happens once, are judged as before. A cycle runs from the month after the previous due date to the due month, and the start date only decides which due dates count, so a need added part-way through a cycle catches up: what is left is spread over the months remaining (council rates of 1,140.00 every six months added in December with the first date in February ask 380.00 in each of December, January and February); after that the set-aside is steady. Its next due date rolls forward by itself when the date passes. Nothing is ever overdue. It produces no expected transaction and is never matched to one (owner, 1 December 2026; the earlier "expected transaction, matched and flagged" is withdrawn).

Known edges, accepted (owner, 21 December 2026): a payment is never told from other spending, so with top up money that leaves the line on or after a cycle's half-way date is read as that cycle's own date paid early and never asked for again. A payment half a cycle late or more (every late payment of a monthly need), and other spending from the line after the half-way date, therefore still leave the line short once; a date paid half a cycle early or more is asked for again (never short, only early). Removing them would mean tying payments to occurrences.

Refinement accepted by the owner, 29 November 2026: "divided by months remaining" only works for bills on a cycle longer than a month. The rule for any month should be:

- Needs due this month (weekly, fortnightly, monthly): the need is the sum of the occurrences that fall in the month. A fortnightly need asks for two payments in most months and three in some.
- Needs on a longer cycle: (amount less what counts towards it) divided by the number of months left up to and including the due month. With add every month what counts is what has been allocated towards it this cycle (changed 1 December 2026: it used to be "less what is already available"); with top up, the money on the line, read by the half-way date above (21 December 2026).

Example the owner gave: a streaming subscription on the 14th of every month for a fixed amount, and council rates every six months for a larger amount, with the app working out the monthly set-aside so the money is there in time.

### 6.3 Pay

An income schedule mirrors a need by a date: source, amount, recurrence, next date. It is an estimate (owner, 1 December 2026: "you should make this much by this date (it might be more or less)"), used only to show whether the coming weeks are cash positive or negative and whether the month can be funded given when pay arrives and when needs fall due: Next pay, the coming-up strip, the Runway, and the later cash-flow timeline. It produces no expected transaction, is never matched to a deposit, and never changes Unallocated or any figure in the budget. A pay's date may end the period Fund until next pay funds (owner, 6 December 2026); it still changes no figure on its own.

Pay setup (owner, 29 November 2026): a household has any number of income streams, each with its own schedule. Setting one up asks who or what the source is, how much, and how often, using the patterns in 6.1. The owner's household has two: one fortnightly, one on the Wednesday after the last Friday of the month.

### 6.4 Targets

- Needs by a date are the main target mechanism
- A simple monthly target remains for categories that are not bills
- A weekly, fortnightly or monthly need is either **top up** (the default: money left over from last month counts towards it) or **set aside** (the full amount every time, building a balance). Owner, 30 November 2026. Since 1 December 2026 a need by a date has the same choice (top up is the default; the owner calls set aside "add every month").
- **Weekly targets:** a category can be set per week, and the app works out how many weeks the current period holds, so a five-week stretch needs more than a four-week one
- **An amount each fortnight** (owner, 2 December 2026): the same as a weekly need at half the amount, with no date or schedule. A month needs half the amount for each week it holds, counted below (400 a fortnight needs 800 in a four-week month and 1,000 in a five-week month). It is not a need by a date due every 14 days (6.2), which asks for the dates that fall in the month.

**Decided (owner, 29 November 2026): how to count weeks in a calendar month.**

- Weeks are always whole numbers (4 or 5), never a fraction. Days in month divided by 7 is rejected.
- The count is the number of occurrences of one nominated weekday in the calendar month.
- The weekday is a single budget-wide setting, not per category. A weekly target is not tied to a shopping day; it is an amount per week multiplied by the number of weeks in the period (400 per week needs 1,600 in a four-week month and 2,000 in a five-week month).
- The owner's setting is Friday. With his pay rule (6.1), the number of Fridays in a month equals the number of weeks between the pay that funds that month and the next pay. Example: pay on 2 December 2026, December has 4 Fridays, next pay 30 December (4 weeks). January 2027 has 5 Fridays, next pay 3 February (5 weeks).
- The owner regards this as an edge case specific to his pay rule. Other households just pick a weekday; the default should be sensible without configuration.

Consequence to design for: the owner's pay lands anywhere from the 27th to the 5th, so the pay that funds a month is often dated in the previous calendar month (30 December funds January). The budget must allow money to be assigned to a future month.

### 6.5 Why this exists

The owner's pay is the same each time but has to last four or five weeks; a second earner in the household is paid fortnightly. Weekly costs budgeted as a flat monthly figure are right in a four-week stretch and short in a five-week one, and a third fortnightly pay shows up as an unexplained surplus. Budgeting every dollar means short-stretch surpluses get reassigned and are not there when the long stretch arrives.

## 7. Scale toggle: Plan and Now

Every need and pay is stored at its own cadence. The budget page has a scale toggle: **week, fortnight, month, year**. Changing it recalculates every column. It is a display layer over the same data.

Changed by the owner on 3 December 2026: the budget table is the month only and the page has no scale toggle. Three definitions of a Week column in three days showed the table should not re-derive monthly figures per period (`AGENTS.md`, `docs/SPEC.md` 2.3). The Runway keeps its own weekly reading; a way to fund by pay period is an open idea (`TODO.md`).

Two modes, and every figure is labelled as one or the other:

- **Plan mode (averaged).** Annualise each item, then divide by 52, 26, 12 or 1. Answers "what does our life cost per week, and what is left over?" This is what the owner's old spreadsheet did.
- **Now mode (actual).** The real current period: what is due, what is available, and available divided by time left (for example, groceries per week until next pay). At the week and fortnight scales the figure is what is still to allocate this month, spread over the weeks left (owner, 1 December 2026: allocate Netflix's 28.00 in the first week and the later weeks show 0.00). (Replaced on 2 December 2026 by what funding the period would add, `docs/SPEC.md` 2.3, and no longer on screen since the table became month only.)

The two numbers must never be confused. An averaged weekly cost assumes 4.33 weeks in a month, which is exactly the error described in 6.5.

## 8. Import and the ingest API

### 8.1 Ingest API

One endpoint accepts batches of transactions for an account. It is idempotent: each transaction carries an `import_id`, and re-posting the same batch creates nothing new. The key should survive two identical transactions on the same day (include an occurrence index). All importers below call this endpoint.

### 8.2 YNAB import

The owner currently uses YNAB and wants to bring the budget across.

- Primary route (confirmed): YNAB's API with a personal access token. It should return accounts, category groups, targets, payees, splits and transfers as structured data with stable IDs, and can be re-run during a parallel-run month.
- Fallback: YNAB's export file. Expect it to lose targets and flatten splits and transfers.

**Unverified:** the current YNAB API fields for targets were not checked. Read the API documentation before relying on them.

**An account that does not add up is a warning, not a stop** (owner, 1 December 2026: "agreed, warn not stop"). The import used to stop when an account's transactions in YNAB did not add up to YNAB's balance for it. The owner's first real import was stopped three times on loan accounts (one open, one closed), each about a month's interest apart: YNAB's balance for a loan appears to include interest its transaction list does not (inferred from that data, not confirmed). The account now comes across as its transactions stand, with nothing invented to close the gap; the preview warns, with both figures, and the owner reconciles it afterwards. Closed accounts still come across and are closed only if their balance here is zero. An account with a balance and no transactions at all in the export still stops the import. `docs/SPEC.md` 4.11.

### 8.3 Bank file import

CSV and OFX. Test against real export files from the owner's banks. Ask the owner for sample files (with sensitive values altered) before writing parsers. Column mapping should be saved per account. Specified in `docs/SPEC.md` 4.31 (16 December 2026).

### 8.4 Later: feeder

The owner currently uses a paid feeder service to push Australian bank transactions into YNAB. A later adapter can post into the ingest API. Direct personal access to bank data in Australia needs CDR accreditation or a paid aggregator, so do not attempt a home-built feed.

## 9. UI direction

- **Slick and modern, closer to YNAB's polish than Actual's density, and not a copy of either.**
- The owner is open to layouts that differ from YNAB's.
- **Clickable mock-ups come first.** Before engine work, build clickable mock-ups with fake data of the three screens that carry the app: budget, account register, reconcile. Offer two or three genuinely different layout directions for the budget page and let the owner choose.
- The mock-ups must show the Dosh-specific features: bills and pay, the scale toggle, Plan and Now modes.

**Side panel from the top** (owner, 30 November 2026): on both the budget and account pages the accounts side panel starts directly under the navigation bar, and the page's headline figures and controls sit beside it, not above it. The accounts panel shows on all three budget layouts.

**Budget menu and two kinds of settings** (owner, 30 November 2026, after using several budgets): the budget's name sits at the top of the side panel, above Accounts, and opens a menu for that budget: Budget settings, Categories, Income, Payees, the other budgets to switch to, and for an admin New budget. Budget settings is a page for the current budget, in this order: its name, the week-count weekday, Categories, Income (each pay and when it arrives), Payees, and for an admin Import from YNAB, with the display settings in section 11 to come. Settings in the navigation bar is for the whole app: People, Single sign-on, and the list of budgets an admin creates and deletes. The Pay button leaves the budget headline; the Next pay figure stays. Categories are edited in Budget settings, not from a button on the budget page. Category groups collapse in all three layouts. In the side panel a small dot marks an account with transactions waiting to be approved or categorised. The wordmark uses the D mark in place of the first letter when the app's name begins with D.

**Click to select, click again to edit** (owner, 1 December 2026, replacing the Edit link on every row): in the register the first click on a row makes it the current row and a click on the current row opens it for editing, as the E key does, so a double click also opens it. A split's lines act as their parent. The row's own controls (the select box, the category chooser and the tick) never count as either click. A reconciled row still asks to be unlocked first. Each row keeps an Edit control for the keyboard and assistive technology, out of sight until it has keyboard focus. The same on a phone: a tap selects, a second tap edits.

**Entering a transaction** (owner, 1 December 2026, from the approved register mock-up): the add and edit row is one quiet line the height of any other row. Payee and Category open the register's own list: payments and transfers then payees, with Add for a new name; Category starts with Suggested (every category used with that payee before, most used first), then Income, then each group with its categories in full ("Bills: Utilities: Gas") and what is Available in each this month. Enter or Tab moves from box to box (Date, Payee, Category, Note, Out, In) and Enter on an amount saves, so a bank row is categorised and approved with Enter, Enter, Enter, Enter; choosing a payee fills in its top suggestion and moves to Category. Date is typed (28/11 or 28/11/2026) or picked from the register's own calendar. A right-click (or the Menu key) on a row offers Edit, Approve, Mark cleared, Duplicate and Delete; Delete asks once, above the list, and can be undone.

**Fixed frame** (owner, 30 November 2026): the page itself never scrolls on a desktop-width screen. On the account page only the transaction list scrolls; the header, figures, toolbar and banner stay put. On the budget page only the budget frame scrolls; the headline figures and controls stay put. The side panels scroll on their own if they are too tall. Scroll position is kept when a row is changed. Phone-width screens scroll normally.

Qualities worth having (ideas, not designs to copy):

- One unmissable figure for unassigned money
- Availability readable at a glance
- A side panel that explains the selected category
- A register that can be driven entirely from the keyboard

Gathered from the owner, 29 November 2026:

- Likes the current budget page overall: categories in a list, available cash readable at a glance.
- Likes seeing the accounts and their balances in a side panel.
- Wants nested line items inside a category (5.4), which his current app cannot do.
- No specific annoyances given beyond the pay-cycle problem in 6.5.

### 9.1 Dosh's names

Decided with the owner, 29 November 2026. Labels live in one place in the client so they can change.

| Concept | Dosh's name | Status |
|---|---|---|
| Money not yet given a job | **Unallocated** (verb: allocate) | Owner offered "Unassigned" or "Unallocated"; Unallocated chosen as further from YNAB's wording |
| Budget lines | **Categories** | Decided |
| How much a category needs | **Needed** | Decided. "Budget" was rejected because it already means the whole page and reads as the amount allocated; "Target" is a YNAB product term (ground rule 2). Sections of this brief written earlier still say "target"; in the UI it is "Needed". |

### 9.2 Budget layouts

Decided by the owner, 29 November 2026, after seeing the mock-ups in `mockups/`: **all three budget layouts ship**, as switchable views over the same data.

- **List:** accounts on the left, nested categories in a table, an explain panel on the right.
- **Runway:** time across the page, showing how far ahead each category is funded, where needs fall due and pays land, and the funded-ahead line.
- **Board:** categories as tiles with a strip of upcoming pays and needs falling due. Also the phone layout.

Build order within step 5 of section 13: List first, since it is the daily screen and the one needed for the parallel-run month; Board second, because the phone layout is in v1 scope; Runway third. All three share one data contract from the API and one explain panel, so the engine and API must return per-period figures (needed for Runway), not just a month total.

The reconcile mock-up was reworked to the ask-first flow in 5.3.

## 10. Data model hooks for later

Put these in the schema in v1, with no UI:

1. **Account kinds** as in 5.1
2. **A valuation series per account:** dated balance snapshots for accounts that are not transaction-driven. Super performance becomes balance change less contributions. Home equity becomes property value less loan balance.
3. **Loan terms as data** as in 5.6

## 11. After v1

In rough priority order:

1. **Cash-flow timeline.** Expected pays and bills plotted forward, showing the lowest balance before the next pay. First thing after v1.
2. Native apps: Android first, then iPhone, with the entry-only offline queue. Note: a native iPhone app needs a paid Apple developer account and a Mac or cloud build; a PWA is the no-cost route. Decide before the iPhone phase.
3. Feeder adapter for bank transactions
4. Net worth: super performance, mortgage and home equity, LVR tracking
5. Mortgage projections. The owner has an existing payoff and LVR model from earlier work (a simulation with extra repayments, annual step-ups, lump sums, redraws and property growth). Port it as a projection panel on the loan account, fed by real balances.
6. Shares. Needs a price feed. Until then, a portfolio is one manually valued account.
7. Reports (the owner expects these to sit in the top navigation bar beside Budget and Accounts), rules (the days-of-buffer idea moved into v1 as the funded-ahead measure, 5.4)

Flagged by the owner on 30 November 2026 as needing design later, not in the v1 mock-ups:

- **Arranging categories on the budget page** (owner, 30 November 2026: wanted, not now). A plus beside each group to add a category and beside each category to add a line item, and drag and drop to reorder, on the budget page itself instead of a separate editor. To be built as an Arrange mode that is off by default: while it is on, rows show a grip, the plus signs, and rename, hide and delete in place, with hidden categories shown greyed; Done turns it off. Not a padlock (that symbol means reconciled) and not a stored lock. Needs one endpoint that saves a whole new order at once, move up and down buttons as the keyboard alternative, and the List layout first. Dragging a category into another to make it a line item is left out at first, since allocations sit only on the lowest level. Until then categories are edited from Budget settings.
- **Per-budget display settings** (owner, 30 November 2026: not now, but they will be added). Date format, number format and currency, and (added by the owner the same day) layout and colour, set in Budget settings. Layout and colour need mock-ups for the owner to choose from before anything is built: which of the three budget layouts a budget opens in, and a colour or theme for the budget so two budgets are easy to tell apart at a glance. Date and number format are display only. Currency is the larger change: v1 assumes AUD and two decimal places everywhere money is formatted or typed, and the YNAB import refuses anything else (`docs/SPEC.md` 4.11). Until then, write nothing new that would make these harder: format money and dates only through the one formatting module, and keep amounts as integer cents with no currency assumption beyond two decimals.
- **A different account page for loans.** The transaction register suits cash and card accounts. A mortgage needs its own treatment: balance over time, interest versus principal per repayment, rate history, the linked offset and its effect, and later the projections in item 5. In v1 a loan uses the standard register; the schema already stores the loan terms this page will need (5.6).
- **Scheduled transactions on an account** (owner, 1 December 2026: "I should be able to schedule a transaction in the accounts/transactions tab, but it shouldn't impact the budget/needs view"). Best for accounts without bank sync. Separate from needs by a date.
- **Matching entered or scheduled transactions with bank sync arrivals** (owner, 1 December 2026, "likely when we do scheduling"): a transaction entered by hand or scheduled, and the same one arriving from the bank, merge automatically, and the merged transaction still needs clearing (approval) as normal.
- **"Skip payment this month"** on a need by a date was considered and left out (owner, 1 December 2026). Add it only if a genuine skip is missed. Since 1 January 2027 any short need can be **snoozed** for a month (owner; `docs/SPEC.md` 4.47): it asks for nothing until the month ends, and says nothing about whether a payment was made.
- **A bank link method.** How an account gets connected to a source of bank transactions: which feeder or aggregator, how an account is matched to it, where its credentials live (never in the repo, never returned by the API), how often it pulls, and what the user sees when a link breaks. Everything it brings in goes through the ingest API (A3) and waits for approval (5.2). Constrained by 8.4: no home-built bank feed.

Also worth a look before designing net worth: an existing Australian product called Bickie covers super, offset accounts, property and shares.

## 12. Invariants

Things that must never be broken. Carry these into AGENTS.md.

- Money is integer cents everywhere: database, API, calculations. No floating point.
- Balances are derived from transactions. Nothing stores an editable balance.
- All transaction creation from outside the UI goes through the ingest API.
- Ingest is idempotent on `import_id`.
- Reconciled transactions are not changed without an explicit unlock. The exceptions: changing a reconciled row's category, switching it between a category and income, or changing the categories of its existing split lines (owner, 2 December 2026), which changes no balance (a reconciled loan payment's category may change only to the loan's payment category, named by the person; no other write changes a reconciled cash leg, owner, 4 December 2026; the register asks nothing before a category change, only before a save that changes a locked field, owner, 8 December 2026): its amount, date, account, cleared state, payee, memo, transfer and split lines stay locked, and so does deleting it (`docs/SPEC.md` 4.4); deleting a whole budget (`docs/SPEC.md` 4.10), and merging one saved payee into another, which re-points reconciled rows to the other payee and changes nothing else on them: no balance or budget figure depends on it (4.12). Undoing a reconcile is an explicit unlock of exactly the rows it locked, and removes its balancing row and record; undoing an unlock locks the row again. Undo and redo change no other reconciled row, apart from putting back or redoing such a category change (4.14).
- Budget data is read and written only inside one budget: every query is confined by the current-budget filter, which returns nothing when no budget is set, and every id taken from a request is loaded through that filter before it is used or stored. (An instance holds several budgets and people see only the ones an admin gave them, `docs/SPEC.md` 4.10.)
- Deleting an imported transaction leaves an import-id tombstone, except when its whole budget is deleted, an import removes its own untouched row because the source no longer has it, or Merge (`docs/SPEC.md` 4.19), which deletes a bank row whose import ID lives on in the typed row. Undoing a person's delete removes the tombstone that delete wrote, in the same save that restores the row; redo puts it back (4.14). A bank file import brings a deleted row back only when the person ticks to bring it back, removing its tombstone in the same save (4.31).
- A budget someone may not see answers exactly as one that does not exist. (Otherwise a member could learn which budgets exist.)
- Deleting a budget needs an admin, a fresh sign-in and the budget's name typed. It is the only operation that removes reconciled rows without an unlock or accounts with history.
- A row waiting for approval is always Uncleared: approving is clearing.
- A person marking a bank feed row not cleared makes it wait for approval (owner, 11 December 2026; `docs/SPEC.md` 4.20).
- Fields only an importer may set (state, approval, a leg on a tracking account) are parameters of an internal method, never part of the ingest HTTP body.
- An outside id used in a URL path must match a fixed shape and come from the provider's own listing. Amounts from outside are bounded before they are saved, because the engine's arithmetic is checked.
- A writer that decides on an earlier read writes with the `Revision` it read; it never reloads a row and saves it.
- The rules for what a transaction may be live in one pure function (`TransactionShape.Check`), used by every write path and by the import planner.
- Ids the app generates never enter a hash that is compared across requests. (Meaning ids minted while handling a request; stored ids read back from the database may, as `planHash` and the bulk filter fingerprint do: clarified 5 December 2026.)
- A token for another service that is pasted in for one job (the YNAB import) is never stored, logged, returned or put in a URL. (`docs/SPEC.md` 4.11.)
- Credit card and loan payment categories are system-owned and cannot be deleted while the account exists (it may be hidden while its account is closed; closing hides it and reopening shows it).
- A need's Needed for a month depends only on the need as set up, the month, and figures from before the month. The monthly buffer's Needed depends only on the weekly and fortnightly needs of shown categories as set up, the budget's weekday and the month, and reads no money figure at all. No transaction dated in the month or later, no allocation to the month itself and no passing day changes either. (`docs/SPEC.md` 2.2.)
- A need by a date is never linked to, matched to or changed by a transaction; its month's figures (Needed, Underfunded, the status, fund underfunded) are judged, with set aside, by what was allocated towards it in its cycle and, with top up, by the money on its line, turning on the half-way date of a cycle of more than one month (owner, 21 December 2026); never by anything dated in the month, and never by a payment as such. Before the half-way date its forward figures (Covered, the Runway, Funded ahead) read the line's Available now (owner, 21 December 2026). Pay is an estimate for the cash projection only and never changes a budget figure. A pay's date may end the period Fund until next pay funds; it still changes no figure on its own. (Owner, 1 and 6 December 2026, `docs/SPEC.md` 4.15.)
- A need by a date or a pay has a stored start date; nothing before it is due or expected.
- The budget engine is a pure, separately testable library with no database or HTTP dependencies.
- No code copied from Actual Budget. No YNAB terminology in the UI.
- No identity provider is named or special-cased in code. OIDC is configuration only.
- A session works only while its `Session` row exists, its user's session stamp matches and the user is enabled; signing out deletes the row. (A copied cookie must die with the session it was copied from. `docs/SPEC.md` 4.1d.)
- No real financial data, bank exports, tokens or credentials in the repo. Test fixtures are synthetic.

## 13. Suggested build order

1. Repo onboarding: AGENTS.md with build, test and lint commands and the invariants above
2. Clickable mock-ups (section 9). Stop for the owner's choice.
3. Budget engine as a pure library, test-first: budget maths, credit cards, loans, recurrence, bills, weekly targets, scale conversion
4. Database schema and API, including ingest
5. Real web UI on the chosen design
6. YNAB import
7. Bank file import
8. Deploy to the home server and run in parallel with YNAB for a full month before adding anything from section 11

### 13.1 Progress

As of 30 November 2026:

- Steps 1 and 2 are done.
- Step 3 (engine) is done for everything in v1 scope and independently reviewed.
- Step 4 (schema and API, including ingest and sign-in) is done and independently reviewed, with a Postgres migration.
- Step 5 (real web UI) is done for sign-in, the Budget page in the List layout, the Accounts page, and the set-up screens an empty instance needs. Undo and redo are specified (4.14) and being built.
- Steps 6 and 7 (YNAB and bank file import) are not started. The ingest endpoint they will use exists.
- Step 8: the image is built and published by GitHub Actions; `docs/DEPLOY.md` and `deploy/compose.traefik.yml` cover installing it. It has not been deployed.

`docs/SPEC.md` is the build specification; its section 10 lists the technical decisions made without the owner. `TODO.md` lists open follow-ups, with the ones that need his decision marked **owner**.

## 14. Open questions for the owner

1. ~~How to count weeks in a month for weekly targets (6.4)~~ Answered 29 November 2026, recorded in 6.4
2. ~~Three likes and two annoyances about the current budget page (section 9)~~ Answered 29 November 2026, recorded in section 9
3. Sample export files from both banks (8.3). Deferred to the bank import step (build order step 7); files stay outside the repo.
4. ~~Dosh's own names for its core concepts~~ Answered, recorded in 9.1
5. ~~Nested categories~~ Confirmed, three levels (5.4)
6. ~~Weekend adjustment and last-day-of-month recurrence patterns~~ Accepted 30 November 2026 (6.1)
7. ~~The refined set-aside rule for bills~~ Accepted (6.2)
8. ~~Budget layout direction~~ All three ship (9.2)
9. ~~The reconcile screen~~ Answered: ask-first flow, recorded in 5.3

Settled: the repo is private. The owner does not want any financial data reaching a public repo. The no-real-data invariant in section 12 applies anyway, because making the repo public later would publish its entire history.
