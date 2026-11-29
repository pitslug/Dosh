# Agent notes for Dosh

Dosh is a self-hosted, envelope-style budgeting app for one household per instance. The full brief is `docs/BRIEF.md` and is the source of truth: section 3 is decided, section 12 is the invariant list, section 14 is what is still open. Stack: ASP.NET Core 8 API, EF Core, Postgres, React with TypeScript, one Docker image. `docs/SPEC.md` is the build specification: exact engine rules, data model, API contract and which paths each work package owns. Read the section for your package before writing code.

## Validation notes
- Build: `dotnet build Budgeting.sln` (warnings are errors)
- Test: `dotnet test Budgeting.sln`; focused selector form: `dotnet test tests/Engine.Tests --filter "FullyQualifiedName~Scheduling"` or `dotnet test tests/Api.Tests --filter "FullyQualifiedName~Accounts"`
- Web: in `src/web`, `npm ci`, then `npm run build`, `npm run lint`, `npm test`
- Lint / type-check: the .NET build is the type-check. For the web client, `npm run lint` and `npm run build` (runs `tsc`).
- Shared build outputs: Yes. All four .NET projects share one solution: build once, then run selectors with `--no-build`. Never run two `dotnet build` or `dotnet test` commands at the same time in one working tree; they fight over `obj/` and `bin/`.
- Migrations: after changing any entity, run `dotnet tool restore` then `dotnet ef migrations add NameOfChange --project src/Api --output-dir Data/Migrations`. `MigrationTests` fails if you forget. Postgres applies migrations at start-up; sqlite (tests) builds the schema from the model.
- Run the whole app locally (sqlite, no Docker): in `src/web` run `npm ci` and `npm run build`, copy `src/web/dist/*` into `src/Api/wwwroot/`, then `dotnet run --no-launch-profile --project src/Api -- --urls http://localhost:5080 --DB_PROVIDER sqlite --DB_SQLITE "Data Source=../../.devdata/dev.db" --DATA_DIR ../../.devdata`. Without `--no-launch-profile` the launch settings take over the port. For client work, run the API the same way and `npm run dev` in `src/web`.
- Mock-ups: static HTML in `mockups/`, no build step. Serve with `python -m http.server 5173 --bind 127.0.0.1 --directory mockups`.
- Toolchain is pinned: `global.json` fixes the .NET 8 SDK and `Directory.Build.props` fixes C# 12. Do not set `LangVersion` to `latest`: a newer compiler binds `array.Contains(x)` inside a database query to a span overload that EF Core 8 cannot translate, which broke every query of that shape on CI while passing locally.
- Known blockers: No Docker and no Postgres on the owner's Windows machine. API tests run on sqlite locally (see `tests/Api.Tests/TestHost.cs`); the Postgres run and the image build happen only in GitHub Actions.
- Required services / env: None for tests.
- Never run here: Anything that reads, fetches or writes real financial data. Do not call the YNAB API or import a real bank file from inside this repo's working tree. Do not run `dotnet ef database update` against anything but a throwaway database.

## Invariants
Copied from `docs/BRIEF.md` section 12. If the two differ, the brief wins and this file is fixed.

- Money is integer cents everywhere: database, API, calculations. No floating point. (Rounding errors in a budget are unacceptable.)
- Balances are derived from transactions. Nothing stores an editable balance. (Transactions are the source of truth, decision A4.)
- All transaction creation from outside the UI goes through the ingest API. (One import path, decision A3.)
- Ingest is idempotent on `import_id`. (Re-running an import must create nothing new.)
- Reconciled transactions are not changed without an explicit unlock. (Reconciliation is a lock, brief 5.3.)
- Credit card and loan payment categories are system-owned and cannot be deleted while the account exists. (The card and loan model depends on them, brief 5.5 and 5.6.)
- Every ledger entry has exactly one defined budget effect; no money enters or leaves a cash account with no effect. (Otherwise Unallocated drifts from the bank balance. `docs/SPEC.md` 2.4.)
- Deleting an imported transaction leaves an import-id tombstone. (Re-running an import must never bring back something the user deleted.)
- A bill's Needed for a month is worked out from where things stood when the month began: the carry-over and the occurrences settled by transactions dated before the month's first day. Nothing done during the month may change that month's figure. (`docs/SPEC.md` 2.2.)
- A scheduled bill or pay has a stored start date; nothing before it is expected or owed. (Recurrence patterns run backwards without limit.)
- Every budget engine scenario test goes through `Scenario.Run`, which checks conservation: positive available + Unallocated + FutureDraw - the month's cash overspending = cash held.
- Every transaction write path refuses the shapes `docs/SPEC.md` 2.4 calls invalid (income on a card, a card transfer with a loan or tracking account, card spending on a non-Normal category) before saving. (The engine throws on them, so one bad row would break every budget calculation.)
- A starting-balance row cannot become a transfer, a split, income or categorised. (The engine always treats it as a starting balance, so the API would show something the budget ignores.)
- The budget engine is a pure, separately testable library with no database or HTTP dependencies.
- No code copied from Actual Budget. No YNAB terminology or visual design in the UI. (Written from scratch, ground rules 1 and 2. Dosh's own names are in brief 9.1.)
- An OIDC token is accepted only if its `iss` equals the configured issuer, and the discovery document's `issuer` must equal it too. (Otherwise a look-alike provider could sign in as any linked user.)
- Changing the OIDC issuer clears the stored client secret. (The old secret must never be sent to a new host.)
- Any endpoint that sets a password, grants admin, re-enables a user, or changes who the app trusts requires `FreshSignIn.RequireAsync`. (A stolen session cookie alone must not be convertible into lasting access.)
- No identity provider is named or special-cased in code. OIDC is configuration only. (Other people may self-host it.)
- No real financial data, bank exports, tokens or credentials in the repo. Test fixtures and mock-up data are synthetic. (Making the repo public later would publish its whole history.)

## Conventions
- Australian English in UI text and docs. Currency is AUD only in v1.
- Keep the name "Dosh" out of code identifiers; the display name is one config value. (Ground rule 6: the name may change.)
- Anything the brief marks as unverified (for example the YNAB API target fields) is checked against current documentation before it is relied on.
- Build order is in brief section 13; work packages are in `docs/SPEC.md` section 9.
- A feature never edits `src/Api/Program.cs` or `AppDbContext`. Add an `IFeature` class and `IEntityTypeConfiguration<T>` classes in the feature's own folder; both are discovered automatically.
- No `float`, `double` or `decimal` for money or rates. Use `Budgeting.Engine.Money` (integer cents) and integer basis points.
- Tests are written first for engine rules (brief 5.5). Test names say the rule in plain words.
- `mockups/` is the design reference for the web client. Port it; do not redesign it.
- Months in engine inputs and outputs are `YearMonth`, never an `int` key. `default(YearMonth)` is invalid input.
- A credit card can only transfer to or from a Cash account or another card; the engine throws otherwise.
- The Uncategorised bucket is `BudgetCalculator.UncategorisedId` (`Guid.Empty`). No real category may use that id.
- Admin-only endpoints use `RequireAuthorization(AuthNames.AdminPolicy)`, which checks the `admin` role claim and no named scheme, so it works under the test host.
- A sign-in scheme that depends on configuration is registered inside `Configure<AuthenticationOptions>`, not at registration time; an unconfigured OIDC handler breaks every request.
- A minimal-API handler taking only `HttpContext` and returning `Task<IResult>` must be cast to `Delegate` in `Map*`, or its result is dropped.
- Problem-details bodies carry a per-request `traceId`; tests comparing two error bodies remove it first.
- Every write operation in the API ends in exactly one `SaveChanges`, so related rows (transfer legs, split lines, tombstones, a whole ingest batch) land together. Rules throw `ApiProblem` before anything is saved.
- Test classes share one `TestHost` through `IClassFixture`, so the database is shared within a class: give each test its own accounts and names, and never assert global counts.
- On sqlite, sort `DateTimeOffset` in memory, never in SQL.
- Request bodies where a field may be cleared to null use `PatchBody<T>` and check `Has("field")`.
- Every Argon2 hash or verify goes through `PasswordHashingGate.TryRunAsync`; never call `PasswordHasher` directly from an endpoint.
- A rate-limited attempt is counted by reserving it before the work, not by recording the result afterwards.
- Anything that changes a user's credentials or disables them calls `User.EndAllSessions()`.
- Web money input is parsed only with `parseAmountEntry` or `parseRateBasisPoints`, never `parseFloat` or `Number`. Percentages are computed in integers.
- `src/web/src/styles/tokens-and-layout.css` is a word-for-word copy of `mockups/assets/dosh.css`. Change the mock-up first, then copy it across; React-only additions go in `app.css`.
- Web fixtures load only through `src/web/src/api/index.ts`, behind `useFixtures`, so they stay out of production builds. `npm run dev:fixtures` runs the client without the API.
- The web root element id stays `app`; the `body.app`, `body.plan` and `body.signin` classes drive the fixed-frame layout and Plan colours.
- Web toolchain: TypeScript 5 (typescript-eslint 8 does not support 7) and Vitest 5, which needs Node 22.12 or later.
- Budget tests use `FixedDateApp` (`tests/Api.Tests/Budget`): a fresh database and a fixed `TimeProvider` per test. Never put budget totals in a shared class fixture.
- "Today" in API code comes from the injected `TimeProvider`, never `DateTime.Now`.
- Paid-through comes only from `Settlements`, which reads transaction links. A bill's paid-through is never earlier than the day before its `StartDate`.
- Code that changes a transaction's category, date, amount or payee calls `OccurrenceMatcher.MatchAsync` before the single `SaveChanges`.
- Dates and months that reach the engine are checked with `DateBounds` (1900-01-01 to 2999-12-31) before anything is saved.
- A transaction settles a bill or pay only if `OccurrenceMatcher.Fits` passes, and each occurrence is settled by at most one transaction.
- The web client's sign-in route is `/login`, because the server redirects OIDC refusals to `/login?error=<code>`; only known codes get words on the page.
- Budget figures come only from the server; the client never works out schedule dates (previews come from `POST /scheduled-items/preview`).
- A refused request shows the server's `detail`; the client does not pre-empt server rules.
- A money field shown as a positive amount (Out, In, amount owing) refuses a negative result, and a leading operator only applies when editing an existing value.
- Writes on the budget page take their month, scale and mode from the data on screen, never from the URL.
- A bill's month figure uses `Settlements.PaidThroughAtStartOf`; what is still to come uses `PaidThroughAsAt` or `PaidThroughNow`. Every call site names which one.
- Funded ahead and the runway use `Need.DueInPeriod` (what falls due). The displayed Week and Fortnight figure uses `SetAsideInPeriod` (what to set aside). They are never swapped.
- A hand-entered transaction always has a category, income, a split or a no-effect transfer. Only starting balances, `IsBalancing` rows and uncleared imports may lack one.
- Tests that only need some category use `TestApi.Spending()`. Budget tests give income before allocating, since an allocation beyond Unallocated is refused.
- Sign-in settings the app can change are read only through `SignInSettingsService.Current`. After writing their rows, call `Reload()` then `OidcSchemeManager.Apply(...)`.
- The OIDC client secret is stored only through `SignInSettingsService.SecretProtector` and is never returned.
- Every outbound request to an identity provider uses `OidcHttpHandlerFactory`; tests swap in `StubProvider` through it.
- A single-sign-on round trip carries its mode, the settings version and the starting user in the protected state (`OidcFlow`). Refusals redirect with a fixed code, never by throwing.
- Never log provider responses or exception messages; log only the exception type name.
- Sign-in tests needing provider round trips use `AuthApp` (`tests/Api.Tests/Auth/OidcTestKit.cs`).
- `npm run build` fails if fixture data reaches `dist`. Fixture-only screens are reached through the dynamic import in `src/web/src/dev/preview.tsx`, never a static import of `src/api/fixtures`.
- The web client never keeps a password or the client secret anywhere but the form and empties the field after every request. A request refused for want of a fresh sign-in is held in memory only and resent through `useFreshSignIn` and `FreshProof`.
- Follow-ups file: `TODO.md`; closed items file: None; history file: None
