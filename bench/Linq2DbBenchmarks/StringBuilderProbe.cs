using System.Text;

namespace Linq2DbBenchmarks;

/// <summary>
/// Isolates what <c>MultipleRowsHelper.Execute()</c> does after each batch: <c>sb.ToString()</c> and then
/// <c>sb.Length = HeaderSize</c>. Measures each step's allocation on a builder grown the way BulkCopy grows it
/// (many small appends, so it's a chain of chunks).
/// </summary>
public static class StringBuilderProbe
{
    public static void Run()
    {
        Console.WriteLine("StringBuilder probe (bytes allocated by each step)");
        Console.WriteLine($"{"Chars",8} {"Append chunks",14} {"ToString()",11} {"Length=header",14} {"2nd batch append",17}");

        foreach (var chars in new[] { 40_000, 425_946 })
        {
            var piece = new string('x', 53); // roughly one literal + comma

            var sb = new StringBuilder();
            sb.Append("INSERT INTO [journal] (...) VALUES\n");
            var header = sb.Length;

            var a0 = GC.GetAllocatedBytesForCurrentThread();
            while (sb.Length < chars)
                sb.Append(piece);
            var a1 = GC.GetAllocatedBytesForCurrentThread();
            _ = sb.ToString();
            var a2 = GC.GetAllocatedBytesForCurrentThread();
            sb.Length = header;
            var a3 = GC.GetAllocatedBytesForCurrentThread();
            while (sb.Length < chars)
                sb.Append(piece);
            var a4 = GC.GetAllocatedBytesForCurrentThread();

            Console.WriteLine($"{chars,8:N0} {a1 - a0,14:N0} {a2 - a1,11:N0} {a3 - a2,14:N0} {a4 - a3,17:N0}");
        }

        Console.WriteLine();
    }
}
