# Plan: the Windows app and 1.0.0 (sqlite for real, update available, the tray, packaging)

> For agentic workers: each package (or numbered part of one) below is one worktree agent (Opus, medium). The first line of
> every brief is `git merge --ff-only windows-app`. Read `docs/SPEC.md` 4.33 to 4.37, the parts of 4.16, 6 and 6.2 they
> name, and `AGENTS.md` before writing code. Tests first, watched failing; every guard proven by removal; the report says
> which tests were watched failing and which guards were proven. Each part lands on `windows-app` with `--no-ff` after an
> independent review whose findings are all fixed; a part starts only after the one it depends on has merged.

**Goal:** Dosh 1.0.0 ships the Docker image and a Windows app together: a tray program, started at sign-in, that runs the same
server on the person's own PC on a sqlite file, backs it up daily, updates itself from GitHub Releases, and a version line in
the web client that says when a newer release exists.

**Architecture:** sqlite becomes a production database (its own migration set bound to `SqliteAppDbContext`, start-up
migrating with a snapshot first, write-ahead logging, busy waits as 409 clashes). The tray is a thin Windows Forms shell over
`Tray.Rules`, a plain `net8.0` library holding every rule (names, settings file, port, the server's environment, backups,
reset, restarts, update state) so the rules are tested on Linux in `Budgeting.sln`. The server is `src/Api` published for
`win-x64`; the tray starts it as a child process and stops it by closing its standard input. Velopack packs both and updates
from GitHub Releases; CI's new Windows job builds, smoke-tests and, on a release tag, publishes.

**Tech stack:** ASP.NET Core 8, EF Core 8 (Npgsql and Sqlite providers), Microsoft.Data.Sqlite, Windows Forms
(`net8.0-windows`), Velopack (`Velopack` package, `vpk` CLI), GitHub Actions `windows-latest`, React + TypeScript + TanStack
Query + Vitest.

**Spec:** `docs/SPEC.md` 4.33 (sqlite), 4.34 (the Windows app), 4.35 (packaging, releases, updates), 4.36 (update
available), 4.37 (order), approved by the owner 17 December 2026. 4.34 "Bank feed" names the one release blocker that is not
code.

## Global constraints

- "Dosh" never appears in a code identifier. Names people see come from `APP_NAME`. The names that locate an install or its
  data are the constants in 4.34 "Fixed identities", copied exactly: package id `Dosh`, data folder
  `%LOCALAPPDATA%\DoshData`, Run entry `Dosh`, mutex `Global\Dosh-<SID>`, backup prefix
  `Dosh-backup-`.
- Backslashes in C# string literals (`Global\\Dosh-`, Windows paths) are written through a script, never the edit
  tools (AGENTS.md); check the file for raw characters after writing.
- Nothing in the repo reaches GitHub's API, openfeed or YNAB. GitHub requests go through one handler factory that `TestHost`
  replaces with a stub; `TestHost` removes the update-check service.
- No real financial data, bank files, tokens or personal names in the repo; test data is synthetic. Grep every commit's added
  lines for personal names before it is pushed.
- Logs carry ids, counts, type names and fixed words only. A start-up refusal is a fixed Error event naming the setting,
  written before the throw. The Windows start-up line writes the data directory relative to `%LOCALAPPDATA%`.
- Every new setting (`INSTALL_KIND`, `UPDATE_CHECK`, `UPDATE_REPOSITORY`, `STOP_WHEN_STDIN_CLOSES`,
  `AUTH_RESET_OUTCOME_FILE`, `TRUSTED_PROXIES=none`) is read once at start-up; a value outside its listed words stops start-up.
- Australian English in UI text, tray text and docs. Tray words are exactly the spec's.
- Build: `dotnet build Budgeting.sln` (warnings are errors). Tests: `dotnet test Budgeting.sln --no-build` with a
  `--filter` selector while iterating; never two dotnet commands at once in one tree. Web: in `src/web`, `npm ci`,
  `npm run build` (delete `node_modules/.tmp` first before handing over), `npm run lint`, `npm test`. Tray: `dotnet build
  Tray.sln` (Windows only; this machine is Windows, so agents build it locally).
- After any entity change from S1 on: two migrations of the same name, one per provider (with two context types every `dotnet
  ef` command names its `--context`):
  `dotnet ef migrations add <Name> --project src/Api --context AppDbContext --output-dir Data/Migrations` and
  `dotnet ef migrations add <Name> --project src/Api --context SqliteAppDbContext --output-dir Data/Migrations/Sqlite -- --DB_PROVIDER sqlite`.
  No package in this plan is expected to change an entity.
- Delete `.devdata/dev.db` after S1 lands: a development file made before 4.33 is refused, never upgraded.

## Order and dependencies

| Part | Depends on | Runs beside |
|---|---|---|
| S0. Proof: migration binding and `BEGIN IMMEDIATE` (spike) | none | U1, P0 |
| S1. Sqlite migrations, test template, start-up | S0 | U1, U2 |
| S2. Snapshot on sqlite (shared decisions) | S1 | U2 |
| S3. Write-ahead logging, clean stop, busy as 409 | S2 | |
| S4. Keys on Windows, `TRUSTED_PROXIES=none` | S1 | S2 or S3 |
| U1. Mock-up of the update line (owner approves) | none | S0 |
| U2. Update available, server and web | U1 approved | S1 to S3 |
| T1. `Tray.Rules` and its tests | S3 | |
| T2. Server: stdin stop, reset outcome, start-up line, host filtering | S3, U2 | T1 |
| T3. `src/Tray` wiring | T1, T2 | |
| P0. Velopack facts (spike) | none (its answers feed T3) | S0 |
| P1. Version shape for test builds | none | anything |
| P2. Windows CI job and smoke test | T3, P1 | |
| P3. Packing, updates in the tray, releases and test builds | P0, P2 | |
| D. Docs, AGENTS rules, SPEC corrections (coordinator) | each part as it lands | |

S4 and P1 are small; they may be one agent each or folded into the next agent's brief by the coordinator.

**Deviation from 4.37, settled here:** 4.37 lists `INSTALL_KIND` under T, but U2 reads it for the version answer and runs
first. U2 introduces `INSTALL_KIND`; T2 only uses it. D corrects 4.37's wording in the same commit as U2's merge.

CI runs on the pull request to main when 1.0.0 ships (P2's Windows job joins it). Open that pull request only when the batch
is complete; each push restarts its run. Two earlier runs are rehearsals, not that pull request: after S3 merges, the
coordinator opens a draft pull request from a throwaway copy of `windows-app` so Linux sqlite and Postgres run the new
start-up once, then closes it and deletes the branch; P2 does the same for the Windows job.

---

## Part S0: prove the migration binding and `BEGIN IMMEDIATE` (spike, nothing kept unless it passes)

**Question:** can one assembly hold two migration sets, the Postgres one bound to `AppDbContext` and a sqlite one bound to a
subclass `SqliteAppDbContext`, with EF Core 8 finding and applying each only for its own context, and the `dotnet ef`
tooling working for both through `Program`'s host? And does Microsoft.Data.Sqlite begin EF Core's transactions with
`BEGIN IMMEDIATE`?

**Files (kept only if it passes, and then they become S1's starting point):**
- Modify `src/Api/Data/AppDbContext.cs`: unseal the class; add
  `protected AppDbContext(DbContextOptions options, CurrentBudget? currentBudget) : base(options) => _currentBudget = currentBudget;`
  (keep both public constructors, which now delegate to it).
- Create `src/Api/Data/SqliteAppDbContext.cs`:

```csharp
namespace Budgeting.Api.Data;

/// <summary>
/// The context type on sqlite (docs/SPEC.md 4.33): the same sets and configuration as <see cref="AppDbContext"/>, bound to
/// its own migration set in Data/Migrations/Sqlite. Every feature injects <see cref="AppDbContext"/>.
/// </summary>
public sealed class SqliteAppDbContext : AppDbContext
{
    public SqliteAppDbContext(DbContextOptions<SqliteAppDbContext> options, CurrentBudget currentBudget)
        : base(options, currentBudget) { }

    /// <summary>For design-time tools and model tests only.</summary>
    public SqliteAppDbContext(DbContextOptions<SqliteAppDbContext> options) : base(options, null) { }
}
```

- Modify `src/Api/Program.cs`: register by provider:

```csharp
if (DatabaseSetup.IsSqlite(builder.Configuration))
    builder.Services.AddDbContext<AppDbContext, SqliteAppDbContext>((sp, options) =>
        DatabaseSetup.Configure(options, sp.GetRequiredService<IConfiguration>()));
else
    builder.Services.AddDbContext<AppDbContext>((sp, options) =>
        DatabaseSetup.Configure(options, sp.GetRequiredService<IConfiguration>()));
```

  (`DatabaseSetup.IsSqlite(IConfiguration)` reads `DB_PROVIDER` the way `Configure` does now; `Configure` calls it.) This is
  the one edit to `Program.cs` the plan makes; AGENTS.md's "a feature never edits Program.cs" is about features, and D notes
  this in the SPEC's ownership table.

- [ ] Add the sqlite migration: `dotnet tool restore`, then the sqlite command from Global constraints with the name
  `SqliteInitial`. Expect a migration creating every table and a `SqliteAppDbContextModelSnapshot` in
  `Data/Migrations/Sqlite`.
- [ ] Check, in a scratch test file (not committed unless kept for S1): an `AppDbContext` on Npgsql options lists only the
  Postgres migrations (`db.Database.GetMigrations()`); a `SqliteAppDbContext` on sqlite options lists only `SqliteInitial`;
  `MigrateAsync` on an in-memory sqlite connection succeeds and creates `__EFMigrationsHistory`; `dotnet ef migrations list
  --project src/Api --context AppDbContext` (Postgres) still lists the Postgres set and builds without connecting where it
  did before. Expected and not a failure of the binding: without `--context` the tooling says there is more than one
  context; and if it cannot choose a constructor of `SqliteAppDbContext` (it is not registered on Postgres), mark the
  two-argument constructor `[ActivatorUtilitiesConstructor]` and run again.
- [ ] Check `BEGIN IMMEDIATE`: on a temporary file database, a `DbCommandInterceptor` cannot see transaction starts, so
  instead open two connections; in connection A begin an EF transaction (`db.Database.BeginTransactionAsync()`) and do no
  write; from connection B with `Default Timeout=1` attempt a write and expect `SqliteException` with `SqliteErrorCode` 5
  (busy). A deferred `BEGIN` would let B write. If B writes, the answer is no: add a `DbTransactionInterceptor`
  (`TransactionStarting`) that issues `BEGIN IMMEDIATE` and report it.
- [ ] Report to the coordinator: pass or fail for each question, with the commands run and their output. **On a failure of
  the binding, stop.** The coordinator then chooses between a separate migrations assembly and a design-time factory and
  amends 4.33 before S1 starts.

**Done when:** both answers are known and written down in the report; nothing merges from S0 unless both pass, and then the
three files above merge as the first commit of S1's branch.

---

## Part S1: sqlite migrations, the test template, start-up migrating

**Files:**
- From S0: `AppDbContext.cs`, `SqliteAppDbContext.cs`, `Program.cs`, `Data/Migrations/Sqlite/*`.
- Modify `src/Api/Data/AppDbContext.cs` (`DatabaseSetup.InitialiseAsync`: migrate on sqlite; refuse a development file).
- Create `src/Api/Data/SqliteFile.cs` (the pragmas and raw commands on sqlite live here only; S3 adds to it).
- Modify `tests/Api.Tests/TestHost.cs` (registration and the template), create `tests/Api.Tests/SqliteTestDatabases.cs`.
- Modify every test helper that builds a context itself: find them with
  `grep -rn "new AppDbContext(\|DbContextOptions<AppDbContext>" tests/` (`InviteKit` is one).
- Modify `tests/Api.Tests/MigrationTests.cs`, `tests/Api.Tests/Budgets/BudgetFilterSourceTests.cs` (allow the command API,
  `CreateCommand`, `ExecuteNonQuery`, `ExecuteScalar`, in `Data/SqliteFile.cs` only, as it allows `DatabaseSnapshot.cs` for
  Npgsql), the startup summary tests if they assert `DatabaseSnapshot.NeverOnSqlite`.
- Tests: `tests/Api.Tests/Data/SqliteStartupTests.cs`.

**Interfaces (produced):**
- `static bool DatabaseSetup.IsSqlite(IConfiguration config)`.
- `static class SqliteFile` (internal to `Budgeting.Api.Data`):
  - `static Task<bool> HasTablesWithoutHistoryAsync(DbConnection connection, CancellationToken ct)`: true when
    `sqlite_master` holds a table other than `sqlite_sequence` and `__EFMigrationsHistory` is absent.
  - `static bool IsInMemory(string connectionString)`: `Data Source=:memory:` or `Mode=Memory`.
- Event `AppEvents.SqliteMadeByDevelopmentBuild` (Error, fixed words from 4.33: "This sqlite database was made by a
  development build and cannot be upgraded. Move it aside and start again.").
- `SqliteTestDatabases.CopyTemplateInto(SqliteConnection target)`: migrates a static in-memory template once per test run
  (`SemaphoreSlim`-guarded lazy), then `template.BackupDatabase(target)` under the same lock.
- `TestHost` on sqlite sets `DB_PROVIDER=sqlite` in its settings (so code that branches on the provider sees the truth), and
  gains a file mode: `TestHost.OnSqliteFile(string path)` (a static factory) runs the real start-up against that file with
  the app's own registration and keeps every removal and stub the default host has (`NoOpenfeedFactory`, the schedules, and
  from U2 `NoGitHubFactory` and `UpdateCheck`). Every real-file test in this plan (S1, S2, S3, T2) uses it; no test builds a
  host of its own.

- [ ] **Write failing tests first** (`SqliteStartupTests`, each building its own host or context, never the shared one):
  - start-up on an empty temporary sqlite file applies every sqlite migration (`GetAppliedMigrationsAsync` equals
    `GetMigrations`) and leaves `__EFMigrationsHistory`;
  - a second start on that file applies nothing and changes nothing (compare the file's bytes after a checkpoint, or the
    schema text from `sqlite_master`);
  - a file built with `EnsureCreatedAsync` (the development shape) stops start-up with the fixed event and is left
    byte-for-byte unchanged;
  - a source guard: `EnsureCreated` appears nowhere in `src/Api` (extend `BudgetFilterSourceTests` or add one beside it).
  - `MigrationTests`: add `The_sqlite_migrations_match_the_current_model` mirroring the Postgres test with a
    `SqliteAppDbContext` on sqlite options, and `Each_sqlite_migration_applies_to_a_file_holding_every_entity`: apply the
    migrations one at a time to a temporary file, and before each one after the first insert one row of every budget-data
    entity that exists at that point. With one migration that loop has no second step, so the same test also applies every
    migration, inserts one row of every entity through the model, and reads each back: the inserter is proven now and runs
    between real steps from the second migration on.
  - `SqliteInitial` builds the same schema as `EnsureCreatedAsync` did: compare the tables, columns (name, type, null),
    indexes (name, columns, unique, filter) and foreign keys read from `pragma_table_info`, `pragma_index_list` and
    `pragma_foreign_key_list` on two in-memory databases, ignoring `__EFMigrationsHistory`. It stays until the second sqlite
    migration lands (from then on the model, not `EnsureCreated`, is the reference), and D removes it then.
  - The test host: a test that the host's context is a `SqliteAppDbContext` on sqlite and an `AppDbContext` on Postgres
    (branch on `TEST_POSTGRES`), and that start-up applied nothing (the template was already migrated).
- [ ] Watch them fail; then implement:
  - `InitialiseAsync`: remove the `EnsureCreatedAsync` branch; on sqlite, before anything else, refuse a development file;
    then the same `applied`/`pending`/`MigrateAsync` path as Postgres. Until S2, the sqlite path passes `snapshotOn: false`
    to the snapshot step and the start-up line says `never`, exactly as now.
  - `TestHost`: on sqlite, `services.RemoveAll<AppDbContext>()`, `RemoveAll<DbContextOptions<AppDbContext>>()`,
    `RemoveAll<DbContextOptions<SqliteAppDbContext>>()`, then `AddDbContext<AppDbContext, SqliteAppDbContext>(...)` with the
    same `UseSqlite(_connection).AddInterceptors(Interceptors)` and `ContextOptions`; call
    `SqliteTestDatabases.CopyTemplateInto(_connection)` after opening it. Postgres is unchanged.
  - Helpers that build a context: resolve `DbContextOptions<SqliteAppDbContext>` and construct `SqliteAppDbContext` on
    sqlite; `AppDbContext` on Postgres.
- [ ] Run the whole API suite on sqlite once; it must be as green as before (3566 passed, 61 skipped at bc790d3) with the
  new tests added. Time it against the last run and say in the report how it changed.
- [ ] Prove by removal: the development-file refusal; the template copy (remove it: start-up then migrates in every host and
  the "applied nothing" test fails).
- [ ] Commit: `Sqlite: its own migration set, start-up migrates, tests run on the shipped schema (SPEC 4.33)`.

**Done when:** sqlite starts by migrating, every test runs on the migrated schema, and both providers' snapshots are checked
against the model.

---

## Part S2: the snapshot before a migration, on sqlite

**Files:**
- Modify `src/Api/Data/DatabaseSnapshot.cs`: move the decisions onto a provider-neutral record; Postgres keeps its comment
  note and its raw SQL.
- Create `src/Api/Data/SqliteSnapshot.cs` (copies, names, renames, deletes on sqlite).
- Modify `DatabaseSetup.InitialiseAsync` to call the sqlite snapshot.
- Tests: move the decision tests in `tests/Api.Tests/Data/` to the neutral record; create `SqliteSnapshotTests.cs`.

**Interfaces (produced):**
- `sealed record SnapshotCopy(string Name, DateTimeOffset Stamp, int Applied, string? LastMigration, SnapshotState State)`
  with `enum SnapshotState { Pending, Good, Unknown }`; `DatabaseSnapshot.ToReuse(IReadOnlyList<SnapshotCopy>, DateTimeOffset
  now)` and `DatabaseSnapshot.Settle(IReadOnlyList<SnapshotCopy>, string? taken)` returning what to mark good and what to
  delete. Postgres reads its notes into `SnapshotCopy`; sqlite reads file names into it.
- `static class SqliteSnapshot`:
  - `static string NameFor(string fileStem, DateTimeOffset stampUtc, int applied, SnapshotState state)` →
    `<stem>_snap_<yyyyMMddHHmmss>_<applied>_<pending|good>.db`;
  - `static string PartialNameFor(string fileStem, DateTimeOffset stampUtc)` → `<stem>_snap_<yyyyMMddHHmmss>.partial`;
  - `static SnapshotCopy? Read(string fileName, string fileStem)`: null for a name not of the judged shape (never judged),
    `State = Unknown` for one of the shape whose parts do not parse;
  - `static bool IsLeftoverPartial(string fileName, string fileStem)`;
  - `Task<string?> BeforeMigrateAsync(...)` and `Task SettleAsync(string? taken)` with the same meaning as Postgres's.
- The copy goes through `SqliteConnection.BackupDatabase` into a destination connection opened with `Pooling=False`, closed
  before `File.Move` to the pending name.

- [ ] **Write failing tests first:**
  - The neutral decisions: every existing Postgres decision test, now on `SnapshotCopy`, passes unchanged in meaning (reuse a
    pending copy within 24 hours, fewest applied then oldest; settle marks pending good, keeps the taken copy, fills good to
    two by most applied, tie to newer; an Unknown copy is never reused or deleted).
  - Names: `NameFor`/`Read` round-trip; a name of the shape with a bad stamp or applied count reads Unknown; names of other
    shapes (another stem, `.db-wal`, a `.partial`) read null.
  - On real temporary files: a start with migrations pending on a file with some applied takes a pending copy in
    `snapshots\` beside it before migrating, then marks it good; a leftover `.partial` of the shape is deleted at start and
    never judged; a copy whose rename fails (a directory created by the test at the target name, which fails on every system)
    logs a Warning and start-up goes on; a copy that cannot be taken (make `snapshots` a file, not a folder) stops start-up with the fixed Error event
    naming the type and `DB_SNAPSHOT=off`; `DB_SNAPSHOT=off` takes none; an in-memory data source never takes one.
  - Start-up summary: `Snapshot=on` or `off` on a sqlite file, as on Postgres.
- [ ] Watch them fail; implement; run the `Data` and `Logging` tests, then the whole API suite once.
- [ ] Prove by removal: the `.partial`-then-rename order (copy straight to the pending name and a test that a cut-short copy
  is never reused must fail: simulate by leaving a truncated file of the pending shape and check it is reused, which is why
  the partial exists; the test asserts only partials are ever left by an interrupted copy); the Unknown-never-deleted rule;
  `Pooling=False` (assert the destination file can be renamed immediately after the copy; with pooling on it cannot on
  Windows, so this test is Windows-only: its class name ends `WindowsOnlyTests`, it skips elsewhere, P2's job runs it, and
  this proof runs on this machine and is named in the report).
- [ ] Add to 4.33 in the same commit: "An in-memory data source never takes a snapshot." (the plan's decision; the stop's
  rule already says the same for itself).
- [ ] Commit: `Sqlite: snapshot before a migration, one set of decisions for both providers (SPEC 4.33, 6.2)`.

---

## Part S3: write-ahead logging, the clean stop, busy waits as 409

**Files:**
- Modify `src/Api/Data/SqliteFile.cs` (journal mode, checkpoint, pool clearing).
- Create `src/Api/Data/SqliteStop.cs`: on sqlite, a registration that hooks `IHostApplicationLifetime.ApplicationStopped`
  (raised after every hosted service has stopped, whatever order features registered them in; features register in name
  order, so `Accounts`, `Auth` and `BankFeed` services would otherwise stop after a `Data` one) and there checkpoints and
  clears pools. It is wired from the data feature's `IFeature` (an `IHostedService` whose `StartAsync` registers the
  callback), never from a second `Program.cs` edit.
- Modify `src/Api/Budget/BudgetService.cs` (`IsSerialisationClash`), the request log's problem mapping
  (`src/Api/Logging/RequestLog.cs` or wherever the 500 path maps exceptions), `src/Api/Auth/LastUsed.cs`.
- Modify `DatabaseSetup.Configure`: the sqlite connection string gets `Default Timeout=30` unless the string sets one.
- Tests: `tests/Api.Tests/Data/SqliteRealFileTests.cs` (namespace `Budgeting.Api.Tests.Data.SqliteRealFile`, so CI's last
  share picks it up and P2's Windows job can select it), `SqliteWalTests.cs`, `DatabaseBusyTests.cs`. Every test on a file
  uses `TestHost.OnSqliteFile` (S1).

**Interfaces (produced):**
- `static bool SqliteFile.JournalModeAccepted(string? answer, bool inMemory)`: `wal` for a file, `memory` for an in-memory
  source, case ignored; anything else false. Pure, so it is unit-tested directly (a command interceptor never sees
  `SqliteFile`'s own commands).
- `static Task SqliteFile.UseWriteAheadLogAsync(DbConnection connection, bool inMemory, ILogger logger, CancellationToken ct)`:
  runs `PRAGMA journal_mode=WAL` and judges the answer with `JournalModeAccepted`; a refusal is the fixed Error event
  `AppEvents.SqliteJournalModeRefused` and a throw.
- `static void SqliteFile.CheckpointAndRelease(string connectionString)`: `PRAGMA wal_checkpoint(TRUNCATE)` on a fresh
  connection, then `SqliteConnection.ClearAllPools()`; does nothing for an in-memory source.
- `static bool BudgetService.IsSerialisationClash(Exception e)` also true when any exception in the chain is a
  `SqliteException` with `SqliteErrorCode` 5 or 6.
- Problem code `database_busy`, status 409, detail "Another change is being saved. Try again in a moment.": listed in SPEC
  4.33 beside "any path"; the web client does not branch on it, it shows `detail` as every refusal does.
- `LastUsed.WriteTodayAsync` on sqlite: its own scope (so its own `AppDbContext` on the same registration, which on the test
  host is the same shared connection) with `db.Database.SetCommandTimeout(1)` before its update. Never a context built from a
  connection string of its own: on the test host that would open a different, empty in-memory database. Microsoft.Data.Sqlite
  retries a busy statement until the command timeout [Likely; the test below proves it].

- [ ] **Write failing tests first:**
  - `JournalModeAccepted`: `wal` and `WAL` for a file true, `memory` for a file false, `memory` in memory true, `delete`,
    `truncate`, null false.
  - `SqliteWalTests`: a file made beforehand in rollback-journal mode (the test sets `PRAGMA journal_mode=DELETE` on it, since
    EF Core may already make new files in WAL) answers `wal` after start-up; the in-memory test host answers `memory` and
    starts. After the host stops gracefully on a file, `budget.db-wal` is absent or zero bytes, and this holds with a test
    hosted service registered after the data feature that writes a row in its own `StopAsync` (the late writer every
    real install has in the bank feed schedule). The restore procedure: write rows, hold a second connection so the `-wal`
    keeps unwritten pages, copy an older copy of the file, then delete `-wal` and `-shm`, copy the older file over, start, and
    read exactly the older copy's rows.
  - `SqliteRealFileTests` (real temporary files, each test its own file, connection strings with a short `Default
    Timeout` of their own): two connections writing at once both land, one after the other; a write held open past the
    timeout makes a register save (`POST` a transaction through a test host on that file) answer 409 `database_busy` with the
    exact words, never 500; a read during a held write returns at once.
  - `DatabaseBusyTests`: `IsSerialisationClash` is true for a bare `SqliteException` 5, a 6, and each wrapped by
    `DbUpdateException` inside another exception; false for code 19 (constraint).
  - `LastUsed` (file host): with a write held on the file, a signed-in read still answers 200 within three seconds and
    `LastUsedOn` is unchanged; with no write held, `LastUsedOn` moves (so the write is not silently going elsewhere); the
    request's own context keeps its 30-second timeout.
- [ ] Watch them fail; implement: call `UseWriteAheadLogAsync` in `InitialiseAsync` before migrating on sqlite; wire
  `SqliteStop`; add the sqlite codes to the clash check and the global mapping; change `LastUsed`.
- [ ] Run the whole API suite on sqlite once, then `SqliteRealFile` five times in a row (`--filter
  "FullyQualifiedName~SqliteRealFile"`); any flake is a finding.
- [ ] Prove by removal: the sqlite codes in the clash check (the 409 test fails with 500); the stop's checkpoint (the empty
  `-wal` test fails); moving the checkpoint into an ordinary `StopAsync` (the late-writer test fails); the `memory`
  acceptance (the whole suite fails to start); `LastUsed`'s own scope (the "moves" test still passes and the held-write test
  fails).
- [ ] Commit: `Sqlite: write-ahead logging, a clean stop, and busy waits as 409 database_busy (SPEC 4.33)`.

---

## Part S4: keys on Windows, and `TRUSTED_PROXIES=none`

**Files:** `src/Api/Auth/DataProtectionSetup.cs` (or wherever keys are configured; find `PersistKeysToFileSystem`),
`src/Api/Auth/AuthSettings.cs`, `src/Api/Auth/ForwardedHeadersSetup.cs`; tests in `tests/Api.Tests/Auth/`.

**Interfaces:** `TRUSTED_PROXIES=none` (exact word, case ignored) means an empty known-networks and known-proxies list with
forwarded headers switched off entirely (`ForwardedHeaders.None`), which is distinct from the `,` refusal (AGENTS.md: an
empty trust list makes the framework believe every address, so `none` must not produce an empty list with headers on).

- [ ] **Write failing tests first:** with `TRUSTED_PROXIES=none`, a request from 127.0.0.1 carrying `X-Forwarded-For:
  203.0.113.9` is throttled as 127.0.0.1 (exhaust the sign-in throttle from 127.0.0.1 with different forwarded addresses
  and see the next one refused); `X-Forwarded-Proto: https` does not make the request HTTPS; the start-up line says the
  proxies setting is `none`; `none,10.0.0.0/8` is refused at start-up. Keys: on Windows (`OperatingSystem.IsWindows()`, a
  `[SkippableFact]` or the suite's equivalent skip on Linux, in a class whose name ends `WindowsOnlyTests` so P2's job runs it)
  a key file written under `DATA_DIR` holds an
  `encryptedSecret` element, not a plain `masterKey` value.
- [ ] Implement; `ProtectKeysWithDpapi()` only when `OperatingSystem.IsWindows()`.
- [ ] Prove by removal: `none` handled as an empty list with headers on (the throttle test must fail).
- [ ] Commit: `Auth: TRUSTED_PROXIES=none, and keys protected with DPAPI on Windows (SPEC 4.33, 6)`.

---

## Part U1: mock-up of the update line (owner approval before U2)

**Files:** `mockups/` page that draws the accounts side panel's last lines (find "Version" in `mockups/`); `mockups/assets/`
script for a toggle that shows the server line and the Windows line. `dosh.css` only if a rule changes (expect none: the line
uses the version line's style).

- [ ] Draw, under "Version 1.0.0": "Update available: 1.0.1" with 1.0.1 a link; and "Update ready: 1.0.1. It installs when
  you quit Dosh or choose Restart to update in the tray." Check both at 900, 1100 and 1400 px with the panel at its narrowest
  and widest; the long Windows line wraps, never ellipsis.
- [ ] Serve from the worktree on a free port, screenshot each, send to the owner. Commit after approval.

---

## Part U2: update available, server and web

**Files:**
- Create in `src/Api/About/`: `InstallSettings.cs`, `ReleaseVersions.cs`, `LatestRelease.cs`, `GitHubHttp.cs`
  (`GitHubHttpHandlerFactory`), `UpdateCheck.cs` (the hosted service), `UpdateFile.cs` (the Windows reader).
- Modify `src/Api/About/AboutFeature.cs` (`GET /version`), `src/Api/Logging/StartupSummary.cs` (install kind, update check
  on/off), `src/Api/Logging/AppEvents.cs`.
- Modify `tests/Api.Tests/TestHost.cs` (remove `UpdateCheck`; install `NoGitHubFactory`, which throws).
- Tests: `tests/Api.Tests/About/StubGitHub.cs`, `ReleaseVersionsTests.cs`, `UpdateCheckTests.cs`, `VersionReadTests.cs`,
  `InstallSettingsTests.cs`.
- Web: `src/web/src/api/types.ts` (the version shape), `queries.ts` (`useVersion` unchanged in behaviour),
  `shell/AccountsPanel.tsx` (the line), `api/fixtures/index.ts` (`latestVersion` and `installKind` options); port U1's CSS
  lines if any. Tests beside the panel.

**Interfaces (produced):**
- `enum InstallKind { Server, Windows }`; `sealed record InstallSettings(InstallKind Kind, bool UpdateCheckOn, string
  Repository)` read once at start-up by `InstallSettings.Read(IConfiguration, ILogger)`: `INSTALL_KIND` `server` (default) or
  `windows`; `UPDATE_CHECK` `on` (default) or `off`; `UPDATE_REPOSITORY` matching `^[A-Za-z0-9-]+/[A-Za-z0-9._-]+$`
  (default `pitslug/Dosh`). Anything else stops start-up with a fixed event naming the setting.
- `static class ReleaseVersions`: `bool IsRelease(string v)` (`^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$`),
  `bool IsTest(string v)` (release shape plus `-test.<n>`), `int Compare(string a, string b)` in semantic-version order
  (pre-release below its release, numeric identifiers compared as numbers, build metadata after `+` ignored), and
  `string? Newer(string running, string? candidate)`: the candidate when it is a release or test version above `running`,
  otherwise null. `running` may be a dev version (`X.Y.Z-dev.n+sha`) or `0.0.0-dev`.
- `sealed class LatestRelease` (singleton): `(string Version, string Url)? Current`, set only by `UpdateCheck`.
- `class GitHubHttpHandlerFactory { public virtual HttpMessageHandler Create(); }`.
- `sealed class UpdateCheck : BackgroundService`: registered only when `Kind == Server && UpdateCheckOn`; loop on the thread
  pool (`Task.Run`), first timer started before `StartAsync` returns, first request one minute after start, then every 24
  hours, from the injected `TimeProvider`. Request: `GET https://api.github.com/repos/<Repository>/releases/latest`,
  `User-Agent` = the app name only, `Accept: application/vnd.github+json`, no token; the body read into a buffer of 64 KiB
  plus one byte (over that is a failure). Reads `tag_name` and `html_url` through readers that cannot throw; keeps them only
  when the tag is `v` plus a release version and the URL starts `https://github.com/`. A failure keeps the last answer and
  logs `AppEvents.UpdateCheckFailed` (Debug, the status or the exception's type name).
- `static string? UpdateFile.Read(string dataDir)`: `<dataDir>\update.json`, at most 1 KiB, `{ "version": "..." }` of the
  release or test shape; anything else null. Read on each version request when `Kind == Windows`.
- `sealed class RunningVersion { public virtual string Value => AppVersion.Current; }` (singleton): the version read takes
  the running version from it, so a test host can run as `1.0.0` (`AppVersion.Current` is `0.0.0-dev` in every local and
  test build, below every release).
- `GET /api/version` answers `record VersionView(string Version, string? Latest, string? ReleaseUrl, string InstallKind)`:
  `Latest = ReleaseVersions.Newer(runningVersion.Value, candidate)`; `ReleaseUrl` the GitHub `html_url` on a server, and
  `https://github.com/<Repository>/releases/tag/v<Latest>` on Windows when `Latest` is a release version (null for a test
  version); `InstallKind` is `server` or `windows`.
- Web: `type VersionView = { version: string; latest: string | null; releaseUrl: string | null; installKind: 'server' |
  'windows' }`.

- [ ] **Write failing tests first:**
  - `ReleaseVersionsTests`: `0.11.2-dev.3+abc1234 < 0.11.2 < 0.11.3-test.7 < 0.11.3`; `1.0.0-test.10 > 1.0.0-test.9`
    (numeric, not text); `Newer("1.0.0", "1.0.0")` is null; `Newer("1.0.1", "1.0.0")` is null; a candidate `v1.0.1`, `1.0`,
    `01.0.0` is null.
  - `UpdateCheckTests` with `StubGitHub` and a moved clock: no request before one minute; one at one minute; the next only
    after 24 hours; a draft or pre-release is never asked for (the path is `/releases/latest`); an answer over 64 KiB, a
    `tag_name` of another shape, an `html_url` on another host, a lone surrogate escape in `tag_name`, a 403 rate-limit, a
    timeout each keep the previous answer and log only the fixed event (assert the captured log holds no body text);
    `UPDATE_CHECK=off` and `INSTALL_KIND=windows` register no service (resolve `IHostedService`s and look); the request
    carries no `Authorization` and a `User-Agent` of the app name only. The `NeverRunsContext` pattern from
    `BankFeedSchedule`'s tests proves the loop runs off the synchronisation context.
  - `VersionReadTests` (the host's `RunningVersion` replaced with one answering `1.0.0`): server, a newer release held →
    `latest` and `releaseUrl`; an older one held → `latest: null`;
    Windows with `update.json` of `1.0.1` → `latest: 1.0.1` and the tag address; of `1.0.1-test.3` → `releaseUrl: null`; a
    2 KiB file, bad JSON, `"version": 5` → null; anonymous → 401 as before.
  - `InstallSettingsTests`: each setting's bad value stops start-up with its fixed event.
  - Web (`AccountsPanel` tests): no line when `latest` is null; the server words with a link to `releaseUrl` opening in a new
    tab (`target="_blank"`, `rel="noreferrer"`); the Windows words, with a link only when `releaseUrl` is not null; the
    fixtures answer `latest: null` by default; the new fixture words join `MARKERS` in `scripts/check-no-fixtures.mjs`.
  - `TestHost`: no `UpdateCheck` among the default host's `IHostedService`s, even with `INSTALL_KIND=server` and
    `UPDATE_CHECK=on`.
- [ ] Watch them fail; implement; run the `About` tests, the whole API suite once, and the web build, lint and tests.
- [ ] Prove by removal: the 64 KiB bound; the host check on `html_url`; `Newer`'s "above running" rule; `TestHost`'s removal
  of the service (the `IHostedService` test fails).
- [ ] Try it in fixtures mode with `latestVersion` set, from the worktree on a free port; screenshot both lines; stop the
  server.
- [ ] Commit: `Update available: a daily release check on a server, update.json on Windows, and the line under the version
  (SPEC 4.36)`.

---

## Part T1: `Tray.Rules` and its tests

**Files:**
- Create `src/Tray.Rules/Tray.Rules.csproj` (`net8.0`, references `Microsoft.Data.Sqlite` only), and in it
  `InstallIds.cs`, `DesktopSettings.cs`, `Ports.cs`, `ServerEnvironment.cs`, `Backups.cs`, `ResetRequest.cs`,
  `RestartLimiter.cs`, `UpdateState.cs`, `LogFiles.cs`, `TrayWords.cs`, `ServerLaunch.cs`, `Leftovers.cs`.
- Create `tests/Tray.Rules.Tests/Tray.Rules.Tests.csproj` and one test file per class.
- Add both projects to `Budgeting.sln` (`dotnet sln add`). CI's shares: the new test project runs in every .NET job; check
  `.github/scripts/test-filter.sh` handles a second test assembly, and say so in the report.

**Interfaces (produced, namespace `Budgeting.Tray.Rules`):**
- `static class InstallIds`: `const string PackageId = "Dosh"`, `DataFolderName = "DoshData"`,
  `RunEntryName = "Dosh"`, `BackupPrefix = "Dosh-backup-"`; `static string MutexName(string sid)` →
  `Global\Dosh-<sid>`; `static string QuitEventName(string sid)` → `Local\Dosh-quit-<sid>` (SPEC
  4.35, the uninstall's request to quit); `static string DataFolder(string localAppData)`.
- `sealed record DesktopSettings(int? Port, string? BackupFolder, string? InstallId, DateTimeOffset? LastBackupAt, bool
  LastBackupFailed, bool FirstStartDone)` and `static class DesktopSettingsFile { static DesktopSettings
  Read(string path); static void Write(string path, DesktopSettings value); static string NewInstallId(); }`: written to
  `<path>.tmp` then `File.Move(..., overwrite: true)`; on read, a port outside 1024 to 65535, a backup folder that is not
  `Path.IsPathFullyQualified`, an id not `^[0-9a-f]{8}$`, or unreadable JSON reads as that field missing (the whole file
  missing when it does not parse).
- `static class Ports { const int First = 47815, Last = 47835; static int? FirstFree(Func<int, bool> isFree); static int?
  NextFree(int current, Func<int, bool> isFree); }` (`NextFree` wraps within the range and never returns `current`).
- `static class ServerEnvironment { static IReadOnlyDictionary<string, string> For(string dataFolder, int port,
  Func<string, string?> windowsVariable, ResetPaths? reset); }` where `sealed record ResetPaths(string RequestFile, string
  OutcomeFile)`: exactly `SystemRoot`, `windir`, `TEMP`, `TMP`, `USERPROFILE`, `LOCALAPPDATA` (those that exist) plus
  4.34's list (`DB_PROVIDER`, `DB_SQLITE`, `DATA_DIR`, `ASPNETCORE_URLS`, `AllowedHosts`, `TRUSTED_PROXIES`,
  `INSTALL_KIND`, `STOP_WHEN_STDIN_CLOSES`, and the two reset settings only when `reset` is given).
- `static class Backups`: `static string FileName(string installId, DateTime localNow)` →
  `Dosh-backup-<id>-<yyyyMMdd-HHmmss>.db`; `static bool IsDue(DateTimeOffset? last, DateTimeOffset now)` (more
  than 24 hours, or never); `static IReadOnlyList<string> ToDelete(IEnumerable<string> fileNames, string installId)` (of
  exactly this install's shape, all but the newest 14 by the name's stamp; nothing else); `static IReadOnlyList<string>
  PartialsToDelete(IEnumerable<string> fileNames, string installId)`; `static void Copy(string databasePath, string
  destinationPath)`: source `Mode=ReadOnly`, destination `Pooling=False`, `BackupDatabase`, both closed, then the `.partial`
  renamed.
- `sealed record ResetRequest(string Username, string Password)` with `static string? Refusal(string user, string password,
  string again)` (the dialog's words for empty, a line break, two that differ) and `string FileText(string nonceHex)`
  (three lines; the nonce 32 lowercase hex); `static string ResetRequest.NewNonce()`; `static string OutcomeWords(string?
  outcome, string username)` with 4.34's three answers.
- `sealed class RestartLimiter(TimeProvider time) { bool TryRestart(); }`: at most three in any five minutes.
- `static class UpdateState { static void WriteReady(string configDir, string version); static void Clear(string
  configDir); static bool IsTestBuild(string version); }`: `update.json` written atomically as `{ "version": "X.Y.Z" }`;
  `IsTestBuild` is true for `X.Y.Z-test.<n>` (the same shape as `ReleaseVersions.IsTest` in `src/Api`; T1's tests use the same
  cases as U2's, listed in both test files), and decides `prerelease:` for the update source (P3).
- `static class ServerLaunch { static ProcessStartInfo StartInfo(string serverExe, IReadOnlyDictionary<string, string>
  environment); }`: `UseShellExecute = false`, standard input, output and error redirected, no window, and
  `Environment.Clear()` before the dictionary is copied in. The tray and the smoke test (P2) both start the server only
  through it.
- `static class Leftovers { static IReadOnlyList<string> ToDelete(string configDir); }`: `reset.txt` and `reset-outcome.txt`
  in `configDir` when present, nothing else; the tray deletes them at its own start.
- `static class LogFiles { static string ServerLog(DateTime localDay); static string TrayLog(DateTime localDay); static
  IReadOnlyList<string> ToDelete(IEnumerable<string> fileNames, DateTime today); }` (older than 14 days, only the two
  shapes).
- `static class TrayWords`: every sentence the tray shows, copied verbatim from 4.34 and 4.35, with `{0}` for the port,
  name or version (`PortTaken`, `Upgrading`, `UpgradingQuit`, `Stopped`, `BackupAsk`, `BackupNotSet`, `LastBackupFailed`,
  `UpdateReady`, `ResetDone`, `ResetUnknownUser`, `ResetFailed`, and the menu labels). Display name is passed in, never a
  constant.

- [ ] **Write failing tests first:** one test per rule above, with exact strings and the boundaries: port 1023 and 65536
  read as missing; `FirstFree` skips taken ports and returns null when all 21 are taken; `NextFree` wraps from 47835; the
  environment holds nothing from a stub `windowsVariable` that also answers `ASPNETCORE_URLS`, `Kestrel__Endpoints__X__Url`
  and `DB_PASSWORD_FILE`; `ServerLaunch.StartInfo` holds exactly the dictionary's variables even when the test process's own
  environment has `ASPNETCORE_URLS` set; `Leftovers.ToDelete` names both reset files and leaves `desktop.json` and the key
  files; `DB_SQLITE` is `Data Source=<data>\budget.db`; backup retention keeps 14 of this id and touches
  another id's 20 and an unrelated `notes.db`; a `.partial` of another id is kept; `Copy` on a database with a write held by
  another connection succeeds and the copy opens with the same rows; the copy's destination can be renamed at once;
  `RestartLimiter` refuses the fourth within five minutes and allows it after; the settings file survives a write killed
  between the temporary file and the move (the old file still reads); `TrayWords` holds 4.34's sentences exactly (one test
  fills each sentence's `{0}` with the spec's own placeholder (`<n>`, `<name>`, `1.0.1`) and the display name with "Dosh",
  then finds it in `docs/SPEC.md`, so a spec change fails it until the words follow).
- [ ] Watch them fail; implement; `dotnet test tests/Tray.Rules.Tests`.
- [ ] Prove by removal: `ServerLaunch`'s `Environment.Clear()` (the inherited-variable test fails); retention's install-id
  check; the `.partial` rename.
- [ ] Commit: `Tray rules: names, settings, ports, the server's environment, backups, reset, restarts (SPEC 4.34)`.

---

## Part T2: server changes for the tray

**Files:** `src/Api/Infrastructure/StdinStop.cs` (new), `src/Api/Auth/RecoveryFile.cs`, `src/Api/Logging/StartupSummary.cs`,
`AppEvents.cs`; tests in `tests/Api.Tests/Infrastructure/` and `tests/Api.Tests/Auth/`.

**Interfaces (produced):**
- `STOP_WHEN_STDIN_CLOSES` (`true`/`false`, default `false`): when true, `StdinStop : BackgroundService` reads
  `Console.OpenStandardInput()` (a `Func<Stream>` in its constructor so tests pass a pipe) on the thread pool until end of
  stream, then calls `IHostApplicationLifetime.StopApplication()`. A graceful stop runs S3's checkpoint.
- `AUTH_RESET_OUTCOME_FILE`: when set, `RecoveryFile` writes one word, `applied`, `unknown_user`, `invalid`, `missing` or
  `already_applied`, for its outcome (`NotSet` writes nothing), atomically, and logs nothing new. Words map from the existing
  outcomes one to one.
- The start-up line on Windows (`OperatingSystem.IsWindows()` and the data directory under `%LOCALAPPDATA%`): the data
  directory as `%LOCALAPPDATA%\...`; elsewhere unchanged.

- [ ] **Write failing tests first:** a host with `STOP_WHEN_STDIN_CLOSES=true` and a pipe stops when the pipe's writer is
  disposed, and its `-wal` is empty afterwards (temporary file); with `false` nothing reads stdin; a bad value stops start-up.
  Each recovery outcome writes its word to the outcome file; with the setting unset nothing is written. The start-up line test
  with a stubbed `LOCALAPPDATA`. Host filtering: with `AllowedHosts=127.0.0.1;localhost`, `Host: evil.example` is refused
  (400) even with `X-Forwarded-Host: localhost` and `TRUSTED_PROXIES=none`; `Host: 127.0.0.1:47815` is served.
- [ ] Watch them fail; implement; run the API suite once.
- [ ] Prove by removal: the stdin stop (the host never stops); the outcome file write.
- [ ] Commit: `Server: stop when standard input closes, reset outcome file, Windows start-up line (SPEC 4.34)`.

---

## Part T3: the tray program

**Files:**
- Create `src/Tray/Tray.csproj` (`net8.0-windows`, `<UseWindowsForms>true</UseWindowsForms>`, `<OutputType>WinExe</OutputType>`,
  references `Tray.Rules`), `Tray.sln` at the root holding `src/Tray`, `src/Tray.Rules`, `tests/Tray.Rules.Tests`.
- In `src/Tray/`: `Program.cs` (single instance, arguments), `TrayApp.cs` (`ApplicationContext`: icon, menu, timers),
  `ServerProcess.cs` (start, health wait, restart, stop), `BackupRunner.cs`, `ResetDialog.cs`, `PortDialog.cs`,
  `StartAtSignIn.cs` (the Run entry under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`), `TrayLog.cs`.
  (Since 18 December 2026 the behaviour these files had is `TrayCore` in `src/Tray.Rules`, behind the ports in
  `TrayPorts.cs`, tested in `tests/Tray.Rules.Tests`; `TrayApp.cs` draws its menu and supplies the Windows ports.)
- The server's publish is found at `<install folder>\server\` (P3 lays it out that way). For local runs `--server <path>`
  names it, and then `--data <folder>` is required (the tray refuses to start without it), so a hand check never touches the
  real `%LOCALAPPDATA%\DoshData`.
- Published self-contained for `win-x64` like the server, so a PC without .NET runs it, unless P0 shows that `vpk pack
  --framework` installs the desktop runtime reliably; the coordinator chooses from P0's answer and records it in 4.35.

**Behaviour (each line is 4.34's; the rules come from `Tray.Rules`):**
- Mutex `InstallIds.MutexName(sid)` with a `MutexSecurity` granting only the current user; a second start opens the browser
  at the stored port and exits.
- An `EventWaitHandle` named `InstallIds.QuitEventName(sid)` (auto-reset, created by the tray); when it is signalled the tray
  quits exactly as Quit does (P3's uninstall hook signals it).
- Creates the data folder and `config\` before the first server start; reads `desktop.json`; makes the install id on first
  start; deletes what `Leftovers.ToDelete` names.
- Chooses the port (`Ports.FirstFree`, checked with a `TcpListener` on 127.0.0.1) on first start; later the stored one; taken
  → the port dialog (Retry, Use another port, Open logs folder).
- Starts the server with `ServerLaunch.StartInfo(exe, ServerEnvironment.For(...))`, standard input
  redirected and held, output appended to `logs\server-<day>.log`. Waits on `/api/health`; after 30 s says Upgrading…; never
  kills a server that is still starting. Restart on exit through `RestartLimiter`; then the stopped state with Start again.
- `--at-sign-in` never opens the browser; other starts open it once health answers (`Process.Start` with
  `UseShellExecute = true` on `http://127.0.0.1:<port>/`).
- Quit, sign-out and shutdown (`SystemEvents.SessionEnding`): close the server's input, wait 15 s, then kill. Quit while
  upgrading shows `UpgradingQuit` (`StartingQuit` in the first 30 seconds) and waits for health first.
- Menu exactly as 4.34 lists; Restart to update hidden (P3 wires it).
- Backups: first-start question (Choose folder…, Not now); `Backups.IsDue` after health, then every 24 hours, and on Back up
  now; failures one notification a day and the menu label.
- Reset password: `ResetDialog` → `ResetRequest`, file written, server restarted with `ResetPaths`, outcome read, both files
  deleted, server restarted without them, words shown.
- Logs: `logs\tray-<day>.log`; `LogFiles.ToDelete` at start and daily.

- [ ] There is no UI test harness: every rule is already tested in T1. T3's own tests are none beyond the build; its check is
  by hand, by the coordinator, on this PC with `--server` and `--data` pointing at a scratch folder, with screenshots: first
  start (port chosen, browser opens, set-up screen), a
  second start (browser opens, no second tray), Quit (server gone, `-wal` empty), the port taken (hold 47815 with a
  `TcpListener` from PowerShell), Reset password with a wrong name and a right one, a backup folder chosen under More (a copy at once), a
  killed server restarting three times then stopping.
- [ ] `dotnet build Tray.sln -c Release` with warnings as errors (the root `Directory.Build.props` applies).
- [ ] Commit: `Tray: the Windows tray program (SPEC 4.34)`.

---

## Part P0: Velopack facts (spike, nothing kept)

- [ ] In a scratch folder outside the repo, install the `vpk` tool (`dotnet tool install -g vpk`, from nuget.org), pack a
  hello-world `net8.0-windows` app with `--packId DoshSpike`, install it, and record: the install folder; what
  uninstall removes (create `%LOCALAPPDATA%\DoshSpikeData\x.txt` and a file inside the install folder first);
  whether a downloaded update is applied by Velopack at the next start without the app calling `ApplyUpdatesAndRestart`
  (pack 1.0.1, download it through `UpdateManager.DownloadUpdatesAsync` from a local folder source, quit, start); which hooks
  run at install and uninstall (`VelopackApp.Build().OnAfterInstallFastCallback`, `OnBeforeUninstallFastCallback`) for writing
  and removing the Run entry; how `GithubSource` chooses pre-releases, and whether it reads only one page of releases
  before filtering them (so many test builds could hide a release); whether an update applied at start keeps the
  arguments the start was given (`--at-sign-in`); what uninstall does to a tray that is running; whether `vpk pack
  --framework` installs the .NET desktop runtime on a PC without it; and how to run setup and uninstall silently.
- [ ] Uninstall the spike and delete its folders. Report the answers; the coordinator amends 4.35 if any differs.

---

## Part P1: the version of a test build

**Files:** `.github/scripts/version.mjs`, `.github/scripts/version.test.mjs`.

- [ ] **Failing tests first:** `testVersionFor({ latest: { tag: 'v0.11.1' }, runNumber: 42 })` → `0.11.2-test.42`; no release
  tag → `0.0.1-test.42`; a run number that is not a positive whole number throws; the result never has a `+`.
- [ ] Implement `export function testVersionFor({ latest, runNumber })` and a `--test` mode in the script's command line that
  writes `version` to `GITHUB_OUTPUT`. 4.16 already names the shape.
- [ ] `node --test .github/scripts/`; commit: `CI: the version of a Windows test build (SPEC 4.16, 4.35)`.

---

## Part P2: the Windows CI job and the smoke test

**Files:** `.github/workflows/ci.yml` (job `windows`), create `tests/Tray.Smoke/Tray.Smoke.csproj` (`net8.0` console,
references `Tray.Rules`; added to `Tray.sln` only), `tests/Tray.Smoke/Program.cs`.

**Behaviour:** the job runs on pull requests (as every test job does) on `windows-latest`: checkout, set up .NET from
`global.json` and Node as the web job does, build the web client, publish `src/Api` (`-c Release -r win-x64 --self-contained
-p:InformationalVersion=<version.mjs>` with the web build in `wwwroot`), `dotnet build Tray.sln -c Release`,
`dotnet test tests/Api.Tests --filter "FullyQualifiedName~SqliteRealFile|FullyQualifiedName~WindowsOnlyTests"` (the
Windows-only tests skip in every Linux job and run here), `dotnet test tests/Tray.Rules.Tests`, then
`dotnet run --project tests/Tray.Smoke -- <publish dir>`.

`Tray.Smoke` uses `ServerEnvironment.For` and `ServerLaunch.StartInfo` (the tray's own, never a copy) with a temporary data
folder and port 47815, and: sets `ASPNETCORE_URLS=http://127.0.0.1:47999` in its own process environment first (the server
must still answer on 47815 and not on 47999, proving the clearing); starts the server; waits for health (90 s cap); creates the first user through the endpoint the web
client's set-up screen calls (find it from the set-up page in `src/web/src/pages`); signs in; reads `GET
/api/budgets/{id}/budget/<this month>` for the budget the set-up made (or creates one as the web client does); closes the
server's input; waits for exit (15 s cap, else fail); asserts `budget.db-wal` is absent or empty; starts again on the same file
and reads the budget again. Any failure exits non-zero with a fixed message and the last 50 lines of the server's output.
From 1.0.1 on it also starts the new server on a file the previous release made (4.35); that step is added in the first
change after 1.0.0 ships, and D puts it in `TODO.md` then.

- [ ] Write `Tray.Smoke` and run it on this PC against a local publish first; it must pass, then fail when the stdin stop is
  switched off (`STOP_WHEN_STDIN_CLOSES=false` passed by a hidden test flag), proving it checks the stop.
- [ ] Add the job; open a draft pull request from a throwaway branch of `windows-app` to see it run once, then close the
  draft and delete the branch (the coordinator does this; Auto-fix is not needed for a draft that is closed).
- [ ] Commit: `CI: a Windows job with real-file sqlite tests and a smoke test of the published server (SPEC 4.35)`.

---

## Part P3: packing, updates in the tray, releases and test builds

**Files:** `src/Tray/` (`Program.cs`: `VelopackApp.Build()` first, hooks for the Run entry; `Updates.cs`: the check,
download, `UpdateState`, Restart to update, Quit applying; since 18 December 2026 those rules are `TrayUpdates` and
`TrayCore` in `src/Tray.Rules`, and `src/Tray/VelopackUpdates.cs` is only Velopack's check, download and apply), `src/Tray/Tray.csproj` (`Velopack` package), `.github/workflows/
ci.yml` (the release job after `image` on a tag), `.github/workflows/windows-release.yml` (the shared steps),
`.github/workflows/windows-test-build.yml` (`workflow_dispatch`), `.github/scripts/windows-pack.ps1` (publish layout, `vpk
pack`), `docs/release-notes/test-build.md` (a fixed note saying this is a test build for testers).

**Behaviour:**
- Layout: the tray at the package root, the server publish in `server\`. `vpk pack --packId Dosh --packTitle
  <APP_NAME> --packVersion <version> --mainExe <tray exe> --packDir <layout> --runtime win-x64 --shortcuts StartMenuRoot`
  (P0: without `--runtime` vpk defaults to x86; the default shortcuts add a desktop one the spec does not want). Velopack
  replaces `current\` whole on update, so nothing is ever written inside the install folder.
- Hooks: after install, write the Run entry with `--at-sign-in` (an interactive setup then starts the tray with no
  arguments, so the browser opens; a silent setup starts nothing). Before uninstall: remove the Run entry, signal
  `InstallIds.QuitEventName(sid)` if it exists, and wait up to 20 s for the mutex to be free (P0: an uninstall with the tray
  running otherwise leaves the program's files behind). Uninstall leaves the data folder (P0 confirmed). Velopack applying a
  downloaded update at the next start, keeping its arguments, is allowed (SPEC 4.35); the tray does not switch it off.
- Updates: `UpdateManager(new GithubSource("https://github.com/<repo>", null, prerelease: <this build is a test build>))`;
  check at start and every 24 hours; download quietly; on a ready update `UpdateState.WriteReady` and the notification and
  menu entry; with none ready, `UpdateState.Clear`. Quit with an update ready: stop the server (T3), then
  `ApplyUpdatesAndExit`; Restart to update: stop the server, `ApplyUpdatesAndRestart` with arguments that open the browser.
  Sign-out and shutdown stop the server only.
- One path for both: `.github/workflows/windows-release.yml`, a reusable workflow (`workflow_call`) with inputs `version`,
  `tag`, `prerelease` and `notes`, and `permissions: contents: write` on its job only (the rest of CI stays `contents:
  read`). In order: `windows-pack.ps1`; the install, write, uninstall test (below) on the packed setup program; `gh release
  create <tag> --draft [--prerelease] --notes-file <notes>`; `gh release upload` of the setup program and Velopack's files;
  `gh release edit <tag> --draft=false`. A release or tag that already exists fails the job before anything is created.
- Release (on a `vX.Y.Z` tag): a job in `ci.yml` with `needs: image` calls it with the release version, `prerelease:
  false` and `docs/release-notes/vX.Y.Z.md` (the coordinator writes it before tagging; a missing file fails before anything
  is created). Last, in its own step that cannot fail the job (`continue-on-error: true`), it deletes every release and tag
  named `test-*` (`gh release delete <tag> --cleanup-tag --yes`).
- Test build: `windows-test-build.yml` on `workflow_dispatch`, any branch, computes `version.mjs --test` with
  `github.run_number`, deletes `test-*` releases and tags beyond the newest four (so with the new one at most five exist;
  Velopack's GitHub source reads only the 10 newest releases), and calls the same reusable workflow with `tag: test-<version>`, `prerelease: true` and a fixed notes
  file `docs/release-notes/test-build.md`. So every step a release runs has run in a test build before any tag: before
  tagging, a test build of the exact commit to be released must have passed (the coordinator's checklist, below).
- Signing: a commented step naming where SignPath goes; nothing runs until the owner is approved.
- [ ] The install, write, uninstall test (in the reusable workflow, so test builds run it): run the setup program with
  `--silent`, start the installed tray (a silent setup starts nothing), wait for the tray's health, write a row through the
  API, then uninstall with `Update.exe --uninstall --silent` while the tray is still running, and assert the tray has exited,
  the install folder is gone, and the data folder and `budget.db` still exist. P0
  says how to run Velopack's setup and uninstall silently. The tray skips its update check when its own environment has
  `DOSH_NO_UPDATE_CHECK=1`, which this step sets, so CI's install never asks GitHub for releases.
- [ ] Run a test build from `windows-app` once (the coordinator starts it), install it on this PC, and check by hand: the
  Start menu entry and its name, the Run entry, start at sign-in (sign out and in), a second test build appearing as Update
  ready with `update.json` written and the web line showing it, Quit applying it, Restart to update applying it and opening
  the browser, uninstall leaving the data. Screenshots of each go to the owner.
- [ ] Commit: `Windows: Velopack packing, updates in the tray, releases and test builds (SPEC 4.35)`.

---

## Part D: docs, AGENTS rules and SPEC corrections (coordinator, as parts land)

- `docs/DEPLOY.md` "Windows": install from the release's setup program; the SmartScreen warning (More info, then Run anyway)
  until signing; first start and set-up; the tray menu; backups (choosing a folder, a cloud folder, what a copy holds and does
  not: keys); restoring (Quit; delete `budget.db-wal` and `budget.db-shm`; copy over `budget.db`; start), from a backup or a
  snapshot, and which snapshot by applied count; going back a version (restore the snapshot, install the previous release by
  hand); the bank feed with a pasted key; Reset password; where the logs are; uninstalling keeps the data folder.
- `docs/DEPLOY.md` "Updates" for Docker: the line under the version, `UPDATE_CHECK=off`, updating (pull, then restart);
  the GHCR package must be public.
- `docs/DEPLOY.md` "Signing (for the owner)": applying to the SignPath Foundation, what it needs from the repository.
- `AGENTS.md`: the validation notes gain the sqlite migration command, `dotnet build Tray.sln` (Windows only) and
  `dotnet test tests/Tray.Rules.Tests`; the local sqlite rule becomes "a development database made before 4.33 is deleted,
  not upgraded"; and 4.37's seven rules, copied verbatim, plus: `src/Api/Program.cs` registers the context by provider (the
  one place it does); `TestHost` removes `UpdateCheck` and nothing in the repo reaches GitHub's API (`StubGitHub`); every `dotnet
  ef` command names its `--context`; work that must follow every hosted service's stop hangs off `ApplicationStopped`, never
  registration order; a release-only CI step runs first in a test build (the shared `windows-release.yml`), never first on a
  tag; a test on a real sqlite file uses `TestHost.OnSqliteFile`; a Windows-only test's class name ends `WindowsOnlyTests`.
- `docs/SPEC.md`: 4.37's `INSTALL_KIND` moves to U; 4.33's in-memory snapshot sentence (S2); 1 (layout and ownership) gains
  `src/Tray`, `src/Tray.Rules`, `tests/Tray.Rules.Tests`, `tests/Tray.Smoke`, `Tray.sln`; any detail a part changed, in that
  part's merge commit.
- `TODO.md`: nothing from reviews (findings are fixed, not filed).

## Before tagging 1.0.0 (coordinator and owner)

1. Every part merged to `windows-app`; the holding batch (privacy notice, pasted key) is already in it.
2. A test build installed on the owner's PC and checked (P3's list, screenshots); then on the owner's friend's PC.
3. The openfeed return address on `127.0.0.1` tried once with the owner's registration (4.34 "Bank feed"); if refused, the
   owner decides before release.
4. The owner makes the image package public on GitHub and switches openfeed's privacy policy field to the GitHub address
   once `docs/PRIVACY.md` is on main.
5. Release notes written to `docs/release-notes/v1.0.0.md` on `windows-app`; then the pull request `windows-app` → main,
   Auto-fix on, CI green (Windows job included); merge; main's image confirmed.
6. A test build run on main's merge commit (the commit to be tagged, notes included) passes, install test included, and is
   installed over the previous test build on the owner's PC as an update.
7. The owner says go; tag `v1.0.0` on that commit; the image and the Windows release both confirmed published, and the test
   pre-releases gone.
