# Next session plan: refactors (owner, 5 December 2026)

When the owner says "go", run this plan from start to finish without asking for go-aheads between steps. Owner decisions still get asked (AskUserQuestion, options with a recommendation); the owner will be on a phone, so keep questions short and few. Delete this file in the final merge.

## Process (unchanged from 4 December)
- Coordinator: Opus, high effort. Implementers and reviewers: `code-agents:code-implementer` / `code-agents:code-reviewer`, model opus, effort medium, `isolation: worktree`.
- Every brief's first line: `git reset --hard batch-next` (state its commit), then `git checkout -b <branch>`, confirm `git log -1`.
- Tests first and WATCHED FAILING (two packages on 4 December skipped this: insist); every guard proven by removing it once; full validation (`dotnet build Budgeting.sln`, `dotnet test Budgeting.sln --no-build`, `npm ci`/`build`/`lint`/`test` in `src/web`).
- Agents never edit `TODO.md` or `AGENTS.md`; they report entries closed and rules learned. The coordinator writes both at merge.
- Review every package; fix EVERY finding, advisory included. Nothing goes into `TODO.md` as an advisory (owner rule).
- Two blocked reviews on the same package: stop patching, fix the design, or back it out and tell the owner.
- Merge each package `--no-ff` into `batch-next`; remove its worktree and branches. Full run on combined `batch-next` before shipping.
- Ship once all green (owner has said "ship" every time): push `batch-next`, open a PR to `main`, wait for the four checks, merge with `--merge`, confirm the image is pushed. Note any migration (back up first). Ship TWICE (owner, 5 December 2026): once after waves 1-3 (refactors), once after wave 4 (features); after package L exists, tag each shipped merge commit `vX.Y.Z` (minor for features, patch for refactors and fixes) and confirm the versioned image.
- CI can flake on slow runners: a web test that reads something before the page loads (use `findBy`, not `getBy`).

## Owner answers (5 December 2026, already given: ask nothing more unless a package truly needs a decision)
- Phone: the web app is not optimised for phone; a phone app will be built separately. Build and fix no phone-width layout (AGENTS rule updated).
- Past months' allocations: build package K (wave 4, after the refactors).
- Late bill payment crossing into the next cycle: keep watching in the parallel-run month; no build.
- Over-covered need by a date asking the whole shortfall in one month: accepted as built (settled).
- "Last seen": build package J (wave 4: the last DAY each person used the app).
- Lone transfer leg flag: offers choosing a category, which turns it into an ordinary row (package D).
- Ship automatically once all checks are green.

## Wave 1: refactors (four packages in parallel; files kept apart)
A. **One "takes no category" rule** (`TODO.md`: "written in six places"). One predicate that `TransactionShape.Check`, `TransactionWriter.CanClearAsync`, `ImportPlanner.AddPlain` and `TransactionRules.TakesNoCategory` call; the SQL narrowing in `AccountAttention.Candidates`, web `plainRowTakesNoCategory` and the fixtures mirror it, pinned by a table test against the server's cases. Owns `src/Api/Transactions/**`, `src/Api/Import/ImportPlanner.cs`, `src/web/src/register/logic.ts`.
B. **A loan's schedule held once** (two entries: `nextDue` sent back on every save; schedule held in `LoanTerms.NextDue` and the repayment need). The repayment need becomes the only holder; the account window sends `nextDue` only when the owner edits it. Migration likely (back up note). Owns `src/Api/Accounts/**` (not `Reconciler.cs`), `src/Api/Scheduled/**`, `src/web/src/shell/AccountDialog.tsx`.
C. **Budget read: server figures and cost.** (1) Trim and Take back targets sent by the server, the client works nothing out; (2) "takes no funding" as one predicate on `Need` (`PeriodFunding.Run`, `BufferNeed.Underfunded`); (3) `planFundCents` description made true for a need by a date; (4) cap or memoise the far-future walk (`Spare.LargestTakeLeavingLaterMonths`, the run reaching the last data month: a mistyped year 2062 must not slow every read), with a test that a far-future row keeps reads bounded; (5) classify entries once per read (`DataMonths` and `Calculate`, `ToEngineInputs()` twice); (6) `BillNeed.AllocationTarget` builds its cycle once. Every figure unchanged (equivalence tests through `Scenario.Run`). Owns `src/Engine/**` (not `TransferPairing`), `src/Api/Budget/**`, `src/web/src/budget/**`.
E. **Web forms.** (1) One shared save-on-blur hook for the Categories and Payees windows (queue rules in the TODO entry); (2) the need window composes nothing: the preview answers with everything its sentence says; (3) the loan warning gets its own confirm state and control (no `detail` and timer). Owns `src/web/src/windows/**`, `src/web/src/pages/budget/NeedDialog.tsx`, `needForm.ts`.

## Wave 2: refactors and speed (after wave 1 merges; parallel)
D. **Lone transfer leg: one rule** (TODO "Money rules"): one notion of "lone" shared by the engine (`TransferPairing`) and the server (`TransferPairId`), e.g. `TransferPairId` on `LedgerEntry`; a category written on a lone leg turns it into a plain row; then the register flags a lone leg and offers choosing a category, which turns it into an ordinary row (owner, 5 December 2026; backed out twice before because it offered a category the server refused: every flag must have an answer the server accepts). The two card-leg gaps too.
F. **Small server and web refactors:** filter form fingerprint (hash of matched ids and revisions sent back, instead of the count); `FullCategoryName` impossible without `forSearch` by type; `useBudgetGone` derives "already handled" from the list; the fixtures' spare reads each month's own figures (TODO "Fund it" second entry).
G. **Speed:** import apply's per-row scans indexed once (`ImportWriter`, `TransactionWriter`, `PayeeDirectory`, `IngestService`; `ImportApplyCostTests` counts; equivalence file unchanged); bulk payee memory done once per write, not per row.

## Wave 3: the last refactor and a check (alone)
H. **Move shared API helpers** (`ApiProblem`, `ApiErrorFilter`, `PatchBody`, `CentsText`) from `src/Api/Accounts` to `src/Api/Infrastructure`: mechanical, touches many files, so after everything else merges.
I. **Checks:** confirm the YNAB loan-interest explanation against YNAB's current documentation (web search; never call the YNAB API); if it holds, say so in the import warning for loan accounts. Leave "undo of a reconcile by hand" for the owner and say so (desktop only).

## Wave 4: the new features (after the refactor ship; parallel)
J. **Last day used** (owner: only the day matters): record the date (not time) each person last used the app, written at most once per person per day on an authenticated request (never on the read path more than that; one cheap conditional update), shown in the users list as "Last used {date}" beside "Last signed in". Logging rules: ids only. Owns `src/Api/Auth/**` and the users screen; migration likely.
K. **Past months' allocations follow a category change** (owner, 5 December 2026): when a category change (one row, bulk, or everything matching) touches any row dated before this month, ask "Move the allocations too?"; Yes moves, per past month, an amount equal to the spending moved from the old category to the new one, so every month's Available and Unallocated stay as they were, in the same write and one undo step. Mock-up first (no owner approval wait: the behaviour is decided). Server figures only; fixtures mirror.
L. **Version number** (owner, 5 December 2026: semantic versions, 1.2.3). Today CI passes `APP_VERSION=${{ github.sha }}` (`.github/workflows/ci.yml`) and no git tags exist. Make the version come from a git tag `vX.Y.Z` on the merged commit (CI on a tag push builds and pushes the image also tagged `X.Y.Z`; untagged builds report `X.Y.Z-dev+<sha>` from the latest tag, or `0.0.0-dev+<sha>` with none). Show it at the bottom of the side panel (and in the start-up log line, as now), from a server read, never baked into the client separately. The update-available check waits until the image is public (owner): leave its TODO entry. Versioning rule for shipping: start at v0.1.0 with this ship; a ship that adds a feature bumps minor, one with only fixes or refactors bumps patch; 1.0.0 only when the owner says. Add the tagging step to the Process list below once built.

## Done means
Every entry above removed from `TODO.md`, AGENTS rules added, two PRs shipped green (refactors, then features, the second tagged v0.1.0), the images confirmed, this file deleted, and a short report to the owner: what shipped, any migration, what is left (only items that wait on features or the owner).
