using System.Data.Common;
using EfSaveChangesBenchmarks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

/// <summary>
/// Captures the SQL that EF Core's SQL Server provider generates for SaveChanges, without a server: the connection
/// open is suppressed and each reader execution is captured and then failed on purpose, so EF stops after the first
/// batch. Only the generated text is measured; nothing here runs against a database.
/// </summary>
public static class SqlServerProbe
{
    sealed class FakeOpen : DbConnectionInterceptor
    {
        public override InterceptionResult ConnectionOpening(DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
            => InterceptionResult.Suppress();
    }

    sealed class StopAfterCapture : DbCommandInterceptor
    {
        public string? Sql;
        public int Parameters;

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Sql = command.CommandText;
            Parameters = command.Parameters.Count;
            throw new OperationCanceledException("probe: captured");
        }
    }

    public static void Run()
    {
        foreach (var maxBatch in new int?[] { null, 100, 290 })
        {
            var capture = new StopAfterCapture();
            var options = new DbContextOptionsBuilder<JournalContext>()
                .UseSqlServer("Server=probe.invalid;Database=probe;Integrated Security=true;TrustServerCertificate=true",
                    o => { if (maxBatch is { } m) o.MaxBatchSize(m); })
                .AddInterceptors(new FakeOpen(), capture)
                .Options;

            using var ctx = new JournalContext(options);
            ctx.Database.AutoTransactionBehavior = AutoTransactionBehavior.Never;
            ctx.Journal.AddRange(Harness.Rows(1000, 0));
            try { ctx.SaveChanges(); } catch (Exception) { /* expected: the probe stops after capturing the first batch */ }

            var sql = capture.Sql ?? "";
            var rows = sql.Split("\n").Count(l => l.TrimStart().StartsWith("(@p", StringComparison.Ordinal));
            Console.WriteLine($"MaxBatchSize={(maxBatch?.ToString() ?? "default")}: first batch {sql.Length:N0} chars (~{sql.Length * 2 + 22:N0} bytes as a string, {(sql.Length * 2 + 22 >= 85_000 ? "LOH" : "SOH")}), {capture.Parameters} parameters, {rows} VALUES rows");
            if (maxBatch is null)
                Console.WriteLine("  head: " + sql[..Math.Min(400, sql.Length)].Replace("\r", "").Replace("\n", " | "));
        }
    }
}
