using BenchmarkDotNet.Attributes;

namespace EfContainsBenchmarks;

/// <summary>
/// Per-call cost of <c>.Where(i =&gt; ids.Contains(i.Id))</c> in EF Core 10, by collection translation mode.
///
/// With <see cref="Execute"/> = false the interceptor suppresses execution, so the numbers cover EF's own work:
/// the RelationalCommandCache lookup, and when the cache is bypassed, SqlNullabilityProcessor + QuerySqlGenerator
/// + the CommandText string. With <see cref="Execute"/> = true SQLite actually runs the query, which shows how
/// big EF's share is relative to a real (in-memory) round trip.
/// </summary>
[MemoryDiagnoser]
public class ContainsBenchmarks
{
    private Harness _harness = null!;
    private readonly Queries _queries = new();
    private BenchContext _context = null!;

    [Params(Mode.ScalarBaseline, Mode.MultipleParameters, Mode.Parameter, Mode.Constant)]
    public Mode Mode { get; set; }

    [Params(3, 50, 500, 1500)]
    public int ListSize { get; set; }

    [Params(false, true)]
    public bool Execute { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _harness = new Harness();
        var (context, interceptor) = _harness.Get(Mode);
        _context = context;
        interceptor.Suppress = !Execute;
        _queries.SetSize(ListSize);

        // Warm EF's compiled-query cache so the measurement starts from steady state.
        _queries.Run(Mode, _context);
    }

    [GlobalCleanup]
    public void Cleanup() => _harness.Dispose();

    [Benchmark]
    public int Query() => _queries.Run(Mode, _context).Count;
}
