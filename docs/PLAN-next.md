# Plan: bank feed, step 2 (connect, link, pull)

> For agentic workers: each package below is one worktree agent (Opus, medium). The first line of every brief is
> `git merge --ff-only batch-next`. Read `docs/SPEC.md` 4.17 and 4.18 and `AGENTS.md` before writing code. Tests first,
> watched failing; every guard proven by removal; the report says which tests were watched failing and which guards were
> proven. Packages land on `batch-next` with `--no-ff` after review, in the order given; a package starts only after the one
> it depends on has merged.

**Goal:** an admin connects a bank through openfeed, links a bank account to a Dosh cash account or card from the account
dialog, and the server pulls posted transactions into it every four hours through ingest, waiting for approval.

**Architecture:** everything runs inside the API (`src/Api/BankFeed/`, one `IFeature`). A protocol layer
(`OpenfeedClient`) speaks PAR, `private_key_jwt`, DPoP and the Sharing API and returns typed outcomes, never throwing for an
HTTP answer. Budget data holds connections, links and connect attempts. A pure mapper turns a bank transaction into an
ingest row or a counted skip; a puller applies it per connection under a lock; a hosted service runs the puller every four
hours. The web client adds a Bank feed box to the account dialog, turns the side panel's dot red for a stopped feed and adds a
connections list, from approved mock-ups (approved 7 December 2026; the account page does not change).

**Tech stack:** ASP.NET Core 8, EF Core 8 (Postgres, sqlite in tests), `System.Security.Cryptography` (RSA PS256, no new
package), React + TypeScript + TanStack Query + Vitest.

**Spec:** `docs/SPEC.md` 4.18 (design, approved by the owner 7 December 2026) and 4.17 (keys and settings). Section 10 item
9 lists what is unverified until the first real connection.

## Global constraints

- Nothing in the repo calls openfeed. Every outbound request goes through `BankFeedHttpHandlerFactory`; tests swap in
  `StubOpenfeed`. All test data is synthetic. No real bank response is ever saved in the repo.
- The refresh token is stored only protected (purpose `Budgeting.BankFeed.Tokens.v1`), never logged, returned, or put in an
  address; access tokens live in memory only. Logs carry ids, counts and type names only: never an amount, payee, memo,
  account or institution name, bank account id, token, or provider body.
- Money is integer cents; amounts from openfeed are parsed from their string without `float`, `double` or `decimal` and
  bounded by `ImportPlanner.MaxCents` before they are kept.
- Outside ids (grant id, bank account id) match a fixed shape before they are stored or put in a request path, and a bank
  account id is used only as openfeed listed it for that grant.
- Budget data only under `/api/budgets/{budgetId}`; no handler binds `budgetId`; ids from a request load through the budget
  filter. Admin is checked by an endpoint filter after `BudgetAccessFilter` (as `ImportFeature`), except the two browser
  routes (callback, consent return), which check admin themselves and redirect with `not_admin`.
- Every new entity joins `BudgetRemoval` (`Deletes` and statements), the migration's table list, the deletion test, the
  Postgres migration test, and every new endpoint joins `IsolationSweepTests.Cases`, in the change that adds it.
- A writer that decides on an earlier read writes with the `Revision` it read. A pull is the named exception to one save per
  operation (SPEC 4.18): token first, then one save per link. Every other new write is one save.
- Feed rows go through ingest's internal path (a method that changes the unit of work only), arrive Uncleared and waiting for
  approval, and record no undo step.
- Australian English in UI text and docs. No YNAB terminology in the UI. Refusal codes listed in SPEC 4.18 are contract:
  fixtures answer with the same status, code and words, pinned to the `.cs` source.
- Build: `dotnet build Budgeting.sln` (warnings are errors). Tests: `dotnet test Budgeting.sln --no-build` with a
  `--filter "FullyQualifiedName~BankFeed"` selector while iterating; never two dotnet commands at once in one tree. Web: in
  `src/web`, `npm ci`, `npm run build`, `npm run lint`, `npm test`.

## Order and dependencies

| Package | Depends on | Runs beside |
|---|---|---|
| M. Mock-ups | none | A |
| A. Protocol client and app IDs | none | M |
| B. Connections and the connect flow | A | |
| C. Pulling | B | |
| D. Linking and the account views | C | |
| W. Web client | D, and M approved by the owner | |
| X. Docs and AGENTS (coordinator) | each package as it lands | |

CI runs only on the pull request to main when the batch ships (repo public since 7 December 2026, so runs are free, but each
push to a branch with an open PR restarts its run).

---

## Package M: mock-ups (owner approval before W)

**Files:** modify `mockups/register.html` (the account page: a fed account's Bank feed panel above the register, with the
states), `mockups/assets/` script that draws the account dialog (find it by searching for the account dialog's fields; add
the Bank feed box), the side panel (red dot beside a stopped account, distinct from the teal attention dot), a budget
settings mock-up for Bank feed connections, and the Settings mock-up's Bank feed section (Client ID and App ID boxes).
`mockups/assets/dosh.css` for any new rule (a `--feed-stopped` red that passes contrast on the panel background).

- [ ] Draw every state from SPEC 4.18's refusal table on the panel, as an admin and as a member, with synthetic figures
  (institution "Example Bank", masked number "••1234").
- [ ] Dialog: Bank feed box with None, two example accounts, "Connect a bank…", a chosen account showing current,
  available and limit as served with the time read, and the Start date box.
- [ ] Serve with `python -m http.server 5173 --bind 127.0.0.1 --directory mockups`, screenshot each state, send to the owner.
- [ ] Commit only after the owner approves; the words on the mock-ups become the words W ports.

**Done when:** the owner has approved the panel, dialog box, dot, connections list and settings boxes.

**Done (7 December 2026), as revised by the owner:** no panel; the account page does not change. A stopped feed turns the
side panel's dot red in its place, and the account dialog's Bank feed box shows the state, the bank's figures, "Last
synced" and one action. SPEC 4.18 "Web client" is the record.

---

## Package A: protocol client and app IDs

**Files:**
- Create `src/Api/BankFeed/BankFeedOptions.cs`, `BankFeedHttp.cs` (`BankFeedHttpHandlerFactory`), `BankFeedSigning.cs`,
  `ClientAssertion.cs`, `DpopProof.cs`, `DpopNonces.cs`, `OpenfeedClient.cs`, `OpenfeedModels.cs`, `BankFeedIds.cs`.
- Modify `src/Api/BankFeed/BankFeedKeys.cs` (add `LoadSigning`), `BankFeedEndpoints.cs` (app IDs), `BankFeedFeature.cs`
  (registrations), `src/Api/Infrastructure/AppEvents.cs` (events).
- Tests in `tests/Api.Tests/BankFeed/`: `StubOpenfeed.cs`, `ClientAssertionTests.cs`, `DpopProofTests.cs`,
  `OpenfeedClientTests.cs`, `BankFeedAppSettingsTests.cs`; extend `BankFeedKit.cs`.

**Interfaces (produced):**
- `sealed record BankFeedOptions(Uri Issuer, Uri Api, Uri Consent)`: read at start-up from `BANK_FEED_ISSUER`,
  `BANK_FEED_API`, `BANK_FEED_CONSENT` with SPEC 4.18's defaults; each must be absolute `https` (a bad value stops start-up
  with a fixed Error event naming the setting, written before the throw).
- `class BankFeedHttpHandlerFactory { public virtual HttpMessageHandler Create(); }`: the only source of handlers for
  openfeed; singleton; `TestHost` can replace it.
- `sealed class BankFeedSigning : IDisposable { RSA Client; RSA Dpop; string ClientKid; string DpopThumbprint; }` and
  `BankFeedSigning? BankFeedKeys.LoadSigning(string? clientText, string? dpopText)`: null unless the pair is `ready`; the
  DPoP thumbprint is RFC 7638 base64url.
- `static string ClientAssertion.Create(RSA key, string kid, string clientId, string issuer, DateTimeOffset now, Guid jti)`:
  PS256, header `{alg, typ: "JWT", kid}`, claims `iss`, `sub` = client ID, `aud` = issuer, `jti`, `iat`, `exp` = iat + 60.
- `static string DpopProof.Create(RSA dpop, HttpMethod method, Uri url, DateTimeOffset now, Guid jti, string? accessToken,
  string? nonce)` and `static string DpopProof.Htu(Uri url)` (scheme, host, port if not default, and the path exactly as
  sent, no query or fragment; never percent-encodes `=`).
- `sealed class DpopNonces` (singleton): latest nonce per endpoint URL.
- `sealed record OpenfeedDiscovery(string Issuer, Uri Par, Uri Authorize, Uri Token)`.
- `enum OpenfeedOutcome { Ok, Unauthorised, CreditsOut, GrantRevoked, NotShared, BalanceUnavailable, Transient }`.
- `sealed record OpenfeedResult<T>(OpenfeedOutcome Outcome, T? Value)`.
- `sealed record OpenfeedToken(string AccessToken, string? RefreshToken, DateTimeOffset ExpiresAt, string? GrantId)`.
- `sealed record OpenfeedAccount(string Id, string Name, string? MaskedNumber, string? Institution, string? Status,
  string? ProductCategory)`; `sealed record OpenfeedBalance(string? Current, string? Available, string? Limit, string?
  Currency)`; `sealed record OpenfeedTransaction(string Id, string AccountId, string? Amount, string? Currency, string?
  Status, string? PostedDateTime, string? ExecutionDateTime, string? ValueDateTime, string? TransactionDate, string?
  Description, string? Reference, string? MerchantName)`.
- `sealed class OpenfeedClient` (scoped):
  - `Task<OpenfeedResult<OpenfeedDiscovery>> DiscoverAsync(CancellationToken ct)`: cached in memory per issuer; refuses
    (`Transient`) when the document's `issuer` is not the configured issuer.
  - `Task<OpenfeedResult<Uri>> PushAsync(BankFeedSigning keys, string clientId, Uri redirectUri, string codeChallenge,
    string state, string nonce, CancellationToken ct)`: returns the authorisation address
    (`{authorize}?client_id=...&request_uri=...`). Scope `openid openfeed-au:data:banking:read`, `resource` = Api,
    `code_challenge_method=S256`, `response_type=code`, `grant_management_action=create`.
  - `Task<OpenfeedResult<OpenfeedToken>> ExchangeAsync(BankFeedSigning keys, string clientId, string code, string
    verifier, Uri redirectUri, CancellationToken ct)` and `RefreshAsync(BankFeedSigning keys, string clientId, string
    refreshToken, CancellationToken ct)`: DPoP proof on each, `resource` sent, one retry on `use_dpop_nonce`.
  - `Task<OpenfeedResult<List<OpenfeedAccount>>> AccountsAsync(BankFeedSigning keys, string accessToken, CancellationToken
    ct)`, `BalanceAsync(..., string accountId, ...)`, `TransactionsAsync(..., string accountId, DateOnly oldest, ...)`: all
    pages through `links.next` (only followed when it is on the configured Api host), DPoP with `ath`.
  - Outcome mapping: 401 → `Unauthorised`; 402 → `CreditsOut`; 403 with `disclosure_grant_required` → `GrantRevoked`;
    403 `balance_unavailable` → `BalanceUnavailable`; 403 with an empty body, 429, 5xx, timeout, unreadable JSON →
    `Transient`; a 403 on one account's own path (not the grant) → `NotShared`. Never throws for an HTTP answer; never logs a
    body or a message (one `[LoggerMessage]` event per refusal with the outcome and status only).
- `static class BankFeedIds { bool IsClientId(string); bool IsAppId(string); bool IsGrantId(string); bool
  IsBankAccountId(string); }` with the shapes from SPEC 4.18.
- Settings: `bank_feed_client_id`, `bank_feed_app_id`; `PUT /api/bank-feed/app` and the GET's `clientId`, `appId`,
  `connectReady`, exactly as SPEC 4.18 "Set-up".

- [ ] **Write failing tests first.** `ClientAssertionTests`: header and claims, `aud` is the issuer never an endpoint, `exp`
  is 60 s after `iat`, signature verifies with the published public key (`BankFeedKeys.Published`). `DpopProofTests`: `typ`
  is `dpop+jwt`, `jwk` holds `kty`, `n`, `e` only (no private member: assert the JSON has no `d`, `p`, `q`), `htu` keeps a
  raw `=` in the path and drops the query, `ath` is base64url SHA-256 of the token, `nonce` present only when given,
  signature verifies. `OpenfeedClientTests` against `StubOpenfeed`: discovery issuer mismatch refused and nothing else sent;
  the PAR form carries every field above with `client_assertion_type` and no secret; a `use_dpop_nonce` answer is retried
  exactly once with the nonce and a second `use_dpop_nonce` is not retried again; three pages joined through `links.next`;
  a `links.next` on another host is not followed; each status in the mapping gives its outcome; no response body appears in
  the captured log. `BankFeedAppSettingsTests`: the PUT's refusals and words, both empty clears, clash 409, member 403,
  `connectReady` only with keys ready and both IDs.
- [ ] Run `dotnet build Budgeting.sln` then `dotnet test tests/Api.Tests --no-build --filter "FullyQualifiedName~BankFeed"`;
  watch them fail.
- [ ] Implement; run until green; run the whole API suite once.
- [ ] Prove by removal: the nonce retry cap (remove it, a test fails), the `links.next` host check, the issuer check, the
  `=` handling in `Htu`.
- [ ] Commit: `Bank feed: openfeed protocol client (PAR, private_key_jwt, DPoP) and app IDs in Settings`.

**Done when:** the client is complete against the stub, the app IDs save, nothing is reachable from a budget yet.

---

## Package B: connections and the connect flow

**Files:**
- Create in `src/Api/BankFeed/`: `BankConnection.cs`, `BankLink.cs`, `BankFeedStart.cs` (entities and their
  `IEntityTypeConfiguration`), `BankFeedTokens.cs`, `BankFeedConnectEndpoints.cs`, `BankFeedConnections.cs` (list, remove,
  state words).
- Migration `dotnet ef migrations add BankFeedConnections --project src/Api --output-dir Data/Migrations`.
- Modify `src/Api/Budgets/BudgetRemoval.cs`, the migration table list, the deletion test, the Postgres migration test,
  `tests/Api.Tests/IsolationSweepTests.cs`.
- Tests: `tests/Api.Tests/BankFeed/BankFeedConnectTests.cs`, `BankFeedCallbackTests.cs`, `BankFeedConsentReturnTests.cs`,
  `BankFeedConnectionsTests.cs`.

**Interfaces:**
- Consumes A: `OpenfeedClient`, `BankFeedSigning`, `BankFeedKeys.LoadSigning`, `BankFeedIds`, `BankFeedOptions`.
- Produces:
  - `BankConnection : IBudgetOwned` { `Id`, `GrantId?` (null only while `awaitingConsent`), `ClientId`,
    `DpopThumbprint`, `RefreshTokenProtected`, `State` (`BankConnectionState { AwaitingConsent, Working, ReconnectNeeded,
    SharingStopped, CreditsOut }`, stored by word through `StoredWordConverter`), `StateSince`, `TroubleSince?`,
    `Institutions` (text), `ConsentHandle?`, `CreatedByUserId`, `CreatedAt`, `Revision` (concurrency token, raised only by
    code that writes the token or the state: never by the save override) }.
  - `BankLink : IBudgetOwned` { `Id`, `AccountId` (unique), `ConnectionId`, `BankAccountId` (unique with `ConnectionId`),
    `BankAccountName`, `MaskedNumber?`, `Institution?`, `StartDate`, `State` (`BankLinkState { Working, NoLongerShared,
    NotUpdating }`), `NewestPostedDate?`, `LastPullAt?` (the last successful pull; the counts are logged, never stored), `BankCurrentCents?`,
    `BankAvailableCents?`, `BankLimitCents?`, `BalanceReadAt?`, `BalanceUnavailable`, `LinkedAt` }. Created in B so the
    migration is one; only C and D write it.
  - `BankFeedStart : IBudgetOwned` { `Id` (the state handle: 32 random bytes base64url), `UserId`, `ReturnTo`,
    `CodeVerifier`, `Nonce`, `CreatedAt` }: one per connect attempt, deleted in the save that uses it; older than 10 minutes
    is refused and removed.
  - `BankFeedTokens` { `string Protect(string token)`; `string? Unprotect(string stored)` }.
  - `static string BankFeedConnections.Words(BankConnectionState)` and `Words(BankLinkState, DateTimeOffset? since)`: the
    exact words in SPEC 4.18's table; the client keeps no copy.
  - Endpoints: `POST /bank-feed/connect`, `GET /bank-feed/callback`, `GET /bank-feed/consent-return/{handle}`,
    `GET /bank-feed/connections`, `DELETE /bank-feed/connections/{id}`, exactly as SPEC 4.18 (codes `bank_feed_not_set_up`,
    `bank_feed_return_invalid`, `bank_feed_unreachable`; redirect codes `state_invalid`, `issuer_mismatch`,
    `exchange_failed`, `declined`, `not_admin`). The redirect address sent to openfeed is built from the request's scheme,
    host and `PathBase` as `privacyUrl` is.

- [ ] **Write failing tests first.** Connect: 409 before set-up; `returnTo` outside this budget 400; the PAR's
  `redirect_uri` is this budget's callback; a `BankFeedStart` row exists after and holds no token. Callback: an unknown,
  used, expired, other person's or other budget's state redirects with `state_invalid` and saves nothing; `iss` other than
  the issuer gives `issuer_mismatch`; an exchange refusal gives `exchange_failed`; an answer with a grant saves one `working`
  connection (grant id shape checked, refresh token protected: the stored text is not the token) and redirects to
  `returnTo?bankFeed=connected`; an answer without a grant saves `awaitingConsent` with a handle and redirects to the consent
  address with `appId` and `redirectUri` = consent return for that handle; a member who is not admin gets `not_admin`; a
  non-member gets the same 404 as an unknown budget. Consent return: `consented=true` and a grant the refresh confirms →
  `working`; a refresh without that grant, `consented=false`, or an unknown handle → `declined`; an `awaitingConsent` row
  older than an hour is removed by the next connect. Connections: the list's words; delete removes the connection and its
  links and leaves transactions. Isolation sweep cases for all five routes. A search of every response body and the
  captured log for the stub's refresh token, access token and code finds nothing.
- [ ] Build, run the BankFeed filter, watch them fail.
- [ ] Implement (entities, migration, endpoints); green; whole API suite once.
- [ ] Prove by removal: single use of the state (skip the delete), the expiry, the person check, the issuer check, the
  grant shape check, the token protection.
- [ ] Commit: `Bank feed: connections, the connect flow and consent return`.

**Done when:** an admin can complete the round trip against the stub and see the connection listed; nothing is pulled.

---

## Package C: pulling

**Files:**
- Create in `src/Api/BankFeed/`: `FeedRows.cs` (pure mapping), `FeedAmounts.cs`, `BankFeedPuller.cs`, `BankFeedLocks.cs`,
  `BankFeedSchedule.cs` (hosted service), `BankFeedSyncEndpoint.cs` (or a method in an existing endpoints file).
- Modify `src/Api/Ingest/IngestFeature.cs`: add `internal Task<IngestStatus> AddFedAsync(Account account, FeedRow row,
  DateTimeOffset createdAt)` beside `AddImportedAsync`, with the same contract (changes the unit of work only, never saves),
  honouring tombstones and existing import ids, Uncleared and waiting for approval, the payee's last category.
- Tests: `tests/Api.Tests/BankFeed/FeedRowsTests.cs`, `FeedAmountsTests.cs`, `BankFeedPullTests.cs`,
  `BankFeedPullRaceTests.cs`, `BankFeedScheduleTests.cs`.

**Interfaces:**
- Consumes A (`OpenfeedClient`, models, outcomes) and B (entities, `BankFeedTokens`, words).
- Produces:
  - `static bool FeedAmounts.TryParseCents(string? text, out long cents)`: optional sign, digits, optional `.` and one or
    two digits; nothing else; bounded by `ImportPlanner.MaxCents`.
  - `sealed record FeedRow(string ImportId, DateOnly Date, long AmountCents, string PayeeName, string? Memo)`.
  - `enum FeedSkip { Pending, BeforeStart, NoDate, BadAmount, NotAud }`.
  - `static (FeedRow? Row, FeedSkip? Skip) FeedRows.Map(OpenfeedTransaction t, string bankAccountId, DateOnly startDate,
    TimeZoneInfo zone)`: SPEC 4.18 "Pulling" steps 3 and 4 exactly (import id `bank-feed:` + base64url SHA-256 of
    `bankAccountId + "\n" + t.Id`; payee and memo rules; cut to `FieldLimits`).
  - `sealed class BankFeedPuller` (scoped): `Task<PullSummary> PullConnectionAsync(Guid connectionId, CancellationToken
    ct)` and `Task<BankLink> PullLinkNowAsync(Guid linkId, CancellationToken ct)` (Sync now: the whole connection, then the
    link's view). `PullSummary` carries per link the counts, for the log event only.
  - `sealed class BankFeedLocks` (singleton): `bool TryEnter(Guid connectionId, out IDisposable release)`.
  - `BankFeedSchedule : BackgroundService`: first run 5 minutes after start, then every 4 hours, on the injected
    `TimeProvider`; for each budget with connections, a scope with `CurrentBudget.Set(budgetId)`; a failure in one
    connection is logged by type name and never stops the others.
  - `POST /accounts/{id}/bank-link/sync` (409 `bank_feed_busy`).

- [ ] **Write failing tests first.** `FeedAmountsTests` (table): `"-12.50"` → -1250, `"12"` → 1200, `"+0.5"` → 50,
  `"1.234"`, `"1e3"`, `"12,50"`, `" 1"`, `""`, null, beyond the bound → refused. `FeedRowsTests` (table): pending skipped;
  dated before start skipped; each date fallback in order, with `postedDateTime` `2026-12-06T15:30:00Z` read as 7 December in
  `Australia/Brisbane`; all dates missing → `NoDate`; `AUD`, missing currency kept, `NZD` → `NotAud`; merchant name wins and
  the description becomes the memo; blank merchant falls back to the description and the reference becomes the memo; the
  import id is the same for the same bank account and transaction and differs across bank accounts; long text is cut.
  `BankFeedPullTests` (stub, a seeded working connection and link): new rows Uncleared and waiting for approval with the
  payee's last category; a second pull adds nothing (`alreadyIn`); a deleted row stays deleted (`previouslyDeleted`); the
  window starts 14 days before the newest posted date and never before the start date (assert the stub's `oldestDate`); a
  rotated refresh token is saved before the first data call (the stub fails the data call: the new token is still stored);
  one link's failure leaves another link's rows saved; each refusal in SPEC 4.18's table sets its state and words, a grant
  revocation stops the remaining links' calls (the stub records no further request), a successful pull clears trouble and
  restores `working`; trouble for 24 hours shows `notUpdating`; a connection whose client ID or DPoP thumbprint changed is
  `reconnectNeeded` without a request; a closed Dosh account is not pulled; an `awaitingConsent` connection older than an hour is removed by the pull; the balance read is kept, a failed balance read
  sets `balanceUnavailable` and the rows still land; no undo step is recorded. `BankFeedPullRaceTests`: two pulls of one
  connection interleaved by hand (`TestHost.Interceptors`) — only one refreshes, the other finds the lock or the
  `Revision` clash and ends without writing. `BankFeedScheduleTests`: with a fake `TimeProvider`, no run before 5 minutes,
  one after, the next after 4 hours; two budgets each pulled inside their own budget. Log search: no token, amount, payee or
  bank account id in the captured log.
- [ ] Build, run, watch them fail.
- [ ] Implement; green; whole API suite once.
- [ ] Prove by removal: posted-only filter, the start-date floor, the save-token-first order (swap it: the test fails), the
  lock, the per-link save, the revocation stop.
- [ ] Commit: `Bank feed: pull posted transactions every four hours through ingest`.

**Done when:** a seeded link fills from the stub on schedule and on Sync now, with every state reachable.

---

## Package D: linking and the account views

**Files:**
- Create `src/Api/BankFeed/BankLinking.cs`, `BankFeedAccountView.cs`, `BankFeedLinkEndpoints.cs`.
- Modify `src/Api/Accounts/AccountsFeature.cs` / `AccountContracts.cs` (optional `bankLink` on `POST /accounts`; the account
  read and list gain the feed view), `AccountCreation.cs` only if the starting balance needs a parameter it lacks.
- Tests: `tests/Api.Tests/BankFeed/BankFeedLinkTests.cs`, `BankFeedBankAccountsTests.cs`, `BankFeedAccountViewTests.cs`.

**Interfaces:**
- Consumes A, B, C (`BankFeedPuller` helpers to pull a link's rows before the save; `FeedRows`; `IngestService.AddFedAsync`).
- Produces:
  - `GET /bank-feed/bank-accounts`, `PUT /accounts/{id}/bank-link`, `DELETE /accounts/{id}/bank-link`, and `bankLink` on
    `POST /accounts`, exactly as SPEC 4.18 (codes `bank_feed_account_kind`, `bank_feed_already_linked`,
    `bank_feed_no_balance`).
  - `sealed class BankLinking`: `Task<BankLink> LinkAsync(Account account, bool accountIsNew, Guid connectionId, string
    bankAccountId, DateOnly startDate, CancellationToken ct)`: reads from openfeed first, then stages the link, the rows
    (through `AddFedAsync`) and, only when the account holds no transactions, the starting balance row (the bank's current
    balance less the staged rows' total, dated the day before `startDate`); the caller saves once.
  - The link view (SPEC 4.18, after the endpoints table), also each account's `bankFeed` on the account list for admins:
    `{ state, words, stopped, lastSyncAt, bank: { currentCents, availableCents, limitCents, unavailable } }`. Members get
    `bankFeed: null`. Every account on the list carries `bankFeedStopped` for everyone, for the side panel's dot.

- From package B's review (7 December 2026): the link write raises its connection's `Revision` (through `SetState` or a
  hold), so a Remove racing a new link answers 409 `bank_feed_busy`, never a foreign-key 500; and listing a connection's
  bank accounts fills `BankConnection.Institutions` (B leaves it empty), so the connections list names its banks.
- From package C's review (7 December 2026): the link write takes `BankFeedLocks` for the connection before it raises
  `Revision` (a pull renewing the token at the same moment must not lose a rotated token); an account PATCH refuses a change
  of kind on a linked account (400 `bank_feed_account_kind`); linking loads `LoadFedLookupsAsync` once with the staged rows'
  payee names and adds rows with `AddFedAsync`; the link view is `BankFeedLinkView.For` (C), reused for the account list.

- [ ] **Write failing tests first.** Link a new account: one save holds the account, link, rows and starting balance; the
  account's balance equals the stub's current balance; the starting balance is dated the day before the start date. Link an
  existing account with rows: no starting balance. Relink after unlink: no second starting balance. A loan or tracking
  account 400; a closed account refused; the same Dosh account or bank account twice 409; a bank account not listed for the
  grant refused (and never put in a request path); no current balance on a new account 409 and nothing saved; the start
  date outside `DateBounds` 400. Unlink keeps the rows. Bank accounts list leaves out linked ones and shows one failed
  balance as unavailable without failing the list. The link view's figures and words, and a member's `bankFeed: null`;
  `bankFeedStopped` follows the state. Isolation sweep cases for the new routes.
- [ ] Build, run, watch them fail.
- [ ] Implement; green; whole API suite once.
- [ ] Prove by removal: the "holds no transactions" condition, the listed-for-grant check, the member reduction.
- [ ] Commit: `Bank feed: link a bank account in the account dialog's write, and the feed view on accounts`.

**Done when:** the server side of SPEC 4.18 is complete against the stub.

---

## Package W: web client (after D, from M's approved mock-ups)

**Files:**
- Modify `src/web/src/api/types.ts`, `api.ts`, `http.ts`, `queries.ts` (keys under `['b', budgetId]` for connections, bank
  accounts and the account feed view; `keys.bankFeed` already exists), `src/web/src/pages/settings/BankFeedSection.tsx`
  (Client ID and App ID), `src/web/src/shell/AccountDialog.tsx` (Bank feed box, including a linked account's state, figures,
  last sync and actions), the side panel account row (the dot turns red; the account page does not change), budget settings
  (create `src/web/src/pages/budgetSettings/BankFeedConnections.tsx`), `src/web/src/api/fixtures/index.ts` and a new
  `fixtures/bankFeedLinks.ts`, `scripts/check-no-fixtures.mjs` (`MARKERS`), `styles/tokens-and-layout.css` (port M's
  changed lines only) and `app.css`.
- Tests beside each component, and `api/fixtures/bankFeedLinks.test.ts` pinning fixture words to the `.cs` files.

**Interfaces:** consumes D's routes and shapes and B's connect route; produces nothing for later packages.

- [ ] **Write failing tests first.** Dialog: the box lists bank accounts, None and "Connect a bank…"; choosing one shows the
  bank's figures as served and the start date; "Connect a bank…" posts connect with `returnTo` the current page and goes
  to the answer; on return `?bankFeed=connected` reopens the dialog and `?bankFeedError=<code>` shows that code's words
  (only known codes get words); saving a new account sends `bankLink` in the same POST; members see no box. A linked
  account's box: every state's words from the server, "Last synced", one action per state (Reconnect, top-up link, Sync now
  and its `bank_feed_busy` words). Dot: the same dot as the attention dot, red with `bankFeedStopped` (red wins),
  `aria-hidden`, both descriptions kept. No "Mock only" control from the mock-ups is ported. Settings:
  the two ID boxes, their refusal words. Connections list: states, Remove asks first. Fixtures answer every route with the
  server's statuses, codes and words.
- [ ] `npm run build`, `npm run lint`, `npm test`; watch the new tests fail, then implement until green.
- [ ] Try it in fixtures mode (`npm run dev:fixtures`) on a free port from the worktree (`--strictPort --host 127.0.0.1`);
  screenshot the dialog and the dot; stop the server.
- [ ] Commit: `Web: bank feed box in the account dialog, the red dot and the connections list`.

**Done when:** every screen from M is in the client and pinned to the server's words.

---

## Package X: docs and AGENTS (coordinator, as packages land) (done 8 December 2026)

- `docs/DEPLOY.md` "Bank feed (openfeed)": enter the Client ID and App ID; the three optional settings and their defaults;
  connect from the account dialog; a feed pulls every four hours; openfeed credits (one per active grant a month, 10 free)
  and what "credits ran out" means; reconnect when asked; the portal and consent screens block connections from outside
  Australia.
- `AGENTS.md`: rules for the refresh token (stored only protected, never logged, returned or in an address),
  `BankFeedHttpHandlerFactory` and `StubOpenfeed` (no real call from the repo), outside-id shapes, the pull's save
  exception, `FeedRows.Map` as the one mapping, `AddFedAsync` as the feed's one write path, the browser routes' own admin
  check, and the new entities in the removal lists. Update the CI-minutes rule now the repo is public.
- `docs/SPEC.md` 4.18: correct any detail the build changed, in the same commit as the change.
- `TODO.md`: nothing from reviews (findings are fixed, not filed); the Later list stays in SPEC 4.18.

## After the batch

The first real run happens on the owner's instance after release: connect, link one account from the start of this month,
compare the balance with the bank, wait for a pull, approve a row. Section 10 item 9's unknowns are settled then and SPEC
4.18 updated with what was found.
