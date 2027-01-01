using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     "Node maintenance" wizard and job subtasks, end to end against the fake Proxmox: full maintenance with
///     the manual update action confirmed through the API, update through the console (simulated pveupgrade, run by the runner: never offered
///     with a token), incomplete evacuation (never a reboot), quorum / Ceph guard that waits (Ceph restored, getting worse, taking long, wait
///     interrupted), preview and dependencies, node states, task → job link, origin kept in the database; HA maintenance observed on the
///     cluster (entry and exit), node shutdown (the job waits for it to be powered back on, confirmed on its own, then checks and brings back),
///     entry node that is not shut down; step by hand (green light), resumption of a stopped maintenance, chosen VMs off, RAM threshold of the
///     datacenter.
/// </summary>
[TestFixture]
public sealed partial class MaintenanceIntegrationTests
{
    private const string Node = "pve-node-03";

    /// <summary>Node to update through the console: pending packages (pve-node-03 is already up to date in the fake cluster).</summary>
    private const string ConsoleNode = "pve-node-02";

    /// <summary>root@pam token: Proxmox only runs pveupgrade through its console for this account (like its "Upgrade" button).</summary>
    private const string RootToken = "root@pam!wilco";

    /// <summary>API clock: real time (the fake Proxmox does not speed up: a test waiting for a background action stays faithful), accelerated by a test with very long waits.</summary>
    private readonly ScalableTimeProvider _Clock = new();
    private ApiFactory _Factory = null!;
    /// <summary>Server served with <see cref="_Clock" />: client and services use it.</summary>
    private WebApplicationFactory<Program> _Api = null!;
    private HttpClient _Client = null!;

    // One API for the whole class (maintenance SSH key played by the fake Proxmox: no SSH connection), reset before each test:
    // database, new fake cluster (healthy Ceph, no flag: the maintenance sets then removes noout), settings, real time.
    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync(o => o with { CephFlags = [], CephRecovery = TimeSpan.Zero });
        _Api = _Factory.WithClock(_Clock);
        _Client = _Api.CreateClient();
    }

    [SetUp]
    public Task SetUp()
    {
        _Clock.Reset();
        return _Factory.ResetSharedAsync(_Api);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Api.DisposeAsync();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Start_WhenUpdateIsManual_ShouldEvacuateUpdateRebootControlAndBringGuestsBack()
    {
        var dc = await SetUpAsync();
        var before = await NodeAsync(dc.Id);
        var moving = (await GuestsAsync(dc.Id)).Where(g => g is { Node: Node, IsRunning: true }).Select(g => g.VmId).ToList();
        // Hardware console entered on the node page: offered while waiting for its return.
        var console = await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/nodes/{Node}/console", new NodeConsoleRequest { Url = "https://idrac-node" }, ApiFactory.Json);
        var invalid = await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/nodes/{Node}/console", new NodeConsoleRequest { Url = "ftp://idrac" }, ApiFactory.Json);
        var sheet = await GetAsync<NodeDetailDto>($"/api/datacenters/{dc.Id}/nodes/{Node}");

        var job = await StartAsync(dc.Id, new MaintenanceRequest { UpdateMode = MaintenanceUpdateMode.Manual });
        var done = await DriveAsync(job.Id, resolve: _ => JobManualResolution.Done);

        var after = await NodeAsync(dc.Id);
        var guests = await GuestsAsync(dc.Id);
        var flags = await AuditAsync($"action={AuditActions.CephFlag}&datacenterId={dc.Id}");
        var reboots = await AuditAsync($"action={AuditActions.NodeReboot}&datacenterId={dc.Id}");
        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.Not.EqualTo(JobState.Error), Failures(done));
            Assert.That(done.Steps.Where(s => s.State == JobState.Error), Is.Empty, Failures(done));
            Assert.That(done.Phases.Select(p => p.Label), Is.EqualTo(new[]
            {
                Messages.Maintenance_Op_Checks, Messages.Maintenance_Op_Prepare, Messages.Maintenance_Op_Evacuate, Messages.Maintenance_Op_HaMaintenance,
                Messages.Maintenance_Op_BackupHost, Messages.Maintenance_Op_Update, Messages.Maintenance_Op_Reboot, Messages.Maintenance_Op_Control,
                Messages.Maintenance_Op_HaExit, Messages.Maintenance_Op_Return
            }), "les opérations cochées, dans l'ordre, après les vérifications");
            Assert.That(done.Steps.Any(s => s.Manual is { Command: "apt update && apt full-upgrade", Resolution: JobManualResolution.Done }), Is.True,
                "mise à jour à la main, confirmée par l'API");
            Assert.That(done.Origin, Is.EqualTo($"/tools?dc={dc.Id}&tool={ToolIds.Maintenance}&choice={Node}"));
            Assert.That(reboots.Items, Has.Count.EqualTo(1), "nœud redémarré (nouveau noyau installé : redémarrage requis)");
            Assert.That(after.UptimeSeconds, Is.LessThan(before.UptimeSeconds), "uptime remis à zéro");
            Assert.That(flags.Items.Select(e => e.Details), Is.EquivalentTo(new[] { $"noout = 1 ({Node})", $"noout = 0 ({Node})" }), "noout posé puis retiré");
            Assert.That(guests.Where(g => moving.Contains(g.VmId)).Select(g => g.Node), Is.All.EqualTo(Node), "VM ramenées sur leur nœud");
            Assert.That((console.StatusCode, invalid.StatusCode), Is.EqualTo((HttpStatusCode.OK, HttpStatusCode.BadRequest)), "http ou https seulement");
            Assert.That(sheet.ConsoleUrl, Is.EqualTo("https://idrac-node"), "adresse sur la fiche du nœud");
            Assert.That(done.Steps.Single(s => s.Label == string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Step_Ping, Node)).Link,
                Is.EqualTo(new JobLinkDto("Console matérielle", "https://idrac-node")), "console proposée pendant l'attente du retour (première des trois)");
            Assert.That(done.Steps.Where(s => s.Phase == done.Steps.Single(r => r.Label == string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Step_Reboot, Node)).Phase)
                    .Select(s => s.Label).TakeLast(4), Is.EqualTo(new[]
                {
                    string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Step_WaitDown, Node), string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Step_Ping, Node),
                    string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Step_Ssh, Node), string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Step_Back, Node)
                }), "retour du nœud en trois attentes");
        });
    }

    [Test]
    public async Task Start_WhenAGuestIsStartedOnTheNodeDuringTheMaintenance_ShouldSuspendBeforeTheUpdateAndNeverReboot()
    {
        var dc = await SetUpAsync();
        var before = await NodeAsync(dc.Id);
        var job = await StartAsync(dc.Id, new MaintenanceRequest { UpdateMode = MaintenanceUpdateMode.Manual, ManualOperations = MaintenanceOperations.Evacuate });

        // The job waits for the green light of "Evacuate": someone then starts 114, which cannot migrate (hostpci0), absent from the confirmed preview.
        var waiting = await WaitAsync(job.Id, j => j.Steps.Any(s => s is { State: JobState.Waiting, Manual.Gate: true }), seconds: 60);
        var start = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/guests/114/power", new PowerRequest { Action = PowerAction.Start });
        Assert.That(start.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!(await GuestsAsync(dc.Id)).Single(g => g.VmId == 114).IsRunning && DateTime.UtcNow < deadline)
            await Task.Delay(200);
        await ResolveAsync(job.Id, waiting.Steps.First(s => s.State == JobState.Waiting).Index, JobManualResolution.Done);

        var suspended = await WaitAsync(job.Id, j => j.Phases.Any(p => p.AwaitingDecision));
        var cancel = await _Client.PostAsync($"/api/jobs/{job.Id}/cancel", null);
        var done = await WaitAsync(job.Id, j => j.IsFinished);
        var reboots = await AuditAsync($"action={AuditActions.NodeReboot}&datacenterId={dc.Id}");
        var after = await NodeAsync(dc.Id);

        var evacuate = suspended.Phases.Single(p => p.AwaitingDecision);
        Assert.Multiple(() =>
        {
            Assert.That(evacuate.Label, Is.EqualTo(Messages.Maintenance_Op_Evacuate));
            Assert.That(evacuate.Message, Does.Contain("114"), "la VM restée sur le nœud est dite");
            Assert.That(suspended.Steps.Where(s => s.Phase == evacuate.Index && s.Label.Contains("(114)", StringComparison.Ordinal)
                                                   && s.Label.Contains("reste sur", StringComparison.Ordinal)).Select(s => (s.State, (s.Message ?? "").Contains("ne peut pas quitter", StringComparison.Ordinal))),
                Is.EqualTo(new[] { (JobState.Error, true) }), "jamais une absence silencieuse : sa propre étape, en échec, avec la raison");
            Assert.That(suspended.State, Is.EqualTo(JobState.Waiting), "suite suspendue, en attente d'une décision");
            Assert.That(cancel.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(done.State, Is.EqualTo(JobState.Error));
            Assert.That(done.Phases.Where(p => p.Label is var l && (l == Messages.Maintenance_Op_Update || l == Messages.Maintenance_Op_Reboot)).Select(p => p.State),
                Is.All.EqualTo(JobState.Skipped), "ni mise à jour, ni redémarrage");
            Assert.That(reboots.Items, Is.Empty);
            Assert.That(after.UptimeSeconds, Is.GreaterThanOrEqualTo(before.UptimeSeconds));
        });
    }

    [Test]
    public async Task Preview_WhenConsoleIsAskedWithATokenOfRootAtPam_ShouldFallBackAndSayThatProxmoxNeverGivesItToAToken()
    {
        // Proxmox only runs pveupgrade for root@pam in a session: a token, even of root@pam, would get /bin/login without an error.
        var dc = await SetUpAsync(o => o with { TokenId = RootToken });

        var preview = await GetAsync<MaintenancePreviewDto>(
            $"/api/datacenters/{dc.Id}/maintenance/{ConsoleNode}/preview?operations={MaintenanceOperations.Evacuate | MaintenanceOperations.Update}&updateMode={MaintenanceUpdateMode.Console}");

        var console = preview.UpdateModes.Single(m => m.Mode == MaintenanceUpdateMode.Console);
        Assert.Multiple(() =>
        {
            Assert.That(console.Available, Is.False, "jamais avec un jeton");
            Assert.That(console.Description, Does.Contain(RootToken).And.Contain("Console réservée à root@pam"));
            Assert.That(preview.UpdateMode, Is.EqualTo(MaintenanceUpdateMode.Manual), "Semaphore non réglé : à la main");
            Assert.That(preview.Checks.Any(c => c is { Code: "update-mode", Status: MaintenanceCheckStatus.Warning }), Is.True, "le repli est signalé");
        });
    }

    [Test]
    public async Task ConsoleAsync_WhenTheConsoleRunsTheUpgrade_ShouldAnswerAptKeepTheOutputAndLeaveNothingPending()
    {
        // Console session played directly (the fake Proxmox, more permissive than Proxmox, gives it to a root@pam token).
        var dc = await SetUpAsync(o => o with { TokenId = RootToken });

        List<NodeUpgradeDto?> progress = [];
        var (_, output, manual) = await RunConsoleAsync(dc, progress);

        var updates = await GetAsync<IReadOnlyList<NodeUpdatesDto>>($"/api/datacenters/{dc.Id}/updates");
        var upgrades = await AuditAsync($"action={AuditActions.NodeUpgrade}&datacenterId={dc.Id}");
        Assert.Multiple(() =>
        {
            Assert.That(manual, Is.Null, manual?.Message);
            Assert.That(output, Has.Some.Contains("Do you want to continue? [Y/n]"), "confirmation d'apt reçue");
            Assert.That(output, Has.Some.EqualTo("starting shell"), "fin reconnue");
            Assert.That(output.Any(l => l.Contains('\u001b', StringComparison.Ordinal)), Is.False, "séquences ANSI retirées");
            Assert.That(progress.Select(p => p?.Phase).Distinct(), Is.SupersetOf(new NodeUpgradePhase?[] { NodeUpgradePhase.Downloading, NodeUpgradePhase.Unpacking, NodeUpgradePhase.Configuring }),
                "avancement des paquets diffusé à chaque phase");
            Assert.That(progress[^1], Has.Property(nameof(NodeUpgradeDto.Total)).GreaterThan(0).And.Property(nameof(NodeUpgradeDto.Done)).EqualTo(progress[^1]!.Total),
                "tous les paquets faits à la fin");
            Assert.That(updates.Single(u => u.Node == ConsoleNode).Packages, Is.Empty, "plus rien en attente");
            Assert.That(upgrades.Items.Single().Upid, Does.Contain(":vncshell:"), "termproxy audité, sous le veto d'armement");
        });
    }

    [Test]
    public async Task ConsoleAsync_WhenUpgradeAsksAboutAConfigurationFile_ShouldStopOnAManualActionWithTheOutput()
    {
        var dc = await SetUpAsync(o => o with { UpgradeConffilePrompt = true, TokenId = RootToken });

        var (_, _, manual) = await RunConsoleAsync(dc);

        Assert.Multiple(() =>
        {
            Assert.That(manual, Is.Not.Null, "action manuelle attendue");
            Assert.That(manual!.Action.Context, Does.Contain("Configuration file '/etc/issue'"), "la question posée est montrée");
            Assert.That(manual.Action.Command, Is.EqualTo("apt update && apt full-upgrade"));
            Assert.That(manual.Action.CanSkip, Is.False, "la suite dépend de la mise à jour");
        });
    }

    [Test]
    public async Task ConsoleAsync_WhenProxmoxRefusesTheUpgradeConsole_ShouldAskForTheUpdateByHandSayingWhyAndAuditTheRefusal()
    {
        // Token without Sys.Console: termproxy refused (403) → manual action that explains, refusal audited.
        var dc = await SetUpAsync(o => o with { TokenId = RootToken, DeniedPrivileges = ["Sys.Console"] });

        var (_, _, manual) = await RunConsoleAsync(dc);

        var refused = await AuditAsync($"action={AuditActions.NodeUpgrade}&datacenterId={dc.Id}");
        Assert.Multiple(() =>
        {
            Assert.That(manual?.Action.Instruction, Does.Contain("root@pam").And.Contain("Sys.Console"), "la raison du refus est dite");
            Assert.That(refused.Items.Single().Success, Is.False, "refus de termproxy audité");
        });
    }

    [Test]
    public async Task Start_WhenABackupRunsSoon_ShouldPauseItAtPrepareAndResumeItAtControl()
    {
        var dc = await SetUpAsync();
        var url = $"/api/datacenters/{dc.Id}/cluster-config/backup-jobs";
        var storages = await GetAsync<BackupJobsDto>(url);
        var soon = DateTimeOffset.Now.AddHours(1).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        // In three days: never within the horizon (12 h), whatever the day of the test.
        var later = DateTimeOffset.Now.AddDays(3).DayOfWeek.ToString()[..3].ToLowerInvariant() + " 03:00";
        foreach (var (id, schedule, node) in new[] { ("bientot", soon, Node), ("samedi", later, Node), ("cluster", soon, null) })
        {
            var created = await _Client.PostAsJsonAsync(url, new BackupJobRequest
            {
                Id = id, Schedule = schedule, Storage = storages.Storages[0], Selection = BackupSelection.All, Comment = id, Node = node
            }, ApiFactory.Json);
            Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }

        var job = await StartAsync(dc.Id, new MaintenanceRequest { Operations = MaintenanceOperations.Prepare | MaintenanceOperations.Control });
        var done = await DriveAsync(job.Id, _ => JobManualResolution.Done);
        var after = await GetAsync<BackupJobsDto>(url);

        Assert.Multiple(() =>
        {
            Assert.That(done.Steps.Single(s => s.Label == Messages.Maintenance_Step_BackupsPause).Message, Does.Contain("bientot").And.Not.Contain("samedi"));
            Assert.That(done.Steps.Single(s => s.Label == Messages.Maintenance_Step_BackupsResume).Message, Does.Contain("bientot").And.Not.Contain("cluster"));
            Assert.That(after.Jobs.Where(j => j.Id is "bientot" or "samedi" or "cluster").All(j => j.Enabled), Is.True, "reprise à « Contrôler »");
        });
    }

    [Test]
    public async Task Start_WhenTheTokenCannotChangeCephFlags_ShouldRefuseAtPlanNamingSysModify()
    {
        // The advised role does not have Sys.Modify on / (noout): refused at plan time, before anything moves.
        var dc = await SetUpAsync(o => o with { DeniedPrivileges = ["Sys.Modify"] });

        var refused = await StartRefusedAsync(dc.Id, new MaintenanceRequest { Operations = MaintenanceOperations.Prepare | MaintenanceOperations.Control });

        Assert.That(refused, Does.Contain("Sys.Modify"), "le droit et le chemin sont nommés");
    }

    [Test]
    public async Task Start_WhenTheTokenCannotRebootTheNode_ShouldRefuseAtPlanBeforeEvacuating()
    {
        // Token without Sys.PowerMgmt: refused at plan time, no more emptied node then reboot by hand.
        var dc = await SetUpAsync(o => o with { DeniedPrivileges = ["Sys.PowerMgmt"] });
        var before = await NodeAsync(dc.Id);

        var refused = await StartRefusedAsync(dc.Id, new MaintenanceRequest
        {
            Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Reboot, Reboot = MaintenanceRebootMode.Always
        });
        var after = await NodeAsync(dc.Id);

        Assert.Multiple(() =>
        {
            Assert.That(refused, Does.Contain("Sys.PowerMgmt"), "le droit est nommé");
            Assert.That(after.UptimeSeconds, Is.GreaterThanOrEqualTo(before.UptimeSeconds), "le nœud n'a pas été redémarré");
        });
    }

    [Test]
    public async Task PreviewFromBody_WhenTheVmListsAreTooLongForAnAddress_ShouldAnswerLikeTheGet()
    {
        var dc = await SetUpAsync();
        var ids = Enumerable.Range(1000, 500).ToList();
        var request = new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate, ShutdownVmIds = ids, MoveAnywayVmIds = ids, StoppedStayVmIds = ids };

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/{Node}/preview", request, ApiFactory.Json);
        var plan = (await response.Content.ReadFromJsonAsync<ApiResponse<MaintenancePreviewDto>>(ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(plan.Guests, Is.Not.Empty);
        });
    }

    [Test]
    public async Task Preview_WhenADestinationIsExcluded_ShouldReplanOnTheOthersAndShowItExcluded()
    {
        var dc = await SetUpAsync();
        var path = $"/api/datacenters/{dc.Id}/maintenance/{Node}/preview?operations={MaintenanceOperations.Evacuate}";
        var plan = await GetAsync<MaintenancePreviewDto>(path);
        var first = plan.Targets.First(t => !t.Excluded).Node;

        var replanned = await GetAsync<MaintenancePreviewDto>($"{path}&excludedNodes={first}");

        Assert.Multiple(() =>
        {
            Assert.That(replanned.Targets.Single(t => t.Node == first).Excluded, Is.True, "listé, marqué exclu");
            Assert.That(replanned.Targets.Single(t => t.Node == first).Arriving, Is.Zero);
            Assert.That(replanned.Guests.Where(g => g.Target == first), Is.Empty, "plus rien n'y va");
        });
    }

    [Test]
    public async Task Preview_WhenRecoverIsAskedWithNothingToBringBack_ShouldBlockAndRefuseTheLaunch()
    {
        var dc = await SetUpAsync();
        var request = new MaintenanceRequest { Operations = MaintenancePlanner.ReturnOnly };

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/{Node}/preview", request, ApiFactory.Json);
        var plan = (await response.Content.ReadFromJsonAsync<ApiResponse<MaintenancePreviewDto>>(ApiFactory.Json))!.Data!;
        var start = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/{Node}", request, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(plan.PendingReturn, Is.Empty, "garde du test : rien n'attend son retour");
            Assert.That(plan.Blocked, Does.Contain(Node).And.Contain("récupérer"));
            Assert.That(start.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        });
    }

    [Test]
    public async Task Preview_ShouldImposeDependenciesAndDescribeThePlanWithoutChangingAnything()
    {
        var dc = await SetUpAsync();

        var preview = await GetAsync<MaintenancePreviewDto>(
            $"/api/datacenters/{dc.Id}/maintenance/{Node}/preview?operations={MaintenanceOperations.Update | MaintenanceOperations.Prepare}");
        var empty = await GetAsync<MaintenancePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/{Node}/preview?operations=Return");

        Assert.Multiple(() =>
        {
            Assert.That(preview.Operations.HasFlag(MaintenanceOperations.Evacuate), Is.True, "nœud occupé : évacuation imposée");
            Assert.That(preview.Operations.HasFlag(MaintenanceOperations.Control), Is.True, "ce que pose « Préparer » est retiré au contrôle");
            Assert.That(preview.Adjustments, Has.Count.EqualTo(2));
            Assert.That(preview.Blocked, Is.Null, string.Join(" ; ", preview.Checks.Select(c => $"{c.Code} {c.Status} {c.Message}")));
            Assert.That(preview.UpdateMode, Is.EqualTo(MaintenanceUpdateMode.Manual),
                "Semaphore non réglé, console réservée à root@pam (jeton wilco@pve) : à la main");
            Assert.That(preview.UpdateModes.Single(m => m.Mode == MaintenanceUpdateMode.Console).Description, Does.Contain("root@pam"));
            Assert.That(preview.Plan[0].Label, Is.EqualTo(Messages.Maintenance_Op_Checks));
            Assert.That(preview.Guests.Single(g => g.VmId == 114).Migratable, Is.False, "hostpci0");
            // Stopped ones included, the count follows the Evacuate step (4 running + 1 stopped): "3 VMs" next to "5 moved" was misleading.
            Assert.That(preview.Checks.Single(c => c.Code == "load").Message,
                Does.Contain(Words.Format(1, Messages.Maintenance_Check_StoppedNoRam_One, Messages.Maintenance_Check_StoppedNoRam_Many)));
            Assert.That(preview.CephPresent, Is.True);
            Assert.That(empty.Operations, Is.EqualTo(MaintenanceOperations.None), "rien à récupérer : « Récupérer » retiré");
            Assert.That(empty.Blocked, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_NothingToRecover, Node)), "« Récupérer » seul : le refus le dit, pas « cochez une opération »");
        });
    }

    [Test]
    public async Task Preview_WhenTwoNodesWithoutQDevice_ShouldBlockTheUpdate()
    {
        var dc = await SetUpAsync(o => o with { NodeCount = 2 });

        var preview = await GetAsync<MaintenancePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/pve-node-02/preview");
        var start = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/pve-node-02", new MaintenanceRequest());

        Assert.Multiple(() =>
        {
            Assert.That(preview.Checks.Single(c => c.Code == "quorum").Status, Is.EqualTo(MaintenanceCheckStatus.Blocking));
            Assert.That(preview.Blocked, Is.Not.Null);
            Assert.That(start.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "l'API refait les vérifications");
        });
    }

    [Test]
    public async Task Simulate_WhenTheLaunchWouldBeRefused_ShouldGiveTheSameReasonAndStartNothing()
    {
        var dc = await SetUpAsync(o => o with { NodeCount = 2 });

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/pve-node-02/simulate", new MaintenanceRequest(), ApiFactory.Json);
        var simulation = (await response.Content.ReadFromJsonAsync<ApiResponse<ClusterSimulationDto>>(ApiFactory.Json))!.Data!;
        var preview = await GetAsync<MaintenancePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/pve-node-02/preview");
        var start = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/pve-node-02", new MaintenanceRequest());

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(simulation.Passes, Is.False);
            Assert.That(simulation.Summary, Does.Contain(preview.Blocked!), "le refus même de « Lancer »");
            var quorum = preview.Checks.Single(c => c.Code == "quorum").Message;
            Assert.That(simulation.Lines.Count(l => l.Reason == quorum) + (simulation.Summary.Contains(quorum, StringComparison.Ordinal) ? 1 : 0), Is.EqualTo(1),
                "le quorum, une fois (titre ou ligne)");
            Assert.That(simulation.Lines.Select(l => l.Label), Does.Contain("Ceph"), "chaque vérification du lancement");
            Assert.That(start.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(preview.ActiveJobId, Is.Null, "rien n'est lancé");
        });
    }

    /// <summary>
    ///     Case of pve-demo3 without KVM, best target of the plan: a node that no longer virtualizes (read on
    ///     GET /nodes/{node}/status, <c>cpuinfo.hvm</c>) receives no VM, and the preview names it with the reason.
    /// </summary>
    [Test]
    public async Task Preview_WhenATargetNodeHasNoKvm_ShouldSendNoVmThereAndNameIt()
    {
        const string noKvm = "pve-node-01";
        var dc = await SetUpAsync(o => o with { NoKvmNodes = [noKvm] });

        var preview = await GetAsync<MaintenancePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/{Node}/preview?operations={MaintenanceOperations.Evacuate}");

        Assert.Multiple(() =>
        {
            Assert.That(preview.Guests.Select(g => g.Target), Has.None.EqualTo(noKvm), "jamais une cible");
            Assert.That(preview.Guests.Where(g => g.ForceTarget is not null).Select(g => g.ForceTarget), Has.None.EqualTo(noKvm), "ni pour « Déplacer quand même »");
            Assert.That(preview.Checks.Any(c => c.Code == "kvm" && c.Status == MaintenanceCheckStatus.Warning && c.Message.Contains(noKvm, StringComparison.Ordinal)
                                               && c.Message.Contains("KVM", StringComparison.Ordinal)), Is.True, "nommé, avec la raison");
        });
    }

    [Test]
    public async Task Simulate_WhenAllIsWell_ShouldPassAndWriteNothing()
    {
        var dc = await SetUpAsync();
        var before = _Factory.FakePveState.RunningGuests();

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/{Node}/simulate",
            new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate, ArrivalStorages = _CephArrival }, ApiFactory.Json);
        var simulation = (await response.Content.ReadFromJsonAsync<ApiResponse<ClusterSimulationDto>>(ApiFactory.Json))!.Data!;
        var preview = await GetAsync<MaintenancePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/{Node}/preview?operations={MaintenanceOperations.Evacuate}");

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(simulation.Lines[0].Node, Is.Null, "ligne du datacenter en tête");
            // The lines without a problem are only the checks (neither "Datacenter" nor the node), like the plan verdict.
            Assert.That(simulation.Lines.Where(l => l.Status == MaintenanceCheckStatus.Ok).Select(l => l.Label), Is.SubsetOf(preview.Checks.Select(c => c.Label)));
            Assert.That(simulation.Passes, Is.EqualTo(preview.Blocked is null), "même verdict que l'aperçu de « Lancer »");
            Assert.That(_Factory.FakePveState.RunningGuests(), Is.EqualTo(before), "rien n'a été arrêté ni démarré");
            Assert.That(preview.ActiveJobId, Is.Null, "rien n'est lancé");
        });
    }

    [Test]
    public async Task StartCluster_ShouldRunOneNodeAtATimeAndRefuseASingleNodeMaintenanceMeanwhile()
    {
        var dc = await SetUpAsync();
        var preview = await GetAsync<ClusterUpdatePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/cluster/preview");
        var start = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/cluster",
            new ClusterUpdateRequest { UpdateMode = MaintenanceUpdateMode.Manual, ArrivalStorages = _CephEverywhere }, ApiFactory.Json);
        var job = (await start.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!.Data!;

        // The first server to update is marked in maintenance by the cluster job itself (a single job).
        var deadline = DateTime.UtcNow.AddSeconds(60);
        NodeMaintenanceStatusDto? child = null;
        while (child is null && DateTime.UtcNow < deadline)
        {
            child = (await GetAsync<IReadOnlyList<NodeMaintenanceStatusDto>>($"/api/datacenters/{dc.Id}/maintenance")).FirstOrDefault(s => s.ActiveJobId is not null);
            if (child is null)
                await Task.Delay(200);
        }

        Assert.That(child, Is.Not.Null, "une maintenance de serveur lancée");
        var other = preview.Nodes.First(n => n.Node != child!.Node).Node;
        var single = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/{other}", new MaintenanceRequest(), ApiFactory.Json);
        var again = await GetAsync<ClusterUpdatePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/cluster/preview");
        var active = (await GetAsync<IReadOnlyList<NodeMaintenanceStatusDto>>($"/api/datacenters/{dc.Id}/maintenance")).Count(s => s.ActiveJobId is not null);

        await _Client.PostAsync($"/api/jobs/{job.Id}/cancel", null);
        await WaitAsync(job.Id, j => j.IsFinished);

        Assert.Multiple(() =>
        {
            Assert.That(child!.ActiveJobId, Is.EqualTo(job.Id), "pas de job enfant : le serveur est une étape du job du cluster");
            Assert.That(preview.Blocked, Is.Null);
            Assert.That(preview.Nodes[^1].Node, Is.EqualTo(preview.HaMaster), "maître HA en dernier");
            Assert.That(preview.Nodes.SkipLast(1).Select(n => n.Node), Is.Ordered.Using((IComparer<string>)StringComparer.Ordinal), "les autres par nom");
            Assert.That(start.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(JobPhases.Groups(job).Select(g => g.Group), Is.EqualTo(preview.Nodes.Select(n => n.Node)), "un groupe par serveur, dans l'ordre");
            Assert.That(JobPhases.Groups(job)[0].Phases.Select(JobPhases.ShortLabel), Does.Contain(MaintenancePlanner.Label(MaintenanceOperations.Evacuate)),
                "ses gestes en sous-étapes");
            Assert.That(job.Origin, Is.EqualTo($"/tools?dc={dc.Id}&tool={ToolIds.Maintenance}&choice=%2A"));
            Assert.That(active, Is.EqualTo(1), "un seul serveur à la fois");
            Assert.That(single.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "pas de maintenance à part pendant celle du cluster");
            Assert.That(again.ActiveJobId, Is.EqualTo(job.Id));
            Assert.That(again.Blocked, Is.Not.Null);
        });
    }

    [Test]
    public async Task StartCluster_WhenAnOrderIsChosen_ShouldCheckQuorumAndCephThenFollowThatOrder()
    {
        var dc = await SetUpAsync();
        var preview = await GetAsync<ClusterUpdatePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/cluster/preview");
        var order = preview.Nodes.Select(n => n.Node).Reverse().ToList();

        var start = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/cluster",
            new ClusterUpdateRequest { UpdateMode = MaintenanceUpdateMode.Manual, Order = order, Reboot = MaintenanceRebootMode.Always, ArrivalStorages = _CephEverywhere }, ApiFactory.Json);
        var job = (await start.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!.Data!;
        await CancelClusterAsync(dc.Id, job.Id);

        Assert.Multiple(() =>
        {
            Assert.That(preview.HaMaster, Is.Not.Null, "maître HA lu");
            Assert.That(preview.Nodes.Single(n => n.HaMaster).Node, Is.EqualTo(preview.HaMaster));
            Assert.That(preview.Checks.Select(c => c.Code), Is.EqualTo(new[] { "quorum", "ceph" }));
            Assert.That(preview.Checks[0].Status, Is.EqualTo(MaintenanceCheckStatus.Ok), "quorum gardé sans un serveur");
            Assert.That(preview.Checks[1].Status, Is.Not.EqualTo(MaintenanceCheckStatus.Blocking), "Ceph sain (alertes sans gravité : avertissement)");
            Assert.That(start.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(JobPhases.Groups(job).Select(g => g.Group), Is.EqualTo(order), "un groupe par serveur, dans l'ordre choisi");
        });
    }

    [Test]
    public async Task PreviewCluster_ShouldCarryTheMigrationPlanAndFollowAChosenOrder()
    {
        var dc = await SetUpAsync();
        var preview = await GetAsync<ClusterUpdatePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/cluster/preview");
        var order = preview.Nodes.Select(n => n.Node).Reverse().ToList();

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/cluster/plan",
            new ClusterUpdateRequest { Order = order, KeepMoved = true }, ApiFactory.Json);
        var plan = (await response.Content.ReadFromJsonAsync<ApiResponse<ClusterPlanDto>>(ApiFactory.Json))!.Data!;
        var invalid = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/cluster/plan",
            new ClusterUpdateRequest { Order = [order[0], order[0]] }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(preview.Plan, Is.Not.Null, "plan simulé dans l'aperçu");
            Assert.That(preview.Plan!.Steps.Select(s => s.Node), Is.EqualTo(preview.Nodes.Where(n => !n.UpToDate).Select(n => n.Node)), "une étape par serveur à traiter");
            Assert.That(preview.Plan.Nodes, Has.Count.EqualTo(preview.Nodes.Count));
            Assert.That(preview.Plan.Steps.SelectMany(s => s.Guests), Is.Not.Empty, "VM de la démo placées");
            Assert.That(preview.Plan.Steps.SelectMany(s => s.Guests).Where(g => g.Migratable).Select(g => g.Target), Has.None.Null);
            Assert.That(preview.Plan.CeilingPercent, Is.InRange(50, 100));
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(plan.Steps.Select(s => s.Node), Is.EqualTo(order.Where(n => preview.Plan.Steps.Any(s => s.Node == n))), "ordre choisi suivi");
            Assert.That(plan.KeepMoved, Is.True);
            Assert.That(invalid.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        });
    }

    [Test]
    public async Task PreviewCluster_ShouldListTheGuestsOnALocalDisk()
    {
        var dc = await SetUpAsync();

        var preview = await GetAsync<ClusterUpdatePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/cluster/preview");

        Assert.That(preview.Plan!.LocalDiskGuests.Select(g => g.VmId), Does.Contain(100), "VM 100 : disque sur zfs-fast, stockage local de la démo");
    }

    [Test]
    public async Task StartCluster_WhenTheMigrationPlanIsImpossible_ShouldRefuseWithTheBlockedStep()
    {
        // Nodes too small: a server's running VMs do not fit on the others under the maintenance cap.
        var dc = await SetUpAsync(o => o with { NodeMemoryGb = 1 });
        var preview = await GetAsync<ClusterUpdatePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/cluster/preview");

        var start = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/cluster",
            new ClusterUpdateRequest { UpdateMode = MaintenanceUpdateMode.Manual }, ApiFactory.Json);
        var body = await start.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var active = (await GetAsync<IReadOnlyList<NodeMaintenanceStatusDto>>($"/api/datacenters/{dc.Id}/maintenance")).Count(s => s.ActiveJobId is not null);

        Assert.Multiple(() =>
        {
            Assert.That(preview.Plan?.Verdict, Is.EqualTo(ClusterPlanVerdict.Impossible));
            Assert.That(preview.Plan!.BlockedStep, Is.Not.Null);
            Assert.That(preview.Plan.Steps[preview.Plan.BlockedStep!.Value - 1].ShutdownSuggestion, Is.Not.Empty, "« L'éteindre pendant l'étape N » proposé");
            Assert.That(start.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body!.Error!.Message, Does.Contain(preview.Plan.Reason!));
            Assert.That(active, Is.Zero, "rien lancé");
        });
    }

    [Test]
    public async Task StartCluster_WhenTheOrderIsInvalid_ShouldRefuseAndAudit()
    {
        var dc = await SetUpAsync();
        var preview = await GetAsync<ClusterUpdatePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/cluster/preview");

        var start = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/cluster",
            new ClusterUpdateRequest { UpdateMode = MaintenanceUpdateMode.Manual, Order = [preview.Nodes[0].Node, preview.Nodes[0].Node] }, ApiFactory.Json);
        var audit = await AuditAsync($"action={AuditActions.RunTool}&datacenterId={dc.Id}");
        var active = (await GetAsync<IReadOnlyList<NodeMaintenanceStatusDto>>($"/api/datacenters/{dc.Id}/maintenance")).Count(s => s.ActiveJobId is not null);

        Assert.Multiple(() =>
        {
            Assert.That(start.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(audit.Items.Where(e => !e.Success).Select(e => e.Details), Has.Some.Contains("refusée"), "refus tracé");
            Assert.That(active, Is.Zero, "rien lancé");
        });
    }

    [Test]
    public async Task StartCluster_WhenCephIsNotHealthy_ShouldRefuseBeforeStarting()
    {
        // Endless Ceph rebuild: some PGs are not "active+clean".
        var dc = await SetUpAsync(o => o with { CephRecovery = null });

        var preview = await GetAsync<ClusterUpdatePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/cluster/preview");
        var start = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/cluster",
            new ClusterUpdateRequest { UpdateMode = MaintenanceUpdateMode.Manual }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(preview.Checks.Single(c => c.Code == "ceph").Status, Is.EqualTo(MaintenanceCheckStatus.Blocking));
            Assert.That(preview.Blocked, Is.EqualTo(preview.Checks.Single(c => c.Code == "ceph").Message));
            Assert.That(start.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "l'API refait les vérifications");
        });
    }

    [Test]
    public async Task StartCluster_WhenRebootOnly_ShouldRestartEveryNodeInTurnWithoutUpdating()
    {
        var dc = await SetUpAsync();
        var preview = await GetAsync<ClusterUpdatePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/cluster/preview?rebootOnly=true");
        var start = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/cluster", new ClusterUpdateRequest { RebootOnly = true, ArrivalStorages = _CephEverywhere }, ApiFactory.Json);
        var job = (await start.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!.Data!;
        var deadline = DateTime.UtcNow.AddSeconds(60);
        NodeMaintenanceStatusDto? child = null;
        while (child is null && DateTime.UtcNow < deadline)
        {
            child = (await GetAsync<IReadOnlyList<NodeMaintenanceStatusDto>>($"/api/datacenters/{dc.Id}/maintenance")).FirstOrDefault(s => s.ActiveJobId is not null);
            if (child is null)
                await Task.Delay(200);
        }

        Assert.That(child, Is.Not.Null, "une maintenance de serveur lancée");
        await _Client.PostAsync($"/api/jobs/{job.Id}/cancel", null);
        await WaitAsync(job.Id, j => j.IsFinished);
        var gestures = JobPhases.Groups(job)[0].Phases.Select(JobPhases.ShortLabel).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(preview.RebootOnly, Is.True);
            Assert.That(preview.Blocked, Is.Null);
            Assert.That(start.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(job.Title, Does.StartWith("Redémarrage du cluster"));
            Assert.That(JobPhases.Groups(job).Select(g => g.Group), Is.EqualTo(preview.Nodes.Select(n => n.Node)), "chaque serveur, à jour ou non");
            Assert.That(child!.ActiveJobId, Is.EqualTo(job.Id), "un seul job");
            Assert.That(job.Origin, Does.EndWith($"&ops={MaintenancePlanner.PresetReboot}"));
            Assert.That(gestures, Does.Not.Contain(MaintenancePlanner.Label(MaintenanceOperations.Update)), "pas de mise à jour");
            Assert.That(gestures, Does.Contain(MaintenancePlanner.Label(MaintenanceOperations.Reboot)));
        });
    }

    [Test]
    public async Task StartCluster_WhenMoveOnly_ShouldEmptyEveryNodeWithoutUpdatingNorRebooting()
    {
        var dc = await SetUpAsync();
        var preview = await GetAsync<ClusterUpdatePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/cluster/preview?action=MoveOnly");
        var start = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/cluster",
            new ClusterUpdateRequest { Action = ClusterMaintenanceAction.MoveOnly, ArrivalStorages = _CephEverywhere }, ApiFactory.Json);
        var job = (await start.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!.Data!;
        await CancelClusterAsync(dc.Id, job.Id);
        var gestures = JobPhases.Groups(job)[0].Phases.Select(JobPhases.ShortLabel).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(preview.Action, Is.EqualTo(ClusterMaintenanceAction.MoveOnly));
            Assert.That(preview.Blocked, Is.Null);
            Assert.That(start.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(job.Title, Does.StartWith("Déplacement des VM du cluster"));
            Assert.That(JobPhases.Groups(job).Select(g => g.Group), Is.EqualTo(preview.Nodes.Select(n => n.Node)), "chaque serveur, à jour ou non");
            Assert.That(job.Origin, Does.EndWith($"&ops={MaintenancePlanner.PresetMove}"));
            Assert.That(gestures, Does.Not.Contain(MaintenancePlanner.Label(MaintenanceOperations.Update)), "pas de mise à jour");
            Assert.That(gestures, Does.Not.Contain(MaintenancePlanner.Label(MaintenanceOperations.Reboot)), "pas de redémarrage");
            Assert.That(gestures, Does.Contain(MaintenancePlanner.Label(MaintenanceOperations.Evacuate)));
        });
    }

    [Test]
    public async Task SimulateCluster_WhenCalled_ShouldGiveOneLinePerServerAndStartNothing()
    {
        var dc = await SetUpAsync();
        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/cluster/simulate",
            new ClusterUpdateRequest { Action = ClusterMaintenanceAction.MoveOnly }, ApiFactory.Json);
        var simulation = (await response.Content.ReadFromJsonAsync<ApiResponse<ClusterSimulationDto>>(ApiFactory.Json))!.Data!;
        var preview = await GetAsync<ClusterUpdatePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/cluster/preview?action=MoveOnly");

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(simulation.Lines.Where(l => l.Node is not null).Select(l => l.Node), Is.EqualTo(preview.Nodes.Select(n => n.Node)));
            Assert.That(simulation.Lines[0].Node, Is.Null, "ligne du datacenter en tête");
            Assert.That(simulation.Summary, Is.Not.Empty);
            Assert.That(preview.ActiveJobId, Is.Null, "rien n'est lancé");
        });
    }

    // "Test without changing anything" gives the verdict of "Run": a destination storage for local disks not chosen blocks both.
    [Test]
    public async Task SimulateCluster_WhenArrivalStorageIsMissing_ShouldBlockLikeStart()
    {
        var dc = await SetUpAsync();
        var request = new ClusterUpdateRequest { UpdateMode = MaintenanceUpdateMode.Manual, Reboot = MaintenanceRebootMode.Always };
        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/cluster/simulate", request, ApiFactory.Json);
        var simulation = (await response.Content.ReadFromJsonAsync<ApiResponse<ClusterSimulationDto>>(ApiFactory.Json))!.Data!;
        var chosen = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/cluster/simulate",
            request with { ArrivalStorages = _CephEverywhere }, ApiFactory.Json);
        var passed = (await chosen.Content.ReadFromJsonAsync<ApiResponse<ClusterSimulationDto>>(ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(simulation.Status, Is.EqualTo(MaintenanceCheckStatus.Blocking));
            Assert.That(simulation.Summary, Does.Contain("stockage d'arrivée"));
            Assert.That(passed.Lines.Select(l => l.Reason), Has.None.Contains("stockage d'arrivée"), "stockages choisis : plus de refus");
        });
    }

    // "Confirm" on a node gives the verdict of "Run": destination storage for local disks not chosen or missing = blocked.
    [Test]
    public async Task Simulate_WhenArrivalStorageIsMissingOrUnknown_ShouldBlockLikeTheCluster()
    {
        // pve-node-01 hosts VM 100, whose disk is on a local storage.
        var dc = await SetUpAsync();
        async Task<ClusterSimulationDto> RunAsync(Dictionary<string, string> arrivals)
        {
            var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/pve-node-01/simulate",
                new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate, ArrivalStorages = arrivals }, ApiFactory.Json);
            return (await response.Content.ReadFromJsonAsync<ApiResponse<ClusterSimulationDto>>(ApiFactory.Json))!.Data!;
        }

        var none = await RunAsync([]);
        var unknown = await RunAsync(_CephArrival.ToDictionary(a => a.Key, _ => "zzz-nope", StringComparer.Ordinal));
        var chosen = await RunAsync(_CephArrival);

        Assert.Multiple(() =>
        {
            Assert.That(none.Status, Is.EqualTo(MaintenanceCheckStatus.Blocking));
            Assert.That(none.Summary, Does.Contain("stockage d'arrivée"));
            Assert.That(unknown.Status, Is.EqualTo(MaintenanceCheckStatus.Blocking));
            Assert.That(unknown.Lines.Select(l => l.Reason), Has.Some.Contain("zzz-nope"));
            Assert.That(chosen.Lines.Select(l => l.Reason), Has.None.Contain("stockage d'arrivée"), "stockages valides : plus de refus");
        });
    }

    // Speed: the servers are read again together; the lines still follow the chosen order.
    [Test]
    public async Task SimulateCluster_WhenAnOrderIsChosen_ShouldKeepItWhileReadingServersTogether()
    {
        var dc = await SetUpAsync();
        var preview = await GetAsync<ClusterUpdatePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/cluster/preview?action=MoveOnly");
        var order = preview.Nodes.Select(n => n.Node).Reverse().ToList();
        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/cluster/simulate",
            new ClusterUpdateRequest { Action = ClusterMaintenanceAction.MoveOnly, Order = order }, ApiFactory.Json);
        var simulation = (await response.Content.ReadFromJsonAsync<ApiResponse<ClusterSimulationDto>>(ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(order, Has.Count.GreaterThan(1));
            Assert.That(simulation.Lines.Where(l => l.Node is not null).Select(l => l.Node), Is.EqualTo(order));
        });
    }

    /// <summary>Stops the cluster update once its first server is marked in maintenance.</summary>
    private async Task CancelClusterAsync(string dcId, string jobId)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        NodeMaintenanceStatusDto? child = null;
        while (child is null && DateTime.UtcNow < deadline)
        {
            child = (await GetAsync<IReadOnlyList<NodeMaintenanceStatusDto>>($"/api/datacenters/{dcId}/maintenance")).FirstOrDefault(s => s.ActiveJobId is not null);
            if (child is null)
                await Task.Delay(200);
        }

        await _Client.PostAsync($"/api/jobs/{jobId}/cancel", null);
        await WaitAsync(jobId, j => j.IsFinished);
    }

    [Test]
    public async Task StartCluster_WhenTheSecondServerFails_ShouldStayOneJobGroupedByServerAndResumeWhereItStopped()
    {
        // Clock 20 times faster: the 2 min wait for the 2nd server, which is off, goes by in 6 s.
        var dc = await SetUpAsync(speed: 20);
        // Node return expected within 2 min at most: the 2nd server, which is off, makes its check fail.
        var saved = await _Client.PutAsJsonAsync($"/api/settings/{MaintenanceSettings.NodeReturnMinutes.Key}", new SettingUpdateRequest { Value = "2" });
        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var preview = await GetAsync<ClusterUpdatePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/cluster/preview");
        var order = preview.Nodes.Where(n => !n.UpToDate).Concat(preview.Nodes.Where(n => n.UpToDate)).Select(n => n.Node).ToList();
        var second = order[1];
        var start = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/cluster",
            new ClusterUpdateRequest { UpdateMode = MaintenanceUpdateMode.Manual, Order = order, ArrivalStorages = order.ToDictionary(n => n, _ => "ceph-vm", StringComparer.Ordinal) }, ApiFactory.Json);
        var job = (await start.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!.Data!;
        var update = MaintenancePlanner.Label(MaintenanceOperations.Update);

        // "By hand" update of the 2nd server: it is off before "Done", it does not come back, its check fails and the rest
        // waits for a decision.
        var failed = await DriveClusterAsync(job.Id, j => j.Phases.Any(p => p.AwaitingDecision), (j, step) =>
        {
            if (j.Phases[step.Phase] is { Group: { } group } phase && group == second && JobPhases.ShortLabel(phase) == update)
                _Factory.FakePveState.PowerOff(second);
        });
        var firstServer = JobPhases.Groups(failed)[0].Phases.Select(p => (p.Index, p.StartedAt)).ToList();
        await _Client.PostAsync($"/api/jobs/{job.Id}/cancel", null);
        var stopped = await WaitAsync(job.Id, j => j.IsFinished, seconds: 30);
        _Factory.FakePveState.PowerOn(second);

        var resume = await _Client.PostAsync($"/api/datacenters/{dc.Id}/maintenance/resume/{job.Id}", null);
        var body = await resume.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var done = await DriveClusterAsync(job.Id, j => j.IsFinished, (_, _) => { });
        var jobs = (await GetAsync<IReadOnlyList<JobDto>>("/api/jobs")).Where(j => j.DatacenterId == dc.Id && j.Tool == ToolIds.Maintenance).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(start.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(JobPhases.Groups(job).Select(g => g.Group), Is.EqualTo(order), "un groupe par serveur, dans l'ordre");
            Assert.That(JobPhases.AwaitingDecision(failed)?.Group, Is.EqualTo(second), "échec au 2e serveur");
            Assert.That(stopped.State, Is.EqualTo(JobState.Error));
            Assert.That(JobResume.CanResume(stopped), Is.True, Failures(stopped));
            Assert.That(body!.Success, Is.True, body.Error?.Message);
            Assert.That(done.State, Is.AnyOf(JobState.Ok, JobState.Warning), Failures(done));
            Assert.That(done.OperationNumber, Is.EqualTo(job.OperationNumber), "même n°");
            Assert.That(JobPhases.Groups(done)[0].Phases.Select(p => (p.Index, p.StartedAt)), Is.EqualTo(firstServer), "1er serveur pas refait");
            Assert.That(JobPhases.Groups(done)[1].Phases.Select(p => p.State), Has.None.EqualTo(JobState.Error), "2e serveur repris à son geste en échec");
            Assert.That(done.ResumedBy, Is.EqualTo(job.RequestedBy));
            Assert.That(jobs.Select(j => j.Id), Is.EqualTo(new[] { job.Id }), "un seul job, pas de « Maintenance de X » à part");
        });
    }

    [Test]
    public async Task StartCluster_WhenLocalDisksNeedAnArrivalStorage_ShouldRefuseWithoutItThenUseTheChosenOne()
    {
        var dc = await SetUpAsync(speed: 20);
        var preview = await GetAsync<ClusterUpdatePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/cluster/preview");
        var order = preview.Nodes.Where(n => !n.UpToDate).Concat(preview.Nodes.Where(n => n.UpToDate)).Select(n => n.Node).ToList();
        // Choices shown by the window: those of the plan recomputed for this order and "keep the moved VMs".
        var planned = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/cluster/plan",
            new ClusterUpdateRequest { UpdateMode = MaintenanceUpdateMode.Manual, Order = order, KeepMoved = true }, ApiFactory.Json);
        var choices = (await planned.Content.ReadFromJsonAsync<ApiResponse<ClusterPlanDto>>(ApiFactory.Json))!.Data!.ArrivalChoices;
        var guest = _Factory.FakePveState.Guest("pve-node-01", "qemu", 100);
        // The person chooses: a shared storage for each target node (never by default).
        var chosen = choices.ToDictionary(c => c.Node, c => c.Storages.First(s => s.Shared).Storage, StringComparer.Ordinal);
        var refused = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/cluster",
            new ClusterUpdateRequest { UpdateMode = MaintenanceUpdateMode.Manual, Order = order, KeepMoved = true }, ApiFactory.Json);
        var refusal = await refused.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var start = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/cluster",
            new ClusterUpdateRequest { UpdateMode = MaintenanceUpdateMode.Manual, Order = order, KeepMoved = true, ArrivalStorages = chosen }, ApiFactory.Json);
        var started = (await start.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(started.Data, Is.Not.Null, $"{started.Error?.Message} | choix : {string.Join("; ", choices.Select(c => $"{c.Node} [{string.Join(",", c.VmIds)}] {string.Join(",", c.Storages.Select(x => x.Storage))}"))}");
        var job = started.Data!;
        var done = await DriveClusterAsync(job.Id, j => j.IsFinished, (_, _) => { });

        Assert.Multiple(() =>
        {
            Assert.That(choices.SelectMany(c => c.VmIds), Does.Contain(100), "VM 100 sur zfs-fast : stockage d'arrivée à choisir");
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "sans choix : refus avant tout geste");
            Assert.That(refusal!.Error?.Message, Does.Contain(choices[0].Node));
            Assert.That(start.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(done.State, Is.AnyOf(JobState.Ok, JobState.Warning), Failures(done));
            Assert.That(guest.Config["scsi0"], Does.StartWith(chosen.Values.First() + ":"), "disque local recopié sur le stockage choisi");
        });
    }

    /// <summary>Drives the cluster maintenance until the condition: each manual action gets "Done" (after <paramref name="before" />).</summary>
    private async Task<JobDto> DriveClusterAsync(string id, Func<JobDto, bool> until, Action<JobDto, JobStepDto> before)
    {
        var deadline = DateTime.UtcNow.AddSeconds(600);
        var answered = new HashSet<int>();
        while (DateTime.UtcNow < deadline)
        {
            var job = await GetAsync<JobDto>($"/api/jobs/{id}");
            if (until(job))
                return job;
            Assert.That(job.IsFinished, Is.False, $"job fini avant : {Failures(job)}");
            foreach (var step in job.Steps.Where(s => s is { State: JobState.Waiting, Manual: not null } && !answered.Contains(s.Index)))
            {
                // A question (choice) is never a "Done" action: answering "done" without a choice would be refused ("Choix inconnu", flaky
                // under the load of the full suite); the test then fails, naming the question, the step and the subtasks.
                Assert.That(step.Manual!.Choices, Is.Empty, $"question inattendue : {step.Label} : {step.Manual.Instruction} ({string.Join(", ", step.Manual.Choices.Select(c => c.Id))}) ; "
                    + string.Join(" | ", job.Phases.Select(p => $"{p.Label}={p.State}")));
                before(job, step);
                await ResolveAsync(id, step.Index, JobManualResolution.Done);
                answered.Add(step.Index);
            }

            await Task.Delay(200);
        }

        var last = await GetAsync<JobDto>($"/api/jobs/{id}");
        Assert.Fail($"Le job {id} n'est pas arrivé à temps : " + string.Join(" | ", last.Phases.Select(p => $"{p.Label}={p.State}"))
                    + " ; étapes : " + string.Join(" | ", last.Steps.Where(s => s.State is not JobState.Ok).Select(s => $"{s.Label}={s.State} {s.Message}")));
        throw new InvalidOperationException("inaccessible");
    }

    [Test]
    public async Task Start_WhenAnotherNodeOfTheClusterIsInMaintenance_ShouldRefuseAuditAndKeepItsNodeOutOfTheTargets()
    {
        // A maintenance of pve-node-03 waits for HA maintenance (105 is under HA): only one node at a time per cluster.
        var dc = await SetUpAsync();
        var job = await StartAsync(dc.Id, new MaintenanceRequest { UpdateMode = MaintenanceUpdateMode.Manual });
        await WaitAsync(job.Id, j => j.Steps.Any(s => s.State == JobState.Waiting));

        var preview = await GetAsync<MaintenancePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/{ConsoleNode}/preview");
        var start = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/{ConsoleNode}", new MaintenanceRequest(), ApiFactory.Json);
        var refusal = await start.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var evacuation = await GetAsync<ToolPreviewDto>($"/api/datacenters/{dc.Id}/tools/{ToolIds.Evacuate}/preview?option=true&choice={ConsoleNode}");
        var audit = await AuditAsync($"action={AuditActions.RunTool}&datacenterId={dc.Id}");

        await _Client.PostAsync($"/api/jobs/{job.Id}/cancel", null);
        await WaitAsync(job.Id, j => j.IsFinished);
        var after = await GetAsync<MaintenancePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/{ConsoleNode}/preview");

        Assert.Multiple(() =>
        {
            Assert.That(preview.Checks.Single(c => c.Code == "concurrency").Status, Is.EqualTo(MaintenanceCheckStatus.Blocking), "l'aperçu le dit");
            Assert.That(preview.Blocked, Does.Contain(Node));
            Assert.That(start.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(refusal!.Error!.Message, Does.Contain(Node).And.Contain(ConsoleNode));
            Assert.That(audit.Items.Any(e => e is { EntityId: ConsoleNode, Success: false }), Is.True, "refus tracé dans l'audit");
            Assert.That(evacuation.Items.Where(i => i.Applicable), Is.Not.Empty);
            Assert.That(evacuation.Items.Where(i => i.Applicable).Select(i => i.Argument), Has.None.EqualTo(Node),
                "outil Évacuer : jamais vers le nœud en maintenance");
            Assert.That(after.Checks.Single(c => c.Code == "concurrency").Status, Is.EqualTo(MaintenanceCheckStatus.Ok), "maintenance interrompue : plus de refus");
        });
    }

    [Test]
    public async Task Preview_WhenANodeIsInHaMaintenance_ShouldNeverEvacuateToIt()
    {
        var dc = await SetUpAsync(o => o with { HaMaintenanceNodes = ["pve-node-01"] });

        var preview = await GetAsync<MaintenancePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/{Node}/preview");
        var evacuation = await GetAsync<ToolPreviewDto>($"/api/datacenters/{dc.Id}/tools/{ToolIds.Evacuate}/preview?option=true&choice={Node}");

        Assert.Multiple(() =>
        {
            Assert.That(preview.Guests.Where(g => g.Migratable).Select(g => g.Target), Is.All.EqualTo(ConsoleNode), "maintenance : la seule cible restante");
            Assert.That(evacuation.Items.Where(i => i.Applicable).Select(i => i.Argument), Is.All.EqualTo(ConsoleNode), "outil Évacuer");
            Assert.That(evacuation.Items.Where(i => i.Applicable), Is.Not.Empty);
        });
    }

    [Test]
    public async Task Start_WhenARunningGuestHasASnapshotOnALocalDisk_ShouldDeleteItOnRequestThenMoveTheDiskToSharedStorage()
    {
        // 100 runs on pve-node-01, disk on zfs-fast (storage specific to this node): a snapshot blocks its live migration.
        const string first = "pve-node-01";
        var dc = await SetUpAsync();
        var guest = _Factory.FakePveState.Guest(first, "qemu", 100);
        _Factory.FakePveState.CreateSnapshot(guest, "avant-maj", null, vmState: false);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        // Guest(…) makes the fake Proxmox tasks progress (Snapshots alone does not): the snapshot appears as soon as its task ends.
        while (_Factory.FakePveState.Snapshots(_Factory.FakePveState.Guest(first, "qemu", 100)).Count < 2 && DateTime.UtcNow < deadline)
            await Task.Delay(100);
        var query = $"/api/datacenters/{dc.Id}/maintenance/{first}/preview?operations={MaintenanceOperations.Evacuate}";

        var kept = (await GetAsync<MaintenancePreviewDto>(query)).Guests.Single(g => g.VmId == 100);
        var deleted = (await GetAsync<MaintenancePreviewDto>(query + "&deleteSnapshots=true")).Guests.Single(g => g.VmId == 100);
        var refused = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/guests/100/migrate", new MigrateRequest { TargetNode = "pve-node-02" });
        var job = await StartAsync(dc.Id, new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate, DeleteSnapshots = true, ArrivalStorages = _CephArrival }, first);
        var done = await DriveAsync(job.Id, _ => JobManualResolution.Done);

        Assert.Multiple(() =>
        {
            Assert.That(kept.Migratable, Is.False, "snapshot gardé : la VM reste");
            Assert.That(kept.Snapshots, Is.EqualTo(new[] { "avant-maj" }));
            Assert.That(deleted.Migratable, Is.True, "snapshot supprimé : la VM part");
            Assert.That(deleted.Reason, Does.Contain("avant-maj"));
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "migration seule : refus clair avant Proxmox");
            Assert.That(done.State, Is.Not.EqualTo(JobState.Error), Failures(done));
            Assert.That(done.Steps.Where(s => s.State == JobState.Error), Is.Empty, Failures(done));
            Assert.That(_Factory.FakePveState.Snapshots(guest).Select(s => s["name"]), Is.EqualTo(new[] { "current" }), "snapshot supprimé");
            Assert.That(guest.Node, Is.Not.EqualTo(first), "VM partie");
            Assert.That(guest.Config["scsi0"], Does.StartWith("ceph-"), "disque local recopié sur un stockage partagé");
        });
    }

    [Test]
    public async Task Start_WhenTheMoveWouldBeRefusedAfterwards_ShouldNotDeleteTheSnapshotThatBlocksIt()
    {
        // The token lacks the right to choose an arrival storage: the migration would fail once the snapshot is lost.
        const string first = "pve-node-01";
        var dc = await SetUpAsync();
        var guest = _Factory.FakePveState.Guest(first, "qemu", 100);
        guest.Snapshots.Add(new FakeSnapshot("avant-maj", null, 0, false, null));
        _Factory.FakePveState.DeniedNow.Add("VM.Config.Disk");
        var job = await StartAsync(dc.Id, new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate, DeleteSnapshots = true, ArrivalStorages = _CephArrival }, first);
        var asked = new List<JobManualActionDto>();
        var done = await DriveAsync(job.Id, step =>
        {
            asked.Add(step.Manual!);
            return JobManualResolution.Done;
        }, MaintenanceStuckRules.Ignore);

        Assert.Multiple(() =>
        {
            Assert.That(guest.Snapshots.Select(s => s.Name), Is.EqualTo(new[] { "avant-maj" }), "snapshot gardé");
            Assert.That(guest.Node, Is.EqualTo(first));
            Assert.That(Failures(done), Does.Contain("VM.Config.Disk sur /vms/100"), "l'étape dit quel droit manque");
            Assert.That(asked, Has.Count.EqualTo(1), "sans ce droit, elle ne part pas : la question");
            Assert.That(asked[0].Instruction, Does.Contain("VM.Config.Disk"), "avec la vraie raison");
            Assert.That(asked[0].Choices.Select(x => x.Id), Does.Not.Contain(MaintenanceBlockerRules.DeleteSnapshots), "une suppression refusée n'est pas proposée");
        });
    }

    /// <summary>Cluster maintenance: Ceph chosen as destination storage on each node.</summary>
    private static readonly Dictionary<string, string> _CephEverywhere = new(StringComparer.Ordinal)
    {
        ["pve-node-01"] = "ceph-vm", ["pve-node-02"] = "ceph-vm", ["pve-node-03"] = "ceph-vm", ["pve-node-04"] = "ceph-vm"
    };

    /// <summary>Destination storage for local disks chosen by the person: Ceph on each other node.</summary>
    private static readonly Dictionary<string, string> _CephArrival = new(StringComparer.Ordinal)
    {
        ["pve-node-02"] = "ceph-vm", ["pve-node-03"] = "ceph-vm", ["pve-node-04"] = "ceph-vm"
    };

    [Test]
    public async Task Return_WhenALocalDiskWasEvacuatedToSharedStorage_ShouldShowItInThePlanAndSendItBackToItsStorage()
    {
        // 100 on pve-node-01, disk scsi0 on zfs-fast (local): the evacuation copies it to Ceph, "Bring back" sends it back to zfs-fast.
        const string first = "pve-node-01";
        var dc = await SetUpAsync();
        var guest = _Factory.FakePveState.Guest(first, "qemu", 100);
        var evacuated = await DriveAsync((await StartAsync(dc.Id, new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate, ArrivalStorages = _CephArrival }, first)).Id,
            _ => JobManualResolution.Done);
        Assert.That(guest.Config["scsi0"], Does.StartWith("ceph-"), Failures(evacuated));
        var shared = guest.Config["scsi0"][..guest.Config["scsi0"].IndexOf(':', StringComparison.Ordinal)];

        var preview = await GetAsync<MaintenancePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/{first}/preview?operations={MaintenanceOperations.Return}");
        var done = await DriveAsync((await StartAsync(dc.Id, new MaintenanceRequest { Operations = MaintenanceOperations.Return }, first)).Id,
            _ => JobManualResolution.Done);
        var step = done.Steps.Single(s => s.Label.Contains("scsi0", StringComparison.Ordinal));

        Assert.Multiple(() =>
        {
            Assert.That(preview.PendingReturn.Single(r => r.VmId == 100).Disks,
                Is.EqualTo(new[] { new EvacuatedDiskPlan("scsi0", shared, "zfs-fast", EvacuatedDiskVerdict.Move) }), "plan : disque scsi0 : Ceph → zfs-fast");
            Assert.That(done.State, Is.Not.EqualTo(JobState.Error), Failures(done));
            Assert.That(step.State, Is.EqualTo(JobState.Ok), Failures(done));
            Assert.That(guest.Node, Is.EqualTo(first), "VM revenue");
            Assert.That(guest.Config["scsi0"], Does.StartWith("zfs-fast:"), "disque renvoyé sur son stockage d'origine");
        });
    }

    [Test]
    public async Task Return_WhenHaMovesAGuestAgainAfterItsReturn_ShouldBringItBackOnceAndCountItBack()
    {
        // 101 (under HA) comes back, then the HA manager moves it; the check (at closing) brings it back once: everything is back.
        var dc = await SetUpAsync(o => o with { HaRules = true });
        var home = (await GuestsAsync(dc.Id)).Single(g => g.VmId == 101).Node;
        var guest = _Factory.FakePveState.Guest(home, "qemu", 101);
        var evacuated = await DriveAsync((await StartAsync(dc.Id, new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate }, home)).Id, _ => JobManualResolution.Done);
        Assert.That(guest.Node, Is.Not.EqualTo(home), Failures(evacuated));
        _Factory.FakePveState.ArmHaBounce("vm:101");

        var done = await DriveAsync((await StartAsync(dc.Id, new MaintenanceRequest { Operations = MaintenanceOperations.Return }, home)).Id, _ => JobManualResolution.Done);
        var check = done.Steps.Single(s => s.Label == Messages.Maintenance_Step_ReturnCheck);

        Assert.Multiple(() =>
        {
            Assert.That(check.State, Is.EqualTo(JobState.Ok), Failures(done));
            Assert.That(check.Message, Does.Not.Contain("Manquantes"), check.Message);
            Assert.That(guest.Node, Is.EqualTo(home), "ramenée une seconde fois");
        });
    }

    [Test]
    public async Task Return_WhenAStrictHaRuleKeepsAGuestElsewhere_ShouldNameTheRuleAndItsNodeWithALinkToTheRules()
    {
        // Strict PVE 9 rule set after the evacuation: 101 cannot come back; the check names the rule and its node, without looping.
        var dc = await SetUpAsync(o => o with { HaRules = true, HaFailback = true });
        var home = (await GuestsAsync(dc.Id)).Single(g => g.VmId == 101).Node;
        var guest = _Factory.FakePveState.Guest(home, "qemu", 101);
        var evacuated = await DriveAsync((await StartAsync(dc.Id, new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate }, home)).Id, _ => JobManualResolution.Done);
        var away = guest.Node;
        Assert.That(away, Is.Not.EqualTo(home), Failures(evacuated));
        _Factory.FakePveState.SetHaRule("garde-101", new Dictionary<string, string> { ["type"] = "node-affinity", ["nodes"] = $"{away}:2", ["resources"] = "vm:101", ["strict"] = "1" }, true);

        var done = await DriveAsync((await StartAsync(dc.Id, new MaintenanceRequest { Operations = MaintenanceOperations.Return }, home)).Id, _ => JobManualResolution.Done);
        var check = done.Steps.Single(s => s.Label == Messages.Maintenance_Step_ReturnCheck);

        Assert.Multiple(() =>
        {
            Assert.That(check.State, Is.EqualTo(JobState.Warning), Failures(done));
            Assert.That(check.Message, Does.Contain("garde-101").And.Contain(away), check.Message);
            Assert.That(check.Link?.Url, Does.EndWith("?tab=ha"));
            Assert.That(guest.Node, Is.EqualTo(away), "laissée où la règle la veut");
        });
    }

    [Test]
    public async Task Evacuate_WhenTheHaSendsAGuestBackToItsNodeAfterItsMigration_ShouldEndTheStepAtOnceNamingTheRule()
    {
        // Non-strict PVE 9 rule that prefers 101's node, automatic failback active: migration succeeds, then HA
        // sends it back home. The step concludes right away with a warning (migration done, VM taken back, rule named), not after 1 h.
        var dc = await SetUpAsync(o => o with { HaRules = true, HaFailback = true });
        var home = (await GuestsAsync(dc.Id)).Single(g => g.VmId == 101).Node;
        var guest = _Factory.FakePveState.Guest(home, "qemu", 101);
        _Factory.FakePveState.SetHaRule("prefere-maison", new Dictionary<string, string> { ["type"] = "node-affinity", ["nodes"] = $"{home}:2", ["resources"] = "vm:101" }, true);

        var done = await DriveAsync((await StartAsync(dc.Id, new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate }, home)).Id, _ => JobManualResolution.Done);
        var step = done.Steps.Single(s => s.Label.Contains("(101)", StringComparison.Ordinal) && s.Message?.Contains("HA", StringComparison.Ordinal) == true);

        Assert.Multiple(() =>
        {
            Assert.That(step.State, Is.EqualTo(JobState.Warning), Failures(done));
            Assert.That(step.Message, Does.Contain("faite").And.Contain(home).And.Contain("prefere-maison"), step.Message);
            Assert.That(guest.Node, Is.EqualTo(home), "renvoyée par la HA");
        });
    }

    [Test]
    public async Task Return_WhenTheOriginalStorageOfAnEvacuatedDiskIsGone_ShouldSayItAndLeaveTheDiskWithoutFailing()
    {
        // zfs-fast removed from pve-node-01 after the evacuation: the VM comes back, its disk stays on Ceph, the plan and the step say so.
        const string first = "pve-node-01";
        var dc = await SetUpAsync();
        var guest = _Factory.FakePveState.Guest(first, "qemu", 100);
        var evacuated = await DriveAsync((await StartAsync(dc.Id, new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate, ArrivalStorages = _CephArrival }, first)).Id,
            _ => JobManualResolution.Done);
        Assert.That(guest.Config["scsi0"], Does.StartWith("ceph-"), Failures(evacuated));
        _Factory.FakePveState.UpdateStorage("zfs-fast", "pve-node-02");

        var preview = await GetAsync<MaintenancePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/{first}/preview?operations={MaintenanceOperations.Return}");
        var done = await DriveAsync((await StartAsync(dc.Id, new MaintenanceRequest { Operations = MaintenanceOperations.Return }, first)).Id,
            _ => JobManualResolution.Done);
        var step = done.Steps.Single(s => s.Label.Contains("scsi0", StringComparison.Ordinal));
        var plan = preview.PendingReturn.Single(r => r.VmId == 100).Disks.Single();

        Assert.Multiple(() =>
        {
            Assert.That(plan.Verdict, Is.EqualTo(EvacuatedDiskVerdict.Leave));
            Assert.That(plan.Reason, Does.Contain("zfs-fast").And.Contain(first));
            Assert.That(done.State, Is.Not.EqualTo(JobState.Error), Failures(done));
            Assert.That(step.State, Is.EqualTo(JobState.Warning), Failures(done));
            Assert.That(step.Message, Does.Contain("zfs-fast"));
            Assert.That(guest.Node, Is.EqualTo(first), "VM revenue");
            Assert.That(guest.Config["scsi0"], Does.StartWith("ceph-"), "disque laissé sur le stockage partagé");
        });
    }

    [Test]
    public async Task Migration_WhenTheTargetIsInHaMaintenance_ShouldShowItAndRefuseIt()
    {
        var dc = await SetUpAsync(o => o with { HaMaintenanceNodes = ["pve-node-01"] });

        var overview = await GetAsync<DatacenterOverviewDto>($"/api/datacenters/{dc.Id}/overview");
        var plan = await GetAsync<MigrationPlanDto>($"/api/datacenters/{dc.Id}/guests/101/migration-plan");
        var refused = plan.Candidates.Single(c => c.Node == "pve-node-01");
        var migrate = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/guests/101/migrate", new MigrateRequest { TargetNode = "pve-node-01" });

        Assert.Multiple(() =>
        {
            Assert.That(overview.Nodes.Single(n => n.Name == "pve-node-01").Maintenance, Is.EqualTo("en maintenance HA"), "pastille");
            Assert.That(overview.Nodes.Where(n => n.Name != "pve-node-01").Select(n => n.Maintenance), Is.All.Null);
            Assert.That(refused.Allowed, Is.False);
            Assert.That(refused.Reasons, Does.Contain("en maintenance HA"));
            Assert.That(migrate.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "refus de l'API même si on l'envoie");
        });
    }

    [Test]
    public async Task Start_WhenCephDegradesThenRecoversBeforeTheReboot_ShouldWaitThenRebootOnItsOwn()
    {
        var dc = await SetUpAsync();
        await SetGuardAsync(maxWaitSeconds: 120);
        var job = await StartRebootAsync(dc.Id);

        // Checks passed (healthy Ceph): an OSD of another node goes down during the evacuation, then comes back.
        await WaitAsync(job.Id, j => j.Phases.Count > 1 && j.Phases[1].State == JobState.Running);
        _Factory.FakePveState.SetCephIncident(FakeCephIncident.OneOsdDown);
        var waiting = await WaitAsync(job.Id, j => Guard(j)?.Watch is not null, seconds: 120);
        _Factory.FakePveState.SetCephIncident(FakeCephIncident.Recovering);
        var better = await WaitAsync(job.Id, j => Guard(j)?.Watch?.Trend == WatchTrend.Better);
        _Factory.FakePveState.SetCephIncident();
        var done = await DriveAsync(job.Id, resolve: _ => null);

        var guard = Guard(done)!;
        var reboots = await AuditAsync($"action={AuditActions.NodeReboot}&datacenterId={dc.Id}");
        var notified = await NotificationsAsync();
        Assert.Multiple(() =>
        {
            Assert.That(waiting.State, Is.EqualTo(JobState.Running), "une attente n'est pas une action manuelle");
            Assert.That(Guard(waiting)!.State, Is.EqualTo(JobState.Running));
            Assert.That(Guard(waiting)!.Watch!.Measure, Does.Contain("hors service 1"), "dernière mesure");
            Assert.That(Guard(waiting)!.Watch!.Deadline, Is.GreaterThan(Guard(waiting)!.Watch!.MeasuredAt), "échéance");
            Assert.That(Guard(better)!.Watch!.Worsened, Is.Zero);
            Assert.That(guard.State, Is.AnyOf(JobState.Ok, JobState.Warning), Failures(done));
            Assert.That(guard.Message, Does.StartWith("Conditions réunies après"));
            Assert.That(guard.Watch, Is.Null, "attente terminée");
            Assert.That(done.Phases.Any(p => p.ContinuedBy is not null), Is.False, "aucune décision demandée");
            Assert.That(done.Steps.Where(s => s.State == JobState.Error), Is.Empty, Failures(done));
            Assert.That(reboots.Items, Has.Count.EqualTo(1), "redémarré une fois Ceph rétabli");
            Assert.That(notified, Is.Empty, "personne à prévenir");
        });
    }

    [Test]
    public async Task Start_WhenCephWorsensTwiceBeforeTheReboot_ShouldNotifyThenSuspendAndNeverReboot()
    {
        var dc = await SetUpAsync();
        await SetGuardAsync(maxWaitSeconds: 120);
        var job = await StartRebootAsync(dc.Id);

        await WaitAsync(job.Id, j => j.Phases.Count > 1 && j.Phases[1].State == JobState.Running);
        _Factory.FakePveState.SetCephIncident(FakeCephIncident.OneOsdDown);
        await WaitAsync(job.Id, j => Guard(j)?.Watch is not null, seconds: 120);
        _Factory.FakePveState.SetCephIncident(FakeCephIncident.TwoOsdsDown);
        var once = await WaitAsync(job.Id, j => Guard(j)?.Watch?.Worsened == 1);
        _Factory.FakePveState.SetCephIncident(FakeCephIncident.HostLost);
        var suspended = await WaitAsync(job.Id, j => j.Phases.Any(p => p.AwaitingDecision));
        var notified = await NotificationsAsync();
        var reboots = await AuditAsync($"action={AuditActions.NodeReboot}&datacenterId={dc.Id}");
        await _Client.PostAsync($"/api/jobs/{job.Id}/cancel", null);
        var done = await WaitAsync(job.Id, j => j.IsFinished);

        var guard = Guard(suspended)!;
        Assert.Multiple(() =>
        {
            Assert.That(Guard(once)!.Watch!.Trend, Is.EqualTo(WatchTrend.Worse));
            Assert.That(suspended.State, Is.EqualTo(JobState.Waiting), "suite suspendue, en attente d'une décision");
            Assert.That(suspended.Phases.Single(p => p.AwaitingDecision).Label, Is.EqualTo(Messages.Maintenance_Op_Reboot));
            Assert.That(guard.State, Is.EqualTo(JobState.Error));
            Assert.That(guard.Message, Does.StartWith("Ça empire (aggravations : 2"), guard.Message);
            Assert.That(guard.Message, Does.Contain($"{Messages.GuardWatch_Part_OsdDown} : 1 → 2").And.Contain($"{Messages.GuardWatch_Part_OsdDown} : 2 → 4"),
                "ce qui empire, avec les chiffres");
            Assert.That(guard.Watch, Is.Null);
            Assert.That(notified.Select(n => n.Channel), Is.EquivalentTo(new[] { NotificationChannel.Email, NotificationChannel.Teams, NotificationChannel.Email }),
                "administrateurs (mail et Teams) et demandeur");
            Assert.That(notified.Select(n => n.Subject), Is.All.Contains(Messages.Maintenance_Guard_Reason_Worsened));
            Assert.That(notified.Select(n => n.Body), Is.All.Contains($"{Messages.GuardWatch_Part_OsdDown} : 2 → 4"));
            Assert.That(notified.Select(n => n.Link), Is.All.EqualTo($"/jobs/{job.Id}"));
            Assert.That(notified.Select(n => n.Recipient), Has.Some.EqualTo("tester@example.com"));
            Assert.That(reboots.Items, Is.Empty, "jamais de redémarrage");
            Assert.That(done.Steps.Single(s => s.Label == string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Step_Reboot, Node)).State,
                Is.Not.EqualTo(JobState.Ok));
        });
    }

    [Test]
    public async Task Start_WhenCephDoesNotRecoverInTime_ShouldNotifyThenSuspendAndNeverReboot()
    {
        var dc = await SetUpAsync();
        await SetGuardAsync(maxWaitSeconds: 3);
        var job = await StartRebootAsync(dc.Id);

        await WaitAsync(job.Id, j => j.Phases.Count > 1 && j.Phases[1].State == JobState.Running);
        _Factory.FakePveState.SetCephIncident(FakeCephIncident.OneOsdDown);
        var suspended = await WaitAsync(job.Id, j => j.Phases.Any(p => p.AwaitingDecision), seconds: 120);
        var notified = await NotificationsAsync();
        var reboots = await AuditAsync($"action={AuditActions.NodeReboot}&datacenterId={dc.Id}");
        await _Client.PostAsync($"/api/jobs/{job.Id}/cancel", null);
        var done = await WaitAsync(job.Id, j => j.IsFinished);

        var guard = Guard(suspended)!;
        Assert.Multiple(() =>
        {
            Assert.That(suspended.Phases.Single(p => p.AwaitingDecision).Label, Is.EqualTo(Messages.Maintenance_Op_Reboot), "suite suspendue");
            Assert.That(guard.State, Is.EqualTo(JobState.Error));
            Assert.That(guard.Message, Does.StartWith("Pas de retour à la normale après").And.Contain("OSD"), guard.Message);
            Assert.That(notified, Has.Count.EqualTo(3), "administrateurs (mail et Teams) et demandeur");
            Assert.That(notified.Select(n => n.Subject), Is.All.Contains(Messages.Maintenance_Guard_Reason_TimedOut));
            Assert.That(reboots.Items, Is.Empty, "jamais de redémarrage");
            Assert.That(done.State, Is.EqualTo(JobState.Error));
        });
    }

    [Test]
    public async Task Start_WhenTheHoldOfTheQuorumCannotBeChecked_ShouldSuspendAndNeverReboot()
    {
        var dc = await SetUpAsync();
        await SetGuardAsync(maxWaitSeconds: 3);
        var job = await StartRebootAsync(dc.Id);

        await WaitAsync(job.Id, j => j.Phases.Count > 1 && j.Phases[1].State == JobState.Running);
        _Factory.FakePveState.UnreadablePath = "/cluster/config/qdevice";
        var suspended = await WaitAsync(job.Id, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision), seconds: 120);
        var reboots = await AuditAsync($"action={AuditActions.NodeReboot}&datacenterId={dc.Id}");
        _Factory.FakePveState.UnreadablePath = null;
        await _Client.PostAsync($"/api/jobs/{job.Id}/cancel", null);
        await WaitAsync(job.Id, j => j.IsFinished);

        Assert.Multiple(() =>
        {
            Assert.That(suspended.Phases.Single(p => p.AwaitingDecision).Label, Is.EqualTo(Messages.Maintenance_Op_Reboot));
            Assert.That(Guard(suspended)!.State, Is.EqualTo(JobState.Error));
            Assert.That(Guard(suspended)!.Message, Does.Contain("QDevice"));
            Assert.That(reboots.Items, Is.Empty);
        });
    }

    [Test]
    public async Task Start_WhenTheJobIsInterruptedDuringTheGuardWait_ShouldStopWaitingAtOnce()
    {
        var dc = await SetUpAsync();
        await SetGuardAsync(maxWaitSeconds: 600);
        var job = await StartRebootAsync(dc.Id);

        await WaitAsync(job.Id, j => j.Phases.Count > 1 && j.Phases[1].State == JobState.Running);
        _Factory.FakePveState.SetCephIncident(FakeCephIncident.OneOsdDown);
        await WaitAsync(job.Id, j => Guard(j)?.Watch is not null, seconds: 120);
        var cancel = await _Client.PostAsync($"/api/jobs/{job.Id}/cancel", null);
        var done = await WaitAsync(job.Id, j => j.IsFinished, seconds: 15);

        Assert.Multiple(() =>
        {
            Assert.That(cancel.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(done.State, Is.EqualTo(JobState.Cancelled));
            Assert.That(Guard(done)!.Message, Is.EqualTo(Messages.SousTaches_WaitInterrupted));
        });
    }

    [Test]
    public async Task Reboot_WhenCephRefusesToStopTheNodeOsds_ShouldWaitThenAskAndNeverReboot()
    {
        // Ceph refuses to stop any OSD ("ok-to-stop") while it is healthy: only its answer holds back the reboot.
        var dc = await SetUpAsync(o => o with { CephNotOkToStop = [.. Enumerable.Range(0, 64).Select(id => $"osd.{id}")] });
        // Ceph is queried through the maintenance SSH key: without it, the answer is "not read" and nothing changes (the other tests of the class).
        await _Factory.JoinNodesAsync(_Client, dc.Id);
        await SetGuardAsync(maxWaitSeconds: 3);
        // At the launch checks, the line "Ceph: safe to stop" already refuses, with Ceph's sentence.
        var refused = await StartRefusedAsync(dc.Id, new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Reboot, Reboot = MaintenanceRebootMode.Always });
        // Setting off: nothing is asked of Ceph, the job starts as without this setting; turned back on before the guard: it asks, waits, then warns.
        await SetSettingAsync(MaintenanceCephStopSettings.AskCeph.Key, "false");
        var job = await StartRebootAsync(dc.Id);
        await WaitAsync(job.Id, j => j.Phases.Count > 1 && j.Phases[1].State == JobState.Running);
        await SetSettingAsync(MaintenanceCephStopSettings.AskCeph.Key, "true");
        var suspended = await WaitAsync(job.Id, j => j.Phases.Any(p => p.AwaitingDecision), seconds: 120);
        var reboots = await AuditAsync($"action={AuditActions.NodeReboot}&datacenterId={dc.Id}");
        await _Client.PostAsync($"/api/jobs/{job.Id}/cancel", null);
        var done = await WaitAsync(job.Id, j => j.IsFinished);

        var guard = Guard(suspended)!;
        var mds = suspended.Steps.SingleOrDefault(s => s.Label == string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Mds_Step, Node));
        Assert.Multiple(() =>
        {
            Assert.That(refused, Does.Contain("Ceph refuse l'arrêt de ces OSD"), "dit avant de lancer");
            Assert.That(suspended.Phases.Single(p => p.AwaitingDecision).Label, Is.EqualTo(Messages.Maintenance_Op_Reboot), "suite suspendue");
            Assert.That(guard.State, Is.EqualTo(JobState.Error));
            Assert.That(guard.Message, Does.StartWith("Pas de retour à la normale après").And.Contain("Ceph refuse l'arrêt de ces OSD"), guard.Message);
            Assert.That(mds?.State, Is.Not.AnyOf(JobState.Ok, JobState.Warning, JobState.Running), "le MDS n'est jamais touché avant la garde");
            Assert.That(reboots.Items, Is.Empty, "jamais de redémarrage");
            Assert.That(done.Steps.Single(s => s.Label == string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Step_Reboot, Node)).State,
                Is.Not.EqualTo(JobState.Ok));
        });
    }

    [Test]
    public async Task Reboot_WhenTheNodeHoldsTheActiveMds_ShouldAskCephThenHandTheMdsOverBeforeRebooting()
    {
        var dc = await SetUpAsync();
        await _Factory.JoinNodesAsync(_Client, dc.Id);
        // CephFS created with two MDS: the active one on the node (the first one created takes it), a standby on another node.
        var created = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/filesystems", new CephFsCreateRequest { Name = "cephfs", MdsNodes = [Node, ConsoleNode] }, ApiFactory.Json);
        var creation = (await created.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(creation.Success, Is.True, creation.Error?.Message);
        await WaitAsync(creation.Data!.Id, j => j.IsFinished, seconds: 120);
        var fake = _Factory.FakePveState;
        Assert.That(fake.CephMdsList(Node).Single(m => (string?)m["host"] == Node)["state"], Is.EqualTo("up:active"), "MDS actif sur le nœud avant la maintenance");

        var job = await StartRebootAsync(dc.Id);
        var done = await DriveAsync(job.Id, resolve: _ => null);
        var audit = await AuditAsync($"action={AuditActions.CephDaemonsRestart}&datacenterId={dc.Id}");

        var labels = done.Steps.Select(s => s.Label).ToList();
        var mds = done.Steps.Single(s => s.Label == string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Mds_Step, Node));
        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.AnyOf(JobState.Ok, JobState.Warning), Failures(done));
            Assert.That(Guard(done)!.Message, Does.EndWith(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_CephStop_Ok, Node)), "Ceph a dit oui");
            Assert.That(mds.State, Is.EqualTo(JobState.Ok), mds.Message);
            Assert.That(mds.Message, Does.Contain(Node).And.Contain(Messages.Maintenance_Mds_Standby));
            Assert.That(labels.IndexOf(mds.Label), Is.GreaterThan(labels.IndexOf(Guard(done)!.Label))
                .And.LessThan(labels.IndexOf(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Step_Reboot, Node))), "après la garde, avant le redémarrage");
            Assert.That(fake.CephMdsList(ConsoleNode).Single(m => (string?)m["host"] == ConsoleNode)["state"], Is.EqualTo("up:active"), "le secours a pris la main");
            Assert.That(audit.Items.Count(a => a.Success), Is.EqualTo(1), "bascule auditée (3213)");
        });
    }

    private async Task SetSettingAsync(string key, string value)
    {
        var saved = await _Client.PutAsJsonAsync($"/api/settings/{key}", new SettingUpdateRequest { Value = value });
        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK), key);
    }

    [Test]
    public async Task Status_AfterAnEvacuation_ShouldCountTheGuestsWaitingForTheirReturn()
    {
        var dc = await SetUpAsync();

        var job = await StartAsync(dc.Id, new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate });
        var done = await DriveAsync(job.Id, resolve: _ => null);
        var status = (await GetAsync<IReadOnlyList<NodeMaintenanceStatusDto>>($"/api/datacenters/{dc.Id}/maintenance")).Single(s => s.Node == Node);
        var evacuated = done.Steps.Count(s => s.Upid is not null && s.State == JobState.Ok);

        Assert.Multiple(() =>
        {
            Assert.That(evacuated, Is.GreaterThan(0), Failures(done));
            Assert.That(status.PendingReturn, Is.EqualTo(evacuated));
            Assert.That(status.EvacuatedBy, Is.EqualTo("tester@example.com"));
            Assert.That(status.ActiveJobId, Is.Null, "maintenance terminée");
        });
    }

    [Test]
    public async Task DismissReturn_AfterAnEvacuation_ShouldLeaveTheGuestsWhereTheyAreAndAuditIt()
    {
        // "Bring back" banner of the host page, "Ignore": nothing left to bring back, nothing written to Proxmox, noted in the journal.
        var dc = await SetUpAsync();
        var job = await StartAsync(dc.Id, new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate });
        var done = await DriveAsync(job.Id, resolve: _ => null);
        var evacuated = done.Steps.Count(s => s.Upid is not null && s.State == JobState.Ok);

        var response = await _Client.PostAsync($"/api/datacenters/{dc.Id}/maintenance/{Node}/dismiss-return", null);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<int>>(ApiFactory.Json);
        var status = (await GetAsync<IReadOnlyList<NodeMaintenanceStatusDto>>($"/api/datacenters/{dc.Id}/maintenance")).Single(s => s.Node == Node);
        var audit = await AuditAsync($"action={AuditActions.ReturnDismiss}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(evacuated, Is.GreaterThan(0), Failures(done));
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body!.Data, Is.EqualTo(evacuated));
            Assert.That(status.PendingReturn, Is.Zero);
            Assert.That(audit.Items, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task ReturnTool_WhenEverythingIsAlreadyBack_ShouldEndOkSayingThereIsNothingToReturn()
    {
        // Preview displayed with a VM to bring back, which has come back since (another tab, HA): the launch says so, without an error.
        var dc = await SetUpAsync();

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/tools/{ToolIds.ReturnGuests}/apply",
            new ToolApplyRequest { Choice = Node, Items = [new ToolTarget { VmId = 102 }] });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        var done = await WaitAsync(body.Data!.Id, j => j.IsFinished);

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.EqualTo(JobState.Ok));
            Assert.That(done.Steps.Single().Message, Does.Contain(Node));
        });
    }

    [Test]
    public async Task Tasks_OfAJob_ShouldKnowTheirJobAndTheOriginShouldBeKeptInTheDatabase()
    {
        var dc = await SetUpAsync();
        var plan = await GetAsync<ToolPreviewDto>($"/api/datacenters/{dc.Id}/tools/{ToolIds.Evacuate}/preview?option=false&choice={Node}");
        var item = plan.Items.First(i => i.Applicable);

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/tools/{ToolIds.Evacuate}/apply",
            new ToolApplyRequest { Choice = Node, Items = [new ToolTarget { VmId = item.VmId }] });
        var started = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!.Data!;
        var done = await WaitAsync(started.Id, j => j.IsFinished);
        var upid = done.Steps.Single(s => s.Upid is not null).Upid!;
        var tracked = await GetAsync<IReadOnlyList<TaskDto>>("/api/tasks/tracked");
        var recent = await GetAsync<IReadOnlyList<TaskDto>>($"/api/tasks?datacenterId={dc.Id}");
        var guestTasks = await GetAsync<IReadOnlyList<TaskDto>>($"/api/datacenters/{dc.Id}/guests/{item.VmId}/tasks");
        var stored = await _Api.Services.GetRequiredService<IJobRepository>().GetAsync(started.Id, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(tracked.Where(t => t.Upid == upid).Select(t => t.JobId), Is.All.EqualTo(started.Id), "bandeau des tâches");
            Assert.That(recent.Single(t => t.Upid == upid).JobTitle, Is.EqualTo(started.Title), "page Tâches");
            Assert.That(guestTasks.Single(t => t.Upid == upid).JobId, Is.EqualTo(started.Id), "onglet Tâches de la VM");
            Assert.That(stored!.Origin, Is.EqualTo($"/tools?dc={dc.Id}&tool={ToolIds.Evacuate}&choice={Node}"), "origine gardée en base");
            Assert.That(done.Steps[^1].Label, Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_EvacuationCheck_Label, Node)),
                "bilan de l'évacuation");
            Assert.That(done.Steps[^1].Message, Does.Contain("non retenue"), "les VM laissées volontairement sont dites");
            Assert.That(done.State, Is.EqualTo(JobState.Ok), "sans avertissement : la VM retenue est partie");
        });
    }

    [Test]
    public async Task JobActions_WhenNothingIsWaiting_ShouldRefuseClearly()
    {
        var dc = await SetUpAsync();
        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/tools/{ToolIds.Onboot}/apply",
            new ToolApplyRequest { Items = [new ToolTarget { VmId = 105 }] });
        var started = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!.Data!;
        await WaitAsync(started.Id, j => j.IsFinished);

        var manual = await _Client.PostAsJsonAsync($"/api/jobs/{started.Id}/steps/0/manual", new JobManualRequest());
        var decision = await _Client.PostAsync($"/api/jobs/{started.Id}/continue", null);
        var output = await _Client.GetAsync($"/api/jobs/{started.Id}/steps/42/output");
        var unknown = await _Client.PostAsync("/api/jobs/inconnu/continue", null);

        Assert.Multiple(() =>
        {
            Assert.That(manual.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(decision.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(output.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        });
    }

    [Test]
    public async Task Maintenance_WhenHaMaintenanceSetOnCluster_ShouldDetectEntryAndExitWithoutDone()
    {
        // 105 is under HA on pve-node-03: the guided command waits, the application observes the entry then the exit on its own.
        var dc = await SetUpAsync();

        var job = await StartAsync(dc.Id, new MaintenanceRequest { Operations = MaintenanceOperations.HaMaintenance });
        var enabling = await WaitAsync(job.Id, j => j.Steps.Any(s => s is { State: JobState.Waiting, Manual.Command: var c } && c!.Contains("enable", StringComparison.Ordinal)));
        _Factory.FakePveState.SetHaMaintenance(Node, true);
        var disabling = await WaitAsync(job.Id, j => j.Steps.Any(s => s is { State: JobState.Waiting, Manual.Command: var c } && c!.Contains("disable", StringComparison.Ordinal)));
        _Factory.FakePveState.SetHaMaintenance(Node, false);
        var done = await WaitAsync(job.Id, j => j.IsFinished);

        var manual = done.Steps.Where(s => s.Manual is not null).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(done.Phases.Select(p => p.Label), Is.EqualTo(new[]
            {
                Messages.Maintenance_Op_Checks, Messages.Maintenance_Op_HaMaintenance, Messages.Maintenance_Op_HaExit
            }), "« Sortir de maintenance » ajoutée d'office");
            Assert.That(enabling.Steps.Single(s => s.State == JobState.Waiting).Manual!.Detects, Is.True);
            Assert.That(disabling.Steps.Single(s => s.State == JobState.Waiting).Manual!.Detects, Is.True);
            Assert.That(manual.Select(s => s.Manual!.Command), Is.EqualTo(new[]
            {
                $"ha-manager crm-command node-maintenance enable {Node}", $"ha-manager crm-command node-maintenance disable {Node}"
            }));
            Assert.That(manual.Select(s => s.Manual!.Resolution), Is.All.EqualTo(JobManualResolution.Detected), "sans « C'est fait »");
            Assert.That(manual.Select(s => s.Message), Is.All.EqualTo(Messages.SousTaches_Manual_Detected));
            Assert.That(done.State, Is.Not.EqualTo(JobState.Error), Failures(done));
        });
    }

    [Test]
    public async Task Maintenance_WhenHaAlreadyOn_ShouldNeitherAskNorLiftIt()
    {
        var dc = await SetUpAsync(o => o with { HaMaintenanceNodes = [Node] });

        var preview = await GetAsync<MaintenancePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/{Node}/preview?operations={MaintenanceOperations.HaMaintenance}");
        var job = await StartAsync(dc.Id, new MaintenanceRequest { Operations = MaintenanceOperations.HaMaintenance });
        var done = await DriveAsync(job.Id, resolve: _ => null);

        var lrm = _Factory.FakePveState.HaStatus().Single(s => (string?)s["id"] == "lrm:" + Node)["status"] as string;
        Assert.Multiple(() =>
        {
            Assert.That(preview.NodeHaMaintenance, Is.True, "l'aperçu le dit (sous-titre « déjà en maintenance »)");
            Assert.That(done.Steps.Where(s => s.Manual is not null), Is.Empty, "rien à demander");
            Assert.That(done.Steps.Select(s => s.Message), Has.Some.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_HaAlreadyOn, Node)));
            Assert.That(done.Steps.Select(s => s.Message), Has.Some.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Plan_HaKept, Node)));
            Assert.That(lrm, Does.Contain("maintenance mode"), "laissée en place");
        });
    }

    [Test]
    public async Task Maintenance_WhenShutdown_ShouldWaitForThePowerOnThenControlAndBringGuestsBackInTheSameJob()
    {
        var dc = await SetUpAsync();
        var moving = (await GuestsAsync(dc.Id)).Where(g => g is { Node: Node, IsRunning: true }).Select(g => g.VmId).ToList();
        var powerOn = string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Step_PowerOn, Node);

        // Shut down: noout set, node emptied then shut down; the job waits for power-on ("Check" added), confirmed on its own when the node returns.
        var job = await StartAsync(dc.Id, new MaintenanceRequest
        {
            Operations = MaintenanceOperations.Prepare | MaintenanceOperations.Evacuate | MaintenanceOperations.Shutdown | MaintenanceOperations.Return
        });
        var waiting = await WaitAsync(job.Id, j => j.Steps.Any(s => s is { State: JobState.Waiting } && s.Label == powerOn),
            seconds: 150 * ApiFactory.SlowMachineFactor);
        var off = await NodeAsync(dc.Id);
        _Factory.FakePveState.PowerOn(Node);
        var done = await WaitAsync(job.Id, j => j.IsFinished, seconds: 150 * ApiFactory.SlowMachineFactor);
        var shutdowns = await AuditAsync($"action={AuditActions.NodeShutdown}&datacenterId={dc.Id}");
        var flags = await AuditAsync($"action={AuditActions.CephFlag}&datacenterId={dc.Id}");
        var guests = await GuestsAsync(dc.Id);

        Assert.Multiple(() =>
        {
            Assert.That(waiting.Steps.Single(s => s.Label == powerOn).Manual!.CanSkip, Is.False);
            Assert.That(off.Online, Is.False, "le nœud est arrêté pendant l'attente");
            Assert.That(done.Phases.Select(p => p.Label), Is.EqualTo(new[]
            {
                Messages.Maintenance_Op_Checks, Messages.Maintenance_Op_Prepare, Messages.Maintenance_Op_Evacuate, Messages.Maintenance_Op_Shutdown,
                Messages.Maintenance_Op_Control, Messages.Maintenance_Op_Return
            }), "un seul job : arrêter, rallumer et contrôler, récupérer");
            Assert.That(done.Steps.Where(s => s.State == JobState.Error), Is.Empty, Failures(done));
            Assert.That(done.Steps.Single(s => s.Label == powerOn).Manual!.Resolution, Is.EqualTo(JobManualResolution.Detected), "validé seul au retour");
            Assert.That(shutdowns.Items.Single().Success, Is.True, "arrêt audité, sous le veto d'armement");
            Assert.That(flags.Items.Select(e => e.Details), Is.EquivalentTo(new[] { $"noout = 1 ({Node})", $"noout = 0 ({Node})" }), "noout retiré au contrôle");
            Assert.That(MaintenanceCleanup.Pending(done), Is.Empty, "rien à défaire à la main");
            Assert.That(guests.Where(g => moving.Contains(g.VmId)).Select(g => g.Node), Is.All.EqualTo(Node), "VM ramenées sur leur nœud");
        });
    }

    [Test]
    public async Task Maintenance_WhenAStepIsManual_ShouldWaitForTheGoBeforePlanningIt()
    {
        var dc = await SetUpAsync();
        var moving = (await GuestsAsync(dc.Id)).Where(g => g is { Node: Node, IsRunning: true }).Select(g => g.VmId).ToList();

        var job = await StartAsync(dc.Id, new MaintenanceRequest
        {
            Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Return, ManualOperations = MaintenanceOperations.Evacuate
        });
        var gate = await WaitAsync(job.Id, j => j.Steps.Any(s => s is { State: JobState.Waiting, Manual.Gate: true }), seconds: 60);
        var before = await GuestsAsync(dc.Id);
        var done = await DriveAsync(job.Id, resolve: s => s.Manual!.Gate ? JobManualResolution.Done : null);

        var step = gate.Steps.Single(s => s.State == JobState.Waiting);
        Assert.Multiple(() =>
        {
            Assert.That(step.Label, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Gate_Label, Messages.Maintenance_Op_Evacuate)));
            Assert.That(step.Manual!.CanSkip, Is.False);
            Assert.That(gate.Steps.Count(s => s.Phase == step.Phase), Is.EqualTo(1), "les étapes d'Évacuer sont calculées après le feu vert");
            Assert.That(before.Where(g => moving.Contains(g.VmId)).Select(g => g.Node), Is.All.EqualTo(Node), "rien ne bouge avant le feu vert");
            Assert.That(done.Steps.Where(s => s.State == JobState.Error), Is.Empty, Failures(done));
        });
    }

    [Test]
    public async Task Resume_WhenAMaintenanceWasStoppedBeforeTheEnd_ShouldGoOnInTheSameJobUnderTheSameNumberWithBothAuthors()
    {
        var dc = await SetUpAsync();
        var moving = (await GuestsAsync(dc.Id)).Where(g => g is { Node: Node, IsRunning: true }).Select(g => g.VmId).ToList();
        // Evacuate, then "Bring back" by hand: interrupted while waiting for the green light, the rest remains to be done.
        var job = await StartAsync(dc.Id, new MaintenanceRequest
        {
            Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Return, ManualOperations = MaintenanceOperations.Return
        });
        await WaitAsync(job.Id, j => j.Steps.Any(s => s is { State: JobState.Waiting, Manual.Gate: true }), seconds: 120);
        await _Client.PostAsync($"/api/jobs/{job.Id}/cancel", null);
        var stopped = await WaitAsync(job.Id, j => j.IsFinished, seconds: 30);

        var resume = await _Client.PostAsync($"/api/datacenters/{dc.Id}/maintenance/resume/{job.Id}", null);
        var body = await resume.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var again = await _Client.PostAsync($"/api/datacenters/{dc.Id}/maintenance/resume/{job.Id}", null);
        var done = await DriveAsync(job.Id, resolve: s => s.Manual!.Gate ? JobManualResolution.Done : null);
        var audit = await AuditAsync($"action={AuditActions.MaintenanceResume}&datacenterId={dc.Id}");
        var guests = await GuestsAsync(dc.Id);

        Assert.Multiple(() =>
        {
            Assert.That(JobResume.CanResume(stopped), Is.True, Failures(stopped));
            Assert.That(body!.Success, Is.True, body.Error?.Message);
            Assert.That(body.Data!.Id, Is.EqualTo(job.Id), "même job");
            Assert.That(again.StatusCode, Is.Not.EqualTo(HttpStatusCode.OK), "une seule reprise à la fois");
            Assert.That(done.Steps.Where(s => s.State == JobState.Error), Is.Empty, Failures(done));
            Assert.That(done.OperationNumber, Is.EqualTo(job.OperationNumber), "même n°");
            Assert.That((done.RequestedBy, done.ResumedBy), Is.EqualTo((job.RequestedBy, (string?)job.RequestedBy)), "les deux auteurs notés");
            Assert.That(done.Phases.Select(p => p.State), Has.None.EqualTo(JobState.Error).And.None.EqualTo(JobState.Cancelled));
            Assert.That(audit.Items.Where(e => e.Success).Select(e => e.OperationNumber), Has.Some.EqualTo(job.OperationNumber));
            Assert.That(guests.Where(g => moving.Contains(g.VmId)).Select(g => g.Node), Is.All.EqualTo(Node), "VM ramenées après la reprise");
        });
    }

    [Test]
    public async Task Resume_WhenInterruptedDuringEvacuate_ShouldRedoEvacuateWithTheShutdownAndTheEmptinessCheck()
    {
        // "Stop" during an Evacuate migration;
        // the chosen shutdown and the emptiness check were not run: the resumption redoes Evacuate, and its checks tell the truth.
        var dc = await SetUpAsync();
        var onNode = (await GuestsAsync(dc.Id)).Where(g => g is { Node: Node, IsRunning: true }).ToList();
        var chosen = onNode.First(g => g.Type == GuestType.Qemu);
        var job = await StartAsync(dc.Id, new MaintenanceRequest
        {
            Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Return, ShutdownVmIds = [chosen.VmId], Parallelism = 1
        });
        var evacuate = job.Phases.Single(p => p.Label == Messages.Maintenance_Op_Evacuate).Index;
        await WaitAsync(job.Id, j => j.Steps.Any(s => s.Phase == evacuate && s.State == JobState.Running && s.Label.Contains('→', StringComparison.Ordinal)), seconds: 120);
        await _Client.PostAsync($"/api/jobs/{job.Id}/cancel", null);
        var stopped = await WaitAsync(job.Id, j => j.IsFinished, seconds: 60);
        var shutdown = string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Step_Shutdown, chosen.Name, chosen.VmId);
        var check = string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_EvacuationCheck_Label, Node);

        var resume = await _Client.PostAsync($"/api/datacenters/{dc.Id}/maintenance/resume/{job.Id}", null);
        var body = await resume.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var done = await DriveAsync(job.Id, resolve: _ => null);
        var latest = done.Steps.Where(s => !s.Resumed).ToList();
        var after = await GuestsAsync(dc.Id);

        Assert.Multiple(() =>
        {
            Assert.That(stopped.Steps.Where(s => s.Label == shutdown || s.Label == check).Select(JobPhases.NeverLaunched), Is.EqualTo(new[] { true, true }),
                "extinction et contrôle jamais lancés au 1er passage");
            Assert.That(JobResume.FirstToRedo(stopped), Is.EqualTo(evacuate), "reprise à Évacuer, pas à Récupérer");
            Assert.That(body!.Success, Is.True, body.Error?.Message);
            Assert.That(done.Steps.Where(s => s.State == JobState.Error), Is.Empty, Failures(done));
            Assert.That(latest.Where(s => s.Label == Messages.Maintenance_Check_ShutdownChosenLabel).Select(s => s.Message ?? ""),
                Has.One.Contains($"{chosen.Name} ({chosen.VmId})"), "les vérifications de la reprise nomment la VM qu'elle éteint");
            Assert.That(latest.Where(s => s.Label == shutdown).Select(s => s.State), Is.EqualTo(new[] { JobState.Ok }), "éteinte par la reprise");
            Assert.That(latest.Where(s => s.Label == check).Select(s => s.State), Is.EqualTo(new[] { JobState.Ok }), "vidage contrôlé par la reprise");
            Assert.That(after.Where(g => onNode.Any(o => o.VmId == g.VmId)).Select(g => (g.Node, g.IsRunning)), Is.All.EqualTo((Node, true)),
                "VM ramenées et redémarrées à la récupération");
        });
    }

    [Test]
    public async Task Maintenance_WhenVmsAreChosenToStop_ShouldShutThemDownInsteadOfMovingThemAndRestartThemAtTheEnd()
    {
        var dc = await SetUpAsync();
        var chosen = (await GuestsAsync(dc.Id)).First(g => g is { Node: Node, IsRunning: true, Type: GuestType.Qemu });
        var request = new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Return, ShutdownVmIds = [chosen.VmId] };

        var preview = await GetAsync<MaintenancePreviewDto>(
            $"/api/datacenters/{dc.Id}/maintenance/{Node}/preview?operations={(int)request.Operations}&shutdownVmIds={chosen.VmId}");
        var job = await StartAsync(dc.Id, request);
        var done = await DriveAsync(job.Id, resolve: _ => null);
        var shutdowns = await AuditAsync($"action={AuditActions.Shutdown}&datacenterId={dc.Id}");
        var after = (await GuestsAsync(dc.Id)).Single(g => g.VmId == chosen.VmId);
        // The shutdown step keeps the log of its Proxmox task ("Output"), like a migration.
        var stopStep = done.Steps.Single(s => s.Label == string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Step_Shutdown, chosen.Name, chosen.VmId));
        var stopOutput = await GetAsync<JobStepOutputDto>($"/api/jobs/{job.Id}/steps/{stopStep.Index}/output");

        Assert.Multiple(() =>
        {
            Assert.That(stopOutput.Lines, Is.Not.Empty, "sortie de l'arrêt gardée");
            Assert.That(preview.Guests.Single(g => g.VmId == chosen.VmId) is { ShutdownChosen: true, Migratable: false }, Is.True);
            Assert.That(preview.Checks.Select(c => c.Code), Does.Contain("shutdown-chosen"));
            Assert.That(done.Steps.Where(s => s.State == JobState.Error), Is.Empty, Failures(done));
            Assert.That(shutdowns.Items.Select(e => e.EntityId), Does.Contain(chosen.VmId.ToString(CultureInfo.InvariantCulture)), "éteinte, pas déplacée");
            Assert.That((after.Node, after.IsRunning), Is.EqualTo((Node, true)), "restée sur son nœud, redémarrée à la récupération");
        });
    }

    [Test]
    public async Task Maintenance_WhenAnHaVmIsChosenToStop_ShouldWaitUntilItIsReallyStoppedBeforeTheControl()
    {
        // Like Proxmox: a VM under HA is shut down by a short "hastop" task, the local agent stops it a few seconds later.
        var dc = await SetUpAsync(o => o with { HaStopAfter = TimeSpan.FromSeconds(3) });
        var chosen = (await GuestsAsync(dc.Id)).First(g => g is { Node: Node, IsRunning: true, Type: GuestType.Qemu });
        using var pve = _Factory.CreateFakePveClient();
        var ha = await pve.PostAsync("api2/json/cluster/ha/resources", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["sid"] = $"vm:{chosen.VmId}", ["state"] = "started"
        }));
        Assert.That(ha.IsSuccessStatusCode, Is.True, await ha.Content.ReadAsStringAsync());

        var job = await StartAsync(dc.Id, new MaintenanceRequest
        {
            Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Reboot | MaintenanceOperations.Control | MaintenanceOperations.Return,
            Reboot = MaintenanceRebootMode.Always, ShutdownVmIds = [chosen.VmId]
        });
        var done = await DriveAsync(job.Id, resolve: _ => null);

        // Before: the step ended with the "hastop" task, the "empty node" check found the VM running and suspended the rest.
        Assert.That(done.Steps.Where(s => s.State == JobState.Error), Is.Empty, Failures(done));
    }

    [Test]
    public async Task Maintenance_WhenNonMigratableAreShutDownAndTheHaMovesAVm_ShouldNeverShutItDownNorListItAsStopped()
    {
        // On pve-node-13, the table said "moved by HA", the checks "off", and the evacuation shut it down.
        var dc = await SetUpAsync();
        var all = await GuestsAsync(dc.Id);
        var haVm = all.First(g => g is { Node: Node, IsRunning: true, Type: GuestType.Qemu });
        using var pve = _Factory.CreateFakePveClient();
        var ha = await pve.PostAsync("api2/json/cluster/ha/resources", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["sid"] = $"vm:{haVm.VmId}", ["state"] = "started"
        }));
        Assert.That(ha.IsSuccessStatusCode, Is.True, await ha.Content.ReadAsStringAsync());
        // All the other nodes excluded from the plan: no VM leaves, HA (which does not follow the exclusions) takes the one under HA.
        var others = all.Select(g => g.Node).Where(n => n != Node).Distinct().ToList();
        var operations = MaintenanceOperations.Evacuate | MaintenanceOperations.HaMaintenance | MaintenanceOperations.Return;
        var preview = await GetAsync<MaintenancePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/{Node}/preview?operations={(int)operations}"
                                                            + $"&nonMigratable=Shutdown{string.Concat(others.Select(n => $"&excludedNodes={n}"))}");
        var job = await StartAsync(dc.Id, new MaintenanceRequest { Operations = operations, NonMigratable = MaintenanceNonMigratable.Shutdown, ExcludedNodes = others });
        var planned = await WaitAsync(job.Id, j => j.Steps.Any(s => s.Label == string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_EvacuationCheck_Label, Node)));
        await _Client.PostAsync($"/api/jobs/{job.Id}/cancel", null);
        var name = $"{haVm.Name} ({haVm.VmId})";

        Assert.Multiple(() =>
        {
            Assert.That(preview.Guests.Single(g => g.VmId == haVm.VmId).HaMoved, Is.True, "le tableau : déplacée par la HA");
            Assert.That(preview.Checks.Where(c => c.Code == "shutdown-chosen").SelectMany(c => c.Guests), Does.Not.Contain(name));
            Assert.That(preview.Checks.Where(c => c.Code == MaintenancePlanner.NonMigratableCode).SelectMany(c => c.Guests), Does.Not.Contain(haVm.Name));
            Assert.That(preview.Checks.Single(c => c.Code == "ha-moved").Guests, Does.Contain(haVm.Name));
            Assert.That(preview.Checks.Where(c => c.Code == "shutdown-chosen").SelectMany(c => c.Guests), Is.Not.Empty, "les autres, non HA, sont éteintes");
            Assert.That(planned.Steps.Select(s => s.Label),
                Has.None.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Step_Shutdown, haVm.Name, haVm.VmId)), "jamais éteinte par l'évacuation");
        });
    }

    [Test]
    public async Task Return_WhenAVmShutDownByTheMaintenanceWasStartedMeanwhile_ShouldNotFailOnItsRestart()
    {
        var dc = await SetUpAsync();
        var chosen = (await GuestsAsync(dc.Id)).First(g => g is { Node: Node, IsRunning: true, Type: GuestType.Qemu });
        // Shut down instead of leaving, "Bring back" by hand: while waiting for the green light, someone restarts it.
        var job = await StartAsync(dc.Id, new MaintenanceRequest
        {
            Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Return, ShutdownVmIds = [chosen.VmId],
            ManualOperations = MaintenanceOperations.Return
        });
        await WaitAsync(job.Id, j => j.Steps.Any(s => s is { State: JobState.Waiting, Manual.Gate: true }), seconds: 120);
        var start = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/guests/{chosen.VmId}/power", new PowerRequest { Action = PowerAction.Start });
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!(await GuestsAsync(dc.Id)).Single(g => g.VmId == chosen.VmId).IsRunning && DateTime.UtcNow < deadline)
            await Task.Delay(200);
        var done = await DriveAsync(job.Id, resolve: s => s.Manual!.Gate ? JobManualResolution.Done : null);

        Assert.Multiple(() =>
        {
            Assert.That(start.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(done.Steps.Where(s => s.State == JobState.Error), Is.Empty, Failures(done));
            Assert.That(done.State, Is.Not.EqualTo(JobState.Error), Failures(done));
        });
    }

    [Test]
    public async Task Gate_WhenTheUpdateGoAheadIsPassed_ShouldSkipTheUpdateAndGoOnWithTheNextPhase()
    {
        // The green light of "Update" had no "Skip", the operation had to be interrupted.
        var dc = await SetUpAsync();
        var job = await StartAsync(dc.Id, new MaintenanceRequest
        {
            Operations = MaintenanceOperations.Update | MaintenanceOperations.Return, ManualOperations = MaintenanceOperations.Update
        });
        var gate = (await WaitAsync(job.Id, j => j.Steps.Any(s => s is { State: JobState.Waiting, Manual.Gate: true }), seconds: 120))
            .Steps.Single(s => s is { State: JobState.Waiting, Manual.Gate: true });
        var done = await DriveAsync(job.Id, s => s.Manual!.Gate ? JobManualResolution.Skipped : null);
        var update = done.Phases.Single(p => p.Label == Messages.Maintenance_Op_Update);

        Assert.Multiple(() =>
        {
            Assert.That(gate.Manual!.CanSkip, Is.True, "« Passer » proposé sur ce feu vert");
            Assert.That(done.Steps.Single(s => s.Index == gate.Index).State, Is.EqualTo(JobState.Skipped));
            Assert.That(JobPhases.StepsOf(done, update.Index), Has.Count.EqualTo(1), "rien d'installé");
            Assert.That(done.State, Is.Not.EqualTo(JobState.Interrupted).And.Not.EqualTo(JobState.Error), Failures(done));
            Assert.That(done.Phases.Single(p => p.Label == Messages.Maintenance_Op_Return).Planned, Is.True, "la suite a continué");
        });
    }

    [Test]
    public async Task Return_WhenAnInterruptedMaintenanceLeftAVmShutDown_ShouldRestartItAtTheNextReturnOfTheNode()
    {
        // Shut down by a maintenance interrupted before its return, the VM stayed stopped after the next one.
        var dc = await SetUpAsync();
        var chosen = (await GuestsAsync(dc.Id)).First(g => g is { Node: Node, IsRunning: true, Type: GuestType.Qemu });
        var first = await StartAsync(dc.Id, new MaintenanceRequest
        {
            Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Return, ShutdownVmIds = [chosen.VmId],
            ManualOperations = MaintenanceOperations.Return
        });
        await WaitAsync(first.Id, j => j.Steps.Any(s => s is { State: JobState.Waiting, Manual.Gate: true }), seconds: 120);
        await _Client.PostAsync($"/api/jobs/{first.Id}/cancel", null);
        await WaitAsync(first.Id, j => j.IsFinished);
        var stopped = (await GuestsAsync(dc.Id)).Single(g => g.VmId == chosen.VmId);

        var done = await DriveAsync((await StartAsync(dc.Id, new MaintenanceRequest { Operations = MaintenanceOperations.Return })).Id, _ => null);
        var after = (await GuestsAsync(dc.Id)).Single(g => g.VmId == chosen.VmId);

        Assert.Multiple(() =>
        {
            Assert.That(stopped.IsRunning, Is.False, "éteinte par la maintenance interrompue");
            Assert.That(done.Steps.Select(s => s.Label),
                Does.Contain(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Step_Restart, chosen.Name, chosen.VmId)), Failures(done));
            Assert.That(done.Steps.Where(s => s.State == JobState.Error), Is.Empty, Failures(done));
            Assert.That(after.IsRunning, Is.True, "rallumée par le retour suivant");
        });
    }

    [Test]
    public async Task Return_WhenANewVmTookTheNumberOfAVmShutDownByTheMaintenance_ShouldNeverStartIt()
    {
        // Reused number (security): the VM shut down by an interrupted maintenance is deleted, a new VM reuses its number; the node's next
        // return does not start it and says so.
        var dc = await SetUpAsync();
        var chosen = (await GuestsAsync(dc.Id)).First(g => g is { Node: Node, IsRunning: true, Type: GuestType.Qemu });
        var first = await StartAsync(dc.Id, new MaintenanceRequest
        {
            Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Return, ShutdownVmIds = [chosen.VmId],
            ManualOperations = MaintenanceOperations.Return
        });
        await WaitAsync(first.Id, j => j.Steps.Any(s => s is { State: JobState.Waiting, Manual.Gate: true }), seconds: 120);
        await _Client.PostAsync($"/api/jobs/{first.Id}/cancel", null);
        await WaitAsync(first.Id, j => j.IsFinished);
        var old = _Factory.FakePveState.Guest(Node, "qemu", chosen.VmId);
        old.Config.Remove("protection");
        _Factory.FakePveState.Destroy(old);
        for (var i = 0; i < 100 && (await GetAsync<DashboardDto>($"/api/dashboard?datacenterId={dc.Id}&refresh=true")).Guests.Any(g => g.VmId == chosen.VmId); i++)
            await Task.Delay(200);
        _Factory.FakePveState.CreateVm(Node, chosen.VmId, new Dictionary<string, string> { ["name"] = "alma-neuve", ["ostype"] = "l26", ["memory"] = "1024" });
        for (var i = 0; i < 100 && (await GetAsync<DashboardDto>($"/api/dashboard?datacenterId={dc.Id}&refresh=true")).Guests.All(g => g.VmId != chosen.VmId); i++)
            await Task.Delay(200);
        var offered = (await GetAsync<IReadOnlyList<NodeMaintenanceStatusDto>>($"/api/datacenters/{dc.Id}/maintenance")).SelectMany(n => n.ShutDownStopped).ToList();

        var done = await DriveAsync((await StartAsync(dc.Id, new MaintenanceRequest { Operations = MaintenanceOperations.Return })).Id, _ => null);
        var after = (await GetAsync<DashboardDto>($"/api/dashboard?datacenterId={dc.Id}&refresh=true")).Guests.Single(g => g.VmId == chosen.VmId);
        var restart = done.Steps.SingleOrDefault(s => s.Label == string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Step_Restart, chosen.Name, chosen.VmId));

        Assert.Multiple(() =>
        {
            Assert.That(after.Name, Is.EqualTo("alma-neuve"));
            Assert.That(after.IsRunning, Is.False, "VM neuve du n° : jamais démarrée par le retour");
            Assert.That(restart?.Message, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_RestartReplaced, chosen.Name, chosen.VmId)), Failures(done));
            Assert.That(done.Steps.Where(s => s.State == JobState.Error), Is.Empty, Failures(done));
            Assert.That(offered, Does.Not.Contain(chosen.VmId), "jamais proposée à « Redémarrer les VM éteintes »");
        });
    }

    /// <summary>Its memory stays reserved: it counts on the node it goes to, and shut down it would lose it.</summary>
    [Test]
    public async Task Preview_WhenAVmIsPaused_ShouldCountItsMemoryOnArrivalAndNeverSuggestItsShutdown()
    {
        var dc = await SetUpAsync();
        var url = $"/api/datacenters/{dc.Id}/maintenance/{Node}/preview?operations={(int)MaintenanceOperations.Evacuate}";
        var running = await GetAsync<MaintenancePreviewDto>(url);
        var moving = running.Guests.First(g => g is { Migratable: true, Target: not null, Status: GuestStatuses.Running } && g.Type == GuestType.Qemu);
        _Factory.FakePveState.Guest(Node, "qemu", moving.VmId).Status = GuestStatuses.Paused;
        _Factory.Services.GetRequiredService<IInventoryService>().Invalidate(dc.Id);

        var paused = await GetAsync<MaintenancePreviewDto>(url);

        Assert.Multiple(() =>
        {
            Assert.That(paused.Guests.Single(g => g.VmId == moving.VmId).Status, Is.EqualTo(GuestStatuses.Paused));
            Assert.That(paused.Targets.Sum(t => t.Arriving), Is.EqualTo(running.Targets.Sum(t => t.Arriving)));
            Assert.That(paused.Targets.Where(t => t.Arriving > 0).Select(t => t.MemAdded), Is.All.GreaterThan(0));
            Assert.That(paused.ShutdownSuggestion, Does.Not.Contain(moving.VmId));
        });
    }

    [Test]
    public async Task Preview_WhenTheDatacenterHasItsOwnRamThreshold_ShouldUseTheMaintenanceCeilingAndRefuseCriticalBelowWarning()
    {
        var dc = await SetUpAsync();
        var save = await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}", ApiFactory.FakeDatacenter(dc.Name, DatacenterProtection.Test) with
        {
            TokenSecret = null, HealthThresholds = new HealthThresholdsDto { RamWarningPercent = 60, RamCriticalPercent = 90 }
        });
        var saved = (await save.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!;
        var preview = await GetAsync<MaintenancePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/{Node}/preview?operations={(int)MaintenanceOperations.Evacuate}");
        var refused = await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}", ApiFactory.FakeDatacenter(dc.Name, DatacenterProtection.Test) with
        {
            TokenSecret = null, HealthThresholds = new HealthThresholdsDto { RamWarningPercent = 90, RamCriticalPercent = 80 }
        });
        var changes = await AuditAsync($"action={AuditActions.Update}");

        Assert.Multiple(() =>
        {
            Assert.That(saved.Success, Is.True, saved.Error?.Message);
            Assert.That(saved.Data!.HealthThresholds, Is.EqualTo(new HealthThresholdsDto { RamWarningPercent = 60, RamCriticalPercent = 90 }));
            Assert.That((preview.RamThresholdPercent, preview.RamWarningPercent), Is.EqualTo((90, 60)),
                "plafond de la maintenance (95 %) borné au critique du datacenter (90 %), au-dessus de son avertissement (60 %), signalé le temps des travaux");
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(changes.Items.Select(e => e.Details), Has.Some.Contains("Seuils de RAM : ceux des Paramètres → avertir 60 %, critique 90 %"));
        });
    }

    [Test]
    public async Task Maintenance_WhenShutdownIsForbidden_ShouldRefuseAtPlanNamingTheRight()
    {
        var dc = await SetUpAsync(o => o with { DeniedPrivileges = ["Sys.PowerMgmt"] });

        var refused = await StartRefusedAsync(dc.Id, new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Shutdown });

        Assert.That(refused, Does.Contain("Sys.PowerMgmt"), "arrêt sans le droit : refusé au plan, rien n'a bougé");
    }

    [Test]
    public async Task Maintenance_WhenShutdownEntryNodeWithoutFallback_ShouldBlockButOnlyWarnForAReboot()
    {
        // The application reaches the cluster through pve-node-03 itself, without a fallback URL.
        var dc = await SetUpAsync(apiUrl: $"http://{Node}:8006");

        var shutdown = await GetAsync<MaintenancePreviewDto>(
            $"/api/datacenters/{dc.Id}/maintenance/{Node}/preview?operations={MaintenanceOperations.Evacuate | MaintenanceOperations.Shutdown}");
        var reboot = await GetAsync<MaintenancePreviewDto>(
            $"/api/datacenters/{dc.Id}/maintenance/{Node}/preview?operations={MaintenanceOperations.Evacuate | MaintenanceOperations.Reboot}");
        var start = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/{Node}",
            new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Shutdown }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(shutdown.Checks.Single(c => c.Code == "entry").Status, Is.EqualTo(MaintenanceCheckStatus.Blocking));
            Assert.That(shutdown.Blocked, Does.Contain(Node).And.Contain("URL de secours"));
            Assert.That(reboot.Checks.Single(c => c.Code == "entry").Status, Is.EqualTo(MaintenanceCheckStatus.Warning), "un redémarrage ne coupe qu'un moment");
            Assert.That(start.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "l'API refait les vérifications");
        });
    }

    [Test]
    public async Task Start_WhenRebootAndShutdownAreBothAsked_ShouldRefuse()
    {
        var dc = await SetUpAsync();

        var start = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/{Node}",
            new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Reboot | MaintenanceOperations.Shutdown }, ApiFactory.Json);
        var body = await start.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(start.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body!.Error!.Message, Is.EqualTo(Messages.Maintenance_Validation_RebootOrShutdown));
        });
    }

    [Test]
    public async Task Status_WhenListingTheServers_ShouldGiveRunningGuestsRamAndHaMaintenance()
    {
        var dc = await SetUpAsync(o => o with { HaMaintenanceNodes = ["pve-node-01"] });

        var statuses = await GetAsync<IReadOnlyList<NodeMaintenanceStatusDto>>($"/api/datacenters/{dc.Id}/maintenance");
        var guests = await GuestsAsync(dc.Id);

        var node = statuses.Single(s => s.Node == Node);
        Assert.Multiple(() =>
        {
            Assert.That(node.Running, Is.EqualTo(guests.Count(g => g is { Node: Node, IsRunning: true, IsTemplate: false })));
            Assert.That(node.MemTotal, Is.GreaterThan(0));
            Assert.That(statuses.Single(s => s.Node == "pve-node-01").HaMaintenance, Is.True);
            Assert.That(node.HaMaintenance, Is.False);
        });
    }

    [Test]
    public async Task Maintenance_WhenTheSshKeyExists_ShouldPutAndLiftHaMaintenanceAndUpdateWithoutAnyManualActionAndAuditEachCommand()
    {
        var dc = await SetUpAsync();
        var key = await _Client.PostAsync("/api/node-ssh/key", null);
        Assert.That(key.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        // Subscription banner removed before the maintenance: the update puts it back (proxmox-widget-toolkit), the job removes it again.
        Assert.That((await PostAsync<NodeSshTestDto>($"/api/node-ssh/test/{dc.Id}/{ConsoleNode}")).Success, Is.True);
        var nag = await PostAsync<NodeTuningDto>($"/api/datacenters/{dc.Id}/node-tuning/{ConsoleNode}/subscription-nag");

        var preview = await GetAsync<MaintenancePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/{ConsoleNode}/preview?operations={(int)MaintenanceOperations.All}");
        var job = await StartAsync(dc.Id, new MaintenanceRequest { UpdateMode = MaintenanceUpdateMode.Ssh }, ConsoleNode);
        var done = await DriveAsync(job.Id, resolve: _ => null);

        var upgrades = await AuditAsync($"action={AuditActions.NodeUpgrade}&datacenterId={dc.Id}");
        var ha = await AuditAsync($"action={AuditActions.NodeHaMaintenance}&datacenterId={dc.Id}");
        var nags = await AuditAsync($"action={AuditActions.SubscriptionNag}&datacenterId={dc.Id}");
        var lrm = _Factory.FakePveState.HaStatus().Single(s => (string?)s["id"] == "lrm:" + ConsoleNode)["status"] as string;
        Assert.Multiple(() =>
        {
            Assert.That(nag.Facts!.Nag, Is.EqualTo(SubscriptionNagState.Removed));
            Assert.That(nag.NagRemovalWanted, Is.True);
            Assert.That(done.Steps.Where(s => s.Label == string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Step_Nag, ConsoleNode)).Select(s => s.State),
                Is.EqualTo(new[] { JobState.Ok }), "bandeau retiré de nouveau après la mise à jour");
            Assert.That(_Factory.FakePveState.Shell(ConsoleNode).NagRemoved, Is.True);
            Assert.That(nags.Items.Select(e => e.Success), Is.EqualTo(new[] { true, true }), "à la demande, puis après la mise à jour");
            Assert.That(preview.SshReady, Is.True);
            Assert.That(preview.UpdateMode, Is.EqualTo(MaintenanceUpdateMode.Ssh), "préférée quand la clé existe");
            Assert.That(MaintenancePlanner.ManualActions(preview.Operations, preview.HaManaged, preview.UpdateMode, preview.NodeHaMaintenance, preview.SshReady),
                Is.Empty, "plus aucune action manuelle annoncée");
            Assert.That(done.State, Is.Not.EqualTo(JobState.Error), Failures(done));
            Assert.That(done.Steps.Where(s => s.Manual is not null), Is.Empty, "rien à faire à la main");
            Assert.That(_Factory.FakePveState.PendingPackages(ConsoleNode), Is.Empty, "paquets installés par la clé SSH");
            Assert.That(upgrades.Items.Select(e => e.Success), Is.EqualTo(new[] { true }));
            Assert.That(ha.Items.Select(e => e.Details), Has.Exactly(1).Contains("« ha-enable »").And.Exactly(1).Contains("« ha-disable »"));
            Assert.That(lrm, Does.Not.Contain("maintenance"), "sorti de maintenance HA à la fin");
        });
    }

    /// <summary>
    ///     Script from before "boot-facts" (71, first maintenance after the wilco update) on a node already in HA maintenance: no modifying
    ///     command goes through before the kernel step, which is the one that updates the script (signed, audited), then reads and purges.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task Update_WhenBootIsShort_ShouldPurgeBeforeAptAndNeverBlock(bool oldScript)
    {
        var dc = await SetUpAsync(o => oldScript
            ? o with { BootShortNodes = [ConsoleNode], SshScriptVersion = NodeSshRules.MinVersion(NodeSshCommand.BootFacts) - 1, HaMaintenanceNodes = [ConsoleNode] }
            : o with { BootShortNodes = [ConsoleNode] });
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await PostAsync<NodeSshTestDto>($"/api/node-ssh/test/{dc.Id}/{ConsoleNode}")).Success, Is.True);

        var job = await StartAsync(dc.Id, new MaintenanceRequest { UpdateMode = MaintenanceUpdateMode.Ssh }, ConsoleNode);
        var done = await DriveAsync(job.Id, resolve: _ => null);

        var purges = await AuditAsync($"action={AuditActions.NodeDiskClean}&datacenterId={dc.Id}");
        var scripts = await AuditAsync($"action={AuditActions.NodeSshScript}&datacenterId={dc.Id}");
        var ha = await AuditAsync($"action={AuditActions.NodeHaMaintenance}&datacenterId={dc.Id}");
        var labels = done.Steps.Select(s => s.Label).ToList();
        var kernels = labels.IndexOf(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Step_Kernels, ConsoleNode));
        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.Not.EqualTo(JobState.Error), Failures(done));
            Assert.That(kernels, Is.GreaterThanOrEqualTo(0), string.Join(" | ", labels));
            Assert.That(labels.ElementAtOrDefault(kernels + 1), Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Step_Update, ConsoleNode)),
                "juste avant apt");
            Assert.That(done.Steps[kernels].State, Is.EqualTo(JobState.Ok), done.Steps[kernels].Message);
            Assert.That(purges.Items.Select(e => e.Success), Is.EqualTo(new[] { true }), "purge auditée 2360");
            Assert.That(scripts.Items.Select(e => e.Success), Is.EqualTo(oldScript ? new[] { true } : []), "ancien script remplacé une fois, audité");
            Assert.That(scripts.Items.All(e => e.Id < purges.Items.Single().Id), Is.True, "script à jour avant la purge");
            Assert.That(ha.Items, oldScript ? Is.Empty : Is.Not.Empty, "ancien script : aucune commande HA avant, l'étape des noyaux met le script à jour");
            Assert.That(_Factory.FakePveState.Shell(ConsoleNode).Version, Is.EqualTo(NodeSshRules.ScriptVersion));
        });
    }

    [Test]
    public async Task NodeSsh_WhenCreatedTestedAndForgotten_ShouldNeverReturnThePrivateKeyAndPinTheHostKeyOnce()
    {
        var dc = await SetUpAsync();

        var created = await (await _Client.PostAsync("/api/node-ssh/key", null)).Content.ReadAsStringAsync();
        var again = await _Client.PostAsync("/api/node-ssh/key", null);
        var test = await PostAsync<NodeSshTestDto>($"/api/node-ssh/test/{dc.Id}/{Node}");
        var pinned = await GetAsync<NodeSshStatusDto>("/api/node-ssh");
        var forget = await _Client.DeleteAsync($"/api/node-ssh/hosts/{dc.Id}/{Node}");
        var forgotten = await GetAsync<NodeSshStatusDto>("/api/node-ssh");
        var audit = await AuditAsync($"action={AuditActions.NodeSshKey}");
        Assert.Multiple(() =>
        {
            Assert.That(created, Does.Contain("ecdsa-sha2-nistp256").And.Not.Contain("PRIVATE KEY"), "clé publique seulement");
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "une seule clé");
            Assert.That(test.Success, Is.True, test.Message);
            Assert.That(pinned.Hosts.Select(h => (h.Node, h.Fingerprint)), Is.EqualTo(new[] { (Node, $"SHA256:fake-{Node}-host-key") }));
            Assert.That(pinned.InstallCommand, Does.Contain($"restrict,pty,command=\"{NodeSshRules.ScriptPath}\""));
            Assert.That(forget.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(forgotten.Hosts, Is.Empty);
            Assert.That(audit.Items, Has.Count.EqualTo(2), "création, empreinte oubliée");
        });
    }

    [Test]
    public async Task Preview_WithoutSshKey_ShouldOfferNoSshModeAndKeepTheHaCommandsManual()
    {
        var dc = await SetUpAsync();

        var preview = await GetAsync<MaintenancePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/{Node}/preview?operations={(int)MaintenanceOperations.All}");

        var ssh = preview.UpdateModes.Single(m => m.Mode == MaintenanceUpdateMode.Ssh);
        Assert.Multiple(() =>
        {
            Assert.That(preview.SshReady, Is.False);
            Assert.That(ssh.Available, Is.False);
            Assert.That(ssh.Description, Is.EqualTo(Messages.Maintenance_Mode_SshNoKey));
            Assert.That(preview.UpdateMode, Is.Not.EqualTo(MaintenanceUpdateMode.Ssh));
        });
    }

    [Test]
    public async Task HaPolicy_WhenTheNodeRebootsWithHaGuests_ShouldBeShownThenSetToMigrateUnderArmingAndAudited()
    {
        var dc = await SetUpAsync();

        var before = await GetAsync<MaintenancePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/{Node}/preview?operations={(int)MaintenanceOperations.All}");
        var previous = await PostAsync<string>($"/api/datacenters/{dc.Id}/maintenance/ha-policy");
        var after = await GetAsync<MaintenancePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/{Node}/preview?operations={(int)MaintenanceOperations.All}");
        var again = await _Client.PostAsync($"/api/datacenters/{dc.Id}/maintenance/ha-policy", null);
        var audit = await AuditAsync($"action={AuditActions.HaPolicy}&datacenterId={dc.Id}");
        Assert.Multiple(() =>
        {
            Assert.That(before.HaShutdownPolicy, Is.EqualTo(HaPolicyRules.Default), "rien de réglé : conditional, comme Proxmox");
            Assert.That(before.Checks.Single(c => c.Code == "ha-policy").Message, Does.Contain("conditional"));
            Assert.That(previous, Is.EqualTo(HaPolicyRules.Default));
            Assert.That(_Factory.FakePveState.ClusterOption("ha"), Is.EqualTo(HaPolicyRules.MigrateOption));
            Assert.That(after.HaShutdownPolicy, Is.EqualTo(HaPolicyRules.Migrate));
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "déjà en migrate");
            Assert.That(audit.Items.Select(e => e.Success), Is.EqualTo(new[] { true }));
        });
    }

    // ------------------------------------------------------------------------------------------------

    /// <summary>Fake cluster of the test (<paramref name="variant" />, otherwise that of the class), test datacenter, fast checks.</summary>
    private async Task<DatacenterDto> SetUpAsync(Func<FakePveOptions, FakePveOptions>? variant = null, string? apiUrl = null, double speed = 1)
    {
        var token = ApiFactory.FakeToken;
        if (variant is not null)
            await _Factory.InitializeFakePveAsync(o =>
            {
                var options = variant(o with { CephFlags = [], CephRecovery = TimeSpan.Zero });
                token = options.TokenId;
                return options;
            });
        // Accelerated clock (speed > 1) only for very long waits (node return, failed 2nd server).
        if (speed > 1)
            _Clock.Speed = speed;
        var saved = await _Client.PutAsJsonAsync($"/api/settings/{MaintenanceSettings.PollSeconds.Key}", new SettingUpdateRequest { Value = "1" });
        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        await ApiFactory.AllowSlowMachineAsync(_Client);
        // Fake Proxmox token (the root@pam one for the update console).
        var request = ApiFactory.FakeDatacenter("DC " + Guid.NewGuid().ToString("N")[..6], DatacenterProtection.Test) with { TokenId = token };
        var response = await _Client.PostAsJsonAsync("/api/datacenters", apiUrl is null ? request : request with { ApiUrl = apiUrl });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
        return body!.Data!;
    }

    /// <summary>Refused launch: returns the reason (the test fails if the job starts).</summary>
    private async Task<string> StartRefusedAsync(string dcId, MaintenanceRequest request, string node = Node)
    {
        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dcId}/maintenance/{node}", request, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.False, "refus attendu avant tout geste");
        return body.Error?.Message ?? "";
    }

    private async Task<JobDto> StartAsync(string dcId, MaintenanceRequest request, string node = Node)
    {
        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dcId}/maintenance/{node}", request, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    /// <summary>Drives the job to its end: each manual action gets the given answer (null: none, the test fails if it waits for one).</summary>
    private async Task<JobDto> DriveAsync(string id, Func<JobStepDto, JobManualResolution?> resolve, string? choice = null)
    {
        var deadline = DateTime.UtcNow.AddSeconds(150);
        var answered = new HashSet<int>();
        while (DateTime.UtcNow < deadline)
        {
            var job = await GetAsync<JobDto>($"/api/jobs/{id}");
            if (job.IsFinished)
                return job;
            Assert.That(job.Phases.Any(p => p.AwaitingDecision), Is.False, $"suite suspendue : {Failures(job)}");
            foreach (var step in job.Steps.Where(s => s is { State: JobState.Waiting, Manual: not null } && !answered.Contains(s.Index)))
            {
                var resolution = resolve(step) ?? throw new AssertionException($"Action manuelle inattendue : {step.Label} ({step.Manual!.Instruction})");
                await ResolveAsync(id, step.Index, resolution, choice);
                answered.Add(step.Index);
            }

            await Task.Delay(200);
        }

        Assert.Fail($"Le job {id} n'est pas terminé à temps");
        throw new InvalidOperationException("inaccessible");
    }

    private async Task ResolveAsync(string id, int index, JobManualResolution resolution, string? choice = null)
    {
        var response = await _Client.PostAsJsonAsync($"/api/jobs/{id}/steps/{index}/manual", new JobManualRequest { Resolution = resolution, Choice = choice }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
    }

    private Task<JobDto> WaitAsync(string id, Func<JobDto, bool> condition, int seconds = 90) => _Client.WaitJobAsync(id, seconds, condition);

    /// <summary>Quorum / Ceph guard tuned for a test: read again every second, given maximum wait, two worsenings before asking.</summary>
    private async Task SetGuardAsync(int maxWaitSeconds)
    {
        foreach (var (key, value) in new[]
                 {
                     (MaintenanceSettings.GuardPollSeconds.Key, "1"), (MaintenanceSettings.GuardMaxWaitSeconds.Key, maxWaitSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                     (MaintenanceSettings.GuardMaxWorsened.Key, "2")
                 })
        {
            var saved = await _Client.PutAsJsonAsync($"/api/settings/{key}", new SettingUpdateRequest { Value = value });
            Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK), key);
        }
    }

    /// <summary>Evacuate then reboot (always): the quorum / Ceph guard runs just before the reboot.</summary>
    private Task<JobDto> StartRebootAsync(string dcId) => StartAsync(dcId, new MaintenanceRequest
    {
        Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Reboot, Reboot = MaintenanceRebootMode.Always
    });

    /// <summary>Quorum / Ceph guard step before the reboot, if it is already planned.</summary>
    private static JobStepDto? Guard(JobDto job) =>
        job.Steps.SingleOrDefault(s => s.Label == string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Step_Guard, Node));

    /// <summary>Guard notifications (notification journal: channels not configured, recorded as "disabled").</summary>
    private async Task<IReadOnlyList<NotificationDto>> NotificationsAsync() =>
        (await GetAsync<NotificationPage>("/api/notifications?search=" + Uri.EscapeDataString("décision attendue"))).Items;

    private async Task<NodeSummary> NodeAsync(string dcId) =>
        (await GetAsync<DatacenterOverviewDto>($"/api/datacenters/{dcId}/overview")).Nodes.Single(n => n.Name == Node);

    private async Task<IReadOnlyList<GuestSummary>> GuestsAsync(string dcId) =>
        (await GetAsync<DashboardDto>($"/api/dashboard?datacenterId={dcId}")).Guests;

    private Task<AuditPage> AuditAsync(string query) => GetAsync<AuditPage>("/api/audit?" + query);

    /// <summary>
    ///     Update of <see cref="ConsoleNode" /> through the console, played directly by the runner (the wizard never offers it with a
    ///     token): UPID returned, output kept, or the manual action requested.
    /// </summary>
    private async Task<(string? Upid, List<string> Output, JobManualActionRequiredException? Manual)> RunConsoleAsync(DatacenterDto dc, List<NodeUpgradeDto?>? progress = null)
    {
        DatacenterRecord record;
        await using (var scope = _Api.Services.CreateAsyncScope())
            record = (await scope.ServiceProvider.GetRequiredService<IDatacenterRepository>().GetAsync(dc.Id, CancellationToken.None))!;
        var output = new List<string>();
        var context = new JobStepContext("console", 0, _ => Task.CompletedTask, lines =>
        {
            lock (output)
                output.AddRange(lines);
            return Task.CompletedTask;
        }, nodeUpgrade: update =>
        {
            progress?.Add(update);
            return Task.CompletedTask;
        });
        try
        {
            var upid = await _Api.Services.GetRequiredService<NodeUpgradeRunner>()
                .ConsoleAsync(record, ConsoleNode, AppUser.System, context, CancellationToken.None);
            return (upid, output, null);
        }
        catch (JobManualActionRequiredException ex)
        {
            return (null, output, ex);
        }
    }

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private Task<T> PostAsync<T>(string url) => _Client.PostDataAsync<T>(url);

    private static string Failures(JobDto job) =>
        string.Join(" ; ", job.Phases.Where(p => p.Message is not null).Select(p => $"[{p.Label}] {p.Message}")
            .Concat(job.Steps.Where(s => s.State is JobState.Error or JobState.Warning).Select(s => $"{s.Label} : {s.Message}")));
}
