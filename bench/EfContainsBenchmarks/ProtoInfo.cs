namespace System.Data.Common;

/// <summary>Which build is running: the NuGet packages, or the prototype forks (and which switches are on).</summary>
public static class ProtoInfo
{
    public static string Describe()
#if PROTOTYPE
        => "PROTOTYPE forks (" + System.Data.Common.Proto.ProtoSwitches.Describe() + ")";
#else
        => "NuGet packages (EF Core 10.0.12, Microsoft.Data.Sqlite 10.0.12)";
#endif
}
