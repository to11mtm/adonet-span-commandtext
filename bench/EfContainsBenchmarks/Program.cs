using BenchmarkDotNet.Running;
using EfContainsBenchmarks;

if (args.Contains("--check-large-real"))
{
    LargeContainsReal.Check();
    return;
}

if (args.Contains("--trace-large"))
{
    LargeContains.Trace();
    return;
}

if (args.Contains("--verify"))
{
    Verify();
    return;
}

BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);

// Checks the claims the benchmark rests on without needing to read EF's source:
//  - "same instance" across two identical executions means EF served the SQL from RelationalCommandCache;
//    a new instance with identical text means it regenerated the SQL for no reason.
//  - "same text, other size" compares a list size in the same padding bucket (e.g. 41 vs 50 both pad to 50),
//    i.e. a call that a bucket-keyed cache could have served.
//  - rows returned with real execution, as a correctness check on the queries themselves.
static void Verify()
{
    using var harness = new Harness();
    var queries = new Queries();

    Console.WriteLine($"{"Mode",-20} {"Size",5} {"SqlChars",9} {"DbParams",8} {"SameInstance",12} {"SameTextAsSize",15} {"Rows",5}");

    foreach (var mode in Enum.GetValues<Mode>())
    {
        foreach (var size in new[] { 3, 50, 500, 1500 })
        {
            var (context, interceptor) = harness.Get(mode);

            interceptor.Suppress = true;
            queries.SetSize(size);
            queries.Run(mode, context);
            var first = interceptor.LastCommandText!;
            var parameterCount = interceptor.LastParameterCount;
            queries.Run(mode, context);
            var second = interceptor.LastCommandText!;

            // A smaller list that should land in the same bucket as `size` under EF's default padding.
            var sibling = size switch { 3 => 3, 50 => 41, 500 => 451, _ => 1401 };
            queries.SetSize(sibling);
            queries.Run(mode, context);
            var siblingText = interceptor.LastCommandText!;

            interceptor.Suppress = false;
            queries.SetSize(size);
            var rows = queries.Run(mode, context).Count;

            var sameText = sibling == size ? "n/a" : (siblingText == first ? $"yes ({sibling})" : $"no ({sibling})");
            Console.WriteLine(
                $"{mode,-20} {size,5} {first.Length,9} {parameterCount,8} {ReferenceEquals(first, second),12} {sameText,15} {rows,5}");
        }
    }

    Console.WriteLine();
    Console.WriteLine("Sample SQL (MultipleParameters, size 3):");
    var (ctx, icp) = harness.Get(Mode.MultipleParameters);
    icp.Suppress = true;
    queries.SetSize(3);
    queries.Run(Mode.MultipleParameters, ctx);
    Console.WriteLine(icp.LastCommandText);
}
