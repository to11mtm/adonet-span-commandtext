# linq2db BulkCopy tests on SQLite (2026-11-29)

Command (from each build's `.build/bin/Tests/Testing/net10.0`):

```
dotnet linq2db.Tests.dll --provider SQLite.MS,SQLite.Classic --filter "FullyQualifiedName~BulkCopy"
```

Test project built with `dotnet build Tests/Linq/Tests.csproj -c Testing -p:RunAnalyzers=false` (the `Testing` configuration builds net10.0 only).

| Build | Total | Passed | Skipped | Failed |
|---|---|---|---|---|
| linq2db 6.5.1, unmodified | 456 | 332 | 108 | 16 |
| 6.5.1 + option A only (branch `proto/lazy-reset-only`) | 456 | 332 | 108 | 16 |
| full prototype fork, `PROTO_L2D_LAZYRESET=1 PROTO_L2D_BUILDER=1` | 456 | 332 | 108 | 16 |

All three builds fail the same 16 tests:

`DateTimeRoundtrip_BulkCopyUtc({SQLite.MS, SQLite.Classic}, {False, True}, {Default, MultipleRows, ProviderSpecific, RowByRow})`

These are `[ActiveIssue]` tests for linq2db/linq2db#2107. They expect a specific failure message, but the actual mismatch depends on the machine's local time zone. So they're unrelated to the change, and the change adds no failures.

An earlier run of the fork found 6 additional `SQLite.Classic` failures (`ObjectDisposedException`). The cause was the prototype's lazy `DataConnection.LastQuery` reading `CommandText` from a disposed System.Data.SQLite command. It was fixed: `LastQuery` is now lazy only for span-capable commands. The full logs (~19 MB) aren't kept in the repo.
