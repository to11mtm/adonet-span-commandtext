# linq2db 6.5.1: `.Contains(list)` and BulkCopy MultipleRows, per call

Run on 2026-11-29: BenchmarkDotNet 0.15.8 ShortRun (3 iterations, so treat ±20% as noise), .NET 10, Microsoft.Data.Sqlite 10.0.12, in-memory DB.
`Execute=False`: execution suppressed by a linq2db `CommandInterceptor`, so this is **linq2db's own cost**. "String share" is the CommandText string(s) as a fraction of everything allocated per call. It comes from `--verify`, which uses `GC.GetAllocatedBytesForCurrentThread`.

## `.Contains(localList)` (linq2db inlines the values as literals: `IN (1, 3334, 6667)`)

| | 3 | 50 | 500 | 1500 |
|---|---|---|---|---|
| ScalarBaseline (cached) | 2.2 μs / 3.3 KB | 2.1 μs / 3.3 KB | 2.2 μs / 3.3 KB | 2.2 μs / 3.4 KB |
| ContainsLiterals | 12.9 μs / 17.1 KB | 10.9 μs / 19.5 KB | 38.0 μs / 48.9 KB | 98.6 μs / 113.9 KB |
| SQL chars / string share | 91 / 1% | 369 / 4% | 3,020 / 12% | 8,890 / 15% |
| ContainsLiterals, real execution | 17.9 μs / 17.1 KB | 36.6 μs / 22.6 KB | 299 μs / 72.2 KB | 854 μs / 190 KB |

- The SQL is rebuilt on every call (a new string instance each time), as expected, since the values are in the text.
- **The CommandText string is 15% at most.** Most of the ~75 B/element is the rest of the per-call render, not the final string.
- Compared with EF Core 10 at 1,500 ids (EF-side only): linq2db 99 μs / 114 KB; EF default `MultipleParameters` 540 μs / 1,432 KB; EF `Constant` 109 μs / 285 KB.

## BulkCopy `MultipleRows`, journal-shaped rows (8 columns, 128-byte blob payload → `X'…'` hex literal)

> **Correction (second run).** The first run inserted identical rows on every call. linq2db reuses its `DbCommand`, and Microsoft.Data.Sqlite skips re-preparing when `CommandText` is set to an equal string. So the uncapped real-execution time (1.07 ms) didn't include SQLite parsing the 426K-char statement, which made capping look 2× slower. The benchmark now alternates two row sets so the SQL changes every call, as real journal writes do. Numbers below are from that second run.

| Rows | MaxSqlLength | Commands | Largest command | Time (suppressed) | Allocated (suppressed) | Gen2 / 1000 ops | String share | **Time (real)** | **Allocated (real)** | **Gen2 (real)** |
|---|---|---|---|---|---|---|---|---|---|---|
| 100 | default | 1 | 42,545 chars | 117 μs | 319 KB | 57 | 26% | 260 μs | 362 KB | 57 |
| 100 | 40,000 | 2 | 40,000 | 93 μs | 319 KB | 15 | | 260 μs | 363 KB | 15 |
| 100 | 35,000 | 3 | 35,000 | 78 μs | 288 KB | 0 | | 210 μs | 332 KB | 0 |
| 1000 | default | 1 | **425,946 chars (~850 KB)** | 903 μs | **2,991 KB** | **339** | 28% | **2,208 μs** | **3,410 KB** | **496** |
| 1000 | 40,000 | 11 | 40,000 | 724 μs | 1,496 KB | 15 | 55% | 2,087 μs | 1,919 KB | 12 |
| 1000 | 35,000 | 13 | 35,000 | 675 μs | **1,467 KB** | **0** | | **2,161 μs** | **1,891 KB** | **0** |

- **SQLite's BulkCopy cap is 1,000,000 chars** (`SQLiteBulkCopy.MaxSqlLength`), not the 100K base default. A 1,000-row journal batch is one ~850 KB LOH string per call.
- **With realistic (changing) SQL, a 35K cap is the same speed as uncapped** (2.16 vs 2.21 ms; within noise) while allocating **45% less** and causing **zero Gen2 collections** (vs ~496 per 1000 calls). On this (in-memory) setup it's a free win. Still to confirm on an on-disk DB and PostgreSQL, where per-statement round trips cost more.
- 40K is not enough: the SQL string fits under the LOH threshold, but linq2db's builder reset allocates a ~86-96 KB array that doesn't (see the trace below).
- With the cap, the **CommandText strings are 55% of linq2db's own allocation**, the largest share measured anywhere in this project.

## Allocation trace (`--trace`, in-process GCAllocationTick + GCStart listener, 300 calls, 1000 rows)

| Scenario | Allocated / call | LOH objects per call | Gen2 GCs / 1000 calls (reason) |
|---|---|---|---|
| default cap, suppressed | 2,991 KB | `string` ~852 KB (the SQL) + `char[]` ~864 KB | 327 (AllocLarge) |
| default cap, real execution | 3,411 KB | same + `byte[]` ~426 KB (Microsoft.Data.Sqlite's UTF-8 copy) | 500 (AllocLarge) |
| 40K cap, suppressed / real | 1,496 / 1,919 KB | one `char[]` ~86-96 KB | 13 (AllocLarge) |
| 35K cap, suppressed / real | 1,467 / 1,891 KB | none | 0 |

Where the big arrays come from:
- **`char[]` ≈ SQL size: linq2db `MultipleRowsHelper.Execute()`** resets the builder with `StringBuilder.Length = HeaderSize` after every batch, **including the last one**. On a multi-chunk builder, shrinking `Length` across chunks makes the runtime allocate one contiguous array to keep the capacity. Probe (`--sb-probe`): after a 425,946-char build, `sb.Length = header` allocates **854,488 bytes**; after 40,000 chars, **86,488 bytes** (just over the 85,000-byte LOH threshold). `MultipleRowsHelper` creates a new `StringBuilder` per BulkCopy call, so this repeats every call. Same code on linq2db master. Draft issue: `D:\source\adonet-commandtext\drafts\linq2db-multirowshelper-stringbuilder-issue.md`.
- **`byte[]` ≈ SQL size in UTF-8: Microsoft.Data.Sqlite `SqliteCommand.PrepareAndEnumerateStatements()`** does `new byte[Encoding.UTF8.GetByteCount(_commandText) + 1]` on every prepare (10.0.12 and efcore main). That's the provider-side target for the Sqlite prototype: rent from `ArrayPool<byte>` (no new API needed), and later encode straight from a span `CommandText`.
- **`string` ≈ SQL size: the CommandText** itself. Only the new ADO.NET API removes this.

Potential per-call savings at 1000 rows, uncapped, real execution (3.41 MB). These are estimates from the trace; none of the fixes are implemented:
1. linq2db: no reset after the final batch → −~850 KB (no new API)
2. Microsoft.Data.Sqlite: pool the UTF-8 buffer → −~426 KB (no new API)
3. linq2db: reuse the builder across calls → −most of the ~850 KB chunk growth (no new API)
4. ADO.NET span CommandText → −~850 KB string (needs the new API)

What's left is ~0.4-0.5 MB of per-value overhead (boxing, literal formatting).

## What it means for the ADO.NET proposal

Bulk/multi-row INSERT is the headline scenario. The string is the single largest object, it lands on the LOH, and with a cap it's over half of linq2db's allocation. But about half of the large-object-heap traffic around it is fixable today without any new API (linq2db's builder reset, Microsoft.Data.Sqlite's UTF-8 buffer), and those fixes should land first. The proposal is then cleaner: "after fixing everything else, the `CommandText` string is what's left." `.Contains` literals are secondary (string ≤15%, render cost dominates).

## Reproduce

```
dotnet build -c Release
dotnet bin/Release/net10.0/Linq2DbBenchmarks.dll --verify
dotnet bin/Release/net10.0/Linq2DbBenchmarks.dll --filter '*' --job short
dotnet bin/Release/net10.0/Linq2DbBenchmarks.dll --trace       # allocation-by-type and GC-reason breakdown
dotnet bin/Release/net10.0/Linq2DbBenchmarks.dll --sb-probe    # StringBuilder Length-reset allocation
dotnet bin/Release/net10.0/Linq2DbBenchmarks.dll --check-exec  # confirms Execute=true really inserts rows
```
