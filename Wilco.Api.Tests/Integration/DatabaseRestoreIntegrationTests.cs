using System.ComponentModel;
using System.Diagnostics;
using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Replacement of the whole database with the real PostgreSQL client: the schema is that of the program, only the rows of its tables come
///     from the file.
/// </summary>
[TestFixture]
public sealed class DatabaseRestoreIntegrationTests
{
    private static readonly AppUser _User = new("user:am", "am@example.com", [], null, null);

    private ApiFactory _Source = null!;
    private ApiFactory _Target = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        foreach (var tool in new[] { "pg_dump", "pg_restore", "psql", "createdb" })
            try
            {
                using var process = Process.Start(new ProcessStartInfo(tool, "--version") { RedirectStandardOutput = true });
                process!.WaitForExit();
            }
            catch (Win32Exception)
            {
                Assert.Ignore($"{tool} absent de cette machine : installez le client PostgreSQL (docs/developpement.md)");
            }
    }

    [SetUp]
    public void SetUp()
    {
        _Source = new ApiFactory();
        _Target = new ApiFactory();
        _ = (_Source.Services, _Target.Services);
    }

    [TearDown]
    public async Task TearDown()
    {
        await _Source.DisposeAsync();
        await _Target.DisposeAsync();
    }

    private static PostgresDatabaseEngine Engine(ApiFactory factory) => new(new DatabaseAccounts(factory.ConnectionString),
        factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>(), NullLogger<PostgresDatabaseEngine>.Instance);

    private static async Task RestoreAsync(ApiFactory target, byte[] dump)
    {
        await Engine(target).RestoreAsync(dump, null, CancellationToken.None);
        await Engine(target).MigrateAsync(CancellationToken.None);
        // The schema is made again: the functions that give the rights stay closed, under both names.
        foreach (var function in new[] { DatabaseAccounts.ApplyFunction, DatabaseAccounts.FormerApplyFunction })
            foreach (var role in new[] { "public", DatabaseAccounts.AppRole, DatabaseAccounts.AuditRole })
                Assert.That(await ScalarAsync(target.ConnectionString, $"SELECT has_function_privilege('{role}', 'public.{function}()', 'EXECUTE')"), Is.False, $"{role}, {function}");
    }

    private static Task<WilcoDbContext> DbAsync(ApiFactory factory) =>
        factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();

    private static async Task<object?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }

    [Test]
    public async Task RestoreAsync_WhenTheFileCarriesItsOwnObjects_ShouldLoadOnlyTheRowsOfTheKnownTables()
    {
        await _Source.Services.GetRequiredService<IAuditService>().LogAsync(_User, AuditActions.Reboot, AuditEntityTypes.VirtualMachine, "104");
        await ScalarAsync(_Source.ConnectionString, """
            CREATE TABLE file_table (note text);
            INSERT INTO file_table VALUES ('x');
            CREATE FUNCTION file_function() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN RETURN NEW; END';
            CREATE TRIGGER file_trigger BEFORE INSERT ON app_settings FOR EACH ROW EXECUTE FUNCTION file_function();
            CREATE SCHEMA file_schema;
            CREATE TABLE file_schema.app_settings (key text);
            INSERT INTO app_settings (key, value, updated_at, updated_by) VALUES ('from.the.file', E'line 1\nline 2\t\\end', now(), 'x');
            """);

        await RestoreAsync(_Target, await Engine(_Source).DumpAsync(CancellationToken.None));

        await _Target.Services.GetRequiredService<IAuditService>().LogAsync(_User, AuditActions.Reboot, AuditEntityTypes.VirtualMachine, "105");
        await using var db = await DbAsync(_Target);
        await Assert.MultipleAsync(async () =>
        {
            Assert.That(await ScalarAsync(_Target.ConnectionString, "SELECT to_regclass('public.file_table')::text"), Is.EqualTo(DBNull.Value), "table du fichier");
            Assert.That(await ScalarAsync(_Target.ConnectionString, "SELECT to_regproc('public.file_function')::text"), Is.EqualTo(DBNull.Value), "fonction du fichier");
            Assert.That(await ScalarAsync(_Target.ConnectionString, "SELECT count(*) FROM pg_trigger WHERE tgname = 'file_trigger'"), Is.Zero, "déclencheur du fichier");
            Assert.That(await ScalarAsync(_Target.ConnectionString, "SELECT to_regnamespace('file_schema')::text"), Is.EqualTo(DBNull.Value), "schéma du fichier");
            Assert.That(await db.AppSettings.Where(s => s.Key == "from.the.file").Select(s => s.Value).SingleAsync(), Is.EqualTo("line 1\nline 2\t\\end"));
            Assert.That(await ScalarAsync(_Target.ConnectionString, "SELECT count(*) FROM audit_log WHERE entity_id IN ('104', '105')"), Is.EqualTo(2L),
                "journal du fichier, puis écriture sur la base remplacée (numéros repris)");
            Assert.That(await ScalarAsync(_Target.ConnectionString, "SELECT count(*) FROM pg_trigger WHERE tgname = 'audit_log_ajout_seul'"), Is.EqualTo(1L));
            Assert.That(await ScalarAsync(_Target.ConnectionString, "SELECT count(*) FROM pg_constraint WHERE contype = 'f'"),
                Is.EqualTo(await ScalarAsync(_Source.ConnectionString, "SELECT count(*) FROM pg_constraint WHERE contype = 'f'")), "clés étrangères");
        });
    }

    /// <summary>The commands of the help (Installation, "Going back to the version before"), over a database that was updated: 1.0.0-beta.3 starts on it again.</summary>
    [Test]
    public async Task HelpCommands_WhenTheDatabaseWasUpdated_ShouldBringBackTheOneOfTheBackup()
    {
        var name = "wilco_t_" + Guid.NewGuid().ToString("N")[..12];
        var (back, newer, file) = (name + "_back", name + "_newer", Path.Combine(Path.GetTempPath(), name + ".sql"));
        await ScalarAsync(_Source.ConnectionString, $"CREATE DATABASE {name}");
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(_Source.ConnectionString) { Database = name, Pooling = false }.ConnectionString;
            var options = new DbContextOptionsBuilder<WilcoDbContext>();
            WilcoDbContextOptions.Configure(options, connection);
            await using (var context = new WilcoDbContext(options.Options))
                await context.GetService<IMigrator>().MigrateAsync("20261128104140_DockerHostAccessLevel");
            await ScalarAsync(connection, "INSERT INTO app_settings (key, value, updated_at, updated_by) VALUES ('before.the.update', 'kept', now(), 'x')");
            await RunAsync(connection, "pg_dump", "-f", file, name);
            await new DatabaseInitializer(new DatabaseAccounts(connection), NullLogger<DatabaseInitializer>.Instance).InitializeAsync(CancellationToken.None);
            await Assert.ThrowsAsync<PostgresException>(() => ScalarAsync(connection, $"SELECT {DatabaseAccounts.FormerApplyFunction}()"), "updated");

            await RunAsync(connection, "createdb", back);
            await RunAsync(connection, "psql", "-q", "-1", "-v", "ON_ERROR_STOP=1", "-d", back, "-f", file);
            await RunAsync(connection, "psql", "-d", "postgres", "-c", $"ALTER DATABASE {name} RENAME TO {newer}", "-c", $"ALTER DATABASE {back} RENAME TO {name}");

            await Assert.MultipleAsync(async () =>
            {
                Assert.That(() => ScalarAsync(connection, $"SELECT {DatabaseAccounts.FormerApplyFunction}()"), Throws.Nothing, "1.0.0-beta.3 starts");
                Assert.That(await ScalarAsync(connection, $"SELECT to_regproc('public.{DatabaseAccounts.ApplyFunction}')::text"), Is.EqualTo(DBNull.Value));
                Assert.That(await ScalarAsync(connection, "SELECT value FROM app_settings WHERE key = 'before.the.update'"), Is.EqualTo("kept"));
            });
        }
        finally
        {
            File.Delete(file);
            foreach (var one in new[] { name, back, newer })
                await ApiFactory.DropLaterAsync(one);
        }
    }

    private static async Task RunAsync(string connection, string tool, params string[] arguments)
    {
        var server = new NpgsqlConnectionStringBuilder(connection);
        var start = new ProcessStartInfo(tool, arguments) { RedirectStandardError = true };
        (start.Environment["PGHOST"], start.Environment["PGPORT"]) = (server.Host, server.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        (start.Environment["PGUSER"], start.Environment["PGPASSWORD"]) = (server.Username, server.Password);
        using var process = Process.Start(start)!;
        var error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.That(process.ExitCode, Is.Zero, $"{tool}: {error}");
    }

    [Test]
    public async Task RestoreAsync_WhenTheFileIsFromAnOlderVersion_ShouldLoadItThenApplyTheMissingMigrations()
    {
        var older = "wilco_t_" + Guid.NewGuid().ToString("N")[..12];
        await ScalarAsync(_Source.ConnectionString, $"CREATE DATABASE {older}");
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(_Source.ConnectionString) { Database = older, Pooling = false }.ConnectionString;
            var options = new DbContextOptionsBuilder<WilcoDbContext>();
            WilcoDbContextOptions.Configure(options, connection);
            await using (var context = new WilcoDbContext(options.Options))
                await context.GetService<IMigrator>().MigrateAsync("20261124182108_CoffreSecours");
            await ScalarAsync(connection, "INSERT INTO app_settings (key, value, updated_at, updated_by) VALUES ('from.the.file', 'old', now(), 'x')");

            await RestoreAsync(_Target, await new PostgresDatabaseEngine(new DatabaseAccounts(connection), null!, NullLogger<PostgresDatabaseEngine>.Instance)
                .DumpAsync(CancellationToken.None));

            await using var db = await DbAsync(_Target);
            await Assert.MultipleAsync(async () =>
            {
                Assert.That(await db.AppSettings.AnyAsync(s => s.Key == "from.the.file"), Is.True);
                Assert.That(await db.GuestStops.CountAsync(), Is.Zero, "table d'une migration plus récente");
                Assert.That(await ScalarAsync(_Target.ConnectionString, "SELECT count(*) FROM __ef_migrations"), Is.EqualTo((long)db.Database.GetMigrations().Count()));
            });
        }
        finally
        {
            await ApiFactory.DropLaterAsync(older);
        }
    }

    [Test]
    public async Task RestoreAsync_WhenARowIsRefused_ShouldKeepTheDatabaseAndNotQuoteTheRow()
    {
        await ScalarAsync(_Source.ConnectionString, """
            ALTER TABLE app_settings DROP CONSTRAINT pk_app_settings;
            INSERT INTO app_settings (key, value, updated_at, updated_by) VALUES ('hash-of-a-password', 'a', now(), 'x'), ('hash-of-a-password', 'b', now(), 'x');
            """);
        await ScalarAsync(_Target.ConnectionString, "INSERT INTO app_settings (key, value, updated_at, updated_by) VALUES ('before', 'a', now(), 'x')");
        var dump = await Engine(_Source).DumpAsync(CancellationToken.None);

        var error = await Assert.CatchAsync(() => Engine(_Target).RestoreAsync(dump, null, CancellationToken.None));

        await using var db = await DbAsync(_Target);
        await Assert.MultipleAsync(async () =>
        {
            Assert.That(error, Is.TypeOf<InvalidOperationException>());
            Assert.That(error!.Message, Does.Contain("app_settings").And.Not.Contain("hash-of-a-password"));
            Assert.That(await db.AppSettings.AnyAsync(s => s.Key == "before"), Is.True, "base d'avant intacte");
        });
    }

    [Test]
    public async Task RestoreAsync_WhenTheFileIsNotADatabaseOfTheProgram_ShouldKeepTheDatabase()
    {
        await ScalarAsync(_Source.ConnectionString, "UPDATE __ef_migrations SET migration_id = '20991231000000_Later' WHERE migration_id LIKE '%SignOuts_Required'");
        await ScalarAsync(_Target.ConnectionString, "INSERT INTO app_settings (key, value, updated_at, updated_by) VALUES ('before', 'a', now(), 'x')");
        var dump = await Engine(_Source).DumpAsync(CancellationToken.None);

        await Assert.CatchAsync(() => Engine(_Target).RestoreAsync(dump, null, CancellationToken.None));
        await Assert.CatchAsync(() => Engine(_Target).RestoreAsync([1, 2, 3, 4], null, CancellationToken.None));

        await using var db = await DbAsync(_Target);
        Assert.That(await db.AppSettings.AnyAsync(s => s.Key == "before"), Is.True);
    }

    [Test]
    public async Task DumpAsync_WhenCancelled_ShouldNotLeaveTheToolRunning()
    {
        // The dump waits for this lock: it is still there when the request goes away.
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(_Source.ConnectionString) { Pooling = false }.ConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using (var command = new NpgsqlCommand("LOCK TABLE app_settings IN ACCESS EXCLUSIVE MODE", connection, transaction))
            await command.ExecuteNonQueryAsync();
        using var cancel = new CancellationTokenSource();
        var dump = Engine(_Source).DumpAsync(cancel.Token);
        const string running = "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND application_name = 'pg_dump'";
        for (var i = 0; i < 100 && await ScalarAsync(_Source.ConnectionString, running) is 0L; i++)
            await Task.Delay(100);
        var before = await ScalarAsync(_Source.ConnectionString, running);

        await cancel.CancelAsync();
        await Assert.CatchAsync<OperationCanceledException>(() => dump);

        for (var i = 0; i < 50 && Process.GetProcessesByName("pg_dump").Length > 0; i++)
            await Task.Delay(100);
        Assert.Multiple(() =>
        {
            Assert.That(before, Is.EqualTo(1L));
            Assert.That(Process.GetProcessesByName("pg_dump"), Is.Empty);
        });
    }
}
