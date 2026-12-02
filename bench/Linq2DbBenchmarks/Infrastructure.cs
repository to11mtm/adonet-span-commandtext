using System.Data.Common;
using LinqToDB;
using LinqToDB.Common;
using LinqToDB.Data;
using LinqToDB.DataProvider.SQLite;
using LinqToDB.Interceptors;
using LinqToDB.Mapping;
using Microsoft.Data.Sqlite;

namespace Linq2DbBenchmarks;

[Table("Items")]
public sealed class Item
{
    [PrimaryKey] public int Id { get; set; }
    [Column] public int Value { get; set; }
}

/// <summary>Shaped like an Akka.Persistence.Sql journal row: strings, longs and a binary payload.</summary>
[Table("journal")]
public sealed class JournalRow
{
    [Column("ordering"), PrimaryKey] public long Ordering { get; set; }
    [Column("persistence_id"), NotNull] public string PersistenceId { get; set; } = "";
    [Column("sequence_number")] public long SequenceNumber { get; set; }
    [Column("created")] public long Created { get; set; }
    [Column("manifest"), NotNull] public string Manifest { get; set; } = "";
    [Column("payload"), NotNull] public byte[] Payload { get; set; } = [];
    [Column("identifier")] public int Identifier { get; set; }
    [Column("writer_uuid"), NotNull] public string WriterUuid { get; set; } = "";
}

/// <summary>
/// Records every command linq2db builds. When <see cref="Suppress"/> is set it also skips execution, so the
/// measurement covers linq2db's own work (SQL rendering, parameters, DbCommand setup) and not SQLite.
/// </summary>
public sealed class CapturingInterceptor : CommandInterceptor
{
    public bool Suppress { get; set; }
    public bool Record { get; set; }
    public List<(int Chars, int Parameters)> Commands { get; } = [];
    public string? LastCommandText { get; private set; }

    /// <summary>
    /// Whether to read <see cref="DbCommand.CommandText"/> on every command. Off for allocation measurements:
    /// with span command text, reading the property makes the provider build the string we're trying to avoid.
    /// </summary>
    public bool ReadText { get; set; } = true;

    private void Capture(DbCommand command)
    {
        if (ReadText)
            LastCommandText = command.CommandText;
        if (Record)
            Commands.Add((command.CommandText.Length, command.Parameters.Count));
    }

    public override Option<DbDataReader> ExecuteReader(
        CommandEventData eventData, DbCommand command, System.Data.CommandBehavior commandBehavior, Option<DbDataReader> result)
    {
        Capture(command);
        return Suppress ? Option<DbDataReader>.Some(EmptyReader.Instance) : result;
    }

    public override Option<int> ExecuteNonQuery(CommandEventData eventData, DbCommand command, Option<int> result)
    {
        Capture(command);
        return Suppress ? Option<int>.Some(1) : result;
    }

    public override Task<Option<int>> ExecuteNonQueryAsync(
        CommandEventData eventData, DbCommand command, Option<int> result, CancellationToken cancellationToken)
    {
        Capture(command);
        return Task.FromResult(Suppress ? Option<int>.Some(1) : result);
    }

    public override Task<Option<DbDataReader>> ExecuteReaderAsync(
        CommandEventData eventData, DbCommand command, System.Data.CommandBehavior commandBehavior, Option<DbDataReader> result,
        CancellationToken cancellationToken)
    {
        Capture(command);
        return Task.FromResult(Suppress ? Option<DbDataReader>.Some(EmptyReader.Instance) : result);
    }
}

/// <summary>A reusable zero-row reader. Dispose is a no-op so one instance serves every call.</summary>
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
    public override System.Collections.IEnumerator GetEnumerator() => Array.Empty<object>().GetEnumerator();
}

/// <summary>One open in-memory SQLite database (Microsoft.Data.Sqlite), seeded once, and a long-lived DataConnection.</summary>
public sealed class Harness : IDisposable
{
    public const int RowCount = 10_000;

    private readonly SqliteConnection _connection;
    private readonly string? _filePath;
    public DataConnection Db { get; }
    public CapturingInterceptor Interceptor { get; } = new();

    /// <param name="filePath">Null for an in-memory database; otherwise a database file, deleted first if it exists.</param>
    /// <param name="journalMode">PRAGMA journal_mode for an on-disk database (SQLite's default is DELETE).</param>
    public Harness(string? filePath = null, string journalMode = "DELETE")
    {
        _filePath = filePath;
        if (filePath != null)
            DeleteDatabaseFiles(filePath);

        _connection = new SqliteConnection(filePath == null ? "Data Source=:memory:" : $"Data Source={filePath};Pooling=False");
        _connection.Open();

        if (filePath != null)
        {
            using var pragma = _connection.CreateCommand();
            pragma.CommandText = $"PRAGMA journal_mode={journalMode};";
            pragma.ExecuteNonQuery();
        }

        var provider = SQLiteTools.GetDataProvider(SQLiteProvider.Microsoft);
        Db = new DataConnection(new DataOptions().UseConnection(provider, _connection, disposeConnection: false));

        Db.CreateTable<Item>();
        Db.CreateTable<JournalRow>();
        Db.GetTable<Item>().BulkCopy(Enumerable.Range(1, RowCount).Select(i => new Item { Id = i, Value = i * 7 }));

        Db.AddInterceptor(Interceptor);
    }

    public void Dispose()
    {
        Db.Dispose();
        _connection.Dispose();
        if (_filePath != null)
            DeleteDatabaseFiles(_filePath);
    }

    private static void DeleteDatabaseFiles(string path)
    {
        foreach (var file in new[] { path, path + "-journal", path + "-wal", path + "-shm" })
            if (File.Exists(file))
                File.Delete(file);
    }
}

public static class Rows
{
    /// <summary>Journal rows with a 128-byte payload, roughly a small serialized event.</summary>
    public static List<JournalRow> Journal(int count, long startOrdering = 1)
    {
        var payload = Enumerable.Range(0, 128).Select(i => (byte)i).ToArray();
        return Enumerable.Range(0, count).Select(i => new JournalRow
        {
            Ordering = startOrdering + i,
            PersistenceId = $"shard-region-entity-{i % 50:D4}",
            SequenceNumber = i,
            Created = 638_700_000_000_000_000L + i,
            Manifest = "Akka.Persistence.Sql.Tests.SomeEvent, Akka.Persistence.Sql.Tests",
            Payload = payload,
            Identifier = 9,
            WriterUuid = "6d1f3c2e-9a4b-4b2a-8f6e-1c2d3e4f5a6b",
        }).ToList();
    }
}
