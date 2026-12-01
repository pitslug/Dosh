# Build specification, v1 foundation

This turns `docs/BRIEF.md` into buildable rules. The brief says what and why; this says exactly how. Where they disagree, the brief wins and this file is corrected. Written 30 November 2026 by the coordinating agent; decisions marked **(coordinator)** were made without the owner and are listed again in section 10 for his review.

## 1. Layout and ownership

```
Budgeting.sln
Directory.Build.props         warnings are errors, nullable on
src/Engine/                   Budgeting.Engine: pure library, no package references, no I/O
src/Api/                      Budgeting.Api: ASP.NET Core 8, EF Core 8, Postgres
src/web/                      React + TypeScript + Vite client
tests/Engine.Tests/           xUnit
tests/Api.Tests/              xUnit, runs the real API in memory on sqlite (TestHost.cs)
mockups/                      static design reference, the source of truth for look and behaviour
```

Already in place and not to be restructured: `Money` (src/Engine/Money.cs), `IFeature` and discovery, `SecretFiles`, `AppDbContext`, the shared `Setting` entity and `SettingKeys` (src/Api/Data/Setting.cs), `Program.cs` including the cross-site request guard, `TestHost`.

Rules that keep parallel work from colliding:

- A feature never edits `Program.cs` or `AppDbContext`. It adds an `IFeature` class and `IEntityTypeConfiguration<T>` classes in its own folder.
- Package references are already in the project files. If one is truly missing, add it and say so in the report.
- The name "Dosh" appears in no identifier, namespace, file name or database object. The display name comes from the `APP_NAME` setting, default "Dosh".
- .NET 8 only. No `float`, `double` or `decimal` anywhere money or a rate is calculated. Rates are integer basis points (5.50% is 550).

## 2. Engine

Namespace `Budgeting.Engine`. Everything is deterministic and takes plain data in, plain data out. No clock: "today" is always a parameter. Dates are `DateOnly`. A month is a `YearMonth` value type (year, month) with `First`, `Last`, `Next`, `Previous`, comparison, and `From(DateOnly)`.

### 2.1 Scheduling (`Budgeting.Engine.Scheduling`)

A `Schedule` is a base pattern, then an offset in days, then an optional weekend rule, applied in that order.

Patterns:

| Pattern | Parameters | Meaning |
|---|---|---|
| `EveryNWeeks` | anchor date, n >= 1 | anchor, anchor + 7n days, ... (also backwards from the anchor) |
| `MonthlyOnDay` | day 1..31, every n months >= 1, anchor month | that day each n months; a day past the month's end clamps to the last day |
| `MonthlyLastDay` | every n months, anchor month | last day of the month |
| `MonthlyNthWeekday` | nth 1..4 or Last, weekday, every n months, anchor month | for example last Friday |
| `TwiceMonthly` | day a, day b | both days each month, clamped like `MonthlyOnDay` |

Yearly is `MonthlyOnDay` with n = 12. Six-monthly is n = 6. For n > 1 the anchor month fixes which months count.

`OffsetDays` is any integer, default 0. `WeekendRule` is `None`, `PreviousWeekday` or `NextWeekday`: if the date after the offset is a Saturday or Sunday it moves to the Friday before or the Monday after. Public holidays are out of scope.

API: `IEnumerable<DateOnly> Occurrences(DateOnly fromInclusive, DateOnly toInclusive)` in ascending order, with no duplicates; `DateOnly? NextOnOrAfter(DateOnly date)`; `Fraction OccurrencesPerYear` as an exact rational (EveryNWeeks: 52/n; monthly kinds: 12/n; TwiceMonthly: 24).

Because the offset can move an occurrence into the next month, `Occurrences` must look at base dates outside the requested window. Required tests, all from the brief:

- Last Friday + 5 days: base 27 Nov 2026 gives Wed 2 Dec 2026; then 30 Dec 2026, 3 Feb 2027, 3 Mar 2027. Gaps are 4 or 5 weeks. Asking for December 2026 returns both 2 Dec and 30 Dec.
- Fortnightly from an anchor: some months hold three occurrences.
- Monthly on the 14th. Monthly on the 31st clamps to 30 and to 28 or 29.
- Every 6 months.
- Weekend rule both ways, including across a month boundary.

### 2.2 Needs (`Budgeting.Engine.Needs`)

A leaf category has at most one need. The UI word is "Needed".

- `WeeklyNeed(perWeek, mode)`: the month's figure is perWeek x number of times the budget's nominated weekday falls in that month (4 or 5).
- `MonthlyNeed(amount, mode)`: the month's figure is the amount.
- Both take a **mode**, chosen by the owner per category (decided 30 November 2026):
  - `TopUp` (the default): needed = max(0, the month's figure - carry), with carry floored at zero. Money left over from last month counts, so 400.00 a week in a four-week month with 100.00 left over needs 1,500.00.
  - `SetAside`: needed = the month's figure, whatever the carry. This builds a balance over time.
  - Plan figures and the Week, Fortnight and Year Now figures do not depend on the mode.
- `BillNeed(amount, schedule, owedFrom, settled)`: a bill is rarely debited on its exact due date, so the engine never infers "paid" from dates or balances; the API tells it which occurrences real transactions have settled (section 3, `Transaction.ScheduledDate`). `owedFrom` is the bill's `StartDate`: no occurrence before it is owed. `settled` is the set of occurrence dates that transactions settle; a date in it that is not an occurrence on or after `owedFrom` counts for nothing, and a date appearing twice counts once. Each occurrence is paid or unpaid on its own: a later one being paid never pays an earlier one (changed 1 December 2026, 4.15; it used to take one paid-through date, the latest settled occurrence, which forgot an earlier gap).
  - **Unpaid(from, to)** is the occurrences from the later of `from` and `owedFrom` to `to`, both included, that are not in `settled`. It is empty when the later of `from` and `owedFrom` is after `to`; the schedule is never asked for a reversed window (it throws on one).
  - **The month's figure is worked out from where things stood when the month began** (owner, 30 November 2026): `carry` is the category's carry-over into the month, floored at zero, and `settled` holds only the occurrences settled by transactions dated before the month's first day (`Settlements.SettledAtStartOf`, 4.15). Nothing that happens during the month changes that month's figure, so paying a bill, early, late or on the day, never moves it, and it cannot depend on whether the user paid or allocated first.
  - If U = Unpaid(`owedFrom`, the month's last day) is not empty (due now, or overdue, however long ago): needed = max(0, amount x the number of occurrences in U - carry). An unpaid occurrence before a paid one is in U, so it is asked for in every month until it is settled.
  - Otherwise let `next` be the first occurrence that is after the month's last day, on or after `owedFrom`, and not in `settled`. None: needed = 0. Else n = number of months from this month to `next`'s month inclusive; needed = ceiling((amount - carry) / n), floored at zero.
  - `NextUnpaid()` is the first occurrence on or after `owedFrom` that is not in `settled`, or null. It takes no month.
  - When `settled` is an unbroken run of occurrences from `owedFrom` (every bill paid in order, the only shape the old paid-through date could describe), every figure here, in 2.3 and in 2.6 equals what the paid-through form gave.
  - There is no `settledEarlier` input any more; the start-of-month rule replaces it.
  - Required tests, each asserting the same figure before and after the payment is recorded: 1,140.00 six-monthly with 950.00 carried in, paid on the 15th of its due month, needs 190.00 that month and 190.00 the month after; 80.00 monthly on the 14th, October funded but unpaid, paid 5 November, needs 80.00 for November; paid a month early (due 20 June, paid 28 May) leaves May's figure unchanged; never paid and overdue from an earlier month; a fortnightly bill in a three-occurrence month; a bill starting three months ahead is spread over the months to its first occurrence (80.00 monthly on the 14th, start 14 March 2027, viewed December 2026: needs 20.00). The tests of 4.15 for the settled set are added to these.
  - Which settled set each figure uses is fixed in 4.15: the Week and Fortnight Now figures are shares of this month figure (2.3), so they use the start-of-month set too; the Year figure, the due date, the Runway and funded ahead use the set as at the end of a month; `nextDue`, expected rows and the coming-up strip use the set as it stands now.

Check: 1,140.00 every six months, funded from empty, needs 190.00 a month and in the due month needs 1,140.00 - 950.00 = 190.00.

`Underfunded(month) = max(0, needed - allocated in that month)`.

### 2.3 Scale (`Budgeting.Engine.Needs`)

Scale is `Week`, `Fortnight`, `Month` or `Year`.

- **Plan (averaged):** annual = perWeek x 52, amount x 12, or bill amount x `OccurrencesPerYear`. Plan figure = annual / 52, 26, 12 or 1, rounded half away from zero. Pay uses the same sum.
- **Now (actual)** at the Week and Fortnight scales spreads a month's money across its weeks (owner, 30 November 2026: "someone paid weekly would want to put $100 a week to a $400 monthly bill"). A month is split into as many equal **shares** as the nominated weekday falls in it (4 or 5), any odd cents going to the earliest shares so they add up exactly. A period's figure is the sum of the shares whose weekday falls in the period.
  - Weekly need: perWeek for each nominated weekday in the period (unchanged).
  - Monthly need: shares of the amount, taken from each month the period touches.
  - Bill: shares of the viewed month's Needed figure (2.2), for the nominated weekdays in the period that fall in the viewed month. So a 400.00 monthly bill shows 100.00 a week in a four-week month.
  - Month scale: the section 2.2 figure. Year scale: weekly = perWeek x nominated weekdays in the year; monthly = amount x 12; bill = amount x occurrences in the year.
- **What falls due** is a different question from what to set aside, and funded ahead (2.6) and the Runway need it: for a period, weekly = perWeek per nominated weekday, monthly = its shares as above, bill = amount x occurrences that are due in the period and not yet paid. The engine exposes this separately from the displayed Now figure and the two must not be confused.

Periods: Week is Monday to Sunday containing the reference date; Fortnight is that week plus the next; Month and Year are calendar.

### 2.4 Budget calculation (`Budgeting.Engine.BudgetMaths`)

Inputs: accounts (id, kind `Cash | CreditCard | Loan | Tracking`, payment category id for cards and loans), categories (id, kind `Normal | CardPayment | LoanPayment`), allocations (month, category, amount), and ledger entries. A ledger entry is one line of money on one account: date, account, signed amount (positive is into the account), category or none, transfer counterparty account or none, and flags `IsIncome` and `IsStartingBalance`. A split transaction arrives as one entry per split line.

How each entry affects the budget:

Every entry has exactly one effect. The engine applies the first row that matches, top to bottom, and throws on input the table calls invalid, so no money can enter or leave a cash account without the budget noticing.

| Account | Entry | Effect |
|---|---|---|
| Cash | `IsStartingBalance` | income in its month, whatever `IsIncome` says |
| Cash | transfer to or from Cash | none |
| Cash | transfer to or from CreditCard | none on this leg (the card leg carries it) |
| Cash | transfer to or from Loan or Tracking, with a category | cash activity on that category |
| Cash | transfer to or from Loan or Tracking, `IsIncome` (a redraw, a sale) | income in its month |
| Cash | transfer to or from Loan or Tracking, neither | cash activity on the Uncategorised bucket |
| Cash | `IsIncome`, not a transfer | income in its month |
| Cash | has a category | cash activity on that category |
| Cash | none of the above (for example an imported row not yet approved) | cash activity on the Uncategorised bucket |
| CreditCard | `IsIncome` | invalid |
| CreditCard | transfer to or from Loan or Tracking | invalid (paying a loan with a card would add money to the budget that no account holds; the API refuses it in v1) |
| CreditCard | transfer leg | payment activity on the card's payment category: minus the amount received by the card |
| CreditCard | has a category | credit activity on that category, for that card |
| CreditCard | starting balance, or no category | none (it is debt the budget has not covered) |
| Loan, Tracking | anything | none |

The **Uncategorised bucket** is a reserved category key in the engine, not a row in the database. It follows the normal category steps below with no allocation, so uncategorised spending shows up as cash overspending until someone categorises it, and the output reports the bucket so the UI can say how much is waiting.

Months are calculated in order from the first month with any data. For a category c in month m, with spending as negative activity:

1. `carry = max(0, available(m-1))`. A negative balance never carries.
2. `available = carry + allocated + cashActivity + creditActivity`.
3. `overspent = max(0, -available)`. `creditSpend = max(0, -(sum of creditActivity over cards))`. `creditOverspent = min(overspent, creditSpend)`. `cashOverspent = overspent - creditOverspent`.
4. Money moved to each card's payment category: that card's spend in c, less its share of `creditOverspent`. The unfunded part is taken only from cards with positive spend in c, in ascending account-id order, and never more than that card's spend. A card with net refunds in c (negative spend) is never given a share; it takes the whole refund back out of its payment category. If that leaves the payment category negative, the shortfall is cash overspending like any other. The take-back is deliberately not capped: the refund always adds to the category, so the payment category must give up the same amount or the budget would hold more money than the accounts do.

A payment category follows the same steps, with `available = carry + allocated + moved in from categories + payment activity + cash activity` (a loan repayment is cash activity on the loan's payment category). Card spending may only be categorised to a Normal leaf category; anything else is invalid. If it goes negative (the card was paid more than was set aside) the shortfall is cash overspending.

Unallocated, with I = income, A = allocations across all categories, O = cash overspending:

```
Unallocated(m) = I(<=m) - A(<=m) - O(<m) - FutureDraw(m)
FutureDraw(m)  = max(0, max over n > m of [ A(m+1..n) + O(m+1..n-1) - I(m+1..n) ])
```

`FutureDraw` is what later months have already taken from money held today: allocating to January in December reduces December's Unallocated, unless January's own income covers it. n ranges over the months after m that have any data. Overspending in month m itself is deliberately not in `FutureDraw(m)`; it lands in `O(<m+1)` and so reduces Unallocated from the next month, not the current one. O includes the Uncategorised bucket and payment categories.

Allocations are only ever made to leaf categories. An allocation to a category that has line items is invalid input.

Outputs per month and category: carry, allocated, activity, available, cashOverspent, creditOverspent. Per month: income, unallocated. Parents in the category tree are sums of their leaves and are computed by a separate rollup helper, not stored.

Conservation, checked by every engine scenario test: for each month, the sum of positive available balances (every category, payment categories and the Uncategorised bucket) + Unallocated + FutureDraw - that month's cash overspending = cash held at month end.

Required tests (write them before the code, brief 5.5): funded card spending moves money to the payment category; unfunded card spending moves nothing and becomes credit overspending; a mix of the two; a refund reverses the move; paying the card reduces the payment category and nothing else; cash overspending reduces next month's Unallocated and the category restarts at zero; credit overspending does not reduce Unallocated; allocating to a future month; rollover of a positive balance; two cards spending from one category with partial funding; one card spending and another refunding in the same category; a refund in a later month for a purchase that was funded, for one that was funded and already paid off, and for one that was never funded (in every case total category balances plus Unallocated must still equal total cash less uncovered card debt); an uncategorised cash outflow reduces next month's Unallocated and stops doing so once categorised; a cash starting balance is income; a redraw from a loan flagged as income; `IsIncome` on a card throws.

### 2.5 Loans (`Budgeting.Engine.Loans`)

`SplitRepayment(balanceOwing, rateBasisPoints, periodsPerYear, repayment)` returns interest and principal. `interest = balanceOwing x rateBps / (10000 x periodsPerYear)`, rounded half away from zero; `principal = repayment - interest`. With a linked offset, the caller passes `balanceOwing - offsetBalance`, floored at zero. Rate history is a list of (from date, basis points); `RateOn(date)` picks the latest entry on or before the date.

### 2.6 Funded ahead (`Budgeting.Engine.Needs`)

Given today, each leaf category's available balance and need, and Unallocated:

- **Per category:** the number of whole weeks from the Monday of today's week for which cumulative Now need (2.3, Week scale) is covered by the category's positive available balance in the current month. A category with no need reports none. Money allocated to it in later months is not counted here.
- **Overdue bills come first.** A bill's unpaid occurrences dated before the Monday of today's week (`OverdueBefore(monday)` = amount x the number of occurrences in Unpaid(`owedFrom`, the Sunday before), 2.2) are charged in week 0, on top of that week's own need, in both the per-category and overall walks. Otherwise money owed to a late bill would be counted as covering future weeks. An unpaid occurrence inside the walk is charged in its own week (`DueInPeriod(week)` = amount x the number of occurrences in Unpaid(week start, week end)), whether or not a later one is paid.
- **Which occurrences count as settled** (4.15): those settled by transactions dated on or before the last day of today's month (`Settlements.SettledAsAt`), because the balances walked are that month's, and the engine's month activity already includes rows dated later in the month. So a payment dated later this month reduces the balance and settles its occurrence, and is not charged twice; a payment dated next month does neither, and its occurrence is still charged (owner, 1 December 2026: by design, not a defect).
- **Overall:** pool = sum of positive current-month available balances of categories that have a need, plus `max(0, Unallocated + FutureDraw)`. `Unallocated + FutureDraw` is the cash in hand that the current and earlier months have not allocated, so it includes money already allocated ahead (the pay that lands at the end of one month to fund the next) without counting any future income. Walk forward week by week adding every category's weekly Now need; the answer is the number of whole weeks fully covered, and the date that run ends. Cap the walk at 104 weeks.

**(coordinator)** This is the first concrete definition of the owner's "how many weeks can I budget forward".

## 3. Data model

EF Core entities, one folder per feature under `src/Api`. Ids are `Guid`. Money columns are `long` cents and end in `Cents`. Dates are `DateOnly`; months are stored as an `int` yyyymm.

| Entity | Fields beyond Id |
|---|---|
| `User` | Username (unique, case-insensitive), DisplayName, PasswordHash?, OidcIssuer?, OidcSubject? (unique together), IsAdmin, IsDisabled, CreatedAt |
| `Account` | Name, Group (`Cash, Credit, Loan, Tracking`), TrackingKind? (`Property, Super, Investment, Other`), PaymentCategoryId?, IsClosed, SortOrder |
| `CategoryGroup` | Name, SortOrder |
| `Category` | GroupId, ParentId? (a line item under a category; one level only), Name, Kind (`Normal, CardPayment, LoanPayment`), Priority (`Critical, Important, Flexible`), SortOrder, IsHidden |
| `Payee` | Name, LastCategoryId?, Revision. Every name it answers to is a `PayeeName` row, unique within a budget (4.12) |
| `Transaction` | AccountId, Date, AmountCents, PayeeId?, CategoryId?, Memo, State (`Uncleared, Cleared, Reconciled`), NeedsApproval, IsIncome, IsStartingBalance, ImportId?, TransferAccountId?, TransferPairId?, SplitParentId?, ScheduledItemId?, ScheduledDate? (the bill or pay occurrence this row settles), CreatedAt |
| `ImportTombstone` | AccountId, ImportId; unique together. Written when an imported transaction is deleted |
| `Allocation` | Month, CategoryId, AmountCents; unique on (Month, CategoryId) |
| `Need` | CategoryId (unique), Kind (`Weekly, Monthly`), AmountCents, Mode (`TopUp, SetAside`) |
| `ScheduledItem` | Kind (`Bill, Pay`), Name, AmountCents, CategoryId? (bills), AccountId?, StartDate (the first occurrence that counts; nothing before it is ever expected or owed), the schedule fields of 2.1, IsActive |
| `LoanTerms` | AccountId (unique), RepaymentCents, Frequency (`Weekly, Fortnightly, Monthly`), NextDue, OffsetAccountId? |
| `LoanRate` | AccountId, FromDate, RateBasisPoints |
| `Valuation` | AccountId, Date, AmountCents |
| `Reconciliation` | AccountId, At, BalanceCents |
| `Setting` | Key (unique), Value |
| `Session` | UserId (cascade, indexed), CreatedAt. One row per signed-in session; not budget data (4.1d) |
| `AdminRoster` | Id is an `int`, always 1 (`ValueGeneratedNever`); Revision (concurrency token). One seeded row that serialises changes taking an administrator away; not budget data (4.1d) |

Rules enforced in the API, each with a test:

- Unique index on (AccountId, ImportId) where ImportId is not null.
- A split parent has no category; its children (`SplitParentId` set) carry the categories and their amounts add up to the parent. Balances and running balances sum only rows whose `SplitParentId` is null, so a split is counted once. Engine ledger entries are the rows that are not split parents, so each split line is counted once there too.
- A transfer is two rows sharing a TransferPairId, created, edited and deleted together, in one database transaction.
- Deleting a transaction that has an `ImportId` writes an `ImportTombstone` in the same database transaction, so the importer never brings it back.
- Allocations go to leaf categories only. A payment category has no parent and no line items.
- A category has at most one need, counting both `Need` rows and bills (`ScheduledItem` with a category).
- A Reconciled transaction rejects every change except an explicit unlock.
- A CardPayment or LoanPayment category cannot be deleted or hidden while its account exists. It is created with the account.
- An account's group cannot change once it has transactions. It can close only at a zero balance. Nothing deletes an account with history, except deleting its whole budget (4.10).
- A balance is always the sum of `AmountCents` over the account's rows with no `SplitParentId`. No column stores one. Tracking accounts report their latest `Valuation`.
- **Everything needs a category** (owner, 30 November 2026). A transaction cannot be saved by hand, or become Cleared however it arrived, without one. "Has a category" means: a category, or flagged income, or a split whose lines each have one, or a transfer (a transfer between cash and a loan or tracking account needs a category or the income flag like anything else). The only rows that may exist without one are imported rows still waiting to be categorised (always Uncleared), starting balances, and the balancing row reconcile adds on a card or loan.

Migrations are created once for Postgres after the wave 1 work merges (section 9). Tests build the schema from the model on sqlite, so avoid provider-specific SQL; where a case-insensitive unique index is needed, store a normalised column.

## 4. API contract

JSON, camelCase, enums as camelCase strings. Money is integer cents in fields ending `Cents`. Dates are `yyyy-MM-dd`, months `yyyy-MM`. Errors are RFC 7807 problem details with a human `detail`. Everything except `/api/health` and `/api/auth/*` needs a signed-in user and otherwise returns 401, never a redirect to a sign-in page. Every request to `/api` that is not GET, HEAD or OPTIONS must carry the header `X-Requested-With: fetch` or it is rejected with 400; this cross-site request guard already lives in `Program.cs` and the test host's client sends the header. **(coordinator)**

### 4.1 Sign-in (`/api/auth`)

| Method and path | Body | Returns |
|---|---|---|
| GET `/auth/config` | | `{ appName, passwordEnabled, oidcEnabled, oidcLabel, needsSetup }` |
| POST `/auth/setup` | `{ username, displayName, password }` | 204; only while no user exists and password sign-in is enabled; creates the first admin and signs in |
| POST `/auth/login` | `{ username, password }` | 204 and a cookie; 401 on failure with the same message whatever the cause |
| POST `/auth/logout` | | 204; removes this session's row and clears the cookie (4.1d) |
| POST `/auth/logout/everywhere` | | 204; signed in only; ends every session of the signed-in user, this one included (4.1d) |
| GET `/auth/me` | | `{ id, username, displayName, isAdmin }` or 401 |
| GET `/auth/oidc/start?returnUrl=` | | redirect to the provider |
| GET `/users` (admin) | | `[{ id, username, displayName, isAdmin, isDisabled, hasPassword, hasOidc }]` |
| POST `/users` (admin) | `{ username, displayName, password?, isAdmin }` | the user |
| PATCH `/users/{id}` (admin) | `{ displayName?, isAdmin?, isDisabled?, password? }` | the user; the last enabled admin cannot be demoted or disabled, and of two such changes made at once one is refused 409 (4.1d) |

Rules:

- Cookie session: HttpOnly, SameSite=Lax, Secure when the request is HTTPS (not forced: a decision, 4.1d), 30 days sliding and never more than 90 days from sign-in. Each session is also a `Session` row on the server; the cookie works only while that row exists, the user's session stamp matches and the user is enabled (4.1d). The default authorisation policy is "an authenticated user", not tied to a named scheme. An unauthenticated `/api` call gets 401 and an authenticated but forbidden one 403; neither redirects.
- Passwords: Argon2id, per-user salt, parameters stored with the hash, minimum 10 characters. Failure responses and timing do not reveal whether the username exists.
- Throttling: an attempt is reserved against its limits before any database or hashing work, so parallel requests cannot outrun the limit. Limits are per (username, client address) and per client address, so a stranger cannot lock a user out from elsewhere. Password hashing runs under a concurrency cap and answers 429 when saturated, since each hash holds about 19 MiB.
- Changing or resetting a password, or disabling a user, ends that user's existing sessions. Signing out deletes this session's row, so a copied cookie stops working too; Sign out everywhere ends every session of the person (4.1d).
- A refused OIDC sign-in redirects to `/login?error=<code>` with one of `oidc_no_account`, `oidc_disabled`, `oidc_failed`, `oidc_setup_required`, `oidc_needs_https` (4.1d). The sign-in page shows a message for each.
- OIDC: standard code flow with PKCE against `OIDC_ISSUER`. A user is identified by the pair (issuer, `sub`) and by nothing else: never link or match on username or email. No provider is named or special-cased.
- Who gets an account. `OIDC_AUTO_CREATE` defaults to **false**: an unknown OIDC identity is refused with a clear message. When true, any identity the issuer accepts gets a non-admin account, so it is only safe when the provider itself limits who can use this client.
- First user. Whichever way it happens, creating the first user is one database transaction that also inserts the unique `Setting` key `setup_complete`; a second concurrent attempt fails on that key. With password sign-in enabled the first user comes from `/auth/setup`. When password sign-in is disabled and there are no users, the first successful OIDC sign-in becomes the admin under the same guard, whatever `OIDC_AUTO_CREATE` says. When password sign-in is enabled and there are no users, OIDC sign-in is refused until `/auth/setup` has created the first user, so a stranger at the provider cannot claim the instance before its owner does.
- The OIDC callback path is `/signin-oidc`, outside `/api`, because the provider may post to it as a form and the request guard would reject that under `/api`.
- `returnUrl` is honoured only if it starts with a single `/` and its second character is neither `/` nor `\`; anything else becomes `/`.
- Forwarded headers are honoured only from the proxies in `TRUSTED_PROXIES` (comma-separated addresses or CIDR ranges; default: loopback, the private IPv4 ranges and the IPv6 unique local range `fc00::/7`). A malformed value stops start-up; an unset one is a warning at start-up; forwarded headers from an untrusted address are logged (4.1d).
- A single-sign-on round trip is never started on a request the server sees as plain HTTP, except to a loopback host (4.1d).
- Settings are read through options when a request needs them, not captured while services are being registered, so the test host can supply them. The forwarded-headers options are the exception: they are built at start-up so a bad `TRUSTED_PROXIES` stops it (4.1d).
- Start-up fails when the effective settings leave no way to sign in: password sign-in off and single sign-on not set up (4.1d).

### 4.1a Sign-in settings in the app

Owner, 30 November 2026: users and single sign-on are set up in the app's admin settings, not only in the container's environment.

**Where settings live.** `AUTH_PASSWORD_ENABLED` and the `OIDC_*` values can each come from the environment or from the database. The environment wins: a value set there is shown in the app as "set by the server" and cannot be changed in the app. Anything not set in the environment is editable by an admin and stored in `Setting` rows. This keeps a container-only deployment working exactly as before and gives a way back in if the app's own settings are wrong (set `AUTH_PASSWORD_ENABLED=true` in the environment and restart).

**The client secret** is stored encrypted with the data-protection keys under `DATA_DIR` and is write-only: no endpoint ever returns it, only whether one is set. If the keys are lost the secret must be entered again.

**Endpoints, admin only.**

| Method and path | Body | Returns |
|---|---|---|
| GET `/auth/settings` | | `{ passwordEnabled: V<bool>, oidc: { issuer: V<string>, clientId: V<string>, scopes: V<string>, label: V<string>, autoCreate: V<bool>, secretSet: bool, secretFromEnvironment: bool, callbackUrl } }` where `V<T>` is `{ value, fromEnvironment }` |
| PUT `/auth/settings` | any of `passwordEnabled`, `oidc.issuer`, `oidc.clientId`, `oidc.clientSecret`, `oidc.scopes`, `oidc.label`, `oidc.autoCreate` | as GET; 409 for a field set by the environment |
| POST `/auth/settings/test` | `{ issuer }` | `{ ok, detail }`: fetches the issuer's discovery document; 429 past its own limit (4.1d) |

Rules:

- **The issuer is pinned.** The discovery document's `issuer` must equal the configured issuer exactly; this is checked when settings are saved, by the test call, and at every discovery refresh. A token is accepted only if its `iss` equals the configured issuer. (Otherwise a provider someone controls could publish the real provider's issuer string and sign tokens for any linked user.) This applies however the issuer was configured, environment included.
- **Changing the issuer clears the stored client secret** unless the same request supplies a new one, so the old secret is never sent to a new host.
- **Sensitive changes need a fresh sign-in.** Changing the issuer, client id, secret, `passwordEnabled` or `autoCreate`; connecting or disconnecting single sign-on; and in user management creating a user, setting anyone's password, granting admin or re-enabling a user (`POST /users` and `PATCH /users/{id}` take `currentPassword` for this) require the password to be re-entered in the same request (`currentPassword`), or for an account with no password a single-sign-on round trip that asks the provider to re-authenticate (`max_age=0`). That round trip re-issues the session with a server-set `reauth_at` claim taken from the validated ID token's `auth_time`; the settings request checks that claim is no more than five minutes old and trusts nothing the client sends about it. `GET /auth/oidc/reauth/start?returnUrl=` begins it. Connecting single sign-on needs the same proof before it starts (see below); the link round trip is also made with `max_age=0`, and no password is ever sent on a GET. A stolen session cookie alone cannot change who the app trusts.
- **Changes take effect without a restart.** The OIDC scheme is added, reconfigured or removed at run time and its cached options and discovery document are dropped. Each saved change bumps a settings version; the version is carried in the protected sign-in state and a callback started under an older version is refused. The callback compares it with the version stored in the database as well as the one in memory, so a callback arriving between a save's commit and the reload is refused too (4.1d).
- **Outbound requests.** The issuer must be an absolute `https` URL (plain `http` only for a loopback host). Private network addresses are allowed, since a self-hosted provider usually lives on the same network. Link-local, cloud metadata and unspecified addresses are refused, and the rule is checked against the address actually connected to, not just the name, for the test call, the discovery fetch, the key set and the token endpoint. The test call fetches only `<issuer>/.well-known/openid-configuration`, with a short timeout and a size limit, follows no redirect to another host, and returns a fixed summary, never the response body or an exception message. It is limited to 10 calls per 15 minutes for the whole instance, in a throttle of its own, because it can tell whether a private host and port answer. The handler's own fetches (discovery, key set, token) are capped at 256 KB with a 10 second timeout (4.1d).
- **No lock-out.** All of these read the effective value, environment first.
  - Password sign-in cannot be turned off unless single sign-on is configured, the signing keys are being kept in `DATA_DIR` (not the temporary fallback), and the admin making the change has a link under the current issuer.
  - While password sign-in is off, the issuer, client id and secret cannot be changed or cleared. Turn password sign-in on first.
  - A client secret cannot be stored unless the signing keys are being kept in `DATA_DIR`, because it could not be read back after a restart.
  - "Can still sign in" counts a password only when password sign-in is on, and a single-sign-on link only when it is under the current issuer.
  - An admin cannot change or clear the issuer or client id if that would leave the admin making the change with no way to sign in (no usable password, and their only link under the issuer being replaced). Set a password first.
  - An issuer change is refused while the client secret comes from the environment, since that secret cannot be cleared and would be sent to the new host.
  - Turning `autoCreate` on shows a warning that anyone the provider lets use this client will get an account.
- **Recovery.** A one-shot start-up setting, `AUTH_RESET_ADMIN_PASSWORD_FILE`, names a file holding `username` and a new password on two lines. At start-up, if the file exists and names an existing user, that user is given the password, made an enabled admin and has their sessions ended, and password sign-in is turned on in the app's own settings and forced on for that run even if the environment says otherwise. An unknown username is refused and logged; no user is created. A hash of the file's contents is kept in a `Setting` row so the same file is applied only once; while the variable is still set, every start logs a warning to remove it (never the password). Keep the file off any volume other containers can write to. This is the way back in for an instance whose only admin signed in through a provider that is gone.
- **Saves do not overwrite each other.** A save is refused with 409 if the settings version moved since it was read. A secret is remembered together with the issuer it was saved for and is treated as not set under any other issuer, including one later supplied by the environment.
- **Logging.** Every change to these settings is logged with who made it. The secret, the merged settings object, and a provider's responses or exceptions are never written to the log. The secret has its own data-protection purpose.

**Linking a person to single sign-on.** A user is still identified by (issuer, `sub`) only. Two ways to get a link, neither of which matches on username or email:

- **Connect my account.** A signed-in user chooses "Connect single sign-on" in Settings. `POST /auth/oidc/link/start` with `{ currentPassword?, returnUrl? }` returns `{ url }` for the browser to go to, and requires the fresh-sign-in proof above, because otherwise someone holding a stolen session cookie who also has any account at the provider could attach their own identity to the victim. It begins the flow in **link mode**: the protected state carries the starting user's id and session stamp. In link mode the callback never looks up or creates a user from the identity, never creates the first admin and never changes who is signed in. It refuses unless the browser's current session belongs to the same user with the same stamp, and refuses if that identity is already attached to someone else. On success it attaches (issuer, `sub`) to that user and bumps their session stamp, re-issuing the current session. `POST /auth/oidc/unlink` removes the link, refused if it would leave the user unable to sign in.
- **Invite.** An admin creates the user (`POST /users`) with a temporary password; the person signs in with it and connects their account. `GET /users` shows who has a link under the current issuer.

**Shapes as built.** `V<T>` is `{ value, fromEnvironment }`.

- `GET /auth/settings` returns `{ passwordEnabled: V<bool>, oidc: { issuer: V<string|null>, clientId: V<string|null>, scopes: V<string>, label: V<string>, autoCreate: V<bool>, secretSet, secretFromEnvironment, callbackUrl, linkedUsers }, keysInDataDir, warnings: [string] }`.
- `PUT /auth/settings` takes `{ currentPassword?, passwordEnabled?, oidc?: { issuer?, clientId?, clientSecret?, scopes?, label?, autoCreate? } }`. A missing field is left alone; `null` or an empty string clears the app's value so the default applies. 200 returns the GET shape; 400 a bad value or a failed discovery check; 403 a fresh sign-in is needed, with `freshSignIn: "password" | "oidc"` in the problem body; 409 the field is set by the environment or a no-lock-out rule refused it; 429 throttled or busy.
- `POST /auth/settings/test` with `{ issuer }` returns 200 `{ ok, detail }` with a fixed `detail`, or 429 without making any request once the instance has made 10 test calls in 15 minutes (`ProbeThrottle`, 4.1d).
- `GET /auth/settings` adds the plain-HTTP warning of 4.1d to `warnings` when the request is plain HTTP and not to a loopback host.
- `GET /auth/oidc/reauth/start?returnUrl=` redirects to the provider with `max_age=0`; 404 if single sign-on is not set up, 409 if the user has no link under the current issuer.
- `POST /auth/oidc/unlink` with `{ currentPassword? }` returns 204 and ends the user's other sessions.
- The provider returns the browser to `/signin-oidc` with a GET (`response_mode=query`), so the session cookie is present for link mode.
- A refused sign-in goes to `/login?error=<code>`; a refused link or re-authentication goes back to `returnUrl` with `error=<code>`. Codes: `oidc_no_account`, `oidc_disabled`, `oidc_failed`, `oidc_setup_required`, `oidc_settings_changed`, `oidc_link_in_use`, `oidc_session_mismatch`, `oidc_reauth_mismatch`, `oidc_reauth_not_fresh`, `oidc_needs_https` (4.1d; also the `code` of the 409 from the two JSON starts).

**Changing the issuer** does not delete existing links, but they stop matching. Before saving, the page says how many users are linked. On saving, the sessions of users whose only way in was the old link are ended.

### 4.1b People, invites and your own account

Owner, 30 November 2026: Settings becomes a page with three sections (Budget, People, Single sign-on); "My sign-in" folds into People; people are a table with columns and a side panel; a person is added by an invite link. `mockups/settings.html` is the design reference for layout; where it and this section differ (noted under Web client), this section wins. This section adds to 4.1 and 4.1a; nothing in them is relaxed. Reviewed before building; the review's findings are written into the rules below.

**Data.**

| Entity | Fields |
|---|---|
| `User` (added) | LastSignedInAt? (UTC) |
| `Invite` | Id, DisplayName, IsAdmin, TokenHash (unique, concurrency token), ExpiresAt (concurrency token), CreatedAt, CreatedByUserId |

- An invite is not a user. No `User` row exists until the invite is accepted, so an unaccepted invite can never sign in, hold a session or be linked.
- The token is 32 random bytes from the system's cryptographic generator, given to the admin once as base64url. Only its SHA-256 hash is stored. The token is never logged and is never returned again, so a lost link is replaced, not shown.
- An invite lasts 7 days from creation or renewal. An expired invite stays listed (so the admin sees it lapsed) until cancelled or renewed; it can never be accepted, but it can be renewed.
- Every date here comes from the injected `TimeProvider`. Expiry is compared in memory after the row is loaded, the invite list is sorted in memory, and no `DateTimeOffset` is compared or sorted in SQL (sqlite cannot).
- `LastSignedInAt` is set when a new session is issued by: first-run set-up, a password sign-in, a single-sign-on sign-in, and accepting an invite. It is set only by `SessionStore.Start` (4.1d), which those four call before their one save and which also stores the `Session` row, to the same value as the row's `CreatedAt`. It is not changed by a link, a re-authentication, an unlink, or a password change that re-issues the current session: a re-issue keeps the session and calls nothing that sets it. A refused sign-in (a disabled user) does not set it. For a password sign-in it rides on the save that already stores a re-hash.

**Endpoints.**

| Method and path | Body | Returns |
|---|---|---|
| GET `/users` (admin) | | each user gains `lastSignedInAt` (null if never) |
| GET `/auth/me` | | gains `lastSignedInAt` |
| PATCH `/auth/me` | `{ displayName?, password?, currentPassword? }` | the same shape as GET `/auth/me` |
| GET `/users/invites` (admin) | | `[{ id, displayName, isAdmin, expiresAt, createdAt, isExpired }]`, newest first |
| POST `/users/invites` (admin) | `{ displayName, isAdmin, currentPassword? }` | 201 `{ invite, token }` |
| POST `/users/invites/{id}/renew` (admin) | `{ currentPassword? }` | 200 `{ invite, token }`: a new token and a new 7 days; the old token stops working |
| DELETE `/users/invites/{id}` (admin) | | 204 |
| POST `/auth/invites/lookup` (anonymous) | `{ token }` | `{ displayName, suggestedUsername, passwordEnabled, oidcEnabled, oidcLabel }` |
| POST `/auth/invites/accept` (anonymous) | `{ token, username, displayName?, password }` | 204, signed in |
| POST `/auth/invites/oidc/start` (anonymous) | `{ token, username, displayName? }` | `{ url }` for the browser to go to |

`invite` is `{ id, displayName, isAdmin, expiresAt, createdAt, isExpired }`. Status codes not stated below: an unknown invite id on renew or delete is 404; an invalid `displayName` or `username` is 400 with the validator's message; `oidc/start` is 502 when the provider cannot be used, as `link/start` is.

**Rules.**

- **The token never travels in a URL the server sees.** The link the admin copies is `<site>/join#<token>`: the part after `#` is not sent to the server or a reverse proxy, so it does not reach access logs. No endpoint takes a token in its path or query string. The three anonymous endpoints are POST so a link-preview robot that fetches the address can neither probe nor consume an invite.
- **Creating or renewing an invite needs a fresh sign-in** (`FreshSignIn.RequireAsync`, as creating a user does): it is a new way in, and may be a new administrator. Cancelling does not; it only takes away. The existing `POST /users` with a temporary password stays.
- **Details settled while building.** Renewing an invite makes the admin who renewed it its creator, since they hold the only live link. `PATCH /auth/me` ends other sessions only when the password changed. `oidc/start` checks the invite before it says single sign-on is not set up, so a bad token always gets the one 404, and refuses a username already in use (409) before the round trip as well as after. A token longer than 200 characters is refused unhashed. The invite throttle allows 5 invalid tokens per address in 15 minutes. After a successful `Join` the browser lands on `/join` signed in, and the page sends it on to `/budget`. The new codes `invite_invalid` and `invite_username_taken` join the list in 4.1a.
- **An invite is only as good as the admin who made it.** Accepting, by password or by `Join`, checks in the same unit of work that the user `CreatedByUserId` still exists, is an administrator and is not disabled; otherwise the invite answers as an invalid one. Demoting or disabling an administrator (`PATCH /users/{id}`) deletes every invite they created in the same `SaveChanges`, which also raises the administrator roster's revision (`AdminRosterGuard.HoldAsync`, 4.1d). So a link kept by someone who has since lost their rights is dead both ways.
- **One refusal for every bad token.** Unknown, expired, already used, cancelled, and made by someone no longer an enabled administrator all answer 404 with the same title and detail ("This invite link is not valid. Ask for a new one."), from `lookup`, `accept` and `oidc/start` alike, so nothing tells a guesser which case it was. Tokens are found by hash lookup; no secret is compared in a timing-sensitive way. `lookup` therefore names nobody: the page does not say who sent the invite.
- **Rate limit, apart from sign-in.** The three anonymous endpoints reserve an attempt before doing any work, in a throttle of their own (a second instance of the `LoginThrottle` logic, registered as its own service) keyed on the client address only (`ClientAddress.Of`). It shares no counter with password sign-in or fresh sign-in, so invite traffic can never lock anyone out of signing in, and its key can never collide with a username. A valid token releases the reservation; an invalid one keeps it. A limited request is 429 with the sign-in wording. A 256-bit token cannot be guessed, so this limit is there to bound load.
- **A signed-in browser must sign out first.** `accept` and `oidc/start` answer 409 ("Sign out first, then open the invite link again.") when the request carries a valid session, so an invite never quietly replaces a session. `lookup` still answers, so the page can say so. A stale or invalid cookie counts as not signed in.
- **Username and name.** The invited person chooses a username; `suggestedUsername` is `UsernameRules.Sanitise(displayName)` with `-2`, `-3` appended until free, or `user` if nothing survives. `username` is required on `accept` and `oidc/start` and is checked with `UsernameRules.ValidateUsername`. `displayName`, if sent, replaces the invite's and is checked with `UsernameRules.ValidateDisplayName`. A username already in use is 409 and the invite is not consumed.
- **Order of work on `accept`:** reserve the attempt; refuse a signed-in browser; find the invite by hash and check it (expiry, creator); validate the username, name and password; refuse if password sign-in is off (400); hash the password through `PasswordHashingGate.TryRunAsync` (a busy gate releases the reservation and answers 429, consuming nothing); then the transaction. An invalid token never costs a hash.
- **Accepting is one `SaveChanges` that consumes the invite.** The tracked `Invite` is removed and the `User` added in the same `SaveChanges`. `TokenHash` and `ExpiresAt` are concurrency tokens, so the delete is issued with them in its `WHERE` and a row count of zero throws `DbUpdateConcurrencyException`, rolling the insert back: two requests racing on one link, or an accept racing a renew or a cancel, create at most one user and never an account from a dead link. `ExecuteDelete` is not used. Mapping: `DbUpdateConcurrencyException` is the one 404 (or `invite_invalid` on a round trip); any other `DbUpdateException` clears the change tracker and looks again, answering 409 username in use (`invite_username_taken`) if the username is now taken, or `oidc_link_in_use` if the identity is now held, and in both of those the invite is still there to use. Renew and cancel map a concurrency failure to 404, never 500.
- **The new user** has the chosen username, the name, the invite's `IsAdmin`, `LastSignedInAt` now, and is signed in. One service creates accounts for both invite paths (password and `Join`), owning the username check, the creator check, the failure mapping and the call to `SessionStore.Start` (which stores the session and sets `LastSignedInAt`, 4.1d) in the same save, so the two paths cannot drift apart.
- **Accepting with single sign-on** is a fourth round-trip mode, `Join`, beside `SignIn`, `Link` and `Reauth` (4.1a):
  - `oidc/start` is refused 404 (not set up) unless single sign-on is enabled. After the reservation, the signed-in check and the invite check, it validates the username and name, then starts a round trip with `max_age=0` whose protected state carries the mode, the settings version, the invite id, the token hash, the username and the name. It returns the provider address as `{ url }`, with return address `/join`.
  - On return the handler checks, in this order and before creating anything: the state's settings version is current (else `oidc_settings_changed`); the browser carries no valid session (else `oidc_session_mismatch`, and that session is left as it was); the identity's issuer equals the configured issuer and the token passed validation (else `oidc_failed`); no user, enabled or disabled, already has this (issuer, subject) (else `oidc_link_in_use`: someone who already has an account signs in normally and must not consume an invite, and a disabled person cannot come back by invite); the invite with that id and token hash still exists, has not expired and its creator is still an enabled administrator (else `invite_invalid`); the username is still free (else `invite_username_taken`).
  - Then, in the one `SaveChanges` above, the invite is consumed and the user created with that identity as its link, and signed in. `Join` never looks a user up from a username or email, never links an identity to an existing user, and ignores `autoCreate` (the invite is the permission).
  - Refusals redirect to `/join?error=<code>` with a fixed code, never by throwing. `invite_invalid` and `invite_username_taken` are new codes, added to `OidcRefusal`, to the code mapping in `OidcSetup` and to the list in 4.1a; only known codes get words on the page.
  - **The client stores nothing across the round trip.** The protected state already holds what the server needs. After a refusal the page says to open the invite link again; every refusal except a dead invite leaves the invite usable.
- **Set-up comes first.** While the first account has not been created (4.1), `POST /users/invites` cannot be reached (there is no admin) and the three anonymous endpoints answer the 404 above.
- **Changing an issuer** (4.1a) does not touch invites. An invite accepted by single sign-on afterwards links under the new issuer.
- **Your own account, `PATCH /auth/me`.** Any signed-in user may change their own `displayName` (validated as elsewhere; no fresh sign-in, it grants nothing). Setting or changing their own `password` needs a fresh sign-in exactly as an admin setting one does: `currentPassword` when they have a usable password, otherwise a single-sign-on re-authentication in the last five minutes. It is refused 409 while password sign-in is off. The request is all or nothing: if it carries a password and the proof fails, the name is not changed either. A `password` that is null or absent means no change; an empty or invalid one is 400; nothing sent here can clear a password. On success the user's other sessions end (`User.EndAllSessions`) and this session is re-issued. Nothing else can be changed through this endpoint: not the username, not `isAdmin`, not `isDisabled`; unknown fields are ignored.
- **Nothing here is logged beyond the type of an exception.** In particular not the token, its hash, or the chosen username on a failed attempt.
- **House-keeping.** Creating or renewing an invite also removes, in the same `SaveChanges`, invites more than 30 days past their expiry (loaded and compared in memory). Reading the list writes nothing. No background job.

**Web client.**

- Routes: `/settings` (signed in; sections chosen by `?section=budget|people|sso`, default `budget`; `sso` is for an administrator only and falls back to `budget`) and `/join` (anonymous, like `/login`; shows the sign-in card from the mock-up). The Settings item in the top bar is a link to `/settings`; the modal goes. Round trips that used to return to `/budget?settings=...` return to `/settings?section=...`.
- `/join` reads the token from the fragment once, then removes it from the address with `history.replaceState` before making any request, so it does not stay in browser history. The token is held in memory only. A signed-in visitor is told to sign out first. After a successful `accept` or a `Join` round trip the page goes on to `/budget`. `/join?error=<code>` shows the words for that code and says to open the invite link again.
- People is a table (Name with username, Role, Password, Single sign-on, Last signed in, Status) with the selected person in a panel on the right; invited people are rows in the same table. A member sees only their own panel, headed "Your account".
- Where the mock-up differs and this section wins: the invite link is `/join#<token>`, not a path; the link and its Copy button appear only straight after creating or renewing, and an invited row offers "Make a new link" and "Cancel invite" (no "copy it again later"); the landing page does not name who sent the invite and its dead-link page is generic; the landing page always has a username field, filled with `suggestedUsername`, and a name field filled with the invite's name, whichever way the person signs in.
- "Last signed in" is the start of the person's latest session, and a session slides over 30 days of use up to 90 days in all (4.1d), so the column heading has the hint "when they last signed in, not when they last used it".
- Single sign-on is the four guided steps of the mock-up over the existing 4.1a endpoints; no server change.
- The rules of section 5 hold: a refused request shows the server's `detail`; the client keeps no password or client secret outside the form and empties the field after every request; a request refused for want of a fresh sign-in is held in memory only and resent through `useFreshSignIn`. The invite token is held the same way and is never written to any browser storage.
- Dates in "Last signed in" are formatted on the client from the server's UTC value; the client works out nothing else.

**Tests required (API).** Each named for its rule: the same 404 for unknown, expired, used and cancelled tokens; an invite from an administrator later demoted or disabled cannot be accepted, and demoting or disabling deletes their invites; two concurrent accepts create one user; an accept that loses the username to another request leaves the invite usable; renew racing accept never yields an account from the old token; an invite cannot be created or renewed without a fresh sign-in, with a stolen-cookie case (no password, no re-authentication); a renewed invite's old token fails; an expired invite can be renewed and not accepted (run on sqlite and Postgres alike); accepting with a password while password sign-in is off is refused; a taken username does not consume the invite; an invalid token never runs a password hash; `accept` and `oidc/start` refuse a signed-in browser; the `Join` round trip creates and links the user, refuses an identity that already has an account (enabled and disabled), returns `invite_username_taken` with the invite intact, refuses when settings changed mid-trip, refuses when the invite was cancelled mid-trip, and refuses when a user is signed in in that browser; `Join` works with `autoCreate` off; the anonymous endpoints are rate limited by reservation in their own throttle, and exhausting it does not limit password sign-in; the token and its hash never appear in captured logs; `PATCH /auth/me` changes only the caller, needs a fresh sign-in for a password, is all or nothing, cannot clear a password, ends other sessions, and cannot change role or username; `lastSignedInAt` moves on each of the four sign-ins and not on a link, a re-authentication, a password change or a refused sign-in; `MigrationTests` passes with the new migration.

### 4.1c An icon for the single sign-on button

Owner, 30 November 2026: "would be cool to be able to add an icon for the SSO too, so I could put the Pocket ID icon on the sign-in page". The icon is whatever image the administrator uploads; no provider is named or special-cased (section 12 of the brief).

**Data.** `StoredImage`: Key (unique, here always `oidc-icon`), ContentType, Bytes, Sha256 (hex), UpdatedAt (from `TimeProvider`). One row at most per key.

**Endpoints.**

| Method and path | Body | Returns |
|---|---|---|
| PUT `/auth/settings/icon` (admin) | the image file as the raw request body | the sign-in settings, as GET `/auth/settings` |
| DELETE `/auth/settings/icon` (admin) | | the sign-in settings; 200 whether or not there was an icon |
| GET `/auth/oidc/icon` (anonymous) | | the image; 404 when there is none |
| GET `/auth/config` | | gains `oidcIconUrl`: `/api/auth/oidc/icon?v=<first 12 hex of Sha256>` or null |
| GET `/auth/settings` (admin) | | gains `iconUrl`, the same value |
| POST `/auth/invites/lookup` | | gains `oidcIconUrl`, the same value |

**Rules.**

- **Kinds and size.** PNG, JPEG, WebP and SVG, at most 64 KB. The server reads at most 64 KB plus one byte and answers 413 if there is more; it never buffers an unbounded body. The kind is decided from the bytes alone (PNG, JPEG and WebP by their signatures; SVG is UTF-8 text, with an optional byte-order mark, XML declaration, comments and doctype, whose first element is `svg`), and the stored `ContentType` comes from that, never from the request's `Content-Type` header or a file name. Anything else is 400 with the list of kinds.
- **An uploaded image is never trusted as a page.** It is only ever shown through an `img` element, where a browser runs no script. Opened directly it is still inert: every response from GET `/auth/oidc/icon` carries `X-Content-Type-Options: nosniff` and `Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; sandbox`, the stored content type, and `Content-Disposition: inline; filename="icon"`. The bytes are served as stored; the server does not parse, resize or rewrite the image.
- **Caching.** The address carries the hash, so the response is `Cache-Control: public, max-age=31536000, immutable`; a new upload has a new address. A request whose `v` does not match the stored hash still gets the current image, with `Cache-Control: no-cache`.
- **Who.** Uploading and removing are for an administrator. They need no fresh sign-in: like the button label they are cosmetic and grant nothing. The icon is shown whether or not single sign-on is switched on yet, so it can be set during set-up; the sign-in page shows it only on the single sign-on button.
- **Replacing** updates the one row in a single `SaveChanges`. Changing the issuer or turning single sign-on off does not remove the icon.
- **Logging.** Nothing about the image is logged beyond its kind and size.

**Web client.** The single sign-on button on `/login`, on `/join` and on Connect in Settings shows the icon (20 px, `alt=""`, since the label beside it already names the button) before its label; with no icon the button is as it was. In Settings, step 1 and the summary of Single sign-on have "Button icon": a file picker limited to those kinds, a preview on a button like the real one, and Remove. The client checks nothing beyond offering those kinds; a refused upload shows the server's `detail`.

**Tests required (API).** Each kind is accepted and served back byte for byte with its own content type; a file with a wrong extension or header is typed by its bytes; a text file, an HTML file and an SVG whose root is not `svg` are refused; one byte over the limit is 413; the icon response carries the three headers; a member cannot upload or remove; the anonymous GET needs no session and is 404 with no icon; `oidcIconUrl` changes when the image changes and is null after removal; replacing leaves one row.

### 4.1d Sign-in hardening before internet exposure

Owner, 1 December 2026: the sign-in follow-ups in `TODO.md` are closed before the app is reachable from the internet, with the defaults recorded under "Decisions" below. This section adds to 4.1 to 4.1c; where it changes a rule stated there, that section has been edited to match and points here. No identity provider is named or special-cased anywhere in this work.

**Data.**

| Entity | Fields |
|---|---|
| `Session` (table `Sessions`) | Id (Guid), UserId (foreign key to `Users`, cascade delete, indexed), CreatedAt (UTC) |
| `AdminRoster` (table `AdminRoster`) | Id (int, always 1), Revision (int, concurrency token). Exactly one row, seeded with `Id = 1, Revision = 0` |

- Neither is budget data: no `BudgetId`, no current-budget filter, nothing for `BudgetRemoval`, `IsolationSweepTests` or the budget deletion test. `AdminRoster` is the one entity whose id is not a `Guid`, because there is only ever one row.
- One migration, `SessionsAndAdminRoster`: the two tables and the seed row. No existing table changes. It is built first and on its own (see "Build order"); `MigrationTests` and the Postgres migration test cover it.
- `Session.CreatedAt` comes from the injected `TimeProvider`, cut to whole microseconds where it is made (`Timestamps.ToMicroseconds`), and is compared in memory only, never in SQL (sqlite cannot).

#### Server-side sessions

**The exposure.** Today a session is only the encrypted cookie plus the user's session stamp. Signing out clears the browser's copy, but a copied cookie keeps working, and because expiry slides with no absolute limit it works for as long as someone keeps using it.

**The rule.** A session works only while its `Session` row exists, its user's session stamp matches and the user is enabled. Signing out deletes the row. The session stamp stays the "end every session" switch (`User.EndAllSessions()`, unchanged, called in the same save as the credential change it goes with); the row is the "end this one session" switch.

- **The ticket.** `AuthPrincipal.Create` gains the session id: the principal carries one new claim, `session_id` (the `Session.Id`), beside the existing `session_stamp` and, after a re-authentication, `reauth_at`. Nothing else is added to the cookie.
- **Checking a session.** `CookieSetup.ValidateSessionAsync` reads `session_id`, the user id and the stamp from the principal. A principal with no `session_id`, or one whose value does not parse as a `Guid`, is rejected without a query. Otherwise it makes one query: the `Session` row with that id joined to its `User`, with no tracking. It rejects (and clears the cookie, as today) unless the row exists, belongs to that user, the user is not disabled, the ticket's stamp equals `User.SessionStamp` ordinally, and the time now minus `Session.CreatedAt` is less than `SessionRules.MaxAge` (90 days), compared in memory. The principal it puts back carries `session_id` and `reauth_at` from the old one, so a sliding renewal of the cookie keeps both. A refused session is not logged as an event; the request line of 6.1 already records the 401.
- **Lifetimes.** The cookie still slides over 30 days (`CookieSetup.Lifetime`); a session also ends 90 days after its `CreatedAt` however much it is used (`SessionRules.MaxAge`). A person signs in again at most once every 90 days.
- **Starting a session.** Every new session goes through `SessionStore.Start(db, user, now)`, called before the one `SaveChanges` that path already makes. It adds the `Session` row (a new id, `UserId = user.Id`, `CreatedAt = now` cut to microseconds) and sets `User.LastSignedInAt` to the same value, and returns the session id for the ticket. It is the only code that adds a `Session` row and the only code that sets `LastSignedInAt`. The call sites:
  - first-run set-up (`POST /auth/setup`), before `FirstUserSetup.TryCreateFirstAdminAsync`;
  - password sign-in (`POST /auth/login`), before the save that already stores the sign-in time and any re-hash;
  - single-sign-on sign-in (`OidcAccountService.ResolveAsync`) on each path that succeeds: an existing user, the first admin, and an automatically created user;
  - accepting an invite, by password and by `Join` (`InviteService.CreateAccountAsync`, so both paths share it).
  Where a path clears the change tracker and tries again with another user object (the first admin losing to another set-up, then falling through to automatic creation; automatic creation losing to the same identity signing in at once), `Start` is called again for the user object that is finally saved; a cleared row is never saved. The results these services return (`OidcSignInResult`, `InviteAccountResult`) carry the session id, and the endpoint or the single-sign-on handler puts it in the ticket. A refused sign-in (a disabled user, a refusal code) calls nothing and stores nothing. A sign-in made in a browser that already holds a session replaces its cookie but does not remove the old row; that session lasts like any other the person has stopped using (its cookie's 30 days, the 90-day cap, pruning beyond the newest 20, or Sign out everywhere).
- **Re-issuing a session** writes a new ticket for the same session with the user's new stamp: the same `session_id` and no new row. It happens after the browser's own user changed their stamp: their own password change (`PATCH /auth/me`), an admin setting their own password (`PATCH /users/{id}` on themselves), unlinking (`POST /auth/oidc/unlink`), linking and re-authentication. Endpoint code (own password change, an admin's own password, unlink) does it through `AuthEndpoints.ReissueAsync(http, user)`, which takes `session_id` from the current principal and does nothing when there is none (the test sign-in scheme). Linking and re-authentication do not use `ReissueAsync`: they finish inside the single-sign-on callback, where the handler writes the cookie from `context.Principal`. The rule there: the callback builds that principal with `AuthPrincipal.Create` and the `session_id` of the browser's current cookie session (the one it already authenticates to check the round trip belongs to it), and for re-authentication with the new `reauth_at`. It never starts a session and never adds a row. A re-issue never adds a row and never moves `LastSignedInAt`. `ReissueAsync` does not carry `reauth_at` over, as today.
- **Removing the person's other rows after a re-issue.** A path that calls `EndAllSessions()` and then re-issues this session (own password change, an admin's own password, unlink, link) has ended every other session by the stamp. After its save and the re-issue, it also removes the person's other `Session` rows, every row of that user except the one in the re-issued ticket, through `SessionStore.RemoveAsync` (below). The ids of those rows are read before the save that changes the stamp, so a session that a concurrent sign-in starts after that save (which carries the new stamp and is live) is never removed. A failure there is logged as an event and never fails the request: the stamp has already ended those sessions. For linking this runs in the callback after the service's save. A path that ends sessions without re-issuing (an admin resetting someone else's password, disabling, the recovery file, an issuer change) leaves the dead rows to pruning.
- **`SessionStore.RemoveAsync(ids)`** is the one way rows are removed outside sign-out: it creates its own service scope and `AppDbContext`, attaches a stub `Session` with only the id for each, marks it deleted and saves with no explicit transaction. A row already gone is tolerated: on a `DbUpdateConcurrencyException` the entries it names are detached and the save is tried again with the rest, at most 5 times; a conflict that remains after that is swallowed and logged as an event (`AppEvents`, ids and counts only). Any other exception except cancellation is caught and logged as an event with its type name only. It never throws to its caller.
- **Who reads `session_id`.** Only cookie validation, the two sign-out endpoints, re-issuing (including the link and re-authentication callbacks) and pruning (which reads it from the signed-in principal). The test sign-in scheme has no session row and no `session_id`; nothing else depends on one, so tests under that scheme behave as before. Fresh sign-in (`FreshSignIn.RequireAsync`) is unchanged.
- **A sign-in that overlaps a password reset or a disable does not survive it.** The ticket carries the stamp the sign-in read. `User` has no concurrency token, so the sign-in's save still succeeds (it writes only `LastSignedInAt` and its own row), but the cookie carries the old stamp and is refused on its first use.
- **Signing out, `POST /auth/logout`.** Stays anonymous and always answers 204. If the request's principal carries a `session_id`, the row with that id and the principal's user id is loaded tracked and removed, in one `SaveChanges`; a `DbUpdateConcurrencyException` means another request removed it first, and is ignored after clearing the change tracker. Then the cookie is cleared. A cookie that failed validation has already been turned away, so there is nothing to remove and only the cookie is cleared.
- **Signing out everywhere, `POST /auth/logout/everywhere`.** Needs a signed-in user (401 otherwise). The stamp change and a row delete are never in one save. First it loads the user tracked and reads the ids of that user's `Session` rows, then calls `EndAllSessions()` and saves that alone: the stamp is what ends every session, and a save that touches only the user row cannot fail on a session row another request removed. Then it removes the rows with the ids it read through `SessionStore.RemoveAsync`; the ids are read before the stamp save, so a session a concurrent sign-in starts after it (live, with the new stamp) is kept. Then it clears the cookie, logs the event `SignedOutEverywhere` (user id and the number of rows removed) and answers 204. No fresh sign-in: it only takes away. This is one of the named exceptions to "one `SaveChanges` per write" (see `AGENTS.md`).
- **Pruning.** `SessionStore.PruneAsync` runs from the cookie scheme's signed-in event (`CookieAuthenticationEvents.OnSignedIn`), so after every new or re-issued session, single sign-on included. It creates its own service scope and its own `AppDbContext` (never the request's) and reads, with no tracking, only `Id`, `UserId` and `CreatedAt` of every `Session` row, whoever it belongs to. In memory it picks two sets: every row, anyone's, whose age is `SessionRules.MaxAge` or more (so rows of people who never sign in again do not stay for ever); and, of the signed-in user's other rows sorted newest first (`CreatedAt` descending, then `Id`), those beyond the newest 19, so the person keeps at most 20 (`SessionRules.MaxPerUser`) counting the session in the signed-in principal. That session is never removed by pruning and is never counted out by older or dead rows. It removes the chosen ids through `SessionStore.RemoveAsync`, so a row already gone is tolerated and nothing fails the sign-in. No background job.
- **On upgrade** every existing cookie lacks `session_id`, so everyone is signed out once. `docs/DEPLOY.md` says so.
- **Rejected.** Signing out by calling `EndAllSessions()` (it would sign the person out on every device); the framework's server-side ticket store (it writes on every sliding renewal); a last-seen column (a write on the read path of every request).

#### Sign-in keys at rest

The data-protection keys are not encrypted at rest. In one container the key that would decrypt them would sit beside them, and with server-side sessions the keys alone no longer forge a working session: a forged ticket also needs a live `Session` row id and the user's current stamp. Instead the files are made readable by the app's own user only.

- On a system that is not Windows, `DataProtectionSetup` sets the keys directory (`{DATA_DIR}/keys`) to mode 0700 and every regular file directly in it to 0600 at start-up, after the existing write check. Only regular files under `{DATA_DIR}/keys` are touched: never a symbolic link, a subdirectory, anything it points to, or anything elsewhere in `DATA_DIR`.
- Key storage goes through a thin `IXmlRepository` wrapper around `FileSystemXmlRepository` that, after each stored key, sets every regular file in the keys directory to 0600 again. The directory mode is what keeps others out in the moment before that; the file modes are a second fence.
- If a mode cannot be set, or a group or other bit is still set afterwards, a warning event (`AppEvents`) says the sign-in keys can be read by other users of the system and names the keys directory (already in the start-up summary). It never stops start-up.
- `KeyStorageState` records the result (owner-only, not owner-only, or not checked on Windows), and the existing `StartupSummary` "Data directory" line carries it as one more value.
- The `Dockerfile` adds `chmod 700 /config` where it creates the folder. (A mounted volume brings its own mode, so `docs/DEPLOY.md` tells the owner to set the host folder to 0700 as well.)
- `docs/DEPLOY.md` says the config folder is a secret, and that a copy of it together with a database dump gives full access to the instance.

#### Trusting a proxy (`TRUSTED_PROXIES`)

- **The default is not narrowed.** Unset, `TRUSTED_PROXIES` believes loopback and the private ranges as today (`127.0.0.0/8`, `::1/128`, `10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`) and adds the IPv6 unique local range `fc00::/7`. Narrowing it to loopback would break single sign-on (the app would see plain HTTP) and collapse every throttle onto the proxy's one address for anyone behind the owner's proxy.
- **Resolved at start-up.** The forwarded-headers options are built while the app starts (in `SignInStartup`), so a malformed value stops start-up. A value that is set but yields no entries at all (for example `,`) is malformed too: an empty trust list makes the framework's forwarded-headers middleware believe every address. Because an exception's message never reaches the log (6.1), a fixed Error event naming `TRUSTED_PROXIES` ("TRUSTED_PROXIES has an entry that is neither an address nor a CIDR range; start-up stopped") is written before the throw; the bad entry itself is not logged. (Today the options are built on the first request, and a bad value throws on every request.)
- **Said at start-up.** The existing `StartupSummary` gains a "Trusted proxies" line listing the believed networks and whether they came from the setting or the default. When `TRUSTED_PROXIES` is unset, a Warning line beside it says: "TRUSTED_PROXIES is not set, so any private address is believed; set TRUSTED_PROXIES to your proxy's fixed address."
- **Untrusted forwarding is logged.** A small middleware runs immediately before the forwarded-headers middleware (both added by `ForwardedHeadersStartupFilter`, not in `Program.cs`). When a request carries `X-Forwarded-For`, `X-Forwarded-Proto` or `X-Forwarded-Host` from a remote address that is not trusted, it logs the Warning event `ForwardedHeadersIgnored` (in `AppEvents`) with that remote address only, once per distinct address, for at most 20 distinct addresses per run; after that it logs nothing more. Trust is judged exactly as the framework's forwarded-headers middleware judges it: against the resolved `KnownProxies` and `KnownNetworks`, with an IPv4-mapped IPv6 address folded to its IPv4 form before the test (and the folded form is what is logged and counted). A request with no remote address is not logged. Header values are never logged. It changes nothing about the request: the forwarded-headers middleware already ignores those headers.
- **Name the proxy's fixed address, not a whole Docker network.** Traffic to the published LAN port can arrive from the Docker network's gateway address, so a value covering the whole network would also believe forwarded headers from anyone on the LAN. The proxy container gets a fixed address and `TRUSTED_PROXIES` names that address.
- **The compose example** (`deploy/compose.traefik.yml`) sets `TRUSTED_PROXIES` explicitly from a stack variable (`DOSH_TRUSTED_PROXIES`), with a comment saying it is the proxy's fixed address, not the network. This is an implementer task in the same change.
- **Behind a content delivery network**, unless both the proxy and `TRUSTED_PROXIES` trust the network's published ranges, every limit sees the network's addresses rather than the visitors'. `docs/DEPLOY.md` says so.

#### The Secure flag (decision)

The cookie stays Secure when the request is HTTPS (`CookieSecurePolicy.SameAsRequest`), not always. Forcing it would break password sign-in on the plain-HTTP LAN port, which is the way in when the proxy is down. The danger, a proxy that is not trusted so the app thinks every request is plain HTTP, is made loud instead: the untrusted-forwarding log above, and the HTTPS check on single sign-on below.

#### The issuer test call

`POST /auth/settings/test` gets its own limit, `ProbeThrottle`: its own singleton with its own counter (never `LoginThrottle` or `InviteThrottle`), one instance-wide key, 10 calls per 15 minutes in a fixed window. The call is reserved before any outbound request and never given back, whatever the result; past the limit it answers 429 "Too many provider tests. Wait a few minutes and try again." and makes no request. Exhausting it limits nothing else. The discovery check inside `PUT /auth/settings` is not counted: every save that runs it already needs a fresh sign-in.

#### Start-up with no way to sign in

Start-up fails when the effective settings have password sign-in off and single sign-on not enabled. `SignInStartup` checks it after applying the recovery file and reloading the settings. Because an exception's message never reaches the log (6.1), it first writes a fixed Error event naming the setting, "No way to sign in: password sign-in is off and single sign-on is not set up. Set AUTH_PASSWORD_ENABLED=true, or finish setting up single sign-on, and restart.", then throws. An applied recovery file turns password sign-in on before the check, so it still starts.

Single sign-on counts as available when the issuer and client id are set (`SignInSnapshot.OidcEnabled`), even if a stored client secret cannot be decrypted: refusing then would turn a lost key folder into an outage. Instead `StartupSummary` writes a Warning line saying the stored client secret cannot be read and must be entered again.

The two existing tests that start a host with password sign-in off and no single sign-on (`tests/Api.Tests/Auth/PasswordSignInTests.cs` line 196 and `tests/Api.Tests/Auth/SetupTests.cs` line 71) gain single-sign-on settings (`OIDC_ISSUER` and `OIDC_CLIENT_ID`), so they keep testing what they test.

#### The last administrator

Two administrators demoting or disabling each other at the same instant can both pass the "another enabled administrator exists" check, leaving none. The `AdminRoster` row serialises those changes.

- **Which requests hold.** Whether a request could take an enabled administrator away is decided from its body alone, never from a user row: a `PATCH /users/{id}` whose body has `isAdmin: false` or `isDisabled: true` holds, whoever the target is and whatever they are now. (Deciding from the target's row would read that row before the hold: a member made an administrator, or a disabled administrator re-enabled, after that read would be taken away unguarded.) A request that only grants (`isAdmin: true`, `isDisabled: false`), renames or sets a password does not hold. Today `PATCH /users/{id}` is the only endpoint that can take an administrator away; any later one follows the same rule.
- **Order.** A holding request calls `AdminRosterGuard.HoldAsync(db)` **before it loads the target user or reads any other user row the decision rests on**. (Cookie validation has already read the acting user's row before the endpoint runs; that read decides only that the request is signed in, not what it changes.) `HoldAsync` loads the roster row, tracked, and raises `Revision` by one in memory. Then the request loads the target, runs the existing last-administrator check, and makes its change; its one save (with the invite clean-up, `InviteService.SaveRemovingInvitesOfAsync`) always writes the roster row, with the revision read at the hold in its `WHERE`, even when the target turned out not to be an enabled administrator. This follows the brief's rule that a writer that decides on an earlier read writes with the `Revision` it read: every read the decision rests on comes after the hold, so any other holding request that committed after the hold has raised the revision and this save fails, and one that committed before the hold is already visible to the reads. Of two holding requests that held the same revision, the second to save fails.
- **A missing roster row fails closed.** If the seeded row is not there, `HoldAsync` throws and nothing is saved; it never creates the row and never carries on without it.
- **The cost, plainly.** Any two demote or disable requests made at the same instant clash, and one gets the 409 below, even when they are about different people and neither is an administrator. With a household's handful of people this is accepted for a check that can never be raced.
- The key is configured `ValueGeneratedNever`, so the seed row's `Id = 1` is stored as given on every provider.
- The loser gets 409, title "Administrators changed", detail "The administrators changed while you were doing that. Nothing was saved; try again." Nothing of its change is saved. `SaveRemovingInvitesAsync` already retries only conflicts on invites, so a conflict that includes the roster reaches the endpoint, which clears the change tracker and answers the 409.
- Nothing else raises `Revision`: not the save override, not granting admin, not re-enabling, not any other change. It is not `IRevisioned`. Granting needs no hold: a grant racing a take-away can only leave more administrators, and a take-away that loaded its target after the hold sees any grant committed before it.

#### The one-time code in proxy access logs (decision)

With the provider returning by GET, the one-time code and state reach the proxy's access log. Left as it is: redeeming the code needs the PKCE verifier and the client secret, and replaying the callback needs the victim's correlation cookies. Form-post callbacks are not adopted. `docs/DEPLOY.md` says to treat the proxy's access logs as sensitive.

#### Fetches from the provider

The single-sign-on handler's back channel (discovery, key set, token endpoint) is an `HttpClient` the app builds itself in `OidcSetup.Configure`, setting `OpenIdConnectOptions.Backchannel` (so the framework does not build its own): on the handler from `OidcHttpHandlerFactory.Create()`, with a 10 second timeout and `MaxResponseContentBufferSize` of 256 KB. A larger response fails the fetch, which fails the round trip with `oidc_failed`. The test call keeps its own 64 KB cap (`OidcDiscoveryProbe.MaxBytes`).

#### A callback during a settings save

A callback that arrives after a settings save has committed but before the new settings are swapped in still passes the in-memory version check. So the callback also reads the settings version from the database: in `OnTokenValidated`, before handing the identity to the service for its mode, it reads the `AuthSettingKeys.SettingsVersion` setting row with no tracking (a missing row is version 0), once per round trip, and refuses with `oidc_settings_changed` unless that number equals both the version in the protected state and the version of the snapshot in use. This replaces the in-memory version check there (which today answers `oidc_failed`); the early check in `OnMessageReceived` stays.

When the database version differs from the snapshot's, the snapshot is stale: perhaps a save committed and its reload failed. So after refusing that round trip, the callback calls `SignInSettingsService.Reload()` and then `OidcSchemeManager.Apply(...)` with the result, as a save does, so the next round trip runs under the settings in force and single sign-on is not left refused until a restart. A failure of that reload is caught and logged as an event with the exception's type name; the refusal stands either way.

#### Single sign-on over plain HTTP

Over plain HTTP the browser drops the Secure correlation cookie and the round trip fails with no useful message. So a round trip is never started on a request the server sees as plain HTTP (`Request.IsHttps` false after forwarded headers), unless the request's host is `localhost` or a loopback address literal. The exemption reads the `Host` header, which a client chooses; that is acceptable because this check is a message, not a guard: a forged `Host` only starts a round trip whose return address names that host, which the provider refuses because it is not the registered callback.

- The words, everywhere: "Single sign-on needs HTTPS. Open this site at its https address; if it is behind a reverse proxy, add the proxy to TRUSTED_PROXIES." The code is `oidc_needs_https`.
- The check sits immediately after each start's existing "single sign-on is not set up" check, so it never costs a password attempt or reveals anything about an invite token.
- GET starts redirect to `OidcSetup.FailureTarget` for their mode with that code. `GET /auth/oidc/start` (sign-in) goes to `/login?error=oidc_needs_https`. `GET /auth/oidc/reauth/start` goes back to its `returnUrl` with `error=oidc_needs_https`, never to `/login`: the person is signed in, and every other refusal of a re-authentication returns there too.
- JSON starts (`POST /auth/oidc/link/start`, `POST /auth/invites/oidc/start`) answer 409 with `code: "oidc_needs_https"` and the words as `detail`. The web client does not branch on it; it shows the detail.
- `GET /auth/settings` adds the same words to `warnings` when the request is plain HTTP and not to a loopback host.
- The code joins the list in 4.1a.

#### Logging

Everything here follows 6.1: no second summary, no exception messages, no header values, no usernames.

- **Start-up summary.** The existing `StartupSummary` carries the new facts: the "Data directory" line gains whether the key files are owner-only (`yes`, `no`, or `not checked` on Windows); a new "Trusted proxies" line lists the believed networks and whether they came from the setting or the default; Warning lines beside it for an unset `TRUSTED_PROXIES` and for a stored client secret that cannot be read.
- **Start-up refusals** (no way to sign in; a malformed `TRUSTED_PROXIES`) are fixed Error events naming the setting, written before the throw, since the exception's message never reaches the log.
- **New events**, each a `[LoggerMessage]` in `AppEvents` carrying ids, counts, a client address or an exception's type name only: `SignedOutEverywhere` (user id, rows removed), `ForwardedHeadersIgnored` (remote address), `KeysNotOwnerOnly` (Warning), `SessionRemovalFailed` (failure type, number of ids; covers pruning, sign out everywhere and removing other rows), `SettingsReloadFailed` (failure type), and `ProviderTestThrottled`. The existing `SignedOut` event stays as it is. A refused session is not an event.
- The test call's existing information line stays.

#### Web client

- `SIGN_IN_ERROR` in `labels.ts` gains `oidc_needs_https` with the words above; the sign-in, join and settings pages already show known codes.
- The person's own account panel in People ("Your account") gets a "Sign out everywhere" control, with the hint "Signs you out on every device, this one included." It posts `/auth/logout/everywhere` and on success does what Sign out does after its request. It is added to `mockups/settings.html` first, then ported. The fixtures answer it with 204 and sign the fixture session out.
- "Last signed in" (4.1b) now notes that a session lasts at most 90 days.

#### Decisions and what is left out

Owner, 1 December 2026, defaults taken: an absolute session lifetime of 90 days; Sign out everywhere is included; the Secure flag is not forced; the published LAN port stays as a fallback, with `TRUSTED_PROXIES` pinned in the compose file; the unset default is not narrowed to loopback now.

Left out on purpose: encrypting the keys at rest; form-post callbacks; a list of a person's devices or sessions; last-seen writes; a global per-username throttle; working out the proxy's subnet automatically; an admin "sign this person out" button (disabling them, or setting their password, already ends every session).

#### Tests required

Written first and watched failing. Races are interleaved by hand, through `TestHost.Interceptors` or a before-callback hook added to `StubProvider` (run when the token endpoint is called, so during the callback), never by timing. Each named for its rule:

- Sessions: a copied cookie stops working once its session signs out, for a password sign-in and a single-sign-on sign-in; signing out one session leaves the person's other sessions signed in; a cookie naming no stored session, carrying no session id, or carrying one that is not a `Guid`, is refused; the upgrade path: a browser holding a cookie made before this change (no `session_id`) is refused and has its cookie cleared, then signs in by password, and separately by single sign-on, and stays signed in on the next requests; a session older than the absolute lifetime is refused (with a fixed `TimeProvider`); each kind of sign-in (set-up, password, single sign-on as an existing user, as the first admin and by automatic creation, invite by password and by `Join`) stores exactly one session and sets `lastSignedInAt`; a link, a re-authentication, a password change and an unlink store none and keep the same session id; a renewed sliding cookie still works and still dies on sign-out; Sign out everywhere ends every session of that person, this one included, and removes their rows; a sign-out of the same session interleaved before Sign out everywhere's save still leaves the person's other session ended; a password change, an admin's own password and an unlink remove the person's other rows and keep this one; a sign-in overlapping a password reset does not survive it; pruning removes the signed-in person's rows beyond 20, and expired rows of every person, including one who never signs in again; pruning never removes the session in the signed-in principal, even with 20 newer rows present; a prune that loses a race to a sign-out (a row already gone) still removes the rest and does not fail the sign-in, and one whose conflicts outlast the retries logs `SessionRemovalFailed` and does not fail it either.
- Administrators: two administrators demoting each other at once leave one administrator and one 409; the same for disable and disable, and for demote and disable. Each pairing is interleaved two ways: the other administrator's whole request runs between the first request's check and its save, and between its hold and its check. The three-request case: A is the only enabled administrator and T a member; R1 `PATCH T {isDisabled: true}` holds and loads T; R2 `PATCH T {isAdmin: true}` commits; R3 `PATCH A {isAdmin: false}` commits; then R1 saves: an enabled administrator must remain (R1 gets the 409). The variant: R1 `PATCH B {isAdmin: false}` where B is a disabled administrator, loaded while disabled; B is re-enabled and A demoted meanwhile; R1's save must leave an enabled administrator. A missing roster row refuses the change and saves nothing. Every case is proven by removing the guard once, and the three-request case also by deciding the hold from the target's row once (it must then fail).
- Settings version: a callback after the version row moved but before the settings were reloaded is refused with `oidc_settings_changed`; the next round trip, with no further change, passes (the refusal reloaded the settings).
- Test call: the test call is limited in its own throttle, and exhausting it does not limit password sign-in.
- Provider fetches: an oversized discovery document fails the round trip.
- Start-up: start-up fails with password sign-in off and single sign-on not set up, writing the fixed Error event, and succeeds when the recovery file is applied; it succeeds with an issuer and client id whose stored secret cannot be read, and the summary warns; a malformed `TRUSTED_PROXIES` fails start-up with its fixed Error event and never logs the entry, proven by removing the start-up resolution once; `TRUSTED_PROXIES=","` (no entries) fails start-up the same way; the default trusts `fd00::1`; forwarded headers from an untrusted address are ignored and logged once, without any header value; an IPv4-mapped form of a trusted IPv4 proxy is trusted and not logged, and an IPv4-mapped untrusted address is logged in its IPv4 form; a 21st distinct untrusted address is not logged (the cap); a request with no remote address is not logged.
- Plain HTTP: a single-sign-on start over plain HTTP on a host that is not loopback is refused with `oidc_needs_https`, for each of the four starts, and a loopback host is exempt; `GET /auth/settings` carries the warning only then.
- Keys: on a system that is not Windows, the keys directory and its regular files are owner-only after start-up, and after a new key is stored, and a symbolic link in it is left alone. These run only on CI (Linux): they are skipped on Windows, where the owner develops, so they are first seen failing on CI.
- Logging: each new event carries no username, header value or exception message (the 6.1 privacy tests cover them).
- `MigrationTests` and the Postgres migration test pass with `SessionsAndAdminRoster`.
- Web: there are words for `oidc_needs_https`; Sign out everywhere posts once and leaves the page signed out.

#### Build order

1. The migration with both entities, first and alone.
2. Server-side sessions: `Session`, `SessionStore`, `SessionRules`, the ticket claim, validation, the call sites, re-issue, both sign-outs and pruning.
3. The administrator roster.
4. The callback's settings check, the test-call throttle and the back channel.
5. Start-up with no way to sign in, the proxy settings and log, the plain-HTTP check, the key modes and the start-up summary.
6. The web words and the Sign out everywhere control, then the deployment notes, the `Dockerfile` and the compose file.

### 4.2 Accounts

| Method and path | Body | Returns |
|---|---|---|
| GET `/accounts` | | `[{ id, name, group, trackingKind, balanceCents, clearedBalanceCents, isClosed, hasTransactions, attentionCount, paymentCategoryId, lastReconciledAt, loan: { rateBasisPoints, repaymentCents, frequency, nextDue, offsetAccountId } \| null }]` |
| POST `/accounts` | `{ name, group, trackingKind?, openingCents, asAt, loan? }` | the account; creates the starting transaction or first valuation, and the payment category for a card or loan |
| PATCH `/accounts/{id}` | `{ name?, group?, trackingKind?, loan?, rateFrom? }` | the account |
| POST `/accounts/{id}/close`, `/reopen` | | the account |
| POST `/accounts/{id}/reconcile` | `{ bankBalanceCents, addBalancingTransaction }` | `{ reconciled, differenceCents, lockedCount }`. If the cleared balance equals the bank balance, every Cleared transaction becomes Reconciled. If not and `addBalancingTransaction` is true, a cleared balancing transaction for the difference is created first. Otherwise nothing changes and the difference is returned. |

`attentionCount` is the number of the account's transactions waiting for approval or with no category in the sense of section 3 (a split counts once, by its parent; a row with both reasons counts once); it is always 0 on a tracking account.

### 4.3 Categories, needs and scheduled items

| Method and path | Body | Returns |
|---|---|---|
| GET `/categories` | | `[{ id, name, sortOrder, categories: [{ id, name, kind, sortOrder, isHidden, need, items: [same shape, no further nesting] }] }]` where `need` is `{ kind: weekly \| monthly, amountCents }`, `{ kind: bill, scheduledItemId }` or null |
| POST `/category-groups`, PATCH `/category-groups/{id}` | `{ name, sortOrder? }` | the group |
| POST `/categories`, PATCH `/categories/{id}`, DELETE `/categories/{id}` | `{ groupId, parentId?, name, sortOrder? }` | the category; delete only when it has no transactions or allocations |
| PUT `/categories/{id}/need` | `{ kind, amountCents }` or `null` | 204 |
| GET `/scheduled-items` | | `[{ id, kind, name, amountCents, categoryId, accountId, startDate, schedule, isActive, nextDue }]` |
| POST `/scheduled-items`, PATCH and DELETE `/scheduled-items/{id}` | the same fields without `nextDue` | the item |

`schedule` is `{ pattern, anchor, everyN, dayOfMonth, secondDayOfMonth, nth, weekday, offsetDays, weekendRule }` with unused fields null.

### 4.4 Transactions

| Method and path | Body | Returns |
|---|---|---|
| GET `/accounts/{id}/transactions?from=&to=&includeReconciled=` | | `{ transactions: [T], expected: [E] }` |
| POST `/transactions` | `{ accountId, date, amountCents, payeeName?, categoryId?, memo?, cleared?, isIncome?, transferAccountId?, splits?: [{ categoryId, amountCents, memo? }] }` | T |
| PATCH `/transactions/{id}` | any of the same fields, or `{ state }`, or `{ unlock: true }` | T |
| DELETE `/transactions/{id}` | | 200 `{ undoStepId }` (4.14); writes an import tombstone if the row was imported |
| POST `/transactions/bulk` | `{ ids, action: clear \| unclear \| setCategory \| delete, categoryId? }` | `{ changed, skippedReconciled, skippedNoCategory }` |
| GET `/payees?query=` | | `[{ id, name, lastCategoryId }]`, prefix match first |

T is `{ id, accountId, date, amountCents, payeeId, payeeName, categoryId, categoryName, memo, state, needsApproval, needsAttention, needsCategory, isIncome, isStartingBalance, transferAccountId, splits: [{ id, categoryId, categoryName, amountCents, memo }], runningBalanceCents }`. The list is in the default order (brief 5.2): uncleared first, then the rest, newest first within each; `runningBalanceCents` follows that order from the bottom up. E, an expected row from a bill or pay, is `{ scheduledItemId, date, name, amountCents, categoryId }` for occurrences from today to 31 days ahead that no real transaction has matched. `needsCategory` is true when the row has no category in the sense of section 3 (a transfer leg counts its other leg's category); `needsAttention` is true when it needs approval or a category, and the account's `attentionCount` (4.2) is the number of its rows with it. Both are always false on a tracking account, and the client takes them as given.

Posting a transaction with a `payeeName` finds or creates the payee and updates its `lastCategoryId`.

### 4.5 Ingest

`POST /ingest/accounts/{id}/transactions` with `{ source, transactions: [{ importId, date, amountCents, payeeName, memo? }] }` returns `{ created, duplicates, results: [{ importId, status: created | duplicate | previouslyDeleted, transactionId }] }`.

Idempotent on (account, importId): posting the same batch twice creates nothing the second time, and an import id that the user has deleted is never created again (`previouslyDeleted`, counted in `duplicates`). A batch is one database transaction: all of it lands or none of it does. Created rows are Uncleared with `NeedsApproval` true, and take the payee's last category if it has one. The caller builds `importId`; the documented form is `{source}:{date}:{amountCents}:{payeeHash}:{occurrenceIndex}` so two identical transactions on one day stay distinct. Every importer and feeder uses this endpoint and nothing else creates transactions from outside the UI.

### 4.6 Budget

`GET /budget/{month}?scale=month&mode=now` returns:

```
{ month, scale, mode, unallocatedCents, incomeCents,
  fundedAhead: { weeks, until },
  weeksInMonth, weekCountWeekday,
  pays: [{ scheduledItemId, name, amountCents, nextDate }],
  comingUp: [{ kind: pay | bill, scheduledItemId, categoryId, name, date, amountCents, overdueCount }],
  groups: [{ id, name, totals: F, categories: [{ id, name, kind, need, dueDate, figures: F, items: [same, no nesting] }] }] }
```

F is `{ neededCents, planCents, allocatedCents, activityCents, availableCents, underfundedCents, fundedWeeks, status: covered | short | overspent }`. `allocatedCents`, `activityCents` and `availableCents` are always the real month figures. `neededCents` is the Now figure and `planCents` the Plan figure, both at the requested scale.

| Method and path | Body | Returns |
|---|---|---|
| PUT `/budget/{month}/categories/{id}` | `{ allocatedCents }` | the month, as GET |
| POST `/budget/{month}/fund-underfunded` | `{ categoryIds? }` | `{ allocatedCents, funded: [{ categoryId, amountCents }], month }` |
| GET `/budget/{month}/runway?scale=` | | `{ periods: [{ start, end, label, payCents, pays: [{ scheduledItemId, name, amountCents }] }], rows: [{ categoryId, isParent, cells: [{ neededCents, funded, hasBill }] }], fundedUntil }` |

Each category has a **priority**: `critical`, `important` (the default) or `flexible` (owner, 30 November 2026: "if you run out, I want it to be Netflix, not the mortgage"). It applies whatever kind of need the category has, is returned on every category in the tree and the budget, and is set with `PATCH /categories/{id}`. A loan's payment category starts at `critical` and its need is the loan's repayment bill (4.9); the owner may replace that with a weekly or monthly need, or lower the priority.

Any endpoint that allocates money checks Unallocated after the change in both the allocated month and today's month; fund underfunded has at most the smaller of the two to give.

Fund underfunded takes leaf categories by priority, critical first, and within a priority in display order, allocating each one's `underfundedCents` until Unallocated reaches zero; the last one funded may be partial. It never takes Unallocated below zero. The response adds `leftShort: [{ categoryId, amountCents }]` for anything it could not fund in full.

**You can only allocate money you have** (owner, 30 November 2026). `PUT /budget/{month}/categories/{id}` refuses an increase (409, saying how much is unallocated) if afterwards Unallocated would be below zero in the month being allocated or in today's month. Money allocated to a later month comes off the earlier month's Unallocated until that later month has income of its own. A decrease is always allowed, even when Unallocated is already negative.

### 4.7 Settings

`GET /settings` and `PUT /settings` with `{ weekCountWeekday }` (default `friday`).

### 4.8 Contract details settled during the build

These came out of implementing wave 1 and are part of the contract.

- Create endpoints return 200 with the created object, except `POST /users` which returns 201. `DELETE /categories/{id}` returns 204. `PUT /settings` returns `{ weekCountWeekday }`.
- `POST /accounts`: `openingCents` defaults to 0 and then no starting transaction is created; `asAt` is required. `loan` is required for a loan created by hand and rejected for anything else; a loan made by an import (4.11) may have no terms until the owner enters them, and `PATCH` accepts adding them. A tracking account always gets a first valuation.
- `PATCH /accounts/{id}`: `loan` replaces all the terms; `offsetAccountId: null` removes the offset; a changed `rateBasisPoints` adds a rate from `rateFrom` (default today). The reported `loan.rateBasisPoints` is today's rate.
- Payment categories live in groups named "Credit card payments" and "Loan repayments", created on first use, and take the account's name.
- **A loan's repayment bill** (owner, 30 November 2026). Adding a loan, or changing an account into one, creates a bill on the loan's payment category in the same save: amount `repaymentCents`, start date `nextDue`, schedule every week, every 2 weeks, or monthly on `nextDue`'s day; no account; named after the loan. The category is created `critical`. A bill may sit on a loan's payment category but never on a card's.
  - Editing the loan's terms: the bill's amount follows only while it still equals the old repayment. Its schedule follows only while it is still that plain schedule counted from its own start date, and only if the terms really changed: the same frequency with a `nextDue` that is one of the bill's occurrences is no change. The amount does not follow a change of frequency under a schedule that stayed put. When the schedule moves, the start date becomes the new `nextDue` and the bill's links are re-fitted by the one rule for every change to a bill or pay (`OccurrenceMatcher.RefitAsync`, 4.15) with `unpaidFrom` set to the new start date: a `nextDue` the owner typed is by definition unpaid. The re-fit never leaves a repayment dated before that date linked to an occurrence on or after it (4.15 R5 steps 1 and 4); a released repayment dated before it goes back to history if it still fits, or ends unlinked. No payment that settled an old occurrence is re-used for the new first date (4.15 R5). Known limit: `unpaidFrom` is not stored, so a later edit, import or undo of such a repayment is matched by the ordinary rules and may settle the new first date after all.
  - If the bill is gone and the category has no weekly or monthly need, saving the loan's terms creates it again. If the owner gave the category another need, nothing is created.
  - **A stale date never creates arrears.** The stored `nextDue` is not moved on as repayments are made. A `nextDue` sent back equal to what `GET /accounts` reported before the edit (the bill's next unpaid occurrence while it is active, otherwise the stored date; `SyncAsync` works it out from the state before the edit) was not typed by the owner. If it is before today and a schedule is built from it, that is the stale case: the schedule starts at its first occurrence on or after today, the stored date is moved on to match, and the re-fit's `unpaidFrom` is that new start, so earlier links become history. Only a `nextDue` the owner changed in the edit is taken as given, past or not. Two residues: a link changed by another request between the client's read and this save makes the echoed date look typed (the follow-up in `TODO.md` about sending `nextDue` only when it is edited covers it); and in the echo case a repayment made early for the coming occurrence, dated before the new start, ends unlinked and can be linked by hand.
  - This dismisses an old gap on that loan when its frequency changes: an unpaid occurrence before today that the echoed date pointed at is no longer owed. That is the chosen default (owner, 1 December 2026), because a false gap (a repayment entered on another account, or never linked) is likelier than a missed loan repayment, and a schedule rebuilt from an old gap would invent months of arrears on a Critical category. Test: a loan repaid weekly at 250.00 from 5 January 2026, with one occurrence never linked, changed on 1 December 2026 to monthly 1,000.00 with the reported `nextDue` sent back: the bill starts on its first occurrence on or after 1 December, nothing is owed before it, and no released repayment ends unlinked and overdue.
  - `loan.nextDue` in `GET /accounts` is the bill's next unpaid occurrence while the loan has an active bill, otherwise the stored date. `repaymentCents` cannot be negative and `nextDue` is range-checked.
  - An edit that leaves the frequency and `nextDue` as they were stored never moves the bill's schedule.
  - Closing a loan sets its bill inactive and reopening sets it active. Reopening never creates arrears for the time it was closed: a start date that has passed moves to the bill's first occurrence on or after today. `LoanRepaymentBill.SetActiveAsync` moves the start date and runs no re-fit, so reopening moves and re-matches no link; links before the new start date stay as history. Renaming a loan renames the bill while it still has the loan's old name. Changing a loan into another kind of account removes the bill with the payment category.
  - The web client warns before saving a need on a loan's category that is nothing, a plain amount, an inactive bill, a bill below `repaymentCents`, or below `critical`. The server allows all of them.
- Reconcile: with a balancing transaction, `differenceCents` is the difference that was balanced. The balancing row is dated today, memo "Balancing transaction", income on a cash account, uncategorised on a card or loan. Tracking accounts return 409.
- `PATCH /categories/{id}` also takes `isHidden`; `parentId: null` moves a line item back to the top level. A category cannot take line items if it has transactions, allocations or a need (409).
- Transactions: the other leg of a new transfer starts uncleared; a transfer may carry a category or `isIncome` only between cash and a loan or tracking account; transfers have no payee; `unlock: true` is sent on its own; setting `state: reconciled` directly is 400; an edit that would change a reconciled other leg is 409; imported rows cannot move account; choosing a category clears `isIncome` and the reverse; `isIncome` satisfies the approve rule.
- Transaction list: `includeReconciled` defaults to true; the running balance is worked out before filtering.
- Bulk: `changed` counts rows that actually changed; unknown ids are ignored; `setCategory` skips transfers and split parents; deleting a transfer whose other leg is reconciled counts under `skippedReconciled`.
- Ingest: a blank `payeeName` is allowed; a repeated `importId` inside one batch is a `duplicate`; closed and tracking accounts return 409.
- Sign-in: `/auth/setup` is 409 once set up; `/auth/login` is 429 when throttled; `/auth/oidc/start` is 404 when OIDC is not configured.
- Valuations (wave 2): `GET /accounts/{id}/valuations` returns `[{ id, date, amountCents }]` newest first; `POST /accounts/{id}/valuations` with `{ date, amountCents }` adds one; `DELETE /valuations/{id}` removes one but never the last. Tracking accounts only. A tracking account may close at any value.

### 4.9 Budget, bills and pay: details settled in wave 2

- **Schedule JSON.** `pattern` is `everyNWeeks`, `monthlyOnDay`, `monthlyLastDay`, `monthlyNthWeekday` or `twiceMonthly`. `nth` is `first`, `second`, `third`, `fourth` or `last`. `weekendRule` is `none`, `previousWeekday` or `nextWeekday`. `anchor` is a date; for monthly patterns it is stored as the first day of its month. `everyN` defaults to 1, `offsetDays` to 0. Unused fields are null. Anything the engine rejects is a 400 beginning "The schedule is not valid:".
- **Scheduled items.** `amountCents` is zero or more; the sign comes from the kind. A bill needs a Normal leaf category or a loan's payment category, with no other need (409 if it has one); a pay takes no category. An edit that changes an item's schedule, start date, kind, category or account re-fits its links (`OccurrenceMatcher.RefitAsync`, 4.15 R5, changed 1 December 2026): a link stays while its row still fits and its date is an occurrence on or after the start date; it stays as history while the row fits and its date is before the start date and still one of the pattern's dates; any other is released and its row matched again (first to the same item with no amount or name test), and one that takes nothing goes back to its old link as history if that was before the start date and the row still fits, else ends unlinked; or the edit is 409 if that row is reconciled (a reconciled row's link before the start date stays as history). An edit that changes none of those five (a name, an amount, `isActive`) re-fits nothing. A pay's account must be cash; a bill's cash or a card. `nextDue` for a bill is its first unpaid occurrence (which may be overdue, and may be before a paid one), for a pay its first occurrence on or after today that is still to come (4.15 R6), and null when inactive. Deleting an item unlinks the transactions that settled it, and is 409 if any is reconciled.
- **Category tree.** `need` is `{ kind: weekly | monthly | bill, amountCents, mode: topUp | setAside | null, scheduledItemId }`; `mode` is null for a bill. `PUT /categories/{id}/need` takes `{ kind, amountCents, mode? }` with `mode` defaulting to `topUp`. `PUT /categories/{id}/need` cannot set a bill. `GET /categories/{id}/transactions?limit=` returns `[{ id, date, payeeName, amountCents, accountId }]`, newest first, including split lines; default 5, clamped to 1 to 50.
- **Transactions.** T gains `scheduledItemId`, `scheduledDate` and `expectedAmountCents` (the item's amount with the row's sign). PATCH takes `scheduledItemId` with `scheduledDate` to link, `scheduledItemId: null` to unlink, or `scheduledDate` alone to move the link. E gains `kind` (`bill` or `pay`). `from` and `to` are inclusive.
- **Matching.** A new, edited, bulk-recategorised or imported transaction is linked by the rules of 4.15 (R2 to R4, changed 1 December 2026): its amount must be between half and double the item's; a bill payment settles the earliest unsettled occurrence due from 25 days before to 10 days after the transaction date (that is, paid up to 10 days early or 25 days late), and if there is none, the earliest unsettled occurrence due from 100 days to 26 days before it (never before the start date); a pay uses the window only and takes the unsettled occurrence nearest the transaction date, the later on a tie. A bill matches money out of its category. A pay matches money in that is income or uncategorised, on the pay's account (a pay with no account: any cash account), whose memo or one of whose payee's names contains the pay's name as whole words. Split lines and starting balances are never matched. A transfer is matched only through the leg that carries a category, and only to a bill: that is the cash side of a transfer with a loan or tracking account, so a loan repayment settles the loan's bill whichever side it was entered from. A reconciled other leg is left as it is. Creating a bill does not link transactions that already exist.
- **Settled occurrences.** Each occurrence of a bill or pay is settled or not on its own, by whether a transaction is linked to it (4.15 R1). No single date is fed to the engine any more. `bill.paidThrough` below keeps its name but is now only a display figure: the occurrence just before the first unpaid one (`Settlements.PaidUpTo`); later occurrences may also be paid.
- **Budget month.** Added at the top level: `futureDrawCents`, `cashOverspentCents`, `uncategorisedCents`, `planPayCents`, `planCostsCents`, `weeksToPay: { name, date, weeks } | null`. Added to F: `monthNeededCents`, `cashOverspentCents`, `creditOverspentCents`. Added to a category: `isHidden` and `bill: { scheduledItemId, amountCents, nextDue, paidThrough } | null`; `paidThrough` is the occurrence just before the bill's first unpaid one, as at the viewed month's last day, or null when that first unpaid one is its first occurrence on or after the start date (4.15); later occurrences may be paid either way. The web client shows the field as sent: the explain panel's "Paid up to" is its date, or "None" when it is null (not "Not paid yet", which is false when a first occurrence is a gap and later ones are paid), beside "Next due" from `nextDue`. In F, `neededCents` and `planCents` are at the requested scale; everything else is a month figure. Group and parent figures are sums, their `fundedWeeks` the minimum over their leaves with a need, their `status` the worst of their leaves. `fundedAhead` and `fundedWeeks` always use today. Inactive bills are ignored. A bad month, scale or mode is 400.
- **Coming up.** `comingUp` is every occurrence of an active pay not yet received and every unpaid occurrence of an active bill in a visible category, from today to 21 days ahead (both days included), whatever month is viewed. A bill's unpaid occurrences before today are collapsed into one entry dated at the earliest of them, with `amountCents` their total and `overdueCount` how many there are, so overdue bills come first and a long-unpaid bill cannot flood the strip; every other entry is one occurrence with `overdueCount` 0. A bill entry's `name` is its category's name (a bill is a category's need); a pay keeps its own name. Unpaid and not yet received are `Settlements.Unsettled` as it stands now (4.15): an occurrence linked to a transaction, whatever the transaction's date, is never listed, and an unpaid one before a paid one is listed as overdue. A pay's occurrences count only from today (a missed pay is not owed, R6). Nothing before an item's start date is listed. Ordered by date, then name, then a pay before a bill, then the item's id, so the order is the same on every database. `amountCents` is positive for a pay and negative for a bill; `categoryId` is the bill's category and null for a pay. Dates come only from the engine's schedules; the web client shows the list as sent.
- **Reconciling the budget to cash**, tested through the API: sum of positive leaf `availableCents` + positive `uncategorisedCents` + `unallocatedCents` + `futureDrawCents` - `cashOverspentCents` = total cash balance at month end.
- **Allocating.** `PUT /budget/{month}/categories/{id}` replaces the allocation (0 removes it), accepts `scale` and `mode`, is 409 for a category with line items. `POST /budget/{month}/fund-underfunded` accepts `scale` and `mode`; `categoryIds` may name a parent to mean its line items; hidden categories are skipped.
- **Funding options.** Every leaf category in `GET /budget/{month}` carries `funding: { toNeededCents, overfundedCents, lastMonthAllocatedCents, lastMonthSpentCents, averageAllocatedCents, averageSpentCents, averageMonths }`; a category with line items has `funding: null`. `toNeededCents` is the allocation that covers the month's Needed (allocated + underfunded). `overfundedCents` is how far the allocation is above the month's Needed, zero for a category with no need. The last-month and average figures are the allocation each option would set: they read up to three months before the month viewed, never before the month of the budget's earliest transaction or allocation, and are null when there is no such month; `averageMonths` says how many were averaged (rounded half away from zero). Spent is money out of the category in the month, floored at zero. The client applies an option with the ordinary `PUT`; there is no separate write, so every allocation rule applies. A category with no need gets no Needed options, and taking back what is left never sets an allocation below zero.
- **Bounds.** A budget month must be between 1900-01 and 2999-12, and transaction, valuation and schedule dates between 1900-01-01 and 2999-12-31; anything else is a 400. One absurd date would otherwise make every budget calculation walk thousands of months.
- **Links stay honest.** When an edit changes a transaction's date, its link is kept only if the linked occurrence is inside the window (25 days before to 10 days after) for the new date; otherwise it is matched again. An explicit link must fit the item, and an occurrence is settled by at most one transaction. Changing a scheduled item's schedule, start date, kind, category or account re-fits its links (4.15 R5).
- **Preview.** `POST /scheduled-items/preview` with `{ startDate, schedule, count? }` returns `{ dates }`: the first occurrences on or after the start date (default 6, at most 24). It reads nothing from the database.
- **Runway.** Rows are `{ categoryId, name, availableCents, isParent, cells }` for visible leaves with a need (`isParent: false`). The first cell includes overdue bill amounts. Cells use the settled set as at the viewed month's last day (4.15), so a payment dated after that month is not counted and its occurrence stays charged, while the coming-up strip, which uses the set as it stands now, leaves it out (owner, 1 December 2026: by design). A cell's `funded` means the category is covered through the end of that period, for a leaf and a parent alike, so once a category falls short its later cells are not funded even where nothing is needed. A visible category with line items that have rows gets a row with `isParent: true` just before them: each cell adds up its line items' cells (`neededCents` summed, `funded` only when every one of its line items' cells is funded, `hasBill` if any has one). Its `availableCents` is the sum over all its line items, hidden ones included, matching the List layout's figure for it. A category whose line items have no rows has none. Each period's `pays` lists every active pay landing in it with its amount times its occurrences there that are still to come (on or after today, on or after its start date and not linked, 4.15 R6, as for `comingUp`; so the first period's `payCents` is from today: a pay due earlier this week and not yet entered is absent until it lands and is linked, and a viewed month wholly before today lists no pays), ordered by its first date in the period, then name, then id; `payCents` is their total. Labels are "30 Nov" for week and fortnight and "Dec 2026" for month and year.

### 4.10 Several budgets in one instance

Owner, 30 November 2026: an instance can hold several budgets (an imported one, a test one, later a clean start), and an admin chooses which budgets each person can see. This section replaces "one budget per instance" everywhere it is assumed. The engine does not change: it is given one budget's rows and nothing else.

**Words.** A *budget* is a complete, separate set of household data. *Budget data* means the rows of these entities: `Account`, `LoanTerms`, `LoanRate`, `Valuation`, `Reconciliation`, `CategoryGroup`, `Category`, `Allocation`, `Need`, `Payee`, `ScheduledItem`, `Transaction`, `ImportTombstone`, and from 4.12 `PayeeName`. Everything else (`User`, `Invite`, `StoredImage`, `Setting`, sign-in settings) belongs to the instance.

**Data model.**

| Entity | Fields beyond Id |
|---|---|
| `Budget` | Name, NormalisedName (unique), WeekCountWeekday (default Friday), CreatedAt |
| `BudgetAccess` | UserId, BudgetId; unique together; both foreign keys cascade |
| `InviteBudget` | InviteId, BudgetId; unique together; both foreign keys cascade |

- Every budget-data entity implements `IBudgetOwned { Guid BudgetId }`, a required column with a foreign key to `Budget` (restrict) and an index. The column is on every one of them, including those that also reach a budget through a parent, so one rule covers them all.
- `Payee`'s unique index becomes (BudgetId, NormalisedName) (later replaced by the `PayeeName` table, 4.12). No other existing unique index changes: each is already keyed by a parent that belongs to one budget. (4.11 adds `ExternalId` columns, unique together with `BudgetId`.)
- `week_count_weekday` leaves the `Setting` table and becomes `Budget.WeekCountWeekday`. `Setting` keeps only instance keys.
- A name is 1 to 60 characters after trimming and unique without regard to case.

**The current budget.** One scoped service, `CurrentBudget`, holds the budget a request is working in. It starts unset, can be set once, and throws if set a second time to a different budget.

- `AppDbContext` (changed by the coordinator, not by a feature) takes `CurrentBudget` in its constructor and applies one global query filter to every `IBudgetOwned` entity: `BudgetId == CurrentBudgetId`, where `CurrentBudgetId` is a property of the context that reads the service at query time. Unset reads as `Guid.Empty`, which no budget has, so with no current budget every budget-data query returns nothing. It never returns everything. The context is never pooled. A second constructor without the service exists only for design-time tools and `MigrationTests`; a context made that way has no current budget.
- `SaveChanges` and `SaveChangesAsync` are overridden once. They look only at added, changed and deleted `IBudgetOwned` entries; a save with none of those (sign-in, users, settings) is untouched. Each added entry is given the current budget's id. If there are such entries and no current budget, or any of them carries a different budget's id, the save throws and nothing is written. `BudgetId` is never changed on an existing row.
- `IgnoreQueryFilters` and raw SQL are not used anywhere in the running code of `src/Api`, with no exception; a test fails the build if either appears outside `Data/Migrations`, where a migration's own SQL is allowed. `ExecuteDelete` on budget data is used only by `BudgetRemoval` (below) and by `UndoJournal` to prune old undo steps (4.14), and `ExecuteUpdate` on budget data not at all.
- **Every id taken from a request is loaded through the filtered context before it is used or stored.** No foreign key is assigned from input unchecked. With no composite keys in the database, this rule is what stops a row pointing into another budget, and the tests below hold it in place.
- Code that runs outside a request (start-up, the sign-in start-up service, cookie validation) has no current budget, touches no budget data, and is unaffected because the instance entities are not filtered.
- Because a request has exactly one budget and the context lives for one request, a tracked entity is always from the current budget; `FindAsync` and `Local` need no special handling.

**Routes.** Every budget-data endpoint moves under `/api/budgets/{budgetId}`: `/accounts`, `/transactions`, `/valuations`, `/categories`, `/category-groups`, `/budget/{month}`, `/payees`, `/scheduled-items`, `/ingest`, `/settings`. Nothing else about their contracts changes, except that `GET /budget/{month}` carries `budgetId` at the top level and every account, transaction, category and scheduled item returned carries `budgetId` as a field, so list responses keep their shape. `Program.cs` (coordinator) builds that route group once and puts `BudgetAccessFilter` on it; `IFeature` gains `MapBudgetEndpoints(RouteGroupBuilder budget)` with an empty default, and each budget-data feature moves its mapping there. `/api/auth/*`, `/api/users/*` and `/api/health` stay where they are.

`BudgetAccessFilter` runs before any handler and before each feature's own `ApiErrorFilter`. It reads `budgetId` from the route as text (the route has no `guid` constraint, so a malformed id reaches the filter and not the fallback), and continues only if that budget exists and the caller may see it; then it sets `CurrentBudget`. Otherwise it returns a 404 itself, never by throwing, with one fixed body whose `code` is `budget_not_found`. No handler binds `budgetId` as a parameter (binding runs before filters and would answer a malformed id with a 400); budget-scoped code reads `CurrentBudget`. A budget that does not exist, a budget the caller may not see, and a malformed id get the same status and the same body (apart from `traceId`), so a member cannot learn which budgets exist.

**Who may see a budget.**

- An admin sees every budget. Admin is decided exactly as `AuthNames.AdminPolicy` decides it; cookie validation re-reads the user on every request, so a demoted admin loses this on their next request.
- A member sees a budget only if a `BudgetAccess` row links them to it. The row is read on every request; nothing caches it, so removing access takes effect on that person's next request.
- A disabled user sees nothing, as now.
- Access is all or nothing in this version: anyone who can see a budget can change it. There is no read-only access.
- Removing someone's admin rights leaves them with only their own `BudgetAccess` rows, which may be none. Making someone an admin does not create rows.

**Instance endpoints.**

| Method and path | Who | Body | Returns |
|---|---|---|---|
| GET `/budgets` | anyone signed in | | `[{ id, name, weekCountWeekday, createdAt, importSourceId }]`: the budgets the caller may see, by name. `importSourceId` is the id of the source budget it was imported from (4.11), or null |
| POST `/budgets` | admin | `{ name }` | the budget, empty; 409 if the name is taken |
| PATCH `/budgets/{id}` | admin | `{ name }` | the budget |
| DELETE `/budgets/{id}` | admin, fresh sign-in | `{ confirmName }` | 204 |
| PUT `/users/{id}/budgets` | admin; fresh sign-in if it adds any | `{ budgetIds }` | the user, as in `GET /users` |

- `GET /users` (admin only) adds `budgetIds` to each user: the budgets they have been given. An admin's list may be empty; they see everything regardless, and the client says so.
- `PUT /users/{id}/budgets` replaces the user's set. An unknown budget id is a 400 and nothing changes. If the new set contains a budget the user does not already have, it requires `FreshSignIn.RequireAsync`: otherwise a stolen admin session could give a second account lasting sight of every budget. A change that only takes budgets away needs none.
- `POST /users/invites` (which already needs a fresh sign-in) accepts `budgetIds` (default none), stored as `InviteBudget` rows and returned with the invite; an unknown id is a 400. When the invite is accepted, `InviteService.CreateAccountAsync` adds a `BudgetAccess` row for each of those budgets that still exists, in the same `SaveChanges` as the user. If a budget is deleted in the instant between, the save fails; that is answered as the existing "try again" refusal on the password path and by the existing `invite_invalid` code on the single sign-on path, never a 500. `PUT /users/{id}/budgets` losing the same race answers 409 saying to try again. Renewing an invite keeps its budgets.
- A user created by `OIDC_AUTO_CREATE` gets no budgets.

**Deleting a budget** removes the budget, all its budget data, and its `BudgetAccess` and `InviteBudget` rows. It is the one operation that removes reconciled transactions without an unlock, imported transactions without leaving tombstones, and accounts with history, so it is guarded three ways: admin only, `FreshSignIn.RequireAsync`, and `confirmName` must equal the budget's name exactly (400 otherwise). Any budget may be deleted, including the last.

- One method does it, `BudgetRemoval.DeleteAsync`. It sets `CurrentBudget` to the budget being deleted, so the ordinary filter confines every statement to that budget.
- It is one database transaction, in this order: split lines (transactions with a `SplitParentId`), the remaining transactions, import tombstones, reconciliations, valuations, loan rates, loan terms, scheduled items, allocations, needs, payees, accounts, line items (categories with a `ParentId`), the remaining categories, category groups, then the budget row (its access and invite rows cascade). Links that would block the order (`Transaction.ScheduledItemId`, `TransferAccountId`) are covered by deleting transactions first.
- If any step fails nothing is removed and the answer is a 409 saying to try again, not a 500.

**First run, and an instance with no budget.**

- First-user set-up (both paths in `FirstUserSetup`) creates one budget named "Budget" in the same save as the first admin.
- An instance may have no budgets (the last was deleted). An admin with no budget is shown "Create a budget"; a member is shown the no-budget message.

**Migration.** `SeveralBudgets` is scaffolded with `dotnet ef migrations add` (so the designer file and snapshot are right) and its `Up` is then edited by hand. In order: create `Budgets`, `BudgetAccess`, `InviteBudgets`; if any user or any row in the thirteen tables exists, insert one budget named "Budget", taking `WeekCountWeekday` from the `week_count_weekday` setting if present; add `BudgetId` as nullable to the thirteen tables; set it to that budget on every row; make it required and add the foreign keys and indexes; replace the payee unique index; give every existing user who is not an admin, disabled or not, a `BudgetAccess` row for that budget, so nobody loses what they can see today; delete the `week_count_weekday` setting row. On an instance with no users and no data it creates the tables and columns only, and set-up creates the budget. `Down` refuses to run when more than one budget exists.

**Web client.**

- Budget pages live under `/b/{budgetId}`: `/b/{id}/budget`, `/b/{id}/accounts`, `/b/{id}/accounts/{accountId}`. `/settings` stays at the top level. `/`, `/budget` and `/accounts` send the visitor to the budget they last opened on this browser if `GET /budgets` still lists it, otherwise the first by name.
- The route decides which budget a page reads. A write takes its budget from the data on screen (`budgetId` in the response it is acting on), never from the URL, as month, scale and mode already do.
- `api.forBudget(id)` returns the budget-data methods bound to that budget; the instance methods stay on `api`. Fixtures gain a second budget.
- Every budget-data query key starts `['b', budgetId, ...]`. Placeholder data from a previous query is kept only when that query was for the same budget; on a switch the page shows its loading state, never the other budget's figures.
- A 404 whose `code` is `budget_not_found` means the budget is gone or no longer visible (any other 404 is an ordinary missing row and is shown as now): the client drops everything cached under `['b', id]`, forgets it as the last-opened budget, and goes to `/`.
- Browser storage keys that hold a budget's view (`budget-view`, `register-view:{accountId}`) gain the budget id. The last-opened budget id is stored under `last-budget`.
- The navigation bar shows the current budget's name; with more than one visible budget it is a menu to switch. Switching goes to the same page of the other budget (the Budget page when the current page is an account). On `/settings` the menu shows the last-opened budget and choosing one goes to its Budget page.
- Settings, Budget section: the list of budgets the visitor can see, each with its own settings (the week-count weekday) editable in place; for an admin also create, rename, and delete with the name typed to confirm and a fresh sign-in. People: the person's panel gains "Budgets", a tick list an admin can change (adding one asks for a fresh sign-in); an admin's panel says they see every budget. The invite form gains the same tick list.
- The mock-up (`mockups/`) gets the budget menu, the Budgets list and the tick list first; the client ports it.
- **Changed 30 November 2026 (brief section 9):** the budget menu sits at the top of the side panel, not in the navigation bar, and opens Budget settings, Categories, Income, Payees, the other budgets and (for an admin) New budget. A budget's own settings are on `/b/{budgetId}/settings`, in this order: name, week-count weekday, Categories (the category editor, at `#categories`), Income (the pays, at `#pay`), Payees (`#payees`), and Import from YNAB last, admin only. The budget page has no category editor; an empty budget links to the Categories section. In the side panel an account with transactions to approve or categorise shows a dot (4.2); `/settings` holds People, Single sign-on and an admin-only Budgets section for creating and deleting. Category groups collapse in all three layouts, remembered per budget, display only.

**Test harness changes.** `TestHost` makes a default budget and `TestApi` builds every budget-data path through one helper that adds the prefix. `WithDbAsync` takes the budget to work in and sets `CurrentBudget`; a check that rows are gone reads with `IgnoreQueryFilters` (allowed in tests only), because an unset budget reads as empty and such a check would otherwise pass without testing anything. `TestAuthHandler` can sign a request in as a named member with a real user row, chosen per request by a header that only the test host honours.

**Tests required (API).** Each of these is a named test.

- Isolation sweep, driven by a table of cases keyed by method and route. The test enumerates the budget-data endpoints from the endpoint data source and fails if any has no case. For a route with an id in its path, the case sends another budget's id and an unknown id and compares status and body with `traceId` and the id itself removed. For a list route, the case checks the other budget's rows are absent. For a route with neither, the case says so explicitly.
- A request body naming another budget's row is refused the same way as an unknown id, on create and on edit, for every such field: `accountId`, `categoryId`, `payeeId`, `transferAccountId`, `loan.offsetAccountId`, `groupId`, `parentId`, split-line `categoryId`, bulk `ids` and `categoryId`, fund-underfunded `categoryIds`, `scheduledItemId` on a transaction link, and a scheduled item's `categoryId` and `accountId`.
- Two budgets with the same accounts and transactions give the same budget month figures as one alone; adding a transaction to one changes nothing in the other, including Unallocated, balances, payees, payee suggestions, expected rows and matching.
- The same payee name, category name and `importId` can exist in two budgets.
- A member with no row gets 404 on every budget route and an empty `GET /budgets`; with a row, 200; after the row is removed, 404 on the next request. An admin gets 200 with no row. The 404 body for "no access", "no such budget" and a malformed id are equal, on a route whose handler takes other ids too, with a body that would bind.
- Removing admin rights from someone with no rows leaves them seeing nothing on their next request.
- `PUT /users/{id}/budgets`: adding needs a fresh sign-in, removing does not, an unknown id is 400 and changes nothing, a member is refused.
- Saving a budget-data entity with no current budget throws; setting the current budget twice to different values throws; a query with no current budget returns nothing; a save with only instance entities and no current budget succeeds.
- Deleting: wrong name 400, no fresh sign-in refused, a member 403. The deleted budget holds a split, a line item, a transfer, a loan with an offset account and its repayment bill, a tombstone, a valuation and a reconciled row; afterwards no row with its id remains in any of the thirteen tables (read without the filter), and the other budget's rows and figures are unchanged. The last budget can be deleted, after which `GET /budgets` is empty and `POST /budgets` works.
- Invites: budgets on an invite become access on acceptance; an unknown id is 400; a budget deleted before acceptance is skipped; renewal keeps them.
- Ingest into budget A's account through budget B's route is 404.
- Migration (Postgres only, so CI only), two cases. With data: migrate to `SignInButtonIcon`; with plain SQL insert an admin, a member, a disabled member, an account, a category, a payee, a transaction and the weekday setting; migrate up; check every row has the one budget, both members have access and the admin has no row, the weekday moved and the setting row is gone. Never set up: an empty database migrates cleanly and has no budget. Both then read `information_schema` and check `BudgetId` is not null, has a foreign key and has an index on all thirteen tables.

**Tests required (web).** Query keys and storage keys carry the budget id; after a switch nothing from the other budget is shown, including placeholder data; a write uses the budget in the data on screen; a `budget_not_found` 404 clears that budget's cache and leaves the page, while a 404 for a missing account or transaction does neither; the no-budget message and the admin's "Create a budget"; the Budgets list and tick list call the right endpoints; deleting asks for the name and a fresh sign-in.

**Not in this version.** Read-only access, copying a budget, moving accounts between budgets, archiving, per-budget currency, and any credential for ingest other than a signed-in session.

**Work packages.** B1 (server): everything above the web client heading, with the existing tests moved to the prefixed routes. B2 (mock-up, then web): after B1 and after the Board and Runway layouts are merged. B1 is done alone, with nothing else changing `src/Api` at the same time.

### 4.11 Import from YNAB

Brief 8.2, with the owner's decisions of 30 November 2026: the token is pasted for each run and never stored; the import only reads from YNAB; during the parallel-run month YNAB is the master for transactions, so a re-run updates what changed there unless the row was reconciled or edited here; all history comes across, including each month's allocations; a YNAB target that has no equivalent is left without a Needed and listed for the owner. The YNAB API was read on 30 November 2026 (specification 1.92.0); field names below are from it. YNAB calls a budget a *plan* in its API.

**Never from this repository.** No test, script or developer run calls the YNAB API. Tests use a stub (`StubYnab`) with invented data. The first real run is the owner's, on a deployed instance.

**Principle: every amount lands.** Every YNAB transaction on an imported account that is not a tracking account becomes a row, or rows, of the same amount on the same date in that account, so the account's balance equals YNAB's. What the app cannot express as YNAB had it is landed in the smallest valid shape (below) and listed in the report with the reason. Nothing is dropped silently and nothing is guessed. Tracking accounts are the exception: here a tracking account's balance is its valuation, so it receives only the legs of valid transfers.

#### Shape: fetch, plan, apply

1. **Fetch.** Read the plan from YNAB. Nothing is open in the database while this happens.
2. **Plan.** A pure function, `ImportPlanner.Plan(export, budgetSnapshot, options)`, with no database or HTTP access, turns the export and a snapshot of the budget's current rows into an `ImportPlan`: a typed list of every create, update and delete with its field values, every degraded landing with its reason, and everything left alone with what differs. The export is checked against itself here (below). Most of the importer is tested at this level.
3. **Preview** returns the report made from the plan, and `planHash`. It writes nothing.
4. **Apply** fetches and plans again, compares `planHash`, and only if it is the same writes the plan in one database transaction through one service, `ImportWriter`. Any refusal rolls all of it back.

`planHash` is a hash of the canonical change set (each write's entity kind, source id and field values, in a fixed order), the budget id, the plan id, `replaceAllocations` and the importer's version. It leaves out anything that depends on today's date, and no id the app generates ever enters it: a reference to something the plan itself creates is hashed by its source id (a payee by its normalised name), and a reference to something that already exists by its app id. Two plans of the same inputs give the same hash. If YNAB or this budget changed between preview and apply in any way that alters a single written value, the hash differs, nothing is applied, and the new report comes back with 409.

`ImportWriter` is the only code that writes an import. It creates transactions through `IngestService` and changes them through the same checks and apply steps `TransactionWriter` uses, so every write-path rule holds: invalid shapes refused, starting-balance limits, a reconciled other leg respected, both legs of a transfer changed together, `OccurrenceMatcher.MatchAsync` before saving. It may save more than once inside its one transaction; that is this operation's stated exception to "one `SaveChanges`", and the transaction is what makes it all or nothing. If a write is refused despite the plan, everything rolls back and the answer names the source row.

**The plan's reads are held to.** For every row the plan updates or deletes (both legs of a transfer and every split line included) the plan carries the `Revision` it saw in the snapshot. `ImportWriter` writes with that as the row's original value; it never reloads a row and saves it on the strength of an earlier decision. So an edit or a reconcile that commits at any moment after the snapshot, before or after the writer loads the row, makes the import fail with 409 and apply nothing.

**One set of shape rules.** The rules for what a transaction may be (2.4, split lines, income, categories by account kind, transfers) move out of `TransactionWriter.CheckAsync` into one pure function, `TransactionShape.Check(draft, mode, accounts, categories, otherLeg)`, which returns a refusal code or none. `mode` says which caller it is (hand entry of a new row, hand edit, ingest, import), since they differ on when a category may be missing. `CheckAsync` loads what the function needs and calls it; `IngestService` and the planner call the same function. Nothing copies the rules.

**Imported transfers.** `TransactionWriter` gains an internal apply for imported pairs, used only by `ImportWriter`: it sets each leg's own state, memo and import id, and removes a row without writing a tombstone. On a re-run, a plain row that YNAB now has as a transfer keeps its row and import id and gains the link to the other side's row, which is found by its own import id if it already exists here and created with it if not; nothing is ever created without its import id, so no side can be counted twice. A transfer that YNAB now has as a plain row loses the link, and the other side's row is removed, without a tombstone, only when YNAB no longer has it.

**Accounts.** The part of `AccountService` that creates an account (sort order, the payment category through `PaymentCategories.CreateForAsync`, the close rule) is extracted so that `AccountService` and `ImportWriter` call the same code. The planner decides which payment categories will exist, so the in-memory figures below need nothing the writer adds.

#### Ingest

The HTTP ingest contract (4.5) does not change in this version. `IngestService` is the one service behind both the endpoint and the importer. The importer calls an internal method on it with parameters the HTTP body can never carry: category, income flag, split lines, a transfer with each leg's own state and memo, state, approval, "do not apply the payee's last category", and a leg on a tracking account.

- A transfer checks both (account, import id) pairs against existing rows and tombstones before creating anything. If either exists or was deleted here, neither leg is created and the pair is reported as one result.
- Rows the endpoint creates stay Uncleared and needing approval, as now.

#### Data model

- `Transaction.Revision`: an integer concurrency token, increased by the `SaveChanges` override of 4.10 for every changed transaction. Two writers changing or deleting the same row at once: the second fails and is answered 409 "try again", whoever they are. This is what stops an import overwriting a row that was reconciled or edited while it ran.
- `Transaction.ImportHash?`: a hash of the row's own fields as the importer last wrote them (date, amount, payee, category, income flag, memo, state, transfer account, split lines). A row is "untouched here" when its current fields still hash to this value. Links made by `OccurrenceMatcher` are not part of it.
- `Account.ExternalId?`, `CategoryGroup.ExternalId?`, `Category.ExternalId?`: the source's id, unique together with `BudgetId` when set.
- `Budget.ImportSource?` (`ynab`) and `Budget.ImportSourceId?` (the plan id), set by the first import.

#### Endpoints

All under `/api/budgets/{budgetId}/import/ynab`, admin only, all POST so the token is only ever in a request body.

| Path | Body | Returns |
|---|---|---|
| `/plans` | `{ token }` | `[{ id, name, firstMonth, lastMonth }]` |
| `/preview` | `{ token, planId, replaceAllocations?, paymentCategories? }` | the report, with `planHash` |
| `/apply` | `{ token, planId, planHash, replaceAllocations?, paymentCategories? }` | the report as applied |

`paymentCategories` is `[{ accountId, categoryId }]`, both YNAB's ids ("Choosing a payment category", below).

- **No fresh sign-in.** The import sends nothing out and makes no write an admin session cannot already make.
- **The token** is trimmed and must match `[A-Za-z0-9_-]{1,200}`; anything else is a 400 with a fixed message that does not repeat it. It is used for that call's requests and then discarded. It is never written to the database, a file, a log, a cookie, a response or an error message, and never placed in a URL. These three endpoints catch every exception, logging only its type, so nothing unhandled reaches the host's logger. An `ApiProblem` (the target refused, a stale hash, a plan stopped on a named row) is answered as itself; a `DbUpdateException`, concurrency clashes included, is answered as the existing 409 saying to try again; anything else is a 500 with "The import could not be completed.", which is a different message from the ones for YNAB being unreachable.
- **Outbound requests** go only to the fixed address `https://api.ynab.com/v1`, by GET, on a plain `HttpClient` made through `YnabHttpHandlerFactory` (tests swap in the stub through it) with no logging handlers; the token is set on each request, not as a default header. The address cannot be set by a request or a setting. Redirects are not followed. Timeout 60 seconds. The body is read as a stream with a limit of 50 MB counted after decompression and a JSON depth limit of 32; over either is refused.
- **The plan id** must have the shape of a UUID, must be one of the ids `GET /plans` returns for this token (read on every preview and apply), and the plan that comes back must carry the same id. Aliases such as `last-used` are refused. The stored `ImportSourceId` is always the id from the response.
- A run reads two things from YNAB: `GET /plans` and `GET /plans/{id}`, the whole plan. Its flat `transactions` and `subtransactions` are joined by `transaction_id`.
- A 401 from YNAB is "YNAB did not accept that token."; a 429 is "YNAB's hourly limit has been reached. Try again later."; anything else is "YNAB could not be reached." None repeats the provider's body.
- **Codes the client acts on** are part of the contract, carried as `code` in the problem body: 409 `import-stopped` (the export cannot be imported; nothing to apply), 409 `plan-changed` (with the new `report`), 409 `import-busy` (another import is running) and 409 `try-again` (a database clash), the last two being safe to retry; 502 `source-unreadable` and 502 `source-too-large`, which retrying will not fix; 400 `payment-choice-refused` (a payment category choice the report does not offer: the client keeps the token and previews again with no choices). A 502 with no code means YNAB could not be reached.
- **Target.** The budget must be empty (no accounts, categories or transactions), or have `ImportSource = ynab` and the same `ImportSourceId`. Anything else is a 409. The check is made again inside the apply transaction.
- **One import at a time in the instance**, held by an in-memory lock that is always released when the request ends, however it ends. A second request meanwhile is a 409. The lock assumes one running container, which is how the app is deployed.

#### Checking the export before anything is written

Everything from YNAB is untrusted. Any of these stops the import with a plain message, at the plan stage:

- A plan whose `currency_format.decimal_digits` is not 2, or any amount not divisible by 10 milliunits. Cents = milliunits / 10.
- Any amount, allocation, target amount or balance beyond 1,000,000,000,000 cents either way (the engine's arithmetic is checked, so one extreme value would break every calculation).
- A date outside the bounds of 4.9.
- Transactions but no inflow category (below): income could not be told from spending. The uncategorised category is optional; its absence is not a stop.
- More than one category flagged `internal` by its own flag besides the uncategorised one, and not exactly one of them with an inflow name: income could not be told apart.
- A payment category that matches more than one card or loan by name when not exactly one of them is open in YNAB.
- An account of a kind the app does not know that is in the budget (one off the budget becomes Tracking and is listed). The message gives the kind as YNAB sends it, cut to letters, digits and spaces and to 40 characters.
- A stop that names a category also names its group and says whether YNAB flags the category itself `internal` and whether it is hidden.
- A transaction on an account the export does not list, or naming a payee it does not list, is not a stop: the first is listed as not landed, the second lands with no payee and is listed.
- An id that does not match `[A-Za-z0-9_-]{1,100}`, or the same id twice within a kind.
- **Completeness:** for every account in the export, the sum of its transactions (the parent rows only, never subtransactions) must equal the account's `balance`. A difference means the export is incomplete, and it is judged on the export alone, so nothing done in this app can cause it. The message names the account, gives both figures and the difference, says how many of its exported transactions are not yet approved, and says whether they add up to the account's `cleared_balance` or `uncleared_balance` instead. It is shown to the owner and never logged.
- On a re-run, when the export has at least one transaction: an export in which none of the budget's imported accounts that still hold imported rows appears; or one containing fewer than half of the import ids already on the accounts it does name. It is not the same plan, or its ids have changed. Rows on an account the export leaves out are not counted, since nothing in such an account is ever deleted.

Names and memos longer than the app's field limits are cut and listed. Deleted entities are ignored.

#### What is brought across

- **Accounts.** `checking`, `savings`, `cash` become Cash; `creditCard`, `lineOfCredit` become Credit; `mortgage`, `autoLoan`, `studentLoan`, `personalLoan`, `medicalDebt`, `otherDebt` become Loan; `otherAsset`, `otherLiability`, and any account with `on_budget` false that is not one of the loan kinds, become Tracking. An account of a kind the app does not know becomes Tracking, and is listed, if it is off the budget; in the budget it stops the plan. `ImportWriter` creates accounts itself. A loan is created with no terms (YNAB's debt fields are undocumented); the report says to enter its rate and repayment, and that its repayments came across in the categories YNAB had for them while the loan's own payment category here starts empty, unless the owner chose one of those categories as its payment category (below). It also says, in both forms: "When you enter its terms, set the next repayment date to the next one due: repayments already made are not matched to earlier dates." A tracking account is created with the kind `Other`, a new kind added to the three in section 3 and offered in the account dialog, and gets one valuation: YNAB's `balance` as at the day of the import. A closed account is imported and then closed if its balance is zero; otherwise left open and listed.
- **Starting balance.** An account's earliest transaction whose payee is named "Starting Balance" becomes the account's starting-balance row, with import id `ynab:{id}`, and never carries a category or the income flag whatever YNAB had on it. If there is none the account has no starting-balance row.
- **Groups and categories.** YNAB sets `internal` on every category group, its own and the owner's alike, so a group's flag is never read. Only a category's own flag marks YNAB's own categories. These are recognised, mapped and not created:
  1. **Uncategorised:** a category flagged `internal` itself with one of the uncategorised names (trimmed, any case). It means no category. It is optional.
  2. **Inflow:** of the other categories flagged `internal` themselves, the only one, whatever its name; if there are several, the one with an inflow name, if exactly one has. It means the income flag. Any other category flagged `internal` itself (a payment category excepted) is treated as uncategorised: it is not created, its rows wait for a category, and it is listed by name on the first import, and on a later run only when a row it names is written.
  3. **Payment:** a category in the group named "Credit Card Payments" (trimmed, any case, matched as data) whose name equals one Credit or Loan account's name (trimmed, any case); when several accounts share the name, the only one open in YNAB, which is listed. It maps to that account's own payment category, whatever its flags. A category outside that group is never a payment category. The run that creates the accounts lists every pairing in one item, and each card no category matched.
  4. **Every other category** is ordinary. On the first import it always comes across, used or not, in a group created from its own group (name, order, `ExternalId`), hidden as its own `hidden` (or its group's) says. Nothing is listed for it, except a category in the payment group that matched no account, which is listed once, when created, as possibly belonging to a card closed or deleted in YNAB.
  A category whose group is not in the export goes to a group "Hidden in YNAB" if it is hidden, otherwise to "Removed in YNAB", hidden, as a removed category always has, and is listed once, when created, saying its group is gone. A group with no category to create is not created, so YNAB's own containers never appear. Groups and categories keep the export's order. Category names need not be unique here, so two of one name both come across unchanged. A category id that transactions use but the export does not list becomes a hidden category "Removed category 1", "2" and so on in "Removed in YNAB". The made-up groups have fixed source ids as their `ExternalId`, so a re-run finds them again.
- **Needed, from YNAB's target fields.** Only these are set, and only when the category is created: `goal_type` `NEED` with `goal_cadence` 1 and `goal_cadence_frequency` 1 becomes monthly; `NEED` with cadence 2 and frequency 1 becomes weekly; `MF` becomes monthly, set aside. The amount is `goal_target`. For `NEED`, `goal_needs_whole_amount` true is set aside and false is top up. Every other target sets nothing and is listed with its amount and date. Categories start at Important.
- **Payees.** Created by name as transactions need them. Transfer payees are not created. The payee's last category is never applied to an imported row.
- **Allocations.** Each month's `budgeted` for each mapped category becomes that month's allocation, a negative one included (money taken back out is a valid allocation here). When two or more YNAB categories are one category here (for example two categories in the payment group named like one card), their allocations are added together month by month, the final sum held to the bound above, and the run that writes them lists once which categories were combined. These are history and are written without the "only money you have" check; the report lists months where Unallocated ends below zero.
- **State.** A row YNAB has not approved is Uncleared and needing approval, whatever its `cleared` value: here, a row waiting for approval is always Uncleared. An approved row takes the state of the same name (`uncleared`, `cleared`, `reconciled`), provided it has a category in the sense of section 3; if it has none it is Uncleared, needing approval, and listed.
- **Transactions.** Import id `ynab:{id}`. A split becomes a split with one line per subtransaction. A transfer is one pair: each leg has its own side's import id, state and memo, and the category sits on the cash leg only.
- **The smallest valid shape.** The planner runs the same shape rules the write path runs. When they refuse a row as YNAB had it, the row lands instead as a plain row: same account, date, amount, payee and memo; no category, no split, no transfer link; Uncleared and needing approval; listed with the rule that refused it. For a transfer, each side lands as its own plain row in its own account (a side on a tracking account is not landed). This covers, among others: income on a card or a loan; a split with an income line, an uncategorised line or lines that do not add up; a split with a transfer line, and the other account's side of that line; a transfer between a card and a loan or tracking account; a transfer whose two sides do not agree (other id, account, opposite amount); a transfer whose other account is not in the export; a row whose category has line items here. A transfer between two tracking accounts is not landed at all.
- **Reconciled.** When an account is created, if any of its rows landed Reconciled it gets one `Reconciliation` at `last_reconciled_at` for the sum of them.
- **Not brought across:** flags, scheduled transactions (listed in the report as possible bills and pays), payee locations, notes, money movements.

#### Choosing a payment category

A loan's repayments are usually budgeted in YNAB in an ordinary category of the owner's. Brought across as it is, the loan would then have two categories here: that one with all the history, and its own payment category, empty, which is where its repayment bill goes once terms are entered. So the owner may choose, in the preview, which YNAB category is a new loan's or card's payment category.

- **Who can choose.** Only a card or loan this run creates that no category matched by name. A choice is never offered for an account already here and can never be changed through the importer. A choice that is already in effect (the account is here and its payment category's `ExternalId` is the chosen category) is accepted and changes nothing, in the plan or its hash: it is what a client sends again after an Apply whose answer was lost.
- **What can be chosen.** Any YNAB category this run would otherwise create as an ordinary category, a hidden one included. Never the inflow category, the uncategorised category, a category treated as uncategorised, a category in the payment group that matched by name, or a category already here.
- **Request.** `paymentCategories: [{ accountId, categoryId }]` on `/preview` and `/apply`. Before any request to YNAB each id must have the importer's id shape. Once the plan is made every entry must be one the report offers, with no account and no category twice. Anything else is a 400 with the fixed detail "Choose payment categories from the preview's lists. Preview again." and the code `payment-choice-refused`, and nothing is written (not `import-stopped`).
- **Report.** Every report (preview, `plan-changed`, apply) carries `paymentChoices: [{ accountId, accountName, kind: card | loan, categoryId | null }]`, every card or loan that may take a choice, in YNAB's order, with the choice the report was planned with; and `paymentCandidates: [{ categoryId, name, groupName, hidden }]`, every category that may be chosen, chosen ones included, in YNAB's order, with the group it would go to here and whether it would be hidden here (YNAB hides it, or its group is gone). Both are empty when there is nothing to choose, as on a re-run that creates no card or loan.
- **Planning.** The chosen category maps to the account's payment category, created with the account, exactly as a match by name does; no group is created for it unless another category needs that group. Rows go through the shape rules as usual: a cash row, or the cash leg of a cash-to-loan transfer, takes the payment category; card spending on it is refused by the existing rule and lands as a plain row waiting for a category, listed with that rule. Allocations come across onto the payment category, added to any other YNAB category that is the same category here. The Available comparison stays one line per category here.
- **No Needed.** A payment category never gets a Needed from YNAB: one there would stop the loan's repayment bill being created when terms are entered. A target on the chosen category is listed instead (`needed-on-payment-category`): "{category} had {the target in plain words} in YNAB. It is {account}'s payment category here, so it has no Needed; for a loan, the repayment becomes the Needed when you enter its terms."
- **Listing.** The pairing item says which pairings the owner chose; a card with a choice is not listed as unmatched; a loan with a choice is listed as having its repayments in its payment category, from the chosen category.
- **Stored as.** No new storage: the payment category takes the chosen category's id as its `ExternalId`, so a re-run finds it by `ExternalId` with nothing sent. The choice is part of the account's line in `planHash`, so an Apply whose choices differ from the preview's is `plan-changed`.
- **Web client.** In step 2, above the report, when `paymentChoices` is not empty, a fieldset with the legend "Payment categories" has one choice per account, labelled "{account} (loan)" or "(card)": "None: its payment category starts empty", then the candidates grouped by group, with "(hidden in YNAB)" where it applies, and a category chosen for another account disabled. A note says to choose the ordinary category used in YNAB, and, when any account offered is a card, that card spending in it comes across without a category. Changing a choice previews again at once with the same plan, the same allocations option and the whole set of choices. The choices are disabled while a request is on its way, while the token field is empty, and after an Apply that got no answer. Apply sends exactly the choices of the preview on screen; "Preview again" after an Apply with no answer sends them again (if that Apply landed they are in effect and change nothing). On `payment-choice-refused` the token stays, the choices are cleared, the plan is previewed again at once with none, and the chooser says "Those payment category choices no longer fit what is in YNAB. Choose again."

#### Running it again

Matching is by `ExternalId` for accounts, groups and categories, and by import id for transactions. A re-run that follows a successful one with nothing changed plans no writes at all.

- **Accounts.** A new one is created. One that YNAB has closed, changed in kind, deleted or left out of the export is not changed here and is listed; no row in it is deleted. One that is closed here: its new and changed rows are skipped and listed, and the other side of a transfer with it lands as a plain row.
- **Groups and categories.** On the first import every category comes across, used or not. On a re-run, one that is in YNAB and not here, whether it is new there or was deleted here (the two cannot be told apart), is created only when a row or allocation the plan writes needs it; otherwise it is listed. This is deliberate: a re-run never brings back a category deleted here unless something needs it. A rename, move, hide or delete in YNAB changes nothing here. Needed is never changed.
- **Valuations and reconciliation rows** are made only when an account is created, never on a re-run.
- **Transactions.** A new one is created. One that changed in YNAB is updated to match if it is untouched here (`ImportHash`) and not Reconciled here; for a transfer, only if that is true of both legs. A row or pair edited here or Reconciled here is left alone and listed with what differs. A row moving to reconciled in YNAB is an ordinary update.
- **Gone from YNAB.** A row is deleted here only if it is untouched and not Reconciled (for a transfer, both legs), its account is in the export, the account of its other leg (if it is a transfer) is in the export too, and the export has at least one transaction. No tombstone is written for it (a tombstone records a person's delete; AGENTS.md). The report counts these before anything is applied.
- A row the owner deleted here has a tombstone and never returns.
- **Allocations** are not touched unless `replaceAllocations` is true, which replaces every month's allocations for mapped categories with YNAB's. Allocations carry no concurrency token: an allocation typed in at the same instant as such a run may be overwritten, which is accepted because the owner has just asked for exactly that replacement.

#### The report

The app's own words throughout: it never shows YNAB's field codes or product terms. A target is described in plain words ("a monthly amount", "a balance to reach by a date").

- Counts created, updated, deleted and left alone for each kind, and every listed item above with its reason.
- **Balances:** for every imported account that is not tracking, the balance here after the plan against YNAB's `balance`. On the first import they must be equal; a difference stops it. On a re-run a difference is shown with its causes: rows edited, reconciled, deleted or added here, rows skipped because their account is closed here, and pairs not created because one side already existed or was deleted here.
- **Available:** for the current month, each category's Available against YNAB's `balance` (the sum of the balances when several YNAB categories are one category here, as one line), worked out by running the engine on the snapshot with the plan applied, in memory. Differences are shown for information; the two apps treat cards and overspending differently. The projection is built from the plan alone. If the engine throws on it, the planner is at fault and the preview says the import cannot be planned, with the exception's type logged.

#### Web client

On the budget's own Budget settings page (reached from the budget menu), admin only: "Import from YNAB" opens a dialog in three steps: paste the token and choose the plan; read the preview; apply. A re-run starts at the preview with the plan already known. The token field is a password field with `autocomplete="off"` and `spellcheck="false"`. The token lives only in that field: it is passed straight to the request function, never put in a query key, cached mutation state or browser storage, and the field is emptied when the dialog closes, after Apply, and on any error that is not a retry.

#### To confirm at the first real run

These are undocumented and the preview is built to expose each: whether the plan export holds all history and leaves out pending rows (the completeness check); how card payment categories and "Starting Balance" are identified (matched by group and name; a category in the payment group that matches no account is brought across as an ordinary one and listed); and, learned from a names-and-flags check of real data, that YNAB sets `internal` on every category group and only a category's own flag marks YNAB's own categories; whether ids are stable between runs (the half-the-ids rule stops a re-run if they are not); whether YNAB's plan ids always have the shape of a UUID (if not, the plan list is empty of usable plans and says so).

#### Tests required

Planner, pure, with invented exports:

- Each account kind. Milliunits that are not whole cents, an extreme amount, a bad id, a duplicate id and a bad date each stop the plan. An export whose transactions do not add up to an account's balance stops the plan.
- State: not approved and cleared lands Uncleared and needing approval; approved, cleared and uncategorised lands Uncleared and listed; approved and reconciled with a category lands Reconciled.
- A transfer as one pair with each leg's own state and memo; card to card; cash to loan with a category; card to loan as two plain rows; a transfer with a tracking account from each side; tracking to tracking not landed; sides that disagree as plain rows.
- A split; a split with an income line, an uncategorised line, lines that do not add up, and a transfer line, each landed as a plain row and listed.
- Income on a card and on a loan. A starting balance that YNAB had as income lands with neither category nor income flag, and plans no change on a re-run.
- Each target mapping and each unmapped target listed, with no YNAB code or term anywhere in the report text.
- A removed category, found again on a re-run. Real-shaped data with every group flagged: every ordinary category in its own group in source order, hidden where the source says, never-used ones included, no container group created, one pairing item. Payment categories matched by group and name in any case, a closed card's included; an owner's category of a card's or loan's name elsewhere stays ordinary; one in the payment group with no account is listed; two accounts of one name with one open, and with both open (a stop). An inflow category with an unexpected name is income; two unexpected flagged ones stop; one named like an inflow name but not flagged is ordinary; no inflow with transactions stops. Two categories that are one here: allocations summed, one Available line, the bound on the final sum. The completeness message in each case; an unknown account kind off and in the budget.
- `planHash` changes when one amount, one allocation, one local edit or the `replaceAllocations` option changes, does not change with the date, and is the same for two plans of the same inputs on a first import.
- Choosing a payment category: no choice leaves the plan and hash as they were; a loan with a chosen category (its cash rows and cash-to-loan transfers on the payment category, no ordinary category or empty group made, allocations moved, one Available line, its target listed and no Needed, the pairing and loan items); a card with a chosen hidden category (card spending plain and listed, cash spending categorised); every refusal answered 400 with nothing planned; the two report lists; the hash differs between no choice, a choice and another choice.
- Every row shape the planner can produce, as YNAB had it or degraded, is accepted by `TransactionShape.Check` in import mode; and the hand-entry, hand-edit and ingest tests that existed before the rules moved still pass unchanged.

Through the API with `StubYnab`:

- Preview writes nothing: the full contents of every table are equal before and after, on a first import and on a re-run that plans updates and deletes.
- Apply with a stale `planHash` applies nothing and returns 409 with the new report. A changed amount in YNAB between preview and apply does this.
- All or nothing when a late write is refused. A second apply after a successful one creates nothing, valuations and reconciliation rows included.
- A non-empty budget and a different plan refused; a plan id that is an alias, not in the list, or not the id that comes back, refused; a member refused; another budget untouched.
- The importer racing a reconcile, and racing a memo edit, of a row it plans to update, interleaved by hand at two points: after the snapshot but before the writer loads the row, and after the load but before the save. Each time the import fails with 409, applies nothing, and the row is as the other writer left it.
- A second import while one runs is 409; an aborted request frees the lock.
- Re-run: an edited-here row left and listed; a Reconciled-here row left; a transfer with one edited leg left; a gone row deleted only when untouched, with no tombstone; a tombstoned row not returning; a re-run after a local delete, a local amount edit and a reconcile with a balancing row still runs, with the balance difference explained; an account missing from the export loses nothing; an empty export deletes nothing; fewer than half the ids refused; allocations untouched without the flag and replaced with it; a category deleted here returns only when needed; an account closed here; a plain row that becomes a transfer, including after its closed account is reopened, with each account's balance right and nothing counted twice; a transfer that becomes a plain row, with no tombstone written.
- A loan imported with no terms: the accounts list, its register and the budget month all load, and its terms can then be entered. An imported tracking account can be renamed and its kind changed.
- A chosen payment category: applied, its payment category carries YNAB's id as its `ExternalId` and every balance is equal; an unchanged re-run sending nothing plans no writes, lists nothing and offers nothing; a re-run sending another choice for an account already here is refused, and one already in effect is accepted and changes nothing; a re-run creating a new loan cannot choose a category already here; entering the loan's terms afterwards makes the repayment bill on that category and the history settles no occurrence; an Apply whose choices differ from the preview's is `plan-changed`; a malformed choice is refused before any request; the token test with choices sent.
- The token: with logging captured at Trace for every category, the token's value appears in no log line, no response body and no database table, across success, a malformed token, a token with spaces, 401, 429, timeout, malformed JSON, an oversized body and an exception thrown inside the importer. A malformed token is refused before any request is made.
- The request goes to the fixed address whatever `planId` is sent; a redirect is not followed and the token is not sent on.
- Ingest: the HTTP contract is unchanged; a transfer whose other side already exists or was deleted here creates neither leg.
- Concurrency in general: two edits of one transaction interleaved by hand, the second is 409.

### 4.12 Managing payees

Owner, 30 November 2026: saved payees need managing, from Budget settings. A payee belongs to one budget (4.10). Today payees are only ever created, by name, as transactions are entered or imported.

**What a person can do.** See every payee with how many transactions use it and the category it last used; rename one; merge one into another; delete one that nothing uses; set or clear the category it suggests; remove one of its other names.

**Build order.** This is built after the importer (4.11) is merged, because it relies on `Transaction.Revision` and `ImportHash`, and before the importer's first real run, because it changes what `ImportHash` covers. Nothing has been imported for real, so no stored hash needs rewriting.

**Data model: one table of names.**

| Entity | Fields beyond Id |
|---|---|
| `PayeeName` | BudgetId, PayeeId (cascade), Name, NormalisedName; unique on (BudgetId, NormalisedName) |

- `PayeeName` holds every name a payee answers to, its own included. `Payee.Name` stays as the name shown. The `Payee.NormalisedName` column and its unique index are dropped (its length test moves to `PayeeName.NormalisedName`): the one index on `PayeeName` is the only rule that a name means one payee within a budget, so no check order or second rule is involved and a race is settled by the index.
- `PayeeName` is budget data: a fourteenth `IBudgetOwned` entity, with everything 4.10 requires of one (the filter; `BudgetRemoval`, names before payees; the model-against-list test; the deletion test; the isolation sweep; the Postgres migration test's table list). The migration is scaffolded with the tool and its `Up` then edited by hand, in this order: create `PayeeNames`; insert one row per existing payee from its name and normalised name; then drop the old index and column. `Down` fills the column again from each payee's own name before re-creating the index. The Postgres migration test's with-data case checks its payee has exactly one name row and is found by name.
- `Payee` gains `Revision`, a concurrency token that only rename, merge and delete increase (a merge increases it on both payees). The save override does not touch it. Routine writes to a payee, such as the suggested category that every transaction entry updates, carry the token but never change it, so two people entering transactions for the same payee never clash with each other; they clash only with a rename, merge or delete of that payee, which is the clash wanted.
- **Finding a payee by name** (`PayeeDirectory`, the one place that does it) is one lookup in `PayeeName`, checking rows added earlier in the same unit of work before the database, so one batch carrying the same new name twice makes one payee; if nothing is found it adds a payee and its name row together. Every path that turns a name into a payee goes through it: hand entry, HTTP ingest, the importer, and reading a payee's suggested category by name. `GET /payees?query=` matches other names too and returns the payee they belong to.
- A name row other than the payee's own is an *other name*.

**Endpoints**, all under `/api/budgets/{budgetId}`. Anyone who can see the budget may use them (4.10: access is all or nothing).

| Method and path | Body | Returns |
|---|---|---|
| GET `/payees?query=` | | as 4.4, now also matching other names |
| GET `/payees/all` | | `[{ id, name, lastCategoryId, transactionCount, otherNames: [{ id, name }] }]`, by name |
| PATCH `/payees/{id}` | `{ name?, lastCategoryId? }` (`PatchBody`: `lastCategoryId` may be cleared) | the payee |
| POST `/payees/{id}/merge` | `{ intoId }` | the payee merged into |
| DELETE `/payees/{id}` | | 204 |
| DELETE `/payees/{id}/names/{nameId}` | | the payee |

- **Rename.** The new name is cleaned as an entered name is (trimmed, repeated spaces kept to one), 1 to the payee name limit. If its normalised form is unchanged (a change of case or spacing), only `Payee.Name` and that name row's `Name` change. If this payee already answers to it (renaming back), that row becomes the shown name and nothing is added. If another payee answers to it, it is a 409 whose detail says to merge instead. Otherwise a name row is added. The old name stays as an other name. No transaction row changes: rows point at the payee by id.
- **Merge** moves every transaction and split line of the first payee to the second, moves the first payee's name rows to the second, and deletes the first, in one save. `intoId` must be another payee of the same budget. The second payee keeps its own name; it keeps its suggested category, or takes the first's if it has none. A merge cannot be undone, and the confirmation says so.
- **Merge changes one field.** On each moved row it sets `PayeeId` and nothing else; `Revision` rises as for any change, and `ImportHash` is handled as below. It does not run bill and pay matching, so every existing link stays exactly as it is, and it is the stated exception to "code that changes a transaction's payee calls `OccurrenceMatcher.MatchAsync`". It is done as tracked updates by one method beside the hash, `TransactionWriter.MovePayeeAsync`, which the payees endpoint calls; it never goes through the draft-and-apply path.
- **Merge and reconciled rows.** Which saved payee a row points at affects neither any balance nor any budget figure, so merge moves reconciled rows too. This is the one way a reconciled row's payee pointer changes without an unlock. Changing the payee of a reconciled row by hand is still refused; renaming a payee changes what that row shows, as it does for every row.
- **Delete** is refused with 409 while any transaction or split line uses the payee; its detail says to merge it into another. Deleting removes its name rows.
- **Removing an other name** makes that name free again, so a later row arriving with it creates a new payee. The payee's own name cannot be removed (409). On the next import re-run, untouched imported rows whose source name was that one move to whatever the name then resolves to; the panel always says so before a name is removed (which rows arrived under which name is not recorded).
- `lastCategoryId`, when set, must be a leaf category of this budget, loaded through the filter like every id from a request.
- **Pay matching** by name (4.9) looks at the payee's shown name and its other names, so merging "ACME PAYROLL 123" into "Acme" does not stop the pay "Acme Payroll" matching rows that keep arriving under the long name.

**The importer (changes 4.11).**

- `ImportHash` covers the row's payee by its id, not its name. A rename then changes no hash. `MovePayeeAsync` works out, before it moves a row, whether the row was untouched, and if it was, writes the hash again afterwards, so a merge is not an edit either. Every place that computes or compares the hash moves to the id.
- A planned row names its payee as either an existing payee's id, found by the name lookup in the snapshot, or "new, with this normalised name". `planHash` covers that, and the writer uses the id it was given without looking the name up again. So if a name is removed or a payee merged between preview and apply, the hash differs or the write is refused, and nothing lands on a payee the owner did not see.
- Changing a row's payee by hand is still an edit: the row points at a different payee, so its hash no longer matches.

**Web client.** Budget settings gains "Payees": a table (name, transactions, suggested category, other names), a filter box, and a panel for the selected payee with rename, merge into (a payee picker), suggested category, its other names each with Remove, and Delete when nothing uses it. A merge names both payees and the number of transactions that will move, says it cannot be undone, and asks for confirmation. Refusals show the server's detail.

**Tests required.**

- Names: the same name cannot belong to two payees in a budget and can in two budgets; two requests creating the same new name at once, interleaved by hand, give one payee, and the one that loses is answered 409 saying to try again.
- Two entries for one payee with different categories, interleaved by hand, both succeed; a rename that commits first, then an entry that changes that payee's suggested category, is 409; in the other order both succeed.
- One ingest batch carrying the same new payee name twice creates one payee.
- Rename: the old name still finds the payee; a row entered or ingested with the old name lands on it; renaming onto another payee's name or other name is 409; a change of case only adds no name row; rename A to B, back to A, then to C all succeed; no transaction's `Revision` changes.
- Merge: rows and split lines move, including a reconciled row and a split parent; the first payee is gone; all its names find the second; the suggested category rule; merging into itself or into another budget's payee is refused; only moved rows have a new `Revision`.
- Merge and matching, with a pay whose name the target payee's name contains and moved rows that would fit it: `ScheduledItemId` and `ScheduledDate` are unchanged on every moved row, and balances and the budget month are unchanged.
- After a merge, a newly ingested row under the merged name still settles the pay.
- A reconciled row's payee still cannot be changed by hand.
- Delete: refused while used, allowed when not, names removed.
- Removing an other name: the name then creates a new payee; the payee's own name cannot be removed.
- `GET /payees/all` counts a split parent once and its lines not at all.
- Importer: after a rename and after a merge, an unchanged re-run plans no writes and lists nothing; a merged split row and its lines stay untouched; a row edited here before a merge stays edited after it; a hand change of a row's payee is listed as edited here; a new source row whose name is an other name lands on that payee; a re-run after removing an other name moves the untouched rows; removing a name between preview and apply gives 409 and applies nothing.
- Races, interleaved by hand, each answered 409 and never 500: a merge and an edit of one of its rows; a merge and an import apply; a merge and a reconcile; a merge of A into B and of B into C; a rename and a merge of the same payee.
- Isolation: another budget's payee, name row or category (`intoId`, `nameId`, `lastCategoryId`) answers as an unknown id; the 4.10 sweep and body-id tests gain the new routes and fields; deleting a budget removes its name rows.

### 4.13 Splits in the register

Client only; the API is 4.4's `splits` on `POST` and `PATCH /transactions`. Design reference: `mockups/register.html`.

- The add and edit row's Category box offers Split (`L.split`) after the categories and before the transfers, except on a starting balance. Typing or choosing it opens the lines beneath the row; a row is a split or a transfer, never both. Every answer in the box has its own label, case ignored (`entryOptions`): Unallocated, Split and each `Transfer: ...` keep their words, and a category whose name matches one of them or another category's is shown with its group, "Split (Bills)", then a number, "Groceries (Food, 2)". Text is read only by finding the one answer with that label (`findOption`), so no category name can be read as Split or a transfer.
- Each line is a `tr.editing.split` row: a Category box in the Payee column offering leaf categories only (no Unallocated, no transfers), a Note, Out and In, and Remove. Two lines open when a row becomes a split, the first with the category the box last held. Every row of the add or edit row, lines and closing row included, is `tr.editing`, which the hidden-running-total rule (`table.no-run`) leaves whole. A closing row holds Add line, what is left to split, and the row's Save, Cancel and Delete, so Tab runs row, lines, Add line, Save. Add line focuses the new line's Category box; Remove focuses the line that takes its place, or Add line.
- Enter in any field saves the transaction; Escape cancels; Enter or Space on Add line or Remove presses that button only.
- Left to split is display arithmetic (`leftToSplit`, integer cents through `parseAmountEntry`): "Left to split $12.40", "All split", "$3.00 over the total", or "Check the amounts". Nothing is filled in and nothing is refused because of it.
- Before the round trip the client refuses only what it cannot send: an amount it cannot read, a line with something typed and no category ("Choose a category for line 2.", with that line's box marked and pointed at the alert), a category not in the list, and a split with no lines left ("A split needs at least one line.", since an empty list means "not a split"). A blank line is left out; a line with a category and no amount is sent as 0. Any refusal from the server, on any row, shows in the row's alert in its own words and the row stays open as typed; editing the row takes the alert away. A stored split whose lines and amount are as they were sends no lines, so they are not read at all; a stored line on a hidden category opens showing it as "Name (hidden)", an answer for the lines only.
- A new split sends `splits` only. An edit (`editBody`) sends: to become a split, `splits` plus `categoryId: null` or `isIncome: false` for a category or income, and `transferAccountId: null`, `categoryId: null` and `isIncome: false` for a transfer (whose category or income may sit on either leg); a split whose lines (compared in order by category, amount and memo) or amount changed, every line and the changed amount; a split with only its date, payee or note changed, those fields alone, so the lines keep their ids; leaving a split, `splits: []` with the new category, `isIncome: true` or `transferAccountId`. A row becoming a transfer with no budget effect (not cash with a loan or tracking account) also sends `categoryId: null` or `isIncome: false` for what it had. Lines hidden by a change away from Split stay in the form until the row is saved or cancelled.
- In the list a split shows Split and the running total; its lines always show beneath it with their own note and amount. Clicking a line acts on its parent; lines have no box or tick of their own.
- A remembered payee's category is never filled in on a split.

### 4.14 Undo and redo

Brief 5.2 and 5.1, with the owner's decisions of 1 December 2026: undo is for reversing a recent mistake in entering a transaction or an allocation; the server keeps a journal of those changes, and the client sends "undo this step" or "redo this step"; each page offers the last 5. The client holds only the list of step ids, in memory. This replaces the brief's earlier wording, in which the client would send the compensating change itself: only the server can properly reverse a delete (the row must come back with its own id, import id and links) or a reconcile.

**Two kinds of step.** A register step holds whole transactions, with the tombstones and the reconciliation record the change wrote. An allocation step holds allocations. A step is one kind or the other, never both.

**Data.**

| Entity | Fields beyond Id |
|---|---|
| `UndoStep` | BudgetId; UserId; CreatedTicks; Kind (Register, Allocation); Format; IsUndone; Rows |

- `UserId` is the person who made the change (`AuthPrincipal.UserId`). No foreign key: the fixed test admin has no user row. With no user id, `Record` still inspects the change (so its guard below runs under the test admin) but stores nothing.
- `CreatedTicks` is the UTC time as a `long`, so steps can be ordered in SQL on both databases; order is `CreatedTicks` then `Id`.
- `Format` is 1. A migration that adds a stored column to `Transaction` or `Allocation` either raises the format the code writes or deletes all steps; a step whose format is not the current one answers `undo_step_gone`.
- `IsUndone` is a concurrency token and flips on every undo and redo.
- `Rows` is JSON text written and read only by `UndoJournal`. It is never returned by an endpoint and never logged.
- `UndoStep` is budget data: a fifteenth `IBudgetOwned` entity, with everything 4.10 requires of one (the filter; `BudgetRemoval`, its `Deletes` list and statements; the model-against-list test; the budget deletion test; the isolation sweep; the Postgres migration test's table list). Index (BudgetId, UserId, CreatedTicks). Migration `UndoSteps`, made with the tool.
- The same migration adds `Account.ReconcileRevision` (int, a concurrency token, raised only by `Reconciler.ReconcileAsync` when it reconciles and by the undo or redo of a step that holds a `Reconciliation`; never by the save override, the `Payee.Revision` pattern). `Allocation` gains no token: every check-then-save on allocations, undo included, runs inside `BudgetService`'s serialisable transaction, which is the one rule that serialises them.

**What a register step holds.** The unit is the whole transaction, never a loose row. A whole transaction is a top-level row, every split line under it, and for a transfer the other leg and every line under that. For each whole transaction the change touched in any way (a field of any of its rows, a line added or removed, a leg added or removed), the step holds a before image and an after image of every one of its rows; rows the change left alone have equal images. The other leg of a transfer (and any line under it), when the change left it alone, is a context row: it is in the step only to show the transfer is still the same transfer. A whole transaction the change created has no before images; one it removed has no after images. `UndoJournal.RecordAsync` therefore loads, without tracking, any row of a touched transaction that the write did not load.

- An image of a `Transaction` is every stored column except `BudgetId` (so it includes `ImportId`, `ImportHash`, `State`, `NeedsApproval`, `IsIncome`, `IsStartingBalance`, `IsBalancing`, `TransferAccountId`, `TransferPairId`, `SplitParentId`, `ScheduledItemId`, `ScheduledDate`, `CreatedAt`). `Revision` is kept beside the image, not in it: it is never compared (below). A test fails if `Transaction` gains a stored column the image does not carry.
- An image of an `ImportTombstone` is its id, `AccountId` and `ImportId`; of a `Reconciliation`, its id, `AccountId`, `At` and `BalanceCents`. Only tombstones and the record the change itself wrote or removed are in the step.
- Timestamps are compared after a round trip through the database, and Postgres keeps microseconds: `Transaction.CreatedAt` and `Reconciliation.At` are truncated to whole microseconds where they are made.

**What an allocation step holds.** For each allocation the change wrote: month, category, the amount before and the amount after. A missing row and a row of zero are the same thing here.

**Recording.** These call `UndoJournal.RecordAsync(kind)` immediately before their one `SaveChanges`, so the step lands with the change or not at all:

- Register: `TransactionWriter.CreateAsync`, `UpdateAsync`, `DeleteAsync` and `BulkAsync`, and `Reconciler.ReconcileAsync`.
- Allocation: `BudgetService`'s two writes, `PUT /budget/{month}/categories/{id}` and `POST /budget/{month}/fund-underfunded`.

`RecordAsync` runs `DetectChanges` and reads the change tracker. For a register step it takes the added, changed and deleted `Transaction`, `ImportTombstone` and `Reconciliation` entries (original values before, current values after), widens them to whole transactions as above, and ignores added `Payee` and `PayeeName` rows, a payee's `LastCategoryId`, and an account's `ReconcileRevision`. For an allocation step it takes `Allocation` entries only. Any other budget-data entity changed in that save is a programming error and it throws; the existing test suites exercise that guard on every write. A save that changes nothing of the step's kind records no step. A change whose step would hold more than 2,000 rows, counted after widening to whole transactions, records no step: the write still happens and its `undoStepId` is null.

Each of these is exactly one step: adding a plain row, a transfer or a split; an edit (including one that adds or removes a transfer leg, or replaces split lines); a delete; a tick, an approve, an unlock; a bulk action (only the transactions it changed); a reconcile (every transaction it locked, the balancing row if any, and the record); one typed allocation; one fund-underfunded call (every allocation it wrote).

Not recorded, so not undoable: ingest, an import, a payee rename, merge or delete, a scheduled-item edit or loan-terms edit that unlinks or moves links on rows (a re-fit, 4.15 R5), and category, need, account and valuation changes. Each changes rows in ways that make earlier steps on them stale (below).

**Keeping.** Little is kept. After the write's save has succeeded, and never as part of it, `UndoJournal` removes the person's steps in that budget beyond their newest 20, and every step in the budget, whoever's, older than 24 hours. "After the save" means after the database transaction has committed: for the two allocation writes, after `BudgetService`'s serialisable transaction. Pruning, like anything else whose failure is swallowed, never runs inside an open transaction (Postgres would abort it). `CreatedTicks` comes from the injected `TimeProvider`. It selects ids only (never `Rows`), deletes with `ExecuteDelete` (a named exception in `BudgetFilterSourceTests`, like `BudgetRemoval`), and a failure or a step already gone is swallowed, logging only the exception's type name: pruning never fails or delays the answer to the write it follows. Deleting a budget removes its steps.

**Answers on the existing writes.**

| Endpoint | Change |
|---|---|
| POST `/transactions`, PATCH `/transactions/{id}` | T gains `undoStepId`: the step this write recorded, or null. Always null in lists |
| DELETE `/transactions/{id}` | 200 `{ undoStepId }` instead of 204 |
| POST `/transactions/bulk` | the result gains `undoStepId`, null when `changed` is 0 |
| POST `/accounts/{id}/reconcile` | the result gains `undoStepId`, null when nothing was reconciled |
| PUT `/budget/{month}/categories/{id}` | the month gains `undoStepId`, null when the amount did not change; always null on GET |
| POST `/budget/{month}/fund-underfunded` | the result gains `undoStepId`, null when nothing was allocated |

**Endpoints.** Under `/api/budgets/{budgetId}`, for any member of the budget; neither takes a body.

| Method and path | Returns (200) |
|---|---|
| POST `/undo-steps/{id}/undo` | `{ id, kind, isUndone: true, transactionIds, months }` |
| POST `/undo-steps/{id}/redo` | `{ id, kind, isUndone: false, transactionIds, months }` |

`transactionIds` are the top-level rows of the step that exist afterwards (empty for an allocation step); `months` are the months of the allocations in the step, in the route's form (empty for a register step). Undoing a step that is already undone, or redoing one that is not, changes nothing and answers 200 with the same body, so a lost answer costs nothing.

| Status and `code` | When | `detail` |
|---|---|---|
| 404 `undo_step_gone` | no such step in this budget, another person's step, a pruned step, a step older than 24 hours whether or not it has been pruned, a step of another format, or a caller with no user id | "This can no longer be undone." The same body for all, apart from `traceId` |
| 409 `undo_stale` | something the step covers is not as the step expects | "This was changed afterwards, so it cannot be undone." (or "redone") |
| 409 `undo_stale` | the step holds a `Reconciliation` and the account has a later one | "{Account} has been reconciled again since, so this cannot be undone." (or "redone") |
| 409 `undo_refused` | the result would break a rule as things stand now | "This cannot be undone: " (or "redone: ") then the reason. A shape or date refusal gives the rule's own words; a closed account "{name} is closed. Reopen it first."; a missing account, category or payee "something it used has since been deleted."; an allocation refusal the words of 4.6 |
| 409, no code | a clash at save (the existing answer to a concurrency failure) | the existing words |

**Undoing a register step.** One `SaveChanges`, all or nothing. For undo the target is the before images and the expected present is the after images; redo is the reverse.

1. Load the step through the budget filter. It must be the caller's, of the current format and no older than 24 hours. If it is already in the state asked for, answer 200 and stop.
2. Load the present: every row the step names by id, and also every row that now belongs to one of its whole transactions (by `SplitParentId` of its top-level rows, and by `TransferPairId`), all through the filter. The present must equal the expected images exactly: every named row equal in every imaged field or absent where its image is absent, and no row present that the expected images do not name (a split or a leg someone added since). A context row is compared only on the fields that tie it to the transaction (account, transfer account, pair id, split parent, date, amount, category, income flag): its state, memo, link and the rest may have moved, so a tick or a reconcile on the other account does not make a step stale. Otherwise `undo_stale` and nothing is written. Staleness is judged on content, never on `Revision`: a person's own later undo raises a row's revision without changing what an older step expects. A field changed and changed back by someone else is therefore not stale, and nothing that differs is ever overwritten.
3. Every row loaded in step 2 other than a context row is written with the revision just read, whether or not its fields change: its `Revision` is marked modified, as `ImportWriter` does for rows it relies on, so a change that commits between the check and the save fails the save with the plain 409. A row the target adds is protected by its primary key. A context row is never written, held or re-linked. A hold that changes nothing but `Revision` is not a change to the row.
4. A step that holds a `Reconciliation` is undone or redone only while the account has no later reconciliation, and it raises the account's `ReconcileRevision` in the same save, as a reconcile does, so of an undo and a new reconcile racing each other one fails with the plain 409.
5. No account that any row in the step other than a context row, before or after, is on may be closed or missing.
6. Every whole transaction the write leaves in existence is checked from the target images (a context row taken as it is now), as `TransactionWriter` checks one: `DateBounds`, and `TransactionShape.Check` in the new mode `Restore` with its lines and its transfer's effect. Every account, category and payee id in the target is loaded through the budget filter before it is stored. A refusal is `undo_refused`.
7. Write every field except the link: changed rows take the target's fields; rows absent now are added with their own id and every imaged field (import id, import hash, state, approval, `CreatedAt`, transfer pair, split parent); rows with no target image are removed, with no tombstone written; the step's tombstones and reconciliation follow their images, with their own ids. `ScheduledItemId` and `ScheduledDate` are never written here.
8. Links, after step 7 has been applied to every row: first clear the link of every top-level row, other than a context row, whose target link differs from its present one; then, taking those rows and each row added in id order: a target with no link ends with no link, and is not matched (the person may have unlinked it on purpose). A target with a link keeps it only if the one check `OccurrenceMatcher` applies before it links passes, which this adds as a shared predicate (the item exists, the date is a real occurrence on or after the start date or the link is to any date before the start date, kept as history (`ScheduledRules.IsLinkableDate` with `keepsEarlier`, unchanged by 4.15), the row `Fits`, and no other row, in the database or in this write, settles that occurrence); like a hand link it has no amount or name test (4.15 R2). Otherwise the row goes through `MatchAsync` as an edited row does, under the matching rules of 4.15. This is `OccurrenceMatcher.RestoreAsync`, and it is the only code undo uses to set a link.
9. Flip `IsUndone`, store beside each removed row's image the revision it had when removed, and save. An undo or redo records no new step.

`UndoJournal` is the only code that reads or writes `Rows` (recording, and step 9's rewrite); `UndoService` holds the two endpoints' logic and calls it. So that a holder of a parent row sees a split arrive under it, every write that adds or replaces split lines marks the parent's `Revision` modified (`TransactionWriter` and `ImportWriter`).

**A row's revision only rises.** A row that undo or redo re-adds starts one above the revision stored when it was last removed (step 9, or the delete that recorded the step), not at 0, so an import that planned against an earlier life of that id cannot write over it. The save override stamps this from `AppDbContext.RestoredRevisions` (transaction id to the revision to start above), which only `UndoService` fills; nothing else sets `Revision`.

Not put back, since neither changes a balance or a budget figure: a payee's suggested category (other entries move it too), and a payee created by name for a row that undo removes (it stays, unused, and can be deleted in Budget settings).

**`ShapeMode.Restore`.** `ShapeDraft` gains `IsBalancing` (default false). A row may lack a category only while Uncleared, or when it is a starting balance or a balancing row, the same as `Import`; this is what lets a balancing row on a card or loan be re-added. Every other rule is as for a hand edit. A stored row in a shape today's rules refuse cannot be restored: `undo_refused`.

**Tombstones.** Undoing a person's delete of an imported row brings the row back with its id and import id and removes the tombstone that delete wrote, in the same save; redo deletes the row and puts the tombstone back. The tombstone records the person's delete, and the delete is withdrawn: keeping both would leave a row an import can neither update nor create. An import run in between skipped the row; the next finds it by import id. A tombstone that existed before the delete is not in the step and is never touched. Removing a row during undo or redo writes no tombstone other than one in the step's images.

**Reconciled rows.** Undoing a reconcile is the explicit unlock of exactly the rows that reconcile locked: they return to Cleared, the balancing row is removed, and the `Reconciliation` record is removed, so `lastReconciledAt` goes back. Redo locks the same rows and re-adds the same balancing row and record. Undoing an unlock locks the row again. Apart from those, undo and redo never write a reconciled row: a row the step changed that was reconciled afterwards makes the step stale, because its state no longer matches.

**Approve.** Undoing an approve restores Uncleared with `NeedsApproval` true together, so a row waiting for approval is still always Uncleared.

**Undoing an allocation step.** The whole of it, from reading the present amounts to the one `SaveChanges`, runs inside `BudgetService`'s serialisable transaction, and a clash answers the plain 409. Steps 1 and 9 as above. Each allocation's present amount (a missing row counts as zero) must equal the expected amount, or `undo_stale`. Each category must still exist and still be a leaf that can hold an allocation, or `undo_refused`. The target amounts are then written under 4.6's money-in-hand rule, using the same check `PUT /budget/{month}/categories/{id}` uses, applied to the step as a whole: if afterwards Unallocated would be below zero in any month of the step or in today's month, and the step as a whole raises what is allocated, it is `undo_refused` with 4.6's words; a step that lowers what is allocated is always allowed.

**Scope.** A step belongs to one person in one budget. Nobody can undo another person's step, admin included; it answers exactly as an unknown one. Removing a person's access to a budget leaves their steps unreachable (the access filter refuses first) until they age out.

**Imports and payees.** An undo between an import's preview and its apply changes the plan or raises a held revision, so the apply refuses as 4.11 already says. An undo that restores an imported row's `ImportHash` together with its fields makes the row untouched again. A payee merged away or deleted since makes the undo `undo_stale` (the row's `PayeeId` moved) or `undo_refused` (the target's payee is gone); the Restrict foreign key turns a racing merge into the plain 409. An import that writes an allocation makes an allocation step on it stale.

**Web client.**

- One provider at the app root holds an undo stack and a redo stack for each budget page: one pair per budget and account for the account page, one pair per budget for the budget page. In memory only: never in storage, a URL or a query cache. They last for the tab and are lost on reload or sign-out. A budget's stacks are dropped when `useBudgetGone` fires for it or `useOwnBudgetsChanged` runs. Each stack keeps its newest 5 steps.
- Every accepted write from those pages that returns an `undoStepId` pushes a step with a label and clears that page's redo stack. Steps are ordered by when their requests were sent, not when the answers came. Labels are built from what was on screen and from the server's counts, with no arithmetic in the client: "added Woolworths, $45.20", "added a transfer to Savings, $200.00", "changed ...", "deleted ...", "approved ...", "marked ... cleared", "marked ... not cleared", "unlocked ...", "marked 4 cleared", "gave 3 a category", "deleted 2", "reconciled Everyday"; and for allocations "Groceries set to $450.00 in December" and "funded 4 categories in December".
- Account page: Undo and Redo sit beside Add transaction, as in the mock-up. Budget page: they sit in the headline controls, before the layout switch (mock-up approved by the owner, 1 December 2026), in all three layouts. Each is disabled when its stack is empty, while an undo or redo is running, while any write from that page is still waiting for its answer, and while a row or an allocation is being edited (title "Save or cancel the row first", or "Finish the amount first"). Enabled, the title names the step: "Undo deleted Woolworths, $45.20 (Ctrl+Z)".
- Ctrl+Z undoes; Ctrl+Y and Ctrl+Shift+Z redo; Cmd stands for Ctrl on a Mac. The keys do nothing on a held key, while a dialog is open, while the button would be disabled, and while focus is in a text-entry control (an input other than a checkbox, radio or button; a textarea; a select; editable content), where the browser's own text undo applies. This is its own `isTextEntry` check, since a row's checkbox must not block the keys.
- After an undo or redo: the step moves to the other stack; the register and every money figure refresh (all of `keys.budgetAll` for that budget); on the account page the first of `transactionIds` on screen becomes the current row, the selection clears and the reconcile panel closes; the toast says "Undone: ..." or "Redone: ..."; focus stays put.
- `undo_step_gone`, `undo_stale` and `undo_refused` show the server's detail and drop that step only. Any other refusal keeps the step. With no answer at all the client refreshes and keeps the step, since asking again is harmless.
- Fixtures answer the same statuses, codes and words: the fixture keeps a snapshot per step, answers `undo_step_gone` for an unknown id, and can be told to answer each code for the tests.
- The mock-ups (`mockups/register.html`, `mockups/budget.html`) were changed first and are the reference; their allocation labels are brought into line with the wording above.

**Tests.** Written first and watched failing.

- For each kind of change listed under Recording: the change, undo (everything as before: fields, state, links, balances, the budget month's figures), redo (everything as after), undo again. A repeated undo and a repeated redo are 200 and change nothing.
- Whole transactions: a split added by someone else to a row an earlier step edited makes that step `undo_stale`; a step that only replaced a split's lines names its parent in `transactionIds`; after any undo a split still adds up and its lines share the parent's date and account.
- Links: undoing an unlink after another row has taken the occurrence does not link both; a restored link the schedule no longer allows is re-matched; a hand link whose amount is outside half to double the item's is put back by undo (4.15); undoing an unlink of a history link (a date before the start date) puts it back; a re-fit that moved a row's link makes an earlier step on that row `undo_stale`; undoing a tick on one leg of a transfer still works after the other leg was ticked or reconciled, and leaves that other leg untouched.
- Tombstones: undoing a delete of an imported row removes its tombstone and an ingest of the same import id answers `duplicate`; redo restores the tombstone; a tombstone that existed before is untouched; an import run between the delete and its undo, then again after, lists nothing wrong; an undo makes an imported row untouched again.
- Reconcile: undo returns exactly its rows to Cleared and removes the balancing row and record; a second reconcile in between makes it `undo_stale`; a reconcile interleaved before the undo's save (`TestHost.Interceptors`) leaves one of the two refused. Undoing an unlock re-locks.
- Stale: each of another edit, a bulk change, an import, a payee merge, a pruned link and a delete, between the step and its undo, answers `undo_stale` and writes nothing. A person's own chain (add, edit, undo edit, undo add) works.
- Refused: a closed account (for a step that adds and one that removes), a deleted payee, a deleted category; the detail names no id.
- Another person's step, an unknown id, a pruned step, a step of another format and a malformed id answer the same 404 body. The isolation sweep has a case for each route.
- Races: an edit interleaved before the undo's save gives 409 and nothing changes; two undos of one step leave it undone once; a re-added row's revision is above its last.
- Keeping: beyond 20 and older than 24 hours are removed after the write; two overlapping writes at the limit both succeed; a pruning failure does not fail the write, an allocation write included; a step older than 24 hours that was never pruned is `undo_step_gone`; the keeping tests use an advancing clock; more than 2,000 rows records no step.
- Allocations: PUT and fund-underfunded each undo and redo exactly, across months; a later PUT or an import makes the step stale; undoing a decrease when the money has since been allocated elsewhere is `undo_refused` with 4.6's words; a category deleted or made a parent since is `undo_refused`; on Postgres (CI), an undo that raises one category racing a PUT that raises another cannot together take Unallocated below zero.
- Conservation: after every undo and redo in the budget tests the month's figures equal those of the state returned to.
- On Postgres (CI): add, undo, redo, undo of a plain row and of a reconcile, proving the timestamps compare equal.
- The image test, the shape test for `Restore`, and a source test that only the seven write paths call `RecordAsync` and only `UndoJournal` and `BudgetRemoval` delete steps.
- Web: the stack logic (push, cap of 5, redo cleared, request order); the keys and the text-entry rule; buttons disabled in each listed case; each code drops the step and shows the detail; no answer keeps it; stacks dropped by `useBudgetGone`; nothing written to storage.

### 4.15 Bills and pay: each occurrence settled on its own

Owner, 1 December 2026 (design approved with the defaults under Decisions). This replaces the paid-through date of 2.2 and 4.9 everywhere it is assumed, and sharpens matching. Where an earlier section and this one differ, this one wins.

**What was wrong.** Links are already per occurrence (`Transaction.ScheduledItemId` with `ScheduledDate`), so there is no schema change and no migration. The defect was in reading them: `Settlements.PaidThroughAsAt` took the latest linked date and `BillNeed` took that one date, so once a later occurrence was paid an earlier unpaid one was forgotten. Tracking each occurrence on its own exposes a second hole, closed by R3: a payment whose window holds only settled occurrences stayed unlinked even while an older one was unpaid. Two bills cannot share a category (`ScheduledRules.RequireBillCategoryAsync`), so two bills are never linked the wrong way round; amounts still matter for ordinary spending in a bill's category, for two pays competing for one deposit, and for part payments, hence R2.

**Rules.**

- **R1 Settled.** An occurrence of a bill is paid only if a transaction is linked to that occurrence. A later occurrence being paid never pays an earlier one. Nothing before the item's start date is owed, and a link to a date that is not an occurrence on or after the start date settles nothing (it is history, or dangling). Two rows linked to one occurrence count once.
- **R2 Amount.** An automatic link to an item needs the row's amount between half and double the item's, both ends included. With `a` the item's `AmountCents` (never negative) and `r` the size of the row's amount (minus `AmountCents` for a bill, `AmountCents` for a pay): `a` = 0 takes any amount; otherwise the row passes when `r >= a - a / 2` (integer division, so the half rounds up to the cent) and `r - a <= a`. The test never multiplies the row's amount, so checked arithmetic cannot overflow. These have no amount test: a hand link (`PATCH /transactions/{id}` with `scheduledItemId`); a link put back by undo (4.14 step 8); keeping a link a row already has (`MatchAsync` keeping the current link, a re-fit keeping it); and a re-fit matching a released row back to its own item (R5 step 4). A link settles the whole occurrence whatever the amount.
- **R3 Which occurrence.** For a bill payment dated `d` on an item starting `s`: the earliest unsettled occurrence due from max(`s`, `d` - 25 days) to `d` + 10 days; if there is none, the earliest unsettled occurrence due from max(`s`, `d` - 100 days) to `d` - 26 days; if there is none, the row stays unlinked. An older gap is linked by hand. A pay uses the window only (a missed pay is not owed), and takes the unsettled occurrence in the window nearest `d`, the later on a tie (a deposit exactly halfway between two unsettled occurrences takes the later), so a deposit that failed R2 does not push the next deposit onto the wrong occurrence. "Unsettled" means no other row, stored or in this unit of work, is linked to it (`LinkedDatesAsync` as today). Within one ingest or import batch, rows are matched in the batch's order, so which row takes a contested occurrence follows that order.
- **R4 Pays and choosing between items.** A pay matches automatically only when (a) its name appears in the memo or in any of the payee's names (the name shown and every `PayeeName` it answers to, 4.12) as a consecutive run of whole words, (b) the amount passes R2, and (c) the row is on the pay's account, or for a pay with no account, on a cash account. Words: split the text at every character for which `char.IsLetterOrDigit` is false, drop empty pieces, compare with `ToUpperInvariant`. A pay name with no words never matches automatically. So a pay called "Pay" does not match "PayPal" but matches "ACME PAY 0042". Among every active item a row could settle (each with the occurrence R3 gives it), the chosen one has the smallest difference `|r - a|`, then the occurrence nearest `d`, then the later occurrence, then the lowest item id (`Guid.CompareTo`).
- **R5 Re-fit when an item changes.** When an item's schedule, start date, kind, category or account changes, its links are re-fitted by `OccurrenceMatcher.RefitAsync(ScheduledItem item, ItemBefore before, DateOnly? unpaidFrom = null)`, where `before` is the item's schedule and start date as they were before the edit (`ScheduledItemService.UpdateAsync` captures it before applying the patch, `LoanRepaymentBill.SyncAsync` before `ApplySchedule`), which replaces `ScheduledRules.KeepOnlyFittingLinksAsync`. It is called from `ScheduledItemService.UpdateAsync` (only when one of those five fields differs from its stored value, with no `unpaidFrom`) and from `LoanRepaymentBill.SyncAsync` when the bill's schedule follows the terms (with `unpaidFrom` = the bill's new start date, 4.8). `LoanRepaymentBill.SetActiveAsync` moves a start date and runs no re-fit. `RefitAsync` changes the unit of work only; the caller's one `SaveChanges` stores it. In order:
  1. Load, tracked, every transaction linked to the item. For each, with the item as edited: the link **stays** if the row `Fits`, its date is an occurrence on or after the start date, and it is not a row dated before `unpaidFrom` linked to an occurrence on or after `unpaidFrom`; it **stays as history** if the row `Fits`, the date is before the start date, and it is one of the new pattern's dates when the start date is ignored, or a real occurrence of the old schedule (owner, 1 December 2026: a payment that settled an old occurrence is never re-used for a new one once the start has moved past it; when a pure move carried the start, "before the start" means before both the old and the new start); otherwise it is **released**. This pattern-date test belongs to `RefitAsync` alone, as its test of which history links to try matching again; `ScheduledRules.IsLinkableDate` is unchanged and still lets any date before the start date be kept.
  2. A released row that is reconciled: if its link is before the start date it stays as history, unchanged; otherwise the edit is refused with today's 409 ("This change would unlink a reconciled transaction dated ... from .... Unlock it first.") and nothing in the unit of work is saved, so the item and every link stay as they were. The words are not new, but the cases can be: because `Fits` gains the account rule for a pay with no account, a reconciled link to such a pay on a non-cash account no longer fits, so a later re-fit of that pay refuses where today it would not. A reconciled row is never re-matched. A second case that can newly refuse: on a loan edit, a reconciled repayment dated before `unpaidFrom` and linked to an occurrence on or after it is released by step 1 and so refuses the edit until it is unlocked.
  3. Clear the link of every released row, all of them before any matching, so no released row is blocked by another's old link.
  4. Then, in order of transaction date and then id, match each released row, except that a row dated before `unpaidFrom` is not matched. First to its own item, if it is still active and the row `Fits` it, with no amount or name test (it was linked to this item already, perhaps by hand): the old link O maps to a new occurrence N by comparing the old schedule with the new one, never by the payment's own date, under one of two rules decided once for the whole edit. **A pure move** (the same number of occurrences a year; only the day, weekday or anchor moved) shifts every link by the same number of occurrences, and **the shift is worked out from the two schedules alone**, never from today's date or from real distances between dates (`OccurrenceMatcher.PureMoveOffset`). Moving a monthly bill's day keeps every payment in its own calendar month: each occurrence pairs with the new date in the same month, whatever the two days (corrected 1 December 2026; an earlier draft used 15-day thresholds, which left a fully paid bill moved from the 15th to the 31st overdue). For a schedule every N months on a day (quarterly, six-monthly, yearly) only the months set the direction: the month difference (new month position less old within the N-month cycle) is brought into a half-open interval of N months around zero, at exactly half a cycle the sign of the raw difference deciding, and the old occurrence in month m pairs with the new occurrence in month m plus that difference, on the new day. A move from the end of the month to the start counts as earlier in the same month, so the new first-of-the-month date shows as due; an owner whose biller only slipped the date by a day sets the start date to the next one due. For a schedule every n weeks: the new anchor less the old, brought into a half-open period of 7n days around zero. At exactly half a cycle the sign of the raw difference decides (a fortnightly anchor a week later moves every payment a week later). Offset days count in both. The offset is antisymmetric: from new to old it is exactly minus the offset from old to new, so a move followed by the opposite move returns every link, the start date and `nextDue` exactly, whatever the day it is done. The first old occurrence on or after the old start date pairs with the new occurrence at that offset, and every other old occurrence with the new one as many occurrences away, counted in each schedule. A schedule on the nth weekday of the month, or twice a month, has no nominal position: it maps as a change of frequency and its start date is not carried. When the same edit left the start date alone (absent, or sent back unchanged, as the bill form does), the start date moves with the schedule by as many days as the first old occurrence on or after it moves to its counterpart, so a start on that occurrence lands on the counterpart and a start some days before it stays the same distance before, and never on or before the counterpart of the old occurrence before it (`OccurrenceMatcher.StartAfterPureMove`, set by `ScheduledItemService.UpdateAsync` only; `LoanRepaymentBill.SyncAsync` keeps its own start rules). Old and new occurrences then pair off exactly, one for one: no new occurrence appears without a counterpart (no arrear for a date nothing ever owed) and no old payment's counterpart falls before the start. The start may move a few days either way; nothing is owed or forgiven by it, because the pairing is exact. Links on or after the old start date are then paired, not history. When the owner changed the start date in the same edit, that date stands and the rules below apply. **A change of frequency** maps O to the new occurrence nearest it (the earlier on a tie) only when O is itself the old occurrence nearest that one (the earlier on a tie). Either way N is taken only when O is an occurrence of the old schedule on or after the new start date and N is on or after the start date and unsettled; otherwise the occurrence R3 gives, still with no amount or name test. So a pure move with the start left alone keeps every payment linked, as many occurrences settled, and as many unpaid ones, each in its corresponding place; a hand link to an old gap beyond R3's 100-day fall-back, or to an occurrence paid well ahead, stays attached; and surplus rows after a change to a longer period do not spread onto future occurrences. If that gives none, the ordinary automatic match over the other active items (R2 to R4). No two rows take one occurrence, because each match sees the links set before it.
  5. A released row, other than a reconciled row kept by step 2, that took nothing goes back to its old link, as history, if that link was before the start date and the row still `Fits` the item; otherwise it ends unlinked. So after a re-fit no row is linked to a bill or pay it does not fit.
  - The matcher caches untracked copies of the items (`ItemsAsync`). A re-fit uses the edited, tracked instance in place of the cached copy with the same id, for every match it runs, so the edit is what is matched against.
  - `LoanRepaymentBill.SyncAsync` and `AccountCreation.AddAsync` are static and gain an `OccurrenceMatcher matcher` parameter; their callers (`AccountService`, `ImportWriter`) take the scoped matcher from dependency injection and pass it. `AddAsync` only creates a bill, so it never re-fits, but it passes the matcher through.
  - Consequences, each tested: moving a bill's day or weekday with the start date left alone shifts every payment by the same number of occurrences and carries the start date with them, hand links outside the amount band included, with the same occurrences settled and unpaid in corresponding places, across February and 30-day months (the next due is the old next due's counterpart); a change to a longer period keeps only the payments whose old occurrence is nearest a new one; moving the start date forward turns earlier links on pattern dates into history and settles nothing new; moving it back counts history links on pattern dates as settled again, and releases (or, for a reconciled row, refuses) the other links that are now on or after the start date; a move and its reverse return every link, the start date and the next due exactly, on any edit day; a payment that settled an old occurrence now before a start date the owner typed stays as history and is never re-used for a new occurrence.
  - Step 5, `unpaidFrom` and the echo rule of 4.8 are stop-gaps for `StartDate` meaning both where the schedule begins and the date nothing is owed before; they go when that is split (`TODO.md`).
- **R6 A pay still to come.** A pay occurrence is still to come if it is on or after today, on or after the start date, and not linked. The coming-up strip, expected rows, `pays[].nextDate`, a pay's `nextDue` and the Runway's pays all use this one rule.

**Engine** (2.2, 2.3, 2.6). `BillNeed(Money amount, Schedule schedule, DateOnly owedFrom, IEnumerable<DateOnly> settled)` replaces `BillNeed(amount, schedule, DateOnly? paidThrough)`; the `PaidThrough` property goes, `OwedFrom` and `Settled` (a set) replace it. With Unpaid(from, to) as in 2.2 (empty for a reversed window): `NextUnpaid()`; `NeededForMonth` as in 2.2; `OverdueBefore(date)` = amount x |Unpaid(`owedFrom`, date - 1 day)|, zero for `DateOnly.MinValue`; `DueInPeriod(period)` = amount x |Unpaid(period start, period end)|. `SetAsideInPeriod` and `PlanFigure` are unchanged. `FundedAhead` is unchanged: it already charges `OverdueBefore(monday)` in week 0 and `DueInPeriod` in each week. The `Need` and `NowFigure` comments that speak of a paid-through date are reworded to the settled set.

**`Settlements`** (`src/Api/Scheduled/Settlements.cs`). Removed: `PaidThroughAtStartOf`, `PaidThroughAsAt`, `PaidThroughNow`, both `LatestSettled` overloads (their one caller moves to `PaidUpTo`), and `IsLinked` (renamed). Added, each about one item:

| Method | Meaning |
|---|---|
| `SettledAtStartOf(item, month)` | dates linked by transactions dated before the month's first day |
| `SettledAsAt(item, asAt)` | dates linked by transactions dated on or before `asAt` |
| `SettledNow(item)` | every linked date, whatever the transaction's date |
| `IsSettled(itemId, occurrence)` | some transaction, whatever its date, is linked to the occurrence |
| `Unsettled(item, from, to)` | the item's occurrences from the later of `from` and its start date to `to` that are not `IsSettled`, ascending; empty when that window is reversed. The one still-to-come rule: callers asking about a pay pass a `from` no earlier than today (R6); a bill's overdue entries pass its start date |
| `PaidUpTo(item, asAt)` | with the set `SettledAsAt(item, asAt)`, the occurrence just before the first unpaid occurrence on or after the start date; null when that first unpaid one is the first occurrence on or after the start date. A display figure only: it feeds the existing `bill.paidThrough` (no contract change) and nothing is worked out from it |

Which set each figure uses. The rule: **a month's own figure takes the set at the month's start (the invariant of 2.2); a figure that compares what is owed with a balance takes the set as at the end of the month the balance is for; a list of what is still to be paid takes it as it stands now.** Every call site names which one.

| Figure | Set |
|---|---|
| Needed for the month (`neededCents` at the month scale, `monthNeededCents`), `underfundedCents`, `status`, fund underfunded, `funding.toNeededCents` and `overfundedCents`, the Week and Fortnight Now figures | `SettledAtStartOf(viewed month)` (`BudgetSnapshot.NeedsForMonthFigure`) |
| The Year Now figure, a category's `dueDate`, Runway cells, `bill.paidThrough` | `SettledAsAt(viewed month's last day)` (`BudgetComputation.Needs`; `PaidUpTo`) |
| `fundedAhead`, `fundedWeeks`, the Runway's `fundedUntil` | `SettledAsAt(today's month's last day)` |
| `nextDue` (scheduled items, `bill.nextDue`, a loan's `loan.nextDue` in `GET /accounts`), `pays[].nextDate` and `weeksToPay`, `comingUp`, expected rows, Runway pays | `SettledNow` and `Unsettled` |

`ScheduledRules.NextDue`: a bill, `new BillNeed(amount, schedule, item.StartDate, SettledNow(item)).NextUnpaid()`; a pay, the first of `Unsettled(item, today, DateBounds.Max)`. This closes the two follow-ups about funded ahead counting payments dated later this month and the Runway's first cell differing from the strip: both are by design under the rule above, and the tests pin them.

**Matcher** (`src/Api/Scheduled/OccurrenceMatcher.cs`).

- `Fits` gains R4's account rule for a pay with no account (money in on a cash account only), beside the existing rule for a pay with one; it takes the row's account group, which the matcher loads once per unit of work. So the rule holds for hand links, a re-fit and undo as well as automatic matching. `LinkAsync`'s refusal for a pay reads "Only income or uncategorised money in on a cash account can settle {name}." when the pay has no account.
- `MatchAsync` keeps a row's current link exactly as today (the row fits; if the date changed, the occurrence is in the window for the new date). Otherwise it clears the link and links the row by R2 to R4; `EarliestUnsettledAsync` gains R3's bounded fall-back for a bill and the nearest occurrence for a pay.
- `NameMatchesAsync` uses R4's whole-word test over the memo, the payee's name and every `PayeeName.Name` as the unit of work now stands.
- `ScheduledRules.IsLinkableDate(item, date, keepsEarlier)` is unchanged: with `keepsEarlier` any date before the start date may stand. It stays the shared predicate for `LinkAsync` (without `keepsEarlier`) and `RestoreAsync`.
- `ScheduledRules.KeepOnlyFittingLinksAsync` is removed; `RefitAsync` is its only replacement.
- A duplicate link now costs an occurrence (the gap it leaves is owed), so any new code that writes links on several rows in one save needs a test that interleaves it with a transaction write (`TestHost.Interceptors`).
- Batching the matcher's queries is not part of this change.

**Undo** (4.14). `RestoreAsync` puts a target link back with no amount or name test when the shared predicate passes; its fall-back to `MatchAsync` uses these rules. A re-fit is not recorded; when it moves or clears a link, an earlier step on that row is `undo_stale`, because the step's images include the link.

**Importer and ingest.** They reach the matcher only through the paths they use today (`IngestService` and `TransactionWriter`'s apply steps). An imported or ingested row outside the amount band is no longer linked. `ImportHash` does not cover links, so a re-run plans nothing new because of this change.

**Upgrade.** No data changes and nothing is re-judged when this version is deployed: existing links stay as they are, inside the amount band or not. A gap that the paid-through date hid (an occurrence before a paid one with no link) now shows as overdue in Needed, the strip, the Runway and funded ahead. A false one is cleared by linking its payment by hand, or by moving the bill's start date past it.

- While any gap exists, the bill asks for the unpaid occurrences up to the month's end (2.2's first branch) and stops spreading the next occurrence over the months to it. Example: 1,140.00 six-monthly, due 15 January and 15 July, January 2026 never linked and July 2026 paid, 950.00 carried into December 2026. Before, December needed ceiling((1,140.00 - 950.00) / 2) = 95.00; now it needs 1,140.00 - 950.00 = 190.00, and January 2027 asks for both the 2026 gap and the 2027 occurrence (2,280.00 less what is carried in).
- Past months' Needed, Underfunded, `status` and funding figures can change, because they are worked out again from the new settled sets. Balances, allocations, Unallocated and the importer's Available comparison do not change.
- Some gaps have no lasting cure beyond moving the start date, and sit beside the left-out list: a bill paid as a split line (split lines are never linked); one payment covering two occurrences (it can settle only one); payments routinely outside half to double (each must be linked by hand).

**Decisions** (owner, 1 December 2026, defaults taken).

- The amount band is half to double the item's amount, both ends included.
- Existing gaps are allowed to surface as overdue after the upgrade, with no data change.
- A payment that settled an old occurrence is never re-used for a new one once the start has moved past it (changed 1 December 2026; it used to say a payment up to 10 days before a hand-edited first date may settle it).
- A loan's `nextDue` sent back unchanged and before today rebuilds its schedule from today when the frequency changes, dismissing an old gap (4.8).
- A pay with no account matches on cash accounts only.
- A genuinely skipped occurrence is dismissed by moving the start date past it; there is no skip record.

**Left out on purpose** (each stays in `TODO.md`): an amount per occurrence; one payment settling several occurrences; a skip record; an "amount varies" switch that turns R2 off for an item; sweeping unlinked rows into a bill when it is created or its start date moves back; a unique index on (item, occurrence), since a swap of links inside one save (a re-fit, an undo) would break it; batching the matcher's queries; splitting `StartDate`'s two meanings (where the schedule begins, and the date nothing is owed before).

Known gap beside that list (review, 1 December 2026): changing a bill to a **shorter** period with its past start date unchanged makes every new in-between occurrence overdue. Example: 480.00 six-monthly from 14 January 2026, paid January and July, changed on 1 December to 80.00 monthly: December's Needed is 800.00 (August to December 2026, less nothing carried). The cure today is to move the start date; the bill form should ask for the next due date when the frequency changes (`TODO.md`, not built).

**Web client.** No contract change: every field keeps its name and shape, and the client works out none of these figures. The explain panel's "Paid up to" shows `bill.paidThrough` or "None" (4.9), never "Not paid yet". The fixtures (`src/web/src/api/fixtures/index.ts`) state no paid-through or matching rule from links (a bill's `paidThrough` is a fixed value, `nextDue` is stored on the item, a hand link takes any occurrence), so they need no change; any fixture added for this must follow the rules above and compute no schedule dates.

**Tests.** Written first and watched failing; budget tests use `FixedDateApp`.

- Engine (`tests/Engine.Tests/Needs`): a later occurrence paid does not pay an earlier unpaid one; an unpaid occurrence before a paid one is asked for in every later month until it is settled; a bill settled without gaps needs what it did with the paid-through form (each of the 2.2 required tests run through both shapes of input it can be given); nothing before `owedFrom` is owed, and a settled date before it changes nothing; a bill starting three months ahead needs a quarter of its amount this month (2.2); a reversed window is empty, not a throw; funded ahead charges a gap before this week in week 0 and a gap inside the walk in its own week; `NextUnpaid` is the first gap.
- Matching (API): a bill payment under half or over double the amount is not linked, and the four boundary cents are (for 100.00: 49.99 not, 50.00 linked, 200.00 linked, 200.01 not; for 100.01, 50.00 not and 50.01 linked); a zero-amount item takes any amount; a hand link takes any amount; a payment with nothing left in its window settles the oldest unpaid occurrence; the fall-back reaches an unpaid occurrence 100 days before the payment but not one 101 days before; an extra payment with nothing unpaid stays unlinked; a pay called "Pay" does not match a "PayPal" refund but matches "ACME PAY 0042"; a pay with no account matches only on a cash account, by hand as well; of two pays that fit, the closer amount wins, then the nearer occurrence, then the later, then the lower id; a deposit exactly halfway between two unsettled occurrences takes the later; a pay matches through any name its payee answers to; a fortnightly pay whose deposit was above double stays unlinked, the next deposit links to its own occurrence (the nearest), not the missed one, and no occurrence that has landed shows as still to come; a link to a date that is not an occurrence on or after the start date settles nothing in any figure.
- Re-fit: moving a bill's day moves its payments; a hand link outside the band survives moving the bill's day; a link made before the upgrade (outside the band) survives an unrelated edit of the item; moving the start date forward keeps earlier payments as history and settles nothing new; moving it back settles pattern-date history links again; a payment whose occurrence moved before the new start date is matched again; a released payment, other than a reconciled one kept by step 2, that takes nothing is unlinked, or stays history when its old link was before the start date and it still fits; 80.00 monthly on the 14th with the January 2026 gap cured by hand by a payment dated 1 December 2026, then the day moved to the 15th: 15 January 2026 is still settled; the same bill prepaid by hand two months ahead (a payment dated 1 December 2026 linked to 14 February 2027), then the day moved to the 15th: 15 February 2027 is settled and no nearer occurrence is; after a category change no row is linked to a bill it does not fit; a reconciled payment is never re-matched, and a re-fit refused on a reconciled row leaves the item and every link unchanged; payments are re-matched in date order and no two take one occurrence; a name-only or amount-only edit moves no link; the re-fit sees the edited item, not the matcher's cached copy; after a transaction write interleaved before a re-fit's save (`TestHost.Interceptors`), both requests succeed, an occurrence linked twice counts once in every figure, and a link to a date that is no longer an occurrence settles nothing (the re-fit is not serialised against transaction writes; `TODO.md`); on a loan edit, a reconciled repayment dated before `unpaidFrom` and linked to an occurrence on or after it refuses the edit with 409 and changes nothing.
- Loans: a next-due date the owner typed is not settled by an earlier repayment, and no repayment dated before it is left linked to it or to a later occurrence; reopening a loan re-matches nothing; the echoed `nextDue` test of 4.8 (weekly 250.00 from 5 January 2026 with one gap, changed to monthly 1,000.00 on 1 December 2026: no arrears, no released repayment unlinked and overdue).
- Budget (`FixedDateApp`): a missed occurrence stays in Needed, the strip, the Runway's first cell and funded ahead after a later one is paid; paying during the month still never moves that month's Needed; a payment dated later this month is not charged again by funded ahead (which also confirms the engine's month activity includes rows dated later in the month); a payment dated next month leaves its occurrence charged in the Runway and absent from the strip; `bill.paidThrough` stops before the first unpaid occurrence; a pay not received earlier this week is not in the Runway's first period or the strip; a viewed month wholly before today lists no Runway pays; the upgrade example above (190.00 in December).
- Undo: a hand link outside the amount band is put back; undoing an unlink of a history link puts it back.
- Importer: an imported row outside the amount band is not linked, and a re-run plans nothing.

## 5. Web client

`src/web`: React 18, TypeScript strict, Vite, React Router, TanStack Query. No component library. Headless primitives are allowed for accessibility (dialog, popover, combobox). Styling is plain CSS with custom properties.

- `mockups/` is the design. Port its tokens (`mockups/assets/dosh.css`), its layouts and its exact behaviours; do not redesign. UI labels come from one module (`src/web/src/labels.ts`); the app name comes from `/auth/config`.
- Money is integer cents end to end. One `formatMoney(cents)` (en-AU, real minus sign) and one `parseAmountEntry(text, currentCents)` that implements "type a sum" without floating point.
- One typed API client module mirrors section 4. Until an endpoint exists the client is developed against fixtures behind the same interface.
- Australian English in every string. No YNAB wording.
- Tests with Vitest for the money functions and anything else with logic.

## 6. Configuration

Every setting can also be given as `NAME_FILE` pointing at a file.

`APP_NAME`, `DB_HOST`, `DB_PORT`, `DB_NAME`, `DB_USER`, `DB_PASSWORD`, `AUTH_PASSWORD_ENABLED` (default true), `OIDC_ISSUER`, `OIDC_CLIENT_ID`, `OIDC_CLIENT_SECRET`, `OIDC_SCOPES` (default `openid profile email`), `OIDC_LABEL` (button text, default "Single sign-on"), `OIDC_AUTO_CREATE` (default false), `TRUSTED_PROXIES`, `DATA_DIR` (default `/config`, holds the data-protection keys), `TZ`.

OIDC is on when `OIDC_ISSUER` and `OIDC_CLIENT_ID` are both set.

`TRUSTED_PROXIES` is a comma-separated list of addresses and CIDR ranges whose forwarded headers are believed. Unset, it is loopback (`127.0.0.0/8`, `::1/128`), the private IPv4 ranges (`10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`) and the IPv6 unique local range (`fc00::/7`), and start-up logs a warning saying any private address is believed. A malformed entry stops start-up, and so does a value that yields no entries (for example `,`), because an empty list would believe every address. Set it to the reverse proxy's own fixed address, not a whole Docker network (4.1d).

Start-up also stops when `AUTH_PASSWORD_ENABLED` (or the app's own setting) has password sign-in off and single sign-on is not set up (4.1d).

### 6.1 Logs

The container writes its log to standard output, one line per entry: `Dec 01 07:42:11.305 WRN Request refused method=POST path=/api/... status=409 code=import-stopped ms=842 user=<id> trace=<id> area=Requests`. That is the local time (honouring `TZ`) with milliseconds, a three-letter level (`TRC`, `DBG`, `INF`, `WRN`, `ERR`), the message, then named values as `key=value` (quoted when a value has a space), with `area` (the last part of the logger's category) last. An exception adds its type and stack trace on the following indented lines, and inner exceptions after `--->`. A line is one physical line whatever a client sends: every control character and U+0085, U+2028 and U+2029 in a value or a framework message is written as `\uXXXX` (in both formats), and a logged path is cut at 200 characters with `…`.

Two settings, each also accepted as `NAME_FILE`:

- `LOG_LEVEL`: `trace`, `debug`, `information` (default), `warning` or `error`. Any other value stops start-up with a message naming the setting. Every `Microsoft.*`, `System.*` and `Npgsql*` category is held at Warning at every level (Entity Framework at Critical; data protection at Error at `information` and above), so the default output is the app's own lines. At `debug` and `trace` only a fixed list opens below Warning, at Information and Debug respectively: Entity Framework's command and migration categories (SQL text, never parameter values), the cookie authentication handler, data protection and `Microsoft.Hosting.Lifetime`. Every other framework category stays at Warning, because below it they quote query strings, headers and request lines. The framework's `Logging` configuration section (`Logging__...`) is not read: these two settings are the only way to change what is logged.
- `LOG_FORMAT`: `text` (default) or `json`, one JSON object per line with `time`, `level`, `area`, `message`, each named value as a field, and `exception` as `{ type, stackTrace }`.

What is logged: a start-up summary once the app has started (name and version, the database's provider, host, port and name, how many migrations this start applied and the latest, the data directory and whether sign-in keys are kept there, which sign-in methods are on with the single sign-on issuer's host only, the port); one line for each `/api` request refused or failed (method, path, status, problem `code`, duration, user id, and the `traceId` the problem body carries; 401 and 404 at Information, other 4xx at Warning, 5xx at Error, successes at Debug only, `/api/health` never); an unhandled exception once at Error, with the client still answered with a problem-details 500 carrying the same trace id (a request the server could not read is answered with its own 4xx and logged as a refusal); a start-up that cannot reach or migrate the database, or a host that fails, as one Error line with a fixed hint and the exception's type and stack, then a non-zero exit; and events at Information by id and count only: password sign-in succeeded (user id), failed or throttled (client address), sign-out, a person created, disabled, re-enabled, made or no longer admin, given or removed from a budget, a budget created or deleted, and a YNAB import's plans listed, preview and apply (counts of accounts, categories and transactions to create, update and delete), stop or refusal (status and code).

Sign-in hardening (4.1d) adds to this: whether the key files are owner-only on the data directory line, a trusted-proxies line (with a warning when the setting is unset) and a warning for a stored client secret that cannot be read, in the summary; a fixed Error line naming the setting for each start-up refusal (no way to sign in, a malformed `TRUSTED_PROXIES`); and the events signed out everywhere (user id, rows removed), forwarded headers ignored (remote address only), key files not owner-only, session rows not removed, settings reload failed (each by type name) and provider test throttled.

What is never logged, at any level: an exception's message, amounts, payee names, memos, account, category or budget names, import tokens, passwords, client secrets, invite tokens, cookies, request or response bodies, query strings, a database user or password, or any username (people are named by id).

## 7. Container and CI

One image: the API serving the built web client from `wwwroot`. It listens on 8080 as a non-root user and exposes `/api/health`. GitHub Actions builds and tests on every push and pull request, runs the API tests a second time against a Postgres service, and publishes `ghcr.io/<owner>/<repo>` on pushes to `main`.

## 8. Not in this pass

Bank file import, the loan page, bank links, native apps. (The Runway and Board layouts, several budgets (4.10) and the YNAB import (4.11) and undo and redo (4.14) were added after the first pass.)

## 9. Work packages

Wave 1, in parallel, each in its own git worktree, each touching only its own paths:

| Package | Owns | Delivers |
|---|---|---|
| E1 | `src/Engine/Scheduling`, `src/Engine/Needs`, `src/Engine/YearMonth.cs`, matching test folders | 2.1, 2.2, 2.3, 2.6 |
| E2 | `src/Engine/BudgetMaths`, `src/Engine/Loans`, matching test folders | 2.4, 2.5 |
| A1 | `src/Api/Accounts`, `Categories`, `Transactions`, `Ingest`, `Payees`, `Settings`, matching test folders | section 3 entities for those (including `ImportTombstone`, and the `ScheduledItemId` and `ScheduledDate` columns, unused until wave 2), 4.2, 4.3 (not scheduled items; `need` is only ever weekly, monthly or null in wave 1), 4.4 (`expected` is an empty list in wave 1), 4.5, 4.7 |
| A2 | `src/Api/Auth`, `tests/Api.Tests/Auth` | `User`, 4.1 including the user endpoints, section 6 sign-in settings |
| W1 | `src/web` | section 5: scaffold, tokens, sign-in and first-run pages, app shell with the accounts panel, Budget (List) and Accounts pages against fixtures |

E2 needs `YearMonth`, which E1 owns: E2 defines its inputs with an `int` yyyymm month key and the coordinator joins them after the merge.

Wave 2, after wave 1 merges: scheduled items and the budget endpoints (4.3, 4.6) joining the engine to the data; the Postgres migration; wiring the web client to the real API; then review of each package.

## 10. Decisions for the owner to confirm

0. Everything tagged **(coordinator)** above, and the spec review changes of 30 November 2026: bills track a paid-through date, `OIDC_AUTO_CREATE` defaults to false, deleted imports leave a tombstone, uncategorised cash spending counts as overspending until categorised.
1. ~~Weekly and monthly needs ignore carry-over~~ Decided 30 November 2026: each weekly or monthly need has a mode, top up (default) or set aside; bills are unchanged (2.2).
2. ~~Monthly needs at the Week and Fortnight scales~~ Decided 30 November 2026: spread evenly across the month's weeks, bills included (2.3).
3. ~~The definition of funded ahead~~ Confirmed 30 November 2026: "if I had no more pays, how many weeks could I cover" (2.6). An empty budget shows no figure, not the cap.
4. ~~`FutureDraw`~~ Confirmed 30 November 2026, with a hard stop: an allocation that would take Unallocated below zero is refused (4.6).
5. ~~Fund underfunded order~~ Decided 30 November 2026: each category has a priority of three levels and the most critical are funded first (4.6).
6. Sqlite for tests, Postgres in production (section 3).
7. ~~Nesting depth~~ Confirmed 30 November 2026: group, category, line item is deep enough.
