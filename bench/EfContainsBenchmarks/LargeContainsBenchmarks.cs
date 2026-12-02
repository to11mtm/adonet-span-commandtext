using Microsoft.EntityFrameworkCore;
using BenchmarkDotNet.Attributes;
using Linq2DbBenchmarks;

namespace EfContainsBenchmarks;

/// <summary>
/// EF's per-execution literal SQL: <c>.Contains</c> with a large list in <see cref="Mode.Constant"/> (the same SQL EF
/// produces for <c>EF.Constant(list)</c>, and on SQL Server when a list exceeds the 2,100-parameter limit and JSON
/// isn't available). The text contains the values, so EF can't cache it; large lists push it onto the LOH.
/// Execution is suppressed by the interceptor, so the numbers are EF's own work.
/// </summary>
[MemoryDiagnoser]
public class LargeContainsBenchmarks
{
    Harness _harness = null!;
    readonly Queries _queries = new();
    BenchContext _context = null!;

    [Params(1500, 10_000, 50_000)]
    public int ListSize { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _harness = new Harness();
        var (context, interceptor) = _harness.Get(Mode.Constant);
        _context = context;
        interceptor.Suppress = true;
        _queries.SetSize(ListSize);
        _queries.Run(Mode.Constant, _context);
    }

    [GlobalCleanup]
    public void Cleanup() => _harness.Dispose();

    [Benchmark]
    public int ConstantContains() => _queries.Run(Mode.Constant, _context).Count;
}

public static class LargeContains
{
    /// <summary>100 ids that exist, then ids past the end of the table.</summary>
    public static List<int> Ids(int size) => Enumerable.Range(1, 100).Concat(Enumerable.Range(Harness.RowCount + 1, size - 100)).ToList();

    public static void Trace()
    {
        using var harness = new Harness();
        using var trace = new AllocationTrace();
        var (context, interceptor) = harness.Get(Mode.Constant);
        interceptor.Suppress = true;
        var queries = new Queries();
        foreach (var size in new[] { 10_000, 50_000 })
        {
            queries.SetSize(size);
            queries.Run(Mode.Constant, context);
            Console.WriteLine($"Constant mode, {size} ids: SQL = {interceptor.LastCommandText!.Length:N0} chars");
            trace.Measure($"EF Contains Constant {size} ids (execution suppressed)", size == 10_000 ? 300 : 60, () => queries.Run(Mode.Constant, context));
        }
    }
}

/// <summary>
/// The realistic version: real SQLite execution and no interceptor (an interceptor forces EF to build the log text).
/// Only the first 100 ids exist, so each query returns 100 rows and the cost is the SQL, not materialization.
/// </summary>
[MemoryDiagnoser]
public class LargeContainsRealBenchmarks
{
    Harness _harness = null!;
    BenchContext _context = null!;
    List<int> _ids = [];

    [Params(10_000, 50_000)]
    public int ListSize { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _harness = new Harness(interceptors: false);
        _context = _harness.Get(Mode.Constant).Context;
        _ids = LargeContains.Ids(ListSize);
        Query();
    }

    [GlobalCleanup]
    public void Cleanup() => _harness.Dispose();

    [Benchmark]
    public int Query()
    {
        var ids = _ids;
        return _context.Items.AsNoTracking().Where(i => ids.Contains(i.Id)).ToList().Count;
    }
}

public static partial class LargeContainsReal
{
    /// <summary>Correctness + allocation-by-type for the realistic case (run once per build/switch set).</summary>
    public static void Check()
    {
        Console.WriteLine($"Build: {System.Data.Common.ProtoInfo.Describe()}");
        using var harness = new Harness(interceptors: false);
        var context = harness.Get(Mode.Constant).Context;
        using var trace = new Linq2DbBenchmarks.AllocationTrace();
        foreach (var size in new[] { 10_000, 50_000 })
        {
            var ids = LargeContains.Ids(size);
            var rows = context.Items.AsNoTracking().Where(i => ids.Contains(i.Id)).OrderBy(i => i.Id).ToList();
            Console.WriteLine($"{size} ids: rows={rows.Count}, first={rows[0].Id}, last={rows[^1].Id}, sum(Value)={rows.Sum(r => (long)r.Value)}");
            trace.Measure($"EF Contains Constant {size} ids, real execution, no interceptor", size == 10_000 ? 300 : 60,
                () => context.Items.AsNoTracking().Where(i => ids.Contains(i.Id)).ToList());
        }
    }
}
