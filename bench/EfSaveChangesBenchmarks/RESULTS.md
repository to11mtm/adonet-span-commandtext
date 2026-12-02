# EF Core SaveChanges: does the span CommandText API matter? (2026-12-01)

EF Core 10.0.12, .NET 10. Same journal-shaped rows as the linq2db benchmarks (8 columns, 128-byte payload, DB-generated key). Each call creates a new context, runs `AddRange` + `SaveChanges` in a transaction, then rolls back.

## SQLite (in-memory, real execution)

`--verify`: **EF's SQLite provider doesn't batch inserts.** 1,000 rows are sent as **1,000 separate commands**, each a 188-char `INSERT … RETURNING` with 7 parameters, and all of them have identical text. All 1,000 rows and keys come back correctly.

BenchmarkDotNet ShortRun:

| Rows | Async | Time | Gen0 / Gen1 / Gen2 per 1000 ops | Allocated |
|---|---|---|---|---|
| 100 | no | 1.35 ms | 78 / 25 / 0 | 1.26 MB |
| 100 | yes | 1.40 ms | 80 / 29 / 0 | 1.28 MB |
| 1,000 | no | 13.4 ms | 750 / 516 / 0 | 12.2 MB |
| 1,000 | yes | 13.8 ms | 766 / 547 / 0 | 12.4 MB |

Allocation by type (`--trace`, 1,000 rows, sampled): `String` ~1.2 MB (10%), `Char[]` ~1.0 MB (8%) and `StringBuilder` ~0.3 MB (2%) per call, all on the small object heap. The rest is EF's per-row update pipeline (`ColumnModification`, parameters, binders, boxing, diagnostics event data). **No large-object-heap allocations, no Gen2 collections.** The SQL-text-related allocation (~2.5 MB) is about 1-1.2 KB per row. That's consistent with the statement being built again for every row, even though the text is identical each time.

## SQL Server (generated SQL only, `--sqlserver-probe`)

The SQL was captured from the provider without a server: the connection open is suppressed, and the first batch is captured then aborted. EF batches with `MERGE … OUTPUT` and parameters:

| MaxBatchSize | Rows per batch | Parameters | SQL text | String size |
|---|---|---|---|---|
| default | 42 | 294 | 2,725 chars | ~5.5 KB (SOH) |
| 100 | 100 | 700 | 5,973 chars | ~12 KB (SOH) |
| 290 (≈ the 2,100-parameter limit) | 290 | 2,030 | 17,833 chars | ~36 KB (SOH) |

Because the text is parameterized, **SQL Server's 2,100-parameter limit caps a SaveChanges batch at ~18K chars**, so it never reaches the ~42.5K-char large-object-heap threshold. Allocation wasn't measured for SQL Server, since there was no server.

## Conclusions

1. **EF SaveChanges doesn't need the span API.** Its SQL strings are small (SQLite: ~190 chars per row; SQL Server: ≤18K chars per batch), and none reach the LOH. That's the same conclusion as for EF `.Contains`: EF isn't the motivating case for the API, while linq2db-style literal batches are.
2. **EF's opportunities are no-API.**
   - SQLite SaveChanges sends one statement per row with identical text each time, apparently rebuilt per row. Caching the per-entity-type insert SQL, or batching (multi-row `INSERT … VALUES … RETURNING`), would cut both allocations and round trips.
   - The per-row update pipeline is ~80% of the 12 MB.
   - Batch SQL on SQL Server is also identical for a given batch shape.
3. Comparison (not apples to apples): linq2db `BulkCopy` of the same 1,000 rows on SQLite costs 2.3 ms / 3.4 MB today and 464 KB with the API. EF SaveChanges costs 13.4 ms / 12.2 MB.
