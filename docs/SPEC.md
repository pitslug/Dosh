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

API: `IEnumerable<DateOnly> Occurrences(DateOnly fromInclusive, DateOnly toInclusive)` in ascending order, with no duplicates; `DateOnly? NextOnOrAfter(DateOnly date)`; `DateOnly? PreviousBefore(DateOnly date)` (added 1 December 2026 for the cycles of 2.2: the latest occurrence strictly before the date, after offset and weekend rule, searched back over the longest gap the schedule's own pattern allows (every n weeks: 7n days; monthly kinds: 31n + 7 days, since an nth weekday can fall five weeks after the last; twice monthly: 31 days; each plus 3 days for the weekend rule; no offset term, since the offset moves every date alike), or null when none falls in that window. The window is worked out in 64-bit arithmetic and cut off at the earliest date, so a stored `everyN` far above the bound of 4.9 still answers and never overflows or throws); `Fraction OccurrencesPerYear` as an exact rational (EveryNWeeks: 52/n; monthly kinds: 12/n; TwiceMonthly: 24).

Because the offset can move an occurrence into the next month, `Occurrences` must look at base dates outside the requested window. Required tests, all from the brief:

- Last Friday + 5 days: base 27 Nov 2026 gives Wed 2 Dec 2026; then 30 Dec 2026, 3 Feb 2027, 3 Mar 2027. Gaps are 4 or 5 weeks. Asking for December 2026 returns both 2 Dec and 30 Dec.
- Fortnightly from an anchor: some months hold three occurrences.
- Monthly on the 14th. Monthly on the 31st clamps to 30 and to 28 or 29.
- Every 6 months.
- Weekend rule both ways, including across a month boundary.
- `PreviousBefore`: last Friday + 5 days, before 2 December 2026, is Wednesday 4 November 2026; monthly on the 15th with `NextWeekday`, before 15 December 2026, is Monday 16 November 2026 (the 15th is a Sunday), and before 16 November it is Thursday 15 October; every 6 months on the 15th, before 15 February 2027, is 15 August 2026; a fortnightly anchor, before an occurrence, is 14 days earlier; the first Monday monthly, before Monday 5 April 2027, is Monday 1 March 2027 (35 days back); a schedule with a stored `everyN` far above the bound (for example every 100,000 months or weeks) answers `PreviousBefore`, `NextOnOrAfter` and `Occurrences` without throwing, and every need read built on it works.

### 2.2 Needs (`Budgeting.Engine.Needs`)

A leaf category has at most one need. The UI word is "Needed".

- `WeeklyNeed(perWeek, mode)`: the month's figure is perWeek x number of times the budget's nominated weekday falls in that month (4 or 5).
- `MonthlyNeed(amount, mode)`: the month's figure is the amount.
- Both take a **mode**, chosen by the owner per category (decided 30 November 2026):
  - `TopUp` (the default): needed = max(0, the month's figure - carry), with carry floored at zero. Money left over from last month counts, so 400.00 a week in a four-week month with 100.00 left over needs 1,500.00.
  - `SetAside`: needed = the month's figure, whatever the carry. This builds a balance over time.
  - Plan figures and the Year Now figure do not depend on the mode. The Week and Fortnight Now figures spread what is left of the month's Needed (2.3), so they follow it.
- `BillNeed(amount, schedule, startDate, dueFrom, mode)`: a **need by a date** ("Netflix needs 28.00 by the 15th, every month"). Changed 1 December 2026 (owner, 4.15): it is judged by what has been **assigned** towards it, never by what is left after spending. Payments play no part in what a month asks for or in whether the need is funded; it is never linked to, matched to or changed by a transaction. (The type keeps the name `BillNeed` in code; the owner never sees the word "bill".)
  - **Which occurrences count.** An occurrence counts only if it is on or after `startDate`. The need window sends the start date as the schedule's anchor ("First date that counts"), so the start date is normally the first due date. Nothing before a month's first day is ever asked for again, so nothing is ever overdue.
  - **One cycle function**, `BillNeed.CycleFor(month, history)`, serves the month's figure, the explain panel and the forward figures. The months (`due`, S, E), T, the count of dates in E and Past come from the schedule and start date alone; given the history it adds the carry into S, the allocations from S to the month before m, and m's own allocation. Counted, Assigned and covering money are built from those. For month m:
    - `due`: the first counting occurrence on or after the later of m's first day and `startDate`. With none, there is no cycle and needed = 0.
    - E: `due`'s month. S: the month after the month of `Schedule.PreviousBefore(due)` (2.1), never later than E; when there is no previous occurrence in range, S = E. The start date plays no part in S: it only decides which occurrences count.
    - If S is after m, m is in no cycle and needed = 0 (a month before the first counting occurrence's cycle: July 2026 for the rates example below).
    - T, the target: amount x the counting occurrences in E (more than one only for a need due more than once a month). That count is the cycle's **due count**.
    - C: the carry-over into S (2.4 step 1, the Available on the first day of the cycle's first month, floored at zero), counted only with top up. One figure per cycle.
    - A(k): the line's allocations in months S to k.
    - Counted(m) = C + A(m-1), where A(m-1) is zero when m = S. Months left = E - m + 1, this one included.
    - Assigned(m) = C + A(m): Counted plus m's own allocation. A display figure for the explain panel only (4.9 `assignedCents`): it never feeds the month's figure, Underfunded, the status or covering money, it is not capped at T, and it stops at m (allocations to later months of the cycle are not in it).
    - Past: the counting occurrences in the cycle dated before `dueFrom` (today), used only by covering money below.
  - **The month's figure** = max(0, ceiling((T - Counted(m)) / months left)). With **add every month** (`mode = SetAside`) C is zero, so only this cycle's earlier allocations count; with **top up** (`mode = TopUp`, the default) the money available when the cycle began counts too, so if nothing was spent last time there is nothing to top up.
  - **Which months make a cycle.** Monthly, due on the 2nd, the 15th or the 30th alike: S = E = the due month. Quarterly due 19 January (previous 19 October): November, December, January; due 2 February: December, January, February. Yearly due 19 January: February to January. Weekly or fortnightly: every month holds an occurrence, so S = E = m and T is the amount times the occurrences in m.
  - **The first cycle catches up.** A need set up part-way through a cycle asks for what is left, spread over the months remaining from the month viewed to E: the earlier months of the cycle contribute only what was actually allocated to the line in them (and, with top up, what was carried into S), and the months that have gone are never asked for again. Council rates of 1,140.00 every 6 months on the 15th, added on 1 December 2026 with first date 15 February 2027: the pattern's previous occurrence is 15 August 2026, so S is September 2026 and E February 2027; with nothing carried into September and nothing allocated to the line from September to November, December asks (1,140.00 - 0.00) / 3 = 380.00, and January and February ask 380.00 each once the earlier months' asks are allocated. A quarterly need added on 1 December with first date 19 January has the cycle November to January and asks 210.00 in December and January for 420.00. The cost: top up reads the carry into S, and allocations from S, even when S is before the need existed (Weaknesses, 4.15).
  - Activity in the cycle (the payment, early, late or on the day, or any other spending on the line) is in neither C nor A, so it never moves a month's figure.
  - **Fixed when the month begins.** The month's figure reads only the need as set up and months before m (the carry into S, allocations to S..m-1), never `dueFrom`. No transaction dated in the month or later, no allocation to the month itself and no passing day changes it. Changing an allocation to an earlier month (4.6 allows it) changes it, exactly as it already changes the carry-over a weekly or monthly need reads. An allocation made in advance to a later month k counts as month k's: it is in Counted only for months after k, and it is what Underfunded compares month k's figure with.
  - For a monthly cycle both modes reduce to the weekly and monthly needs' rules: top up asks T - carry into m, add every month asks T. The engine hands each need a `NeedHistory` (the category's carry-over into a month and its allocation in a month); `WeeklyNeed` and `MonthlyNeed` read only the carry into m, as now. `NeedHistory` is built from the engine run for the request, which starts at the earliest S of any need in the viewed month and in today's month (and at the viewed month minus three, as now, for the funding averages), but never before the budget's first data month (the month of its earliest transaction or allocation): history before it is zero. The run ends at the latest of the viewed month, today's month and the month holding the strip's last day (today + 21 days), which holds the E of the `NextDue()` cycle of every need the strip lists (for its `covered`, below). `NeedHistory` answers zero only for a month before the budget's first data month, and throws for any other month the run did not cover.
  - `NextDue()` is the first counting occurrence on or after the later of `dueFrom` and `startDate`, or null. `DueInPeriod` (2.3) counts counting occurrences from the later of the period's start and `dueFrom`. The API passes today as `dueFrom`, so these describe what is still to come.
  - **Covering money** (funded ahead 2.6, the current month's Runway, the strip's `covered`): what has been assigned towards the current cycle, less what fell due in it before today. If today's month is in the cycle of `NextDue()`: max(0, C + A(today's month) - amount x Past), where C is counted in both modes (carried money does cover). Otherwise (the cycle has not begun, for example the 20th for a monthly need due the 15th): the line's positive Available now, which is what will carry into it. The walk judges the current cycle's occurrences against this money and later occurrences against what is left of it. Weekly and monthly needs use the positive Available now, as before.
  - **The strip's extra.** The strip's `covered` flag alone (4.9) judges each date on its own: covering money, plus the line's allocations already made from the month after today's month up to that date's month (no extra for a date in today's month). So a monthly need due 1 January shows covered on 30 December once January is fully allocated, and a fortnightly 1,500.00 from 4 December with 3,000.00 allocated to December and to January shows both 18 December and 1 January covered on 12 December. That extra is kept out of funded ahead and the Runway, which count only money held now. (Changed after review, 1 December 2026: it was worded by "the `NextDue()` cycle", which missed next month's dates of a need due more than once a month.)
  - **The one known edge.** With top up, an occurrence still unpaid when the next cycle begins leaves its money in C, so it is counted towards the new cycle as well. For a monthly need that month asks too little (80.00 on the 30th, November's paid on 2 December: December asks 0.00); for a long cycle the whole cycle asks nothing (yearly 1,200.00 due 19 January 2027, paid 2 February 2027: every month from February 2027 to January 2028 asks 0.00 and shows covered, and the line goes negative only when the next payment lands). The forward figures do not show it either, since covering money ignores the late payment. It cannot be removed without tying payments to occurrences, which this change deliberately removes. Add every month does not have it.
  - Required tests (engine; budget scenarios through `Scenario.Run`, each asserting the same figure with the payment absent, early and late): quarterly 420.00 due 19 January with 140.00 allocated in November and December asks 140.00 for January whether paid on 28 December or 19 January, and nothing more after it is paid; with 280.00 allocated in December instead, January asks nothing; with 140.00 in November and 280.00 allocated to January in advance, December still asks 140.00 (and fund underfunded in December would over-assign, Weaknesses); Netflix 28.00 due the 15th with 28.00 allocated is not underfunded at any point in the month, paid on the 13th or the 17th; top up with last cycle's money untouched asks nothing; add every month with the same money untouched asks the full amount; 1,140.00 six-monthly with 190.00 allocated in each of the five earlier months of its cycle asks 190.00 in the due month, paid on the due date or a month early, and in the next cycle's first month asks 190.00 when paid on the due date in either mode, but when paid a month early asks 158.34 with top up (the due month's 190.00 is carried in) and 190.00 with add every month; the rates example (380.00 for each of December, January and February, each month's ask allocated); allocating to month m leaves m's figure unchanged and raises Assigned(m) by the allocation; a fortnightly need in a three-occurrence month; both known-edge cases, asserted as they behave; changing `dueFrom` never changes the month's figure; covering money before and after the cycle begins, and fortnightly 1,500.00 due 4 and 18 December 2026 with 3,000.00 allocated on 1 December, today 10 December: covering money 1,500.00, which covers 18 December only.
  - The Week and Fortnight Now figures spread what is still to allocate of this month figure over the weeks left (2.3). The Year figure, `nextDue`, the Runway, the coming-up strip and funded ahead count from today (`dueFrom`), since they describe what is still to come. The table in 4.15 lists every figure.

Check: 1,140.00 every six months, top up, nothing carried into the cycle, asks 190.00 in its first month; with 190.00 allocated in each earlier month it asks (1,140.00 - 950.00) / 1 = 190.00 in the due month, whenever the payment lands. With 950.00 carried into the cycle's first month instead, it asks ceiling(190.00 / 6) = 31.67 a month.

`Underfunded(month) = max(0, needed - allocated in that month)`.

### 2.3 Scale (`Budgeting.Engine.Needs`)

Scale is `Week`, `Fortnight`, `Month` or `Year`.

- **Plan (averaged):** annual = perWeek x 52, amount x 12, or bill amount x `OccurrencesPerYear`. Plan figure = annual / 52, 26, 12 or 1, rounded half away from zero. Pay uses the same sum.
- **Now (actual)** at the Week and Fortnight scales is **what is still to allocate this month, spread over the weeks left** (owner, 1 December 2026, replacing the 30 November rule that spread the whole month's figure over all its weeks: "if I pay 28 in the first week, then look at weeks, the subsequent weeks should say 0"). One rule for every kind of need (weekly, monthly, by a date), in `ScaleMaths.StillToAssignInPeriod`:
  - left = max(0, the month's Needed (2.2) - what is allocated to the line in the viewed month). Allocations are stored per month, so "allocated so far" is the month's allocation; spending plays no part.
  - The weeks left are the nominated weekdays of the viewed month that fall on or after the Monday of the reference date's week (the reference is today when the viewed month holds today, otherwise the month's first day, as now). The current week counts even if its weekday has passed. left is split into that many shares in integer cents, the remainder cents one each to the earliest shares, so the shares add up exactly to left.
  - A period's figure is the sum of the shares whose nominated weekday falls in the period. A period holding no remaining nominated weekday of the month (Friday weeks, viewed on Saturday 1 May 2027: that week's Friday is 30 April) shows the first remaining share; when no share remains (the month's last days after the week of its last nominated weekday), it shows all of left.
  - Rounding: left in cents, divided by the shares remaining; the remainder cents go one each to the earliest shares. Netflix 28.00 in a four-week month, nothing allocated: 7.00 a week, 14.00 a fortnight. 28.00 allocated in the first week: 0.00 in every week from then on. 14.00 allocated in the first week and viewed in the second: 4.67, 4.67 and 4.66 for the three weeks left. A weekly need of 400.00 with nothing allocated or carried shows 400.00 a week, as before; once part is allocated, what is left is spread. A monthly need no longer takes shares from the next month when a week crosses the month's end; only the viewed month counts.
  - Month scale: the 2.2 figure, fixed when the month begins. Year scale: what falls due in the calendar year (below), for a need by a date from today. Neither reads allocations. Plan figures are averages and never read allocations or spending.
  - The Week and Fortnight figure therefore moves as money is allocated and as weeks pass; the Month figure, Underfunded and the status do not (2.2).
- **What falls due** is a different question from what to set aside, and funded ahead (2.6) and the Runway need it: for a period, weekly = perWeek per nominated weekday, monthly = its weekly shares of the amount from each month the period touches (`ScaleMaths.MonthShareInPeriod`, kept for this), a need by a date = amount x its occurrences in the period on or after today and its start date (2.2, `dueFrom`). The engine exposes this separately from the displayed Now figure and the two must not be confused.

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

- **Per category:** the number of whole weeks from the Monday of today's week for which what falls due each week, added up (2.3, `DueInPeriod`), is covered by the category's positive available balance in the current month; for a need by a date, by its covering money (2.2: what has been assigned towards it, excluding payments; changed 1 December 2026). A category with no need reports none. Money allocated to it in later months is not counted here.
- **Nothing is overdue** (changed 1 December 2026, 4.15). A need by a date counts its occurrences from today, so week 0 holds only the ones from today to its Sunday. The former "overdue bills come first" charge and `Need.OverdueBefore` are gone.
- **Overall:** pool = sum of the covering money (positive available balance, or for a need by a date its covering money) of categories that have a need, plus `max(0, Unallocated + FutureDraw)`. `Unallocated + FutureDraw` is the cash in hand that the current and earlier months have not allocated, so it includes money already allocated ahead (the pay that lands at the end of one month to fund the next) without counting any future income. Walk forward week by week adding what falls due for every category; the answer is the number of whole weeks fully covered, and the date that run ends. Cap the walk at 104 weeks.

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
| `Transaction` | AccountId, Date, AmountCents, PayeeId?, CategoryId?, Memo, State (`Uncleared, Cleared, Reconciled`), NeedsApproval, IsIncome, IsStartingBalance, ImportId?, TransferAccountId?, TransferPairId?, SplitParentId?, CreatedAt. (`ScheduledItemId` and `ScheduledDate`, the link to a bill or pay occurrence, were dropped on 1 December 2026, 4.15.) |
| `ImportTombstone` | AccountId, ImportId; unique together. Written when an imported transaction is deleted |
| `Allocation` | Month, CategoryId, AmountCents; unique on (Month, CategoryId) |
| `Need` | CategoryId (unique), Kind (`Weekly, Monthly`), AmountCents, Mode (`TopUp, SetAside`) |
| `ScheduledItem` | Kind (`Bill, Pay`; a bill is a need by a date), Name, AmountCents, CategoryId? (bills), StartDate (the first occurrence that counts; nothing before it is ever due or expected), the schedule fields of 2.1, IsActive, Mode (`TopUp, SetAside`; bills only, default `TopUp`). `AccountId` was dropped on 1 December 2026 (4.15) |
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
- A CardPayment or LoanPayment category cannot be deleted while its account exists. It is created with the account. It can be hidden only while its account is closed and it holds nothing in any month from today's on; closing the account hides it and reopening shows it (owner, 1 December 2026; 4.8).
- An account's group cannot change once it has transactions. It can close only at a zero balance. Nothing deletes an account with history, except deleting its whole budget (4.10).
- A balance is always the sum of `AmountCents` over the account's rows with no `SplitParentId`. No column stores one. Tracking accounts report their latest `Valuation`.
- **Everything needs a category** (owner, 30 November 2026). A transaction cannot be saved by hand, or become Cleared however it arrived, without one. "Has a category" means: a category, or flagged income, or a split whose lines each have one, or a transfer (a transfer between cash and a loan or tracking account needs a category or the income flag like anything else). The only rows that may exist without one are imported rows still waiting to be categorised (always Uncleared), starting balances, and the balancing row reconcile adds on a card or loan. A row on a loan that is not a transfer is exempt (owner, 1 December 2026): it has no budget effect (2.4), so it may be entered, edited, imported and cleared with no category and is never flagged as needing one. A tracking account's rows are never flagged either (`needsCategory` and `needsAttention` are always false there and it has no register), but a plain row written to a tracking account through the API still needs a category, as before. A category already on such a row is kept and stays editable; the engine ignores it. A transfer between cash and a loan or tracking account is not exempt: it still needs its category or income flag, which sits on its cash leg, and its loan leg is flagged with it until it has one. Income on a loan is still refused, and a card's rows need a category like any cash row.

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
| POST `/accounts/{id}/close`, `/reopen` | | the account; closing hides a card's or loan's payment category and reopening shows it (4.8) |
| POST `/accounts/{id}/reconcile` | `{ bankBalanceCents, addBalancingTransaction }` | `{ reconciled, differenceCents, lockedCount }`. If the cleared balance equals the bank balance, every Cleared transaction becomes Reconciled. If not and `addBalancingTransaction` is true, a cleared balancing transaction for the difference is created first. Otherwise nothing changes and the difference is returned. |

`attentionCount` is the number of the account's transactions waiting for approval or with no category in the sense of section 3 (a split counts once, by its parent; a row with both reasons counts once); it is always 0 on a tracking account. On a loan it counts rows waiting for approval and loan legs of a transfer with cash that has no category, never a plain row for want of a category.

`loan.nextDue` is the repayment need's next due date (its `nextDue`, 4.15: the first occurrence on or after today and its start date) while the loan has an active repayment need, otherwise the stored `LoanTerms.NextDue`. Neither is ever moved on by a repayment (changed 1 December 2026: it used to be the bill's next unpaid occurrence).

### 4.3 Categories, needs and scheduled items

As built (`src/Api/Categories`, `src/Api/Scheduled`, and `src/Api/Budget` for a category's transactions); 4.8 and 4.9 hold the rules behind these shapes. Every path is under `/api/budgets/{budgetId}` (4.10). Enum values are camelCase strings.

| Method and path | Body | Returns |
|---|---|---|
| GET `/categories` | | `[{ id, name, sortOrder, categories: [C] }]`, groups and categories ordered by `sortOrder`, then name; hidden categories included |
| POST `/category-groups` | `{ name, sortOrder? }` (`sortOrder` defaults to after the last group) | `{ id, name, sortOrder }` |
| PATCH `/category-groups/{id}` | `{ name?, sortOrder? }` | `{ id, name, sortOrder }` |
| POST `/categories` | `{ groupId, parentId?, name, sortOrder? }` | the category as V; it is created `normal` |
| PATCH `/categories/{id}` | any of `{ name, sortOrder, isHidden, priority, groupId, parentId }`; `parentId: null` makes a line item top level | V; 409 hiding a payment category while its account is open or while it holds money in any month from today's on (4.8) |
| DELETE `/categories/{id}` | | 204; 409 while it is an account's payment category, holds line items, or has transactions, allocations or a bill |
| PUT `/categories/{id}/need` | `{ kind: weekly \| monthly, amountCents, mode? }`, or an empty or `null` body to remove the need | 204; a bill is set through scheduled items, never here |
| GET `/categories/{id}/transactions?limit=` | | see 4.9 |
| GET `/scheduled-items` | | `[S]` |
| POST `/scheduled-items` | `{ kind, name, amountCents, categoryId?, startDate, schedule, isActive?, mode? }` (`isActive` defaults to true; `mode` defaults to `topUp` and is refused on a pay) | S |
| PATCH `/scheduled-items/{id}` | any of the POST fields; `categoryId` may be `null` | S |
| DELETE `/scheduled-items/{id}` | | 204 |
| POST `/scheduled-items/preview` | `{ startDate, schedule, count? }` | `{ dates }` (4.9) |

- **C**, a category in the tree: `{ id, budgetId, name, kind, sortOrder, isHidden, priority, need, items: [C] }`. A line item has the same shape with `items` empty; there is no further nesting.
- **V**, a category on its own: `{ id, budgetId, groupId, parentId, name, kind, sortOrder, isHidden, priority, need }`.
- `kind` is `normal`, `cardPayment` or `loanPayment`; `priority` is `critical`, `important` or `flexible`.
- `need` is `{ kind, amountCents, mode, scheduledItemId }` or null. `mode` is `topUp` or `setAside` for every kind (changed 1 December 2026: a need by a date has a mode too). For a weekly or monthly need `scheduledItemId` is null; for a need by a date, `kind` is `bill`, `amountCents` is each occurrence's amount and `scheduledItemId` names it (4.9, 4.15).
- **S**, a scheduled item: `{ id, budgetId, kind, name, amountCents, categoryId, startDate, schedule, isActive, mode, nextDue }`. `kind` is `bill` (a need by a date) or `pay`. `mode` is null for a pay. `accountId` was removed on 1 December 2026; a body that still sends it has it ignored like any unknown field.
- `schedule` is `{ pattern, anchor, everyN, dayOfMonth, secondDayOfMonth, nth, weekday, offsetDays, weekendRule }` with the fields its pattern does not use null; values are in 4.9. `weekday` is a day name (`monday` to `sunday`).

### 4.4 Transactions

| Method and path | Body | Returns |
|---|---|---|
| GET `/accounts/{id}/transactions?from=&to=&includeReconciled=` | | `{ transactions: [T] }` (`expected` removed 1 December 2026, 4.15) |
| POST `/transactions` | `{ accountId, date, amountCents, payeeName?, categoryId?, memo?, cleared?, isIncome?, transferAccountId?, splits?: [{ categoryId, amountCents, memo? }] }` | T |
| PATCH `/transactions/{id}` | any of the same fields, or `{ state }`, or `{ unlock: true }`; the fields may carry `approveIfReady: true` | T |
| DELETE `/transactions/{id}` | | 200 `{ undoStepId }` (4.14); writes an import tombstone if the row was imported |
| POST `/transactions/bulk` | `{ ids, action: clear \| unclear \| setCategory \| delete, categoryId? }` | `{ changed, skippedReconciled, skippedNoCategory }` |
| GET `/payees?query=` | | `[{ id, name, lastCategoryId, usedCategories: [{ categoryId, count }] }]`, prefix match first (`usedCategories`: 4.12) |

T is `{ id, accountId, date, amountCents, payeeId, payeeName, categoryId, categoryName, memo, state, needsApproval, needsAttention, needsCategory, isIncome, isStartingBalance, transferAccountId, transferCategory, splits: [{ id, categoryId, categoryName, amountCents, memo }], runningBalanceCents }`. `transferCategory` (added 1 December 2026) is a transfer's budget effect, the same on both legs whichever leg stores it: `{ categoryId, categoryName, isIncome, fixed } | null`. Between cash and a loan or tracking account it is the cash leg's category or income (`categoryId: null` and `isIncome: false` when none is set), `fixed: false`; between cash and a card it is the card's payment category, `fixed: true` (2.4: the card leg carries payment activity on it; nothing is stored, it is display only); on a transfer with no budget effect (cash with cash, card with card, a loan or tracking account with each other) and on a row that is not a transfer it is null. `categoryId`, `categoryName` and `isIncome` stay each leg's own stored fields. The list reads it with no query per row. The list is in the default order (brief 5.2): uncleared first, then the rest, newest first within each; `runningBalanceCents` follows that order from the bottom up. There are no expected rows: a need by a date or a pay never appears in a register (4.15). `needsCategory` is true when the row has no category in the sense of section 3 (a transfer leg counts its other leg's category); `needsAttention` is true when it needs approval or a category, and the account's `attentionCount` (4.2) is the number of its rows with it. Both are always false on a tracking account. On a loan `needsCategory` is false on every row that is not a transfer (section 3), while `needsAttention` is still true on one waiting for approval. The client takes them as given.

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
  comingUp: [{ kind: pay | bill, scheduledItemId, categoryId, name, date, amountCents, covered }],
  groups: [{ id, name, totals: F, categories: [{ id, name, kind, need, figures: F, items: [same, no nesting] }] }] }
```

Changed 1 December 2026 (4.15): `overdueCount` and the category's `dueDate` are removed; a need by a date's next due date is `bill.nextDue` (4.9). `pays` and the pay entries of `comingUp` and the Runway are estimates for the cash projection only and change no figure in F or Unallocated.

F is `{ neededCents, planCents, allocatedCents, activityCents, availableCents, underfundedCents, fundedWeeks, status: covered | short | overspent }`. `allocatedCents`, `activityCents` and `availableCents` are always the real month figures. `neededCents` is the Now figure and `planCents` the Plan figure, both at the requested scale.

| Method and path | Body | Returns |
|---|---|---|
| PUT `/budget/{month}/categories/{id}` | `{ allocatedCents }` | the month, as GET |
| POST `/budget/{month}/fund-underfunded` | `{ categoryIds? }` | `{ allocatedCents, funded: [{ categoryId, amountCents }], month }` |
| GET `/budget/{month}/runway?scale=` | | `{ periods: [{ start, end, label, payCents, pays: [{ scheduledItemId, name, amountCents }] }], rows: [{ categoryId, isParent, cells: [{ neededCents, funded, hasBill }] }], fundedUntil }` |

Each category has a **priority**: `critical`, `important` (the default) or `flexible` (owner, 30 November 2026: "if you run out, I want it to be Netflix, not the mortgage"). It applies whatever kind of need the category has, is returned on every category in the tree and the budget, and is set with `PATCH /categories/{id}`. A loan's payment category starts at `critical` and its need is the loan's repayment, a need by a date (4.8); the owner may replace that with a weekly or monthly need, or lower the priority.

Allocating in a month also comes off today's Unallocated, so fund underfunded has at most the smaller of the viewed month's and today's Unallocated to give, and nothing when either is zero or below.

Fund underfunded takes leaf categories by priority, critical first, and within a priority in display order, allocating each one's `underfundedCents` until Unallocated reaches zero; the last one funded may be partial. It never takes Unallocated below zero. The response adds `leftShort: [{ categoryId, amountCents }]` for anything it could not fund in full.

**A hand allocation is never refused for want of money** (owner, 1 December 2026, replacing the 30 November rule that refused one taking Unallocated below zero). `PUT /budget/{month}/categories/{id}` saves any amount that passes the input and bounds checks, an increase included, even when Unallocated is already negative. Unallocated may go below zero, and that figure, shown in the overspent colour at the top of the budget page, is the warning: there is no other refusal, message or response field. Money allocated to a later month still comes off the earlier month's Unallocated until that later month has income of its own. Fund underfunded is the exception: it still never takes Unallocated below zero (above).

### 4.7 Settings

`GET /settings` and `PUT /settings` with `{ weekCountWeekday }` (default `friday`).

### 4.8 Contract details settled during the build

These came out of implementing wave 1 and are part of the contract.

- Create endpoints return 200 with the created object, except `POST /users` which returns 201. `DELETE /categories/{id}` returns 204. `PUT /settings` returns `{ weekCountWeekday }`.
- `POST /accounts`: `openingCents` defaults to 0 and then no starting transaction is created; `asAt` is required. `loan` is required for a loan created by hand and rejected for anything else; a loan made by an import (4.11) may have no terms until the owner enters them, and `PATCH` accepts adding them. A tracking account always gets a first valuation.
- `PATCH /accounts/{id}`: `loan` replaces all the terms; `offsetAccountId: null` removes the offset; a changed `rateBasisPoints` adds a rate from `rateFrom` (default today). The reported `loan.rateBasisPoints` is today's rate.
- Payment categories live in groups named "Credit card payments" and "Loan repayments", created on first use, and take the account's name.
- **Hiding a payment category** (owner, 1 December 2026). A card's or loan's payment category may be hidden while its account is closed; it still cannot be deleted while the account exists.
  - `POST /accounts/{id}/close` hides the payment category in the same save as the close, unless it holds money (or is overspent) in any month from today's to the last month with data, allocations to later months included: then it is left shown, so its money stays in sight on the budget page, and the owner moves the money and hides it by hand. `POST /accounts/{id}/reopen` always shows it again in the same save: an open card or loan needs its payment category in sight.
  - Both are no-ops on an account already in that state (no balance check, no bill change, no hide or show), so a repeated close or reopen never undoes a hide or show made by hand in between.
  - By hand, `PATCH /categories/{id}` with `isHidden: true` on a payment category is 409 while its account is open: "{category} is the payment category of {account}. Close the account to hide it." While the account is closed it is 409 if the category holds money in any of those months ("{category} has {amount} available this month. Move it to another category before hiding it.") or is overspent in one ("{category} is overspent by {amount} this month. Cover it before hiding it."), naming the first such month: "this month" when it is today's, otherwise "in January 2027"; otherwise it is hidden. Showing is always allowed. Hiding a category already hidden changes nothing and is not checked.
  - Renaming (it is renamed again whenever the account is), moving to another group, and the refusals to delete it, to make it a line item or to give it line items, are unchanged.
  - An account the import closes (4.11, "Closing") goes through the same close, after the import's allocations are saved. However many accounts it closes, the writer reads the whole budget for these figures once (closing changes no Available).
  - Upgrade: the migration `HidePaymentCategoriesOfClosedAccounts` hid, once, the payment category of every account already closed, in every budget. It cannot work out Available, so unlike a close it hid them whatever they held; a hidden category still counts in its group's totals and in Unallocated, and its account being closed, it can be shown again in Budget settings.
- **A loan's repayment bill** (owner, 30 November 2026). Adding a loan, or changing an account into one, creates a bill on the loan's payment category in the same save: amount `repaymentCents`, start date `nextDue`, schedule every week, every 2 weeks, or monthly on `nextDue`'s day; no account; named after the loan. The category is created `critical`. A bill may sit on a loan's payment category but never on a card's.
  - The repayment is a need by a date (4.15), created `topUp`. It is never matched to a repayment: whether it is funded is judged by what was allocated to the payment category (2.2), like any other need (changed 1 December 2026).
  - Editing the loan's terms: the bill's amount follows only while it still equals the old repayment. Its schedule follows only while it is still that plain schedule counted from its own start date, and only if the terms really changed: the same frequency with a `nextDue` that is one of the bill's occurrences is no change (the account reports the need's own next due date, so the client sends that back). The amount does not follow a change of frequency under a schedule that stayed put. When the schedule moves, the start date becomes the new `nextDue`. Nothing else is touched: there are no links to prune.
  - If the bill is gone and the category has no weekly or monthly need, saving the loan's terms creates it again. If the owner gave the category another need, nothing is created.
  - **A stale date is rolled forward** (kept 1 December 2026). The stored `nextDue` is not moved on as repayments are made. The account window shows `loan.nextDue` and sends it back, and it is stored on every save. With no active repayment need the account reports the stored date, so when an edit sends it back unchanged and a schedule is built from it, the schedule starts at its first occurrence on or after today and the stored date is moved on to match. A `nextDue` the owner changed, or one sent back while the need is active (one of its occurrences, the echo check in `SyncAsync`), is taken as given.
  - `loan.nextDue` in `GET /accounts` is as 4.2 says. `repaymentCents` cannot be negative and `nextDue` is range-checked.
  - An edit that leaves the frequency and `nextDue` as they were stored never moves the bill's schedule.
  - Closing a loan sets its bill inactive and reopening sets it active. Reopening never asks for repayments dated in the time it was closed: a start date that has passed moves to the bill's first occurrence on or after today (kept: like the stale-date rule, it is about which occurrences count, not links). Renaming a loan renames the bill while it still has the loan's old name. Changing a loan into another kind of account removes the bill with the payment category.
  - The web client warns before saving a need on a loan's category that is nothing, a plain amount, an inactive bill, a bill below `repaymentCents`, or below `critical`. The server allows all of them.
- Reconcile: with a balancing transaction, `differenceCents` is the difference that was balanced. The balancing row is dated today, memo "Balancing transaction", income on a cash account, uncategorised on a card or loan. Tracking accounts return 409.
- `PATCH /categories/{id}` also takes `isHidden` (on a payment category, see "Hiding a payment category" above); `parentId: null` moves a line item back to the top level. A category cannot take line items if it has transactions, allocations or a need (409).
- Transactions (a `scheduledItemId` or `scheduledDate` in a body is ignored like any unknown field since 1 December 2026): the other leg of a new transfer starts uncleared; a transfer may carry a category or `isIncome` only between cash and a loan or tracking account, and a `PATCH` from either leg sets, changes or clears it (`categoryId`, `categoryId: null`, `isIncome`) on the cash leg, the other leg keeping none (an edit that would change a reconciled cash leg is 409 as below); transfers have no payee; `unlock: true` is sent on its own; setting `state: reconciled` directly is 400; an edit that would change a reconciled other leg is 409; imported rows cannot move account; choosing a category clears `isIncome` and the reverse; `isIncome` satisfies the approve rule; `approveIfReady: true` (owner, 1 December 2026, sent only by the register's Save on a row waiting for approval, alone or with other fields) approves and clears the edited row in the same write when it may then be cleared, by the same `TransactionShape.Check` the tick passes, and otherwise saves the edit with the row still waiting, never refusing it for want of a category; it is ignored on a row not waiting for approval, is 400 beside `cleared` or `state` ("Send approveIfReady without cleared or state: it decides the state itself."), changes only the row saved (a transfer's other leg is left as the tick leaves it), and is not part of the ingest body; a row on a loan that is not a transfer needs no category to be created, edited or cleared (section 3), and a category sent for one is accepted.
- Transaction list: `includeReconciled` defaults to true; the running balance is worked out before filtering.
- Bulk: `changed` counts rows that actually changed; unknown ids are ignored; `setCategory` skips transfers and split parents; deleting a transfer whose other leg is reconciled counts under `skippedReconciled`.
- Ingest: a blank `payeeName` is allowed; a repeated `importId` inside one batch is a `duplicate`; closed and tracking accounts return 409.
- Sign-in: `/auth/setup` is 409 once set up; `/auth/login` is 429 when throttled; `/auth/oidc/start` is 404 when OIDC is not configured.
- Valuations (wave 2): `GET /accounts/{id}/valuations` returns `[{ id, date, amountCents }]` newest first; `POST /accounts/{id}/valuations` with `{ date, amountCents }` adds one; `DELETE /valuations/{id}` removes one but never the last. Tracking accounts only. A tracking account may close at any value.

### 4.9 Budget, bills and pay: details settled in wave 2

- **Schedule JSON.** `everyN` is 1 to 104 for `everyNWeeks` and 1 to 120 for the monthly patterns (added 1 December 2026; otherwise 400 "The schedule is not valid: everyN must be from 1 to 104 weeks or 1 to 120 months."). A stored value above the bound is read and used as stored (2.1). An edit that sends `schedule` must bring it into range; a patch that does not touch the schedule (switching an item off, renaming it) is not refused for a stored value above the bound. `pattern` is `everyNWeeks`, `monthlyOnDay`, `monthlyLastDay`, `monthlyNthWeekday` or `twiceMonthly`. `nth` is `first`, `second`, `third`, `fourth` or `last`. `weekendRule` is `none`, `previousWeekday` or `nextWeekday`. `anchor` is a date; for monthly patterns it is stored as the first day of its month. `everyN` defaults to 1, `offsetDays` to 0. Unused fields are null. Anything the engine rejects is a 400 beginning "The schedule is not valid:".
- **Scheduled items.** `amountCents` is zero or more; the sign comes from the kind. A bill (a need by a date) needs a Normal leaf category or a loan's payment category, with no other need (409 if it has one); a pay takes no category and no mode. `mode` is `topUp` or `setAside`; on a bill, `mode: null` is 400 "mode cannot be empty: topUp or setAside."; on a pay, a non-null `mode` is 400 "A pay has no mode." and `null` is accepted and changes nothing. Patching `kind` from bill to pay stores `TopUp` (shown as null); from pay to bill takes the patch's `mode` if given, otherwise `TopUp`. `nextDue` for either kind is its first occurrence on or after today and its start date, and null when inactive (changed 1 December 2026: a bill's used to be its first unpaid occurrence, possibly overdue). Editing or deleting an item touches no transaction. Items have no account.
- **Category tree.** `need` is `{ kind: weekly | monthly | bill, amountCents, mode: topUp | setAside, scheduledItemId }`; a bill's `mode` is the item's. `PUT /categories/{id}/need` takes `{ kind, amountCents, mode? }` with `mode` defaulting to `topUp`. `PUT /categories/{id}/need` cannot set a bill. `GET /categories/{id}/transactions?limit=` returns `[{ id, date, payeeName, amountCents, accountId }]`, newest first, including split lines; default 5, clamped to 1 to 50.
- **Transactions.** `from` and `to` are inclusive. (T's `scheduledItemId`, `scheduledDate` and `expectedAmountCents`, PATCH linking and E were removed on 1 December 2026, 4.15.)
- **Matching** and **paid-through** are removed (1 December 2026, 4.15). No transaction is ever linked to, or settles, a need by a date or a pay. Matching entered or scheduled transactions with bank arrivals is a later feature (brief section 11) and is a different thing.
- **Budget month.** Added at the top level: `futureDrawCents`, `cashOverspentCents`, `uncategorisedCents`, `planPayCents`, `planCostsCents`, `weeksToPay: { name, date, weeks } | null`. Added to F: `monthNeededCents`, `cashOverspentCents`, `creditOverspentCents`. Added to a category: `isHidden` and `bill: { scheduledItemId, amountCents, nextDue, dueDate, dueCount, targetCents, assignedCents, monthsLeft } | null` (changed 1 December 2026: `paidThrough` removed). `dueDate`, `dueCount`, `targetCents`, `assignedCents` and `monthsLeft` are the viewed month's cycle (2.2: `due`, the due count, T, Assigned(m), months left), all null when the month is in no cycle. When the viewed month is today's, `dueDate` is the first of the cycle's dates in E on or after today (`due` itself when none is); otherwise it is `due`; `nextDue` is the first occurrence on or after today. In F, `neededCents` and `planCents` are at the requested scale; everything else is a month figure. Group and parent figures are sums, their `fundedWeeks` the minimum over their leaves with a need, their `status` the worst of their leaves. `fundedAhead` and `fundedWeeks` always use today. Inactive bills are ignored. A bad month, scale or mode is 400.
- **Coming up.** `comingUp` is every occurrence of an active pay, and of an active need by a date in a visible category, from today to 21 days ahead (both days included), whatever month is viewed: one entry per occurrence, judged by date only. Nothing before today or before an item's start date is listed; there are no overdue entries (changed 1 December 2026). A need's entry is named after its category and carries `covered`: true when the occurrence is covered, its upcoming occurrences taken in date order, by the need's covering money plus the strip's extra for that date (2.2: allocations already made from the month after today's up to the date's month); a pay keeps its own name and has `covered: null`. A need stays on the strip until its date has passed, covered or not. Ordered by date, then name, then a pay before a bill, then the item's id, so the order is the same on every database. `amountCents` is positive for a pay and negative for a bill; `categoryId` is the bill's category and null for a pay. Dates come only from the engine's schedules; the web client shows the list as sent.
- **Reconciling the budget to cash**, tested through the API: sum of positive leaf `availableCents` + positive `uncategorisedCents` + `unallocatedCents` + `futureDrawCents` - `cashOverspentCents` = total cash balance at month end.
- **Allocating.** `PUT /budget/{month}/categories/{id}` replaces the allocation (0 removes it), accepts `scale` and `mode`, is 409 for a category with line items. `POST /budget/{month}/fund-underfunded` accepts `scale` and `mode`; `categoryIds` may name a parent to mean its line items; hidden categories are skipped.
- **Funding options.** Every leaf category in `GET /budget/{month}` carries `funding: { toNeededCents, overfundedCents, lastMonthAllocatedCents, lastMonthSpentCents, averageAllocatedCents, averageSpentCents, averageMonths }`; a category with line items has `funding: null`. `toNeededCents` is the allocation that covers the month's Needed (allocated + underfunded). `overfundedCents` is how far the allocation is above the month's Needed, zero for a category with no need. The last-month and average figures are the allocation each option would set: they read up to three months before the month viewed, never before the month of the budget's earliest transaction or allocation, and are null when there is no such month; `averageMonths` says how many were averaged (rounded half away from zero). Spent is money out of the category in the month, floored at zero. The client applies an option with the ordinary `PUT`; there is no separate write, so every allocation rule applies, and like any hand allocation it is never refused for want of money. A category with no need gets no Needed options, and taking back what is left never sets an allocation below zero.
- **Bounds.** A budget month must be between 1900-01 and 2999-12, and transaction, valuation and schedule dates between 1900-01-01 and 2999-12-31; anything else is a 400. One absurd date would otherwise make every budget calculation walk thousands of months.
- **Preview.** `POST /scheduled-items/preview` with `{ startDate, schedule, count? }` returns `{ dates }`: the first occurrences on or after the start date (default 6, at most 24). It reads nothing from the database.
- **Runway.** Rows are `{ categoryId, name, availableCents, isParent, cells }` for visible leaves with a need (`isParent: false`). A cell's `neededCents` is what falls due in the period from today on (2.3); nothing overdue is added to the first cell (changed 1 December 2026), and `hasBill` means an occurrence of the leaf's need by a date falls in the period on or after today and its start date. Whether a cell is funded uses the leaf's covering money (2.2) when the month viewed is today's, so a need already paid early stays covered; for any other month every kind uses the viewed month's positive Available. A cell's `funded` means the category is covered through the end of that period, for a leaf and a parent alike, so once a category falls short its later cells are not funded even where nothing is needed. A visible category with line items that have rows gets a row with `isParent: true` just before them: each cell adds up its line items' cells (`neededCents` summed, `funded` only when every one of its line items' cells is funded, `hasBill` if any has one). Its `availableCents` is the sum over all its line items, hidden ones included, matching the List layout's figure for it. A category whose line items have no rows has none. Each period's `pays` lists every active pay landing in it with its amount times its occurrences there on or after today and its start date (as for `comingUp`; no deposit is ever matched), ordered by its first date in the period, then name, then id; `payCents` is their total. Labels are "30 Nov" for week and fortnight and "Dec 2026" for month and year.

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
- It is one database transaction, in this order: split lines (transactions with a `SplitParentId`), the remaining transactions, import tombstones, reconciliations, valuations, loan rates, loan terms, scheduled items, allocations, needs, payees, accounts, line items (categories with a `ParentId`), the remaining categories, category groups, then the budget row (its access and invite rows cascade). Links that would block the order (`TransferAccountId`) are covered by deleting transactions first.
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
- A request body naming another budget's row is refused the same way as an unknown id, on create and on edit, for every such field: `accountId`, `categoryId`, `payeeId`, `transferAccountId`, `loan.offsetAccountId`, `groupId`, `parentId`, split-line `categoryId`, bulk `ids` and `categoryId`, fund-underfunded `categoryIds`, and a scheduled item's `categoryId`. (`scheduledItemId` on a transaction and a scheduled item's `accountId` are gone, 4.15.)
- Two budgets with the same accounts and transactions give the same budget month figures as one alone; adding a transaction to one changes nothing in the other, including Unallocated, balances, payees, payee suggestions, needs by a date and pays.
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

**Principle: every amount lands.** Every YNAB transaction on an imported account that is not a tracking account becomes a row, or rows, of the same amount on the same date in that account, so the account's balance here is what its transactions in YNAB add up to, which is YNAB's balance unless the export says otherwise ("Accounts that do not add up", below). What the app cannot express as YNAB had it is landed in the smallest valid shape (below) and listed in the report with the reason. Nothing is dropped silently and nothing is guessed. Tracking accounts are the exception: here a tracking account's balance is its valuation, so it receives only the legs of valid transfers.

#### Shape: fetch, plan, apply

1. **Fetch.** Read the plan from YNAB. Nothing is open in the database while this happens.
2. **Plan.** A pure function, `ImportPlanner.Plan(export, budgetSnapshot, options)`, with no database or HTTP access, turns the export and a snapshot of the budget's current rows into an `ImportPlan`: a typed list of every create, update and delete with its field values, every degraded landing with its reason, and everything left alone with what differs. The export is checked against itself here (below). Most of the importer is tested at this level.
3. **Preview** returns the report made from the plan, and `planHash`. It writes nothing.
4. **Apply** fetches and plans again, compares `planHash`, and only if it is the same writes the plan in one database transaction through one service, `ImportWriter`. Any refusal rolls all of it back.

`planHash` is a hash of the canonical change set (each write's entity kind, source id and field values, in a fixed order), each account listed as not adding up (its source id, the sum of its transactions and YNAB's balance), the budget id, the plan id, `replaceAllocations` and the importer's version. It leaves out anything that depends on today's date, and no id the app generates ever enters it: a reference to something the plan itself creates is hashed by its source id (a payee by its normalised name), and a reference to something that already exists by its app id. Two plans of the same inputs give the same hash. If YNAB or this budget changed between preview and apply in any way that alters a single written value, the hash differs, nothing is applied, and the new report comes back with 409.

`ImportWriter` is the only code that writes an import. It creates transactions through `IngestService` and changes them through the same checks and apply steps `TransactionWriter` uses, so every write-path rule holds: invalid shapes refused, starting-balance limits, a reconciled other leg respected, both legs of a transfer changed together. (It no longer runs bill and pay matching: there is none, 4.15.) It may save more than once inside its one transaction; that is this operation's stated exception to "one `SaveChanges`", and the transaction is what makes it all or nothing. If a write is refused despite the plan, everything rolls back and the answer names the source row.

**The plan's reads are held to.** For every row the plan updates or deletes (both legs of a transfer and every split line included) the plan carries the `Revision` it saw in the snapshot. `ImportWriter` writes with that as the row's original value; it never reloads a row and saves it on the strength of an earlier decision. So an edit or a reconcile that commits at any moment after the snapshot, before or after the writer loads the row, makes the import fail with 409 and apply nothing.

**Cost: the apply stays linear (1 December 2026).** With EF Core's automatic change detection on, every read of `DbSet.Local`, `ChangeTracker.Entries` or an entry's state scans every tracked row, and the write paths make several such reads for each row they write, so the apply grew with the square of its size: a first import of about 9,000 transactions spent nearly all of its nine minutes in change detection. After its first save (groups, categories and accounts) `ImportWriter` turns automatic detection off, and back on in a `finally`; while it is off, the save override in `AppDbContext` runs `DetectChanges` once before it reads any entry, so budget stamping, revisions, concurrency tokens and held revisions behave exactly as before. Nothing the rows, closes and allocations reach reads a state that depends on detection: only Added and Deleted, which are set when a row is added or removed. What is known before the rows are written is read once, inside the transaction (`ImportLookups`): the import ids and tombstones stored on the accounts the plan writes to (nothing at all on a first import, which the target check has just proved empty) and which categories hold line items; the budget's allocations are read once and found by month and category. The unique indexes on (account, import id) for transactions and tombstones remain the last line of defence, turning a racing request into the usual 409. `ImportApplyCostTests` counts full change detections and database commands for an apply of N and 2N rows; `ImportApplyEquivalenceTests` holds every stored field, revision and report to what the apply wrote before the change. On an invented household of 9,000 source rows (sqlite) the apply went from 465 s to 6.7 s.

**One set of shape rules.** The rules for what a transaction may be (2.4, split lines, income, categories by account kind, transfers) move out of `TransactionWriter.CheckAsync` into one pure function, `TransactionShape.Check(draft, mode, accounts, categories, otherLeg)`, which returns a refusal code or none. `mode` says which caller it is (hand entry of a new row, hand edit, ingest, import), since they differ on when a category may be missing. `CheckAsync` loads what the function needs and calls it; `IngestService` and the planner call the same function. Nothing copies the rules.

**Imported transfers.** `TransactionWriter` gains an internal apply for imported pairs, used only by `ImportWriter`: it sets each leg's own state, memo and import id, and removes a row without writing a tombstone. On a re-run, a plain row that YNAB now has as a transfer keeps its row and import id and gains the link to the other side's row, which is found by its own import id if it already exists here and created with it if not; nothing is ever created without its import id, so no side can be counted twice. A transfer that YNAB now has as a plain row loses the link, and the other side's row is removed, without a tombstone, only when YNAB no longer has it.

**Accounts.** The part of `AccountService` that creates an account (sort order, the payment category through `PaymentCategories.CreateForAsync`, the close rule) is extracted so that `AccountService` and `ImportWriter` call the same code. The planner decides which payment categories will exist, so the in-memory figures below need nothing the writer adds.

#### Ingest

The HTTP ingest contract (4.5) does not change in this version. `IngestService` is the one service behind both the endpoint and the importer. The importer calls an internal method on it with parameters the HTTP body can never carry: category, income flag, split lines, a transfer with each leg's own state and memo, state, approval, "do not apply the payee's last category", and a leg on a tracking account.

- A transfer checks both (account, import id) pairs against existing rows and tombstones before creating anything. If either exists or was deleted here, neither leg is created and the pair is reported as one result.
- Rows the endpoint creates stay Uncleared and needing approval, as now.

#### Data model

- `Transaction.Revision`: an integer concurrency token, increased by the `SaveChanges` override of 4.10 for every changed transaction. Two writers changing or deleting the same row at once: the second fails and is answered 409 "try again", whoever they are. This is what stops an import overwriting a row that was reconciled or edited while it ran.
- `Transaction.ImportHash?`: a hash of the row's own fields as the importer last wrote them (date, amount, payee, category, income flag, memo, state, transfer account, split lines). A row is "untouched here" when its current fields still hash to this value.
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
- **An account with a balance and no transactions:** an account that is not tracking, whose `balance` is not zero, and for which the export holds no live transaction at all. That export really is incomplete. The message names the account and its balance; it is shown to the owner and never logged.
- On a re-run, when the export has at least one transaction: an export in which none of the budget's imported accounts that still hold imported rows appears; or one containing fewer than half of the import ids already on the accounts it does name. It is not the same plan, or its ids have changed. Rows on an account the export leaves out are not counted, since nothing in such an account is ever deleted.

Names and memos longer than the app's field limits are cut and listed. Deleted entities are ignored.

**Accounts that do not add up (a warning, not a stop; owner, 1 December 2026).** For every account, the planner adds up its live transactions in the export (the parent rows only, never subtransactions). Where that differs from the account's `balance`, the import is not stopped: the owner's first real import was stopped three times on loan accounts, about a month's interest apart each time, because YNAB's balance for a loan can include interest that its transaction list does not. The account comes across as its transactions stand, nothing is invented to close the gap (no balancing row: balances are derived from transactions), and the report lists it in `unbalanced` with the account's source id and name, the sum of its transactions, YNAB's balance, the difference (balance less sum), how many of its exported transactions are not yet approved, whether the sum equals the account's `cleared_balance` or `uncleared_balance` instead, its balance here after the plan (`hereCents`; in the report of an applied import, the balance after the apply), and these words: "{Account}'s transactions add up to {sum}, but YNAB shows {balance}: {difference} apart. It will be brought across as its transactions stand, so its balance here will be {sum}. Reconcile it after the import to correct the difference." followed, when they apply, by "{n} of its transactions is (are) not yet approved." and "They add up to its cleared (uncleared) balance instead." The report of an applied import words it as done: "It was brought across as its transactions stand, so its balance here is {sum}. Reconcile it to correct the difference." A closed account whose transactions add up to zero is closed by the import, and a closed account cannot be reconciled, so for one the middle sentence is "It will be (was) brought across as its transactions stand, at $0.00, and closed; nothing needs correcting." On a re-run, for an account already here, the middle sentence is "Its balance here is {here}, worked out from its transactions. Reconcile it to correct the difference.", where a preview whose plan changes the account's balance says "Its balance here is {now} and will be {after}, …": a preview that names a balance says whether it is before or after the plan, and a figure the applied report calls the balance here is the balance after the apply. A tracking account's balance here is its valuation, YNAB's `balance`, so for one the words are "It is a tracking account, so its balance here is a valuation of {balance}, YNAB's figure, and nothing needs correcting."

- **When it is listed.** On every preview, apply and `plan-changed` report where the gap still matters here: for an account that is not tracking, while its balance here after the plan differs from YNAB's (a figure that is honest because no row is removed or unlinked on an account that does not add up; a reconcile here with a balancing row to YNAB's figure settles it, and the line goes), except one closed here at zero, which has nothing to correct and could not be reconciled; for a tracking account, only on the run that creates it. It describes the source, not this run's writes, so it is its own list and not among `items`: an unchanged re-run with a standing gap still plans no writes and lists no items, and shows the warning.
- **Hashed.** Each listed account's source id, sum and YNAB balance are part of `planHash`, so a preview that warned of one gap never applies under another (`plan-changed`).
- **Logged as a count only:** the previewed and applied events carry the number of accounts listed, never a name or an amount.
- **Closing.** A closed account is closed after import only if the balance it will have here is zero: what the rows the plan writes on it add up to (a tracking account: its valuation). So an account is never closed with money in it: one YNAB shows at zero whose transactions are not is left open and listed; one whose transactions add up to zero is closed whatever YNAB shows. The close is the one by hand (`AccountCreation.CloseAsync`), run after the import's rows and allocations are saved, so a closed card's or loan's payment category is hidden unless it holds money in any month from today's on (4.8, "Hiding a payment category"; 1 December 2026).
- **Never a removal on its strength.** The import never deletes or unlinks a row here on the strength of an export in which that row's account, or its transfer's other account, does not add up: such an export may simply have lost rows. Every path that removes or unlinks a row here because the source lacks it (a row gone from YNAB; a transfer here that the source now has as a plain row, whose former other leg is rewritten or removed) goes through one rule, `MayRemove`: both accounts are in the export, not closed here and add up in the export, and both rows are untouched here and not reconciled. A delete is planned only in `PlanDelete` and an unlink only in `PlanUnlink`, each of which asks the rule first; a source-level test holds this. When the rule refuses for an account that does not add up, a row gone from YNAB is kept, counted as left alone and listed (`gone-account-does-not-add-up`), and a transfer is left alone whole, both legs, and listed (`left-account-does-not-add-up`), saying the account's transactions in YNAB do not add up to its balance there.
- **Available** is unaffected: it is worked out from the projected rows and allocations, never from an account's balance.

#### What is brought across

- **Accounts.** `checking`, `savings`, `cash` become Cash; `creditCard`, `lineOfCredit` become Credit; `mortgage`, `autoLoan`, `studentLoan`, `personalLoan`, `medicalDebt`, `otherDebt` become Loan; `otherAsset`, `otherLiability`, and any account with `on_budget` false that is not one of the loan kinds, become Tracking. An account of a kind the app does not know becomes Tracking, and is listed, if it is off the budget; in the budget it stops the plan. `ImportWriter` creates accounts itself. A loan is created with no terms (YNAB's debt fields are undocumented); the report says to enter its rate and repayment, and that its repayments came across in the categories YNAB had for them while the loan's own payment category here starts empty, unless the owner chose one of those categories as its payment category (below). It also says, in both forms: "When you enter its terms, set the next repayment date to the next one due: repayments already made are not matched to earlier dates." A tracking account is created with the kind `Other`, a new kind added to the three in section 3 and offered in the account dialog, and gets one valuation: YNAB's `balance` as at the day of the import. A closed account is imported and then closed if the balance it will have here is zero (what its rows add up to; a tracking account, its valuation); otherwise left open and listed.
- **Starting balance.** An account's earliest transaction whose payee is named "Starting Balance" becomes the account's starting-balance row, with import id `ynab:{id}`, and never carries a category or the income flag whatever YNAB had on it. If there is none the account has no starting-balance row.
- **Groups and categories.** YNAB sets `internal` on every category group, its own and the owner's alike, so a group's flag is never read. Only a category's own flag marks YNAB's own categories. These are recognised, mapped and not created:
  1. **Uncategorised:** a category flagged `internal` itself with one of the uncategorised names (trimmed, any case). It means no category. It is optional.
  2. **Inflow:** of the other categories flagged `internal` themselves, the only one, whatever its name; if there are several, the one with an inflow name, if exactly one has. It means the income flag. Any other category flagged `internal` itself (a payment category excepted) is treated as uncategorised: it is not created, its rows wait for a category, and it is listed by name on the first import, and on a later run only when a row it names is written.
  3. **Payment:** a category in the group named "Credit Card Payments" (trimmed, any case, matched as data) whose name equals one Credit or Loan account's name (trimmed, any case); when several accounts share the name, the only one open in YNAB, which is listed. It maps to that account's own payment category, whatever its flags. A category outside that group is never a payment category. The run that creates the accounts lists every pairing in one item, and each card no category matched.
  4. **Every other category** is ordinary. On the first import it always comes across, used or not, in a group created from its own group (name, order, `ExternalId`), hidden as its own `hidden` (or its group's) says. Nothing is listed for it, except a category in the payment group that matched no account, which is listed once, when created, as possibly belonging to a card closed or deleted in YNAB.
  A category whose group is not in the export goes to a group "Hidden in YNAB" if it is hidden, otherwise to "Removed in YNAB", hidden, as a removed category always has, and is listed once, when created, saying its group is gone. A group with no category to create is not created, so YNAB's own containers never appear. Groups and categories keep the export's order. Category names need not be unique here, so two of one name both come across unchanged. A category id that transactions use but the export does not list becomes a hidden category "Removed category 1", "2" and so on in "Removed in YNAB". The made-up groups have fixed source ids as their `ExternalId`, so a re-run finds them again.
- **Needed, from YNAB's target fields.** Only these are set, and only when the category is created: `goal_type` `NEED` with `goal_cadence` 1 and `goal_cadence_frequency` 1 becomes monthly; `NEED` with cadence 2 and frequency 1 becomes weekly; `MF` becomes monthly, set aside. The amount is `goal_target`. For `NEED`, `goal_needs_whole_amount` true is set aside and false is top up. Every other target sets nothing and is listed with its amount and date. Categories start at Important.
- **Payees.** Created by name as transactions need them. Transfer payees are not created. The payee's last category is never applied to an imported row.
- **Allocations.** Each month's `budgeted` for each mapped category becomes that month's allocation, a negative one included (money taken back out is a valid allocation here). When two or more YNAB categories are one category here (for example two categories in the payment group named like one card), their allocations are added together month by month, the final sum held to the bound above, and the run that writes them lists once which categories were combined. These are history and are written as they stand; the report lists months where Unallocated ends below zero.
- **State.** A row YNAB has not approved is Uncleared and needing approval, whatever its `cleared` value: here, a row waiting for approval is always Uncleared. An approved row takes the state of the same name (`uncleared`, `cleared`, `reconciled`), provided it has a category in the sense of section 3 or is a plain row on a loan, which takes none; if it has none it is Uncleared, needing approval, and listed (`approved-without-category`). A plain loan row is never so listed. A re-run brings an untouched plain loan row that an earlier import left Uncleared and waiting to the source's state; one ticked here that now equals the source is neither written nor listed.
- **Transactions.** Import id `ynab:{id}`. A split becomes a split with one line per subtransaction. A transfer is one pair: each leg has its own side's import id, state and memo, and the category sits on the cash leg only.
- **The smallest valid shape.** The planner runs the same shape rules the write path runs. When they refuse a row as YNAB had it, the row lands instead as a plain row: same account, date, amount, payee and memo; no category, no split, no transfer link; Uncleared and needing approval; listed with the rule that refused it. For a transfer, each side lands as its own plain row in its own account (a side on a tracking account is not landed). This covers, among others: income on a card or a loan; a split with an income line, an uncategorised line or lines that do not add up; a split with a transfer line, and the other account's side of that line; a transfer between a card and a loan or tracking account; a transfer whose two sides do not agree (other id, account, opposite amount); a transfer whose other account is not in the export; a row whose category has line items here. A transfer between two tracking accounts is not landed at all.
- **Reconciled.** When an account is created, if any of its rows landed Reconciled it gets one `Reconciliation` at `last_reconciled_at` for the sum of them.
- **Not brought across:** flags, scheduled transactions (listed in the report as possible needs by a date and pays: "... It was not brought across; add it as a need by a date or a pay if you want."; the client's group title is "Possible needs by a date and pays"; the item code `possible-bill-or-pay` is unchanged), payee locations, notes, money movements. Nothing an import writes is matched to a need or a pay (4.15).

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
- **Gone from YNAB.** A row is deleted here only if it is untouched and not Reconciled (for a transfer, both legs), its account is in the export, the account of its other leg (if it is a transfer) is in the export too, neither account fails to add up in the export ("Accounts that do not add up": otherwise it is kept and listed), and the export has at least one transaction. No tombstone is written for it (a tombstone records a person's delete; AGENTS.md). The report counts these before anything is applied.
- A row the owner deleted here has a tombstone and never returns.
- **Allocations** are not touched unless `replaceAllocations` is true, which replaces every month's allocations for mapped categories with YNAB's. Allocations carry no concurrency token: an allocation typed in at the same instant as such a run may be overwritten, which is accepted because the owner has just asked for exactly that replacement.

#### The report

The app's own words throughout: it never shows YNAB's field codes or product terms. A target is described in plain words ("a monthly amount", "a balance to reach by a date").

- Counts created, updated, deleted and left alone for each kind, and every listed item above with its reason.
- **Accounts that do not add up** (`unbalanced`), as above. The web client shows them in the dialog's warning style just above Apply, which stays enabled, and at the top of the result.
- **Balances:** for every imported account that is not tracking, the balance here after the plan against YNAB's `balance`. On the first import the balance here must equal what the account's transactions in YNAB add up to (anything else is a planner fault and stops it as one that cannot be planned). A difference from YNAB's `balance` is shown with its causes: the account's transactions in YNAB adding up to something else ("Accounts that do not add up"), and on a re-run rows edited, reconciled, deleted or added here, rows skipped because their account is closed here, and pairs not created because one side already existed or was deleted here.
- **Available:** for the current month, each category's Available against YNAB's `balance` (the sum of the balances when several YNAB categories are one category here, as one line), worked out by running the engine on the snapshot with the plan applied, in memory. Differences are shown for information; the two apps treat cards and overspending differently. The projection is built from the plan alone. If the engine throws on it, the planner is at fault and the preview says the import cannot be planned, with the exception's type logged.

#### Web client

On the budget's own Budget settings page (reached from the budget menu), admin only: "Import from YNAB" opens a dialog in three steps: paste the token and choose the plan; read the preview; apply. A re-run starts at the preview with the plan already known. The token field is a password field with `autocomplete="off"` and `spellcheck="false"`. The token lives only in that field: it is passed straight to the request function, never put in a query key, cached mutation state or browser storage, and the field is emptied when the dialog closes, after Apply, and on any error that is not a retry.

#### To confirm at the first real run

These are undocumented and the preview is built to expose each: whether the plan export holds all history and leaves out pending rows (an account with a balance and no transactions stops; one whose transactions do not add up is listed: at the first real run, two loan accounts were each about a month's interest apart, read as YNAB's loan balance including interest its transaction list does not, which is inferred from one owner's data and not confirmed against documentation); how card payment categories and "Starting Balance" are identified (matched by group and name; a category in the payment group that matches no account is brought across as an ordinary one and listed); and, learned from a names-and-flags check of real data, that YNAB sets `internal` on every category group and only a category's own flag marks YNAB's own categories; whether ids are stable between runs (the half-the-ids rule stops a re-run if they are not); whether YNAB's plan ids always have the shape of a UUID (if not, the plan list is empty of usable plans and says so).

#### Tests required

Planner, pure, with invented exports:

- Each account kind. Milliunits that are not whole cents, an extreme amount, a bad id, a duplicate id and a bad date each stop the plan. An account with a balance and no transactions stops the plan (not a tracking account, nor one at zero). An account whose transactions do not add up to its balance is planned with its `unbalanced` line, figures and words (cash, loan, tracking, several at once), lands with the balance its transactions give and no row invented, and a closed one is closed only when its transactions add up to zero; `planHash` changes when the gap changes.
- State: not approved and cleared lands Uncleared and needing approval; approved, cleared and uncategorised lands Uncleared and listed, except a plain row on a loan, which lands Cleared and approved and is not listed; a re-run updates such a row an earlier import left waiting, and lists nothing for one ticked here that equals the source or one reconciled here; approved and reconciled with a category lands Reconciled.
- A transfer as one pair with each leg's own state and memo; card to card; cash to loan with a category; card to loan as two plain rows; a transfer with a tracking account from each side; tracking to tracking not landed; sides that disagree as plain rows.
- A split; a split with an income line, an uncategorised line, lines that do not add up, and a transfer line, each landed as a plain row and listed.
- Income on a card and on a loan. A starting balance that YNAB had as income lands with neither category nor income flag, and plans no change on a re-run.
- Each target mapping and each unmapped target listed, with no YNAB code or term anywhere in the report text.
- A removed category, found again on a re-run. Real-shaped data with every group flagged: every ordinary category in its own group in source order, hidden where the source says, never-used ones included, no container group created, one pairing item. Payment categories matched by group and name in any case, a closed card's included; an owner's category of a card's or loan's name elsewhere stays ordinary; one in the payment group with no account is listed; two accounts of one name with one open, and with both open (a stop). An inflow category with an unexpected name is income; two unexpected flagged ones stop; one named like an inflow name but not flagged is ordinary; no inflow with transactions stops. Two categories that are one here: allocations summed, one Available line, the bound on the final sum. The `unbalanced` words in each case of which part of the balance the transactions match; an unknown account kind off and in the budget.
- `planHash` changes when one amount, one allocation, one local edit or the `replaceAllocations` option changes, does not change with the date, and is the same for two plans of the same inputs on a first import.
- Choosing a payment category: no choice leaves the plan and hash as they were; a loan with a chosen category (its cash rows and cash-to-loan transfers on the payment category, no ordinary category or empty group made, allocations moved, one Available line, its target listed and no Needed, the pairing and loan items); a card with a chosen hidden category (card spending plain and listed, cash spending categorised); every refusal answered 400 with nothing planned; the two report lists; the hash differs between no choice, a choice and another choice.
- Every row shape the planner can produce, as YNAB had it or degraded, is accepted by `TransactionShape.Check` in import mode; and the hand-entry, hand-edit and ingest tests that existed before the rules moved still pass unchanged.

Through the API with `StubYnab`:

- Accounts that do not add up: an unbalanced loan previews with the warning and applies with the balance its transactions give; closed ones left open or closed by what their transactions add up to; a gap changed between preview and apply is `plan-changed`; an unchanged re-run with a standing gap plans no writes, lists no items and still warns, until a reconcile here to YNAB's figure; a re-run against an export that lost fewer than half of an account's rows while YNAB's balance is unchanged deletes nothing, keeps the balance, lists each kept row, and a re-run after that plans no writes; an account already here is described by its balance now and after the plan, and the applied report's figure and words match its real balance afterwards; an account at YNAB's figure that the run itself takes off it is listed; a lost transfer leg on an account that does not add up leaves the transfer whole and both balances as they were; a source-level test that every removal goes through the one rule; one closed here at zero is not listed on a re-run; a tracking account is listed only on the run that creates it; the applied report is worded as done; the previewed and applied events carry the count and no name or amount.
- Preview writes nothing: the full contents of every table are equal before and after, on a first import and on a re-run that plans updates and deletes.
- Apply with a stale `planHash` applies nothing and returns 409 with the new report. A changed amount in YNAB between preview and apply does this.
- All or nothing when a late write is refused. A second apply after a successful one creates nothing, valuations and reconciliation rows included.
- A non-empty budget and a different plan refused; a plan id that is an alias, not in the list, or not the id that comes back, refused; a member refused; another budget untouched.
- The importer racing a reconcile, and racing a memo edit, of a row it plans to update, interleaved by hand at two points: after the snapshot but before the writer loads the row, and after the load but before the save. Each time the import fails with 409, applies nothing, and the row is as the other writer left it.
- A second import while one runs is 409; an aborted request frees the lock.
- Re-run: an edited-here row left and listed; a Reconciled-here row left; a transfer with one edited leg left; a gone row deleted only when untouched, with no tombstone; a tombstoned row not returning; a re-run after a local delete, a local amount edit and a reconcile with a balancing row still runs, with the balance difference explained; an account missing from the export loses nothing; an empty export deletes nothing; fewer than half the ids refused; allocations untouched without the flag and replaced with it; a category deleted here returns only when needed; an account closed here; a plain row that becomes a transfer, including after its closed account is reopened, with each account's balance right and nothing counted twice; a transfer that becomes a plain row, with no tombstone written.
- A loan imported with no terms: the accounts list, its register and the budget month all load, and its terms can then be entered. An imported tracking account can be renamed and its kind changed.
- A chosen payment category: applied, its payment category carries YNAB's id as its `ExternalId` and every balance is equal; an unchanged re-run sending nothing plans no writes, lists nothing and offers nothing; a re-run sending another choice for an account already here is refused, and one already in effect is accepted and changes nothing; a re-run creating a new loan cannot choose a category already here; entering the loan's terms afterwards makes the repayment need by a date on that category; an Apply whose choices differ from the preview's is `plan-changed`; a malformed choice is refused before any request; the token test with choices sent.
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
| GET `/payees?query=` | | as 4.4, now also matching other names, each payee with its `usedCategories` |
| GET `/payees/all` | | `[{ id, name, lastCategoryId, transactionCount, otherNames: [{ id, name }] }]`, by name |
| PATCH `/payees/{id}` | `{ name?, lastCategoryId? }` (`PatchBody`: `lastCategoryId` may be cleared) | the payee |
| POST `/payees/{id}/merge` | `{ intoId }` | the payee merged into |
| DELETE `/payees/{id}` | | 204 |
| DELETE `/payees/{id}/names/{nameId}` | | the payee |

- **Rename.** The new name is cleaned as an entered name is (trimmed, repeated spaces kept to one), 1 to the payee name limit. If its normalised form is unchanged (a change of case or spacing), only `Payee.Name` and that name row's `Name` change. If this payee already answers to it (renaming back), that row becomes the shown name and nothing is added. If another payee answers to it, it is a 409 whose detail says to merge instead. Otherwise a name row is added. The old name stays as an other name. No transaction row changes: rows point at the payee by id.
- **Merge** moves every transaction and split line of the first payee to the second, moves the first payee's name rows to the second, and deletes the first, in one save. `intoId` must be another payee of the same budget. The second payee keeps its own name; it keeps its suggested category, or takes the first's if it has none. A merge cannot be undone, and the confirmation says so.
- **Merge changes one field.** On each moved row it sets `PayeeId` and nothing else; `Revision` rises as for any change, and `ImportHash` is handled as below. (There is no bill and pay matching to run since 1 December 2026, 4.15.) It is done as tracked updates by one method beside the hash, `TransactionWriter.MovePayeeAsync`, which the payees endpoint calls; it never goes through the draft-and-apply path.
- **Merge and reconciled rows.** Which saved payee a row points at affects neither any balance nor any budget figure, so merge moves reconciled rows too. This is the one way a reconciled row's payee pointer changes without an unlock. Changing the payee of a reconciled row by hand is still refused; renaming a payee changes what that row shows, as it does for every row.
- **Delete** is refused with 409 while any transaction or split line uses the payee; its detail says to merge it into another. Deleting removes its name rows.
- **Removing an other name** makes that name free again, so a later row arriving with it creates a new payee. The payee's own name cannot be removed (409). On the next import re-run, untouched imported rows whose source name was that one move to whatever the name then resolves to; the panel always says so before a name is removed (which rows arrived under which name is not recorded).
- `lastCategoryId`, when set, must be a leaf category of this budget, loaded through the filter like every id from a request.
- **Suggested categories** (owner, 1 December 2026: the register's Category list starts with every category used with the chosen payee). Each payee `GET /payees?query=` returns carries `usedCategories: [{ categoryId, count }]`: every category its rows and split lines use in this budget, counted per category; income counts as `categoryId: null` (Unallocated). A split's parent has no category, so only its lines count; a transfer has no payee; starting balances and hidden categories are left out. Order: count, most first; then the latest date it was used, most recent first; then `categoryId` (null first), sorted in memory so Postgres and sqlite agree. A merge moves rows to the surviving payee, so their history counts there. It is read in one grouped query for every payee the search returns, so a search costs the same number of queries however many payees match (`PayeeSuggestionsTests` counts them); no endpoint was added, so the isolation sweep's existing case covers it. The register's Suggested list is these, then the payee's `lastCategoryId` if it is not among them (so a category set in Budget settings for a payee with no history still suggests itself); choosing the payee fills in the first (4.13).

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
- A reconciled row's payee still cannot be changed by hand.
- Delete: refused while used, allowed when not, names removed.
- Removing an other name: the name then creates a new payee; the payee's own name cannot be removed.
- `GET /payees/all` counts a split parent once and its lines not at all.
- Suggested (`usedCategories`): order by count then latest use, a tie broken by id; split lines counted and the parent not; hidden categories left out; income as null; another budget's rows never counted; a merged payee's rows count under the payee it was merged into; one query over transactions per search, whatever the number of payees.
- Importer: after a rename and after a merge, an unchanged re-run plans no writes and lists nothing; a merged split row and its lines stay untouched; a row edited here before a merge stays edited after it; a hand change of a row's payee is listed as edited here; a new source row whose name is an other name lands on that payee; a re-run after removing an other name moves the untouched rows; removing a name between preview and apply gives 409 and applies nothing.
- Races, interleaved by hand, each answered 409 and never 500: a merge and an edit of one of its rows; a merge and an import apply; a merge and a reconcile; a merge of A into B and of B into C; a rename and a merge of the same payee.
- Isolation: another budget's payee, name row or category (`intoId`, `nameId`, `lastCategoryId`) answers as an unknown id; the 4.10 sweep and body-id tests gain the new routes and fields; deleting a budget removes its name rows.

### 4.13 Splits in the register

Client only; the API is 4.4's `splits` on `POST` and `PATCH /transactions`. Design reference: `mockups/register.html`.

- The add and edit row's Category box offers the categories (Unallocated first), then Split (`L.split`), except on a starting balance; it never offers a transfer. Typing or choosing Split opens the lines beneath the row; a row is a split or a transfer, never both. Every answer in the box has its own label, case ignored (`entryOptions`): Unallocated and Split keep their words, and a category whose name matches one of them or another category's is shown with its group, "Split (Bills)", then a number, "Groceries (Food, 2)". Text is read only by finding the one answer with that label (`findOption`), so no category name can be read as Split.
- A transfer is chosen in the Payee box (owner, 1 December 2026). A transfer between a cash account and a card or a loan is a **payment** (owner, 1 December 2026: "It should actually show as a Payment, not a transfer"), listed as "Payment: {account}", the other account's name, from either side; every other pair is "Transfer: {account}". Its answers (`payeeOptions`) are the payments, then the transfers, each in account order, for each other open account (and the closed account of a transfer being edited), then saved payees; placeholder "Payee or transfer". A saved payee whose name matches a payment's or transfer's label, case ignored, is listed as "Name (payee)" and sent as its own name. The box's text is read only through `findOption` on those answers: a transfer, a saved payee, or else a new payee's name, except that text beginning "Payment:" or "Transfer:" (case ignored) that names no answer is refused in the row, "Choose the account from the list.", with the Payee box marked. A starting balance is offered no transfer. A stored transfer opens with its label in Payee and the focus there, and an emptied Payee box on it is refused ("Enter a payee."), so a cleared box never turns it into a plain row. On a stored transfer, Payee text that would make a new payee is refused too ("Choose a payee or an account from the list."), so a stray keystroke never unlinks it; choosing an existing payee does.
- With a card payment in Payee (cash with a card, from either side) the Category cell shows the card's payment category name as words, not a box (the server's `transferCategory` name on a stored one, otherwise the Category box's label for the account's `paymentCategoryId`), and nothing is sent for it. With any other transfer that has no budget effect (`transferCarriesEffect`, mirroring 2.4) the cell shows "No category on a transfer" and no category or income is sent. One that carries an effect (cash with a loan or tracking account) keeps the Category box (placeholder "Category"), offering the categories and Unallocated (money in from a loan is a redraw) but not Split. It must be answered, from either side and on a stored transfer as on a new one, since the server needs it for the whole transfer and puts it on the cash leg: "Choose a category for this repayment." when one side is a loan, "Choose a category for this transfer." with a tracking account; Split is refused, "A transfer cannot be split." A stored transfer opens with its Category box showing `transferCategory` (empty when the server reports none, on either leg), never a guess from the account groups or `needsCategory`, and an edit from either leg changes it.
- A loan payment fills in its category (owner, 1 December 2026: "When I make a loan payment, the category should automatically choose the category that is tied to it"). When Payee becomes "Payment: {loan}" on a cash account, or "Payment: {cash}" on the loan's own register, and the Category box is empty or holds an earlier fill the person has not touched, the box is filled with the loan's payment category (`loanPaymentDefault`, from the account's `paymentCategoryId`). While it is still that untouched fill it follows the direction: an amount only in the column that makes it a redraw (In on the cash side, Out on the loan's: money out of the loan into cash) switches it to Unallocated, and back. A category the person typed or chose is never changed for them; a hidden payment category fills nothing. A category a remembered payee filled in, untouched since, is replaced by the loan's for a loan payment and taken away for any other transfer. Any split lines are kept hidden and come back if Payee changes back. A missing category on an ordinary row says "Choose a category. Use Unallocated for income. For a transfer, choose the account in Payee."
- In the list money going into a card or a loan from cash reads "Payment to {card or loan}" on the cash side and "Payment from {cash account}" on the card's or loan's; money coming out of a card or loan into cash (a redraw, a refund) reads "Transfer from {card or loan}" and "Transfer to {cash account}", as does every other pair; the direction is the stored amount's sign. The Category column shows `transferCategory`'s name (Unallocated for its income) on both legs, a card payment's payment category included, and "Transfer" where there is none.
- Above phone width the register's columns are fixed by its header (`table-layout: fixed`; owner, 1 December 2026: entering edit mode, adding a row, a split's lines or a transfer in Payee never changes a column's width). Date (132 px), Out and In (112 px), Running total (120 px) and the selection and state columns (40 px) have fixed widths, Payee 22%, Category and Note share the rest; a figure wider than its column is cut short with an ellipsis and keeps the whole figure as its title; the table is at least 960 px and scrolls sideways below that. Editors fill their cells. With the running total hidden its column keeps no width and the state column is wide enough for the edit row's buttons, in every state. At phone width the table lays out from its contents as before.
- Every idle row is one line above phone width (owner, 1 December 2026: thin rows). Payee, Category and Note, like the money cells, never wrap: text wider than its column ends in an ellipsis, the cell keeps the whole text as its title, and the whole text stays in the page for screen readers. Every idle row (a row waiting for approval, one showing the "Choose a category" chooser, a reconciled row, a split's lines) is 33 px: the chooser is held to 22 px to fit. The add and edit row and the unlock prompt keep their own height. At phone width rows lay out and wrap as before.
- The Note column shows a row's own memo and nothing else (owner, 1 December 2026). What a row waiting for approval still needs ("From the bank. Tick to approve.", or "From the bank. Choose a category, then tick to approve.") is the description of its state control (`aria-describedby`) and part of that control's hover title, never its name; the bold row, the state circle, the legend and the banner above the table say the rest. The register's search reads payee and category only, so those words never match.
- The register shows a transaction's date as dd/mm/yyyy (`numericDate`, "30/11/2026"), as the date box shows it in an en-AU browser, so a row keeps its shape on entering edit; it fits the Date column's 132 px idle and editing. Other pages keep their own date text.
- A click on the current row opens it with the box under the clicked cell focused and its text selected, so typing replaces it (owner, 1 December 2026): Date, Payee, Category, Note, Out or In (`fieldAtColumn`). A click on a cell with no box in the edit row (the select box's cell, the running total, the state cell) opens on Payee, as `E`, Enter and the Edit control do; a click on a split's line maps by column, so its category (in the Payee column) opens the parent on Payee. Where the edit row's Category is words (a card payment) or the quiet note (a transfer with no budget effect), a Category click falls back to Payee. The focus is placed once, when the edit row is drawn, from the field asked for then; a later render or the payee search answering never moves it. Whatever box a row opens on, its text is selected; a date box selects its first part.
- The columns can be resized (owner, 1 December 2026). Above phone width each of Date, Payee, Category, Out, In and Running total has a handle on its header cell's right edge; Note has none and takes what the others leave, and the selection and state columns are fixed. A drag (pointer capture, live, stored on release), Left or Right (8 px, 32 with Shift) or Home (the floor) sets that column's width in px; a double-click sets it back. Floors: Date 132 px (the date box), the rest 80 px; nothing above 640 px. Payee left as it was stays 22%, Category left as it was shares with Note, and a column set back to its usual fixed width is no longer stored. The table is at least 960 px, or wider so that Note keeps 80 px, and scrolls sideways. Each handle is a focusable `separator` ("Resize Payee column", vertical, `aria-valuenow/min/max` in px) reached by Tab after the header's box; keys pressed on it never reach the register's shortcuts. The widths are display only, one set per budget for all its registers, remembered in this browser (`registerColumnsKey`), never sent to the server, clamped on read and ignored at phone width. Reset columns in the Filter window clears them and is available only while one is set. Edit mode never changes a width, custom or not.
- Each line is a `tr.editing.split` row: a Category box in the Payee column offering leaf categories only (no Unallocated, no transfers), a Note, Out and In, and Remove. Two lines open when a row becomes a split, the first with the category the box last held. Every row of the add or edit row, lines and closing row included, is `tr.editing`, which the hidden-running-total rule (`table.no-run`) leaves whole. A closing row holds Add line, what is left to split, and the row's Save, Cancel and Delete, so Tab runs row, lines, Add line, Save. Add line focuses the new line's Category box; Remove focuses the line that takes its place, or Add line.
- Enter in any field saves the transaction; Escape cancels; Enter or Space on Add line or Remove presses that button only.
- Left to split is display arithmetic (`leftToSplit`, integer cents through `parseAmountEntry`): "Left to split $12.40", "All split", "$3.00 over the total", or "Check the amounts". Nothing is filled in and nothing is refused because of it.
- Before the round trip the client refuses only what it cannot send: an amount it cannot read, a line with something typed and no category ("Choose a category for line 2.", with that line's box marked and pointed at the alert), a category not in the list, and a split with no lines left ("A split needs at least one line.", since an empty list means "not a split"). A blank line is left out; a line with a category and no amount is sent as 0. Any refusal from the server, on any row, shows in the row's alert in its own words and the row stays open as typed; editing the row takes the alert away. A stored split whose lines and amount are as they were sends no lines, so they are not read at all; a stored line on a hidden category opens showing it as "Name (hidden)", an answer for the lines only.
- An edit (`editBody`) sends `transferAccountId` only when Payee names a different account or none: becoming an ordinary row sends `transferAccountId: null` with its payee, and the category the box holds only when it differs from the transfer's (`transferCategory`; with an empty box, `categoryId: null` and `isIncome: false`, since the stored fields may sit on either leg); becoming a transfer sends no payee (the server removes a transfer's). A transfer whose account is unchanged sends only its changed fields, its category compared with `transferCategory`.
- A new split sends `splits` only. An edit (`editBody`) sends: to become a split, `splits` plus `categoryId: null` or `isIncome: false` for a category or income, and `transferAccountId: null`, `categoryId: null` and `isIncome: false` for a transfer (whose category or income may sit on either leg); a split whose lines (compared in order by category, amount and memo) or amount changed, every line and the changed amount; a split with only its date, payee or note changed, those fields alone, so the lines keep their ids; leaving a split, `splits: []` with the new category, `isIncome: true` or `transferAccountId`. A row becoming a transfer with no budget effect (not cash with a loan or tracking account) also sends `categoryId: null` or `isIncome: false` for what it had. Lines hidden by a change away from Split stay in the form until the row is saved or cancelled.
- In the list a split shows Split and the running total; its lines always show beneath it with their own note and amount. Clicking a line acts on its parent; lines have no box or tick of their own.
- A remembered payee's category is never filled in on a split, and never for a transfer's answer in the Payee box.
- Save in the edit row on a row waiting for approval (`needsApproval`) adds `approveIfReady: true` to the edit, and sends it even when nothing was changed, so Save approves the row once it has a category (4.4); the client does not judge whether it has one. The answer says whether it was approved: the toast is "Saved and approved" and the undo step "changed and approved ...", otherwise "Saved" and "changed ...". The row's quick category list and the bulk bar never send it.

### 4.14 Undo and redo

Brief 5.2 and 5.1, with the owner's decisions of 1 December 2026: undo is for reversing a recent mistake in entering a transaction or an allocation; the server keeps a journal of those changes, and the client sends "undo this step" or "redo this step"; each page offers the last 5. The client holds only the list of step ids, in memory. This replaces the brief's earlier wording, in which the client would send the compensating change itself: only the server can properly reverse a delete (the row must come back with its own id and import id) or a reconcile.

**Two kinds of step.** A register step holds whole transactions, with the tombstones and the reconciliation record the change wrote. An allocation step holds allocations. A step is one kind or the other, never both.

**Data.**

| Entity | Fields beyond Id |
|---|---|
| `UndoStep` | BudgetId; UserId; CreatedTicks; Kind (Register, Allocation); Format; IsUndone; Rows |

- `UserId` is the person who made the change (`AuthPrincipal.UserId`). No foreign key: the fixed test admin has no user row. With no user id, `Record` still inspects the change (so its guard below runs under the test admin) but stores nothing.
- `CreatedTicks` is the UTC time as a `long`, so steps can be ordered in SQL on both databases; order is `CreatedTicks` then `Id`.
- `Format` is 2 (raised from 1 by the migration of 4.15, which drops two columns from `Transaction`). A migration that adds or drops a stored column on `Transaction` or `Allocation` either raises the format the code writes or deletes all steps; a step whose format is not the current one answers `undo_step_gone`.
- `IsUndone` is a concurrency token and flips on every undo and redo.
- `Rows` is JSON text written and read only by `UndoJournal`. It is never returned by an endpoint and never logged.
- `UndoStep` is budget data: a fifteenth `IBudgetOwned` entity, with everything 4.10 requires of one (the filter; `BudgetRemoval`, its `Deletes` list and statements; the model-against-list test; the budget deletion test; the isolation sweep; the Postgres migration test's table list). Index (BudgetId, UserId, CreatedTicks). Migration `UndoSteps`, made with the tool.
- The same migration adds `Account.ReconcileRevision` (int, a concurrency token, raised only by `Reconciler.ReconcileAsync` when it reconciles and by the undo or redo of a step that holds a `Reconciliation`; never by the save override, the `Payee.Revision` pattern). `Allocation` gains no token: every check-then-save on allocations, undo included, runs inside `BudgetService`'s serialisable transaction, which is the one rule that serialises them.

**What a register step holds.** The unit is the whole transaction, never a loose row. A whole transaction is a top-level row, every split line under it, and for a transfer the other leg and every line under that. For each whole transaction the change touched in any way (a field of any of its rows, a line added or removed, a leg added or removed), the step holds a before image and an after image of every one of its rows; rows the change left alone have equal images. The other leg of a transfer (and any line under it), when the change left it alone, is a context row: it is in the step only to show the transfer is still the same transfer. A whole transaction the change created has no before images; one it removed has no after images. `UndoJournal.RecordAsync` therefore loads, without tracking, any row of a touched transaction that the write did not load.

- An image of a `Transaction` is every stored column except `BudgetId` (so it includes `ImportId`, `ImportHash`, `State`, `NeedsApproval`, `IsIncome`, `IsStartingBalance`, `IsBalancing`, `TransferAccountId`, `TransferPairId`, `SplitParentId`, `CreatedAt`). `Revision` is kept beside the image, not in it: it is never compared (below). A test fails if `Transaction` gains a stored column the image does not carry.
- An image of an `ImportTombstone` is its id, `AccountId` and `ImportId`; of a `Reconciliation`, its id, `AccountId`, `At` and `BalanceCents`. Only tombstones and the record the change itself wrote or removed are in the step.
- Timestamps are compared after a round trip through the database, and Postgres keeps microseconds: `Transaction.CreatedAt` and `Reconciliation.At` are truncated to whole microseconds where they are made.

**What an allocation step holds.** For each allocation the change wrote: month, category, the amount before and the amount after. A missing row and a row of zero are the same thing here.

**Recording.** These call `UndoJournal.RecordAsync(kind)` immediately before their one `SaveChanges`, so the step lands with the change or not at all:

- Register: `TransactionWriter.CreateAsync`, `UpdateAsync`, `DeleteAsync` and `BulkAsync`, and `Reconciler.ReconcileAsync`.
- Allocation: `BudgetService`'s two writes, `PUT /budget/{month}/categories/{id}` and `POST /budget/{month}/fund-underfunded`.

`RecordAsync` runs `DetectChanges` and reads the change tracker. For a register step it takes the added, changed and deleted `Transaction`, `ImportTombstone` and `Reconciliation` entries (original values before, current values after), widens them to whole transactions as above, and ignores added `Payee` and `PayeeName` rows, a payee's `LastCategoryId`, and an account's `ReconcileRevision`. For an allocation step it takes `Allocation` entries only. Any other budget-data entity changed in that save is a programming error and it throws; the existing test suites exercise that guard on every write. A save that changes nothing of the step's kind records no step. A change whose step would hold more than 2,000 rows, counted after widening to whole transactions, records no step: the write still happens and its `undoStepId` is null.

Each of these is exactly one step: adding a plain row, a transfer or a split; an edit (including one that adds or removes a transfer leg, or replaces split lines); a delete; a tick, an approve, an unlock; a Save in the edit row that also approves (undo puts the row back uncleared and waiting, as it was); a bulk action (only the transactions it changed); a reconcile (every transaction it locked, the balancing row if any, and the record); one typed allocation; one fund-underfunded call (every allocation it wrote).

Not recorded, so not undoable: ingest, an import, a payee rename, merge or delete, a scheduled-item edit, and category, need, account and valuation changes. Each changes rows in ways that make earlier steps on them stale (below).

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
| 409 `undo_refused` | the result would break a rule as things stand now | "This cannot be undone: " (or "redone: ") then the reason. A shape or date refusal gives the rule's own words; a closed account "{name} is closed. Reopen it first."; a missing account, category or payee "something it used has since been deleted."; a category that now holds line items "{name} holds line items. Allocate to its line items instead." An allocation step is never refused for want of money (4.6) |
| 409, no code | a clash at save (the existing answer to a concurrency failure) | the existing words |

**Undoing a register step.** One `SaveChanges`, all or nothing. For undo the target is the before images and the expected present is the after images; redo is the reverse.

1. Load the step through the budget filter. It must be the caller's, of the current format and no older than 24 hours. If it is already in the state asked for, answer 200 and stop.
2. Load the present: every row the step names by id, and also every row that now belongs to one of its whole transactions (by `SplitParentId` of its top-level rows, and by `TransferPairId`), all through the filter. The present must equal the expected images exactly: every named row equal in every imaged field or absent where its image is absent, and no row present that the expected images do not name (a split or a leg someone added since). A context row is compared only on the fields that tie it to the transaction (account, transfer account, pair id, split parent, date, amount, category, income flag): its state, memo and the rest may have moved, so a tick or a reconcile on the other account does not make a step stale. Otherwise `undo_stale` and nothing is written. Staleness is judged on content, never on `Revision`: a person's own later undo raises a row's revision without changing what an older step expects. A field changed and changed back by someone else is therefore not stale, and nothing that differs is ever overwritten.
3. Every row loaded in step 2 other than a context row is written with the revision just read, whether or not its fields change: its `Revision` is marked modified, as `ImportWriter` does for rows it relies on, so a change that commits between the check and the save fails the save with the plain 409. A row the target adds is protected by its primary key. A context row is never written or held. A hold that changes nothing but `Revision` is not a change to the row.
4. A step that holds a `Reconciliation` is undone or redone only while the account has no later reconciliation, and it raises the account's `ReconcileRevision` in the same save, as a reconcile does, so of an undo and a new reconcile racing each other one fails with the plain 409.
5. No account that any row in the step other than a context row, before or after, is on may be closed or missing.
6. Every whole transaction the write leaves in existence is checked from the target images (a context row taken as it is now), as `TransactionWriter` checks one: `DateBounds`, and `TransactionShape.Check` in the new mode `Restore` with its lines and its transfer's effect. Every account, category and payee id in the target is loaded through the budget filter before it is stored. A refusal is `undo_refused`.
7. Write every field: changed rows take the target's fields; rows absent now are added with their own id and every imaged field (import id, import hash, state, approval, `CreatedAt`, transfer pair, split parent); rows with no target image are removed, with no tombstone written; the step's tombstones and reconciliation follow their images, with their own ids.
8. Flip `IsUndone`, store beside each removed row's image the revision it had when removed, and save. An undo or redo records no new step.

`UndoJournal` is the only code that reads or writes `Rows` (recording, and step 8's rewrite); `UndoService` holds the two endpoints' logic and calls it. So that a holder of a parent row sees a split arrive under it, every write that adds or replaces split lines marks the parent's `Revision` modified (`TransactionWriter` and `ImportWriter`).

**A row's revision only rises.** A row that undo or redo re-adds starts one above the revision stored when it was last removed (step 8, or the delete that recorded the step), not at 0, so an import that planned against an earlier life of that id cannot write over it. The save override stamps this from `AppDbContext.RestoredRevisions` (transaction id to the revision to start above), which only `UndoService` fills; nothing else sets `Revision`.

Not put back, since neither changes a balance or a budget figure: a payee's suggested category (other entries move it too), and a payee created by name for a row that undo removes (it stays, unused, and can be deleted in Budget settings).

**`ShapeMode.Restore`.** `ShapeDraft` gains `IsBalancing` (default false). A row may lack a category only while Uncleared, or when it is a starting balance or a balancing row, the same as `Import`; this is what lets a balancing row on a card or loan be re-added. Every other rule is as for a hand edit. A stored row in a shape today's rules refuse cannot be restored: `undo_refused`.

**Tombstones.** Undoing a person's delete of an imported row brings the row back with its id and import id and removes the tombstone that delete wrote, in the same save; redo deletes the row and puts the tombstone back. The tombstone records the person's delete, and the delete is withdrawn: keeping both would leave a row an import can neither update nor create. An import run in between skipped the row; the next finds it by import id. A tombstone that existed before the delete is not in the step and is never touched. Removing a row during undo or redo writes no tombstone other than one in the step's images.

**Reconciled rows.** Undoing a reconcile is the explicit unlock of exactly the rows that reconcile locked: they return to Cleared, the balancing row is removed, and the `Reconciliation` record is removed, so `lastReconciledAt` goes back. Redo locks the same rows and re-adds the same balancing row and record. Undoing an unlock locks the row again. Apart from those, undo and redo never write a reconciled row: a row the step changed that was reconciled afterwards makes the step stale, because its state no longer matches.

**Approve.** Undoing an approve restores Uncleared with `NeedsApproval` true together, so a row waiting for approval is still always Uncleared.

**Undoing an allocation step.** The whole of it, from reading the present amounts to the one `SaveChanges`, runs inside `BudgetService`'s serialisable transaction, and a clash answers the plain 409. Steps 1 and 8 as above. Each allocation's present amount (a missing row counts as zero) must equal the expected amount, or `undo_stale`. Each category must still exist and still be a leaf that can hold an allocation, or `undo_refused`. The target amounts are then written. Like a hand allocation (4.6), undoing or redoing a step is never refused for want of money: Unallocated may go below zero.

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

- For each kind of change listed under Recording: the change, undo (everything as before: fields, state, balances, the budget month's figures), redo (everything as after), undo again. A repeated undo and a repeated redo are 200 and change nothing.
- Whole transactions: a split added by someone else to a row an earlier step edited makes that step `undo_stale`; a step that only replaced a split's lines names its parent in `transactionIds`; after any undo a split still adds up and its lines share the parent's date and account.
- Transfers: undoing a tick on one leg of a transfer still works after the other leg was ticked or reconciled, and leaves that other leg untouched.
- Tombstones: undoing a delete of an imported row removes its tombstone and an ingest of the same import id answers `duplicate`; redo restores the tombstone; a tombstone that existed before is untouched; an import run between the delete and its undo, then again after, lists nothing wrong; an undo makes an imported row untouched again.
- Reconcile: undo returns exactly its rows to Cleared and removes the balancing row and record; a second reconcile in between makes it `undo_stale`; a reconcile interleaved before the undo's save (`TestHost.Interceptors`) leaves one of the two refused. Undoing an unlock re-locks.
- Stale: each of another edit, a bulk change, an import, a payee merge and a delete, between the step and its undo, answers `undo_stale` and writes nothing. A person's own chain (add, edit, undo edit, undo add) works.
- Refused: a closed account (for a step that adds and one that removes), a deleted payee, a deleted category; the detail names no id.
- Another person's step, an unknown id, a pruned step, a step of another format and a malformed id answer the same 404 body. The isolation sweep has a case for each route.
- Races: an edit interleaved before the undo's save gives 409 and nothing changes; two undos of one step leave it undone once; a re-added row's revision is above its last.
- Keeping: beyond 20 and older than 24 hours are removed after the write; two overlapping writes at the limit both succeed; a pruning failure does not fail the write, an allocation write included; a step older than 24 hours that was never pruned is `undo_step_gone`; the keeping tests use an advancing clock; more than 2,000 rows records no step.
- Allocations: PUT and fund-underfunded each undo and redo exactly, across months; a later PUT or an import makes the step stale; undoing a decrease when the money has since been allocated elsewhere, and redoing an increase while Unallocated is already below zero, are both saved and Unallocated reads below zero; a category deleted or made a parent since is `undo_refused`; on Postgres (CI), an undo racing a PUT to the same category and month is refused and the PUT stands.
- Conservation: after every undo and redo in the budget tests the month's figures equal those of the state returned to.
- On Postgres (CI): add, undo, redo, undo of a plain row and of a reconcile, proving the timestamps compare equal.
- The image test, the shape test for `Restore`, and a source test that only the seven write paths call `RecordAsync` and only `UndoJournal` and `BudgetRemoval` delete steps.
- Web: the stack logic (push, cap of 5, redo cleared, request order); the keys and the text-entry rule; buttons disabled in each listed case; each code drops the step and shows the detail; no answer keeps it; stacks dropped by `useBudgetGone`; nothing written to storage.

### 4.15 Needs by a date and pay: by date, never matched

Owner, 1 December 2026: "on the budget view I set a 'need' by a 'date' - for example Netflix needs $28 by the 15th ... It should NOT automatically schedule a bill." Scheduled bills rarely land on the day and then have to be merged with the real one from the bank; scheduling suits accounts without bank sync. There are two separate things, and only the first is built now:

1. **A need by a date** on the budget, and **pay** the same way. They drive the budget and Runway pages only, by date and by what has been allocated. Neither is ever linked to, matched to or changed by a transaction.
2. **Scheduled transactions on an account**, which do not affect the budget, and **matching** a transaction entered by hand or scheduled with the same one arriving from bank sync (an automatic merge that still needs clearing as normal). Not built; recorded in brief section 11.

This section replaces everything in 2.2, 2.6, 4.4, 4.8, 4.9 and 4.14 that tied bills and pays to transactions. The point of the change is to delete machinery.

#### Words

The owner sees "need", "by a date" and "pay", never "bill" (code keeps `ScheduledKind.Bill`, `BillNeed` and the API value `kind: bill`, which the owner never sees; renaming them is churn with no gain). No YNAB terms.

| Where | Was | Becomes |
|---|---|---|
| Need window, kind list | "A bill" | "An amount by a date" |
| Need window, name error | "Give the bill a name, such as who it is paid to." | "Give it a name, such as who it is paid to." |
| Need window | "Usually paid from (optional)" | removed |
| Need window, saved note | "Saved: ... Next due 15 Dec. Paid up to 15 Nov." | "Saved: ... Next due 15 December." (from S's `nextDue`) |
| Need window, active box | "Active (an inactive bill asks for nothing)" | "Active (an inactive need asks for nothing)" |
| Need window, mode (now also for by a date) | radios shown for weekly and monthly only | the same two radios, "Top up to this amount" and "Set aside this much every time" (the owner's "add every month"), with the hints "Money left over when a new cycle starts counts towards it." and "Asks for the full amount every cycle, whatever is left over." for a need by a date |
| Explain panel | "Paid up to ..." and "Next due ..." | "Due 19 January" (the viewed month's `bill.dueDate`) and the sentence "$420.00 of $420.00 assigned towards 19 January; 1 month left, this one included." (quarterly 420.00 in January with 140.00 allocated in each of November, December and January) built only from `assignedCents`, `targetCents`, `dueDate`, `dueCount` and `monthsLeft` ("2 months left" for more; with a `dueCount` above 1, "towards 2 dates in December", the month of `dueDate`); "Not active" when off |
| Board strip, a need's entry | none | a small "Covered" mark when the entry's `covered` is true |
| Board strip | "Gas, 3 overdue" | removed: nothing is overdue |
| Runway legend | "Bill falls here", "Bill not covered" | "Falls due here", "Due, not covered" |
| Register | "Expected pay", "Expected from bill", "Matches ... of 14 Dec, expected $X", and the legend sentence about grey italic expected rows | all removed |
| Income section | "Paid into (optional)" | removed; a note under the form: "About this much on each date. It shows when money comes in; the real deposit may be more or less, and it never changes what you have to allocate." |
| Budget deletion warning | "category, bill and pay" | "category, need and pay" |
| YNAB import report | "add it as a bill or pay", group "Possible bills and pays" | "add it as a need by a date or a pay", "Possible needs by a date and pays" |
| Server refusals (`ScheduledRules`, `ScheduledItemService`, `CategoryService`, `CategoryRules`) | "...takes no bill", "already has a bill", "has a bill", "A bill needs a categoryId" and the like | the same sentences with "need by a date" for "bill" (for example "{name} already has a need by a date. A category has one need."). Every `ApiProblem` string in those files that says "bill" is reworded so; none is a `code` the client branches on |

#### The rules in plain words

- A need by a date is an amount a category needs by each date of a schedule. Whether it is funded is judged by what has been **allocated** towards it in its cycle (2.2), never by what is left after spending, and never by a payment. Paying it early, late or on the day changes nothing the budget asks for.
- A pay is an **estimate**: about this much by this date; the real deposit may be more or less. It is used only for the cash projection: when money comes in compared with when needs fall due. Nothing is owed by a pay, no deposit is matched to it, and it never changes Unallocated, income, a balance or any category figure.
- An occurrence is judged by its date only: it counts if it is on or after the item's start date. A month's figure counts from the month's first day and is fixed when the month begins; everything about what is still to come counts from today. Nothing is ever overdue.
- A need's next due date rolls forward by itself once the date passes. There is no action that moves it; the owner changes the dates in the need window. The start date (the form's "First date that counts", sent as the schedule's anchor) decides which occurrences count; it does not decide where a cycle begins.
- Each need by a date has a mode, top up (default) or set aside, as weekly and monthly needs do.
- The register shows only real transactions.

#### Data and migration

- `Transaction` loses `ScheduledItemId` and `ScheduledDate` (and the foreign key and index on `ScheduledItemId`).
- `ScheduledItem` loses `AccountId` (and its foreign key and index): it existed only for expected rows and pay matching. It gains `Mode` (`TopUp`, `SetAside`; stored as a string of at most 20 characters like `Need.Mode`; not null, default `TopUp`). A pay stores `TopUp` and ignores it; the API returns `mode: null` for a pay and refuses a non-null `mode` on one (400 "A pay has no mode.").
- Nothing else changes: no rows are moved or rewritten. Existing bills become needs by a date with `TopUp`, which is the carry-over behaviour they had.
- One migration, `NeedsByDate`, made with the tool (`dotnet ef migrations add NeedsByDate --project src/Api --output-dir Data/Migrations`). On Postgres it runs at start-up: dropping a column drops its data, so every link and every item's account is gone; its `Down` re-adds the columns empty and drops `Mode`. Sqlite is never migrated (tests build the schema from the model), so the sqlite behaviour is simply the new model. `MigrationTests` fails until the migration exists; the Postgres migration test (CI) applies it to a database holding a linked transaction and a bill with an account and checks it starts and reads the budget; its table list is unchanged (no table is added or removed). (`PostgresTemplateTests` turned out to hold no reference to the dropped columns, so it is unchanged.)
- The migration is one-way: links and accounts on items cannot be restored. The upgrade notes say to back up first. A local sqlite database (for example `.devdata/dev.db`) is never altered, since sqlite builds its schema from the model only when it creates the file: delete it. The Postgres migration test also asserts that existing scheduled items read `Mode = TopUp`.
- Undo (4.14): the image of a `Transaction` loses the two fields, so `UndoStep.CurrentFormat` becomes 2 in the same change. Older steps then answer `undo_step_gone` and age out within 24 hours. No SQL deletes them (the format rule is the one 4.14 already allows, and it needs no raw SQL).

#### Engine

- `BillNeed(Money amount, Schedule schedule, DateOnly startDate, DateOnly dueFrom, NeedMode mode = NeedMode.TopUp)`. `PaidThrough`, `NextUnpaid(month)` and `OverdueBefore` are removed (so is `Need.OverdueBefore`). New: `CycleFor(month, history)` (returning S, E, `due`, the due count, T, months left and Past from the schedule, and with a history C, A(m-1) and m's own allocation, from which Counted and Assigned follow), `NextDue()` and `CoveringMoney(...)`, the last two built on `CycleFor`; covering money takes the strip date being judged, if any, to add the strip's extra (2.2). The formulae are in 2.2. `Schedule.PreviousBefore(date)` is added (2.1).
- `Need.NeededForMonth(YearMonth month, DayOfWeek nominatedWeekday, NeedHistory history)`: `NeedHistory` is a small engine type giving the category's carry-over into a month (floored at zero) and its allocation in a month, built for the run's months and throwing outside them (2.2); weekly and monthly needs read only `CarryInto(month)`. `Need.Underfunded` follows. `BudgetComputation` starts its engine run at the earliest S of any need in the viewed month and in today's month, as well as at the viewed month minus three, never before the budget's first data month, and ends it at the month holding today + 21 days if that is after the viewed month and today's month (2.2).
- `Need.SetAsideInPeriod` and the bill override are removed. The Week and Fortnight Now figure is `ScaleMaths.StillToAssignInPeriod(monthNeeded, allocatedInMonth, month, reference, period, nominatedWeekday)` (2.3), the same for every kind. `Need.NowFigure` goes; callers ask for each figure by name. `ScaleMaths.MonthShareInPeriod` and its tests stay: `MonthlyNeed.DueInPeriod` uses it.
- `FundedAheadCategory(Money Covering, Need? Need)`: the caller passes each category's covering money (2.2): positive Available for weekly and monthly needs, `BillNeed.CoveringMoney` for a need by a date. The week-0 overdue charge is gone.
- `Pay` is unchanged. Which pay occurrences are still to come (on or after today and the start date) is decided in the API, in one helper beside `ScheduledRules.NextDue`.
- The engine is still told nothing about a transaction's relation to a schedule; there is none.

#### What each figure reads

| Figure | Occurrences counted from | Money it reads |
|---|---|---|
| Needed for the month (`monthNeededCents`), Underfunded, status, fund underfunded, the funding options' Needed targets | the later of the month's first day and the start date | the need as set up, carry into the cycle's first month (top up), allocations in the cycle's earlier months (2.2); never spending, never today |
| Week and Fortnight Now (`neededCents`) | as the month figure | the month figure less this month's allocation, spread over the weeks left from today (2.3) |
| Month Now | as the month figure | the month figure |
| Year Now | the later of today and the start date | none: what falls due in the year |
| Plan (`planCents`, `planCostsCents`, `planPayCents`) | none (averaged) | none |
| `nextDue` (S, `bill.nextDue`, `loan.nextDue`), `pays[].nextDate`, `weeksToPay` | the later of today and the start date | none |
| `fundedWeeks`, `fundedAhead` | the later of today and the start date | covering money (2.2, 2.6) plus, overall, Unallocated + FutureDraw |
| Runway cells (`neededCents`, `funded`, `hasBill`) | the later of today and the start date | covering money when today's month is viewed; for any other month the viewed month's positive Available, every kind |
| Explain panel (`bill.dueDate`, `dueCount`, `targetCents`, `monthsLeft`) | as the month figure; `dueDate` from today when the viewed month is today's (4.9) | none: the viewed month's cycle from the schedule (2.2) |
| Explain panel `assignedCents` | as the month figure | the carry into S where the mode counts it, plus allocations in the cycle up to and including the viewed month (2.2 Assigned); display only, never feeding Needed, Underfunded, status or covering money; not capped at the target |
| `comingUp` need entries' `covered` | the later of today and the start date | covering money plus, for each date, the allocations from the month after today's up to that date's month (2.2, the strip's extra) |
| Runway `pays` and `payCents`, `comingUp` dates | the later of today and the start date, up to 21 days for the strip | none: pay entries are estimates |

Figures that read pay: `pays` (Next pay), `weeksToPay`, the pay entries of `comingUp`, the Runway's `pays` and `payCents`, and `planPayCents`. None is a balance and none feeds Unallocated, income, Available, Needed or Underfunded. Funded ahead does not read pay at all ("if I had no more pays", 2.6).

The invariant: a month's Needed depends only on the need as set up, the month, and figures from before the month (the carry into the cycle, allocations to earlier months). No transaction dated in the month or later, no allocation to the month itself and no passing day changes it. A change to an earlier month's allocation changes it, as it already changes the carry a weekly or monthly need reads. The funding option Fund to Needed still sets the month's allocation to the month's Needed at every scale (allocated + underfunded); at Week and Fortnight scale the figure shown then becomes 0.00.

#### Worked examples (engine tests through `Scenario.Run`; the first three also API tests with `FixedDateApp`)

1. **Netflix**, 28.00 by the 15th, top up, nothing carried, 28.00 allocated on 1 December. Needed for December 28.00, Underfunded 0.00, status covered, on every day of the month, with the payment on the 13th, on the 17th, or not at all. On the 14th, paid on the 13th: Available 0.00; covering money 28.00 (allocated in the cycle, payments excluded), so the Runway's week holding the 15th is funded. Week scale, four-week month: before the allocation 7.00 a week and 14.00 a fortnight; after it 0.00.
2. **Quarterly**, 420.00 due 19 January, top up, nothing carried into November, 140.00 allocated in November and in December. January asks 140.00, whether the invoice is paid on 28 December (December then shows 140.00 of cash overspending, because 420.00 left a line holding 280.00) or on 19 January, and January's figure does not move after the payment. With 280.00 allocated in December instead, January asks nothing.
3. **Untouched money.** Monthly 28.00, last month's 28.00 never spent, so 28.00 carried in: top up asks 0.00; set aside asks 28.00.
4. **The known edge.** Monthly 80.00 on the 30th, top up; November's payment lands on 2 December. December's cycle starts with November's 80.00 carried in, so December asks 0.00; after both payments the line is 80.00 short. Asserted as it behaves.
5. **Rates, added part-way through a cycle.** 1,140.00 every 6 months on the 15th, added 1 December 2026 with first date 15 February 2027, nothing carried into September 2026 or allocated since: Needed is 380.00 in December, and 380.00 in January and February once each month's ask is allocated.
6. **Fortnightly covering money.** 1,500.00 due 4 and 18 December 2026, 3,000.00 allocated on 1 December, today 10 December: covering money 1,500.00, which covers 18 December only.
7. **Allocating ahead.** Quarterly 420.00 due 19 January, 140.00 allocated in November and 280.00 allocated to January in advance: December's Needed is still 140.00. January's Underfunded is 0.00: its Needed is 280.00 (140.00 in November, nothing in December, and 280.00 put on January), or 140.00 if December's 140.00 is allocated.
8. **Yearly known edge.** 1,200.00 due 19 January 2027, top up, paid 2 February 2027: every month from February 2027 to January 2028 asks 0.00 and shows covered. Asserted as it behaves.
9. **Week figure.** Five-week month, 28.00, nothing allocated, today in the first week: 5.60 a week. Today in the month's last week, nothing allocated: 28.00 this week. 14.00 allocated in the first week, viewed in the second, four-week month: 4.67, 4.67, 4.66. 40.00 allocated against 28.00: 0.00 every week, and the funding options show 12.00 above Needed. Friday weeks, viewed on Saturday 1 May 2027 with nothing allocated: the current week shows the first of May's four shares.

#### Weaknesses, stated

- The known edge (top up only, 2.2): a payment still outstanding when the next cycle begins has its money counted towards the new cycle. A monthly need asks too little that month; a long-cycle need asks nothing for the whole cycle. The forward figures do not show it, since covering money ignores the late payment; the line shows it only when it goes negative.
- The first cycle reads the carry into S and allocations from S even when S is before the need existed, so a category that already held money asks less in its first cycle (the rates example asks 380.00 only if nothing was there), and with top up money carried into S and since spent still counts towards the cycle.
- Allocations made in advance to a later month of the same cycle do not lower an earlier month's ask (example 7): fund underfunded in December would allocate 140.00 more and over-assign the cycle by 140.00.
- Covering money excludes all spending on the line in the cycle, not only the payment: a line that also pays for something else in the cycle looks better covered ahead than its cash is, and so does the overall funded-ahead pool. This is what "excluding any payments" means; the month's Needed and the status are unaffected.
- The coming-up strip lists a need on its date even if it was paid early: it is a list of dates.

#### API changes

- Removed: `expected` and E in `GET /accounts/{id}/transactions` (it returns `{ transactions }`); T's `scheduledItemId`, `scheduledDate`, `expectedAmountCents`; `scheduledItemId` and `scheduledDate` on transaction writes (ignored if sent); S's `accountId` (ignored if sent); `overdueCount` in `comingUp`; the category's `dueDate` in the budget month; `bill.paidThrough`.
- Added: `bill.dueDate`, `dueCount`, `targetCents`, `assignedCents`, `monthsLeft`; `covered` on each `comingUp` entry; the `everyN` bound (4.9).
- Changed: `need.mode` is set for a need by a date; S gains `mode` (patch rules in 4.9); `nextDue` everywhere is the first occurrence on or after today and the start date (a bill's used to be its first unpaid one, possibly overdue); `loan.nextDue` (4.2); `neededCents` at Week and Fortnight (2.3); Runway cells and funded ahead use covering money; deleting a scheduled item no longer unlinks anything and is never refused for reconciled rows.
- The web client shows "Due 19 January" from the viewed month's `bill.dueDate` where it showed "Due" from the category's `dueDate`, and the assigned sentence where it showed "Paid up to".
- Fixtures (`src/web/src/api/fixtures`) answer the new shapes: no `expected`, link fields, `overdueCount`, `dueDate` or `paidThrough`; `mode` on needs by a date and on S, refused on a pay with the same status and words; Week and Fortnight figures by the 2.3 rule; the new `bill` fields and `covered`.

#### Ingest and import

- Ingest (`IngestService`) ran `OccurrenceMatcher.MatchAsync` on every created row; it now creates rows and nothing else. Its contract (4.5) is unchanged.
- The YNAB import wrote through `IngestService` and `TransactionWriter`, so it matched too, and its in-memory projection of the budget carried `Settlements`. Both go; the projection is built like the live budget. It still never brings YNAB's scheduled transactions across; it lists them with the new words. `ImportHash` never covered links, so no hash changes.

#### Loans

The repayment stays a need by a date on the loan's payment category, created `topUp` and kept in step only by `LoanRepaymentBill.SyncAsync` with its rules about amount and schedule (4.8). Removed because it existed only for links: link pruning when the schedule moves. Kept, because they decide which occurrences count: the stale-date roll forward (`rollForward` in `ApplySchedule`) and the reopen move of a passed start date to the first occurrence on or after today. `LoanTerms.NextDue` is never moved by a repayment; the account window shows `loan.nextDue` (4.2) and sends it back, it is stored on every save, and the echo check in `SyncAsync` (a date that is one of the need's occurrences is no change) stays.

#### Web client

Mock-ups first: `mockups/budget.html` (explain panel without "Paid up to", with "Due" and the assigned sentence; strip "Covered" mark; need window with "An amount by a date", no "Usually paid from", and the mode radios for it; Board strip without overdue; Runway legend), `mockups/register.html` (expected rows, their running projection and the legend sentence removed; `realTx`, `needsCat` and `todo` lose their `expected` checks), `mockups/budget-settings.html` (Income without "Paid into", with the note), and `mockups/assets/dosh.css` (the `tr.expected` rule removed), then the same lines ported to `tokens-and-layout.css`.

- Need window (`NeedDialog.tsx`): as the words table; sends `mode` for a need by a date; no `accountId`.
- Explain panel (`ExplainPanel.tsx`): "Due 19 January" and the assigned sentence from the `bill` fields only; nothing about paid; no arithmetic.
- Board strip (`budget/layouts.ts`): one entry per occurrence; `overdueText` and its key suffix removed; the "Covered" mark from `covered`.
- Runway: legend words; cells as sent.
- Register (`AccountPage.tsx`, `RegisterRows.tsx`, `register/logic.ts`): `ExpectedRowView`, `projectExpected`, `expectedId`, `ProjectedRow`, the "Matches" note and the legend sentence go; the keys legend keeps only the range-select hint.
- Income settings (`PayManager.tsx`): no "Paid into"; the note; "Next {date}" unchanged.
- Account window (`AccountDialog.tsx`): "Next repayment" unchanged; it shows `loan.nextDue` and sends it back, which the server treats as no change while it is one of the need's occurrences (4.8).
- `budget/text.ts`: `dueText` reads `bill.dueDate`; the why text for a need by a date is the assigned sentence.
- Types (`api/types.ts`): the removed fields and `ExpectedRow` go; `mode` added to S; `bill` is `{ scheduledItemId, amountCents, nextDue, dueDate, dueCount, targetCents, assignedCents, monthsLeft }` (no `paidThrough`); each `comingUp` entry has `covered` and no `overdueCount`.

#### Deleted

- Files: `src/Api/Scheduled/OccurrenceMatcher.cs`, `Settlements.cs`, `ExpectedOccurrences.cs`; `tests/Api.Tests/Scheduled/MatchingTests.cs`; `tests/Api.Tests/Payees/PayeeMergeMatchingTests.cs`.
- Members: `ScheduledRules.KeepOnlyFittingLinksAsync`, `IsLinkableDate`, `RequireAccountAsync`; `TransactionWriter.MatchOtherLegAsync` and the link branch of its PATCH; the matcher parameter of `TransactionWriter`, `IngestService` and `UndoService`; undo's former step 8 (`OccurrenceMatcher.RestoreAsync`) and the link fields of `UndoImages`; `TransactionQueries`' expected rows and `ExpectedAmount`; `ExpectedView` and the link fields of the transaction view and input; `BudgetSnapshot.Settlements`, `NeedsForMonthFigure` and `NeedsAsAt` (one `Needs` built with today); `BudgetComputation.MonthFigureNeeds`; the overdue branch of `BudgetMonthShaper.ComingUp` and of the Runway's first cell; `ScheduledItemService`'s unlinking on delete; `LoanRepaymentBill`'s call to link pruning; `BillNeed.PaidThrough`, `NextUnpaid`, `OverdueBefore`; `Need.SetAsideInPeriod`, `NowFigure`.
- Web: `ExpectedRowView`, `projectExpected`, `expectedId`, `ProjectedRow`, `ExpectedRow`, the "Matches" note, `overdueText`, `.reg tr.expected`.

#### Tests

Written first and watched failing. Engine (budget scenarios through `Scenario.Run`): the 2.2 list and the worked examples above; `PreviousBefore` (2.1); `NeedHistory` throws outside its run and answers zero before the first data month; `CycleFor`'s Assigned (the viewed month's own allocation included, not capped) and due count; the strip's extra in covering money; a schedule with a stored `everyN` far above the bound; `StillToAssignInPeriod` for the 2.3 examples (four- and five-week months, today in the last week, a month with no nominated weekday left, over-allocated, fortnight); funded ahead with covering money before and after a cycle begins; weekly and monthly needs' Week figure under the new rule.

API (budget figures with `FixedDateApp`): the first three worked examples and the rates example end to end; a yearly need viewed in the twelfth month of its cycle (the engine run reaches back to S); the explain-panel fields for a January row while today is in December, and `dueCount` 2 with `dueDate` the first date on or after today for a fortnightly need in today's month; `covered` on strip entries for a need funded and one not, and for a monthly need due 1 January on 30 December once January is fully allocated (while funded ahead and the Runway do not count January's money); allocating to month m leaves m's `monthNeededCents` unchanged and raises its `assignedCents` by the allocation; a stored `everyN` far above the bound still reads, and a patch that does not touch the schedule is not refused for it; adding a pay changes no balance figure and not Unallocated, and a deposit on its date changes them exactly as it does with no pay; `everyN` out of range is 400 with the words in 4.9; `mode` patch rules when `kind` changes and for `mode: null`; `nextDue` rolls on by itself when the clock passes the date; `comingUp` has one entry per occurrence from today, none before the start date, none overdue; pays from today; Runway funded for a need paid early; `GET /accounts/{id}/transactions` has no `expected` and T no link fields; a PATCH carrying `scheduledItemId` changes nothing; `mode` defaults to `topUp`, round-trips, and is refused on a pay; `accountId` on an item is ignored; deleting an item with transactions in its category changes no transaction; the loan's repayment is created `topUp`, a stale stored `nextDue` is rolled forward, reopening asks for nothing from the closed time; ingest and import leave scheduled items and every figure exactly as entering the same rows by hand; a format-1 undo step answers `undo_step_gone`; the undo image test (no link fields); a source test that no file under `src/Api/Scheduled` refers to `Transaction`, and under `src/Api/Budget` only `BudgetSnapshot.cs` (loading rows and building engine ledger entries), `BudgetComputation.cs` (the first data month) and `BudgetFeature.cs` (a category's latest transactions) do (proven by adding a reference once); `MigrationTests`; the Postgres migration test.

Web: the explain panel's sentence and "Due" come only from the server fields (including "towards 2 dates in December" from `dueCount`); the strip shows "Covered" from `covered`; the need window offers "An amount by a date" with both modes and no account; the explain panel shows "Due 19 January" for a January row while today is in December (never "Next due 15 December") and no "Paid up to"; the strip has no overdue entry; the register has no expected rows or legend sentence; Income has no "Paid into" and shows the note; fixtures answer the new shapes and the mode refusal with the server's words.

Expected to be deleted or rewritten: in `tests/Engine.Tests/Needs`, the bill tests of `NeedTests` (paid on time, paid a month early twice, paid a month late, paid-through any date, never paid and overdue, old paid-through), the three overdue and already-paid tests of `FundedAheadTests`, and the bill tests of `ScaleTests` (its monthly share tests stay, as `MonthShareInPeriod` does); in `tests/Api.Tests`, all of `MatchingTests` and `PayeeMergeMatchingTests`, the link and unlink cases in `ScheduledItemsTests`, overdue cases in `ComingUpTests` and `RunwayTests`, paid-through cases in `BudgetTests`, link cases in `LoanRepaymentBillTests` (its stale-date cases stay, as the roll forward does), expected-row cases in `TransactionsTests` and `TwoBudgetsTests`, the `scheduledItemId` case in `CrossBudgetBodyTests`, the pruned-link stale case in `UndoStaleAndRefusedTests` and link helpers in `UndoKit`, link assertions in `ImportHashTests`, and the report words in the import tests; on the web, the expected-row and "Matches" tests, `projectExpected` tests, overdue strip tests, and the fixtures tests for removed fields.

#### Upgrade: what an existing budget sees

Back up the database first: the migration is one-way. Delete any local sqlite database; it is never altered.

- No overdue entries, no "Paid up to", no expected rows, no "Matches" notes; every link is gone and cannot come back.
- A month that asked for overdue occurrences asks only for its own. Apart from that and the start-date change below, the only change an existing budget sees in a month's Needed is that spending on the line since the cycle's first month (S) no longer counts against it: a long-cycle need with spending in the cycle (the payment, or anything else on the line) may ask less than before; one paid a month early is judged by what was allocated, which normally gives the answer the link gave.
- With top up, a payment still outstanding when a new cycle starts is the known edge: a monthly need asks too little that month, a long-cycle need nothing for the whole cycle.
- A need with a start date part-way through its pattern's cycle now spreads over the cycle from the month after the previous pattern occurrence, not from the start date's month, so its first cycle may ask more a month (what is left over fewer months left) or less (money already on the line counts).
- Week and Fortnight figures show what is still to allocate this month, so they fall as money is allocated.
- Pays and needs lose their "paid into" or "usually paid from" account.
- Undo history from before the upgrade is gone (format 2).

#### Left out on purpose

- Any way to say a payment was made, skipped or not needed. A "Skip payment this month" button was considered and left out (owner, 1 December 2026); it is added only if a genuine skip is missed.
- Matching of any kind, and scheduled transactions on an account (brief section 11).
- Cycles in days: allocations are monthly, so cycles are whole months.
- Renaming `bill` in code or the API.

#### Build order

1. Mock-ups (owner looks). 2. Engine and API as one change, test-first (the engine signatures change and the solution builds with warnings as errors, so the callers move with them), with the migration. 3. Web client and fixtures. 4. Review. Engine, API and web ship together in one image.

## 5. Web client

`src/web`: React 18, TypeScript strict, Vite, React Router, TanStack Query. No component library. Headless primitives are allowed for accessibility (dialog, popover, combobox). Styling is plain CSS with custom properties.

- `mockups/` is the design. Port its tokens (`mockups/assets/dosh.css`), its layouts and its exact behaviours; do not redesign. UI labels come from one module (`src/web/src/labels.ts`); the app name comes from `/auth/config`.
- Register rows (owner, 1 December 2026): a click on a row makes it the current row; a click on the current row opens it for editing, the same action as `E` (a reconciled row asks to unlock first). A double click is those two clicks and opens the row once; there is no double-click handler. A split's lines act as their parent. Clicks on the row's select box, category chooser and tick, and inside an open add or edit row, count as neither. A click on another row while a row is open only makes it current; a second click opens it in place of the open one, as `E` does. There is no visible Edit link: each row has an Edit button ("Edit {payee}, {amount}") in the tab order, out of sight and taking no space until it has keyboard focus (`.reg .rowedit` in `app.css`). The keys legend says "Click a row to select it; click it again to edit."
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

What is logged: a start-up summary once the app has started (name and version, the database's provider, host, port and name, how many migrations this start applied and the latest, the data directory and whether sign-in keys are kept there, which sign-in methods are on with the single sign-on issuer's host only, the port); one line for each `/api` request refused or failed (method, path, status, problem `code`, duration, user id, and the `traceId` the problem body carries; 401 and 404 at Information, other 4xx at Warning, 5xx at Error, successes at Debug only, `/api/health` never); an unhandled exception once at Error, with the client still answered with a problem-details 500 carrying the same trace id (a request the server could not read is answered with its own 4xx and logged as a refusal); a start-up that cannot reach or migrate the database, or a host that fails, as one Error line with a fixed hint and the exception's type and stack, then a non-zero exit; and events at Information by id and count only: password sign-in succeeded (user id), failed or throttled (client address), sign-out, a person created, disabled, re-enabled, made or no longer admin, given or removed from a budget, a budget created or deleted, and a YNAB import's plans listed, preview and apply (counts of accounts, categories and transactions to create, update and delete, and of accounts whose transactions do not add up to YNAB's balance), stop or refusal (status and code).

Sign-in hardening (4.1d) adds to this: whether the key files are owner-only on the data directory line, a trusted-proxies line (with a warning when the setting is unset) and a warning for a stored client secret that cannot be read, in the summary; a fixed Error line naming the setting for each start-up refusal (no way to sign in, a malformed `TRUSTED_PROXIES`); and the events signed out everywhere (user id, rows removed), forwarded headers ignored (remote address only), key files not owner-only, session rows not removed, settings reload failed (each by type name) and provider test throttled.

What is never logged, at any level: an exception's message, amounts, payee names, memos, account, category or budget names, import tokens, passwords, client secrets, invite tokens, cookies, request or response bodies, query strings, a database user or password, or any username (people are named by id).

## 7. Container and CI

One image: the API serving the built web client from `wwwroot`. It listens on 8080 as a non-root user and exposes `/api/health`. GitHub Actions builds and tests on every push and pull request, runs the API tests a second time against a Postgres service, and publishes `ghcr.io/<owner>/<repo>` on pushes to `main`.

## 8. Not in this pass

Bank file import, the loan page, bank links, native apps. (The Runway and Board layouts, several budgets (4.10), the YNAB import (4.11), undo and redo (4.14) and needs by a date (4.15) were added after the first pass. Scheduled transactions on an account and matching with bank arrivals are later features, brief section 11.)

## 9. Work packages

Wave 1, in parallel, each in its own git worktree, each touching only its own paths:

| Package | Owns | Delivers |
|---|---|---|
| E1 | `src/Engine/Scheduling`, `src/Engine/Needs`, `src/Engine/YearMonth.cs`, matching test folders | 2.1, 2.2, 2.3, 2.6 |
| E2 | `src/Engine/BudgetMaths`, `src/Engine/Loans`, matching test folders | 2.4, 2.5 |
| A1 | `src/Api/Accounts`, `Categories`, `Transactions`, `Ingest`, `Payees`, `Settings`, matching test folders | section 3 entities for those (including `ImportTombstone`, and the `ScheduledItemId` and `ScheduledDate` columns, unused until wave 2 and dropped in 4.15), 4.2, 4.3 (not scheduled items; `need` is only ever weekly, monthly or null in wave 1), 4.4 (`expected` is an empty list in wave 1), 4.5, 4.7 |
| A2 | `src/Api/Auth`, `tests/Api.Tests/Auth` | `User`, 4.1 including the user endpoints, section 6 sign-in settings |
| W1 | `src/web` | section 5: scaffold, tokens, sign-in and first-run pages, app shell with the accounts panel, Budget (List) and Accounts pages against fixtures |

E2 needs `YearMonth`, which E1 owns: E2 defines its inputs with an `int` yyyymm month key and the coordinator joins them after the merge.

Wave 2, after wave 1 merges: scheduled items and the budget endpoints (4.3, 4.6) joining the engine to the data; the Postgres migration; wiring the web client to the real API; then review of each package.

## 10. Decisions for the owner to confirm

0. Everything tagged **(coordinator)** above, and the spec review changes of 30 November 2026: bills track a paid-through date (replaced on 1 December 2026: needs by a date are never matched, 4.15), `OIDC_AUTO_CREATE` defaults to false, deleted imports leave a tombstone, uncategorised cash spending counts as overspending until categorised.
1. ~~Weekly and monthly needs ignore carry-over~~ Decided 30 November 2026: each weekly or monthly need has a mode, top up (default) or set aside; bills are unchanged (2.2).
2. ~~Monthly needs at the Week and Fortnight scales~~ Decided 30 November 2026: spread evenly across the month's weeks, bills included (2.3).
3. ~~The definition of funded ahead~~ Confirmed 30 November 2026: "if I had no more pays, how many weeks could I cover" (2.6). An empty budget shows no figure, not the cap.
4. ~~`FutureDraw`~~ Confirmed 30 November 2026. The hard stop added then (an allocation taking Unallocated below zero was refused) was withdrawn 1 December 2026: a hand allocation is never refused for want of money, and the negative Unallocated figure is the warning (4.6).
5. ~~Fund underfunded order~~ Decided 30 November 2026: each category has a priority of three levels and the most critical are funded first (4.6).
6. Sqlite for tests, Postgres in production (section 3).
7. ~~Nesting depth~~ Confirmed 30 November 2026: group, category, line item is deep enough.
