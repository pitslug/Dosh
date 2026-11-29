# Dosh: project brief

Status: planning complete, no code written. This brief hands the project from a planning conversation to Claude Code. It records what was decided and what is still open. Everything in section 3 has been confirmed by the owner.

Date: 29 November 2026

## 1. What Dosh is

A self-hosted, envelope-style budgeting app for one household per instance, running in Docker on a home server. Built first for the owner and his wife, but written so anyone can self-host it. It follows the YNAB method (every dollar gets a job, credit card payment categories, reconciliation) and adds things YNAB and Actual Budget do not do well:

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
- One instance serves one household: a small number of users sharing one budget.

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

Out of v1 (see section 11): native apps, offline entry queue, live bank feeds, cash-flow timeline, net worth screens, reports, rules, shares.

## 5. Core engine

### 5.1 Accounts

Every account has a **kind**, not just an on/off budget flag:

- `cash` (transaction accounts, savings, offset): feeds the budget
- `credit_card`: feeds the budget through a payment category
- `loan` (mortgage, personal loan): debt account with a payment category
- `property`, `super`, `investment`: tracking only, schema hooks for later

### 5.2 Transactions

- Date, amount in cents, payee, category, memo, cleared state
- Splits across categories
- Transfers between accounts as a linked pair
- States: uncleared, cleared, reconciled
- An `import_id` used for de-duplication (section 8)

### 5.3 Reconciliation

Enter the statement balance, tick off cleared transactions, lock them as reconciled. If the cleared balance and statement balance differ, offer an adjustment transaction. Reconciled transactions need a deliberate action to edit.

### 5.4 Budget

- Category groups and categories
- Assign money per category per month
- Available = carried over + assigned + activity; rolls into the next month
- One prominent figure for money not yet assigned
- Overspending behaviour must be defined and tested explicitly (cash overspending versus credit overspending)

### 5.5 Credit cards

Keep the YNAB model, confirmed by the owner:

- Each card account has a system-owned payment category
- Spending on the card from a funded category moves that amount of available money into the card's payment category
- Paying the card is a transfer, funded from the payment category
- Refunds and returns reverse the movement
- Unfunded card spending becomes debt and does not move money

Build this into the core calculation from the start. It is painful to retrofit. Study the behaviour, write the test cases first, then the code.

### 5.6 Loans

Same shape as credit cards:

- Each loan is a debt account with its own payment category in the budget
- The repayment is budgeted cash; the loan balance is not budget money
- Each payment splits into interest and principal using the loan's rate
- Loan terms are stored as data: rate history, repayment schedule, and (for a mortgage) a linked offset account

Storing the terms now is what makes payoff projections and LVR tracking cheap later.

## 6. Bills, pay and targets

This is the main departure from YNAB and the centre of the product.

### 6.1 Recurrence engine (shared)

Bills and pay both use one recurrence engine. A rule is a **base pattern plus a day offset**:

- Every N weeks from an anchor date (weekly, fortnightly)
- Monthly on day N
- Monthly on the nth or last given weekday
- Every N months, yearly
- Plus an offset in days applied to the result

The offset is a hard requirement. Standard calendar recurrence rules cannot express the owner's pay day on their own.

Required test cases:

- **"The Wednesday after the last Friday of the month"** = last Friday of the month, plus 5 days. This sometimes lands in the following calendar month (last Friday 27 November 2026 gives Wednesday 2 December 2026). Gaps between pays are 4 or 5 weeks.
- **Fortnightly from an anchor date.** Some calendar months contain three pays.
- Monthly on the 14th (a subscription)
- Every 6 months (council rates)

### 6.2 Bills

A bill is: payee, amount, recurrence, next due date, category.

From a bill the app derives:

1. **The set-aside.** Amount still needed divided by months remaining until due, so a six-monthly bill is fully funded on time. The first cycle catches up from whatever is already available; after that the set-aside is steady.
2. **An expected transaction.** Matched to the real transaction when it is entered or imported. Flag it if the amount differs or it does not arrive.

Example the owner gave: a streaming subscription on the 14th of every month for a fixed amount, and council rates every six months for a larger amount, with the app working out the monthly set-aside so the money is there in time.

### 6.3 Pay

An income schedule mirrors a bill: source, amount, recurrence, next date. It produces expected income transactions and feeds Now mode (section 7) and the later cash-flow timeline.

### 6.4 Targets

- Bills are the main target mechanism
- A simple monthly target remains for categories that are not bills
- **Weekly targets:** a category can be set per week, and the app works out how many weeks the current period holds, so a five-week stretch needs more than a four-week one

Open design question: how to count weeks in a calendar month. Recommended: count occurrences of a nominated weekday in the month (gives 4 or 5), since that matches a weekly shop. Alternative: days in month divided by 7. Confirm with the owner.

### 6.5 Why this exists

The owner's pay is the same each time but has to last four or five weeks; his wife is paid fortnightly. Weekly costs budgeted as a flat monthly figure are right in a four-week stretch and short in a five-week one, and a third fortnightly pay shows up as an unexplained surplus. Budgeting every dollar means short-stretch surpluses get reassigned and are not there when the long stretch arrives.

## 7. Scale toggle: Plan and Now

Every target, bill and pay is stored at its own cadence. The budget page has a scale toggle: **week, fortnight, month, year**. Changing it recalculates every column. It is a display layer over the same data.

Two modes, and every figure is labelled as one or the other:

- **Plan mode (averaged).** Annualise each item, then divide by 52, 26, 12 or 1. Answers "what does our life cost per week, and what is left over?" This is what the owner's old spreadsheet did.
- **Now mode (actual).** The real current period: what is due, what is available, and available divided by time left (for example, groceries per week until next pay).

The two numbers must never be confused. An averaged weekly cost assumes 4.33 weeks in a month, which is exactly the error described in 6.5.

## 8. Import and the ingest API

### 8.1 Ingest API

One endpoint accepts batches of transactions for an account. It is idempotent: each transaction carries an `import_id`, and re-posting the same batch creates nothing new. The key should survive two identical transactions on the same day (include an occurrence index). All importers below call this endpoint.

### 8.2 YNAB import

The owner currently uses YNAB and wants to bring the budget across.

- Primary route (confirmed): YNAB's API with a personal access token. It should return accounts, category groups, targets, payees, splits and transfers as structured data with stable IDs, and can be re-run during a parallel-run month.
- Fallback: YNAB's export file. Expect it to lose targets and flatten splits and transfers.

**Unverified:** the current YNAB API fields for targets were not checked. Read the API documentation before relying on them.

### 8.3 Bank file import

CSV and OFX. Test against real export files from **ANZ** and **Great Southern Bank**, the household's banks. Ask the owner for sample files (with sensitive values altered) before writing parsers. Column mapping should be saved per account.

### 8.4 Later: feeder

The owner currently uses a paid feeder service to push Australian bank transactions into YNAB. A later adapter can post into the ingest API. Direct personal access to bank data in Australia needs CDR accreditation or a paid aggregator, so do not attempt a home-built feed.

## 9. UI direction

- **Slick and modern, closer to YNAB's polish than Actual's density, and not a copy of either.**
- The owner is open to layouts that differ from YNAB's.
- **Clickable mock-ups come first.** Before engine work, build clickable mock-ups with fake data of the three screens that carry the app: budget, account register, reconcile. Offer two or three genuinely different layout directions for the budget page and let the owner choose.
- The mock-ups must show the Dosh-specific features: bills and pay, the scale toggle, Plan and Now modes.

Qualities worth having (ideas, not designs to copy):

- One unmissable figure for unassigned money
- Availability readable at a glance
- A side panel that explains the selected category
- A register that can be driven entirely from the keyboard

Not yet gathered: the owner's specific likes and annoyances with his current budget page. Ask for three likes and two annoyances before the mock-ups.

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
7. Reports, rules, a days-of-buffer measure

Also worth a look before designing net worth: an existing Australian product called Bickie covers super, offset accounts, property and shares.

## 12. Invariants

Things that must never be broken. Carry these into AGENTS.md.

- Money is integer cents everywhere: database, API, calculations. No floating point.
- Balances are derived from transactions. Nothing stores an editable balance.
- All transaction creation from outside the UI goes through the ingest API.
- Ingest is idempotent on `import_id`.
- Reconciled transactions are not changed without an explicit unlock.
- Credit card and loan payment categories are system-owned and cannot be deleted while the account exists.
- The budget engine is a pure, separately testable library with no database or HTTP dependencies.
- No code copied from Actual Budget. No YNAB terminology in the UI.
- No identity provider is named or special-cased in code. OIDC is configuration only.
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

## 14. Open questions for the owner

1. How to count weeks in a month for weekly targets (6.4)
2. Three likes and two annoyances about the current budget page (section 9)
3. Sample export files from both banks (8.3)
4. Dosh's own names for its core concepts (the unassigned-money figure, categories, targets)

Settled: the repo is private. The owner does not want any financial data reaching a public repo. The no-real-data invariant in section 12 applies anyway, because making the repo public later would publish its entire history.
