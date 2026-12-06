# Plan: bank feed, step 1 (privacy notice and public key)

Owner, 6 December 2026: start bank sync through openfeed; it will run only on a fresh budget, never the parallel-run one.
This step builds only what openfeed's developer portal asks for before an app can be registered. The feeder itself
(PAR, the token exchange, pulling, posting through ingest) is a later step with its own plan.

Owner's choices (6 December 2026):
- The operator's name and contact are typed by an admin in app Settings (not environment variables).
- The signing keys are created when an admin presses "Set up bank feed", never at start-up; an instance that never uses
  a bank feed holds none.
- `/privacy` answers 404 until the operator's name and contact are filled in.

## What openfeed requires (read 6 December 2026 from https://openfeed.au/llms-full.txt, /resources/path-to-production, /terms)
- Client authentication is `private_key_jwt` only, signed **PS256 with an RSA key**. The public key is given as a hosted
  `jwksUri` (public HTTPS, not localhost) or a pasted JWKS; a `jwksUri` is re-fetched on every pushed authorisation request,
  so a key can be replaced without touching the portal.
- DPoP is required, PS256, with a **separate** RSA key pair that is never published in the JWKS.
- Redirect addresses are not registered; they travel in each request. Post-logout redirect addresses are registered.
- Developer terms 4.4: end users are told their data is handled under the Privacy Act, not the CDR rules. 4.5: a breach is
  reported to Biza within 48 hours. Their APP guidance asks for a clearly expressed privacy policy: what is collected, why,
  how it is handled, access, correction and deletion.
- The portal's form asks for a privacy policy URL (seen by the owner on 1 December 2026; not stated in the docs read).

Unverified, left for the feeder step: key size and `kid` requirements (none stated; 2048-bit RSA and an RFC 7638 thumbprint
`kid` are the common CDR practice), whether a JWKS may hold several keys.

## Server (`src/Api/BankFeed/`, one `IFeature`)

### Routes outside /api (one infrastructure change, the first commit)
`IFeature` gains `void MapPublicEndpoints(IEndpointRouteBuilder root) { }` (default empty), and Program.cs calls it for every
feature on the app itself, before the fallbacks. Its comment says everything mapped there is anonymous and must say so with
`AllowAnonymous()`, and maps GET and HEAD itself: the SPA fallback (`MapFallbackToFile("index.html")`) answers 200 with the
web client for any method or path a root route does not take, so a root route that is "not found" writes its own 404. This is
the only Program.cs edit; AGENTS.md's "a feature never edits Program.cs" stays true.
- Guard test (`PublicRoutesTests`): enumerate `EndpointDataSource`; the endpoints whose pattern is outside `/api` (fallbacks
  excepted) equal an allow-list (empty in the first commit; the feature's commit adds `/privacy` and `/.well-known/jwks.json`),
  each carries `IAllowAnonymous`, and none shadows a
  client route (`src/web` routes listed in the test: `/login`, `/join`, `/settings`, `/b/...`). Proven by mutation (map an
  extra root route; drop `AllowAnonymous`).

### Stored settings (instance-wide `Setting` rows; no migration)
- `operator_name`, `operator_contact`: plain text.
- `bank_feed_client_key`, `bank_feed_dpop_key`: the private keys as PKCS#8, protected by Data Protection through a protector
  with its own purpose (`BankFeedKeys.Protector`), the same way the OIDC client secret is. A test proves a protected 2048-bit
  key fits `Setting.Value` (4,000).
- No `kid` or created date is stored: `kid` is the RFC 7638 SHA-256 thumbprint of the public key, base64url.
- **Nothing is protected for storage while the Data Protection keys are not kept in DATA_DIR** (`KeyStorageStatus.KeysInDataDir`,
  which builds the key options first; `KeyStorageState` reads false until then
  false), as the OIDC client secret already refuses (`SignInSettingsEndpoints`): a key made then could not be read after a
  restart, and openfeed would be left with a JWKS that 404s.
- **One reader decides the pair's state** (`BankFeedKeys.Load`): none (both rows absent), ready (both rows present, both
  unprotect, both import as RSA PKCS#8 private keys of 2048 bits), otherwise unreadable (one row missing, either fails to
  unprotect, either fails to import or is the wrong size). Every exception from unprotect and import is caught there; nothing
  else reads the rows. The settings say "The bank feed keys can no longer be read. Set it up again." for unreadable.
- **The database is the only state; nothing is swapped after a save.** Every anonymous hit reads the rows it needs in one
  small query (the operator rows for `/privacy`, the two key rows for the JWKS), so a withdrawn notice or a replaced key
  is gone on the next hit with no reload step that could fail. What is expensive is memoised, never stored as state:
  `BankFeedKeys` (a singleton) keeps a bounded map from a stored protected value (the exact row text) to what it yields
  (the public JWK, or "unreadable"). The same text always yields the same answer, so a stale entry is impossible; a new
  value is unprotected and imported once, and an unreadable one writes one fixed `[LoggerMessage]` event when first seen
  (type name only), not on every hit. The map holds at most a few entries (cleared when it passes 8).
- The admin GET, PUT and POST read the rows themselves in the request (one tracked read of the rows they judge), never the
  memo, and write with the tokens of that read.

### `GET` and `HEAD /privacy` (anonymous, root, `MapMethods`)
- The handler writes its own 404 until both operator fields are set; never the SPA's 200. For GET the body is problem
  details via `RequestLog.WriteProblemAsync`; for HEAD it sets the status and headers and writes nothing.
- Otherwise a server-rendered HTML page, `text/html; charset=utf-8`, with `X-Content-Type-Options: nosniff`,
  `Cache-Control: no-store` (on the 404 too) and `Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline';
  base-uri 'none'; form-action 'none'; frame-ancestors 'none'`. No script, no external resource. Every value placed in it is
  HTML-encoded (`HtmlEncoder.Default`); the contact is a `mailto:` link whose address is percent-encoded
  (`Uri.EscapeDataString` on the local part and domain) and whose text is HTML-encoded.
- It is the instance's own notice, named with `AuthSettings.AppName`. The wording is a fixed template in one file
  (`PrivacyNotice.cs`), reviewed by the owner before merge; it is not legal advice. It covers: who runs this instance and how
  to contact them; that bank data (account names, balances, transactions) reaches it only through openfeed, with the account
  holder's consent given at openfeed and their bank, and can be withdrawn there at any time; that it is used only to show
  and budget that household's money in this instance (and nothing more about what is done with it: owner, 6 December 2026);
  that it is stored in this instance's database, is never sold, shared or sent anywhere else in Australia or overseas, and
  is never used for advertising, with backups kept the same way; that openfeed keeps its own copy under its own policy and
  the CDR rules; that it stays until deleted and withdrawing consent does not remove it; that it is handled under the Privacy Act 1988, not the Consumer
  Data Right rules; that the operator never sees bank passwords; how to ask for access, correction or deletion (contact the
  operator; deleting the budget removes it); that a breach will be reported to the people affected and to openfeed; how to
  complain (the operator, then the OAIC); the
  date it was last changed (a constant in the template).
- `HEAD` answers the same status and headers with no body. Tests for GET and HEAD before set-up (404, not the web client)
  and after (200, CSP present) run with an `index.html` in the test host's web root, so they fail if the route is `MapGet`
  only or falls through to the fallback. The web root is a temporary directory given through `UseWebRoot`, never a file
  written into `src/Api/wwwroot` (the owner's copied build lives there, and tests run in parallel).

### `GET` and `HEAD /.well-known/jwks.json` (anonymous, root, `MapMethods`)
- Its own 404, with `Cache-Control: no-store`, unless the pair is ready.
- Otherwise `application/json`, `Cache-Control: no-cache`, body `{"keys":[{"kty":"RSA","use":"sig","alg":"PS256","kid":...,"n":...,"e":...}]}`:
  the client key's public half only. The DPoP key never appears (test: the body never contains the DPoP key's modulus).
  Members are base64url without padding.

### Admin endpoints (`/api/bank-feed/...`, `RequireAuthorization(AuthNames.AdminPolicy)`)
- `GET /api/bank-feed` → `{ operatorName, operatorContact, privacyLive, keys: "none" | "ready" | "unreadable", keysInDataDir,
  privacyUrl, jwksUrl, addressWarning }`. The two URLs are built from the request's scheme, host and `PathBase` (the
  forwarded-headers options already apply), as `callbackUrl` is: shown to the admin only, never stored or used by the
  server. `addressWarning` is null, or fixed words when the request was not HTTPS ("These addresses are not HTTPS. openfeed
  needs addresses it can reach over HTTPS: open Settings through your public address.") or the host is a loopback or private
  address or has no dot ("… is not a public address. openfeed needs …"), judged as `OidcSetup.NeedsHttps` judges the scheme.
  It is a hint, not a guarantee (`.lan` and `.internal` names pass), and its words never echo the host. When both hold,
  "not a public address" is the one shown. Private and loopback addresses are judged by one pure function
  (`PublicAddress.IsPrivateOrLoopback`) with a table test: 127/8, ::1, 10/8, 172.16/12, 192.168/16, 169.254/16, 100.64/10,
  fc00::/7, fe80::/10, and their IPv4-mapped forms. The GET also carries `keysExistQuestion` and `keysNotKeptText`, the
  server's words, so the client keeps no second copy. `privacyLive` is whether `/privacy` answers 200.
- `PUT /api/bank-feed/operator` `{ operatorName, operatorContact }` (PatchBody not needed: both always sent). Both trimmed;
  both empty clears both (the page goes back to 404); otherwise the name is 1 to 100 characters and the contact an email
  address up to 254 characters (one `@`, something either side, a dot in the domain, no whitespace or control characters).
  The name refuses control characters and Unicode format characters (category Cf, which covers the bidirectional controls)
  as well. Refusals 400 with code `operator_invalid` and plain words. One save, the two rows written with the `Value`
  concurrency token they were read with; a clash (`DbUpdateConcurrencyException`, or a `DbUpdateException` on the unique
  `Key` index when two first writes race) is 409 `bank_feed_changed`, "Bank feed settings were changed in the meantime.
  Reload and try again." A PUT that changes neither value saves nothing and logs no event. Not a fresh-sign-in action: it
  changes no trust.
- `POST /api/bank-feed/keys` `{ replace: bool, currentPassword?: string }`: a fresh sign-in, because the key is the
  instance's credential at openfeed. Checks in this order, nothing saved before the last:
  1. admin (policy);
  2. the acting user's row (a request with no user row, the fixed test admin, is 401, as the other fresh-sign-in endpoints
     answer it);
  3. `KeysInDataDir` false: 409 `bank_feed_keys_not_kept`, "Bank feed keys cannot be made while the signing keys are not
     being kept in the data directory: they could not be read back after a restart. Set DATA_DIR to a kept volume first.";
  4. the pair, judged from this request's read of the two rows, is ready and `replace` is false: 409
     `bank_feed_keys_exist`, "Bank feed keys already exist. Replacing them stops any bank connection made with the old ones
     until it is made again.";
  5. `fresh.RequireAsync(http, acting, current, currentPassword, ct)`;
  6. generate both RSA 2048 pairs; write both rows with the tokens of step 4's read (or add them); one save.
  A pair that is none or unreadable is (re)made without `replace`. A clash at the save is 409 `bank_feed_changed`. Answers
  what the GET answers. The web client's Replace keys sends `replace: true` straight away from its own confirm control, whose
  question is the words of step 4; it never sends `replace: false` to fetch the question.
- Events (`AppEvents`): bank feed keys created, replaced; operator details changed. Ids only (the admin's user id), never a
  value, a key or a thumbprint.

### Guards and tests (written first, watched failing)
- Anonymous GET of both routes works with no cookie; both 404 before set-up; `/privacy` after only one field set is 404.
- HTML encoding: an operator name with `<script>` and quotes comes out encoded; the CSP and nosniff headers are present.
- JWKS: parses as a JWK set; the `kid` is the RFC 7638 thumbprint; a PS256 signature made with the stored private key verifies
  with the published key; the DPoP modulus is absent; no `d`, `p`, `q`, `dp`, `dq` or `qi` member anywhere.
- Unreadable keys (a protector with another purpose stored the value) read as `unreadable` and the JWKS 404s.
- Admin only: a member gets 403 on all three admin routes; keys need a fresh sign-in (the usual `FreshSignIn` test shape,
  a user row from `BudgetKit.AddUserAsync` and `TestHost.UserHeader`). Key tests run on `AuthApp` (a kept DATA_DIR); a test on
  a host whose keys are not kept gets `bank_feed_keys_not_kept` and nothing stored. The order of steps 3 to 5 is tested so a
  swap fails (keys not kept with no password: 409 not kept, not 'sign in again').
- Mixed pair states, seeded straight into the database (the API cannot make them): one row only; one row that does not
  unprotect; one that unprotects to bytes that are not a key; a 1024-bit key. Each reads unreadable, the JWKS 404s (no 500),
  and set-up remakes the pair without `replace`.
- `/privacy` with only one operator field, seeded straight into the database, is 404.
- `replace` false on existing keys is 409 and changes nothing; true replaces both (different moduli).
- Operator validation table: empty pair clears; one empty is refused; long name, bad email, control characters refused.
- Nothing logs a key or a value (the formatter tests' shape: capture the log and search it for the modulus and the name).
  This test and 'the DPoP modulus is absent' would pass on first run, so each is proven by mutation (log the modulus; put
  the DPoP key in the set) and the report says so.
- Anonymous hits never unprotect a value already seen (a counting protector reads one unprotect for many JWKS hits on one
  stored value, and one more after Replace); each makes one query at most.
- After a PUT that clears the operator, the next `/privacy` hit is 404; after Replace, the next JWKS hit carries the new
  modulus (both with no restart and no reload call).
- An isolation note: these are instance settings, not budget data, so `IsolationSweepTests` is untouched; say so in the
  feature's comment.

## Web (`src/web/src/pages/settings/BankFeedSection.tsx`, admin only, in app Settings)
Mock-up first: a "Bank feed" section in `mockups/` settings (owner reviews), then the port.
- Heading "Bank feed". A short line: "Connect accounts through openfeed. You register this instance as an app in openfeed's
  developer portal; it asks for the two addresses below."
- Operator: "Who runs this instance" (name) and "Contact email", Save. Saved through the PUT; the server's words on refusal.
- Privacy notice: its address with a Copy button and, when live, an Open link; when not live, "Fill in who runs this instance
  to publish it."
- Keys: with none, a "Set up bank feed" button (goes through `useGuarded` and `FreshProof` like the other fresh-sign-in
  actions); once ready, the JWKS address with Copy and a "Replace keys" link that asks first (a separate confirm control,
  the 409 words as the question). `unreadable` shows the server's words and the set-up button.
- A note under the addresses: they must be reachable from the internet over HTTPS without signing in; behind a reverse proxy
  with its own sign-in, let `/privacy` and `/.well-known/jwks.json` through.
- `addressWarning`, when present, shows beside the addresses; `keysInDataDir` false shows the not-kept words instead of the
  set-up button. The Replace question and the not-kept words are the GET's own fields.
- Fixtures answer all three admin routes with the same status, codes and words.

## Docs
- `docs/SPEC.md`: a new section (4.17 "Bank feed: privacy notice and public key") with the routes, codes
  (`operator_invalid`, `bank_feed_changed`, `bank_feed_keys_exist`, `bank_feed_keys_not_kept`) and the stored settings; 10 (decisions) notes 2048-bit RSA
  and the thumbprint `kid` as unverified.
- `docs/DEPLOY.md`: "Bank feed (openfeed)": what to fill in, the two addresses, the reverse-proxy note (Traefik: Dosh's own
  router needs no forward-auth for these two paths), and that the operator is responsible for the notice's accuracy and for
  reporting a breach to openfeed within 48 hours.
- `AGENTS.md` (coordinator): the rules this adds.

## Order of work
1. The root-route hook and `PublicRoutesTests` (commit on its own).
2. The settings mock-up and the notice wording, to the owner before the rest is built.
3. Server, tests first; then the web section and fixtures; then docs.

## Out of scope here
PAR, tokens, the feeder, account linking, approval, matching, a `/privacy` page in other languages, key rotation with two
published keys.

## Progress (6 December 2026)
- Done and merged into batch-next: step 1 (6ccc962) and the server (e7efcc4, reviewed, every finding fixed).
- Server choices kept: `keysUnreadableText` on the GET; operator values are "" when unset; a missing or null PUT field
  is 400 `operator_invalid` ("Send both the name and the contact email. To clear them, send both empty."); the not-public
  warning reads "These addresses are not public. openfeed needs addresses it can reach over HTTPS: open Settings through
  your public address."; a failed unprotect is retried after 30 s, a text-only failure is kept.
- Left: the web section (`BankFeedSection.tsx`) and fixtures, copying the server's words and codes exactly; SPEC 4.17;
  DEPLOY; AGENTS rules (coordinator), including: routes outside /api only through `MapPublicEndpoints` and the
  `PublicRoutesTests` lists (client roots, fallbacks, `/api/health` the one app-level /api route); a root route maps GET
  and HEAD and writes its own 404 with status pages off for HEAD; a test web root via `WebHostDefaults.WebRootKey`; bank
  feed keys read only through `BankFeedKeys.Load` / `Published`; the notice's one source is `mockups/privacy.html`
  (the test reads it); a memo keeps a failure only when it depends on the value alone; the edit tools turn `\uXXXX`
  escapes into raw invisible characters, so check written files for them.
- 7 December 2026: the docs (e497b1f) and the web section (7392942, reviewed, every finding fixed) are merged. Step 1 is
  complete on batch-next, held for the next release. Not verified: Postgres (CI) and a running instance.
