using System.Net.Http.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using System.Globalization;
using Entities.Resources;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Node maintenance and a VM that cannot leave for lack of RAM under the reserve, against the fake Proxmox: the preview detects it and
///     offers the host where to move it anyway; once chosen, it leaves, reserve ignored, and the audit says so; the evacuation migrates with
///     the maintenance reserve (that of its plan), not that of long-term placements.
/// </summary>
[TestFixture]
public sealed class MaintenanceStuckIntegrationTests
{
    // 24 GiB nodes: dev-front-01 (pve-node-01) only fits on pve-node-02 by going beyond the reserve.
    private const string Node = "pve-node-01";
    private const string Stuck = "dev-front-01";

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync(o => o with { NodeMemoryGb = 24, CephFlags = [], CephRecovery = TimeSpan.Zero });


        _Client = _Factory.CreateClient();
    }

    [SetUp]
    public async Task SetUp()
    {
        await _Factory.ResetSharedAsync();
        // Placement counts the footprint on the host (allocated RAM): the node's running VMs (100 to 114, containers 200 to 202) get an
        // allocated RAM equal to their original used RAM, to keep the case "stuck under the reserve, fallback host pve-node-02" on
        // 24 GB nodes. Before any reading: no cache keeps the old sizes.
        var state = _Factory.FakePveState;
        foreach (var (type, vmId) in Enumerable.Range(100, 15).Select(id => ("qemu", id)).Concat(Enumerable.Range(200, 3).Select(id => ("lxc", id))))
        {
            Wilco.FakePve.FakeGuest fake;
            try
            {
                fake = state.Guest(Node, type, vmId);
            }
            catch (Wilco.FakePve.FakePveException)
            {
                continue; // on another node
            }
            if (fake.Status == GuestStatuses.Running)
                fake.Config["memory"] = Math.Max(256, fake.Mem >> 20).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    private Task<MaintenancePreviewDto> PreviewAsync(string query = "") =>
        GetAsync<MaintenancePreviewDto>($"/api/datacenters/{_Datacenter.Id}/maintenance/{Node}/preview?operations={(int)MaintenanceOperations.Evacuate}{query}");

    [Test]
    public async Task Preview_WhenAVmHasNoRoomUnderTheReserve_ShouldDetectItAndOfferTheHostThatCouldHoldIt()
    {
        var preview = await PreviewAsync();
        var stuck = MaintenanceStuckRules.Stuck(preview.Guests).Single(g => g.Name == Stuck);

        Assert.Multiple(() =>
        {
            Assert.That(stuck.Migratable, Is.False, "elle ne part pas sous la réserve");
            Assert.That(stuck.ForceTarget, Is.EqualTo("pve-node-02"), "l'hôte où la déplacer quand même");
            Assert.That(MaintenanceStuckRules.Choices(stuck.ForceTarget).Select(c => c.Id), Is.EqualTo(new[]
            {
                MaintenanceStuckRules.Move, MaintenanceStuckRules.Shutdown, MaintenanceStuckRules.Ignore, MaintenanceStuckRules.Stop
            }), "les quatre choix de la fenêtre");
            // The "will be tried" line of the checks, and the VM said "tried" (diagram, table, map), never "blocks".
            Assert.That(stuck.Tried, Is.True, "rien de choisi : le passage la tente");
            Assert.That(MaintenanceBlockerRules.Outcome(stuck, false), Is.EqualTo(MaintenanceBlockerOutcome.Tried));
            Assert.That(preview.Checks.Any(c => c.Message.Contains(Stuck, StringComparison.Ordinal) && c.Status == MaintenanceCheckStatus.Info), Is.True,
                "la vérification dit la même chose");
        });
    }

    /// <summary>Opening the logs reads the errors of each VM: one without an agent is said, nothing is sent and no failure is audited.</summary>
    [Test]
    public async Task ReadErrors_WhenNoAgentAnswers_ShouldSayItWithoutAFailureInTheAudit()
    {
        var vm = (await PreviewAsync()).Guests.First(g => g.Type == GuestType.Qemu && g.Name == Stuck);
        var fake = _Factory.FakePveState.Guest(Node, "qemu", vm.VmId);
        var agent = fake.Config.GetValueOrDefault("agent");
        fake.Config["agent"] = "0";

        using var response = await _Client.GetAsync($"/api/datacenters/{_Datacenter.Id}/guests/{vm.VmId}/errors");
        var body = await response.Content.ReadAsStringAsync();
        fake.Config["agent"] = agent ?? "1";
        var audit = (await GetAsync<AuditPage>($"/api/audit?datacenterId={_Datacenter.Id}&action={AuditActions.GuestCommand}&pageSize=50")).Items;

        Assert.Multiple(() =>
        {
            Assert.That((int)response.StatusCode, Is.EqualTo(400), body);
            Assert.That(body, Does.Contain("agent QEMU absent"));
            Assert.That(audit, Is.Empty);
        });
    }

    [Test]
    public async Task Simulate_WhenEvacuatingAndAVmIsTriedAtItsTurn_ShouldNameItOnceOnItsOwnLine()
    {
        // In "Evacuate", "VMs that cannot migrate" named the VM in its text, then the VM had its line.
        var simulation = await PostAsync<ClusterSimulationDto>($"/api/datacenters/{_Datacenter.Id}/maintenance/{Node}/simulate",
            new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate });
        var preview = await PreviewAsync();

        Assert.Multiple(() =>
        {
            Assert.That(preview.Checks.Any(c => c.Message.Contains(Stuck, StringComparison.Ordinal) && c.Mentions.Contains(Stuck)), Is.True,
                "la vérification de l'aperçu la nomme toujours");
            Assert.That(simulation.Lines.Count(l => l.Label.StartsWith(Stuck + " (", StringComparison.Ordinal)), Is.EqualTo(1), "sa ligne");
            Assert.That(simulation.Lines.Where(l => l.Label == Messages.Maintenance_Check_NonMigratable && l.Reason.Contains(Stuck, StringComparison.Ordinal)), Is.Empty,
                "pas une 2e fois dans « VM non migrables »");
        });
    }

    [Test]
    public async Task Preview_WhenTheNodeRebootsAndAVmHasNoRoomUnderTheReserve_ShouldAskTheChoiceEverywhere()
    {
        // "Offer the choice": full cycle, nothing chosen; neither "tried" nor "blocks" decided silently.
        var preview = await GetAsync<MaintenancePreviewDto>(
            $"/api/datacenters/{_Datacenter.Id}/maintenance/{Node}/preview?operations={(int)(MaintenanceOperations.Evacuate | MaintenanceOperations.Reboot)}&reboot=Always");
        var stuck = preview.Guests.Single(g => g.Name == Stuck);

        Assert.Multiple(() =>
        {
            Assert.That(stuck.Tried, Is.False, "le nœud redémarre : le passage ne la tente pas");
            Assert.That(stuck.ChoiceAsked, Is.True, "le choix est posé");
            Assert.That(MaintenanceBlockerRules.Outcome(stuck, false), Is.EqualTo(MaintenanceBlockerOutcome.Asked));
            Assert.That(MaintenanceBlockerRules.Choices(stuck.Blocker, stuck.ForceTarget is not null, nodeGoesDown: true), Is.EqualTo(new[]
            {
                MaintenanceStuckRules.Move, MaintenanceStuckRules.Shutdown
            }));
            Assert.That(preview.Checks.Any(c => c.Code == MaintenancePlanner.NonMigratableCode && c.Status == MaintenanceCheckStatus.Blocking
                                               && c.Message.Contains(Stuck, StringComparison.Ordinal) && c.Message.Contains('?', StringComparison.Ordinal)), Is.True,
                "la vérification pose la même question, le lancement attend le choix");
        });
    }

    [Test]
    public async Task Preview_WhenTheVmIsMovedAnyway_ShouldPlanItOnTheFreestHostAndStopAskingAboutIt()
    {
        var stuck = (await PreviewAsync()).Guests.Single(g => g.Name == Stuck);

        var chosen = await PreviewAsync($"&moveAnywayVmIds={stuck.VmId}");
        var guest = chosen.Guests.Single(g => g.VmId == stuck.VmId);
        var shutDown = await PreviewAsync($"&shutdownVmIds={stuck.VmId}");

        Assert.Multiple(() =>
        {
            Assert.That(guest, Has.Property(nameof(MaintenanceGuestDto.Migratable)).True.And.Property(nameof(MaintenanceGuestDto.MoveAnyway)).True);
            Assert.That(guest.Target, Is.EqualTo("pve-node-02"));
            Assert.That(MaintenanceStuckRules.Stuck(chosen.Guests).Select(g => g.VmId), Does.Not.Contain(stuck.VmId), "plus de question");
            Assert.That(shutDown.Guests.Single(g => g.VmId == stuck.VmId).ShutdownChosen, Is.True, "ou éteinte pendant la mise à jour");
            Assert.That(MaintenanceStuckRules.Stuck(shutDown.Guests).Select(g => g.VmId), Does.Not.Contain(stuck.VmId));
        });
    }

    [Test]
    public async Task Start_WhenTheVmIsMovedAnyway_ShouldMigrateItBeyondTheReserveAndAuditIt()
    {
        var stuck = (await PreviewAsync()).Guests.Single(g => g.Name == Stuck);

        var started = await PostAsync<JobDto>($"/api/datacenters/{_Datacenter.Id}/maintenance/{Node}",
            new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate, MoveAnywayVmIds = [stuck.VmId] });
        var done = await WaitJobAsync(started.Id);
        var moved = (await GetAsync<GuestDetailDto>($"/api/datacenters/{_Datacenter.Id}/guests/{stuck.VmId}")).Summary;
        var audit = (await GetAsync<AuditPage>($"/api/audit?datacenterId={_Datacenter.Id}&action={AuditActions.Migrate}&pageSize=50")).Items;

        Assert.Multiple(() =>
        {
            Assert.That(done.Steps.Where(s => s.Label.Contains(Stuck, StringComparison.Ordinal)).Select(s => s.State), Is.All.EqualTo(JobState.Ok),
                string.Join(" ; ", done.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));
            Assert.That(moved.Node, Is.EqualTo("pve-node-02"), "partie sur l'hôte le plus libre");
            Assert.That(audit.Where(a => a.EntityName == Stuck).Select(a => a.Details), Has.Some.Contains("réserve de RAM outrepassée"), "l'audit le dit");
        });
    }

    [TestCase(100, 99, null)]
    [TestCase(50, 99, "move-anyway")]
    [TestCase(50, 50, null)]
    public async Task Start_WhenTheVmHasNoRoomAndTheRequestShutsNonMigratableDown_ShouldTryItAtItsTurnAskAboveTheCeilingAndStopAtTheGuardRail(int ceiling, int guard,
        string? answer)
    {
        // Tried in turn on the RAM read again; under the question's cap, migrated; beyond it, ITS question ("Try anyway");
        // beyond the safeguard, nothing leaves: outside HA, a single choice remains ("Shut down", what the request said), applied without a question.
        var stuck = (await PreviewAsync()).Guests.Single(g => g.Name == Stuck);
        var keys = new[] { (MaintenanceSettings.AskCeilingPercent.Key, ceiling), (MaintenanceSettings.RamGuardPercent.Key, guard) };
        foreach (var (key, value) in keys)
        {
            using var set = await _Client.PutAsJsonAsync($"/api/settings/{key}", new SettingUpdateRequest { Value = value.ToString(CultureInfo.InvariantCulture) }, ApiFactory.Json);
            Assert.That(set.IsSuccessStatusCode, Is.True, await set.Content.ReadAsStringAsync());
        }

        try
        {
            var started = await PostAsync<JobDto>($"/api/datacenters/{_Datacenter.Id}/maintenance/{Node}",
                new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Return, NonMigratable = MaintenanceNonMigratable.Shutdown });
            var asked = new List<JobManualActionDto>();
            var done = await WaitJobAsync(started.Id, answer is null ? null : async waiting =>
            {
                // One question PER VM: each gets its answer.
                asked.Add(waiting.Manual!);
                using var resolve = await _Client.PostAsJsonAsync($"/api/jobs/{started.Id}/steps/{waiting.Index}/manual",
                    new JobManualRequest { Choice = waiting.Manual!.Choices.Any(c => c.Id == answer) ? answer : waiting.Manual.Choices[^1].Id }, ApiFactory.Json);
                Assert.That(resolve.IsSuccessStatusCode, Is.True, await resolve.Content.ReadAsStringAsync());
            });
            var audit = (await GetAsync<AuditPage>($"/api/audit?datacenterId={_Datacenter.Id}&action={AuditActions.Migrate}&pageSize=50")).Items;
            var steps = string.Join(" ; ", done.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}"));

            Assert.Multiple(() =>
            {
                // dev-sql-01 (local disks, without a chosen destination storage) fails as before: off topic here.
                Assert.That(done.Steps.Where(s => s.State == JobState.Error && (s.Label.Contains(Stuck, StringComparison.Ordinal)
                                                                               || s.Label.StartsWith(Messages.Maintenance_Reeval_Label.Split('(')[0], StringComparison.Ordinal))),
                    Is.Empty, steps);
                Assert.That(done.Steps.Select(s => s.Label), Has.None.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Step_Shutdown, Stuck, stuck.VmId)),
                    "plus éteinte d'office avant son tour");
                Assert.That(done.Steps.Select(s => s.Label), Has.Some.StartsWith(Messages.Maintenance_Reeval_Label.Split('(')[0]), steps);
                if (guard >= 99)
                    Assert.That(audit.Where(a => a.EntityName == Stuck && a.Success), Is.Not.Empty, "migrée par wilco, auditée");
                else
                    Assert.That(audit.Where(a => a.EntityName == Stuck && a.Success), Is.Empty, "garde-fou : rien ne part au-delà, sans question (job fini sans réponse)");
                if (answer is not null)
                {
                    var mine = asked.Where(m => m.Instruction.Contains(Stuck, StringComparison.Ordinal)).ToList();
                    Assert.That(mine, Has.Count.EqualTo(1), "une question pour cette VM, à son nom");
                    Assert.That(asked.Select(m => m.Instruction), Is.Unique, "une question par VM");
                    Assert.That(mine[0].Choices.Select(c => c.Id), Is.EqualTo(new[] { "move-anyway", "shutdown" }), "hors HA : pas « Laisser la HA »");
                    Assert.That(mine[0].Choices.Select(c => c.Hint), Has.None.Null, "l'explication sous chaque bouton");
                    Assert.That(mine[0].DefaultChoice, Is.EqualTo("shutdown"), "hors HA : le choix de la demande par défaut");
                    Assert.That(mine[0].DefaultAt - mine[0].RequestedAt, Is.EqualTo(TimeSpan.FromMinutes(15)), "maintenance.question.attente");
                }
            });
        }
        finally
        {
            foreach (var (key, _) in keys)
            {
                using var reset = await _Client.DeleteAsync($"/api/settings/{key}");
            }
        }
    }

    private Task<T> PostAsync<T>(string url, object body) => _Client.PostDataAsync<T>(url, body);

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private async Task<JobDto> WaitJobAsync(string id, Func<JobStepDto, Task>? answer = null)
    {
        var deadline = DateTime.UtcNow.AddSeconds(120);
        JobDto? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = await GetAsync<JobDto>($"/api/jobs/{id}");
            Assert.That(last.Phases.Any(p => p.AwaitingDecision), Is.False, $"suite suspendue : {string.Join(" ; ", last.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}"))}");
            if (last.IsFinished)
                return last;
            if (answer is not null && last.Steps.FirstOrDefault(s => s is { State: JobState.Waiting, Manual: { Choices.Count: > 0, Resolution: null } }) is { } waiting)
                await answer(waiting);
            await Task.Delay(200);
        }

        Assert.Fail($"Le job {id} n'est pas terminé à temps : {string.Join(" ; ", last?.Steps.Where(s => s.State is not (JobState.Ok or JobState.Pending)).Select(s => $"{s.Label} : {s.State} {s.Message}") ?? [])}");
        throw new InvalidOperationException("inaccessible");
    }
}
