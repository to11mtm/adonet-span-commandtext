# EF Core 10.0.12 `.Contains(list)`: per-call cost by collection translation mode

Run on 2026-11-29: BenchmarkDotNet 0.15.8 ShortRun (3 iterations, so treat ±20% as noise), .NET 10, Windows 11, in-memory SQLite with 10K rows.
`Execute=False`: execution suppressed by an interceptor, so this is **EF's own cost only**. `Execute=True`: SQLite actually runs the query.

## EF-side cost only (Execute=False)

| Mode | 3 | 50 | 500 | 1500 |
|---|---|---|---|---|
| ScalarBaseline (cached, no collection) | 6.2 μs / 7.8 KB | 8.6 μs / 7.8 KB | 6.3 μs / 7.8 KB | 6.3 μs / 7.8 KB |
| **MultipleParameters (EF10 default)** | 15.4 μs / 14.7 KB | 26.5 μs / 62.6 KB | **154 μs / 526 KB** | **540 μs / 1,432 KB** |
| Parameter (one JSON param, cached) | 8.6 μs / 9.5 KB | 9.7 μs / 14.5 KB | 11.6 μs / 20.9 KB | 20.4 μs / 48.2 KB |
| Constant (inline literals) | 9.2 μs / 13.3 KB | 17.7 μs / 21.5 KB | 60.0 μs / 96.9 KB | 108.7 μs / 284.7 KB |

## With real SQLite execution (Execute=True)

| Mode | 3 | 50 | 500 | 1500 |
|---|---|---|---|---|
| ScalarBaseline | 11.3 μs / 9.1 KB | 22.4 μs / 20.0 KB | 123 μs / 122 KB | 342 μs / 357 KB |
| MultipleParameters | 22.0 μs / 16.3 KB | 92.2 μs / 79.7 KB | 1,295 μs / 692 KB | **8,826 μs / 1,939 KB** |
| Parameter | 23.8 μs / 10.9 KB | 66.8 μs / 26.8 KB | 219 μs / 138 KB | 654 μs / 405 KB |
| Constant | 20.5 μs / 14.5 KB | 49.2 μs / 34.0 KB | 369 μs / 214 KB | 945 μs / 642 KB |

## What it shows

1. **The default mode is the most expensive one on the client.** At 1,500 ids, EF spends ~540 μs and allocates ~1.4 MB per call before the database sees anything. That's ~26× the time and ~30× the allocation of the cached JSON-parameter mode, and ~5× the allocation of inline constants. It works out to roughly **0.95 KB allocated per list element per call**.
2. **The SQL string itself is a small slice.** The 1,500-id CommandText is 13,962 chars ≈ 28 KB, about 2% of the 1.4 MB. Nearly all the allocation comes from regenerating the query (SqlNullabilityProcessor, the expanded parameter dictionary, and QuerySqlGenerator) plus 1,500 DbParameter objects.
3. **So for EF, the fix is caching, not a pooled CommandText.** The `--verify` run shows the regenerated SQL is identical for every list size in a bucket (41 and 50 give the same text). A bucket-keyed RelationalCommandCache entry would remove the regeneration. Building the 1,500 DbParameters would remain, an unavoidable floor for this mode, still roughly 0.1-0.2 MB (estimate, not measured).
4. **Constant mode is where the ADO.NET CommandText work matters for EF**, as it does for linq2db: the text holds the values and can't be cached. Even there, the 8,883-char string (~18 KB) is ~6% of the 285 KB. Regeneration dominates in EF too.
5. With real execution, MultipleParameters at 1,500 takes ~8.8 ms vs 0.65 ms for JSON. SQLite re-prepares a 1,500-parameter statement every time. That cost is the database's, not EF's, but it adds to the case for keeping the SQL stable *and* cached.

## Reproduce

```
dotnet build -c Release
dotnet bin/Release/net10.0/EfContainsBenchmarks.dll --verify
dotnet bin/Release/net10.0/EfContainsBenchmarks.dll --filter '*' --job short
```

Raw BenchmarkDotNet output is in `BenchmarkDotNet.Artifacts/results/` and `bench-console.txt`.
