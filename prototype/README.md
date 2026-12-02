# End-to-end prototype: span `CommandText` through linq2db, Microsoft.Data.Sqlite and Npgsql

PROTOTYPE ONLY. These are local forks for measurement and aren't meant to be upstreamed as-is. Nothing here is committed or pushed. Each fork's changes are its working-tree diff, also saved under `patches/`.

## What's here

| Folder | What it is |
|---|---|
| `CommandTextShim/` | `ISpanCommandText.SetCommandText(ReadOnlySpan<char>)`, standing in for the proposed `DbCommand.SetCommandText`, plus `ProtoSwitches` (environment-variable feature flags). Signed with linq2db's public key because linq2db is strong-named. |
| `efcore-sqlite/` | Sparse clone of dotnet/efcore at tag **v10.0.12** (just `src/Microsoft.Data.Sqlite.Core`), branch `proto/span-commandtext`. |
| `Microsoft.Data.Sqlite.Proto/` | Builds the `efcore-sqlite` sources as `Microsoft.Data.Sqlite.dll` (analyzers off), so linq2db loads it instead of the package. |
| `linq2db/` | Clone of linq2db at tag **v6.5.1**, branch `proto/span-commandtext`. `Directory.Build.props` is changed to build net10.0 only. Sync and async MultipleRows paths are patched. |
| `EFCore.Relational.Proto/` | Builds `src/EFCore.Relational` from the `efcore-sqlite` clone as `Microsoft.EntityFrameworkCore.Relational.dll` 10.0.12.0, delay-signed with EF's public key (`keys/`, extracted from the shipped DLL) so the unmodified EFCore.Sqlite package binds to it. Switch `PROTO_EF_SPAN`. |
| `npgsql/` | Clone of npgsql at tag **v10.0.3**, branch `proto/span-commandtext`. net10.0 only. NuGet-audit warnings for two build-time-only packages that v10.0.3 pins (Scriban in the source generator, SourceLink's Git tasks) don't fail the build. |
| `bench-ondisk/`, `bench-postgres/` | BenchmarkDotNet runs for on-disk SQLite and PostgreSQL. |
| `patches/` | `git diff` of each fork. |
| `linq2db-cleanA/`, `bench-reset/` | Option A alone on pristine linq2db 6.5.1 (worktree of `linq2db/`), plus the reset-option benchmarks and linq2db test-run logs. |
| `trace-layers.txt` | Allocation trace (`--trace`) for the baseline and each layer. |
| `bench-layers/` | BenchmarkDotNet runs (in-process) for the baseline, the no-new-API layers, and all layers. |

The benchmark harness that drives this is `../bench/Linq2DbBenchmarks.Proto`, which compiles the same sources as `../bench/Linq2DbBenchmarks` against these forks.

## Layers (switch on with environment variables; with none set the fork behaves like the packages)

1. `PROTO_SQLITE_POOL=1`, **no new API**. `SqliteCommand` rents the NUL-terminated UTF-8 copy of the SQL from `ArrayPool<byte>` and keeps it on the command until the text changes, instead of `new byte[]` on every prepare.
2. `PROTO_L2D_BUILDER=1`, **no new API**. linq2db's MultipleRows `StringBuilder` comes from a one-slot, size-capped (2M chars) process-wide cache. A reused builder is a single chunk after its first reset, so there's no chunk growth and the `Length = HeaderSize` reset doesn't allocate.
3. `PROTO_SPAN=1`, **the proposed API**. linq2db hands the builder's single chunk (zero-copy; or a pooled copy if it's multi-chunk) to `SqliteCommand.SetCommandText(ReadOnlySpan<char>)`, which encodes straight into the pooled UTF-8 buffer. No `string` is created. `CommandText` and linq2db's `LastQuery` build the string lazily, only if read.

5. `PROTO_L2D_LAZYRESET=1`, **no new API**. linq2db fix option A: the `Length = HeaderSize` reset after a batch is deferred until another row is added (or the next Execute), so the final batch never pays the capacity-sized reset array. A clean, switch-free version against pristine v6.5.1 is in `linq2db-cleanA/` (git worktree, branch `proto/lazy-reset-only`) and `patches/linq2db-v6.5.1-lazy-reset-option-A.patch`.

4. `PROTO_NPGSQL_PARSE=1`, **no new API**. Npgsql's SQL parser skips copying a single, parameterless statement into its cached rewrite builder, a copy that is thrown away anyway.

Debugging aids used during development (`PROTO_DEBUG_MATERIALIZE`, `PROTO_DEBUG_ALLOC`) were removed before publishing; the "never materialize replaced text" bug in RESULTS.md was found with them.

## Npgsql fork details
- `NpgsqlCommand.SetCommandText(ReadOnlySpan<char>)` copies into a rented `char[]` owned by the command (UTF-16, because the parser works on chars and UTF-8 encoding happens straight into the write buffer at send time). The `CommandText` getter is lazy. The buffer is kept across string sets, returned on Reset/Dispose, and declared in `PublicAPI.Unshipped.txt`.
- `NpgsqlBatchCommand.FinalCommandText` can be memory-backed (`SetFinalCommandText` / `FinalCommandTextMemory`), so the single-statement no-rewrite case sends the command's own buffer.
- `SqlQueryParser` parses from `ReadOnlyMemory<char>`/span.
- `WriteParse` / `NpgsqlWriteBuffer.WriteString` have `ReadOnlyMemory<char>` overloads (the long-string path already encoded in chunks from `string.AsMemory()`).
- The `NpgsqlEventSource.Log.CommandStart(...)` call only evaluates `CommandText` when the SQL EventSource is enabled.
- Lesson: never build a string from span-set text that's being *replaced* (linq2db's provider hook sets `CommandText = ""` before the span arrives).

## PostgreSQL container
Removed on 2026-11-29 after the runs; recreate it with `docker run -d --name adonet-proto-pg -e POSTGRES_PASSWORD=proto -e POSTGRES_DB=proto -p 55432:5432 --label purpose=adonet-commandtext-prototype postgres:18`. This is a local test database only. Remove it with `docker rm -f adonet-proto-pg`. The benchmarks read `ADONET_PROTO_PG` to override the connection string.

## Sqlite fork details (`SqliteCommand.cs`)
- Text is held as a string, a pooled UTF-8 buffer, or both. The getter builds the string lazily.
- The equal-text "skip re-prepare" behavior is kept for both setters: `SequenceEqual` against the string, or byte comparison against the stored UTF-8, with no allocation.
- `sqlite3_prepare_v2` is called on an exact-length slice, since a rented buffer can be longer than the text.
- Dispose returns the buffer (keeping a readable string).

## linq2db fork details
- `DataConnection.LastQuery` is lazy (from the command) only for span-capable commands; otherwise it's read eagerly as before. Reading it lazily from every command broke 6 linq2db tests: System.Data.SQLite throws if `CommandText` is read after dispose.
- `DataConnection.InitCommandFromSpan`: runs the provider's `InitCommand` hook with empty text, then `SetCommandText(span)`. A real change would add a span overload of `IDataProvider.InitCommand`.
- `CommandInfo.ProtoCommandTextMemory`: routes the text through the normal execute path, so parameter binding, interceptors and tracing still run.
- Sync and async `MultipleRowsCopyHelper(Async)` + `Execute(Async)`. Akka.Persistence.Sql uses `BulkCopyAsync`.
- linq2db rules hit along the way, relevant for a real PR: `[ThreadStatic]` is a banned API (RS0030), and one type per file (MA0048).

## Known gaps
- No upstream test suites were run (correctness checked with `--check-exec`: rows inserted, SQL identical).
- Retained memory: the cached builder (up to 2M chars) and each command's UTF-8 buffer stay alive between calls. A real design needs a policy, e.g. return the UTF-8 buffer after execute, or cap its size.
- SQLite (in-memory, on-disk) and PostgreSQL (Docker on Windows; timings dominated by container networking) only. SQL Server not measured.

## Rebuild / rerun
```
dotnet build ../bench/Linq2DbBenchmarks.Proto -c Release
PROTO_SQLITE_POOL=1 PROTO_L2D_BUILDER=1 PROTO_SPAN=1 dotnet ../bench/Linq2DbBenchmarks.Proto/bin/Release/net10.0/Linq2DbBenchmarks.Proto.dll --trace
PROTO_SQLITE_POOL=1 PROTO_L2D_BUILDER=1 PROTO_SPAN=1 dotnet ../bench/Linq2DbBenchmarks.Proto/bin/Release/net10.0/Linq2DbBenchmarks.Proto.dll --check-exec
```
(PowerShell: `$env:PROTO_SPAN='1'` etc. before the command.)
