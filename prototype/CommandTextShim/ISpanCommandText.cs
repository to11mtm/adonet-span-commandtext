namespace System.Data.Common.Proto;

/// <summary>
/// Prototype stand-in for the proposed
/// <c>public virtual void DbCommand.SetCommandText(ReadOnlySpan&lt;char&gt; commandText)</c>.
/// </summary>
/// <remarks>
/// Contract (copy semantics): the implementation must be finished with <paramref name="commandText"/> before
/// returning, so the caller may return the buffer to a pool as soon as the call returns. Reading
/// <see cref="DbCommand.CommandText"/> afterwards must still work; the provider may build that string lazily.
/// </remarks>
public interface ISpanCommandText
{
    void SetCommandText(ReadOnlySpan<char> commandText);
}

/// <summary>Prototype feature switches, read once from environment variables, so one build can run every layer.</summary>
public static class ProtoSwitches
{
    /// <summary><c>PROTO_SQLITE_POOL=1</c>: Microsoft.Data.Sqlite rents its UTF-8 SQL buffer from ArrayPool.</summary>
    public static readonly bool SqlitePooledUtf8 = Read("PROTO_SQLITE_POOL");

    /// <summary><c>PROTO_L2D_BUILDER=1</c>: linq2db MultipleRows builds batches in a reused pooled char buffer.</summary>
    public static readonly bool Linq2DbPooledBuilder = Read("PROTO_L2D_BUILDER");

    /// <summary><c>PROTO_SPAN=1</c>: linq2db passes the batch as a span via <see cref="ISpanCommandText"/> (needs PROTO_L2D_BUILDER).</summary>
    public static readonly bool SpanCommandText = Read("PROTO_SPAN");

    /// <summary>
    /// <c>PROTO_NPGSQL_PARSE=1</c>: Npgsql's SQL parser skips copying a single, parameterless statement into its cached
    /// rewrite builder when the copy is thrown away anyway.
    /// </summary>
    public static readonly bool NpgsqlSkipParserCopy = Read("PROTO_NPGSQL_PARSE");

    /// <summary>
    /// <c>PROTO_L2D_LAZYRESET=1</c>: linq2db MultipleRows skips the <c>Length = HeaderSize</c> reset after the final batch
    /// (the reset runs lazily before the next row), fix option A. No new API.
    /// </summary>
    public static readonly bool Linq2DbLazyReset = Read("PROTO_L2D_LAZYRESET");

    /// <summary>
    /// <c>PROTO_EF_SPAN=1</c>: EF Core renders SQL for commands it won't cache (literal IN lists, Constant mode) into
    /// pooled buffers and passes it via <see cref="ISpanCommandText"/>; CommandText/LogCommandText become lazy.
    /// </summary>
    public static readonly bool EfSpanCommandText = Read("PROTO_EF_SPAN");

    private static bool Read(string name) => Environment.GetEnvironmentVariable(name) == "1";

    public static string Describe()
        => $"sqlitePool={SqlitePooledUtf8} l2dBuilder={Linq2DbPooledBuilder} span={SpanCommandText} npgsqlParse={NpgsqlSkipParserCopy} l2dLazyReset={Linq2DbLazyReset} efSpan={EfSpanCommandText}";
}
