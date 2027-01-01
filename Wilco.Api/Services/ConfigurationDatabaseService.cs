using System.Globalization;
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

    /// <summary>
    ///     Replaces the rows of the whole database with those of a dump, in a single transaction: on failure, the database stays as before. Schema and
    ///     functions are those of the program, never those of the file. <paramref name="beforeCommit" /> (null: none) finishes the restored
    ///     database in the same transaction.
    /// </summary>
    Task RestoreAsync(byte[] dump, Func<WilcoDbContext, CancellationToken, Task>? beforeCommit, CancellationToken ct);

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

    /// <summary>
    ///     Replaces the database; returns the name of the backup made before. <paramref name="beforeCommit" />: last changes on the database of the
    ///     file, in the transaction of the replacement (never on the backup put back).
    /// </summary>
    Task<string> ReplaceAsync(byte[] dump, Func<WilcoDbContext, CancellationToken, Task>? beforeCommit, CancellationToken ct);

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

    public async Task<string> ReplaceAsync(byte[] dump, Func<WilcoDbContext, CancellationToken, Task>? beforeCommit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dump);
        var backup = await engine.DumpAsync(ct);
        CreateFolder();
        var name = $"{BackupPrefix}{time.GetUtcNow().ToString("yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture)}{BackupExtension}";
        var path = Path.Combine(Folder, name);
        await WriteBackupAsync(path, backup, ct);
        logger.LogWarning("Remplacement de la base : sauvegarde {Backup} ({Bytes} octets) faite avant", name, backup.Length);

        // Once started, the replacement goes all the way (or until the backup is put back): no cancellation halfway.
        try
        {
            await engine.RestoreAsync(dump, beforeCommit, CancellationToken.None);
            await engine.MigrateAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Remplacement de la base en échec : remise de la sauvegarde {Backup}", name);
            try
            {
                await engine.RestoreAsync(await ReadBackupAsync(path, backup), null, CancellationToken.None);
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

    private void CreateFolder()
    {
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(Folder);
        else
            Directory.CreateDirectory(Folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    /// <summary>Backup on the disk for good, for the API account only, and read again: without a readable backup, nothing is replaced.</summary>
    private async Task WriteBackupAsync(string path, byte[] backup, CancellationToken ct)
    {
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        await using (var file = new FileStream(path, options))
        {
            await file.WriteAsync(encryption.EncryptBytes(backup), ct);
            file.Flush(flushToDisk: true);
        }

        if (!encryption.DecryptBytes(await File.ReadAllBytesAsync(path, ct)).AsSpan().SequenceEqual(backup))
            throw new IOException($"Sauvegarde {Path.GetFileName(path)} relue différente de ce qui a été écrit");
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
///     through <c>PGPASSWORD</c>, never as an argument. The restore only takes the rows of the file (<see cref="DatabaseRebuild" />), in ONE
///     transaction: if something fails, PostgreSQL cancels everything and the database stays intact.
/// </summary>
/// <remarks>Backup, putting back and migrations with the owner account (separate accounts): roles and grants set again after putting back.</remarks>
internal sealed class PostgresDatabaseEngine(DatabaseAccounts accounts, IDbContextFactory<WilcoDbContext> contexts, ILogger<PostgresDatabaseEngine> logger)
    : IDatabaseEngine
{
    public async Task<long> SizeAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.Database.SqlQueryRaw<long>("SELECT pg_database_size(current_database()) AS \"Value\"").SingleAsync(ct);
    }

    public async Task<byte[]> DumpAsync(CancellationToken ct)
    {
        using var process = PostgresTools.Start("pg_dump", ["--format=custom", "--no-owner", "--no-privileges"], new NpgsqlConnectionStringBuilder(accounts.Owner));
        try
        {
            process.StandardInput.Close();
            using var output = new MemoryStream();
            var errors = process.StandardError.ReadToEndAsync(ct);
            await process.StandardOutput.BaseStream.CopyToAsync(output, ct);
            await process.WaitForExitAsync(ct);
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"pg_dump : {PostgresTools.Trim(await errors)}");
            return output.ToArray();
        }
        finally
        {
            // Request cancelled: the tool does not go on reading the whole database for nobody.
            PostgresTools.Kill(process);
        }
    }

    public Task RestoreAsync(byte[] dump, Func<WilcoDbContext, CancellationToken, Task>? beforeCommit, CancellationToken ct) =>
        new DatabaseRebuild(accounts, arguments => PostgresTools.Start("pg_restore", arguments, null), logger).RunAsync(dump, beforeCommit, ct);

    public async Task MigrateAsync(CancellationToken ct)
    {
        await using (var db = accounts.CreateOwnerContext())
            await db.Database.MigrateAsync(ct);
        await accounts.ApplyAsync(logger, ct);
    }
}
