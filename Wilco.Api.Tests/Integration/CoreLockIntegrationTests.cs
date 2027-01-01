using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>One core per database: a second one is refused, whatever its version, until the first one has stopped.</summary>
[TestFixture]
public sealed class CoreLockIntegrationTests
{
    private string _Name = null!;
    private NpgsqlConnection _Server = null!;
    private DatabaseAccounts _Accounts = null!;
    private IHostApplicationLifetime _Lifetime = null!;

    [SetUp]
    public async Task SetUp()
    {
        await using var factory = new ApiFactory();
        var server = new NpgsqlConnectionStringBuilder(factory.ConnectionString);
        _Name = "wilco_t_verrou_" + Guid.NewGuid().ToString("N")[..10];
        _Accounts = new DatabaseAccounts(new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = _Name }.ConnectionString);
        _Lifetime = Substitute.For<IHostApplicationLifetime>();
        _Server = await OpenAsync(new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = "postgres" }.ConnectionString);
        // Name generated above, never from external input.
        await ScalarAsync(_Server, $"CREATE DATABASE {_Name}");
        await new DatabaseInitializer(_Accounts, NullLogger<DatabaseInitializer>.Instance).InitializeAsync(CancellationToken.None);
    }

    [TearDown]
    public async Task TearDown()
    {
        Environment.ExitCode = 0;
        await ScalarAsync(_Server, $"DROP DATABASE IF EXISTS {_Name} WITH (FORCE)");
        await _Server.DisposeAsync();
    }

    private CoreLock Core(double patience = 0) => new(_Accounts, _Lifetime, NullLogger<CoreLock>.Instance)
    {
        Patience = TimeSpan.FromSeconds(patience), Pause = TimeSpan.FromMilliseconds(50), CheckEvery = TimeSpan.FromMilliseconds(50)
    };

    private static async Task<NpgsqlConnection> OpenAsync(string account)
    {
        var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(account) { Pooling = false }.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static async Task<object?> ScalarAsync(NpgsqlConnection connection, string sql)
    {
        // Dropping a database waits for a checkpoint, long while the other tests write.
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 120 };
        return await command.ExecuteScalarAsync();
    }

    /// <summary>What a restart of PostgreSQL does to the session of the lock.</summary>
    private const string CutLock = "SELECT count(pg_terminate_backend(pid, 5000)) FROM pg_locks WHERE locktype = 'advisory' AND granted "
                                   + "AND database = (SELECT oid FROM pg_database WHERE datname = current_database())";

    private const string Holders = "SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND granted "
                                   + "AND database = (SELECT oid FROM pg_database WHERE datname = current_database())";

    [Test]
    public async Task Take_WhenAnotherCoreRuns_ShouldRefuseTheStart()
    {
        await using var first = Core();
        await first.TakeAsync(CancellationToken.None);
        await using var second = Core();

        Assert.That(() => second.TakeAsync(CancellationToken.None),
            Throws.InvalidOperationException.With.Message.Contains("another core uses this database: stop it first"));
    }

    [Test]
    public async Task Take_WhenTheFirstCoreStops_ShouldWaitForItThenStart()
    {
        var first = Core();
        await first.TakeAsync(CancellationToken.None);
        await using var second = Core(patience: 20);

        var start = second.TakeAsync(CancellationToken.None);
        await Task.Delay(300);
        Assert.That(start.IsCompleted, Is.False, "le premier tourne encore");
        await first.DisposeAsync();

        Assert.That(() => start, Throws.Nothing);
    }

    /// <summary>A core of an earlier version, or in another language that has not taken the lock yet: only its session shows.</summary>
    [Test]
    public async Task Take_WhenASessionOfTheApplicationIsOpen_ShouldRefuseTheStart()
    {
        await using var core = Core();
        await using (await OpenAsync(_Accounts.App))
            Assert.That(() => core.TakeAsync(CancellationToken.None), Throws.InvalidOperationException);
        await using var patient = Core(patience: 20);

        Assert.That(() => patient.TakeAsync(CancellationToken.None), Throws.Nothing);
    }

    /// <summary>Backup, export and import (owner account) neither hold a core back nor wait for it.</summary>
    [Test]
    public async Task Take_WhenTheOwnerIsConnected_ShouldStart()
    {
        await using var backup = await OpenAsync(_Accounts.Owner);
        await using var core = Core();

        await core.TakeAsync(CancellationToken.None);

        Assert.That(await ScalarAsync(backup, "SELECT count(*) FROM endpoints"), Is.Zero);
    }

    /// <summary>The same key as the other version of the core: written here in full.</summary>
    [Test]
    public async Task Take_WhenTheKeyIsAlreadyHeld_ShouldRefuseTheStart()
    {
        await using var other = await OpenAsync(_Accounts.Owner);
        await ScalarAsync(other, "SELECT pg_advisory_lock(x'5743434F45555201'::bigint)");
        await using var core = Core();

        Assert.That(() => core.TakeAsync(CancellationToken.None), Throws.InvalidOperationException);
    }

    [Test]
    public async Task Run_WhenTheLockIsLost_ShouldTakeItAgain()
    {
        await using var owner = await OpenAsync(_Accounts.Owner);
        await using var core = Core(patience: 5);
        await core.TakeAsync(CancellationToken.None);
        await core.StartAsync(CancellationToken.None);

        await ScalarAsync(owner, CutLock);

        Assert.That(() => ScalarAsync(owner, Holders).GetAwaiter().GetResult(), Is.EqualTo(1L).After(5000, 50), "verrou repris");
        await core.StopAsync(CancellationToken.None);
        _Lifetime.DidNotReceive().StopApplication();
    }

    [Test]
    public async Task Run_WhenTheLostLockIsTakenByAnother_ShouldStopThisCore()
    {
        await using var owner = await OpenAsync(_Accounts.Owner);
        // Its patience is for a start: once it has lost the lock, each second is a second with two cores.
        await using var core = Core(patience: 60);
        await core.TakeAsync(CancellationToken.None);
        // The other core waits for its turn: it gets the lock as soon as it is free.
        await using var other = await OpenAsync(_Accounts.Owner);
        var taken = ScalarAsync(other, $"SELECT pg_advisory_lock({CoreLock.Key})");
        await ScalarAsync(owner, CutLock);
        await taken;
        await core.StartAsync(CancellationToken.None);

        Assert.That(() => _Lifetime.ReceivedCalls().Count(), Is.EqualTo(1).After(5000, 50), "arrêt demandé");
        Assert.That(Environment.ExitCode, Is.EqualTo(1));
    }
}
