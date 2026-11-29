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
- `BillNeed(amount, schedule, paidThrough)`: a bill is rarely debited on its exact due date, so the engine never infers "paid" from dates or balances; the API tells it which occurrences real transactions have settled (section 3, `Transaction.ScheduledDate`).
  - **The month's figure is worked out from where things stood when the month began** (owner, 30 November 2026): `carry` is the category's carry-over into the month, floored at zero, and `paidThrough` is the latest occurrence settled by a transaction dated before the month's first day (or, for a bill never paid, the day before its `StartDate`). Nothing that happens during the month changes that month's figure, so paying a bill, early, late or on the day, never moves it, and it cannot depend on whether the user paid or allocated first.
  - Let `next` be the first occurrence after `paidThrough`.
  - If `next` is in this month or earlier (due now or overdue): needed = max(0, amount x number of occurrences from `next` to the end of this month - carry).
  - Otherwise: n = number of months from this month to `next`'s month inclusive; needed = ceiling((amount - carry) / n), floored at zero.
  - No occurrence ever: needed = 0.
  - There is no `settledEarlier` input any more; the start-of-month rule replaces it.
  - Required tests, each asserting the same figure before and after the payment is recorded: 1,140.00 six-monthly with 950.00 carried in, paid on the 15th of its due month, needs 190.00 that month and 190.00 the month after; 80.00 monthly on the 14th, October funded but unpaid, paid 5 November, needs 80.00 for November; paid a month early (due 20 June, paid 28 May) leaves May's figure unchanged; never paid and overdue from an earlier month; a fortnightly bill in a three-occurrence month.
  - The Week and Fortnight Now figures are shares of this month figure (2.3), so they are fixed at the start of the month too. The Year figure, `nextDue`, expected rows, the Runway and funded ahead use the paid-through date as it stands now, since they describe what is still to come.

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
- **Overdue bills come first.** A bill's unpaid occurrences dated before the Monday of today's week (from the first occurrence after `paidThrough`) are charged in week 0, on top of that week's own need, in both the per-category and overall walks. Otherwise money owed to a late bill would be counted as covering future weeks.
- **Overall:** pool = sum of positive current-month available balances of categories that have a need, plus `max(0, Unallocated + FutureDraw)`. `Unallocated + FutureDraw` is the cash in hand that the current and earlier months have not allocated, so it includes money already allocated ahead (the pay that lands at the end of one month to fund the next) without counting any future income. Walk forward week by week adding every category's weekly Now need; the answer is the number of whole weeks fully covered, and the date that run ends. Cap the walk at 104 weeks.

**(coordinator)** This is the first concrete definition of the owner's "how many weeks can I budget forward".

## 3. Data model

EF Core entities, one folder per feature under `src/Api`. Ids are `Guid`. Money columns are `long` cents and end in `Cents`. Dates are `DateOnly`; months are stored as an `int` yyyymm.

| Entity | Fields beyond Id |
|---|---|
| `User` | Username (unique, case-insensitive), DisplayName, PasswordHash?, OidcIssuer?, OidcSubject? (unique together), IsAdmin, IsDisabled, CreatedAt |
| `Account` | Name, Group (`Cash, Credit, Loan, Tracking`), TrackingKind? (`Property, Super, Investment`), PaymentCategoryId?, IsClosed, SortOrder |
| `CategoryGroup` | Name, SortOrder |
| `Category` | GroupId, ParentId? (a line item under a category; one level only), Name, Kind (`Normal, CardPayment, LoanPayment`), Priority (`Critical, Important, Flexible`), SortOrder, IsHidden |
| `Payee` | Name (unique, case-insensitive), LastCategoryId? |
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

Rules enforced in the API, each with a test:

- Unique index on (AccountId, ImportId) where ImportId is not null.
- A split parent has no category; its children (`SplitParentId` set) carry the categories and their amounts add up to the parent. Balances and running balances sum only rows whose `SplitParentId` is null, so a split is counted once. Engine ledger entries are the rows that are not split parents, so each split line is counted once there too.
- A transfer is two rows sharing a TransferPairId, created, edited and deleted together, in one database transaction.
- Deleting a transaction that has an `ImportId` writes an `ImportTombstone` in the same database transaction, so the importer never brings it back.
- Allocations go to leaf categories only. A payment category has no parent and no line items.
- A category has at most one need, counting both `Need` rows and bills (`ScheduledItem` with a category).
- A Reconciled transaction rejects every change except an explicit unlock.
- A CardPayment or LoanPayment category cannot be deleted or hidden while its account exists. It is created with the account.
- An account's group cannot change once it has transactions. It can close only at a zero balance. Nothing deletes an account with history.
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
| POST `/auth/logout` | | 204 |
| GET `/auth/me` | | `{ id, username, displayName, isAdmin }` or 401 |
| GET `/auth/oidc/start?returnUrl=` | | redirect to the provider |
| GET `/users` (admin) | | `[{ id, username, displayName, isAdmin, isDisabled, hasPassword, hasOidc }]` |
| POST `/users` (admin) | `{ username, displayName, password?, isAdmin }` | the user |
| PATCH `/users/{id}` (admin) | `{ displayName?, isAdmin?, isDisabled?, password? }` | the user; the last enabled admin cannot be demoted or disabled |

Rules:

- Cookie session: HttpOnly, SameSite=Lax, Secure when the request is HTTPS, 30 days sliding. The default authorisation policy is "an authenticated user", not tied to a named scheme. An unauthenticated `/api` call gets 401 and an authenticated but forbidden one 403; neither redirects.
- Passwords: Argon2id, per-user salt, parameters stored with the hash, minimum 10 characters. Failure responses and timing do not reveal whether the username exists.
- Throttling: an attempt is reserved against its limits before any database or hashing work, so parallel requests cannot outrun the limit. Limits are per (username, client address) and per client address, so a stranger cannot lock a user out from elsewhere. Password hashing runs under a concurrency cap and answers 429 when saturated, since each hash holds about 19 MiB.
- Changing or resetting a password, or disabling a user, ends that user's existing sessions.
- A refused OIDC sign-in redirects to `/login?error=<code>` with one of `oidc_no_account`, `oidc_disabled`, `oidc_failed`, `oidc_setup_required`. The sign-in page shows a message for each.
- OIDC: standard code flow with PKCE against `OIDC_ISSUER`. A user is identified by the pair (issuer, `sub`) and by nothing else: never link or match on username or email. No provider is named or special-cased.
- Who gets an account. `OIDC_AUTO_CREATE` defaults to **false**: an unknown OIDC identity is refused with a clear message. When true, any identity the issuer accepts gets a non-admin account, so it is only safe when the provider itself limits who can use this client.
- First user. Whichever way it happens, creating the first user is one database transaction that also inserts the unique `Setting` key `setup_complete`; a second concurrent attempt fails on that key. With password sign-in enabled the first user comes from `/auth/setup`. When password sign-in is disabled and there are no users, the first successful OIDC sign-in becomes the admin under the same guard, whatever `OIDC_AUTO_CREATE` says. When password sign-in is enabled and there are no users, OIDC sign-in is refused until `/auth/setup` has created the first user, so a stranger at the provider cannot claim the instance before its owner does.
- The OIDC callback path is `/signin-oidc`, outside `/api`, because the provider may post to it as a form and the request guard would reject that under `/api`.
- `returnUrl` is honoured only if it starts with a single `/` and its second character is neither `/` nor `\`; anything else becomes `/`.
- Forwarded headers are honoured only from the proxies in `TRUSTED_PROXIES` (comma-separated addresses or CIDR ranges; default: loopback and the private IPv4 ranges).
- Settings are read through options when a request needs them, not captured while services are being registered, so the test host can supply them.

### 4.1a Sign-in settings in the app

Owner, 30 November 2026: users and single sign-on are set up in the app's admin settings, not only in the container's environment.

**Where settings live.** `AUTH_PASSWORD_ENABLED` and the `OIDC_*` values can each come from the environment or from the database. The environment wins: a value set there is shown in the app as "set by the server" and cannot be changed in the app. Anything not set in the environment is editable by an admin and stored in `Setting` rows. This keeps a container-only deployment working exactly as before and gives a way back in if the app's own settings are wrong (set `AUTH_PASSWORD_ENABLED=true` in the environment and restart).

**The client secret** is stored encrypted with the data-protection keys under `DATA_DIR` and is write-only: no endpoint ever returns it, only whether one is set. If the keys are lost the secret must be entered again.

**Endpoints, admin only.**

| Method and path | Body | Returns |
|---|---|---|
| GET `/auth/settings` | | `{ passwordEnabled: V<bool>, oidc: { issuer: V<string>, clientId: V<string>, scopes: V<string>, label: V<string>, autoCreate: V<bool>, secretSet: bool, secretFromEnvironment: bool, callbackUrl } }` where `V<T>` is `{ value, fromEnvironment }` |
| PUT `/auth/settings` | any of `passwordEnabled`, `oidc.issuer`, `oidc.clientId`, `oidc.clientSecret`, `oidc.scopes`, `oidc.label`, `oidc.autoCreate` | as GET; 409 for a field set by the environment |
| POST `/auth/settings/test` | `{ issuer }` | `{ ok, detail }`: fetches the issuer's discovery document |

Rules:

- **The issuer is pinned.** The discovery document's `issuer` must equal the configured issuer exactly; this is checked when settings are saved, by the test call, and at every discovery refresh. A token is accepted only if its `iss` equals the configured issuer. (Otherwise a provider someone controls could publish the real provider's issuer string and sign tokens for any linked user.) This applies however the issuer was configured, environment included.
- **Changing the issuer clears the stored client secret** unless the same request supplies a new one, so the old secret is never sent to a new host.
- **Sensitive changes need a fresh sign-in.** Changing the issuer, client id, secret, `passwordEnabled` or `autoCreate`; connecting or disconnecting single sign-on; and in user management creating a user, setting anyone's password, granting admin or re-enabling a user (`POST /users` and `PATCH /users/{id}` take `currentPassword` for this) require the password to be re-entered in the same request (`currentPassword`), or for an account with no password a single-sign-on round trip that asks the provider to re-authenticate (`max_age=0`). That round trip re-issues the session with a server-set `reauth_at` claim taken from the validated ID token's `auth_time`; the settings request checks that claim is no more than five minutes old and trusts nothing the client sends about it. `GET /auth/oidc/reauth/start?returnUrl=` begins it. Connecting single sign-on needs the same proof before it starts (see below); the link round trip is also made with `max_age=0`, and no password is ever sent on a GET. A stolen session cookie alone cannot change who the app trusts.
- **Changes take effect without a restart.** The OIDC scheme is added, reconfigured or removed at run time and its cached options and discovery document are dropped. Each saved change bumps a settings version; the version is carried in the protected sign-in state and a callback started under an older version is refused.
- **Outbound requests.** The issuer must be an absolute `https` URL (plain `http` only for a loopback host). Private network addresses are allowed, since a self-hosted provider usually lives on the same network. Link-local, cloud metadata and unspecified addresses are refused, and the rule is checked against the address actually connected to, not just the name, for the test call, the discovery fetch, the key set and the token endpoint. The test call fetches only `<issuer>/.well-known/openid-configuration`, with a short timeout and a size limit, follows no redirect to another host, and returns a fixed summary, never the response body or an exception message.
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
- `POST /auth/settings/test` with `{ issuer }` always returns 200 `{ ok, detail }` with a fixed `detail`.
- `GET /auth/oidc/reauth/start?returnUrl=` redirects to the provider with `max_age=0`; 404 if single sign-on is not set up, 409 if the user has no link under the current issuer.
- `POST /auth/oidc/unlink` with `{ currentPassword? }` returns 204 and ends the user's other sessions.
- The provider returns the browser to `/signin-oidc` with a GET (`response_mode=query`), so the session cookie is present for link mode.
- A refused sign-in goes to `/login?error=<code>`; a refused link or re-authentication goes back to `returnUrl` with `error=<code>`. Codes: `oidc_no_account`, `oidc_disabled`, `oidc_failed`, `oidc_setup_required`, `oidc_settings_changed`, `oidc_link_in_use`, `oidc_session_mismatch`, `oidc_reauth_mismatch`, `oidc_reauth_not_fresh`.

**Changing the issuer** does not delete existing links, but they stop matching. Before saving, the page says how many users are linked. On saving, the sessions of users whose only way in was the old link are ended.

### 4.2 Accounts

| Method and path | Body | Returns |
|---|---|---|
| GET `/accounts` | | `[{ id, name, group, trackingKind, balanceCents, clearedBalanceCents, isClosed, hasTransactions, paymentCategoryId, lastReconciledAt, loan: { rateBasisPoints, repaymentCents, frequency, nextDue, offsetAccountId } \| null }]` |
| POST `/accounts` | `{ name, group, trackingKind?, openingCents, asAt, loan? }` | the account; creates the starting transaction or first valuation, and the payment category for a card or loan |
| PATCH `/accounts/{id}` | `{ name?, group?, trackingKind?, loan?, rateFrom? }` | the account |
| POST `/accounts/{id}/close`, `/reopen` | | the account |
| POST `/accounts/{id}/reconcile` | `{ bankBalanceCents, addBalancingTransaction }` | `{ reconciled, differenceCents, lockedCount }`. If the cleared balance equals the bank balance, every Cleared transaction becomes Reconciled. If not and `addBalancingTransaction` is true, a cleared balancing transaction for the difference is created first. Otherwise nothing changes and the difference is returned. |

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
| DELETE `/transactions/{id}` | | 204; writes an import tombstone if the row was imported |
| POST `/transactions/bulk` | `{ ids, action: clear \| unclear \| setCategory \| delete, categoryId? }` | `{ changed, skippedReconciled, skippedNoCategory }` |
| GET `/payees?query=` | | `[{ id, name, lastCategoryId }]`, prefix match first |

T is `{ id, accountId, date, amountCents, payeeId, payeeName, categoryId, categoryName, memo, state, needsApproval, isIncome, isStartingBalance, transferAccountId, splits: [{ id, categoryId, categoryName, amountCents, memo }], runningBalanceCents }`. The list is in the default order (brief 5.2): uncleared first, then the rest, newest first within each; `runningBalanceCents` follows that order from the bottom up. E, an expected row from a bill or pay, is `{ scheduledItemId, date, name, amountCents, categoryId }` for occurrences from today to 31 days ahead that no real transaction has matched.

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
  groups: [{ id, name, totals: F, categories: [{ id, name, kind, need, dueDate, figures: F, items: [same, no nesting] }] }] }
```

F is `{ neededCents, planCents, allocatedCents, activityCents, availableCents, underfundedCents, fundedWeeks, status: covered | short | overspent }`. `allocatedCents`, `activityCents` and `availableCents` are always the real month figures. `neededCents` is the Now figure and `planCents` the Plan figure, both at the requested scale.

| Method and path | Body | Returns |
|---|---|---|
| PUT `/budget/{month}/categories/{id}` | `{ allocatedCents }` | the month, as GET |
| POST `/budget/{month}/fund-underfunded` | `{ categoryIds? }` | `{ allocatedCents, funded: [{ categoryId, amountCents }], month }` |
| GET `/budget/{month}/runway?scale=` | | `{ periods: [{ start, end, label, payCents }], rows: [{ categoryId, cells: [{ neededCents, funded, hasBill }] }], fundedUntil }` |

Each category has a **priority**: `critical`, `important` (the default) or `flexible` (owner, 30 November 2026: "if you run out, I want it to be Netflix, not the mortgage"). It applies whatever kind of need the category has, is returned on every category in the tree and the budget, and is set with `PATCH /categories/{id}`. A weekly or monthly need may be set on a loan's payment category, so a mortgage repayment can carry a need and a priority.

Any endpoint that allocates money checks Unallocated after the change in both the allocated month and today's month; fund underfunded has at most the smaller of the two to give.

Fund underfunded takes leaf categories by priority, critical first, and within a priority in display order, allocating each one's `underfundedCents` until Unallocated reaches zero; the last one funded may be partial. It never takes Unallocated below zero. The response adds `leftShort: [{ categoryId, amountCents }]` for anything it could not fund in full.

**You can only allocate money you have** (owner, 30 November 2026). `PUT /budget/{month}/categories/{id}` refuses an increase (409, saying how much is unallocated) if afterwards Unallocated would be below zero in the month being allocated or in today's month. Money allocated to a later month comes off the earlier month's Unallocated until that later month has income of its own. A decrease is always allowed, even when Unallocated is already negative.

### 4.7 Settings

`GET /settings` and `PUT /settings` with `{ weekCountWeekday }` (default `friday`).

### 4.8 Contract details settled during the build

These came out of implementing wave 1 and are part of the contract.

- Create endpoints return 200 with the created object, except `POST /users` which returns 201. `DELETE /categories/{id}` returns 204. `PUT /settings` returns `{ weekCountWeekday }`.
- `POST /accounts`: `openingCents` defaults to 0 and then no starting transaction is created; `asAt` is required. `loan` is required for a loan and rejected otherwise. A tracking account always gets a first valuation.
- `PATCH /accounts/{id}`: `loan` replaces all the terms; `offsetAccountId: null` removes the offset; a changed `rateBasisPoints` adds a rate from `rateFrom` (default today). The reported `loan.rateBasisPoints` is today's rate.
- Payment categories live in groups named "Credit card payments" and "Loan repayments", created on first use, and take the account's name.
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
- **Scheduled items.** `amountCents` is zero or more; the sign comes from the kind. A bill needs a Normal leaf category with no other need (409 if it has one); a pay takes no category. A pay's account must be cash; a bill's cash or a card. `nextDue` for a bill is its first unpaid occurrence (which may be overdue), for a pay the next occurrence from today, and null when inactive. Deleting an item unlinks the transactions that settled it, and is 409 if any is reconciled.
- **Category tree.** `need` is `{ kind: weekly | monthly | bill, amountCents, mode: topUp | setAside | null, scheduledItemId }`; `mode` is null for a bill. `PUT /categories/{id}/need` takes `{ kind, amountCents, mode? }` with `mode` defaulting to `topUp`. `PUT /categories/{id}/need` cannot set a bill. `GET /categories/{id}/transactions?limit=` returns `[{ id, date, payeeName, amountCents, accountId }]`, newest first, including split lines; default 5, clamped to 1 to 50.
- **Transactions.** T gains `scheduledItemId`, `scheduledDate` and `expectedAmountCents` (the item's amount with the row's sign). PATCH takes `scheduledItemId` with `scheduledDate` to link, `scheduledItemId: null` to unlink, or `scheduledDate` alone to move the link. E gains `kind` (`bill` or `pay`). `from` and `to` are inclusive.
- **Matching.** A new, edited, bulk-recategorised or imported transaction is linked to the earliest unsettled occurrence whose due date is between 10 days after and 25 days before the transaction date (that is, paid up to 10 days early or 25 days late). A bill matches money out of its category. A pay matches money in that is income or uncategorised, on the pay's account, whose payee or memo contains the pay's name. Transfers, split lines and starting balances are never matched. Amounts are not compared. Creating a bill does not link transactions that already exist.
- **Paid-through** for a bill is the latest linked `scheduledDate` among transactions dated on or before the date in question, never earlier than the day before `startDate`.
- **Budget month.** Added at the top level: `futureDrawCents`, `cashOverspentCents`, `uncategorisedCents`, `planPayCents`, `planCostsCents`, `weeksToPay: { name, date, weeks } | null`. Added to F: `monthNeededCents`, `cashOverspentCents`, `creditOverspentCents`. Added to a category: `isHidden` and `bill: { scheduledItemId, amountCents, nextDue, paidThrough } | null`. In F, `neededCents` and `planCents` are at the requested scale; everything else is a month figure. Group and parent figures are sums, their `fundedWeeks` the minimum over their leaves with a need, their `status` the worst of their leaves. `fundedAhead` and `fundedWeeks` always use today. Inactive bills are ignored. A bad month, scale or mode is 400.
- **Reconciling the budget to cash**, tested through the API: sum of positive leaf `availableCents` + positive `uncategorisedCents` + `unallocatedCents` + `futureDrawCents` - `cashOverspentCents` = total cash balance at month end.
- **Allocating.** `PUT /budget/{month}/categories/{id}` replaces the allocation (0 removes it), accepts `scale` and `mode`, is 409 for a category with line items. `POST /budget/{month}/fund-underfunded` accepts `scale` and `mode`; `categoryIds` may name a parent to mean its line items; hidden categories are skipped.
- **Bounds.** A budget month must be between 1900-01 and 2999-12, and transaction, valuation and schedule dates between 1900-01-01 and 2999-12-31; anything else is a 400. One absurd date would otherwise make every budget calculation walk thousands of months.
- **Links stay honest.** A kept link must still fall inside the matching window for the transaction's current date. An explicit link must fit the item, and an occurrence is settled by at most one transaction. Changing a scheduled item's category, kind, account or schedule clears links that no longer fit.
- **Preview.** `POST /scheduled-items/preview` with `{ startDate, schedule, count? }` returns `{ dates }`: the first occurrences on or after the start date (default 6, at most 24). It reads nothing from the database.
- **Runway.** Rows are `{ categoryId, name, availableCents, cells }` for visible leaves with a need. The first cell includes overdue bill amounts. Labels are "30 Nov" for week and fortnight and "Dec 2026" for month and year.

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

## 7. Container and CI

One image: the API serving the built web client from `wwwroot`. It listens on 8080 as a non-root user and exposes `/api/health`. GitHub Actions builds and tests on every push and pull request, runs the API tests a second time against a Postgres service, and publishes `ghcr.io/<owner>/<repo>` on pushes to `main`.

## 8. Not in this pass

YNAB import, bank file import, the Runway and Board layouts in the real client, undo and redo, the loan page, bank links, native apps.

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
