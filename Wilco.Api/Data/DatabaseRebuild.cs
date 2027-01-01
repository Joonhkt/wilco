using System.Diagnostics;
using System.Globalization;
using Entities.Resources;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace Wilco.Api.Data;

/// <summary>
///     Rebuilds the whole database from a dump, in one transaction: the schema is the one of the program (its migrations, up to the last one the
///     file has), then the rows of its known tables are loaded from the file, then the missing migrations are applied. The file only brings
///     rows: its functions, triggers, views and other objects are never read, since they would run with the owner account.
///     <c>start</c> launches <c>pg_restore</c> with these arguments, without any connection to the database.
/// </summary>
internal sealed class DatabaseRebuild(DatabaseAccounts accounts, Func<string[], Process> start, ILogger logger)
{
    private const string HistoryTable = "__ef_migrations";

    /// <summary>Rebuilds the database; <paramref name="beforeCommit" />: last changes on the restored one, in the same transaction (null: none).</summary>
    public async Task RunAsync(byte[] dump, Func<WilcoDbContext, CancellationToken, Task>? beforeCommit, CancellationToken ct)
    {
        var applied = await ReadMigrationsAsync(dump, ct);
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(accounts.Owner) { Pooling = false, CommandTimeout = 0 }.ConnectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var options = new DbContextOptionsBuilder<WilcoDbContext>();
        WilcoDbContextOptions.Configure(options, connection);
        await using var db = new WilcoDbContext(options.Options);
        await db.Database.UseTransactionAsync(transaction, ct);

        // A file of this version or of an older one: its migrations are the first ones of the program, none missing in between.
        var known = db.Database.GetMigrations().ToList();
        if (applied.Count == 0 || !applied.SetEquals(known.Take(applied.Count)))
            throw new InvalidOperationException(Messages.Configuration_DatabaseFileUnknown);
        var last = known[applied.Count - 1];
        var migrator = db.GetService<IMigrator>();
        try
        {
            await ExecuteAsync(connection, "DROP SCHEMA public CASCADE; CREATE SCHEMA public;", ct);
            await ExecuteAsync(connection, migrator.GenerateScript(Migration.InitialDatabase, last, MigrationsSqlGenerationOptions.NoTransactions), ct);
            await LoadAsync(connection, dump, ct);
            if (applied.Count < known.Count)
                await ExecuteAsync(connection, migrator.GenerateScript(last, null, MigrationsSqlGenerationOptions.NoTransactions), ct);
            await ExecuteAsync(connection, $"SELECT {DatabaseAccounts.ApplyFunction}()", ct);
        }
        catch (PostgresException ex)
        {
            throw Refused(ex.TableName, ex);
        }

        if (beforeCommit is not null)
            await beforeCommit(db, ct);
        await transaction.CommitAsync(ct);
    }

    private async Task<HashSet<string>> ReadMigrationsAsync(byte[] dump, CancellationToken ct)
    {
        var applied = new HashSet<string>(StringComparer.Ordinal);
        await ReadAsync(dump, ["--data-only", "--schema=public", $"--table={HistoryTable}", "--file=-"], async script =>
        {
            while (await script.NextAsync(ct) is { } item)
                if (item is DumpRows { Table: HistoryTable } rows)
                {
                    var column = rows.Columns.ToList().IndexOf("migration_id");
                    while (await script.NextRowAsync(ct) is { } row)
                        applied.Add(row.Split('\t').ElementAtOrDefault(column) ?? "");
                }
        }, ct);
        return applied;
    }

    /// <summary>Rows of every table, foreign keys set aside meanwhile (the file gives the tables in any order), then the sequences.</summary>
    private async Task LoadAsync(NpgsqlConnection connection, byte[] dump, CancellationToken ct)
    {
        var columns = (await QueryAsync(connection, """
            SELECT c.relname::text, a.attname::text FROM pg_class c JOIN pg_attribute a ON a.attrelid = c.oid
            WHERE c.relnamespace = 'public'::regnamespace AND c.relkind IN ('r', 'p') AND a.attnum > 0 AND NOT a.attisdropped AND a.attgenerated = ''
            """, ct)).ToLookup(r => r[0]!, r => r[1]!, StringComparer.Ordinal);
        var keys = await QueryAsync(connection, """
            SELECT c.relname::text, k.conname::text, pg_get_constraintdef(k.oid) FROM pg_constraint k JOIN pg_class c ON c.oid = k.conrelid
            WHERE k.contype = 'f' AND k.connamespace = 'public'::regnamespace
            """, ct);
        foreach (var key in keys)
            await ExecuteAsync(connection, $"ALTER TABLE {Name(key[0])} DROP CONSTRAINT {Quote(key[1])}", ct);
        // Rows added by the migrations themselves: those of the file replace them.
        foreach (var table in columns.Where(t => t.Key != HistoryTable))
            if ((await QueryAsync(connection, $"SELECT 1::text FROM {Name(table.Key)} LIMIT 1", ct)).Count > 0)
                await ExecuteAsync(connection, $"DELETE FROM {Name(table.Key)}", ct);

        var loaded = new HashSet<string>(StringComparer.Ordinal);
        var sequences = new Dictionary<string, DumpSequence>(StringComparer.Ordinal);
        await ReadAsync(dump, ["--data-only", "--schema=public", "--file=-"], async script =>
        {
            while (await script.NextAsync(ct) is { } item)
                if (item is DumpSequence sequence)
                    sequences[sequence.Name] = sequence;
                else if (item is DumpRows { Table: { } table } rows && table != HistoryTable)
                {
                    if (!columns.Contains(table))
                        logger.LogWarning("Remplacement de la base : table {Table} du fichier inconnue, laissée de côté", table);
                    else if (!loaded.Add(table) || rows.Columns.Count != columns[table].Count() || !columns[table].ToHashSet().SetEquals(rows.Columns))
                        throw Unexpected(table);
                    else
                        await CopyAsync(connection, script, table, rows.Columns, ct);
                }
        }, ct);
        if (columns.Select(t => t.Key).FirstOrDefault(t => t != HistoryTable && !loaded.Contains(t)) is { } missing)
            throw Unexpected(missing);

        foreach (var key in keys)
            await ExecuteAsync(connection, $"ALTER TABLE {Name(key[0])} ADD CONSTRAINT {Quote(key[1])} {key[2]}", ct, key[0]);
        await SetSequencesAsync(connection, sequences, ct);
    }

    private static async Task CopyAsync(NpgsqlConnection connection, DatabaseDumpScript script, string table, IReadOnlyList<string> columns, CancellationToken ct)
    {
        try
        {
            await using var writer = await connection.BeginTextImportAsync($"COPY {Name(table)} ({string.Join(", ", columns.Select(Quote))}) FROM STDIN", ct);
            while (await script.NextRowAsync(ct) is { } row)
            {
                await writer.WriteAsync(row.AsMemory(), ct);
                await writer.WriteAsync('\n');
            }
        }
        catch (PostgresException ex)
        {
            throw Refused(table, ex);
        }
    }

    /// <summary>Next numbers: after the last one given in the file and after the last row, never one already used.</summary>
    private static async Task SetSequencesAsync(NpgsqlConnection connection, Dictionary<string, DumpSequence> sequences, CancellationToken ct)
    {
        foreach (var row in await QueryAsync(connection, """
                     SELECT s.relname::text, t.relname::text, a.attname::text FROM pg_class s
                     LEFT JOIN pg_depend d ON d.objid = s.oid AND d.classid = 'pg_class'::regclass AND d.refclassid = 'pg_class'::regclass AND d.deptype IN ('a', 'i')
                     LEFT JOIN pg_class t ON t.oid = d.refobjid
                     LEFT JOIN pg_attribute a ON a.attrelid = d.refobjid AND a.attnum = d.refobjsubid
                     WHERE s.relkind = 'S' AND s.relnamespace = 'public'::regnamespace
                     """, ct))
        {
            var file = sequences.GetValueOrDefault(row[0]!);
            var used = row[1] is null || row[2] is null
                ? null
                : (await QueryAsync(connection, $"SELECT max({Quote(row[2])})::text FROM {Name(row[1])}", ct))[0][0];
            var highest = used is null ? (long?)null : long.Parse(used, CultureInfo.InvariantCulture);
            if (highest > 0 && (file is null || highest >= file.Value))
                file = new DumpSequence(row[0]!, highest.Value, true);
            if (file is not null)
                await ExecuteAsync(connection, string.Create(CultureInfo.InvariantCulture,
                    $"SELECT setval('{Name(row[0]).Replace("'", "''", StringComparison.Ordinal)}', {file.Value}, {(file.Called ? "true" : "false")})"), ct, row[1]);
        }
    }

    /// <summary>Script of the dump written by <c>pg_restore</c>, read by <paramref name="read" />; the tool is stopped if the reading fails.</summary>
    private async Task ReadAsync(byte[] dump, string[] arguments, Func<DatabaseDumpScript, Task> read, CancellationToken ct)
    {
        using var restore = start(arguments);
        try
        {
            var errors = restore.StandardError.ReadToEndAsync(ct);
            var write = WriteAsync(restore, dump, ct);
            try
            {
                await read(new DatabaseDumpScript(restore.StandardOutput));
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or System.Text.DecoderFallbackException)
            {
                throw new InvalidOperationException(Messages.Configuration_DatabaseFileUnknown);
            }

            await write;
            await restore.WaitForExitAsync(ct);
            if (restore.ExitCode != 0)
                throw new InvalidOperationException($"pg_restore : {PostgresTools.Trim(await errors)}");
        }
        finally
        {
            PostgresTools.Kill(restore);
        }
    }

    private static async Task WriteAsync(Process restore, byte[] dump, CancellationToken ct)
    {
        try
        {
            await restore.StandardInput.BaseStream.WriteAsync(dump, ct);
            restore.StandardInput.Close();
        }
        catch (IOException)
        {
            // pg_restore stopped before the end of the file: its exit code and its message say why.
        }
    }

    private static InvalidOperationException Unexpected(string table) =>
        new(string.Format(CultureInfo.CurrentCulture, Messages.Configuration_DatabaseFileTable, table));

    /// <summary>The table and the rule broken, never the message nor the detail of PostgreSQL: they quote the row (password hash, address…).</summary>
    private static InvalidOperationException Refused(string? table, PostgresException ex) =>
        new(string.Format(CultureInfo.CurrentCulture, Messages.Configuration_DatabaseFileRow, table ?? "?",
            string.IsNullOrEmpty(ex.ConstraintName) ? ex.SqlState : $"{ex.ConstraintName}, {ex.SqlState}"));

    private static string Quote(string? name) => $"\"{name!.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    private static string Name(string? table) => $"public.{Quote(table)}";

    /// <summary>Statement of the program (migrations, names read from its own schema), never a text of the file.</summary>
    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken ct, string? table = null)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        try
        {
            await command.ExecuteNonQueryAsync(ct);
        }
        catch (PostgresException ex) when (table is not null)
        {
            throw Refused(table, ex);
        }
    }

    private static async Task<List<string?[]>> QueryAsync(NpgsqlConnection connection, string sql, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<string?[]>();
        while (await reader.ReadAsync(ct))
        {
            var row = new string?[reader.FieldCount];
            for (var i = 0; i < row.Length; i++)
                row[i] = await reader.IsDBNullAsync(i, ct) ? null : reader.GetString(i);
            rows.Add(row);
        }

        return rows;
    }
}
