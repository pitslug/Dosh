# Follow-ups

Open items found during the build that were not fixed in the slice that found them. One line each. Decisions that need the owner are marked **owner**.

- **owner** Bill paid on time inside its month: Needed for the rest of that month still subtracts the carry the payment just spent (rates paid 15 Feb with 950.00 carried in shows 27.15). Nobody ends up underfunded, but the figure depends on whether you paid or allocated first. `src/Engine/Needs/Need.cs`, `docs/SPEC.md` 2.2.
- **owner** With `OIDC_AUTO_CREATE=false` there is no way to add a second single-sign-on user: an admin cannot know someone's subject id in advance. Needs a "link on next sign-in" invitation. Until then, turn auto-create on and restrict the client at the provider. `src/Api/Auth`.
- An admin resetting a user's password does not end that user's existing sessions. `src/Api/Auth`.
- The last-enabled-admin rule is not race-proof: two admins demoting each other at the same instant could both succeed. `src/Api/Auth`.
- A past month's Needed is recomputed with today's paid-through date; the API should pass it as it stood at that month's end. `src/Engine/Needs/Need.cs:132`.
- Funded ahead, week 0 starts on Monday and includes days already gone, so it understates slightly (the safe direction). `src/Engine/Needs/FundedAhead.cs:50`.
- Funded ahead treats mid-month leftover of a monthly need as free for the rest of the month, which can overstate. `src/Engine/Needs/Need.cs:92`.
- A ledger entry with a default date (0001-01-01) is accepted and stretches the month range to tens of thousands of months; reject it. `src/Engine/BudgetMaths/BudgetModel.cs:96`.
- The engine trusts that transfer legs arrive in equal and opposite pairs; a single leg silently removes cash from the budget. Check the pairing in the engine or guarantee it in the API with a test. `src/Engine/BudgetMaths/EntryEffects.cs:72`.
- **owner** A later month "has data" even if its only entries have no budget effect (loan interest), which can change an earlier month's Unallocated after the fact. Follows the spec wording. `src/Engine/BudgetMaths/BudgetCalculator.cs:59`.
- **owner** One card spending while another refunds in the same category can show the first card's payment category higher than the cash set aside for it; totals still conserve. `docs/SPEC.md` 2.4 step 4.
- Missing engine tests: cash-to-Tracking transfer with a category, Tracking sale flagged income, categorised card starting balance, single-leg cash-to-card transfer. `tests/Engine.Tests/BudgetMaths`.
- Signing out clears the browser's cookie but a captured copy still works until it expires; add server-side session invalidation. `src/Api/Auth/AuthEndpoints.cs:93`.
- With the default trusted-proxy ranges, a LAN client talking to the app directly can spoof forwarded headers; the IPv6 ULA range is also missing from the defaults. Tighten before internet exposure. `src/Api/Auth/ForwardedHeadersSetup.cs:16`.
- The cookie's Secure flag depends on proxy trust being right; consider forcing it whenever OIDC is on. `src/Api/Auth/CookieSetup.cs:19`.
- Sign-in keys are stored unencrypted with default file permissions under the data directory; anyone who can read them can forge a session. `src/Api/Auth/DataProtectionSetup.cs:24`.
- Start-up does not fail when both sign-in methods are off. `src/Api/Auth`.
- No test drives the real OIDC callback end to end; needs a stub provider. `tests/Api.Tests/Auth`.
- Shared API helpers (`ApiProblem`, `ApiErrorFilter`, `PatchBody`, `CentsText`) live in `src/Api/Accounts`; move them to `src/Api/Infrastructure`.
- Database atomicity of an ingest batch relies on a single `SaveChanges` and has no failure-injection test. `tests/Api.Tests/Ingest`.
- A successful sign-in gives back a place in the per-address attempt count, so an account holder can alternate their own sign-in with guesses at other usernames (still capped at 5 per username per address per 15 minutes). Drop the address decrement from `RecordSuccess`. `src/Api/Auth/LoginThrottle.cs:51`.
- Deployment note: if the app ever listens on a Unix socket, the forwarded-headers middleware trusts the first hop; only safe behind a proxy that appends the client address. `src/Api/Auth/ForwardedHeadersSetup.cs`.
- Two reconciles submitted at once both add a balancing transaction. Add a concurrency token on the account or re-check in a serialisable transaction. `src/Api/Accounts/Reconciler.cs:16`.
- Payment category groups are found by name; renaming "Credit card payments" makes the next card create a duplicate group. Mark them with a system kind. `src/Api/Categories/CategoryRules.cs:72`.
- Creating a bill does not link transactions that already exist; offer to link recent matching ones. `src/Api/Scheduled`.
- Occurrence matching ignores amounts, so two bills in one category can be linked the wrong way round. `src/Api/Scheduled/OccurrenceMatcher.cs`.
- A pay is matched to income by a plain substring of its name, so a pay called "Pay" also matches a "PayPal" refund; a pay with no account matches income on any account. `src/Api/Scheduled/OccurrenceMatcher.cs:85`.
- Fund underfunded on a past month uses that month's Unallocated, which can push later months negative; two requests at once can both spend the same Unallocated. `src/Api/Budget/BudgetService.cs:49`.
- Matching issues queries per row, so a large import is slow. Batch them. `src/Api/Scheduled/OccurrenceMatcher.cs`, `src/Api/Ingest/IngestFeature.cs`.
- Funded ahead uses paid-through as at the end of the current month, not today, so payments dated later this month count as made. `src/Api/Budget/BudgetComputation.cs:57`.
- A loan's next repayment date is not range-checked. `src/Api/Accounts/AccountService.cs:155`.
- No database unique index on (scheduled item, occurrence date), so two concurrent requests could both settle one occurrence. `src/Api/Scheduled`.
