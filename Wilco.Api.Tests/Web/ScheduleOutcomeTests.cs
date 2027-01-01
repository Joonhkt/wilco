extern alias WilcoWeb;

using System.Globalization;
using System.Reflection;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Interfaces;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using WilcoWeb::Wilco.Pages.Tasks;
using WilcoWeb::Wilco.Pages.Tools;
using WilcoWeb::Wilco.Services;
using WilcoWeb::Wilco.Shared.Components.Proxmox;

namespace Wilco.Api.Tests.Web;

/// <summary>What became of a schedule: the page of its operation and the list follow its job, not its launch.</summary>
[TestFixture]
public sealed partial class ScheduleOutcomeTests
{
    private static readonly DateTimeOffset _Launch = new(2026, 12, 31, 3, 0, 0, TimeSpan.Zero);

    internal static ServiceProvider Services(IProxmoxApiClient api) =>
        new ServiceCollection().AddLogging().AddAuthorizationCore().AddCascadingAuthenticationState()
            .AddSingleton(Substitute.For<AuthenticationStateProvider>()).AddSingleton(api).AddSingleton(Substitute.For<IJSRuntime>())
            .AddSingleton<NavigationManager>(new Navigation()).AddSingleton(TimeProvider.System).AddSingleton<IToastService, ToastService>().AddSingleton<IDialogService, DialogService>()
            .AddSingleton<ArmingGate>().AddSingleton<ViewAsState>().AddSingleton<AccessState>().AddSingleton<PublicSettingsState>().AddSingleton<UiState>()
            .AddSingleton<GuestActionRunner>().AddSingleton<OperationsState>().AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
            .AddSingleton(s => new HubService(s.GetRequiredService<IConfiguration>(), null!, s.GetRequiredService<IProxmoxApiClient>(), s.GetRequiredService<PublicSettingsState>(), NullLogger<HubService>.Instance))
            .BuildServiceProvider();

    /// <summary>Lines of the timeline: title and time.</summary>
    private static List<(string Title, string Time)> Lines(string html) => [.. Line().Matches(html).Select(m => (m.Groups["title"].Value, m.Groups["time"].Value))];

    private static async Task<List<(string Title, string Time)>> TimelineAsync(JobState state, params AuditEntryDto[] entries)
    {
        await using var page = await ComponentHarness<OperationPage>.CreateAsync(Services(Substitute.For<IProxmoxApiClient>()), new Dictionary<string, object> { ["Number"] = "11185.26A-42" });
        page.SetField("_Operation", new OperationDto
        {
            Number = "11185.26A-42", Entries = entries,
            Job = new JobDto
            {
                Id = "job-1", Title = "Nuit", Tool = ToolIds.ActionPlanner, DatacenterId = "dc1", DatacenterName = "Paris", RequestedBy = "alice@x",
                State = state, StartedAt = _Launch, EndedAt = _Launch.AddSeconds(95), Steps = [new JobStepDto { Index = 0, Label = "web-01 (101)", State = state }]
            }
        });
        page.SetField("_Loading", false);
        await page.RenderAsync();
        return Lines(page.Html);
    }

    private static AuditEntryDto Launched() => new()
    {
        Id = 1, Timestamp = _Launch, UserEmail = "alice@x", Action = AuditActions.ActionScheduleRun, EntityType = AuditEntityTypes.Datacenter, EntityId = "dc1",
        EntityName = "Nuit", DatacenterId = "dc1", DatacenterName = "Paris", Details = "Nuit", Success = true
    };

    /// <summary>Snapshot started 2 s after the launch, over 90 s later; <paramref name="written" />: when its entry was written.</summary>
    private static AuditEntryDto Snapshot(string status, TimeSpan written) => new()
    {
        Id = 2, Timestamp = _Launch + written, UserEmail = "alice@x", Action = AuditActions.SnapshotCreate, EntityType = AuditEntityTypes.VirtualMachine, EntityId = "101",
        EntityName = "web-01", DatacenterId = "dc1", DatacenterName = "Paris", Success = status == "OK", TaskStatus = status, DurationMs = 90_000,
        Upid = $"UPID:pve1:0000A1B2:00C3D4E5:{_Launch.AddSeconds(2).ToUnixTimeSeconds():X8}:qmsnapshot:101:root@pam:"
    };

    private static AuditEntryDto Ended(bool success) => new()
    {
        Id = 3, Timestamp = _Launch.AddSeconds(95), UserEmail = "alice@x", Action = AuditActions.RunTool, EntityType = AuditEntityTypes.Job, EntityId = "job-1",
        EntityName = "Nuit", DatacenterId = "dc1", DatacenterName = "Paris", Details = "Nuit : fin du job, …", Success = success, DurationMs = 95_000
    };

    private static AuditEntryDto Token(int seconds) =>
        Launched() with { Id = 2, Timestamp = _Launch.AddSeconds(seconds), Action = AuditActions.ProxmoxIdentityShared, EntityName = "Paris", Details = "token" };

    /// <summary>Action on web-01 refused by Proxmox before any task.</summary>
    private static AuditEntryDto Refused(string action) => new()
    {
        Id = 3, Timestamp = _Launch.AddSeconds(2), UserEmail = "alice@x", Action = action, EntityType = AuditEntityTypes.VirtualMachine, EntityId = "101",
        EntityName = "web-01", DatacenterId = "dc1", DatacenterName = "Paris", Details = "VM is locked (backup)", Success = false
    };

    private static string At(int seconds) => _Launch.AddSeconds(seconds).ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture);

    /// <summary>Entry written at the launch of the task, or once it is over (last try of a migration): the failure has the time the task ended.</summary>
    [TestCase(3, 92)]
    [TestCase(93, 92)]
    public async Task Timeline_WhenTheScheduleFailed_ShouldNeverSayDoneAndGiveTheTimeTheTaskEnded(int written, int failedAt)
    {
        var lines = await TimelineAsync(JobState.Error, Launched(), Snapshot("snapshot feature is not available", TimeSpan.FromSeconds(written)), Ended(false));

        Assert.Multiple(() =>
        {
            Assert.That(lines.Select(l => l.Title), Has.None.EqualTo("Terminée"));
            Assert.That(lines.Where(l => l.Title == "Échec").Select(l => l.Time), Is.EqualTo(new[] { At(failedAt), At(95) }), "the task, then the job");
            Assert.That(lines.Where(l => l.Title == "Lancement").Select(l => l.Time), Is.EqualTo(new[] { At(0), At(written > 92 ? 2 : written) }));
        });
    }

    /// <summary>A second task launched before the first one is over: lines in the order of the clock. No known duration: none is given.</summary>
    [Test]
    public async Task Timeline_WhenTasksOverlap_ShouldFollowTheClockAndNeverGiveAnEmptyDuration()
    {
        var second = Snapshot("OK", TimeSpan.FromSeconds(10)) with { Id = 3, Upid = $"UPID:pve1:0000A1B3:00C3D4E6:{_Launch.AddSeconds(10).ToUnixTimeSeconds():X8}:qmsnapshot:102:root@pam:", DurationMs = 5_000 };
        var lines = await TimelineAsync(JobState.Ok, Launched(), Snapshot("OK", TimeSpan.FromSeconds(3)), second);
        await using var alone = await OpenAsync(Refused(AuditActions.Start) with { Success = true, Details = "" });

        Assert.Multiple(() =>
        {
            Assert.That(lines.Where(l => l.Title == "Terminée").Select(l => l.Time), Is.EqualTo(new[] { At(15), At(92) }));
            Assert.That(lines.Select(l => l.Time), Is.Ordered);
            Assert.That(alone.Html, Does.Contain("Terminée").And.Not.Contain("OK en"));
        });
    }

    /// <summary>Its job is no longer kept: the audit line of its end still says that everything was skipped.</summary>
    [Test]
    public async Task Timeline_WhenTheJobIsGoneAndWasSkipped_ShouldNotSayDone()
    {
        await using var page = await OpenAsync(Ended(true) with { Details = "Nuit : fin du job, passée (0/1 étape(s), 0 en échec)" });

        Assert.That(Lines(page.Html), Is.EqualTo(new[] { ("Fin du job", At(95)), ("Passée", At(95)) }));
    }

    /// <summary>A step skipped by a person in a job that went well: not one more outcome in the timeline.</summary>
    [Test]
    public async Task Timeline_WhenAStepWasSkipped_ShouldOnlyEndAsItsJobDid()
    {
        var skipped = Ended(true) with { Id = 2, Timestamp = _Launch.AddSeconds(5), Details = "étape : passée", DetailParts = """[{"k":"AuditText_JobState_Passed"}]""", DurationMs = 0 };

        var lines = await TimelineAsync(JobState.Ok, Launched(), skipped, Ended(true));

        Assert.That(lines.Select(l => l.Title).Where(t => t is not ("Lancement" or "Fin du job")), Is.EqualTo(new[] { "Terminée" }));
    }

    /// <summary>Its job is no longer kept: the header says how it ended, as its timeline does, not that its launch went well.</summary>
    [TestCase("en erreur", false, "Échec")]
    [TestCase("échecs partiels", false, "Échecs partiels")]
    [TestCase("interrompu par le redémarrage de l'API", false, "Interrompu par un redémarrage")]
    [TestCase("interrompu à la demande", true, "Interrompu")]
    [TestCase("passée", true, "Passée")]
    [TestCase("OK", true, "Réussie")]
    public async Task Header_WhenTheJobIsGone_ShouldSayHowItEnded(string end, bool success, string expected)
    {
        await using var page = await OpenAsync(Launched(), Ended(success) with { Details = $"Nuit : fin du job, {end} (0/1 étape(s), 0 en échec)" });
        var header = page.Html[..page.Html.IndexOf("</header>", StringComparison.Ordinal)];

        Assert.That(header, Does.Match($@"</i>\s*{expected}\s*</span>"));
    }

    /// <summary>Its failure written once the tries are over: the same task is told once.</summary>
    [Test]
    public async Task Timeline_WhenTwoEntriesTellTheSameTask_ShouldLaunchAndEndItOnce()
    {
        var first = Snapshot("migration aborted", TimeSpan.FromSeconds(3));

        var lines = await TimelineAsync(JobState.Error, Launched(), first, first with { Id = 4, Timestamp = _Launch.AddSeconds(94) });

        Assert.That(lines.Select(l => l.Title), Is.EqualTo(new[] { "Lancement", "Lancement", "Tâche Proxmox qmsnapshot", "Échec" }));
    }

    [TestCase(JobState.Ok, "Terminée")]
    [TestCase(JobState.Cancelled, "Interrompue")]
    [TestCase(JobState.Warning, "Avertissements")]
    public async Task Timeline_WhenNoStepFailed_ShouldEndOnceAsItsJobDid(JobState state, string expected)
    {
        var lines = await TimelineAsync(state, Launched(), Ended(true));

        Assert.That(lines, Is.EqualTo(new[] { ("Lancement", At(0)), ("Fin du job", At(95)), (expected, At(95)) }));
    }

    /// <summary>Its only step was skipped by a person: the page says it, neither "Done · OK in 2 min" nor "Succeeded 1/1".</summary>
    [Test]
    public async Task Page_WhenTheOnlyStepWasSkipped_ShouldNeverSayItSucceeded()
    {
        await using var page = await ComponentHarness<OperationPage>.CreateAsync(Services(Substitute.For<IProxmoxApiClient>()), new Dictionary<string, object> { ["Number"] = "11185.26A-42" });
        page.SetField("_Operation", new OperationDto
        {
            Number = "11185.26A-42", Entries = [Launched(), Ended(true)],
            Job = new JobDto
            {
                Id = "job-1", Title = "Nuit", Tool = ToolIds.Migration, DatacenterId = "dc1", DatacenterName = "Paris", RequestedBy = "alice@x",
                State = JobState.Ok, StartedAt = _Launch, EndedAt = _Launch.AddSeconds(95), Steps = [new JobStepDto { Index = 0, Label = "web-01 (101)", State = JobState.Skipped, Passed = true }]
            }
        });
        page.SetField("_Loading", false);
        await page.RenderAsync();

        Assert.Multiple(() =>
        {
            Assert.That(Lines(page.Html), Is.EqualTo(new[] { ("Lancement", At(0)), ("Fin du job", At(95)), ("Passée", At(95)) }));
            Assert.That(page.Html, Does.Contain("bi-skip-forward").And.Not.Contain("Réussie").And.Not.Contain("OK en").And.Not.Contain("bi-check"));
        });
    }

    /// <summary>First write on a datacenter since wilco started: the note "datacenter token used" is no outcome, whatever became of the job.</summary>
    [TestCase(JobState.Error, false, "Échec")]
    [TestCase(JobState.Cancelled, true, "Interrompue")]
    [TestCase(JobState.Ok, true, "Terminée")]
    public async Task Timeline_WhenTheTokenOfTheDatacenterIsNoted_ShouldOnlyEndAsItsJobDid(JobState state, bool success, string expected)
    {
        var start = Ended(true) with { Id = 1, Timestamp = _Launch, Details = "Nuit", DurationMs = 0 };

        var lines = await TimelineAsync(state, start, Token(1), Ended(success));

        Assert.That(lines.Where(l => l.Title is not ("Lancement" or "Fin du job")), Is.EqualTo(new[] { (expected, At(95)) }));
    }

    /// <summary>The four entries of a scheduled shutdown that failed, as written: start of the job, note of the token, action, end of the job.</summary>
    [Test]
    public async Task Timeline_WhenAScheduledShutdownFailedAfterTheNoteOfTheToken_ShouldNeverSayDone()
    {
        var start = Ended(true) with { Id = 1, Timestamp = _Launch, Details = "Nuit", DurationMs = 0 };

        var lines = await TimelineAsync(JobState.Error, start, Token(1), Refused(AuditActions.Shutdown), Ended(false) with { Id = 4 });

        Assert.That(lines, Is.EqualTo(new[]
        {
            ("Lancement", At(0)), ("Lancement", At(1)), ("Lancement", At(2)), ("Échec", At(2)), ("Fin du job", At(95)), ("Échec", At(95))
        }));
    }

    /// <summary>Action alone, without a job: the note of the token comes first, the operation stays the action. "Shut down" has options, so no "Retry".</summary>
    [TestCase(AuditActions.Start, true)]
    [TestCase(AuditActions.Shutdown, false)]
    public async Task Page_WhenAnActionAloneFailedAfterTheNoteOfTheToken_ShouldShowTheActionItsTargetAndItsRetry(string action, bool retry)
    {
        await using var page = await OpenAsync(Token(1), Refused(action));

        Assert.Multiple(() =>
        {
            Assert.That(Lines(page.Html).Select(l => l.Title), Is.EqualTo(new[] { "Lancement", "Lancement", "Échec" }));
            Assert.That(page.Html, Does.Contain("web-01 (VM 101)"), "the VM, not the datacenter");
            Assert.That(page.DisabledButtons("Réessayer"), Has.Count.EqualTo(retry ? 1 : 0));
        });
    }

    /// <summary>Arming refused, then the action it was for: never read as an arming that went through; an accepted one still is.</summary>
    [Test]
    public async Task Page_WhenTheArmingWasRefused_ShouldSayItAndWhy()
    {
        const string why = "Écriture de la clé 7 refusée : POST nodes/pve1/qemu/101/status/start (commande-non-signee)";
        var arming = Token(1) with { Action = AuditActions.Arm, EntityType = AuditEntityTypes.Security, Success = false, Details = why };
        await using var refused = await OpenAsync(arming, Refused(AuditActions.Start));
        await using var alone = await OpenAsync(arming);
        await using var accepted = await OpenAsync(arming with { Success = true, Details = "" }, Refused(AuditActions.Start));

        Assert.Multiple(() =>
        {
            Assert.That(Lines(refused.Html), Is.EqualTo(new[] { ("Armement refusé : Paris", At(1)), ("Lancement", At(2)), ("Échec", At(2)) }));
            Assert.That(refused.Html, Does.Contain(why).And.Contain("web-01 (VM 101)"));
            Assert.That(refused.Html + alone.Html, Does.Not.Contain("Armement de ").And.Not.Contain("code d'armement"));
            Assert.That(Lines(alone.Html).Select(l => l.Title), Is.EqualTo(new[] { "Armement refusé : Paris" }));
            Assert.That(Lines(accepted.Html)[0].Title, Is.EqualTo("Armement de Paris"));
        });
    }

    /// <summary>Page of an operation without a job, read as by a person who may start a VM.</summary>
    private static async Task<ComponentHarness<OperationPage>> OpenAsync(params AuditEntryDto[] entries)
    {
        var api = Substitute.For<IProxmoxApiClient>();
        api.GetOperationAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<OperationDto>.Ok(new OperationDto { Number = "11185.26A-42", Entries = entries }));
        api.GetGuestAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(ApiResponse<GuestDetailDto>.Fail("X", "muet"));
        api.GetDatacenterAsync("dc1", Arg.Any<CancellationToken>()).Returns(ApiResponse<DatacenterDto>.Fail("X", "muet"));
        var page = await ComponentHarness<OperationPage>.CreateAsync(Services(api), new Dictionary<string, object> { ["Number"] = "11185.26A-42" });
        page.SetField("<AuthState>k__BackingField", Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, UserRoles.PowerVm.Split(',')[0])], "test")))));
        await page.InvokeAsync("LoadAsync");
        return page;
    }

    /// <summary>Maintenance stopped after it set noout: reminded as long as noout is set, or cannot be read.</summary>
    [TestCase(true, null, true)]
    [TestCase(false, null, false)]
    [TestCase(false, "refusé", true)]
    public async Task JobPage_WhenAMaintenanceLeftNoout_ShouldRemindItOnlyWhileItIsSet(bool set, string? error, bool reminded)
    {
        var job = new JobDto
        {
            Id = "job-1", Title = "Maintenance de pve1", Tool = ToolIds.Maintenance, DatacenterId = "dc1", DatacenterName = "Paris", RequestedBy = "alice@x",
            State = JobState.Cancelled, StartedAt = _Launch, EndedAt = _Launch.AddSeconds(95),
            Steps = [new JobStepDto { Index = 0, Label = global::Entities.Resources.Messages.Maintenance_Step_NooutSet, Message = global::Entities.Resources.Messages.Maintenance_NooutSet, State = JobState.Ok }]
        };
        var api = Substitute.For<IProxmoxApiClient>();
        api.GetMyAccessAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<EffectiveAccessDto>.Fail("X", "muet"));
        api.GetJobAsync("job-1", Arg.Any<CancellationToken>()).Returns(ApiResponse<JobDto>.Ok(job));
        api.GetJobHistoryAsync(Arg.Any<JobQuery>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<JobPage>.Fail("X", "muet"));
        api.GetCephPauseAsync("dc1", Arg.Any<CancellationToken>()).Returns(ApiResponse<CephPauseDto>.Ok(new CephPauseDto
        {
            Datacenter = new DatacenterRef("dc1", "Paris", DatacenterProtection.Test), Installed = true, Error = error, Flags = [new CephPauseFlagDto { Name = "noout", Set = set }]
        }));
        // Read for every maintenance that stopped before its end: no VM left off here.
        api.GetMaintenanceStatusAsync("dc1", Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<NodeMaintenanceStatusDto>>.Ok([]));
        api.GetOperationAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<OperationDto>.Ok(new OperationDto { Number = "11185.26A-42", Entries = [Ended(true)], Job = job }));
        await using var operation = await ComponentHarness<OperationPage>.CreateAsync(Services(api), new Dictionary<string, object> { ["Number"] = "11185.26A-42" });
        await operation.InvokeAsync("LoadAsync");
        await operation.RenderAsync();
        await using var page = await ComponentHarness<WilcoWeb::Wilco.Pages.Jobs.JobPage>.CreateAsync(Services(api), new Dictionary<string, object> { ["Id"] = "job-1" });
        await page.InvokeAsync("LoadAsync");
        await page.RenderAsync();

        Assert.That(page.Html.Contains("ceph osd unset noout", StringComparison.Ordinal), Is.EqualTo(reminded));
        Assert.That(operation.Html.Contains(MaintenanceCleanup.NooutUnset, StringComparison.Ordinal), Is.EqualTo(reminded), "the page of the operation says it too");
    }

    /// <summary>Job kept from before: the phase cut by a restart has no end, its time stops with the job.</summary>
    [Test]
    public async Task Tree_WhenAnOldPhaseWasLeftOpen_ShouldStopCountingAtTheEndOfTheJob()
    {
        var job = new JobDto
        {
            Id = "job-1", Title = "Nuit", Tool = ToolIds.ActionPlanner, DatacenterId = "dc1", DatacenterName = "Paris", RequestedBy = "alice@x",
            State = JobState.Interrupted, StartedAt = _Launch, EndedAt = _Launch.AddSeconds(185),
            Phases = [new JobPhaseDto { Index = 0, Label = "Évacuer", Planned = true, State = JobState.Error, StartedAt = _Launch }],
            Steps = [new JobStepDto { Index = 0, Label = "web-01 (101)", State = JobState.Error, StartedAt = _Launch }]
        };
        var api = Substitute.For<IProxmoxApiClient>();
        api.GetMyAccessAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<EffectiveAccessDto>.Fail("X", "muet"));
        await using var tree = await ComponentHarness<JobTree>.CreateAsync(Services(api), new Dictionary<string, object> { ["Job"] = job, ["ExpandAll"] = true });

        Assert.That(Duration().Matches(tree.Html).Select(m => m.Groups["text"].Value.Trim()), Is.EqualTo(new[] { "3 min", "3 min" }), "the phase, then its step");
    }

    /// <summary>Step that only warns: read and shown as a warning, in the tree of its job.</summary>
    [Test]
    public async Task Tree_WhenAStepOnlyWarns_ShouldSayItToEveryone()
    {
        var api = Substitute.For<IProxmoxApiClient>();
        api.GetMyAccessAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<EffectiveAccessDto>.Fail("X", "muet"));
        var job = new JobDto
        {
            Id = "job-1", Title = "Nuit", Tool = ToolIds.ActionPlanner, DatacenterId = "dc1", DatacenterName = "Paris", RequestedBy = "alice@x",
            State = JobState.Warning, StartedAt = _Launch, EndedAt = _Launch.AddSeconds(95),
            Steps = [new JobStepDto { Index = 0, Label = "web-01 (101)", State = JobState.Warning, StartedAt = _Launch, EndedAt = _Launch.AddSeconds(95) }]
        };
        await using var tree = await ComponentHarness<JobTree>.CreateAsync(Services(api), new Dictionary<string, object> { ["Job"] = job, ["ExpandAll"] = true });

        Assert.That(tree.Html, Does.Contain("aria-label=\"Avertissement\" title=\"Avertissement\"").And.Not.Contain("Échecs partiels"));
    }

    [Test]
    public async Task Timeline_WhenTheScheduleWasNotLaunched_ShouldSayItFailed()
    {
        var lines = await TimelineAsync(JobState.Error, Launched() with { Success = false });

        Assert.That(lines, Is.EqualTo(new[] { ("Lancement", At(0)), ("Échec", At(0)) }));
    }

    /// <summary>Every state of a job, and a job no longer kept: "Done" only for the one that succeeded, "Started" when nothing is known about it.</summary>
    [Test]
    public void List_WhenAOnceScheduleRan_ShouldSayWhatItsJobBecame()
    {
        var state = typeof(ActionPlannerPage).GetMethod("StateOf", BindingFlags.NonPublic | BindingFlags.Static)!;
        object? Shown(JobState? s, bool passed) => state.Invoke(null, [new ActionScheduleDto
        {
            Name = "Nuit", Active = false, LastOutcome = ActionRunOutcome.Started, LastRunAt = _Launch, LastJobId = "job-1", LastJobState = s, LastJobOnlyPassed = passed,
            When = new ActionScheduleWhen { Repeat = ActionRepeat.Once, RunAt = _Launch }
        }]);
        var shown = Enum.GetValues<JobState>().Select(s => (JobState?)s).Append(null).Select(s => (s, Shown(s, false)));

        Assert.That(shown, Is.EquivalentTo(new (JobState?, object?)[]
        {
            (null, ("Lancée", "off")), (JobState.Ok, ("Faite", "off")), (JobState.Error, ("Échec", "bad")), (JobState.Warning, ("Avertissement", "warn")),
            (JobState.Pending, ("En cours", "on")), (JobState.Running, ("En cours", "on")), (JobState.Waiting, ("Action attendue", "warn")),
            (JobState.Cancelled, ("Interrompue", "warn")), (JobState.Interrupted, ("Interrompue", "warn")), (JobState.Skipped, ("Interrompue", "warn"))
        }));
        Assert.That(Shown(JobState.Ok, true), Is.EqualTo(("Passée", "off")), "tout a été passé");
    }

    [GeneratedRegex("""<li class="opn-t-[a-z]+"[^>]*>.*?<strong[^>]*>(?<title>[^<]*)</strong>.*?<span class="text-muted small"[^>]*>(?<time>[^<]*)</span></li>""", RegexOptions.Singleline)]
    private static partial Regex Line();

    [GeneratedRegex("""<span class="jt-duration"[^>]*>(?<text>[^<]*)</span>""")]
    private static partial Regex Duration();

    private sealed class Navigation : NavigationManager
    {
        public Navigation() => Initialize("http://localhost/", "http://localhost/");

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
        }
    }
}
