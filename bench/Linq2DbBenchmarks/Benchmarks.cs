using BenchmarkDotNet.Attributes;
using LinqToDB;
using LinqToDB.Data;

namespace Linq2DbBenchmarks;

public enum ContainsMode
{
    /// <summary><c>WHERE Id &gt; @lower</c>: no collection, the cached-query floor.</summary>
    ScalarBaseline,

    /// <summary><c>WHERE Id IN (1, 2, 3, ...)</c>: linq2db's default for a local collection (inline literals).</summary>
    ContainsLiterals,
}

public sealed class ContainsQueries
{
    public List<int> Ids = [];
    public int Lower;

    public List<Item> Run(ContainsMode mode, DataConnection db) => mode == ContainsMode.ScalarBaseline
        ? db.GetTable<Item>().Where(i => i.Id > Lower).ToList()
        : db.GetTable<Item>().Where(i => Ids.Contains(i.Id)).ToList();

    /// <summary>Ids spread across the table so a real execution returns exactly <paramref name="size"/> rows.</summary>
    public void SetSize(int size)
    {
        var step = Math.Max(1, Harness.RowCount / size);
        Ids = Enumerable.Range(0, size).Select(i => 1 + i * step).ToList();
        Lower = Harness.RowCount - size;
    }
}

/// <summary>
/// Per-call cost of <c>.Where(i =&gt; ids.Contains(i.Id))</c> in linq2db 6.5.1. Execute=false suppresses
/// execution through a command interceptor, so the numbers cover linq2db's own work.
/// </summary>
[MemoryDiagnoser]
public class ContainsBenchmarks
{
    private Harness _harness = null!;
    private readonly ContainsQueries _queries = new();

    [Params(ContainsMode.ScalarBaseline, ContainsMode.ContainsLiterals)]
    public ContainsMode Mode { get; set; }

    [Params(3, 50, 500, 1500)]
    public int ListSize { get; set; }

    [Params(false, true)]
    public bool Execute { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _harness = new Harness();
        _harness.Interceptor.Suppress = !Execute;
        _queries.SetSize(ListSize);
        _queries.Run(Mode, _harness.Db);
    }

    [GlobalCleanup]
    public void Cleanup() => _harness.Dispose();

    [Benchmark]
    public int Query() => _queries.Run(Mode, _harness.Db).Count;
}

/// <summary>
/// The 1,000-row journal BulkCopy against an on-disk SQLite file, committed every call like a real journal write.
/// Each call is: BEGIN, BulkCopy, COMMIT (with SQLite's default synchronous=FULL, so the commit syncs to disk), then
/// <c>DELETE FROM journal</c> so the table doesn't grow across invocations. The delete is the same small cost for
/// every build being compared. The database lives next to the benchmark (D: drive), not in the system temp folder.
/// </summary>
[MemoryDiagnoser]
public class OnDiskBulkCopyBenchmarks
{
    private Harness _harness = null!;
    private List<JournalRow>[] _rowSets = null!;
    private int _call;
    private BulkCopyOptions _options = null!;

    /// <summary>0 means linq2db's default (1,000,000 chars for SQLite, so one statement).</summary>
    [Params(0, 35_000)]
    public int MaxSqlLength { get; set; }

    /// <summary>DELETE is SQLite's default rollback journal; WAL is the common recommendation for write-heavy apps.</summary>
    [Params("DELETE", "WAL")]
    public string JournalMode { get; set; } = "DELETE";

    public static string DatabasePath(string journalMode, int maxSqlLength)
        => Path.Combine(AppContext.BaseDirectory, $"ondisk-{journalMode}-{maxSqlLength}.db");

    [GlobalSetup]
    public void Setup()
    {
        _harness = new Harness(DatabasePath(JournalMode, MaxSqlLength), JournalMode);
        _harness.Interceptor.ReadText = false;
        _rowSets = [Rows.Journal(1000), Rows.Journal(1000, startOrdering: 1_000_000)];
        _options = BulkCopyBenchmarks.Options(MaxSqlLength);
        Run();
    }

    [GlobalCleanup]
    public void Cleanup() => _harness.Dispose();

    [Benchmark]
    public long Run()
    {
        var rows = _rowSets[_call++ & 1];

        long copied;
        using (var tx = _harness.Db.BeginTransaction())
        {
            copied = _harness.Db.GetTable<JournalRow>().BulkCopy(_options, rows).RowsCopied;
            tx.Commit();
        }

        _harness.Db.GetTable<JournalRow>().Delete();
        return copied;
    }
}

/// <summary>
/// BulkCopy with BulkCopyType.MultipleRows (the multi-row INSERT path Akka.Persistence.Sql uses for untagged
/// batches), with linq2db's default MaxSqlLength (100,000 chars, so every full batch is a large-object-heap
/// string) vs a cap that keeps each command under the ~42.5K-char LOH threshold.
/// Execute=true runs each copy inside a transaction that is rolled back, so the table never grows.
/// </summary>
[MemoryDiagnoser]
public class BulkCopyBenchmarks
{
    public const int LohSafeSqlLength = 40_000;

    private Harness _harness = null!;
    private List<JournalRow>[] _rowSets = null!;
    private int _call;
    private BulkCopyOptions _options = null!;

    [Params(100, 1000)]
    public int RowCount { get; set; }

    /// <summary>0 means linq2db's default (100,000 chars for the base provider).</summary>
    [Params(0, LohSafeSqlLength, 35_000)]
    public int MaxSqlLength { get; set; }

    [Params(false, true)]
    public bool Execute { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _harness = new Harness();
        _harness.Interceptor.Suppress = !Execute;
        _harness.Interceptor.ReadText = false;
        // Two row sets with different keys, alternated per call. linq2db reuses its DbCommand, and
        // Microsoft.Data.Sqlite skips re-preparing when CommandText is set to an equal string. With identical rows
        // every call, SQLite would never re-parse the SQL. Real journal writes never repeat, so neither do we.
        _rowSets = [Rows.Journal(RowCount), Rows.Journal(RowCount, startOrdering: 1_000_000)];
        _options = Options(MaxSqlLength);
        Run();
    }

    public static BulkCopyOptions Options(int maxSqlLength) => new(
        BulkCopyType: BulkCopyType.MultipleRows,
        MaxSqlLengthForBatch: maxSqlLength == 0 ? null : maxSqlLength);

    [GlobalCleanup]
    public void Cleanup() => _harness.Dispose();

    [Benchmark]
    public long Run()
    {
        var rows = _rowSets[_call++ & 1];

        if (!Execute)
            return _harness.Db.GetTable<JournalRow>().BulkCopy(_options, rows).RowsCopied;

        using var tx = _harness.Db.BeginTransaction();
        var copied = _harness.Db.GetTable<JournalRow>().BulkCopy(_options, rows).RowsCopied;
        tx.Rollback();
        return copied;
    }
}
