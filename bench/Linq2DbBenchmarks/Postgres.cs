using BenchmarkDotNet.Attributes;
using LinqToDB;
using LinqToDB.Data;
using LinqToDB.DataProvider.PostgreSQL;
using Npgsql;

namespace Linq2DbBenchmarks;

/// <summary>
/// A dedicated local PostgreSQL 18 container for these benchmarks (see prototype/README.md):
/// <c>docker run -d --name adonet-proto-pg -e POSTGRES_PASSWORD=proto -e POSTGRES_DB=proto -p 55432:5432 postgres:18</c>.
/// Override with the ADONET_PROTO_PG environment variable.
/// </summary>
public static class PgConfig
{
    public static string ConnectionString
        => Environment.GetEnvironmentVariable("ADONET_PROTO_PG")
           ?? "Host=localhost;Port=55432;Username=postgres;Password=proto;Database=proto;Include Error Detail=true";
}

/// <summary>One open Npgsql connection and a DataConnection over it, with a fresh <c>journal</c> table.</summary>
public sealed class PgHarness : IDisposable
{
    private readonly NpgsqlConnection _connection;
    public DataConnection Db { get; }
    public CapturingInterceptor Interceptor { get; } = new() { ReadText = false };

    public PgHarness()
    {
        _connection = new NpgsqlConnection(PgConfig.ConnectionString);
        _connection.Open();

        var provider = PostgreSQLTools.GetDataProvider(PostgreSQLVersion.v15, connection: _connection);
        Db = new DataConnection(new DataOptions().UseConnection(provider, _connection, disposeConnection: false));

        Db.DropTable<JournalRow>(throwExceptionIfNotExists: false);
        Db.CreateTable<JournalRow>();
        Db.AddInterceptor(Interceptor);
    }

    public void Truncate() => Db.Execute("TRUNCATE TABLE journal");

    public int Count() => Db.Execute<int>("SELECT COUNT(*)::int FROM journal");

    public void Dispose()
    {
        Db.DropTable<JournalRow>(throwExceptionIfNotExists: false);
        Db.Dispose();
        _connection.Dispose();
    }
}

/// <summary>
/// The 1,000-row journal BulkCopy (MultipleRows, inline literals: Akka.Persistence.Sql's default on PostgreSQL) against a
/// local PostgreSQL 18 container. Each call is BEGIN, BulkCopy, COMMIT, then <c>TRUNCATE journal</c> so the table doesn't
/// grow; the truncate is the same cost for every build. <see cref="Async"/> = true is the path Akka actually uses
/// (BulkCopyAsync).
/// </summary>
[MemoryDiagnoser]
public class PostgresBulkCopyBenchmarks
{
    private PgHarness _harness = null!;
    private List<JournalRow>[] _rowSets = null!;
    private int _call;
    private BulkCopyOptions _options = null!;

    /// <summary>0 means linq2db's PostgreSQL default (327,670 chars).</summary>
    [Params(0, 35_000)]
    public int MaxSqlLength { get; set; }

    [Params(false, true)]
    public bool Async { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _harness = new PgHarness();
        _rowSets = [Rows.Journal(1000), Rows.Journal(1000, startOrdering: 1_000_000)];
        _options = BulkCopyBenchmarks.Options(MaxSqlLength);
        Run().GetAwaiter().GetResult();
    }

    [GlobalCleanup]
    public void Cleanup() => _harness.Dispose();

    [Benchmark]
    public async Task<long> Run()
    {
        var rows = _rowSets[_call++ & 1];
        long copied;

        await using (var tx = await _harness.Db.BeginTransactionAsync())
        {
            copied = Async
                ? (await _harness.Db.GetTable<JournalRow>().BulkCopyAsync(_options, rows)).RowsCopied
                : _harness.Db.GetTable<JournalRow>().BulkCopy(_options, rows).RowsCopied;
            await tx.CommitAsync();
        }

        _harness.Truncate();
        return copied;
    }
}
