# Prototype results: span `CommandText`, linq2db 6.5.1 BulkCopy MultipleRows → Microsoft.Data.Sqlite 10.0.12

Run on 2026-11-29: BenchmarkDotNet 0.15.8 ShortRun, **in-process** (so environment-variable layer switches apply), .NET 10, in-memory SQLite. Journal-shaped rows (8 columns, 128-byte blob as a hex literal), two alternating row sets so the SQL changes every call. ±20% is noise for times. Allocations are exact.

- **Baseline**: the NuGet packages.
- **No-API**: layers 1+2, the Sqlite pooled UTF-8 buffer and linq2db's reused builder. Neither needs a new API.
- **All**: layers 1+2+3, adding the proposed span `CommandText`.

## 1,000 rows, real execution (the Akka.Persistence.Sql-shaped case)

| MaxSqlLength | Build | Time | Allocated | Gen0 / Gen1 / Gen2 per 1000 ops |
|---|---|---|---|---|
| default (1M chars, 1 statement) | Baseline | 2,315 μs | **3,412 KB** | 574 / 523 / **496** |
| | No-API | 2,097 μs | 1,302 KB (−62%) | 223 / 195 / 195 |
| | **All** | **2,067 μs** | **464 KB (−86%)** | **27 / 0 / 0** |
| 35,000 (13 statements) | Baseline | 2,116 μs | 1,891 KB | 113 / 35 / 0 |
| | No-API | 2,034 μs | 1,313 KB (−31%) | 78 / 16 / 0 |
| | **All** | 2,079 μs | **473 KB (−75%)** | 27 / 0 / 0 |

## 100 rows, real execution

| MaxSqlLength | Baseline | No-API | All |
|---|---|---|---|
| default | 286 μs / 362 KB / Gen2 57 | 236 μs / 131 KB / Gen2 27 | **208 μs / 48 KB / Gen2 0** |
| 35,000 | 224 μs / 332 KB / Gen2 0 | 211 μs / 132 KB / Gen2 0 | 212 μs / 48 KB / Gen2 0 |

## Allocation by layer (from `trace-layers.txt`, 300 calls, 1,000 rows, real execution)

| Layer added | Default cap | 35K cap | What it removed |
|---|---|---|---|
| Baseline | 3,411 KB | 1,891 KB | |
| + Sqlite pooled UTF-8 | 2,994 KB | 1,471 KB | the per-prepare `byte[]` UTF-8 copy (~420 KB) |
| + linq2db reused builder | 1,301 KB | 1,313 KB | chunk growth + the capacity-preserving reset `char[]` (~1.7 MB uncapped) |
| + span CommandText | **464 KB** | **473 KB** | the CommandText `string` (~840 KB); the last large-object-heap allocation |

Remaining ~460 KB is per-value work (boxing, literal formatting, linq2db per-row objects), the subject of dotnet/runtime#17446-style changes and linq2db internals.

## What this shows
1. **End to end, the full stack cuts allocation 86% and removes every Gen1/Gen2 collection** for a 1,000-row journal batch. Time improves ~10% (2.31 → 2.07 ms), within noise of the capped variants. GC pressure, not raw speed, is the win.
2. **The no-new-API fixes deliver most of the byte reduction (−62%)**, but they **can't remove Gen2 collections** in the single-statement case: the CommandText string is still ~850 KB on the large object heap every call (195 Gen2 per 1000). **Only the span API gets Gen2 to zero without changing batching.**
3. With all layers, **the batch-size cap stops mattering** (464 vs 473 KB). Users no longer have to choose between few round trips and GC health, which is the tradeoff named in the proposal.
4. The API shape held up: copy semantics, a lazy `CommandText` getter, and the provider's equal-text "skip re-prepare" optimization kept via `SequenceEqual`. The caller (linq2db) passed its builder's memory zero-copy and reused it right after the call.

## On-disk SQLite (added 2026-11-29)

`OnDiskBulkCopyBenchmarks`: database file on the D: drive. Each call is BEGIN, 1,000-row BulkCopy, COMMIT (SQLite default `synchronous=FULL`), then `DELETE FROM journal` so the table doesn't grow. The delete is the same small cost for every build. `--check-ondisk` confirmed the commits are visible from a second connection, the delete empties the table, and the journal mode took effect. In-process BDN ShortRun; raw output in `bench-ondisk/`.

| Journal mode | MaxSqlLength | Baseline | No-API | **All** |
|---|---|---|---|---|
| DELETE (default) | default (1 statement) | 5.70 ms / 3.33 MB / Gen2 500 | 5.42 ms / 1.27 MB / Gen2 195 | **4.90 ms (−14%) / 465 KB / Gen2 0** |
| DELETE | 35,000 | 5.10 ms / 1.85 MB / Gen2 0 | 5.05 ms / 1.28 MB / 0 | 4.95 ms / 474 KB / 0 |
| WAL | default | 3.56 ms / 3.33 MB / Gen2 500 | 3.35 ms / 1.27 MB / Gen2 195 | **3.29 ms (−8%) / 465 KB / Gen2 0** |
| WAL | 35,000 | 3.32 ms / 1.85 MB / Gen2 0 | 3.28 ms / 1.28 MB / 0 | 3.23 ms / 474 KB / 0 |

(Gen2 = collections per 1000 calls. With all layers there are no Gen1 or Gen2 collections in any case.)

What on-disk adds:
- **Allocation results are unchanged from in-memory** (as expected: the same managed code runs). The on-disk question was whether the GC savings still matter once real I/O and fsync are in the loop.
- **They do, a little.** The single-statement baseline is the slowest configuration on disk (5.70 vs 5.10 ms with a 35K cap in DELETE mode; 3.56 vs 3.32 ms in WAL). That's the LOH/Gen2 cost showing up in wall time. With all layers, single-statement and capped are equal (4.90 vs 4.95; 3.29 vs 3.23), and single-statement is 8-14% faster than baseline.
- **For Akka.Persistence.Sql today**: `MaxSqlLengthForBatch = 35000` is faster than the default on disk too (−10% DELETE, −7% WAL) and removes all Gen2 collections. This confirms the in-memory finding on real storage. PostgreSQL and SQL Server still untested.
- Times are dominated by the commit and fsync. The ShortRun error bars are wide (up to ±1-2.8 ms at 99.9%), but the StdDevs are small (0.01-0.15 ms) and the orderings are consistent across both journal modes.

## PostgreSQL 18 via Npgsql (added 2026-11-29)

Setup: dedicated local container `adonet-proto-pg` (postgres:18, port 55432; Docker Desktop on Windows). Npgsql fork from tag **v10.0.3** (see README). `PostgresBulkCopyBenchmarks`: each call is BEGIN, 1,000-row BulkCopy (MultipleRows, inline literals), COMMIT, then `TRUNCATE journal`. `Async = true` is `BulkCopyAsync`, which is the path Akka.Persistence.Sql actually uses: it calls `BulkCopyAsync` with MultipleRows or the provider default (also MultipleRows on PostgreSQL), and literals by default (`prefer-parameters-on-multirow-insert = false`). So the "use COPY" objection doesn't describe what Akka does today. linq2db's PostgreSQL batch cap is 327,670 chars, so 1,000 rows are 2 statements (~327K + ~110K chars). `--check-pg` confirmed for both builds, sync and async: 1,000 rows committed (visible from a second connection, payload intact), the expected statement count, and an empty table after truncate. In-process BDN, 3 warmup + 10 iterations; raw output in `bench-postgres/`.

| MaxSqlLength | Async | Baseline | No-API (builder + Npgsql parser skip) | **All (+ span CommandText)** |
|---|---|---|---|---|
| default (2 statements) | **true (Akka's path)** | 43.8 ms / **2.55 MB** / Gen2 313 | 32.9 ms / 1.30 MB / Gen2 214 | 36.1 ms / **470 KB (−82%)** / no GCs observed |
| default | false | 38.2 ms / 2.55 MB / Gen2 273 | 33.7 ms / 1.29 MB / Gen2 250 | 35.5 ms / 467 KB / none |
| 35,000 (13 statements) | true | 602 ms / 1.46 MB / 0 | 603 ms / 1.31 MB / 0 | 598 ms / 490 KB / none |
| 35,000 | false | 602 ms / 1.45 MB / 0 | 599 ms / 1.29 MB / 0 | 598 ms / 470 KB / none |

(Gen2 = collections per 1000 calls; "none" means BDN recorded no collections at all during the run.)

What it shows:
- **The allocation result reproduces on a second provider**: −82% on Akka's async path, with no large-object-heap allocations left (the trace shows no LOH objects; ~350-470 KB/call of per-value overhead remains).
- **The no-API fixes alone don't remove Gen2 here either**: the two command strings (~654 KB + ~220 KB) still land on the LOH every call.
- **Times on this machine measure Docker's networking, not the code.** Each statement costs ~45 ms of round-trip latency in this setup (13 statements = 600 ms; 2 statements = 35-44 ms). That matches the earlier memorizer note that PostgreSQL-in-Docker timings were bimodal on this machine. The time differences between builds are within noise. Don't quote these as speedups.
- **That latency is itself an argument for the API.** On PostgreSQL, keeping strings off the LOH by capping batch size means *more round trips*: 6.5× more statements here. The span API keeps the large single statements *and* removes the LOH strings. The 35K-cap recommendation therefore stays SQLite-only.

Side findings (Npgsql, independent of the new API):
- `SqlQueryParser` copies a single, parameterless statement into its cached `_rewrittenSql` builder and then discards the copy (`SqlQueryParser.cs`, Finish label). That's an O(n) copy per execute, and the builder cached on each pooled connector grows to the largest SQL it has ever seen (here ~327K chars ≈ 650 KB retained per connection). The prototype's `PROTO_NPGSQL_PARSE=1` skips it. CPU only, so no allocation change shows in the table.
- `NpgsqlEventSource.Log.CommandStart(CommandText)` evaluates `CommandText` on every execute even when no listener is attached. Harmless today (it's a string already), but it would force materialization under a span API, so a real change must guard it.
- A prototype bug found and fixed along the way (worth remembering for the real implementation): a provider must not build a string from span-set text when that text is being *replaced*. linq2db's provider hook sets `CommandText = ""` before the span arrives, and my first Npgsql version "preserved" the old text by building a string from it, costing ~650 KB per call.

## linq2db reset fix options (added 2026-11-29)

Full write-up with tables: `../drafts/linq2db-multirowshelper-stringbuilder-issue.md`. Raw output: `bench-reset/` and `../bench/Linq2DbBenchmarks/sb-reset-bench-console.txt`.

- **BCL-only reproduction** (`StringBuilderResetBenchmarks`, options A-E). On the single-statement path, (A) lazy reset gives 2,566 → 1,719 KB with Gen2 halved (500 → 250), at no cost. (B) a reused builder gives 867 KB, but only if the cap is at least the batch size, so it keeps memory alive. (A)+(B) = (B). (D) presizing and (E) a fresh builder per batch are worse or fragile.
- **Patched linq2db, SQLite in-memory, real execution, default cap:** 3,413 KB / Gen2 496 → (A) 2,568 KB / 332 → (B) 1,719 KB / 328. With a 35K/40K cap, A makes no difference and B saves 8-10%.
- **Correctness:** linq2db's BulkCopy tests on SQLite.MS and SQLite.Classic (456 tests). Pristine 6.5.1, A only, and the full fork with A+B all fail the same 16, all of them `DateTimeRoundtrip_BulkCopyUtc` ActiveIssue (#2107) failures that depend on the time zone. The run also caught a prototype bug (lazy `LastQuery` on a disposed System.Data.SQLite command), now fixed.
- Recommendation for linq2db: A now; B as a separate decision on retention policy.

## EF Core: `.Contains` with a large list in Constant mode (added 2026-12-01)

Where EF builds SQL per execution: `.Contains` on a local list in `ParameterTranslationMode.Constant` (also what `EF.Constant(list)` produces, and what EF does on SQL Server when a list exceeds the 2,100-parameter limit and JSON isn't available). The values are inlined as literals, so EF can't cache the SQL. Besides `CommandText`, EF builds a second, redacted `LogCommandText` (`IN (?, ?, …)`) whenever sensitive-data logging is off.

Prototype (fork of dotnet/efcore v10.0.12, `src/EFCore.Relational`, switch `PROTO_EF_SPAN`):
- Only for commands `RelationalCommandCache` won't cache: `QuerySqlGenerator.GetCommandForSingleUse` → `RelationalCommandBuilder.BuildForSingleUse` puts the command text and log text in `ArrayPool<char>` buffers instead of strings.
- `RelationalCommand.CommandText` / `LogCommandText` are built lazily. `PopulateFrom` moves the buffers into the rented command; they go back to the pool on the next `PopulateFrom`.
- `CreateDbCommand` passes the span to the provider through `SetCommandText`.

Cached commands are unchanged. Microsoft.Data.Sqlite (same fork as above): `Dispose` now returns the pooled UTF-8 buffer without first building a string from span-set text. The unmodified EFCore.Sqlite package runs against both forks (delay-signed with the shipped public key so the assembly identity matches).

Workload: `context.Items.AsNoTracking().Where(i => ids.Contains(i.Id)).ToList()`, Constant mode, 10,000-row in-memory SQLite table, real execution, no interceptor (an interceptor forces EF to build the log text). 100 of the ids exist, so each query returns 100 rows. BenchmarkDotNet ShortRun, in-process. Raw output: `bench-efcore/`.

| ids (SQL size) | Packages | No-API (Sqlite pooled UTF-8) | **+ span CommandText (EF + Sqlite)** |
|---|---|---|---|
| 10,000 (59K chars) | 5.15 ms, 1.81 MB, Gen2 78 | 5.16 ms, 1.75 MB, Gen2 78 | **5.01 ms, 1.56 MB (−14%), Gen2 39 (−50%)** |
| 50,000 (339K chars) | 27.4 ms, 8.64 MB, Gen2 656 | 27.0 ms, 8.30 MB, Gen2 531 | **29.5 ms, 7.35 MB (−15%), Gen2 219 (−67%)** |

Gen2 = collections per 1,000 calls. Times are within ShortRun noise.

What it shows:
- With the API, **EF's SQL text no longer reaches the large object heap**: `CommandText`, `LogCommandText` and the provider's UTF-8 copy are all gone from the LOH traces (`check-*.txt`). Gen2 collections drop by half or more.
- **What's left on the LOH is EF's own work, not the API's**: the `SqlExpression[]`/`object[]` arrays holding one `SqlConstantExpression` per value. EF could avoid those without any new API, e.g. by rendering constants straight from the values list.
- Correctness: identical rows. EF's `--verify` output (all four collection modes, cached and uncached commands, with an interceptor so the string fallback runs too) is identical between the packages and the prototype. EF's own test suite wasn't run.
- Small lists aren't affected in practice: EF's default `.Contains` (padded parameters) produces ~14K chars at 1,500 ids, and that string is ~2% of EF's cost (see `bench/EfContainsBenchmarks/RESULTS.md`). SaveChanges statements stay small (see `bench/EfSaveChangesBenchmarks/RESULTS.md`).

## Caveats
- SQLite (in-memory and on-disk) and PostgreSQL in Docker on one Windows machine. PostgreSQL timings are dominated by container networking latency. On-disk SQLite, PostgreSQL (needs an Npgsql prototype) and SQL Server not measured.
- Sync path only; upstream test suites not run (correctness: `--check-exec` inserts 1000 rows, SQL identical).
- Retained memory is traded for allocation: the cached builder (~850 KB for this batch) and each command's UTF-8 buffer (~426 KB) stay alive between calls. A real design needs a retention policy.
- linq2db's provider hook is called with empty text before the span set (prototype shortcut); a real change adds a span overload of `IDataProvider.InitCommand`.
