using System.Collections.Concurrent;
using System.Diagnostics.Tracing;

namespace Linq2DbBenchmarks;

/// <summary>
/// In-process listener for the runtime's GC events, so no dotnet-trace install is needed.
/// <list type="bullet">
/// <item><c>GCAllocationTick</c>: a sample roughly every 100 KB allocated, carrying the type that crossed the
/// threshold and which heap it went to. Summed over many calls, it gives a statistical breakdown of allocation by type.</item>
/// <item><c>GCStart</c>: generation and reason for every collection, to explain what triggers Gen2 GCs.</item>
/// </list>
/// </summary>
public sealed class AllocationTrace : EventListener
{
    private const EventKeywords GcKeyword = (EventKeywords)0x1;

    private readonly ConcurrentDictionary<(string Type, string Heap), (long Samples, long Bytes)> _ticks = new();
    private readonly ConcurrentDictionary<(int Generation, string Reason), int> _gcs = new();
    private readonly ConcurrentDictionary<long, int> _largeObjectSizes = new();
    private volatile bool _recording;

    protected override void OnEventSourceCreated(EventSource source)
    {
        if (source.Name == "Microsoft-Windows-DotNETRuntime")
            EnableEvents(source, EventLevel.Verbose, GcKeyword);
    }

    protected override void OnEventWritten(EventWrittenEventArgs e)
    {
        if (!_recording || e.EventName is null || e.Payload is null)
            return;

        if (e.EventName.StartsWith("GCAllocationTick", StringComparison.Ordinal))
        {
            var type = Get(e, "TypeName") as string ?? "?";
            var kind = Convert.ToInt32(Get(e, "AllocationKind") ?? 0);
            var heap = kind switch { 1 => "LOH", 2 => "POH", _ => "SOH" };
            var amount = Convert.ToInt64(Get(e, "AllocationAmount64") ?? Get(e, "AllocationAmount") ?? 0L);
            _ticks.AddOrUpdate((type, heap), (1, amount), (_, v) => (v.Samples + 1, v.Bytes + amount));

            // For large-heap samples, also record the size of the object that tipped the tick (V3+ payload).
            if (kind == 1 && Get(e, "ObjectSize") is { } size)
                _largeObjectSizes.AddOrUpdate(Convert.ToInt64(size), 1, (_, c) => c + 1);
        }
        else if (e.EventName.StartsWith("GCStart", StringComparison.Ordinal))
        {
            var generation = Convert.ToInt32(Get(e, "Depth") ?? -1);
            var reason = Convert.ToInt32(Get(e, "Reason") ?? -1) switch
            {
                0 => "AllocSmall",
                1 => "Induced",
                2 => "LowMemory",
                3 => "Empty",
                4 => "AllocLarge",
                5 => "OutOfSpaceSOH",
                6 => "OutOfSpaceLOH",
                7 => "InducedNotForced",
                8 => "Internal",
                9 => "InducedLowMemory",
                10 => "InducedCompacting",
                11 => "LowMemoryHost",
                12 => "PMFullGC",
                13 => "LowMemoryHostBlocking",
                var other => $"Reason{other}",
            };
            _gcs.AddOrUpdate((generation, reason), 1, (_, c) => c + 1);
        }
    }

    private static object? Get(EventWrittenEventArgs e, string name)
    {
        var index = e.PayloadNames?.IndexOf(name) ?? -1;
        return index >= 0 ? e.Payload![index] : null;
    }

    /// <summary>Runs <paramref name="action"/> <paramref name="calls"/> times while recording, then prints the breakdown.</summary>
    public void Measure(string title, int calls, Action action)
    {
        for (var i = 0; i < 5; i++)
            action();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Thread.Sleep(500); // let events from the warmup drain before recording starts

        _ticks.Clear();
        _gcs.Clear();
        _largeObjectSizes.Clear();

        var before = GC.GetAllocatedBytesForCurrentThread();
        _recording = true;
        for (var i = 0; i < calls; i++)
            action();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Thread.Sleep(1500); // runtime events are dispatched asynchronously
        _recording = false;

        var sampledTotal = Math.Max(1, _ticks.Values.Sum(v => v.Bytes));
        Console.WriteLine($"=== {title}: {calls} calls, {allocated / (double)calls / 1024:F1} KB allocated per call (exact)");
        Console.WriteLine($"{"Share",6} {"Heap",4} {"~KB/call",9} {"Samples",7}  Type");
        foreach (var ((type, heap), (samples, bytes)) in _ticks.OrderByDescending(kv => kv.Value.Bytes).Take(15))
        {
            var share = bytes / (double)sampledTotal;
            Console.WriteLine($"{share,6:P0} {heap,4} {share * allocated / calls / 1024,9:F1} {samples,7}  {type}");
        }

        if (!_largeObjectSizes.IsEmpty)
        {
            Console.WriteLine("  LOH objects that tipped a sample (size → count):");
            foreach (var (size, count) in _largeObjectSizes.OrderByDescending(kv => kv.Value).Take(6))
                Console.WriteLine($"    {size,10:N0} bytes × {count}");
        }

        Console.WriteLine("  GCs (generation, reason → count):");
        foreach (var ((generation, reason), count) in _gcs.OrderBy(kv => kv.Key.Generation).ThenByDescending(kv => kv.Value))
            Console.WriteLine($"    gen{generation} {reason,-16} {count,5}  ({count * 1000.0 / calls:F1} per 1000 calls)");
        Console.WriteLine();
    }
}
