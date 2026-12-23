using System.Diagnostics;
using System.Globalization;
using System.Text;
using Entities.Interfaces;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using Wilco.Api.Configuration;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>The application's PostgreSQL database, seen as a whole: size, dump, atomic restore, migrations.</summary>
public interface IDatabaseEngine
{
    /// <summary>Size of the database, in bytes.</summary>
    Task<long> SizeAsync(CancellationToken ct);

    /// <summary>Dump complet (<c>pg_dump</c>, format custom).</summary>
    Task<byte[]> DumpAsync(CancellationToken ct);

    /// <summary>Replaces the whole database with a dump, in a single transaction: on failure, the database stays as before.</summary>
    Task RestoreAsync(byte[] dump, CancellationToken ct);

    /// <summary>Replays the EF Core migrations (file of an older version).</summary>
    Task MigrateAsync(CancellationToken ct);
}

/// <summary>
///     Full database of an export: dump, and total replacement with an automatic backup BEFORE (<c>sauvegardes</c>
///     folder of the API data) and that backup put back if the restore or the migrations fail.
/// </summary>
public interface IConfigurationDatabaseService
{
    Task<long> SizeAsync(CancellationToken ct);
    Task<byte[]> DumpAsync(CancellationToken ct);

    /// <summary>Replaces the database; returns the name of the backup made before.</summary>
    Task<string> ReplaceAsync(byte[] dump, CancellationToken ct);

    /// <summary>Erases the backups beyond the number kept or older than the retention (Settings › Security).</summary>
    void Purge();
}

internal sealed class ConfigurationDatabaseService(
    IDatabaseEngine engine,
    IEncryptionService encryption,
    ISettingsService settings,
    IOptions<WilcoOptions> options,
    TimeProvider time,
    ILogger<ConfigurationDatabaseService> logger) : IConfigurationDatabaseService
{
    private const string BackupPrefix = "pre-import-";
    // Backup encrypted with the API key (PO); the earlier clear ".dump" files are purged like the others.
    private const string BackupExtension = ".dump.enc";
    private const string PlainBackupExtension = ".dump";

    private string Folder => Path.Combine(Path.GetFullPath(options.Value.DataDirectory), "sauvegardes");

    public Task<long> SizeAsync(CancellationToken ct) => engine.SizeAsync(ct);

    public Task<byte[]> DumpAsync(CancellationToken ct) => engine.DumpAsync(ct);

    public async Task<string> ReplaceAsync(byte[] dump, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dump);
        var backup = await engine.DumpAsync(ct);
        Directory.CreateDirectory(Folder);
        var name = $"{BackupPrefix}{time.GetUtcNow().ToString("yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture)}{BackupExtension}";
        var path = Path.Combine(Folder, name);
        await File.WriteAllBytesAsync(path, encryption.EncryptBytes(backup), ct);
        logger.LogWarning("Remplacement de la base : sauvegarde {Backup} ({Bytes} octets) faite avant", name, backup.Length);

        // Once started, the replacement goes all the way (or until the backup is put back): no cancellation halfway.
        try
        {
            await engine.RestoreAsync(dump, CancellationToken.None);
            await engine.MigrateAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Remplacement de la base en échec : remise de la sauvegarde {Backup}", name);
            try
            {
                await engine.RestoreAsync(await ReadBackupAsync(path, backup), CancellationToken.None);
                await engine.MigrateAsync(CancellationToken.None);
            }
            catch (Exception again)
            {
                logger.LogCritical(again, "Remise de la sauvegarde {Backup} impossible", name);
                throw ApiException.BadRequest(string.Format(CultureInfo.CurrentCulture, Messages.Configuration_DatabaseRestoreLost, name), again.Message);
            }

            throw ApiException.BadRequest(Messages.Configuration_DatabaseFailed, ex.Message);
        }

        Purge();
        return name;
    }

    /// <summary>
    ///     Putting back: the backup read again from disk and decrypted; if unreadable (erased, altered), the copy kept in memory is used, so as
    ///     never to lose the previous database.
    /// </summary>
    private async Task<byte[]> ReadBackupAsync(string path, byte[] kept)
    {
        try
        {
            return encryption.DecryptBytes(await File.ReadAllBytesAsync(path, CancellationToken.None));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            logger.LogError(ex, "Sauvegarde {Backup} illisible : la copie en mémoire est remise", Path.GetFileName(path));
            return kept;
        }
    }

    public void Purge()
    {
        if (!Directory.Exists(Folder))
            return;
        var backups = Directory.EnumerateFiles(Folder, $"{BackupPrefix}*")
            .Where(path => path.EndsWith(BackupExtension, StringComparison.Ordinal) || path.EndsWith(PlainBackupExtension, StringComparison.Ordinal))
            .Select(path => (Name: Path.GetFileName(path), At: new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero)));
        foreach (var name in ConfigurationImportRules.BackupsToDelete(backups, (int)settings.GetInteger(ConfigurationTransferSettings.BackupsKept),
                     (int)settings.GetInteger(ConfigurationTransferSettings.BackupsDays), time.GetUtcNow()))
        {
            File.Delete(Path.Combine(Folder, name));
            logger.LogInformation("Sauvegarde automatique {Backup} effacée", name);
        }
    }
}

/// <summary>
///     <c>pg_dump</c> and <c>pg_restore</c> on the database of the API's connection string (PostgreSQL client of the image). The password goes
///     through <c>PGPASSWORD</c>, never as an argument. The restore is a <c>pg_restore</c> script replayed by <c>psql</c> in ONE transaction,
///     preceded by the erasure of the <c>public</c> schema: if a statement fails, PostgreSQL cancels everything and the database stays intact.
/// </summary>
/// <remarks>Backup, putting back and migrations with the owner account (separate accounts): roles and grants set again after putting back.</remarks>
internal sealed class PostgresDatabaseEngine(DatabaseAccounts accounts, IDbContextFactory<WilcoDbContext> contexts, ILogger<PostgresDatabaseEngine> logger)
    : IDatabaseEngine
{
    private NpgsqlConnectionStringBuilder Connection => new(accounts.Owner);

    public async Task<long> SizeAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.Database.SqlQueryRaw<long>("SELECT pg_database_size(current_database()) AS \"Value\"").SingleAsync(ct);
    }

    public async Task<byte[]> DumpAsync(CancellationToken ct)
    {
        using var process = Start("pg_dump", ["--format=custom", "--no-owner", "--no-privileges"]);
        process.StandardInput.Close();
        using var output = new MemoryStream();
        var errors = process.StandardError.ReadToEndAsync(ct);
        await process.StandardOutput.BaseStream.CopyToAsync(output, ct);
        await process.WaitForExitAsync(ct);
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"pg_dump : {Trim(await errors)}");
        return output.ToArray();
    }

    public async Task RestoreAsync(byte[] dump, CancellationToken ct)
    {
        using var restore = Start("pg_restore", ["--no-owner", "--no-privileges", "--file=-"], noDatabase: true);
        using var psql = Start("psql",
        [
            "--no-psqlrc", "--quiet", "--single-transaction", "--set=ON_ERROR_STOP=1", "--command=DROP SCHEMA public CASCADE; CREATE SCHEMA public;",
            "--file=-"
        ]);
        var restoreErrors = restore.StandardError.ReadToEndAsync(ct);
        var psqlErrors = psql.StandardError.ReadToEndAsync(ct);
        var psqlOutput = psql.StandardOutput.ReadToEndAsync(ct);
        var pipe = Task.Run(async () =>
        {
            await restore.StandardOutput.BaseStream.CopyToAsync(psql.StandardInput.BaseStream, ct);
            psql.StandardInput.Close();
        }, ct);
        var write = Task.Run(async () =>
        {
            await restore.StandardInput.BaseStream.WriteAsync(dump, ct);
            restore.StandardInput.Close();
        }, ct);
        // psql stopped early (ON_ERROR_STOP): no one reads pg_restore any more, which no longer reads the dump; the write would wait forever.
        // The first failure (or pg_restore exiting before the end of the dump) stops both, with their errors.
        var first = await Task.WhenAny(write, pipe);
        if (first.IsFaulted || (first == pipe && !write.IsCompleted))
        {
            Kill(restore);
            Kill(psql);
            await Task.WhenAll(restore.WaitForExitAsync(CancellationToken.None), psql.WaitForExitAsync(CancellationToken.None));
            throw new InvalidOperationException($"restauration : {Trim(await restoreErrors)} {Trim(await psqlErrors)}".Trim());
        }

        await Task.WhenAll(write, pipe);
        await Task.WhenAll(restore.WaitForExitAsync(ct), psql.WaitForExitAsync(ct));
        await psqlOutput;
        if (restore.ExitCode != 0 || psql.ExitCode != 0)
            throw new InvalidOperationException($"restauration : {Trim(await restoreErrors)} {Trim(await psqlErrors)}".Trim());
    }

    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Already exited.
        }
    }

    public async Task MigrateAsync(CancellationToken ct)
    {
        await using (var db = accounts.CreateOwnerContext())
            await db.Database.MigrateAsync(ct);
        await accounts.ApplyAsync(logger, ct);
    }

    private Process Start(string tool, string[] arguments, bool noDatabase = false)
    {
        var connection = Connection;
        var info = new ProcessStartInfo(tool)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            StandardErrorEncoding = Encoding.UTF8
        };
        if (!noDatabase)
        {
            info.ArgumentList.Add($"--host={connection.Host}");
            info.ArgumentList.Add($"--port={connection.Port}");
            info.ArgumentList.Add($"--username={connection.Username}");
            info.ArgumentList.Add($"--dbname={connection.Database}");
            info.Environment["PGPASSWORD"] = connection.Password ?? "";
        }

        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);
        return Process.Start(info) ?? throw new InvalidOperationException($"{tool} introuvable");
    }

    private static string Trim(string text) => text.Length > 2000 ? text[..2000] : text.Trim();
}
