using Npgsql;

namespace Wilco.Api.Data;

/// <summary>
///     One core per database, whatever its version: an advisory lock held on its own connection for as long as this core runs. Taken before the
///     migrations and before any write; lost with its connection (PostgreSQL restarted), it is taken again, and this core stops if another one has it.
/// </summary>
/// <remarks>
///     Owner account: the one of the application does not exist yet on a new database. Backup, export and import use the owner account too, without the
///     lock: they neither wait for it nor hold it back.
/// </remarks>
internal sealed class CoreLock(DatabaseAccounts accounts, IHostApplicationLifetime lifetime, ILogger<CoreLock> logger) : BackgroundService, IAsyncDisposable
{
    /// <summary>Key of the lock, the same for every version of the core: never to be changed.</summary>
    internal const long Key = 0x5743_434F_4555_5201;

    internal const string Refusal = "Un autre cœur utilise cette base : l'arrêter d'abord (another core uses this database: stop it first)";

    // Session of this core, recognised after a cut that the server has not seen yet.
    private readonly string _Session = "wilco-core-" + Guid.NewGuid().ToString("N");
    private NpgsqlConnection? _Connection;

    /// <summary>Time left to a core that is stopping (container replaced).</summary>
    internal TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>Time left to the server to end the lost session of this core. Longer, two cores would write.</summary>
    internal TimeSpan RetakePatience { get; init; } = TimeSpan.FromSeconds(2);

    internal TimeSpan Pause { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Between two checks that the lock is still held.</summary>
    internal TimeSpan CheckEvery { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Takes the lock, or refuses the start after <see cref="Patience" />.</summary>
    public async Task TakeAsync(CancellationToken ct)
    {
        // A core of an earlier version does not know the lock: its sessions give it away.
        if (!await TryTakeAsync($"NOT EXISTS (SELECT FROM pg_stat_activity WHERE datname = current_database() AND usename = '{DatabaseAccounts.AppRole}')", Patience, ct))
            throw new InvalidOperationException(Refusal);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Not taken: tests, whose factories share a database.
        while (_Connection is not null)
        {
            await Task.Delay(CheckEvery, stoppingToken);
            try
            {
                if (await HeldAsync(_Connection, stoppingToken))
                    continue;
                logger.LogWarning("Verrou de la base perdu : repris dès que PostgreSQL répond");
                if (await TryTakeAsync("true", RetakePatience, stoppingToken))
                    continue;
                logger.LogCritical("{Refusal}. Arrêt de ce cœur", Refusal);
                Environment.ExitCode = 1;
                lifetime.StopApplication();
                return;
            }
            catch (NpgsqlException e)
            {
                logger.LogWarning(e, "Verrou de la base : PostgreSQL ne répond pas, nouvel essai");
            }
        }
    }

    /// <summary>Lock taken on a new connection, once <paramref name="alone" /> (SQL condition) is true; false after <paramref name="patience" />.</summary>
    private async Task<bool> TryTakeAsync(string alone, TimeSpan patience, CancellationToken ct)
    {
        var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(accounts.Owner)
        {
            Pooling = false, ApplicationName = _Session, CommandTimeout = 10
        }.ConnectionString);
        try
        {
            await connection.OpenAsync(ct);
            await ReadAsync(connection, $"SELECT count(pg_terminate_backend(pid)) >= 0 FROM pg_stat_activity WHERE application_name = '{_Session}' AND pid <> pg_backend_pid()", ct);
            var end = DateTime.UtcNow + patience;
            while (!await ReadAsync(connection, $"SELECT CASE WHEN {alone} THEN pg_try_advisory_lock({Key}) ELSE false END", ct))
            {
                if (DateTime.UtcNow >= end)
                    return false;
                await Task.Delay(Pause, ct);
            }

            (var lost, _Connection, connection) = (_Connection, connection, null);
            if (lost is not null)
                await lost.DisposeAsync();
            return true;
        }
        finally
        {
            if (connection is not null)
                await connection.DisposeAsync();
        }
    }

    private static async Task<bool> HeldAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        try
        {
            return await ReadAsync(connection, "SELECT true", ct);
        }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException)
        {
            return false;
        }
    }

    private static async Task<bool> ReadAsync(NpgsqlConnection connection, string sql, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(ct) is true;
    }

    /// <summary>Given back last, once everything that writes has stopped.</summary>
    public async ValueTask DisposeAsync()
    {
        Dispose();
        if (_Connection is { } connection)
            await connection.DisposeAsync();
    }
}
