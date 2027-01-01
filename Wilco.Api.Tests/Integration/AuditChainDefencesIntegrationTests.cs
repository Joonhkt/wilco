using System.Security.Cryptography;
using Entities.Models;
using Entities.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using NSubstitute.ExceptionExtensions;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Connecteur.Coffre;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Audit chain against somebody who writes in the database: lines erased stay reported whatever is written next, an unreadable or forged line is a
///     break and never the end of the verification, and the log keeps writing.
/// </summary>
[TestFixture]
public sealed class AuditChainDefencesIntegrationTests
{
    private const string Upid = "UPID:pve-node-02:0000130F:00008569:6ADAB00E:qmreboot:104:wilco@pve!wilco:";

    private static readonly AppUser _User = new("user:am", "am@example.com", [], null, null);

    private ApiFactory _Factory = null!;
    private MemoryVault _Secrets = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp() => _Factory = new ApiFactory();

    [SetUp]
    public async Task SetUp()
    {
        await _Factory.ResetAsync();
        // The lines of the startup are those of another key: the log of each test starts empty.
        await ExecuteAsync("DELETE FROM audit_log; DELETE FROM audit_issues_taches;");
        _Secrets = new MemoryVault();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Factory.DisposeAsync();

    /// <summary>What a start of the API makes from the vault and the database.</summary>
    private sealed record Core(AuditChainVault Vault, AuditRepository Repository, AuditService Audit, EtatWilcoService State)
    {
        public Task<string?> LogAsync(string vmId) => Audit.LogAsync(_User, AuditActions.Reboot, AuditEntityTypes.VirtualMachine, vmId);

        public async Task<(bool? Intact, long Breaks)> ReadAsync()
        {
            var read = await State.ReadChainAsync(CancellationToken.None);
            return (read.Bilan?.Intact, read.BreakCount);
        }
    }

    private Core Start(ICoffreSecrets? secrets = null)
    {
        var vault = AuditChainVault.ChargerOuCreer(secrets ?? _Secrets);
        var repository = new AuditRepository(_Factory.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>(), vault);
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(call => SettingRules.AsInteger(call.Arg<SettingDefinition>(), call.Arg<SettingDefinition>().Default));
        settings.GetInteger(EtatWilcoSettings.ChainCacheMinutes).Returns(0L);
        return new Core(vault, repository, new AuditService(repository, TimeProvider.System, new HttpContextAccessor(), NullLogger<AuditService>.Instance),
            new EtatWilcoService(Substitute.For<IDbContextFactory<WilcoDbContext>>(), null!, null!, null!, null!, Substitute.For<IDatacenterRepository>(), repository, vault,
                settings, null!, null!, TimeProvider.System, NullLogger<EtatWilcoService>.Instance));
    }

    private async Task<int> ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_Factory.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SET session_replication_role = replica; " + sql, connection);
        return await command.ExecuteNonQueryAsync();
    }

    private async Task<T> ScalarAsync<T>(string sql)
    {
        await using var connection = new NpgsqlConnection(_Factory.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    private Task DeleteLastAsync() => ExecuteAsync("DELETE FROM audit_log WHERE id = (SELECT max(id) FROM audit_log)");

    [Test]
    public async Task Append_WhenTheEndWasErasedWhileStopped_ShouldStillReportIt()
    {
        var before = Start();
        await before.LogAsync("101");
        await before.LogAsync("102");
        before.Vault.SaveWritten();
        await DeleteLastAsync();

        var after = Start();
        await after.LogAsync("103");

        Assert.That((await after.ReadAsync()).Intact, Is.False);
    }

    [Test]
    public async Task Append_WhenTheEndIsErasedWhileRunning_ShouldReportItUntilAnAdministratorAsksForTheResume()
    {
        var core = Start();
        await core.LogAsync("101");
        await core.LogAsync("102");
        var intact = await core.ReadAsync();
        await DeleteLastAsync();
        await core.LogAsync("103");

        var erased = await core.ReadAsync();
        core.Vault.SaveWritten();
        var restarted = await Start().ReadAsync();
        var users = Substitute.For<ICurrentUserAccessor>();
        users.Current.Returns(_User);
        await new AuditChainController(core.Audit, users, core.Vault).ResumeChainAsync();
        core.State.RelireChaine();
        var resumed = await core.ReadAsync();

        Assert.Multiple(() =>
        {
            Assert.That(intact.Intact, Is.True);
            Assert.That(erased.Intact, Is.False);
            Assert.That(restarted.Intact, Is.False, "gardé au coffre");
            Assert.That(resumed.Intact, Is.True, "repris par un administrateur, au journal");
        });
    }

    [Test]
    public async Task Append_WhenAnOutcomeIsErased_ShouldReportItToo()
    {
        var core = Start();
        await core.Audit.CompleteTaskAsync(Upid, TaskState.Ok, "OK");
        await core.Audit.CompleteTaskAsync(Upid, TaskState.Ok, "OK");
        await ExecuteAsync("DELETE FROM audit_issues_taches WHERE id = (SELECT max(id) FROM audit_issues_taches)");
        await core.Audit.CompleteTaskAsync(Upid, TaskState.Ok, "OK");

        Assert.That((await core.ReadAsync()).Intact, Is.False);
    }

    [TestCase("UPDATE audit_log SET timestamp = 'infinity' WHERE id = (SELECT max(id) FROM audit_log)")]
    [TestCase("UPDATE audit_log SET timestamp = '-infinity' WHERE id = (SELECT max(id) FROM audit_log)")]
    [TestCase("UPDATE audit_log SET timestamp = '20000-01-01' WHERE id = (SELECT max(id) FROM audit_log)")]
    [TestCase("UPDATE audit_log SET hash = '\\x01' WHERE id = (SELECT min(id) FROM audit_log)")]
    [TestCase("UPDATE audit_log SET previous_hash = '\\x01' WHERE id = (SELECT max(id) FROM audit_log)")]
    [TestCase("""
        INSERT INTO audit_log (id, timestamp, user_id, user_email, action, entity_type, entity_id, success, duration_ms) OVERRIDING SYSTEM VALUE
        VALUES (-5, now(), 'user:x', 'x@example.com', 'Reboot', 'VirtualMachine', '1', true, 0)
        """)]
    public async Task ReadChain_WhenALineIsUnreadableOrForged_ShouldReportABreak(string forged)
    {
        var core = Start();
        await core.LogAsync("101");
        await core.LogAsync("102");
        await core.LogAsync("103");
        Assert.That(await ExecuteAsync(forged), Is.EqualTo(1));

        var read = await core.ReadAsync();

        Assert.That(read.Intact, Is.False);
        Assert.That(read.Breaks, Is.Positive);
    }

    [Test]
    public async Task Append_WhenTheHashOfTheLastLineIsDamaged_ShouldKeepWriting()
    {
        var core = Start();
        await core.LogAsync("101");
        await core.LogAsync("102");
        await ExecuteAsync("UPDATE audit_log SET hash = '\\x01' WHERE id = (SELECT max(id) FROM audit_log)");

        var number = await core.LogAsync("103");

        Assert.That(number, Is.Not.Null);
        Assert.That((await core.ReadAsync()).Intact, Is.False);
    }

    [Test]
    public async Task ResumeChain_WhenItsLineCannotBeWritten_ShouldWithdrawTheRequestAndSayIt()
    {
        var core = Start();
        var audit = Substitute.For<IAuditService>();
        audit.LogAsync(Arg.Any<AppUser>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<AuditContext?>()).Returns((string?)null);
        var users = Substitute.For<ICurrentUserAccessor>();
        users.Current.Returns(_User);

        await Assert.ThrowsAsync<ApiException>(() => new AuditChainController(audit, users, core.Vault).ResumeChainAsync());

        Assert.That(core.Vault.ResumeRequested, Is.False);
    }

    [Test]
    public async Task Append_WhenTheVaultCannotBeWrittenAfterTheLine_ShouldStillGiveTheOperationNumber()
    {
        var core = Start();
        core.Vault.SaveEvery = 1;
        await core.LogAsync("101");
        _Secrets.Refuses = true;

        var number = await core.LogAsync("102");

        Assert.That(number, Is.Not.Null.And.Not.Empty);
        Assert.That(await ScalarAsync<long>("SELECT count(*) FROM audit_log"), Is.EqualTo(2L));
    }

    [Test]
    public async Task CompleteTask_WhenTheOutcomeCarriesANulCharacter_ShouldStoreItCleaned()
    {
        var core = Start();

        await core.Audit.CompleteTaskAsync(Upid, TaskState.Error, "migration\0aborted");

        Assert.That(await ScalarAsync<string>("SELECT string_agg(task_status, '|') FROM audit_issues_taches"), Is.EqualTo("migration\uFFFDaborted"));
        Assert.That((await core.ReadAsync()).Intact, Is.True);
    }

    [Test]
    public async Task CompleteTask_WhenTheDatabaseRefuses_ShouldTellTheCaller()
    {
        var repository = Substitute.For<IAuditRepository>();
        repository.CompleteTaskAsync(default!, default, default!, default, default, default).ThrowsAsyncForAnyArgs(new InvalidOperationException("base indisponible"));
        var audit = new AuditService(repository, TimeProvider.System, new HttpContextAccessor(), NullLogger<AuditService>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(() => audit.CompleteTaskAsync(Upid, TaskState.Ok, "OK"));
    }

    [Test]
    public async Task LogAsync_WhenTheLineIsNotWritten_ShouldRememberWhen()
    {
        var repository = Substitute.For<IAuditRepository>();
        repository.InsertAsync(default!, default).ThrowsAsyncForAnyArgs(new InvalidOperationException("base indisponible"));
        var vault = AuditChainVault.ChargerOuCreer(_Secrets);
        var audit = new AuditService(repository, TimeProvider.System, new HttpContextAccessor(), NullLogger<AuditService>.Instance, chainVault: vault);

        await audit.LogAsync(_User, AuditActions.Reboot, AuditEntityTypes.VirtualMachine, "101");

        Assert.That(vault.LastFailure, Is.Not.Null);
    }

    [Test]
    public async Task Append_WhenTheObjectIsVeryLong_ShouldCutItAndWriteTheLine()
    {
        var core = Start();

        // Not compressible: a repeated text would fit in the index.
        await core.LogAsync("/api/" + Convert.ToHexString(RandomNumberGenerator.GetBytes(8000)));

        Assert.That(await ScalarAsync<long>("SELECT count(*) FROM audit_log"), Is.EqualTo(1L));
        Assert.That(await ScalarAsync<string>("SELECT max(entity_id) FROM audit_log"), Does.StartWith("/api/").And.EndsWith("…"));
    }

    private sealed class MemoryVault : ICoffreSecrets
    {
        private readonly Dictionary<string, string> _Secrets = new(StringComparer.Ordinal);

        public bool Refuses { get; set; }

        public string? Lire(CleSecret cle) => _Secrets.GetValueOrDefault(cle.Texte);

        public void Ecrire(CleSecret cle, string valeur)
        {
            if (Refuses)
                throw new IOException("disque plein");
            _Secrets[cle.Texte] = valeur;
        }

        public bool Effacer(CleSecret cle) => _Secrets.Remove(cle.Texte);
    }
}
