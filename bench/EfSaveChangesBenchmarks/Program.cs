using System.Data.Common;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using Linq2DbBenchmarks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

if (args.Contains("--verify"))
{
    SaveChangesModes.Verify();
    return;
}

if (args.Contains("--sqlserver-probe"))
{
    SqlServerProbe.Run();
    return;
}

if (args.Contains("--trace"))
{
    SaveChangesModes.Trace();
    return;
}

BenchmarkSwitcher.FromAssembly(typeof(EfSaveChangesBenchmarks.Harness).Assembly).Run(args);

namespace EfSaveChangesBenchmarks
{
    /// <summary>Same shape as the linq2db benchmarks' journal row: 8 columns, 128-byte payload, DB-generated key.</summary>
    public sealed class JournalEntry
    {
        public long Ordering { get; set; }
        public string PersistenceId { get; set; } = "";
        public long SequenceNumber { get; set; }
        public long Created { get; set; }
        public string Manifest { get; set; } = "";
        public byte[] Payload { get; set; } = [];
        public int Identifier { get; set; }
        public string WriterUuid { get; set; } = "";
    }

    public sealed class JournalContext(DbContextOptions<JournalContext> options) : DbContext(options)
    {
        public DbSet<JournalEntry> Journal => Set<JournalEntry>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            var e = modelBuilder.Entity<JournalEntry>();
            e.ToTable("journal");
            e.HasKey(x => x.Ordering);
            e.Property(x => x.Ordering).ValueGeneratedOnAdd();
        }
    }

    /// <summary>Records the size of every command EF sends (CommandText is already a string, so reading it is free).</summary>
    public sealed class CommandRecorder : DbCommandInterceptor
    {
        public bool Record { get; set; }
        public List<(int Chars, int Parameters)> Commands { get; } = [];

        void Add(DbCommand command)
        {
            if (Record)
                Commands.Add((command.CommandText.Length, command.Parameters.Count));
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Add(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Add(command);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            Add(command);
            return result;
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Add(command);
            return ValueTask.FromResult(result);
        }
    }

    /// <summary>One open in-memory SQLite connection; every SaveChanges runs inside a transaction that is rolled back.</summary>
    public sealed class Harness : IDisposable
    {
        readonly SqliteConnection _connection = new("Data Source=:memory:");
        readonly DbContextOptions<JournalContext> _options;
        public DbContextOptions<JournalContext> Options => _options;
        public CommandRecorder Recorder { get; } = new();

        public Harness(int? maxBatchSize = null)
        {
            _connection.Open();
            _options = new DbContextOptionsBuilder<JournalContext>()
                .UseSqlite(_connection, o => { if (maxBatchSize is { } m) o.MaxBatchSize(m); })
                .AddInterceptors(Recorder)
                .Options;
            using var ctx = new JournalContext(_options);
            ctx.Database.EnsureCreated();
        }

        public static List<JournalEntry> Rows(int count, int salt)
        {
            var payload = Enumerable.Range(0, 128).Select(i => (byte)(i + salt)).ToArray();
            return Enumerable.Range(0, count).Select(i => new JournalEntry
            {
                PersistenceId = $"shard-region-entity-{(i + salt) % 50:D4}",
                SequenceNumber = i + salt,
                Created = 638_700_000_000_000_000L + i,
                Manifest = "Akka.Persistence.Sql.Tests.SomeEvent, Akka.Persistence.Sql.Tests",
                Payload = payload,
                Identifier = 9,
                WriterUuid = "6d1f3c2e-9a4b-4b2a-8f6e-1c2d3e4f5a6b",
            }).ToList();
        }

        /// <summary>The measured unit: new context, AddRange, SaveChanges in a rolled-back transaction.</summary>
        public int Insert(int count, int salt, bool async)
        {
            using var ctx = new JournalContext(_options);
            using var tx = ctx.Database.BeginTransaction();
            ctx.Journal.AddRange(Rows(count, salt));
            var written = async ? ctx.SaveChangesAsync().GetAwaiter().GetResult() : ctx.SaveChanges();
            tx.Rollback();
            return written;
        }

        public long Count()
        {
            using var ctx = new JournalContext(_options);
            return ctx.Journal.LongCount();
        }

        public void Dispose() => _connection.Dispose();
    }

    [MemoryDiagnoser]
    public class SaveChangesBenchmarks
    {
        Harness _harness = null!;
        int _call;

        [Params(100, 1000)]
        public int RowCount { get; set; }

        [Params(false, true)]
        public bool Async { get; set; }

        [GlobalSetup]
        public void Setup() => _harness = new Harness();

        [GlobalCleanup]
        public void Cleanup() => _harness.Dispose();

        [Benchmark]
        public int SaveChanges() => _harness.Insert(RowCount, _call++ & 1, Async);
    }
}

public static class SaveChangesModes
{
    /// <summary>Commands, SQL sizes and parameter counts for one SaveChanges, plus a row-count sanity check.</summary>
    public static void Verify()
    {
        foreach (var count in new[] { 100, 1000 })
        {
            using var harness = new EfSaveChangesBenchmarks.Harness();
            harness.Recorder.Record = true;
            using (var ctx = new EfSaveChangesBenchmarks.JournalContext(harness.Options))
            {
                ctx.Journal.AddRange(EfSaveChangesBenchmarks.Harness.Rows(count, 0));
                var written = ctx.SaveChanges();
                var ids = ctx.Journal.Local.Select(e => e.Ordering).ToList();
                Console.WriteLine($"{count} rows: SaveChanges wrote {written}, keys {ids.Min()}..{ids.Max()} (distinct {ids.Distinct().Count()})");
            }
            harness.Recorder.Record = false;
            var cmds = harness.Recorder.Commands;
            Console.WriteLine($"  commands={cmds.Count}, largest={cmds.Max(c => c.Chars):N0} chars, total={cmds.Sum(c => c.Chars):N0} chars, params per command max={cmds.Max(c => c.Parameters)}, rows in table={harness.Count()}");
            Console.WriteLine($"  sizes: {string.Join(", ", cmds.GroupBy(c => (c.Chars, c.Parameters)).Select(g => $"{g.Count()}× {g.Key.Chars:N0} chars/{g.Key.Parameters} params"))}");
        }

    }

    /// <summary>Allocation by type (GCAllocationTick sampling) for 1,000-row and 100-row SaveChanges.</summary>
    public static void Trace()
    {
        using var harness = new EfSaveChangesBenchmarks.Harness();
        using var trace = new AllocationTrace();
        var call = 0;
        trace.Measure("EF SaveChanges 1000 rows (sync, rolled back)", 150, () => harness.Insert(1000, call++ & 1, async: false));
        trace.Measure("EF SaveChanges 100 rows (sync, rolled back)", 1500, () => harness.Insert(100, call++ & 1, async: false));
    }
}
