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
- Ship once all green (owner has said "ship" every time): push `batch-next`, open a PR to `main`, wait for the four checks, merge with `--merge`, confirm the image is pushed. Note any migration (back up first).
- CI can flake on slow runners: a web test that reads something before the page loads (use `findBy`, not `getBy`).

## Step 0: two-minute owner questions (one AskUserQuestion round)
From `TODO.md`: (1) phone register layout: later, or design now; (2) moving past months' transactions: also move their allocations? what counts as bulk; (3) needs by a date with an outstanding payment: keep watching; (4) over-covered need by a date asks the whole shortfall at once: accept as briefed; (5) "last seen" for people: delete the item (recommended). Record answers in `TODO.md` (settled list) and build any that become small.

## Wave 1 (four packages in parallel; files kept apart)
A. **One "takes no category" rule** (`TODO.md`: "written in six places"). One predicate that `TransactionShape.Check`, `TransactionWriter.CanClearAsync`, `ImportPlanner.AddPlain` and `TransactionRules.TakesNoCategory` call; the SQL narrowing in `AccountAttention.Candidates`, web `plainRowTakesNoCategory` and the fixtures mirror it, pinned by a table test against the server's cases. Owns `src/Api/Transactions/**`, `src/Api/Import/ImportPlanner.cs`, `src/web/src/register/logic.ts`.
B. **A loan's schedule held once** (two entries: `nextDue` sent back on every save; schedule held in `LoanTerms.NextDue` and the repayment need). The repayment need becomes the only holder; the account window sends `nextDue` only when the owner edits it. Migration likely (back up note). Owns `src/Api/Accounts/**` (not `Reconciler.cs`), `src/Api/Scheduled/**`, `src/web/src/shell/AccountDialog.tsx`.
C. **Budget read: server figures and cost.** (1) Trim and Take back targets sent by the server, the client works nothing out; (2) "takes no funding" as one predicate on `Need` (`PeriodFunding.Run`, `BufferNeed.Underfunded`); (3) `planFundCents` description made true for a need by a date; (4) cap or memoise the far-future walk (`Spare.LargestTakeLeavingLaterMonths`, the run reaching the last data month: a mistyped year 2062 must not slow every read), with a test that a far-future row keeps reads bounded; (5) classify entries once per read (`DataMonths` and `Calculate`, `ToEngineInputs()` twice); (6) `BillNeed.AllocationTarget` builds its cycle once. Every figure unchanged (equivalence tests through `Scenario.Run`). Owns `src/Engine/**` (not `TransferPairing`), `src/Api/Budget/**`, `src/web/src/budget/**`.
E. **Web forms.** (1) One shared save-on-blur hook for the Categories and Payees windows (queue rules in the TODO entry); (2) the need window composes nothing: the preview answers with everything its sentence says; (3) the loan warning gets its own confirm state and control (no `detail` and timer). Owns `src/web/src/windows/**`, `src/web/src/pages/budget/NeedDialog.tsx`, `needForm.ts`.

## Wave 2 (after wave 1 merges; parallel)
D. **Lone transfer leg: one rule** (TODO "Money rules"): one notion of "lone" shared by the engine (`TransferPairing`) and the server (`TransferPairId`), e.g. `TransferPairId` on `LedgerEntry`; a category written on a lone leg turns it into a plain row; then the register flag the owner wanted (backed out twice before because it offered a category the server refused: every flag must have an answer the server accepts). The two card-leg gaps too.
F. **Small server and web refactors:** filter form fingerprint (hash of matched ids and revisions sent back, instead of the count); `FullCategoryName` impossible without `forSearch` by type; `useBudgetGone` derives "already handled" from the list; the fixtures' spare reads each month's own figures (TODO "Fund it" second entry).
G. **Speed:** import apply's per-row scans indexed once (`ImportWriter`, `TransactionWriter`, `PayeeDirectory`, `IngestService`; `ImportApplyCostTests` counts; equivalence file unchanged); bulk payee memory done once per write, not per row.

## Wave 3 (alone, last)
H. **Move shared API helpers** (`ApiProblem`, `ApiErrorFilter`, `PatchBody`, `CentsText`) from `src/Api/Accounts` to `src/Api/Infrastructure`: mechanical, touches many files, so after everything else merges.
I. **Checks:** confirm the YNAB loan-interest explanation against YNAB's current documentation (web search; never call the YNAB API); if it holds, say so in the import warning for loan accounts. Leave "undo of a reconcile by hand" for the owner and say so.

## Done means
Every entry above removed from `TODO.md`, AGENTS rules added, one PR (or one per wave if a wave is large) shipped green, the image confirmed, this file deleted, and a short report to the owner: what shipped, any migration, what is left (only items that wait on features or the owner).
