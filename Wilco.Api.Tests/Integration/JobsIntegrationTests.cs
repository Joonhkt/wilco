using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Job history in the database, end to end: read back after an API restart, resumption of interrupted jobs,
///     filters and pagination, purge, last Lab job; audit filters by correlation and by user.
/// </summary>
[TestFixture]
public sealed class JobsIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
    }

    [SetUp]
    public async Task SetUp()
    {
        await _Factory.ResetAsync();
        // A new database and fake cluster per test: the history counts depend only on the test.
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    /// <summary>What a resume after a restart relies on: the arming kept by the job, written with it, and dropped when its person disarms.</summary>
    [Test]
    public async Task Disarm_WhenAJobIsRunning_ShouldEndTheArmingKeptInItsHistory()
    {
        var datacenter = await ApiFactory.CreateDatacenterAsync(_Client);
        var record = (await _Factory.Services.GetRequiredService<IDatacenterRepository>().GetAsync(datacenter.Id, CancellationToken.None))!;
        var arming = _Factory.Services.GetRequiredService<IArmingService>();
        var user = new AppUser("user:alice", "alice@example.com", [], null, null);
        var gate = new TaskCompletionSource();
        arming.Arm(user.ArmingId, record);
        var job = await _Factory.Services.GetRequiredService<IJobRunner>().StartAsync(ToolIds.Maintenance, "Maintenance", record, user,
            [new JobStep("Attendre", async _ =>
            {
                await gate.Task;
                return null;
            })], 1);

        var kept = await StoredArmingAsync(job.Id, until => until is not null);
        arming.Disarm(user.ArmingId, record);
        var dropped = await StoredArmingAsync(job.Id, until => until is null);
        gate.SetResult();

        Assert.That((kept is not null, dropped), Is.EqualTo((true, (DateTimeOffset?)null)));
    }

    /// <summary>Disarming (or losing one's passkey) after the restart that cut the job counts too, for this person only.</summary>
    [Test]
    public async Task Disarm_WhenTheJobWasCutByARestart_ShouldEndTheArmingKeptInItsHistory()
    {
        var datacenter = await ApiFactory.CreateDatacenterAsync(_Client);
        var record = (await _Factory.Services.GetRequiredService<IDatacenterRepository>().GetAsync(datacenter.Id, CancellationToken.None))!;
        JobDto Cut(string person) => new()
        {
            Id = Guid.NewGuid().ToString("N"), Tool = ToolIds.Maintenance, Title = "Maintenance", DatacenterId = datacenter.Id, DatacenterName = datacenter.Name,
            RequestedBy = person, RequestedById = person, StartedAt = DateTimeOffset.UtcNow, State = JobState.Interrupted, ArmedUntil = DateTimeOffset.UtcNow.AddHours(3)
        };
        var (mine, theirs) = (Cut("user:carl"), Cut("user:dora"));
        await Store(_Factory).SaveAsync(mine, CancellationToken.None);
        await Store(_Factory).SaveAsync(theirs, CancellationToken.None);
        await using var restarted = Restart();
        using var client = restarted.CreateClient();
        await WaitRecoveredAsync(restarted, mine.Id);

        restarted.Services.GetRequiredService<IArmingService>().Disarm("user:carl", record);
        var kept = (await StoredArmingAsync(mine.Id, until => until is null), await StoredArmingAsync(theirs.Id, until => until is not null) is not null);
        // The other tests of this class read the whole history of interrupted jobs.
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
            await db.Jobs.Where(j => j.Id == mine.Id || j.Id == theirs.Id).ExecuteDeleteAsync();

        Assert.That(kept, Is.EqualTo(((DateTimeOffset?)null, true)));
    }

    private async Task<DateTimeOffset?> StoredArmingAsync(string jobId, Func<DateTimeOffset?, bool> expected)
    {
        DateTimeOffset? until = null;
        for (var i = 0; i < 100; i++)
        {
            until = (await Store(_Factory).GetAsync(jobId, CancellationToken.None))?.ArmedUntil;
            if (expected(until))
                break;
            await Task.Delay(100);
        }

        return until;
    }

    [Test]
    public async Task Cancel_WhenTheJobIsUnknown_ShouldAnswerNotFoundLikeTheRetryOfAStep()
    {
        var cancel = await _Client.PostAsync("/api/jobs/zzz/cancel", null);
        var retry = await _Client.PostAsync("/api/jobs/zzz/steps/0/retry", null);

        Assert.Multiple(() =>
        {
            Assert.That(cancel.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "interrompre un job inconnu : 404, pas un 200 « false »");
            Assert.That(retry.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        });
    }

    [Test]
    public async Task GetJob_WhenApiRestarted_ShouldReadTheFinishedJobFromTheDatabase()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/datacenters/{dc.Id}/tools/{ToolIds.CloudInit}/apply")
        {
            Content = JsonContent.Create(new ToolApplyRequest { Items = [new ToolTarget { VmId = 108 }] })
        };
        request.Headers.Add("X-Correlation-ID", "chaine-cloudinit-1");
        var started = (await (await _Client.SendAsync(request)).Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!.Data!;
        var finished = await WaitJobAsync(started.Id);
        // The end is audited after the last write of the job: once it is there, the database is up to date.
        var chain = await WaitAuditAsync("correlationId=chaine-cloudinit-1", page => page.Items.Count(e => e.Action == AuditActions.RunTool) == 2);

        // New API instance on the same database: empty memory, the history comes from the database.
        await using var restarted = Restart();
        using var client = restarted.CreateClient();
        await WaitRecoveredAsync(restarted, started.Id);
        var reread = await GetAsync<JobDto>(client, $"/api/jobs/{started.Id}");
        var recent = await GetAsync<IReadOnlyList<JobDto>>(client, "/api/jobs");
        var history = await GetAsync<JobPage>(client, $"/api/jobs/history?tool={ToolIds.CloudInit}");

        Assert.Multiple(() =>
        {
            Assert.That(finished.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", finished.Steps.Select(s => s.Message)));
            Assert.That(reread.State, Is.EqualTo(JobState.Ok));
            Assert.That(reread.Steps.Select(s => (s.Label, s.State, s.Upid, s.Message)), Is.EqualTo(finished.Steps.Select(s => (s.Label, s.State, s.Upid, s.Message))),
                "étapes, messages et UPID gardés");
            // PostgreSQL keeps the microsecond: the dates read back are within less than a millisecond.
            Assert.That(reread.Steps.Single().EndedAt, Is.EqualTo(finished.Steps.Single().EndedAt).Within(TimeSpan.FromMilliseconds(1)));
            Assert.That(reread.EndedAt, Is.EqualTo(finished.EndedAt).Within(TimeSpan.FromMilliseconds(1)));
            Assert.That(reread.Steps.Single().Upid, Does.StartWith("UPID:"), "lien vers le journal de la tâche Proxmox");
            Assert.That(reread.CorrelationId, Is.EqualTo("chaine-cloudinit-1"));
            Assert.That(reread.RequestedBy, Is.EqualTo("tester@example.com"));
            Assert.That(recent.Select(j => j.Id), Does.Contain(started.Id), "panneau des jobs rechargé au démarrage");
            Assert.That(history.Items.Select(j => j.Id), Is.EqualTo(new[] { started.Id }));
            Assert.That((history.Items[0].StepCount, history.Items[0].DoneCount, history.Items[0].FailedCount), Is.EqualTo((1, 1, 0)));

            // The whole chain of the action, with a single filter: launch, operation on the VM, end of the job.
            Assert.That(chain.Items.All(e => e.CorrelationId == "chaine-cloudinit-1"), Is.True);
            Assert.That(chain.Items.Select(e => e.Action), Does.Contain(AuditActions.CloudInitMigrate));
            Assert.That(chain.Items.Where(e => e.Action == AuditActions.RunTool).All(e => e.EntityType == AuditEntityTypes.Job && e.EntityId == started.Id),
                Is.True);
            Assert.That(chain.Items.Any(e => e.Details?.Contains("fin du job", StringComparison.Ordinal) == true && e.Success), Is.True);
        });
    }

    /// <summary>A job started in French reads in English: live, read back from the database, in the history and through its search.</summary>
    [Test]
    public async Task GetJob_WhenLaunchedInFrenchAndReadInEnglish_ShouldShowItsTitleInEnglish()
    {
        var french = LanguageScope.Render(Languages.French, () => Messages.Tool_Onboot_Title);
        var english = LanguageScope.Render(Languages.English, () => Messages.Tool_Onboot_Title);
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/datacenters/{dc.Id}/tools/{ToolIds.Onboot}/apply")
        {
            Content = JsonContent.Create(new ToolApplyRequest { Items = [new ToolTarget { VmId = 105 }] })
        };
        request.Headers.AcceptLanguage.ParseAdd("fr-FR");
        var started = await (await _Client.SendAsync(request)).Content.ReadAsStringAsync();
        var id = JsonDocument.Parse(started).RootElement.GetProperty("data").GetProperty("id").GetString()!;
        await WaitJobAsync(id);
        // A job kept in the old format (without its languages) keeps its text.
        await Store(_Factory).SaveAsync(Job("ancien", ToolIds.CloudInit, JobState.Ok, DateTimeOffset.UtcNow.AddMinutes(-5)), CancellationToken.None);

        using var reader = _Factory.CreateClient();
        reader.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-GB");
        var live = await RawAsync(reader, $"/api/jobs/{id}");
        await using var restarted = Restart();
        using var after = restarted.CreateClient();
        await WaitRecoveredAsync(restarted, id);
        await WaitRecoveredAsync(restarted, "ancien");
        after.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-GB");
        var stored = await RawAsync(after, $"/api/jobs/{id}");
        var history = await RawAsync(after, $"/api/jobs/history?search={Uri.EscapeDataString(english)}");
        var old = await RawAsync(after, "/api/jobs/ancien");

        Assert.Multiple(() =>
        {
            Assert.That(english, Is.Not.EqualTo(french));
            Assert.That(JobDocument(started).GetProperty("title").GetString(), Is.EqualTo(french), "lancé en français");
            Assert.That(live.GetProperty("title").GetString(), Is.EqualTo(english), "en direct");
            Assert.That(stored.GetProperty("title").GetString(), Is.EqualTo(english), "relu de la base");
            Assert.That(stored.GetProperty("titleTexts").GetProperty(Languages.French).GetString(), Is.EqualTo(french));
            Assert.That(history.GetProperty("items").EnumerateArray().Select(i => (i.GetProperty("id").GetString(), i.GetProperty("title").GetString())),
                Is.EqualTo(new[] { (id, english) }), "historique, trouvé par son titre anglais");
            Assert.That(old.GetProperty("title").GetString(), Is.EqualTo("Aligner onboot sur l'état"), "job d'avant : son seul texte");
        });
    }

    [Test]
    public async Task Startup_WhenAJobWasCutAfterStoppingAVm_ShouldNameThatVmInTheLog()
    {
        var stale = Job("coupe-arret", ToolIds.GuestRestore, JobState.Running, DateTimeOffset.UtcNow.AddMinutes(-5));
        await Store(_Factory).SaveAsync(stale, CancellationToken.None);
        var stops = _Factory.Services.GetRequiredService<IGuestStopStore>();
        await stops.AddAsync(new GuestStopRecord("dc-a", 7101, "web-eteinte", "pve-node-01", stale.Id, DateTimeOffset.UtcNow), CancellationToken.None);
        await stops.AddAsync(new GuestStopRecord("dc-a", 7102, "autre-job", "pve-node-01", "job-fini", DateTimeOffset.UtcNow), CancellationToken.None);
        var logs = new WarningLog();

        await using var restarted = Restart();
        await using var watched = restarted.WithWebHostBuilder(host => host.ConfigureLogging(logging => logging.AddProvider(logs)));
        using var client = watched.CreateClient();
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (!logs.Messages.Any(m => m.Contains("web-eteinte", StringComparison.Ordinal)) && DateTime.UtcNow < deadline)
            await Task.Delay(50);

        Assert.Multiple(() =>
        {
            Assert.That(logs.Messages.Count(m => m.Contains("web-eteinte (7101", StringComparison.Ordinal)), Is.EqualTo(1), "la VM éteinte par le job coupé");
            Assert.That(logs.Messages.Any(m => m.Contains("autre-job", StringComparison.Ordinal)), Is.False, "pas celles d'un autre job");
        });
    }

    /// <summary>Warnings of the API, to read them back.</summary>
    private sealed class WarningLog : ILoggerProvider, ILogger
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _Messages = new();

        public IReadOnlyList<string> Messages => [.. _Messages];

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
                _Messages.Enqueue(formatter(state, exception));
        }

        public void Dispose()
        {
        }
    }

    [Test]
    public async Task Startup_WhenAJobWasLeftRunning_ShouldMarkItInterrupted()
    {
        // Job written by an instance stopped in the middle of the run: one step done, one running, one pending.
        var stale = Job("coupe", ToolIds.Evacuate, JobState.Running, DateTimeOffset.UtcNow.AddMinutes(-20), requestedBy: "alice@example.com") with
        {
            CorrelationId = "chaine-coupee",
            Steps =
            [
                new JobStepDto { Index = 0, Label = "web-01 (101) → pve-node-01", State = JobState.Ok, Upid = "UPID:pve-node-03:1:2:3:qmigrate:101:x:" },
                new JobStepDto { Index = 1, Label = "db-01 (102) → pve-node-02", State = JobState.Running, Upid = "UPID:pve-node-03:4:5:6:qmigrate:102:x:" },
                new JobStepDto { Index = 2, Label = "app-01 (103) → pve-node-01", State = JobState.Pending }
            ]
        };
        await Store(_Factory).SaveAsync(stale, CancellationToken.None);

        await using var restarted = Restart();
        using var client = restarted.CreateClient();
        await WaitRecoveredAsync(restarted, stale.Id);
        var job = await GetAsync<JobDto>(client, $"/api/jobs/{stale.Id}");
        var recent = await GetAsync<IReadOnlyList<JobDto>>(client, "/api/jobs");
        // Its tool only: a reading of the reports, started with the API, may still run at the restart and is then interrupted too.
        var interrupted = await GetAsync<JobPage>(client, $"/api/jobs/history?state=Interrupted&tool={ToolIds.Evacuate}");
        var audit = await GetAsync<AuditPage>(client, "/api/audit?correlationId=chaine-coupee");

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Interrupted));
            Assert.That(job.EndedAt, Is.Not.Null);
            Assert.That(job.Steps.Select(s => s.State), Is.EqualTo(new[] { JobState.Ok, JobState.Error, JobState.Skipped }));
            Assert.That(job.Steps[1].Message, Is.EqualTo(Messages.Jobs_StepInterruptedTaskLaunched), "la tâche lancée a continué");
            Assert.That(job.Steps[1].Upid, Is.Not.Null, "l'UPID reste, pour vérifier l'issue de la tâche");
            Assert.That(recent.Single(j => j.Id == stale.Id).State, Is.EqualTo(JobState.Interrupted));
            Assert.That(restarted.Services.GetRequiredService<IJobRunner>().Get(stale.Id)!.IsFinished, Is.True, "ne bloque plus un environnement du labo");
            Assert.That(interrupted.Items.Select(j => j.Id), Is.EqualTo(new[] { stale.Id }));
            Assert.That(audit.Items.Single().Details, Does.Contain("redémarrage"));
            // The end of the job gives the reason of the 1st failed step (the numbered page shows it).
            Assert.That(audit.Items.Single().Details, Does.Contain(job.Steps[1].Message!));
            Assert.That(audit.Items.Single().Success, Is.False);
            Assert.That(audit.Items.Single().UserEmail, Is.EqualTo("alice@example.com"));
        });
    }

    [Test]
    public async Task History_ShouldFilterAndPaginate()
    {
        var day = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(-1), TimeSpan.Zero);
        var store = Store(_Factory);
        var jobs = new List<JobDto>
        {
            Job("j01", ToolIds.Evacuate, JobState.Ok, day.AddHours(1), "alice@example.com", "dc-a", "Vider pve-node-01"),
            Job("j02", ToolIds.Evacuate, JobState.Warning, day.AddHours(2), "bob@example.com", "dc-a", "Vider pve-node-02"),
            Job("j03", ToolIds.ReturnGuests, JobState.Ok, day.AddHours(3), "alice@example.com", "dc-b", "Ramener les VM sur pve-node-01"),
            Job("j04", "labo", JobState.Interrupted, day.AddHours(4), "carol@example.com", "dc-b", "Labo : création de test-sso"),
            Job("j05", "labo", JobState.Ok, day.AddHours(5), "carol@example.com", "dc-b", "Labo : retour à l'état propre de test-sso")
        };
        jobs.AddRange(Enumerable.Range(6, 7).Select(i => Job($"j{i:00}", ToolIds.Onboot, JobState.Ok, day.AddHours(i), "dave@example.com", "dc-a",
            "Aligner onboot sur l'état")));
        foreach (var job in jobs)
            await store.SaveAsync(job, CancellationToken.None);

        var first = await HistoryAsync("pageSize=5");
        var last = await HistoryAsync("pageSize=5&page=3");

        await Assert.MultipleAsync(async () =>
        {
            Assert.That((first.Total, first.PageCount, first.Items.Count), Is.EqualTo((12, 3, 5)));
            Assert.That(first.Items.Select(j => j.Id), Is.EqualTo(new[] { "j12", "j11", "j10", "j09", "j08" }), "le plus récent d'abord");
            Assert.That(last.Items.Select(j => j.Id), Is.EqualTo(new[] { "j02", "j01" }));
            Assert.That(Ids(await HistoryAsync($"tool={ToolIds.Evacuate}")), Is.EqualTo(new[] { "j02", "j01" }));
            Assert.That(Ids(await HistoryAsync("state=Interrupted")), Is.EqualTo(new[] { "j04" }));
            Assert.That(Ids(await HistoryAsync("requestedBy=ALICE")), Is.EqualTo(new[] { "j03", "j01" }), "e-mail, contient, sans la casse");
            Assert.That(Ids(await HistoryAsync("requestedBy=user%3Acar")), Is.EqualTo(new[] { "j05", "j04" }), "identifiant, contient");
            Assert.That(Ids(await HistoryAsync("datacenterId=dc-b")), Is.EqualTo(new[] { "j05", "j04", "j03" }));
            Assert.That(Ids(await HistoryAsync("search=pve-node-01")), Is.EqualTo(new[] { "j03", "j01" }), "texte du titre");
            Assert.That(Ids(await HistoryAsync("search=%25")), Is.Empty, "« % » cherché tel quel, pas comme joker");
            Assert.That(Ids(await HistoryAsync($"from={Date(day.AddHours(3))}&to={Date(day.AddHours(5))}")), Is.EqualTo(new[] { "j04", "j03" }),
                "début inclus, fin exclue");
            Assert.That(Ids(await HistoryAsync("tool=labo&requestedBy=carol&state=Ok")), Is.EqualTo(new[] { "j05" }));
            Assert.That((await HistoryAsync("pageSize=1000")).PageSize, Is.EqualTo(JobQuery.MaxPageSize));
        });

        var inverted = await _Client.GetAsync($"/api/jobs/history?from={Date(day.AddHours(5))}&to={Date(day)}");
        var invertedBody = await inverted.Content.ReadFromJsonAsync<ApiResponse<JobPage>>(ApiFactory.Json);
        var unknownState = await _Client.GetAsync("/api/jobs/history?state=Bidon");
        Assert.Multiple(() =>
        {
            Assert.That(inverted.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(invertedBody!.Error!.Message, Is.EqualTo(Messages.Jobs_Validation_Period));
            Assert.That(unknownState.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        });
    }

    [Test]
    public async Task SaveStep_ShouldUpdateOnlyThatStepOfAWrittenJob()
    {
        var store = Store(_Factory);
        var job = Job("pas-a-pas", ToolIds.Evacuate, JobState.Running, DateTimeOffset.UtcNow.AddMinutes(-1));
        await store.SaveAsync(job, CancellationToken.None);
        var ended = DateTimeOffset.UtcNow;

        await store.SaveStepAsync(job.Id, job.Steps[1] with
        {
            State = JobState.Error, Upid = "UPID:pve-node-02:1:2:3:qmigrate:102:x:", Message = new string('m', 3000), StartedAt = ended.AddSeconds(-5),
            EndedAt = ended
        }, CancellationToken.None);
        // Job never written (write at launch failed): no effect, no error.
        await store.SaveStepAsync("inconnu", job.Steps[0], CancellationToken.None);

        var reread = (await store.GetAsync(job.Id, CancellationToken.None))!;
        Assert.Multiple(() =>
        {
            Assert.That(reread.Steps[0], Is.EqualTo(job.Steps[0]), "les autres étapes ne bougent pas");
            Assert.That(reread.Steps[1].State, Is.EqualTo(JobState.Error));
            Assert.That(reread.Steps[1].Upid, Does.StartWith("UPID:pve-node-02"));
            Assert.That(reread.Steps[1].Message, Has.Length.EqualTo(JobRows.MessageMaxLength), "message tronqué à la taille de sa colonne");
            Assert.That(reread.Steps[1].EndedAt, Is.EqualTo(ended).Within(TimeSpan.FromMilliseconds(1)));
            Assert.That(reread.State, Is.EqualTo(JobState.Running), "l'état du job s'écrit à part");
        });
    }

    [Test]
    public async Task GetJob_WhenUnknown_ShouldAnswerNotFoundWithAClearMessage()
    {
        var response = await _Client.GetAsync("/api/jobs/inconnu");
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(body!.Error!.Message, Is.EqualTo(Messages.Jobs_NotFound));
        });
    }

    [Test]
    public async Task History_WhenAJobIsStillRunning_ShouldListItFirst()
    {
        var store = Store(_Factory);
        var now = DateTimeOffset.UtcNow;
        await store.SaveAsync(Job("tete-en-cours", ToolIds.Onboot, JobState.Running, now.AddHours(-3), title: "Tête de liste, en cours"), CancellationToken.None);
        await store.SaveAsync(Job("tete-fini", ToolIds.Onboot, JobState.Ok, now.AddMinutes(-1), title: "Tête de liste, fini"), CancellationToken.None);

        var page = await store.SearchAsync(new JobQuery { Search = "Tête de liste", PageSize = 10 }, CancellationToken.None);

        Assert.That(page.Items.Select(j => j.Id).ToList(), Is.EqualTo(new[] { "tete-en-cours", "tete-fini" }), "en cours d'abord, même commencé avant");
    }

    [Test]
    public async Task Purge_ShouldDeleteOnlyFinishedJobsOlderThanTheRetention()
    {
        var store = Store(_Factory);
        var now = DateTimeOffset.UtcNow;
        await store.SaveAsync(Job("vieux", ToolIds.Onboot, JobState.Ok, now.AddDays(-100)), CancellationToken.None);
        await store.SaveAsync(Job("vieux-en-cours", ToolIds.Onboot, JobState.Running, now.AddDays(-100)), CancellationToken.None);
        await store.SaveAsync(Job("recent", ToolIds.Onboot, JobState.Ok, now.AddDays(-10)), CancellationToken.None);

        var purged = await _Factory.Services.GetRequiredService<JobRunner>().PurgeAsync(CancellationToken.None);

        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        await Assert.MultipleAsync(async () =>
        {
            Assert.That(purged, Is.EqualTo(1), "rétention de 90 jours par défaut");
            Assert.That((await _Client.GetAsync("/api/jobs/vieux")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(await db.JobSteps.CountAsync(s => s.JobId == "vieux"), Is.Zero, "étapes supprimées avec leur job");
            Assert.That((await _Client.GetAsync("/api/jobs/vieux-en-cours")).StatusCode, Is.EqualTo(HttpStatusCode.OK), "un job en cours n'est jamais purgé");
            Assert.That((await _Client.GetAsync("/api/jobs/recent")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task LaboJob_WhenNoLongerInMemory_ShouldBeReadFromTheHistory()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var job = Job("job-labo", "labo", JobState.Ok, DateTimeOffset.UtcNow.AddHours(-1), datacenterId: dc.Id, title: "Labo : création de test-sso");
        await Store(_Factory).SaveAsync(job, CancellationToken.None);
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            db.LaboEnvironments.Add(new LaboEnvironmentRow
            {
                Id = "env-test", Name = "test-sso", OwnerId = "dev-tester@example.com", OwnerName = "Tester", DatacenterId = dc.Id, ModelName = "Combo",
                State = LaboState.Ready, CreatedAt = DateTimeOffset.UtcNow.AddHours(-1), ExpiresAt = DateTimeOffset.UtcNow.AddDays(5), JobId = job.Id
            });
            await db.SaveChangesAsync();
        }

        var labo = await GetAsync<JobDto?>(_Client, "/api/labo/environments/env-test/job");

        Assert.Multiple(() =>
        {
            Assert.That(_Factory.Services.GetRequiredService<IJobRunner>().Get(job.Id), Is.Null, "absent de la mémoire, comme après un redémarrage");
            Assert.That(labo!.Id, Is.EqualTo(job.Id));
            Assert.That(labo.State, Is.EqualTo(JobState.Ok));
        });
    }

    [Test]
    public async Task Audit_ShouldFilterByCorrelationIdAndByUser()
    {
        var audit = _Factory.Services.GetRequiredService<IAuditRepository>();
        await audit.InsertAsync(Entry("user:alice", "alice@example.com", "corr-A", "Start"), CancellationToken.None);
        await audit.InsertAsync(Entry("user:alice", "alice@example.com", "corr-A", "Stop", "UPID:pve-node-01:00001234:00ABCDEF:66FC0000:qmstop:100:x:"),
            CancellationToken.None);
        await audit.InsertAsync(Entry("user:bob", "bob@example.com", "corr-B", "Start"), CancellationToken.None);
        await audit.InsertAsync(Entry("oid-carol-0042", "carol@example.com", null, "Reboot"), CancellationToken.None);

        var export = await _Client.GetStringAsync("/api/audit/export?correlationId=corr-B");
        var tooLong = await _Client.GetAsync($"/api/audit?correlationId={new string('c', 101)}");

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(Actions(await AuditAsync("correlationId=corr-A")), Is.EquivalentTo(new[] { "Start", "Stop" }), "ID de corrélation exact");
            Assert.That(Actions(await AuditAsync("correlationId=corr")), Is.Empty, "pas de correspondance partielle");
            Assert.That((await AuditAsync("user=ALICE")).Items.Select(e => e.UserEmail).Distinct(), Is.EqualTo(new[] { "alice@example.com" }));
            Assert.That(Actions(await AuditAsync("user=carol-00")), Is.EqualTo(new[] { "Reboot" }), "identifiant, contient");
            Assert.That(Actions(await AuditAsync("user=bob&correlationId=corr-A")), Is.Empty, "filtres combinés");
            Assert.That(Actions(await AuditAsync("search=UPID:pve-node-01:00001234")), Is.EqualTo(new[] { "Stop" }), "UPID collé dans la recherche");
            Assert.That(export, Does.Contain("Corrélation"));
            Assert.That(export.Split("\r\n", StringSplitOptions.RemoveEmptyEntries), Has.Length.EqualTo(2), "en-tête et la seule ligne de corr-B");
            Assert.That(export, Does.Contain("corr-B"));
            Assert.That(tooLong.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        });
    }

    // ------------------------------------------------------------------------------------------------

    /// <summary>New API instance on the same database, empty memory: as after a restart (the previous one is stopped by the test).</summary>
    private ApiFactory Restart() => new(settings: new Dictionary<string, string> { ["ConnectionStrings:Wilco"] = _Factory.ConnectionString });

    private static IJobRepository Store(ApiFactory factory) => factory.Services.GetRequiredService<IJobRepository>();

    private static JobDto Job(string id, string tool, JobState state, DateTimeOffset startedAt, string requestedBy = "tester@example.com",
        string datacenterId = "dc-a", string title = "Aligner onboot sur l'état") => new()
    {
        Id = id,
        Tool = tool,
        Title = title,
        DatacenterId = datacenterId,
        DatacenterName = "Paris " + datacenterId,
        RequestedBy = requestedBy,
        RequestedById = "user:" + requestedBy.Split('@')[0],
        StartedAt = startedAt,
        EndedAt = state is JobState.Running or JobState.Pending ? null : startedAt.AddMinutes(3),
        State = state,
        Steps =
        [
            new JobStepDto { Index = 0, Label = "VM 101", State = state is JobState.Running ? JobState.Running : JobState.Ok },
            new JobStepDto { Index = 1, Label = "VM 102", State = state is JobState.Running ? JobState.Pending : JobState.Ok }
        ]
    };

    private static AuditRecord Entry(string userId, string email, string? correlation, string action, string? upid = null) => new()
    {
        Timestamp = DateTimeOffset.UtcNow,
        UserId = userId,
        UserEmail = email,
        Action = action,
        EntityType = AuditEntityTypes.VirtualMachine,
        EntityId = "100",
        Success = true,
        CorrelationId = correlation,
        Upid = upid
    };

    private static string Date(DateTimeOffset value) => Uri.EscapeDataString(value.ToString("O", CultureInfo.InvariantCulture));

    private static string[] Ids(JobPage page) => page.Items.Select(j => j.Id).ToArray();

    private static string[] Actions(AuditPage page) => page.Items.Select(e => e.Action).ToArray();

    private Task<JobPage> HistoryAsync(string query) => GetAsync<JobPage>(_Client, "/api/jobs/history?" + query);

    private Task<AuditPage> AuditAsync(string query) => GetAsync<AuditPage>(_Client, "/api/audit?" + query);

    private static JsonElement JobDocument(string body) => JsonDocument.Parse(body).RootElement.GetProperty("data");

    /// <summary>Answer read as the API writes it (the DTO read back would take the language of the test).</summary>
    private static async Task<JsonElement> RawAsync(HttpClient client, string url) => JobDocument(await client.GetStringAsync(url));

    private static Task<T> GetAsync<T>(HttpClient client, string url) => client.GetDataAsync<T>(url);

    /// <summary>
    ///     Resumption of the history (interrupted jobs, reload into memory) runs as a background task at API startup (JobMaintenance):
    ///     we wait until it has returned the job (in memory last, after the database and the audit) instead of reading while it runs. Generous
    ///     safety limit, since the machine may be saturated.
    /// </summary>
    private static async Task WaitRecoveredAsync(ApiFactory restarted, string id)
    {
        var runner = restarted.Services.GetRequiredService<IJobRunner>();
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (runner.Get(id) is null)
        {
            if (DateTime.UtcNow > deadline)
                Assert.Fail($"Le job {id} n'a pas été repris au démarrage en 60 s");
            await Task.Delay(50);
        }
    }

    private Task<JobDto> WaitJobAsync(string id) => _Client.WaitJobAsync(id, 30);

    private async Task<AuditPage> WaitAuditAsync(string query, Func<AuditPage, bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            var page = await AuditAsync(query);
            if (done(page))
                return page;
            await Task.Delay(100);
        }

        Assert.Fail($"Audit incomplet pour {query}");
        throw new InvalidOperationException("inaccessible");
    }
}
