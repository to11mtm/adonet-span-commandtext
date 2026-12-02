# Span `CommandText` for ADO.NET: prototype and benchmarks

This is the evidence behind a proposed `DbCommand.SetCommandText(ReadOnlySpan<char>)` API (dotnet/runtime, area-System.Data). It lets callers that build SQL per execution, such as multi-row INSERT batches, `IN (…)` literal lists and VALUES-table inserts, hand the text to the provider without first creating a `string`. Large SQL strings land on the large object heap and cause Gen2 collections on every call.

**Prototype only.** The forks are for measurement and aren't meant to be upstreamed as-is.

## Headline results (1,000-row linq2db BulkCopy, MultipleRows with inline literals, real execution, .NET 10)

| Provider | Baseline (packages) | No-API fixes | + span `CommandText` |
|---|---|---|---|
| SQLite in-memory, 1 statement | 3,412 KB, Gen2 496 | 1,302 KB, Gen2 195 | **464 KB (−86%), Gen2 0** |
| SQLite on disk (WAL) | 3.56 ms, 3.33 MB, Gen2 500 | 3.35 ms, 1.27 MB, Gen2 195 | **3.29 ms, 465 KB, Gen2 0** |
| PostgreSQL 18, async, 2 statements | 2.55 MB, Gen2 313 | 1.30 MB, Gen2 214 | **470 KB (−82%), no GCs** |
| EF Core `.Contains`, 50K ids, Constant mode (SQLite) | 8.64 MB, Gen2 656 | 8.30 MB, Gen2 531 | **7.35 MB (−15%), Gen2 219 (−67%)** |

Gen2 = collections per 1,000 calls. Full details, method and caveats: [prototype/RESULTS.md](prototype/RESULTS.md).

## Layout

| Path | What |
|---|---|
| `prototype/CommandTextShim/` | `ISpanCommandText` (stand-in for the proposed virtual) and `ProtoSwitches`: environment-variable switches so one build can measure each layer. |
| `prototype/Microsoft.Data.Sqlite.Proto/` | Builds the Microsoft.Data.Sqlite fork sources as `Microsoft.Data.Sqlite.dll`. |
| `prototype/patches/` | Each fork's diff against its release tag. |
| `prototype/RESULTS.md`, `prototype/README.md` | Results, per-fork implementation notes, known gaps. |
| `prototype/bench-*/`, `prototype/trace-layers.txt` | Raw BenchmarkDotNet output and allocation traces. |
| `bench/Linq2DbBenchmarks/` | linq2db benchmarks against the NuGet packages (Contains, BulkCopy, on-disk, PostgreSQL, StringBuilder reset options). |
| `bench/Linq2DbBenchmarks.Proto/` | The same sources compiled against the forks. |
| `bench/EfContainsBenchmarks.Proto/` | The EF benchmarks compiled against the EF Relational + Microsoft.Data.Sqlite forks. |
| `bench/EfSaveChangesBenchmarks/` | EF SaveChanges: statement sizes on SQLite and SQL Server (no LOH). |
| `bench/EfContainsBenchmarks/` | EF Core `.Contains` benchmarks (why EF's cost is SQL regeneration rather than the string). |

## Forks (separate repositories, cloned into `prototype/`)

The forks reference `prototype/CommandTextShim` by relative path, so they build inside this layout.

| Path | Upstream @ tag | Branch |
|---|---|---|
| `prototype/linq2db` | linq2db/linq2db @ v6.5.1 | `proto/span-commandtext` |
| `prototype/linq2db-cleanA` (optional) | linq2db/linq2db @ v6.5.1 | `proto/lazy-reset-only`: linq2db/linq2db#6567 option A alone, no switches |
| `prototype/efcore-sqlite` | dotnet/efcore @ v10.0.12 (`src/Microsoft.Data.Sqlite.Core` and `src/EFCore.Relational`) | `proto/span-commandtext` |
| `prototype/npgsql` | npgsql/npgsql @ v10.0.3 | `proto/span-commandtext` |

Fork branches:

- linq2db: https://github.com/to11mtm/linq2db/tree/proto/span-commandtext ([diff vs v6.5.1](https://github.com/linq2db/linq2db/compare/v6.5.1...to11mtm:linq2db:proto/span-commandtext)); option A only: https://github.com/to11mtm/linq2db/tree/proto/lazy-reset-only ([diff](https://github.com/linq2db/linq2db/compare/v6.5.1...to11mtm:linq2db:proto/lazy-reset-only))
- Microsoft.Data.Sqlite + EF Core Relational: https://github.com/to11mtm/efcore/tree/proto/span-commandtext ([diff vs v10.0.12](https://github.com/dotnet/efcore/compare/v10.0.12...to11mtm:efcore:proto/span-commandtext))
- Npgsql: https://github.com/to11mtm/npgsql/tree/proto/span-commandtext ([diff vs v10.0.3](https://github.com/npgsql/npgsql/compare/v10.0.3...to11mtm:npgsql:proto/span-commandtext))

```
git clone -b proto/span-commandtext https://github.com/to11mtm/linq2db.git prototype/linq2db
git clone -b proto/span-commandtext --filter=blob:none https://github.com/to11mtm/efcore.git prototype/efcore-sqlite
git clone -b proto/span-commandtext https://github.com/to11mtm/npgsql.git prototype/npgsql
```

Without the forks, apply `prototype/patches/*.patch` to the upstream tags instead.

## Run

```
dotnet build bench/Linq2DbBenchmarks.Proto -c Release

# Baseline: no switches. All layers:
PROTO_SQLITE_POOL=1 PROTO_L2D_BUILDER=1 PROTO_L2D_LAZYRESET=1 PROTO_SPAN=1 \
  dotnet bench/Linq2DbBenchmarks.Proto/bin/Release/net10.0/Linq2DbBenchmarks.Proto.dll --trace
```

`--check-exec` verifies rows and SQL. BenchmarkDotNet runs must be in-process (`-i`) for the switches to apply. PostgreSQL runs need a database, set through `ADONET_PROTO_PG` (see `prototype/README.md`).

> [!NOTE]
> This repository (prototype forks, benchmarks and write-ups) was produced with AI assistance (Claude Code). The numbers come from the benchmark runs recorded here.
