using System.Collections;
using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace EfContainsBenchmarks;

public sealed class Item
{
    public int Id { get; set; }
    public int Value { get; set; }
}

/// <summary>How EF should translate a parameterized collection, plus a no-collection baseline.</summary>
public enum Mode
{
    /// <summary>No collection at all: <c>WHERE Id &gt; @lo</c>. The floor for a cached query.</summary>
    ScalarBaseline,

    /// <summary>EF10 default: <c>IN (@ids1..@idsN)</c> padded to a bucket size.</summary>
    MultipleParameters,

    /// <summary>One JSON parameter, <c>json_each(@ids)</c> on SQLite. The SQL doesn't depend on list size.</summary>
    Parameter,

    /// <summary>Inline literals, <c>IN (1, 2, 3, ...)</c>. Closest to linq2db's default.</summary>
    Constant,
}

public sealed class BenchContext(DbContextOptions<BenchContext> options) : DbContext(options)
{
    public DbSet<Item> Items => Set<Item>();
}

/// <summary>
/// Records the last command EF built. When <see cref="Suppress"/> is set it also skips execution, so the
/// measurement covers EF's pipeline (cache lookup, SQL generation, DbCommand setup) and not SQLite.
/// </summary>
public sealed class CapturingInterceptor : DbCommandInterceptor
{
    public bool Suppress { get; set; }
    public string? LastCommandText { get; private set; }
    public int LastParameterCount { get; private set; }

    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        LastCommandText = command.CommandText;
        LastParameterCount = command.Parameters.Count;
        return Suppress ? InterceptionResult<DbDataReader>.SuppressWithResult(EmptyReader.Instance) : result;
    }
}

/// <summary>A reusable, allocation-free reader with zero rows. Dispose is a no-op so one instance serves every call.</summary>
public sealed class EmptyReader : DbDataReader
{
    public static readonly EmptyReader Instance = new();

    public override bool Read() => false;
    public override Task<bool> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(false);
    public override bool NextResult() => false;
    public override int FieldCount => 2;
    public override bool HasRows => false;
    public override bool IsClosed => false;
    public override int RecordsAffected => -1;
    public override int Depth => 0;
    public override void Close() { }
    protected override void Dispose(bool disposing) { }
    public override ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public override string GetName(int ordinal) => ordinal == 0 ? "Id" : "Value";
    public override int GetOrdinal(string name) => name == "Id" ? 0 : 1;
    public override Type GetFieldType(int ordinal) => typeof(int);
    public override string GetDataTypeName(int ordinal) => "INTEGER";

    public override object this[int ordinal] => throw new NotSupportedException();
    public override object this[string name] => throw new NotSupportedException();
    public override bool GetBoolean(int ordinal) => throw new NotSupportedException();
    public override byte GetByte(int ordinal) => throw new NotSupportedException();
    public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();
    public override char GetChar(int ordinal) => throw new NotSupportedException();
    public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();
    public override DateTime GetDateTime(int ordinal) => throw new NotSupportedException();
    public override decimal GetDecimal(int ordinal) => throw new NotSupportedException();
    public override double GetDouble(int ordinal) => throw new NotSupportedException();
    public override float GetFloat(int ordinal) => throw new NotSupportedException();
    public override Guid GetGuid(int ordinal) => throw new NotSupportedException();
    public override short GetInt16(int ordinal) => throw new NotSupportedException();
    public override int GetInt32(int ordinal) => throw new NotSupportedException();
    public override long GetInt64(int ordinal) => throw new NotSupportedException();
    public override string GetString(int ordinal) => throw new NotSupportedException();
    public override object GetValue(int ordinal) => throw new NotSupportedException();
    public override int GetValues(object[] values) => throw new NotSupportedException();
    public override bool IsDBNull(int ordinal) => throw new NotSupportedException();
    public override IEnumerator GetEnumerator() => Array.Empty<object>().GetEnumerator();
}

/// <summary>One open in-memory SQLite database, seeded once, plus a long-lived context for each mode.</summary>
public sealed class Harness : IDisposable
{
    public const int RowCount = 10_000;

    private readonly SqliteConnection _connection;
    private readonly bool _interceptors;
    private readonly Dictionary<Mode, (BenchContext Context, CapturingInterceptor Interceptor)> _contexts = new();

    /// <param name="interceptors">
    /// False builds the contexts without the capturing interceptor. Any interceptor makes EF build the log text and
    /// event data for every command, so real-world allocation is only visible without one.
    /// </param>
    public Harness(bool interceptors = true)
    {
        _interceptors = interceptors;
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        using (var seed = Create(ParameterTranslationMode.MultipleParameters, new CapturingInterceptor()))
        {
            seed.Database.EnsureCreated();
            seed.Items.AddRange(Enumerable.Range(1, RowCount).Select(i => new Item { Id = i, Value = i * 7 }));
            seed.SaveChanges();
        }

        foreach (var mode in Enum.GetValues<Mode>())
        {
            var interceptor = new CapturingInterceptor();
            var translation = mode switch
            {
                Mode.Parameter => ParameterTranslationMode.Parameter,
                Mode.Constant => ParameterTranslationMode.Constant,
                _ => ParameterTranslationMode.MultipleParameters,
            };
            _contexts[mode] = (Create(translation, interceptor), interceptor);
        }
    }

    // EnableServiceProviderCaching(false) gives each mode its own internal service provider, and so its own
    // compiled-query cache. Without it every mode shares one cache: RelationalOptionsExtension's
    // GetServiceProviderHashCode() returns 0 and the compiled-query cache key doesn't include
    // ParameterizedCollectionMode, so whichever mode compiles the query first wins for all of them
    // (observed on EF Core 10.0.12, and the same code is on main).
    private BenchContext Create(ParameterTranslationMode translation, CapturingInterceptor interceptor)
        => new(new DbContextOptionsBuilder<BenchContext>()
            .UseSqlite(_connection, o => o.UseParameterizedCollectionMode(translation))
            .EnableServiceProviderCaching(false)
            .AddInterceptors(_interceptors ? [interceptor] : [])
            .Options);

    public (BenchContext Context, CapturingInterceptor Interceptor) Get(Mode mode) => _contexts[mode];

    public void Dispose()
    {
        foreach (var (context, _) in _contexts.Values)
            context.Dispose();
        _connection.Dispose();
    }
}

/// <summary>
/// The queries under test. The collection and bound are instance fields captured by the lambda, so EF
/// parameterizes them like a normal closure variable in app code.
/// </summary>
public sealed class Queries
{
    public List<int> Ids = [];
    public int Lower;

    public List<Item> Run(Mode mode, BenchContext context) => mode == Mode.ScalarBaseline
        ? context.Items.AsNoTracking().Where(i => i.Id > Lower).ToList()
        : context.Items.AsNoTracking().Where(i => Ids.Contains(i.Id)).ToList();

    /// <summary>Ids spread across the table so a real execution returns exactly <paramref name="size"/> rows.</summary>
    public void SetSize(int size)
    {
        var step = Math.Max(1, Harness.RowCount / size);
        Ids = Enumerable.Range(0, size).Select(i => 1 + i * step).ToList();
        Lower = Harness.RowCount - size;
    }
}
