using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Append-only and chained audit: the outcome of a task is added without touching the row that started it, and the
///     verification detects a row modified, deleted or inserted directly in the database.
/// </summary>
[TestFixture]
public sealed class AuditChainIntegrationTests
{
    private const string Upid = "UPID:pve-node-02:0000130F:00008569:6ADAB00E:qmreboot:104:wilco@pve!wilco:";

    private static readonly AppUser _User = new("user:am", "am@example.com", [], null, null);

    private ApiFactory _Factory = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp() => _Factory = new ApiFactory();

    [SetUp]
    public Task SetUp() => _Factory.ResetAsync();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Factory.DisposeAsync();

    private IAuditService Audit => _Factory.Services.GetRequiredService<IAuditService>();

    private IAuditRepository Repository => _Factory.Services.GetRequiredService<IAuditRepository>();

    private async Task<long> LogAsync(string vmId, string? upid = null)
    {
        await Audit.LogAsync(_User, AuditActions.Reboot, AuditEntityTypes.VirtualMachine, vmId, new AuditContext { EntityName = "web-" + vmId, Upid = upid });
        var page = await Repository.QueryAsync(new AuditQuery { EntityId = vmId, PageSize = 1 }, CancellationToken.None);
        return page.Items[0].Id;
    }

    private async Task<int> ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_Factory.ConnectionString);
        await connection.OpenAsync();
        // Tampering by a superuser, who alone can disable the append-only audit trigger: the chain sees it.
        await using var command = new NpgsqlCommand("SET session_replication_role = replica; " + sql, connection);
        return await command.ExecuteNonQueryAsync();
    }

    private Task<AuditChainVerification> VerifyAsync() => Repository.VerifyChainAsync(null, null, null, null, CancellationToken.None);

    [Test]
    public async Task VerifyChain_WhenEntriesAndTaskOutcomesAreWrittenByTheJournal_ShouldBeIntact()
    {
        await LogAsync("101");
        await LogAsync("104", Upid);
        await Audit.CompleteTaskAsync(Upid, TaskState.Ok, "OK");

        var report = await VerifyAsync();

        Assert.Multiple(() =>
        {
            Assert.That(report.Intact, Is.True, $"{report.Entries.Break} {report.Entries.BreakId} / {report.Outcomes.Break}");
            Assert.That(report.Entries.Checked, Is.GreaterThanOrEqualTo(2));
            Assert.That(report.Outcomes.Checked, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task Insert_WhenATextCarriesANulCharacter_ShouldStoreTheLineAndKeepTheChainValid()
    {
        var who = new AppUser("local:ad\0min", "ad\0min\uD83D", [], null, null);
        await Audit.LogAsync(who, AuditActions.LocalLogin, AuditEntityTypes.User, "ad\0min", new AuditContext { EntityName = "ad\0min\uD83D", Success = false });

        var page = await Repository.QueryAsync(new AuditQuery { EntityId = "ad\uFFFDmin", PageSize = 1 }, CancellationToken.None);
        var report = await VerifyAsync();

        Assert.Multiple(() =>
        {
            Assert.That(page.Items, Has.Count.EqualTo(1), "la ligne est rangée, pas perdue");
            Assert.That(page.Items[0].EntityName, Is.EqualTo("ad\uFFFDmin\uFFFD"));
            Assert.That(report.Intact, Is.True, $"{report.Entries.Break} {report.Entries.BreakId}");
        });
    }

    [Test]
    public async Task VerifyChain_WhenTheNewestRowsAreDeletedAfterAVerification_ShouldBreak()
    {
        await LogAsync("201");
        var first = await VerifyAsync();
        await LogAsync("202");
        var last = await LogAsync("203");
        await ExecuteAsync($"DELETE FROM audit_log WHERE id >= {last - 1}");

        // Like the State page of wilco: resuming from the last verification, the last row written by the API must be checked again.
        var written = Vault.WrittenHeads;
        var resumed = await Repository.VerifyChainAsync(EtatWilcoService.Required(written.Entries, first.Entries.Resume),
            EtatWilcoService.Required(written.Outcomes, first.Outcomes.Resume), first.Entries.Resume, first.Outcomes.Resume, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(first.Intact, Is.True);
            Assert.That(written.Entries?.Id, Is.EqualTo(last), "tête notée à l'ajout");
            Assert.That(resumed.Intact, Is.False, "fin du journal supprimée");
            Assert.That(resumed.Entries.Break, Is.EqualTo(AuditChainBreak.KnownHeadMissing));
        });
    }

    [Test]
    public async Task CompleteTask_WhenTheTaskFails_ShouldShowTheOutcomeWithoutChangingTheLaunchRow()
    {
        var id = await LogAsync("104", Upid);

        await Audit.CompleteTaskAsync(Upid, TaskState.Error, "migration aborted");

        var shown = (await Repository.QueryAsync(new AuditQuery { EntityId = "104", PageSize = 5 }, CancellationToken.None)).Items.Single();
        await using var connection = new NpgsqlConnection(_Factory.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"SELECT success, task_status FROM audit_log WHERE id = {id}", connection);
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        Assert.Multiple(() =>
        {
            Assert.That(shown.Success, Is.False, "lecture : l'échec de la tâche");
            Assert.That(shown.TaskStatus, Is.EqualTo("migration aborted"));
            Assert.That(reader.GetBoolean(0), Is.True, "ligne du lancement inchangée");
            Assert.That(reader.GetString(1), Is.EqualTo(nameof(TaskState.Running)));
        });
    }

    [Test]
    public async Task VerifyChain_WhenARowIsModifiedInTheDatabase_ShouldBreakAtThatRow()
    {
        await LogAsync("101");
        var id = await LogAsync("102");
        await LogAsync("103");

        await ExecuteAsync($"UPDATE audit_log SET user_email = 'autre@example.com' WHERE id = {id}");
        var report = await VerifyAsync();

        Assert.Multiple(() =>
        {
            Assert.That(report.Entries.Break, Is.EqualTo(AuditChainBreak.Modified));
            Assert.That(report.Entries.BreakId, Is.EqualTo(id));
        });
    }

    [Test]
    public async Task VerifyChain_WhenARowIsDeletedInTheDatabase_ShouldBreakAtTheNextRow()
    {
        await LogAsync("101");
        var deleted = await LogAsync("102");
        var next = await LogAsync("103");

        await ExecuteAsync($"DELETE FROM audit_log WHERE id = {deleted}");
        var report = await VerifyAsync();

        Assert.Multiple(() =>
        {
            Assert.That(report.Entries.Break, Is.EqualTo(AuditChainBreak.Link));
            Assert.That(report.Entries.BreakId, Is.EqualTo(next));
        });
    }

    [Test]
    public async Task VerifyChain_WhenARowIsInsertedInTheDatabase_ShouldReportAnUnchainedRow()
    {
        await LogAsync("101");

        await ExecuteAsync("INSERT INTO audit_log (timestamp, user_id, user_email, action, entity_type, entity_id, success, duration_ms) "
                           + "VALUES (now(), 'user:x', 'x@example.com', 'reboot', 'vm', '999', true, 0)");
        var report = await VerifyAsync();

        Assert.That(report.Entries.Break, Is.EqualTo(AuditChainBreak.Unchained));
    }

    private AuditChainVault Vault => _Factory.Services.GetRequiredService<AuditChainVault>();

    private Task InsertWithoutHashAsync() =>
        ExecuteAsync("INSERT INTO audit_log (timestamp, user_id, user_email, action, entity_type, entity_id, success, duration_ms) "
                     + "VALUES (now(), 'user:x', 'x@example.com', 'Reboot', 'vm', '998', true, 0), "
                     + "(now(), 'user:x', 'x@example.com', 'Reboot', 'vm', '999', true, 0)");

    private async Task<int> CountMarksAsync() =>
        (await Repository.QueryAsync(new AuditQuery { Action = AuditActions.AuditChainResume, PageSize = 5 }, CancellationToken.None)).Items.Count;

    [Test]
    public async Task Append_WhenResumeRequested_ShouldWriteOneMarkThenClearTheFlag()
    {
        await LogAsync("101");
        // Going back to a version without chaining then to this one again: two rows without fingerprint; an admin asks to resume, the chain resumes.
        await InsertWithoutHashAsync();
        Vault.SetResumeRequested(true);

        await LogAsync("102");
        await LogAsync("103");
        var report = await VerifyAsync();
        var marks = await CountMarksAsync();

        Assert.Multiple(() =>
        {
            Assert.That(report.Intact, Is.True, report.Entries.Break?.ToString());
            Assert.That(marks, Is.EqualTo(1));
            Assert.That(Vault.ResumeRequested, Is.False);
        });
    }

    /// <summary>The main insert fails after the resume mark: the transaction is rolled back, the resume request stays.</summary>
    [Test]
    public async Task Resume_WhenMainInsertFails_KeepsRequest()
    {
        await LogAsync("101");
        await InsertWithoutHashAsync();
        Vault.SetResumeRequested(true);

        // Origin of 8 characters at most: the main row is refused by the database.
        var record = new AuditRecord
        {
            Timestamp = DateTimeOffset.UtcNow, UserId = "u1", UserEmail = "a@b.example", Action = AuditActions.Reboot, EntityType = AuditEntityTypes.VirtualMachine, EntityId = "999",
            Success = true, Origin = "origine-beaucoup-trop-longue"
        };
        await Assert.ThrowsAsync<Microsoft.EntityFrameworkCore.DbUpdateException>(async () => await Repository.InsertAsync(record, CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(Vault.ResumeRequested, Is.True, "la demande n'est pas perdue");
        });
        Assert.That(await CountMarksAsync(), Is.Zero, "aucune marque : la transaction est annulée");
    }

    [Test]
    public async Task Append_WhenUnchainedTailAndNoResumeRequested_ShouldNotWriteAMark()
    {
        Vault.SetResumeRequested(false);
        await LogAsync("101");
        await InsertWithoutHashAsync();

        await LogAsync("102");

        Assert.That(await CountMarksAsync(), Is.Zero);
    }

    [Test]
    public async Task Append_WhenRowsInsertedWithoutHash_ShouldStayBroken()
    {
        Vault.SetResumeRequested(false);
        await LogAsync("101");
        await InsertWithoutHashAsync();

        await LogAsync("102");
        var report = await VerifyAsync();

        Assert.That(report.Entries.Break, Is.EqualTo(AuditChainBreak.Unchained));
    }

    [Test]
    public async Task Append_WhenResumeRequestedWithNothingToCover_ShouldDropTheRequest()
    {
        await LogAsync("101");
        Vault.SetResumeRequested(true);

        await LogAsync("102");
        // Rows inserted afterwards: the failed request does not bless them.
        await InsertWithoutHashAsync();
        await LogAsync("103");
        var report = await VerifyAsync();
        var marks = await CountMarksAsync();

        Assert.Multiple(() =>
        {
            Assert.That(Vault.ResumeRequested, Is.False);
            Assert.That(marks, Is.Zero);
            Assert.That(report.Entries.Break, Is.EqualTo(AuditChainBreak.Unchained));
        });
    }

    [Test]
    public async Task VerifyChain_WhenResumedAfterTheLastRowsWereDeleted_ShouldReportTheMissingHead()
    {
        await LogAsync("101");
        var last = await LogAsync("102");
        var first = await VerifyAsync();

        await ExecuteAsync($"DELETE FROM audit_log WHERE id = {last}");
        var report = await Repository.VerifyChainAsync(null, null, first.Entries.Resume, first.Outcomes.Resume, CancellationToken.None);

        Assert.That(report.Entries.Break, Is.EqualTo(AuditChainBreak.KnownHeadMissing));
    }

    [Test]
    public async Task VerifyChain_WhenATaskOutcomeIsModifiedInTheDatabase_ShouldBreakItsChain()
    {
        await LogAsync("104", Upid);
        await Audit.CompleteTaskAsync(Upid, TaskState.Error, "migration aborted");

        await ExecuteAsync("UPDATE audit_issues_taches SET success = true, task_status = 'OK'");
        var report = await VerifyAsync();

        Assert.Multiple(() =>
        {
            Assert.That(report.Entries.Intact, Is.True);
            Assert.That(report.Outcomes.Break, Is.EqualTo(AuditChainBreak.Modified));
        });
    }

    [Test]
    public async Task VerifyChain_WhenRowsPrecedeTheChain_ShouldCountThemWithoutRewritingThem()
    {
        await ExecuteAsync("TRUNCATE audit_log; INSERT INTO audit_log (timestamp, user_id, user_email, action, entity_type, entity_id, success, duration_ms) "
                           + "VALUES (now(), 'user:x', 'x@example.com', 'reboot', 'vm', '998', true, 0), "
                           + "(now(), 'user:x', 'x@example.com', 'reboot', 'vm', '999', true, 0)");
        await LogAsync("101");

        var report = await VerifyAsync();

        Assert.Multiple(() =>
        {
            Assert.That(report.Entries.Intact, Is.True);
            Assert.That(report.Entries.UnchainedBefore, Is.EqualTo(2));
            Assert.That(report.Entries.Checked, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task Log_WhenManyEntriesAreWrittenAtOnce_ShouldKeepTheChainIntact()
    {
        await Task.WhenAll(Enumerable.Range(200, 20).Select(vm =>
            Audit.LogAsync(_User, AuditActions.Reboot, AuditEntityTypes.VirtualMachine, vm.ToString(System.Globalization.CultureInfo.InvariantCulture))));

        var report = await VerifyAsync();

        Assert.Multiple(() =>
        {
            Assert.That(report.Intact, Is.True, $"{report.Entries.Break} {report.Entries.BreakId}");
            Assert.That(report.Entries.Checked, Is.GreaterThanOrEqualTo(20));
        });
    }

    /// <summary>Second core on the same database with its own vault (other chain key): the break is shown at its first row and stays.</summary>
    [Test]
    public async Task VerifyChain_WhenASecondCoreWithItsOwnVaultWritesToTheSameBase_ShouldBreakAtItsFirstRowAndStayBroken()
    {
        var folder = Path.Combine(Path.GetTempPath(), "wilco-coffre-" + Guid.NewGuid().ToString("N"));
        try
        {
            var other = new AuditRepository(_Factory.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>(),
                AuditChainVault.ChargerOuCreer(new Wilco.Connecteur.Coffre.CoffreFichier(folder, NullLogger.Instance)));
            await LogAsync("301");
            await other.InsertAsync(Record("302"), CancellationToken.None);
            await LogAsync("303");
            var second = (await Repository.QueryAsync(new AuditQuery { EntityId = "302", PageSize = 1 }, CancellationToken.None)).Items[0].Id;

            var report = await VerifyAsync();

            Assert.Multiple(() =>
            {
                Assert.That(report.Intact, Is.False);
                Assert.That((report.Entries.Break, report.Entries.BreakId), Is.EqualTo(((AuditChainBreak?)AuditChainBreak.Modified, (long?)second)));
            });
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                foreach (var file in Directory.GetFiles(folder))
                    File.SetAttributes(file, FileAttributes.Normal);
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    /// <summary>Two cores, same vault, simultaneous additions (log and task outcomes): the database lock queues them.</summary>
    [Test]
    public async Task Insert_WhenTwoCoresWithTheSameVaultWriteAtOnce_ShouldKeepBothChainsIntact()
    {
        var contexts = _Factory.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>();
        var vault = _Factory.Services.GetRequiredService<AuditChainVault>();
        IAuditRepository[] cores = [new AuditRepository(contexts, vault), new AuditRepository(contexts, vault)];

        await Task.WhenAll(Enumerable.Range(0, 60).Select(i => i % 3 == 2
            ? cores[i % 2].CompleteTaskAsync(Upid + i, true, "OK", 10, DateTimeOffset.UtcNow, CancellationToken.None)
            : cores[i % 2].InsertAsync(Record((400 + i).ToString(System.Globalization.CultureInfo.InvariantCulture)), CancellationToken.None)));

        var report = await VerifyAsync();

        Assert.Multiple(() =>
        {
            Assert.That(report.Intact, Is.True, $"{report.Entries.Break} {report.Entries.BreakId} {report.Outcomes.Break} {report.Outcomes.BreakId}");
            Assert.That(report.Entries.Checked, Is.GreaterThanOrEqualTo(40));
            Assert.That(report.Outcomes.Checked, Is.GreaterThanOrEqualTo(20));
        });
    }

    private static AuditRecord Record(string vmId) => new()
    {
        Timestamp = DateTimeOffset.UtcNow, UserId = _User.Id, UserEmail = _User.Email, Action = AuditActions.Reboot,
        EntityType = AuditEntityTypes.VirtualMachine, EntityId = vmId, EntityName = "web-" + vmId, Success = true, LocalTime = DateTimeOffset.Now
    };
}
