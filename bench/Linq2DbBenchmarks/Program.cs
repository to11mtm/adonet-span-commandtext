using BenchmarkDotNet.Running;
using LinqToDB;
using LinqToDB.Data;
using Linq2DbBenchmarks;

if (args.Contains("--verify"))
{
    Verify();
    return;
}

if (args.Contains("--trace-pg"))
{
    // Allocation-by-type breakdown for the PostgreSQL BulkCopy (default cap, async: Akka's path).
    Console.WriteLine($"Build: {BuildInfo.Describe()}");
    using var harness = new PgHarness();
    using var trace = new AllocationTrace();
    List<JournalRow>[] rowSets = [Rows.Journal(1000), Rows.Journal(1000, startOrdering: 1_000_000)];
    var call = 0;
    var options = BulkCopyBenchmarks.Options(0);
    // PROTO_PG_SUPPRESS=1 skips execution in the interceptor, to tell linq2db-side allocations from Npgsql-side ones.
    harness.Interceptor.Suppress = Environment.GetEnvironmentVariable("PROTO_PG_SUPPRESS") == "1";
    var async = Environment.GetEnvironmentVariable("PROTO_PG_SYNC") != "1";
    Console.WriteLine($"suppress={harness.Interceptor.Suppress} async={async}");
    trace.Measure("PostgreSQL BulkCopy 1000 rows, default cap, committed + truncate", 60, () =>
    {
        if (!async)
        {
            using var tx2 = harness.Db.BeginTransaction();
            harness.Db.GetTable<JournalRow>().BulkCopy(options, rowSets[call++ & 1]);
            tx2.Commit();
            harness.Truncate();
            return;
        }

        using (var tx = harness.Db.BeginTransaction())
        {
            harness.Db.GetTable<JournalRow>().BulkCopyAsync(options, rowSets[call++ & 1]).GetAwaiter().GetResult();
            tx.Commit();
        }
        harness.Truncate();
    });
    return;
}

if (args.Contains("--check-pg"))
{
    // Confirms the PostgreSQL path: rows committed and visible from a second connection, the SQL actually executed
    // (statement count/length), and the truncate leaves the table empty. Sync and async.
    Console.WriteLine($"Build: {BuildInfo.Describe()}");
    using var harness = new PgHarness();
    foreach (var (maxSql, isAsync) in new[] { (0, false), (0, true), (35_000, true) })
    {
        harness.Interceptor.Commands.Clear();
        harness.Interceptor.Record = true;
        using (var tx = harness.Db.BeginTransaction())
        {
            if (isAsync)
                harness.Db.GetTable<JournalRow>().BulkCopyAsync(BulkCopyBenchmarks.Options(maxSql), Rows.Journal(1000)).GetAwaiter().GetResult();
            else
                harness.Db.GetTable<JournalRow>().BulkCopy(BulkCopyBenchmarks.Options(maxSql), Rows.Journal(1000));
            tx.Commit();
        }
        harness.Interceptor.Record = false;

        using var other = new Npgsql.NpgsqlConnection(PgConfig.ConnectionString);
        other.Open();
        using var count = new Npgsql.NpgsqlCommand("SELECT COUNT(*) FROM journal", other);
        var committed = (long)count.ExecuteScalar()!;
        using var sample = new Npgsql.NpgsqlCommand("SELECT persistence_id, length(payload) FROM journal ORDER BY ordering LIMIT 1", other);
        using var reader = sample.ExecuteReader();
        reader.Read();
        var firstRow = $"{reader.GetString(0)} payload={reader.GetInt32(1)} bytes";
        reader.Close();
        harness.Truncate();
        var inserts = harness.Interceptor.Commands.Where(c => c.Chars > 1000).ToList();
        Console.WriteLine($"maxSql={maxSql} async={isAsync}: committed={committed} ({firstRow}), insert statements={inserts.Count}, largest={inserts.Max(c => c.Chars):N0} chars, after truncate={harness.Count()}");
    }

    return;
}

if (args.Contains("--check-ondisk"))
{
    // Confirms the on-disk benchmark path: the file exists, the journal mode took effect, rows are committed
    // (visible from a second connection), and the per-call DELETE leaves the table empty.
    Console.WriteLine($"Build: {BuildInfo.Describe()}");
    foreach (var mode in new[] { "DELETE", "WAL" })
    {
        var path = OnDiskBulkCopyBenchmarks.DatabasePath(mode, -1);
        using var harness = new Harness(path, mode);
        var actualMode = harness.Db.Execute<string>("PRAGMA journal_mode;");
        using (var tx = harness.Db.BeginTransaction())
        {
            harness.Db.GetTable<JournalRow>().BulkCopy(BulkCopyBenchmarks.Options(0), Rows.Journal(1000));
            tx.Commit();
        }

        using var other = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False");
        other.Open();
        using var count = other.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM journal";
        var committed = (long)count.ExecuteScalar()!;
        harness.Db.GetTable<JournalRow>().Delete();
        var afterDelete = (long)count.ExecuteScalar()!;
        Console.WriteLine($"{mode}: file={File.Exists(path)} journal_mode={actualMode} committed rows seen by 2nd connection={committed} after delete={afterDelete}");
    }

    return;
}

if (args.Contains("--check-exec"))
{
    // Confirms the Execute=true BulkCopy path really inserts rows (counted inside the transaction before rollback).
    using var harness = new Harness();
    var rows = Rows.Journal(1000);
    foreach (var maxSql in new[] { 0, BulkCopyBenchmarks.LohSafeSqlLength })
    {
        harness.Interceptor.Suppress = false;
        harness.Interceptor.Commands.Clear();
        harness.Interceptor.Record = true;
        using var tx = harness.Db.BeginTransaction();
        var before = GC.GetAllocatedBytesForCurrentThread();
        var copied = harness.Db.GetTable<JournalRow>().BulkCopy(BulkCopyBenchmarks.Options(maxSql), rows).RowsCopied;
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        var inTable = harness.Db.GetTable<JournalRow>().Count();
        tx.Rollback();
        harness.Interceptor.Record = false;
        Console.WriteLine($"maxSql={maxSql}: RowsCopied={copied}, rows in table before rollback={inTable}, commands={harness.Interceptor.Commands.Count}, allocated={allocated:N0}");
    }
    return;
}

if (args.Contains("--sb-reset-check"))
{
    StringBuilderResetBenchmarks.Check();
    return;
}

if (args.Contains("--sb-probe"))
{
    StringBuilderProbe.Run();
    return;
}

if (args.Contains("--trace"))
{
    Trace();
    return;
}

BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);

// Shows what linq2db 6.5.1 actually sends, whether it reuses the SQL string across calls, and roughly how much
// of each call's allocation is the CommandText string itself (2 bytes per char plus the object header).
static void Verify()
{
    const int Calls = 200;
    using var harness = new Harness();
    var icp = harness.Interceptor;
    var queries = new ContainsQueries();

    Console.WriteLine("Contains (execution suppressed)");
    Console.WriteLine($"{"Mode",-18} {"Size",5} {"SqlChars",9} {"DbParams",8} {"SameInstance",12} {"Alloc/call",11} {"StringShare",11} {"Rows",5}");

    foreach (var mode in Enum.GetValues<ContainsMode>())
    {
        foreach (var size in new[] { 3, 50, 500, 1500 })
        {
            icp.Suppress = true;
            queries.SetSize(size);
            queries.Run(mode, harness.Db);
            var first = icp.LastCommandText!;
            icp.Record = true;
            icp.Commands.Clear();
            queries.Run(mode, harness.Db);
            icp.Record = false;
            var second = icp.LastCommandText!;
            var parameters = icp.Commands[0].Parameters;

            var perCall = AllocatedPerCall(Calls, () => queries.Run(mode, harness.Db));

            icp.Suppress = false;
            var rows = queries.Run(mode, harness.Db).Count;

            Console.WriteLine(
                $"{mode,-18} {size,5} {first.Length,9} {parameters,8} {ReferenceEquals(first, second),12} {Kb(perCall),11} {Share(first.Length, perCall),11} {rows,5}");
        }
    }

    Console.WriteLine();
    Console.WriteLine("Sample SQL (ContainsLiterals, size 3):");
    icp.Suppress = true;
    queries.SetSize(3);
    queries.Run(ContainsMode.ContainsLiterals, harness.Db);
    Console.WriteLine(icp.LastCommandText);

    Console.WriteLine();
    Console.WriteLine("BulkCopy MultipleRows (execution suppressed)");
    Console.WriteLine($"{"Rows",5} {"MaxSqlLength",12} {"Commands",8} {"MaxChars",9} {"LOH cmds",8} {"DbParams",8} {"Alloc/call",11} {"StringShare",11}");

    foreach (var rowCount in new[] { 100, 1000 })
    {
        foreach (var maxSql in new[] { 0, BulkCopyBenchmarks.LohSafeSqlLength })
        {
            var rows = Rows.Journal(rowCount);
            var options = BulkCopyBenchmarks.Options(maxSql);
            icp.Suppress = true;
            icp.Commands.Clear();
            icp.Record = true;
            harness.Db.GetTable<JournalRow>().BulkCopy(options, rows);
            icp.Record = false;

            var commands = icp.Commands.ToList();
            var totalChars = commands.Sum(c => c.Chars);
            // 42,500 chars * 2 bytes ≈ the 85,000-byte LOH threshold.
            var lohCommands = commands.Count(c => c.Chars * 2 + 22 >= 85_000);
            var perCall = AllocatedPerCall(20, () => harness.Db.GetTable<JournalRow>().BulkCopy(options, rows));

            Console.WriteLine(
                $"{rowCount,5} {(maxSql == 0 ? "default" : maxSql.ToString()),12} {commands.Count,8} {commands.Max(c => c.Chars),9} {lohCommands,8} {commands.Sum(c => c.Parameters),8} {Kb(perCall),11} {Share(totalChars, perCall),11}");
        }
    }

    Console.WriteLine();
    Console.WriteLine("Sample BulkCopy SQL (first 400 chars):");
    icp.Suppress = true;
    harness.Db.GetTable<JournalRow>().BulkCopy(BulkCopyBenchmarks.Options(0), Rows.Journal(2));
    Console.WriteLine(icp.LastCommandText![..Math.Min(400, icp.LastCommandText.Length)]);
}

// Statistical allocation breakdown (by type and heap) plus GC generation/reason counts for the bulk copy
// scenarios, and Contains for comparison. Execute=true variants include Microsoft.Data.Sqlite's own allocations.
static void Trace()
{
    using var harness = new Harness();
    using var trace = new AllocationTrace();
    var icp = harness.Interceptor;
    icp.ReadText = false;
    Console.WriteLine($"Build: {BuildInfo.Describe()}");
    Console.WriteLine();
    // Alternate two row sets so the SQL differs every call (see BulkCopyBenchmarks.Setup for why).
    List<JournalRow>[] rowSets = [Rows.Journal(1000), Rows.Journal(1000, startOrdering: 1_000_000)];
    var call = 0;

    foreach (var (maxSql, label) in new[]
             {
                 (0, "default cap (1M chars)"),
                 (BulkCopyBenchmarks.LohSafeSqlLength, "40K cap"),
                 (35_000, "35K cap"),
             })
    {
        var options = BulkCopyBenchmarks.Options(maxSql);

        icp.Suppress = true;
        trace.Measure($"BulkCopy 1000 rows, {label}, execution suppressed", 300,
            () => harness.Db.GetTable<JournalRow>().BulkCopy(options, rowSets[call++ & 1]));

        icp.Suppress = false;
        trace.Measure($"BulkCopy 1000 rows, {label}, real execution (tx rolled back)", 300, () =>
        {
            using var tx = harness.Db.BeginTransaction();
            harness.Db.GetTable<JournalRow>().BulkCopy(options, rowSets[call++ & 1]);
            tx.Rollback();
        });
    }

    var queries = new ContainsQueries();
    queries.SetSize(1500);
    icp.Suppress = true;
    trace.Measure("Contains 1500 ids, execution suppressed", 3000, () => queries.Run(ContainsMode.ContainsLiterals, harness.Db));
}

static double AllocatedPerCall(int calls, Action action)
{
    action();
    var before = GC.GetAllocatedBytesForCurrentThread();
    for (var i = 0; i < calls; i++)
        action();
    return (GC.GetAllocatedBytesForCurrentThread() - before) / (double)calls;
}

static string Kb(double bytes) => $"{bytes / 1024:F1} KB";

static string Share(int chars, double allocated) => $"{(chars * 2 + 22) / allocated:P0}";
