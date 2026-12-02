namespace Linq2DbBenchmarks;

public static partial class BuildInfo
{
    static partial void Prototype(ref string description)
        => description = $"PROTOTYPE forks ({System.Data.Common.Proto.ProtoSwitches.Describe()})";
}
