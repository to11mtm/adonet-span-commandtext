namespace Linq2DbBenchmarks;

/// <summary>Says which build is running: NuGet packages (baseline) or the prototype forks, and their switches.</summary>
public static partial class BuildInfo
{
    public static string Describe() => DescribeCore();

    static partial void Prototype(ref string description);

    private static string DescribeCore()
    {
        var description = "baseline (linq2db 6.5.1 + Microsoft.Data.Sqlite 10.0.12 packages)";
        Prototype(ref description);
        return description;
    }
}
