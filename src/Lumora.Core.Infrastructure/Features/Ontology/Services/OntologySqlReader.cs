using System.Data;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Ontology.Engine;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Lumora.Core.Infrastructure.Features.Ontology.Services;

/// <summary>
/// Phase 23 (P23-D2.3): every read opens its own connection and runs in a READ ONLY transaction with a statement timeout and
/// UTC dates, reads at most MaxRows rows and rolls back. The database login should only have SELECT (P23-D2.4).
/// </summary>
public sealed class OntologySqlReader(ILogger<OntologySqlReader> logger) : IOntologySqlReader
{
    private const int MaxTables = 300;

    public async Task<Result<IReadOnlyList<object?[]>>> ReadAsync(OntologyDatabase database, OntologySqlCommand command,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = await OpenAsync(database, cancellationToken);
            await using var transaction = await BeginReadOnlyAsync(connection, cancellationToken);
            await using var sql = new NpgsqlCommand(command.Sql, connection, transaction) { CommandTimeout = 10 };
            foreach (var (name, value) in command.Parameters) sql.Parameters.AddWithValue(name, value);
            var rows = new List<object?[]>();
            await using (var reader = await sql.ExecuteReaderAsync(CommandBehavior.Default, cancellationToken))
            {
                while (rows.Count < IOntologySqlReader.MaxRows && await reader.ReadAsync(cancellationToken))
                {
                    var row = new object?[reader.FieldCount];
                    for (var index = 0; index < reader.FieldCount; index++)
                        row[index] = await reader.IsDBNullAsync(index, cancellationToken) ? null : Value(reader, index);
                    rows.Add(row);
                }
            }
            await transaction.RollbackAsync(cancellationToken);
            return Result<IReadOnlyList<object?[]>>.Success(rows);
        }
        catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException or TimeoutException)
        {
            return Result<IReadOnlyList<object?[]>>.Failure(Failure(database, exception));
        }
    }

    public async Task<Result<IReadOnlyList<string>>> ProbeAsync(OntologyDatabase database, string query, CancellationToken cancellationToken)
    {
        if (OntologySqlQueryCheck.Check(query) is { } problem)
            return Result<IReadOnlyList<string>>.Failure(OntologyEngineErrors.Invalid("ONTOLOGY_MAPPING_INVALID", problem, ("detail", problem)));
        try
        {
            await using var connection = await OpenAsync(database, cancellationToken);
            await using var transaction = await BeginReadOnlyAsync(connection, cancellationToken);
            await using var sql = new NpgsqlCommand($"SELECT * FROM ({query.Trim().TrimEnd(';')}) AS s0 LIMIT 0", connection, transaction)
            { CommandTimeout = 10 };
            await using var reader = await sql.ExecuteReaderAsync(CommandBehavior.SchemaOnly, cancellationToken);
            var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray();
            await reader.CloseAsync();
            await transaction.RollbackAsync(cancellationToken);
            return Result<IReadOnlyList<string>>.Success(columns);
        }
        catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException or TimeoutException)
        {
            return Result<IReadOnlyList<string>>.Failure(Failure(database, exception));
        }
    }

    public async Task<Result<IReadOnlyList<OntologyDatabaseTable>>> ReadSchemaAsync(OntologyDatabase database, CancellationToken cancellationToken)
    {
        const string columnsSql = """
            SELECT c.table_schema, c.table_name, c.column_name, c.data_type, c.is_nullable = 'YES'
            FROM information_schema.columns c
            JOIN information_schema.tables t ON t.table_schema = c.table_schema AND t.table_name = c.table_name
            WHERE t.table_type IN ('BASE TABLE', 'VIEW') AND c.table_schema NOT IN ('pg_catalog', 'information_schema')
              AND c.table_schema NOT LIKE 'pg_%'
            ORDER BY c.table_schema, c.table_name, c.ordinal_position
            """;
        // pg_constraint, not information_schema: constraint_column_usage only shows tables the login owns, and the
        // ontology login owns none (it only has SELECT).
        const string keysSql = """
            SELECT n.nspname, c.relname, CASE con.contype WHEN 'p' THEN 'PRIMARY KEY' ELSE 'FOREIGN KEY' END, a.attname,
                   fn.nspname, fc.relname, fa.attname, k.ord
            FROM pg_constraint con
            JOIN pg_class c ON c.oid = con.conrelid
            JOIN pg_namespace n ON n.oid = c.relnamespace
            CROSS JOIN LATERAL unnest(con.conkey) WITH ORDINALITY AS k(attnum, ord)
            JOIN pg_attribute a ON a.attrelid = con.conrelid AND a.attnum = k.attnum
            LEFT JOIN pg_class fc ON fc.oid = con.confrelid
            LEFT JOIN pg_namespace fn ON fn.oid = fc.relnamespace
            LEFT JOIN pg_attribute fa ON fa.attrelid = con.confrelid AND fa.attnum = con.confkey[k.ord]
            WHERE con.contype IN ('p', 'f') AND n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'pg_%'
            ORDER BY 1, 2, con.conname, k.ord
            """;
        try
        {
            await using var connection = await OpenAsync(database, cancellationToken);
            await using var transaction = await BeginReadOnlyAsync(connection, cancellationToken);
            var tables = new Dictionary<(string, string), (List<OntologyDatabaseColumn> Columns, List<string> Keys, List<OntologyDatabaseForeignKey> Foreign)>();
            await using (var columns = new NpgsqlCommand(columnsSql, connection, transaction) { CommandTimeout = 10 })
            await using (var reader = await columns.ExecuteReaderAsync(cancellationToken))
                while (await reader.ReadAsync(cancellationToken))
                {
                    var key = (reader.GetString(0), reader.GetString(1));
                    if (!tables.TryGetValue(key, out var table))
                    {
                        if (tables.Count >= MaxTables) continue;
                        tables[key] = table = ([], [], []);
                    }
                    table.Columns.Add(new OntologyDatabaseColumn(reader.GetString(2), reader.GetString(3), reader.GetBoolean(4)));
                }
            await using (var keys = new NpgsqlCommand(keysSql, connection, transaction) { CommandTimeout = 10 })
            await using (var reader = await keys.ExecuteReaderAsync(cancellationToken))
                while (await reader.ReadAsync(cancellationToken))
                {
                    if (!tables.TryGetValue((reader.GetString(0), reader.GetString(1)), out var table)) continue;
                    var column = reader.GetString(3);
                    if (reader.GetString(2) == "PRIMARY KEY")
                    {
                        if (!table.Keys.Contains(column)) table.Keys.Add(column);
                    }
                    else if (!reader.IsDBNull(5))
                        table.Foreign.Add(new OntologyDatabaseForeignKey(column, reader.GetString(4), reader.GetString(5), reader.GetString(6)));
                }
            await transaction.RollbackAsync(cancellationToken);
            return Result<IReadOnlyList<OntologyDatabaseTable>>.Success(tables
                .Select(pair => new OntologyDatabaseTable(pair.Key.Item1, pair.Key.Item2, pair.Value.Columns, pair.Value.Keys, pair.Value.Foreign))
                .ToArray());
        }
        catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException or TimeoutException)
        {
            return Result<IReadOnlyList<OntologyDatabaseTable>>.Failure(Failure(database, exception));
        }
    }

    private static async Task<NpgsqlConnection> OpenAsync(OntologyDatabase database, CancellationToken cancellationToken)
    {
        var builder = new NpgsqlConnectionStringBuilder(database.ConnectionString) { Timeout = 10, ApplicationName = "lumora-ontology" };
        var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static async Task<NpgsqlTransaction> BeginReadOnlyAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        await using var setup = new NpgsqlCommand(
            $"SET TRANSACTION READ ONLY; SET LOCAL statement_timeout = {IOntologySqlReader.TimeoutMilliseconds}; SET LOCAL TIME ZONE 'UTC'",
            connection, transaction);
        await setup.ExecuteNonQueryAsync(cancellationToken);
        return transaction;
    }

    private static object? Value(NpgsqlDataReader reader, int index)
    {
        try
        {
            return reader.GetValue(index);
        }
        catch (InvalidCastException)
        {
            // Types without a .NET mapping (ranges, custom types) are read as text.
            return reader.GetProviderSpecificValue(index)?.ToString();
        }
    }

    // The database's own message (a missing column or table, a timeout) helps the administrator; connection details never
    // leave the server.
    private AppError Failure(OntologyDatabase database, Exception exception)
    {
        logger.LogWarning(exception, "Ontology database read failed. Database={Database}", database.Name);
        return exception switch
        {
            PostgresException { SqlState: "57014" } => OntologyEngineErrors.Invalid("ONTOLOGY_DATABASE_TIMEOUT",
                "The database took longer than 5 seconds; narrow the question with filters.", ("seconds", 5)),
            PostgresException { SqlState: "25006" } => OntologyEngineErrors.Invalid("ONTOLOGY_DATABASE_READ_ONLY",
                "The database refused a change: ontology reads are read-only."),
            PostgresException postgres => OntologyEngineErrors.Invalid("ONTOLOGY_DATABASE_ERROR",
                $"The database '{database.Name}' answered: {postgres.MessageText}", ("database", database.Name),
                ("detail", postgres.MessageText)),
            _ => OntologyEngineErrors.Invalid("ONTOLOGY_DATABASE_UNREACHABLE", $"The database '{database.Name}' could not be reached.",
                ("database", database.Name))
        };
    }
}
