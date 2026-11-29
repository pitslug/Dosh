# Agent notes for Dosh

Dosh is a self-hosted, envelope-style budgeting app for one household per instance. The full brief is `docs/BRIEF.md` and is the source of truth: section 3 is decided, section 12 is the invariant list, section 14 is what is still open. Planned stack: ASP.NET Core API, Postgres, Docker Compose, React with TypeScript. As of 29 November 2026 the repo holds the brief and static mock-ups only; there is no application code, no solution file and no package manifest.

## Validation notes
- Build: None yet. No application code exists. Do not invent a command; add it here when the first project file lands.
- Test: None yet; focused selector form: None yet.
- Lint / type-check: None yet.
- Shared build outputs: Not applicable yet. Expected to become "Yes" once several .NET test projects share one solution; confirm when the solution exists.
- Mock-ups: static HTML in `mockups/`, no build step. Open `mockups/index.html` in a browser.
- Known blockers: None known
- Required services / env: None
- Never run here: Anything that reads, fetches or writes real financial data. Do not call the YNAB API or import a real bank file from inside this repo's working tree.

## Invariants
Copied from `docs/BRIEF.md` section 12. If the two differ, the brief wins and this file is fixed.

- Money is integer cents everywhere: database, API, calculations. No floating point. (Rounding errors in a budget are unacceptable.)
- Balances are derived from transactions. Nothing stores an editable balance. (Transactions are the source of truth, decision A4.)
- All transaction creation from outside the UI goes through the ingest API. (One import path, decision A3.)
- Ingest is idempotent on `import_id`. (Re-running an import must create nothing new.)
- Reconciled transactions are not changed without an explicit unlock. (Reconciliation is a lock, brief 5.3.)
- Credit card and loan payment categories are system-owned and cannot be deleted while the account exists. (The card and loan model depends on them, brief 5.5 and 5.6.)
- The budget engine is a pure, separately testable library with no database or HTTP dependencies.
- No code copied from Actual Budget. No YNAB terminology or visual design in the UI. (Written from scratch, ground rules 1 and 2. Dosh's own names are in brief 9.1.)
- No identity provider is named or special-cased in code. OIDC is configuration only. (Other people may self-host it.)
- No real financial data, bank exports, tokens or credentials in the repo. Test fixtures and mock-up data are synthetic. (Making the repo public later would publish its whole history.)

## Conventions
- Australian English in UI text and docs. Currency is AUD only in v1.
- Keep the name "Dosh" out of code identifiers; the display name is one config value. (Ground rule 6: the name may change.)
- Anything the brief marks as unverified (for example the YNAB API target fields) is checked against current documentation before it is relied on.
- Build order is in brief section 13. No engine, database or API work until the owner has picked a mock-up direction.
- Follow-ups file: None; closed items file: None; history file: None
