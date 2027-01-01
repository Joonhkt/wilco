using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Connecteur.Coffre;

namespace Wilco.Api.Tests.Integration;

/// <summary>Full database of Export / Import, on the API: encrypted, refused before any write if the file is more recent.</summary>
[TestFixture]
public sealed class ConfigurationDatabaseIntegrationTests
{
    private const string Password = "mot-de-passe-d-export";

    private static IDatabaseEngine Engine(byte[] dump)
    {
        var engine = Substitute.For<IDatabaseEngine>();
        engine.DumpAsync(Arg.Any<CancellationToken>()).Returns(dump);
        return engine;
    }

    private static byte[] Package(string version)
    {
        var salt = ConfigurationCipher.NewSalt();
        var cipher = ConfigurationCipher.Derive(Password, salt, 100_000);
        var manifest = new ConfigurationManifest
        {
            AppVersion = version, Secrets = ConfigurationSecrets.Encrypted, Salt = Convert.ToBase64String(salt), Iterations = 100_000,
            Check = cipher.NewCheck(), DatabaseBytes = 4
        };
        return ConfigurationPackage.Write(manifest, new Dictionary<string, JsonObject>(), cipher.EncryptBytes([1, 2, 3, 4]));
    }

    private static ConfigurationImportRequest Replace(byte[] content, string? code) => new()
    {
        ContentBase64 = Convert.ToBase64String(content), Password = Password, Database = true, ConfirmationCode = code
    };

    [Test]
    public async Task ExportAsync_WhenDatabaseIsChosen_ShouldRequireThePasswordAndNeverWriteTheDumpInClear()
    {
        var dump = Encoding.UTF8.GetBytes("PGDMP jeton-secret-en-base");
        await using var factory = new ApiFactory { DatabaseEngine = Engine(dump) };
        using var client = factory.CreateClient();

        var refused = await client.PostAsJsonAsync("/api/configuration/export",
            new ConfigurationExportRequest { Database = true, Secrets = ConfigurationSecrets.Excluded }, ApiFactory.Json);
        var response = await client.PostAsJsonAsync("/api/configuration/export",
            new ConfigurationExportRequest { Database = true, Secrets = ConfigurationSecrets.Encrypted, Password = Password }, ApiFactory.Json);
        var export = (await response.Content.ReadFromJsonAsync<ApiResponse<ConfigurationExportDto>>(ApiFactory.Json))!.Data!;
        var content = Convert.FromBase64String(export.ContentBase64);
        var package = ConfigurationPackage.Read(content, 1024 * 1024);
        var cipher = ConfigurationCipher.Derive(Password, Convert.FromBase64String(package.Manifest.Salt!), package.Manifest.Iterations);

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "base sans mot de passe : refusée");
            Assert.That(package.Manifest.DatabaseBytes, Is.EqualTo(dump.Length));
            Assert.That(Encoding.Latin1.GetString(content), Does.Not.Contain("jeton-secret"));
            Assert.That(cipher.TryDecryptBytes(package.Database, out var plain) ? plain : null, Is.EqualTo(dump));
        });
    }

    [Test]
    public async Task ImportAsync_WhenFileIsFromANewerVersion_ShouldRefuseWithoutWritingAnything()
    {
        var engine = Engine([9]);
        await using var factory = new ApiFactory { DatabaseEngine = engine };
        using var client = factory.CreateClient();
        var content = Package("99.0.0");

        var response = await client.PostAsJsonAsync("/api/configuration/importer", Replace(content, ConfigurationImportRules.ConfirmationCode(content)),
            ApiFactory.Json);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(engine.ReceivedCalls(), Is.Empty, "ni sauvegarde, ni restauration, ni migration");
    }

    [Test]
    public async Task ImportAsync_WhenConfirmationCodeIsWrong_ShouldRefuseWithoutWritingAnything()
    {
        var engine = Engine([9]);
        await using var factory = new ApiFactory { DatabaseEngine = engine };
        using var client = factory.CreateClient();
        var content = Package("0.1.0");

        var verify = await client.PostAsJsonAsync("/api/configuration/verifier", Replace(content, null), ApiFactory.Json);
        var report = (await verify.Content.ReadFromJsonAsync<ApiResponse<ConfigurationImportReportDto>>(ApiFactory.Json))!.Data!;
        var response = await client.PostAsJsonAsync("/api/configuration/importer", Replace(content, "000000" == report.ConfirmationCode ? "111111" : "000000"),
            ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(report.ConfirmationCode, Is.EqualTo(ConfigurationImportRules.ConfirmationCode(content)));
            Assert.That(report.DatabaseBytes, Is.EqualTo(4));
            Assert.That(response.IsSuccessStatusCode, Is.False);
        });
        Assert.That(engine.ReceivedCalls(), Is.Empty);
    }

    [Test]
    public async Task ImportAsync_WhenDatabaseIsNotVerifiedFirst_ShouldRefuseEvenWithTheRightCode()
    {
        var engine = Engine([9]);
        await using var factory = new ApiFactory { DatabaseEngine = engine };
        using var client = factory.CreateClient();
        var content = Package("0.1.0");
        var code = ConfigurationImportRules.ConfirmationCode(content);

        var missing = await client.PostAsJsonAsync("/api/configuration/importer", Replace(content, code), ApiFactory.Json);
        var wrong = await client.PostAsJsonAsync("/api/configuration/importer", Replace(content, code) with { VerificationToken = "0000" }, ApiFactory.Json);
        var verify = await client.PostAsJsonAsync("/api/configuration/verifier", Replace(content, null), ApiFactory.Json);
        var token = (await verify.Content.ReadFromJsonAsync<ApiResponse<ConfigurationImportReportDto>>(ApiFactory.Json))!.Data!.VerificationToken;
        var notDatabase = await client.PostAsJsonAsync("/api/configuration/importer", Replace(content, code) with { Database = false, VerificationToken = token }, ApiFactory.Json);
        var applied = await client.PostAsJsonAsync("/api/configuration/importer", Replace(content, code) with { VerificationToken = token }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(missing.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "sans jeton : « Vérifiez d'abord le fichier »");
            Assert.That(wrong.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "jeton d'une autre vérification");
            Assert.That(notDatabase.StatusCode, Is.Not.EqualTo(HttpStatusCode.OK), "le jeton d'une base entière ne vaut pas pour l'autre option");
            Assert.That(applied.StatusCode, Is.EqualTo(HttpStatusCode.OK), "vérifiée puis confirmée : appliquée");
        });
        Assert.That(engine.ReceivedCalls().Count(), Is.GreaterThan(0), "restauration appelée une seule fois, après vérification");
    }

    /// <summary>Engine whose restore plays <paramref name="file" /> on the database (what the rows of the file would leave there), then the changes asked before the commit.</summary>
    private static IDatabaseEngine EngineOf(Func<Task> file, Func<ApiFactory> factory)
    {
        var engine = Engine([9]);
        engine.RestoreAsync(Arg.Any<byte[]>(), Arg.Any<Func<WilcoDbContext, CancellationToken, Task>?>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            await file();
            if (call.Arg<Func<WilcoDbContext, CancellationToken, Task>?>() is not { } beforeCommit)
                return;
            await using var db = await DbAsync(factory());
            await using var transaction = await db.Database.BeginTransactionAsync();
            await beforeCommit(db, CancellationToken.None);
            await transaction.CommitAsync();
        });
        return engine;
    }

    private static async Task<HttpResponseMessage> ReplaceDatabaseAsync(HttpClient client)
    {
        var content = Package("0.1.0");
        var verify = await client.PostAsJsonAsync("/api/configuration/verifier", Replace(content, null), ApiFactory.Json);
        var token = (await verify.Content.ReadFromJsonAsync<ApiResponse<ConfigurationImportReportDto>>(ApiFactory.Json))!.Data!.VerificationToken;
        return await client.PostAsJsonAsync("/api/configuration/importer",
            Replace(content, ConfigurationImportRules.ConfirmationCode(content)) with { VerificationToken = token }, ApiFactory.Json);
    }

    private static Task<WilcoDbContext> DbAsync(ApiFactory factory) =>
        factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();

    [Test]
    public async Task ImportAsync_WhenTheDatabaseIsReplaced_ShouldStopWhatTheFileHadPlanned()
    {
        ApiFactory factory = null!;
        var old = DateTimeOffset.UtcNow.AddDays(-60);
        var datacenter = "";
        factory = new ApiFactory { DatabaseEngine = EngineOf(async () =>
        {
            await using var db = await DbAsync(factory);
            db.ActionSchedules.Add(new ActionScheduleRow
            {
                DatacenterId = datacenter, Name = "nuit", VmIdsJson = "[]", StepsJson = "[]", WhenJson = "{}", Active = true, NextRunAt = old, UserId = "u",
                UserEmail = "u@example.com", UserRolesJson = "[]", AccessJson = "{}"
            });
            db.SnapshotExpiries.Add(new SnapshotExpiryRow
            {
                DatacenterId = datacenter, VmId = 101, VmName = "web-101", JobId = "j", Snapshot = "s", State = SnapshotAutoState.Planned, DueAt = old,
                CreatedAt = old, UserId = "u", UserEmail = "u@example.com", UserRolesJson = "[]", AccessJson = "{}"
            });
            db.ScheduledMaintenances.Add(new ScheduledMaintenanceRow
            {
                DatacenterId = datacenter, Node = "pve-node-01", Title = "maintenance", RequestJson = "{}", RunAt = old, CreatedAt = old, UserId = "u",
                UserEmail = "u@example.com", UserRolesJson = "[]", AccessJson = "{}"
            });
            db.LaboEnvironments.AddRange(
                new LaboEnvironmentRow { Id = "past", Name = "past", OwnerId = "u", DatacenterId = datacenter, State = LaboState.Ready, CreatedAt = old, ExpiresAt = old.AddDays(1) },
                new LaboEnvironmentRow { Id = "later", Name = "later", OwnerId = "u", DatacenterId = datacenter, State = LaboState.Ready, CreatedAt = old,
                    ExpiresAt = DateTimeOffset.UtcNow.AddDays(90) });
            await db.SaveChangesAsync();
        }, () => factory) };
        await using var disposed = factory;
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        datacenter = (await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test)).Id;

        var response = await ReplaceDatabaseAsync(client);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        await using var after = await DbAsync(factory);
        var grace = (await after.LaboSettings.FirstOrDefaultAsync())?.GraceDays ?? 7;
        await Assert.MultipleAsync(async () =>
        {
            Assert.That(await after.ActionSchedules.Select(s => s.Active).SingleAsync(), Is.False, "programmation coupée");
            Assert.That(await after.SnapshotExpiries.Select(s => s.State).SingleAsync(), Is.EqualTo(SnapshotAutoState.Kept), "snapshot gardé");
            Assert.That(await after.ScheduledMaintenances.CountAsync(s => s.State == ScheduledMaintenanceState.Pending), Is.Zero, "maintenance annulée");
            Assert.That((await after.LaboEnvironments.SingleAsync(e => e.Id == "past")).ExpiresAt, Is.GreaterThan(DateTimeOffset.UtcNow.AddDays(grace).AddMinutes(-5)),
                "le propriétaire a au moins le délai de grâce");
            Assert.That((await after.LaboEnvironments.SingleAsync(e => e.Id == "later")).ExpiresAt, Is.GreaterThan(DateTimeOffset.UtcNow.AddDays(89)), "date plus lointaine gardée");
        });
    }

    /// <summary>The sessions opened on the previous database close, whoever holds them; a failed replacement signs nobody out.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task ImportAsync_WhenTheDatabaseIsReplaced_ShouldCloseTheSessionsOpenedBefore(bool fails)
    {
        ApiFactory factory = null!;
        factory = new ApiFactory { DatabaseEngine = EngineOf(() => fails ? throw new InvalidOperationException("restauration : erreur") : Task.CompletedTask, () => factory) };
        await using var disposed = factory;
        using var client = factory.CreateClient();
        var signOuts = factory.Services.GetRequiredService<ISignOutStore>();
        static string SignIn() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var before = SignIn();
        await Task.Delay(20);

        var response = await ReplaceDatabaseAsync(client);

        await Task.Delay(20);
        var (after, anyone) = (SignIn(), await signOuts.LastAsync("local:anyone", CancellationToken.None));
        Assert.Multiple(() =>
        {
            Assert.That(response.IsSuccessStatusCode, Is.EqualTo(!fails));
            Assert.That(LocalLoginRules.LoggedOutSince(before, anyone), Is.EqualTo(!fails), "session d'avant");
            Assert.That(LocalLoginRules.LoggedOutSince(after, anyone), Is.False, "une connexion faite après reste ouverte");
        });
        if (fails)
            return;

        // Their own sign-out, before or after the replacement: the latest of the two counts.
        await signOuts.RecordAsync("local:early", anyone!.Value - 1000, CancellationToken.None);
        await signOuts.RecordAsync("local:late", anyone.Value + 1000, CancellationToken.None);
        Assert.That((await signOuts.LastAsync("local:early", CancellationToken.None), await signOuts.LastAsync("local:late", CancellationToken.None)),
            Is.EqualTo((anyone, anyone + 1000)));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ImportAsync_WhenTheFileMovesADatacenter_ShouldNotLeaveItsTokenInTheVault(bool fails)
    {
        ApiFactory factory = null!;
        string moved = "", kept = "";
        factory = new ApiFactory { DatabaseEngine = EngineOf(async () =>
        {
            if (fails)
                throw new InvalidOperationException("restauration : erreur");
            await using var db = await DbAsync(factory);
            await db.Endpoints.Where(e => e.Id == moved).ExecuteUpdateAsync(s => s.SetProperty(e => e.ApiUrl, "https://elsewhere.example.com:8006"));
        }, () => factory) };
        await using var disposed = factory;
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        moved = (await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test)).Id;
        kept = (await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test)).Id;

        var response = await ReplaceDatabaseAsync(client);

        var vault = factory.Services.GetRequiredService<ICoffreSecrets>();
        Assert.Multiple(() =>
        {
            Assert.That(response.IsSuccessStatusCode, Is.EqualTo(!fails));
            Assert.That(vault.Lire(CleSecret.DuPointAcces(kept)), Is.EqualTo(ApiFactory.FakeSecret), "adresse inchangée");
            Assert.That(vault.Lire(CleSecret.DuPointAcces(moved)), fails ? Is.EqualTo(ApiFactory.FakeSecret) : Is.Null, "autre adresse : à ressaisir");
        });
    }

    [Test]
    public async Task ImportAsync_WhenAJobRuns_ShouldRefuseTheReplacementNamingIt()
    {
        var engine = Engine([9]);
        await using var factory = new ApiFactory { DatabaseEngine = engine };
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var created = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var datacenter = (await factory.Services.GetRequiredService<IDatacenterRepository>().GetAsync(created.Id, CancellationToken.None))!;
        var end = new TaskCompletionSource();
        var jobs = factory.Services.GetRequiredService<IJobRunner>();
        var job = await jobs.StartAsync(ToolIds.Onboot, "Emptying a node", datacenter, new AppUser("user:am", "am@example.com", [], null, null),
            [new JobStep("wait", async _ => { await end.Task; return null; })], 1);

        var refused = await ReplaceDatabaseAsync(client);
        var text = await refused.Content.ReadAsStringAsync();
        end.SetResult();
        for (var i = 0; i < 100 && jobs.Get(job.Id) is { IsFinished: false }; i++)
            await Task.Delay(50);
        var accepted = await ReplaceDatabaseAsync(client);

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), text);
            Assert.That(text, Does.Contain("Emptying a node"));
            Assert.That(accepted.StatusCode, Is.EqualTo(HttpStatusCode.OK), "tâche finie");
        });
    }

    [Test]
    public async Task ImportAsync_WhenTheFileHasARunningJob_ShouldNoteItInterrupted()
    {
        ApiFactory factory = null!;
        factory = new ApiFactory { DatabaseEngine = EngineOf(() => factory.Services.GetRequiredService<IJobRepository>().SaveAsync(new JobDto
        {
            Id = "job-of-the-file", Tool = ToolIds.Onboot, Title = "x", DatacenterId = "dc", DatacenterName = "dc", RequestedBy = "u@example.com",
            StartedAt = DateTimeOffset.UtcNow, State = JobState.Running, Steps = [new JobStepDto { Label = "a", State = JobState.Running }]
        }, CancellationToken.None), () => factory) };
        await using var disposed = factory;
        using var client = factory.CreateClient();

        var response = await ReplaceDatabaseAsync(client);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var job = await factory.Services.GetRequiredService<IJobRepository>().GetAsync("job-of-the-file", CancellationToken.None);
        Assert.That(job!.State, Is.EqualTo(JobState.Interrupted));
    }

    [Test]
    public async Task ImportAsync_WhenTheDatabaseIsOlder_ShouldNotReportTheAuditLogAsCut()
    {
        ApiFactory factory = null!;
        factory = new ApiFactory { DatabaseEngine = EngineOf(async () =>
        {
            await using var connection = new NpgsqlConnection(factory.ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand("""
                SET session_replication_role = replica;
                DELETE FROM audit_log WHERE id > (SELECT id FROM audit_log WHERE entity_id = '101');
                SELECT setval(pg_get_serial_sequence('audit_log', 'id'), (SELECT max(id) FROM audit_log));
                """, connection);
            await command.ExecuteNonQueryAsync();
        }, () => factory) };
        await using var disposed = factory;
        using var client = factory.CreateClient();
        foreach (var vm in new[] { "101", "102", "103" })
            await factory.Services.GetRequiredService<IAuditService>().LogAsync(new AppUser("user:am", "am@example.com", [], null, null), AuditActions.Reboot,
                AuditEntityTypes.VirtualMachine, vm);
        var state = factory.Services.GetRequiredService<IEtatWilcoService>();
        var before = await state.GetAsync(CancellationToken.None);

        var response = await ReplaceDatabaseAsync(client);
        // As after a restart, or once the summary kept in memory has expired.
        state.RelireChaine();
        var after = await state.GetAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(before.ChainBreakCount, Is.Zero);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(after.ChainBreakCount, Is.Zero, "journal plus ancien, remplacé par un administrateur");
        });
    }
}
