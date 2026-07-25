using System.Data;
using System.Text;
using Microsoft.Extensions.Logging;
using Npgsql;
using SealForge.Application.Interfaces;

namespace SealForge.Infrastructure.Services;

/// <summary>
/// Writes a portable SQL data dump when the native PostgreSQL client tools are
/// unavailable. The target database must already have the compatible SealForge
/// schema installed through migrations.
/// </summary>
public sealed class NpgsqlLogicalBackupWriter : IPostgreSqlLogicalBackupWriter
{
    private const int StreamBufferSize = 64 * 1024;
    private readonly string _connectionString;
    private readonly ILogger<NpgsqlLogicalBackupWriter> _logger;

    public NpgsqlLogicalBackupWriter(
        PostgreSqlBackupRestoreOptions options,
        ILogger<NpgsqlLogicalBackupWriter> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _connectionString = options.ConnectionString;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task WriteAsync(Stream destination, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (!destination.CanWrite)
            throw new ArgumentException("Logical backup destination must be writable.", nameof(destination));

        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(
            IsolationLevel.RepeatableRead,
            cancellationToken);

        var tables = await LoadTablesAsync(connection, transaction, cancellationToken);
        var dependencies = await LoadForeignKeyDependenciesAsync(connection, transaction, tables, cancellationToken);
        var orderedTables = OrderTables(tables, dependencies);
        var sequences = await LoadSequencesAsync(connection, transaction, cancellationToken);

        using var writer = new StreamWriter(
            destination,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StreamBufferSize,
            leaveOpen: true);

        await writer.WriteLineAsync("-- SealForge Npgsql logical backup v1");
        await writer.WriteLineAsync("-- The target database must be initialized with the compatible SealForge migrations.");
        await writer.WriteLineAsync($"-- Created at {DateTimeOffset.UtcNow:O}");
        await writer.WriteLineAsync("BEGIN;");
        await writer.WriteLineAsync("SET CONSTRAINTS ALL DEFERRED;");

        if (orderedTables.Count > 0)
        {
            await writer.WriteLineAsync(
                $"TRUNCATE TABLE {string.Join(", ", orderedTables.Select(GetQualifiedName))} RESTART IDENTITY CASCADE;");
        }

        long rowCount = 0;
        foreach (var table in orderedTables)
        {
            cancellationToken.ThrowIfCancellationRequested();
            rowCount += await WriteTableDataAsync(connection, transaction, writer, table, cancellationToken);
        }

        foreach (var sequence in sequences)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await WriteSequenceStateAsync(connection, transaction, writer, sequence, cancellationToken);
        }

        await writer.WriteLineAsync("COMMIT;");
        await writer.FlushAsync();
        await transaction.CommitAsync(cancellationToken);

        _logger.LogInformation(
            "Created Npgsql logical backup with {TableCount} tables, {SequenceCount} sequences, and {RowCount} rows.",
            orderedTables.Count,
            sequences.Count,
            rowCount);
    }

    private static async Task<IReadOnlyList<LogicalTable>> LoadTablesAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT c.oid, n.nspname, c.relname
            FROM pg_class AS c
            INNER JOIN pg_namespace AS n ON n.oid = c.relnamespace
            WHERE c.relkind = 'r'
              AND NOT c.relispartition
              AND n.nspname NOT LIKE 'pg_%'
              AND n.nspname <> 'information_schema'
            ORDER BY n.nspname, c.relname;
            """;

        var tables = new List<LogicalTable>();
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var table = new LogicalTable(
                    reader.GetFieldValue<uint>(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    []);
                tables.Add(table);
            }
        }

        foreach (var table in tables)
            table.Columns = await LoadColumnsAsync(connection, transaction, table.Oid, cancellationToken);

        return tables;
    }

    private static async Task<IReadOnlyList<LogicalColumn>> LoadColumnsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        uint relationId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT a.attname, a.attidentity = 'a'
            FROM pg_attribute AS a
            WHERE a.attrelid = @relationId
              AND a.attnum > 0
              AND NOT a.attisdropped
              AND a.attgenerated = ''
            ORDER BY a.attnum;
            """;

        var columns = new List<LogicalColumn>();
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("relationId", relationId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            columns.Add(new LogicalColumn(reader.GetString(0), reader.GetBoolean(1)));

        return columns;
    }

    private static async Task<IReadOnlyList<(uint Child, uint Parent)>> LoadForeignKeyDependenciesAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        IReadOnlyList<LogicalTable> tables,
        CancellationToken cancellationToken)
    {
        if (tables.Count == 0)
            return [];

        const string sql = """
            SELECT conrelid, confrelid
            FROM pg_constraint
            WHERE contype = 'f';
            """;

        var relationIds = tables.Select(table => table.Oid).ToHashSet();
        var dependencies = new List<(uint Child, uint Parent)>();
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var child = reader.GetFieldValue<uint>(0);
            var parent = reader.GetFieldValue<uint>(1);
            if (child != parent && relationIds.Contains(child) && relationIds.Contains(parent))
                dependencies.Add((child, parent));
        }

        return dependencies;
    }

    private static IReadOnlyList<LogicalTable> OrderTables(
        IReadOnlyList<LogicalTable> tables,
        IReadOnlyList<(uint Child, uint Parent)> foreignKeys)
    {
        var byId = tables.ToDictionary(table => table.Oid);
        var dependencies = tables.ToDictionary(
            table => table.Oid,
            _ => new HashSet<uint>());

        foreach (var (child, parent) in foreignKeys)
            dependencies[child].Add(parent);

        var ordered = new List<LogicalTable>(tables.Count);
        while (dependencies.Count > 0)
        {
            var ready = dependencies
                .Where(pair => pair.Value.Count == 0)
                .Select(pair => byId[pair.Key])
                .OrderBy(table => table.Schema, StringComparer.Ordinal)
                .ThenBy(table => table.Name, StringComparer.Ordinal)
                .ToList();

            if (ready.Count == 0)
            {
                // A cyclic FK graph cannot be topologically sorted. Keeping the
                // remaining order deterministic gives deferred constraints their
                // best chance while leaving the SQL explicit and inspectable.
                ready = dependencies.Keys
                    .Select(id => byId[id])
                    .OrderBy(table => table.Schema, StringComparer.Ordinal)
                    .ThenBy(table => table.Name, StringComparer.Ordinal)
                    .ToList();
            }

            foreach (var table in ready)
            {
                ordered.Add(table);
                dependencies.Remove(table.Oid);
            }

            foreach (var remaining in dependencies.Values)
                remaining.ExceptWith(ready.Select(table => table.Oid));
        }

        return ordered;
    }

    private static async Task<IReadOnlyList<LogicalSequence>> LoadSequencesAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT n.nspname, c.relname
            FROM pg_class AS c
            INNER JOIN pg_namespace AS n ON n.oid = c.relnamespace
            WHERE c.relkind = 'S'
              AND n.nspname NOT LIKE 'pg_%'
              AND n.nspname <> 'information_schema'
            ORDER BY n.nspname, c.relname;
            """;

        var sequences = new List<LogicalSequence>();
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            sequences.Add(new LogicalSequence(reader.GetString(0), reader.GetString(1)));

        return sequences;
    }

    private static async Task<long> WriteTableDataAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        StreamWriter writer,
        LogicalTable table,
        CancellationToken cancellationToken)
    {
        if (table.Columns.Count == 0)
            return 0;

        var columnList = string.Join(", ", table.Columns.Select(column => QuoteIdentifier(column.Name)));
        var quotedValues = string.Join(", ", table.Columns.Select(
            column => $"quote_nullable({QuoteIdentifier(column.Name)})"));
        var identityClause = table.Columns.Any(column => column.IsGeneratedAlways)
            ? " OVERRIDING SYSTEM VALUE"
            : string.Empty;
        var sql = $"SELECT {quotedValues} FROM {GetQualifiedName(table)};";

        long rowCount = 0;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            await writer.WriteAsync($"INSERT INTO {GetQualifiedName(table)} ({columnList}){identityClause} VALUES (");
            for (var index = 0; index < table.Columns.Count; index++)
            {
                if (index > 0)
                    await writer.WriteAsync(", ");

                await writer.WriteAsync(reader.GetString(index));
            }

            await writer.WriteLineAsync(");");
            rowCount++;
        }

        return rowCount;
    }

    private static async Task WriteSequenceStateAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        StreamWriter writer,
        LogicalSequence sequence,
        CancellationToken cancellationToken)
    {
        var sql = $"SELECT last_value, is_called FROM {GetQualifiedName(sequence)};";
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            return;

        var lastValue = reader.GetInt64(0);
        var isCalled = reader.GetBoolean(1);
        var sequenceName = $"{QuoteIdentifier(sequence.Schema)}.{QuoteIdentifier(sequence.Name)}";
        await writer.WriteLineAsync(
            $"SELECT pg_catalog.setval({QuoteSqlLiteral(sequenceName)}, {lastValue.ToString(System.Globalization.CultureInfo.InvariantCulture)}, {(isCalled ? "true" : "false")});");
    }

    private static string GetQualifiedName(LogicalTable table) =>
        $"{QuoteIdentifier(table.Schema)}.{QuoteIdentifier(table.Name)}";

    private static string GetQualifiedName(LogicalSequence sequence) =>
        $"{QuoteIdentifier(sequence.Schema)}.{QuoteIdentifier(sequence.Name)}";

    private static string QuoteIdentifier(string identifier) =>
        $"\"{identifier.Replace("\"", "\"\"")}\"";

    private static string QuoteSqlLiteral(string value) =>
        $"'{value.Replace("'", "''")}'";

    private sealed class LogicalTable(uint oid, string schema, string name, IReadOnlyList<LogicalColumn> columns)
    {
        public uint Oid { get; } = oid;
        public string Schema { get; } = schema;
        public string Name { get; } = name;
        public IReadOnlyList<LogicalColumn> Columns { get; set; } = columns;
    }

    private sealed record LogicalColumn(string Name, bool IsGeneratedAlways);
    private sealed record LogicalSequence(string Schema, string Name);
}
