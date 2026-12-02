using System.Text;
using BenchmarkDotNet.Attributes;

namespace Linq2DbBenchmarks;

/// <summary>Candidate fixes for linq2db's <c>MultipleRowsHelper</c> builder reset (see the linq2db issue draft).</summary>
public enum ResetStrategy
{
    /// <summary>linq2db 6.5.1 today: a new builder per BulkCopy call, <c>Length = HeaderSize</c> after every batch, including the last.</summary>
    Baseline,

    /// <summary>A: skip the reset after the final batch (reset lazily, only when another row is about to be appended).</summary>
    A_LazyReset,

    /// <summary>B: reuse one builder across calls via a one-slot cache, dropped if its capacity exceeds 128K chars.</summary>
    B_Reuse128K,

    /// <summary>B: as above with a 2M-char cap (what the end-to-end prototype used).</summary>
    B_Reuse2M,

    /// <summary>C: A + B (2M cap).</summary>
    C_LazyAndReuse2M,

    /// <summary>D: a single-chunk builder per call, presized from the largest batch of the previous call plus 1/8 (room for the overflowing row), a static hint.</summary>
    D_Presized,

    /// <summary>E: never shrink across chunks: start a fresh builder for each batch and re-append the header.</summary>
    E_FreshPerBatch,
}

/// <summary>
/// BCL-only reproduction of linq2db 6.5.1's MultipleRows BulkCopy builder pattern (BasicBulkCopy.MultipleRowsCopyHelper +
/// MultipleRowsHelper.Execute): header, then per row ~8 literal appends with ',' and <c>Length--</c>, the over-limit rollback
/// <c>Length = LastRowStringIndex</c> and re-add, and per batch AppendLine + ToString + reset. 1,000 journal-shaped rows
/// (~426 chars each). No database: this isolates the builder's own allocations from linq2db and the provider.
/// </summary>
[MemoryDiagnoser]
public class StringBuilderResetBenchmarks
{
    /// <summary>SQLite's linq2db MaxSqlLength; 0 in <see cref="MaxSqlLength"/> means this.</summary>
    public const int DefaultMaxSqlLength = 1_000_000;

    const string Header =
        "INSERT INTO [journal]\n(\n\t[ordering],\n\t[persistence_id],\n\t[sequence_number],\n\t[created],\n\t[manifest],\n\t[payload],\n\t[identifier],\n\t[writer_uuid]\n)\nVALUES\n";

    static readonly string HexPayload = "X'" + string.Concat(Enumerable.Range(0, 128).Select(i => i.ToString("X2"))) + "'";

    [Params(
        ResetStrategy.Baseline,
        ResetStrategy.A_LazyReset,
        ResetStrategy.B_Reuse128K,
        ResetStrategy.B_Reuse2M,
        ResetStrategy.C_LazyAndReuse2M,
        ResetStrategy.D_Presized,
        ResetStrategy.E_FreshPerBatch)]
    public ResetStrategy Strategy;

    [Params(0, 35_000, 40_000)]
    public int MaxSqlLength;

    public int RowCount = 1000;

    StringBuilder? _cache;
    int _presizeHint;

    [Benchmark]
    public long BulkCopy() => Run(Strategy, MaxSqlLength == 0 ? DefaultMaxSqlLength : MaxSqlLength, out _);

    public long Run(ResetStrategy strategy, int maxSqlLength, out int statements)
    {
        var lazy = strategy is ResetStrategy.A_LazyReset or ResetStrategy.C_LazyAndReuse2M;
        var reuseCap = strategy switch
        {
            ResetStrategy.B_Reuse128K => 128 * 1024,
            ResetStrategy.B_Reuse2M or ResetStrategy.C_LazyAndReuse2M => 2_000_000,
            _ => 0,
        };

        var sb = reuseCap > 0
            ? Interlocked.Exchange(ref _cache, null) ?? new StringBuilder()
            : strategy == ResetStrategy.D_Presized && _presizeHint > 0
                ? new StringBuilder(_presizeHint)
                : new StringBuilder();

        sb.Append(Header);
        var headerSize = sb.Length;
        var count = 0;
        var maxBatch = 0;
        long total = 0;
        var stmts = 0;

        for (var i = 0; i < RowCount; i++)
        {
            var lastRowStringIndex = sb.Length;
            AppendRow(sb, i);
            count++;

            if (sb.Length > maxSqlLength)
            {
                var isSingle = count == 1;
                if (!isSingle)
                {
                    sb.Length = lastRowStringIndex; // the over-limit rollback (BasicBulkCopy)
                    count--;
                }

                Flush(ref sb, isFinal: false);

                if (!isSingle)
                {
                    AppendRow(sb, i);
                    count++;
                }
            }
        }

        if (count > 0)
            Flush(ref sb, isFinal: true);

        if (reuseCap > 0 && sb.Capacity <= reuseCap)
        {
            sb.Clear();
            Interlocked.Exchange(ref _cache, sb);
        }

        if (strategy == ResetStrategy.D_Presized)
            _presizeHint = Math.Max(_presizeHint, maxBatch + maxBatch / 8); // room for the row that overflows the cap before rollback

        statements = stmts;
        return total;

        void Flush(ref StringBuilder builder, bool isFinal)
        {
            builder.Length--; // finishFunction: drop the trailing ','
            var sql = builder.AppendLine().ToString();
            total += sql.Length;
            maxBatch = Math.Max(maxBatch, sql.Length);
            stmts++;
            count = 0;

            if (strategy == ResetStrategy.E_FreshPerBatch)
            {
                if (!isFinal)
                    builder = new StringBuilder().Append(Header);
                return;
            }

            if (lazy && isFinal)
                return;

            builder.Length = headerSize;
        }
    }

    static void AppendRow(StringBuilder sb, int i)
    {
        // Same shape as BasicBulkCopy's MultipleRows row: '(' + BuildColumns (value + ',' each, then Length--) + "),".
        sb.Append('(');
        sb.Append(1_000_000L + i).Append(',');
        sb.Append("'shard-region-entity-").Append((i % 50).ToString("D4")).Append('\'').Append(',');
        sb.Append(i).Append(',');
        sb.Append(638_700_000_000_000_000L + i).Append(',');
        sb.Append("'Akka.Persistence.Sql.Tests.SomeEvent, Akka.Persistence.Sql.Tests'").Append(',');
        sb.Append(HexPayload).Append(',');
        sb.Append(9).Append(',');
        sb.Append("'6d1f3c2e-9a4b-4b2a-8f6e-1c2d3e4f5a6b'").Append(',');
        sb.Length--;
        sb.Append("),");
    }

    /// <summary>
    /// Quick check (<c>--sb-reset-check</c>): statement count, SQL produced and steady-state bytes allocated per call for each
    /// strategy, with the bytes that are not the SQL strings themselves (the builder's own overhead).
    /// </summary>
    public static void Check()
    {
        Console.WriteLine($"{"Strategy",-18} {"Cap",9} {"Stmts",5} {"SQL chars",10} {"Alloc/call",12} {"Builder overhead",17}");
        foreach (var cap in new[] { 0, 35_000, 40_000 })
        {
            foreach (var strategy in Enum.GetValues<ResetStrategy>())
            {
                var bench = new StringBuilderResetBenchmarks();
                var max = cap == 0 ? DefaultMaxSqlLength : cap;
                for (var warm = 0; warm < 3; warm++)
                    bench.Run(strategy, max, out _);

                const int calls = 20;
                long chars = 0;
                var statements = 0;
                var before = GC.GetAllocatedBytesForCurrentThread();
                for (var call = 0; call < calls; call++)
                    chars = bench.Run(strategy, max, out statements);
                var perCall = (GC.GetAllocatedBytesForCurrentThread() - before) / calls;

                // Each string costs ~(22 + 2 * length) bytes; the rest is the builder.
                var stringBytes = chars * 2 + statements * 22L;
                Console.WriteLine($"{strategy,-18} {(cap == 0 ? "default" : cap.ToString("N0")),9} {statements,5} {chars,10:N0} {perCall,12:N0} {perCall - stringBytes,17:N0}");
            }

            Console.WriteLine();
        }
    }
}
