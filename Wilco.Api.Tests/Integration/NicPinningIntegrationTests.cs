using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Mvc.Testing;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     "Pin and restart" against the fake Proxmox: proposal of the cards, pinning through the SSH key then node maintenance (name read
///     again on return), failure of a node → stop without touching the next one, arming.
/// </summary>
[TestFixture]
public sealed class NicPinningIntegrationTests
{
    /// <summary>API clock: real time, accelerated only for waiting on a node that does not come back (see that test).</summary>
    private readonly ScalableTimeProvider _Clock = new();
    private ApiFactory _Factory = null!;
    /// <summary>Server served with <see cref="_Clock" />: client and services use it.</summary>
    private WebApplicationFactory<Program> _Api = null!;
    private HttpClient _Client = null!;

    // One API for the whole class (maintenance SSH key played by the fake Proxmox: no SSH connection), reset before each test.
    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync(o => o with { CephFlags = [], CephRecovery = TimeSpan.Zero });
        _Api = _Factory.WithClock(_Clock);
        _Client = _Api.CreateClient();
    }

    [SetUp]
    public async Task SetUp()
    {
        _Clock.Reset();
        await _Factory.ResetSharedAsync(_Api);
        Assert.That((await _Client.PutAsJsonAsync($"/api/settings/{MaintenanceSettings.PollSeconds.Key}", new SettingUpdateRequest { Value = "1" })).StatusCode,
            Is.EqualTo(HttpStatusCode.OK));
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Api.DisposeAsync();
        await _Factory.DisposeAsync();
    }

    /// <summary>The eno3 card is called ens18 (then ens19…) on the last nodes; SSH key installed and nodes tried.</summary>
    private async Task<(DatacenterDto Dc, IReadOnlyList<string> Nodes)> MisnamedAsync(DatacenterProtection protection, int count = 1)
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, protection);
        var nodes = (await GetAsync<NetworkAlignmentDto>($"/api/datacenters/{dc.Id}/network-alignment")).Nodes;
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var node in nodes)
            Assert.That((await PostAsync<NodeSshTestDto>($"/api/node-ssh/test/{dc.Id}/{node}", new { })).Success, Is.True, node);
        var misnamed = nodes.Skip(nodes.Count - count).ToList();
        // A different name per renamed node: eno3 remains the target name (on a tie, the first in order).
        for (var i = 0; i < misnamed.Count; i++)
            _Factory.FakePveState.RenameCardForTest(misnamed[i], "eno3", $"ens{18 + i}");
        return (dc, misnamed);
    }

    [Test]
    public async Task Get_WhenACardIsNamedDifferently_ShouldProposeThePinWithItsCommand()
    {
        var (dc, nodes) = await MisnamedAsync(DatacenterProtection.Test);

        var card = (await GetAsync<NetworkAlignmentDto>($"/api/datacenters/{dc.Id}/network-alignment")).Cards.Single();

        Assert.That((card.Node, card.From, card.To, card.Excluded, card.Command),
            Is.EqualTo((nodes[0], "ens18", "eno3", (string?)null, "pve-network-interface-pinning generate --interface ens18 --target-name eno3")));
    }

    [Test]
    public async Task Pin_WhenTheNodeIsValid_ShouldPinRestartAndFindTheNewName()
    {
        var (dc, nodes) = await MisnamedAsync(DatacenterProtection.Test);

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/network-alignment/nic-pin", new NicPinRequest { Nodes = nodes });
        var done = await WaitAsync(job.Id);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.NicPinning}&datacenterId={dc.Id}");
        var names = _Factory.FakePveState.Network(nodes[0]).Select(i => (string?)i["iface"]).ToList();

        Assert.Multiple(() =>
        {
            // Possible warning: the fake Proxmox Ceph in HEALTH_WARN (harmless); no step failed.
            Assert.That(done.State, Is.AnyOf(JobState.Ok, JobState.Warning));
            Assert.That(done.Steps.Where(s => s.State == JobState.Error), Is.Empty, string.Join(" ; ", done.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));
            Assert.That(names, Does.Contain("eno3").And.No.Contain("ens18"), "nom pris au redémarrage");
            Assert.That(audit.Items.Select(e => e.Success), Is.EqualTo(new[] { true }));
        });
    }

    [Test]
    public async Task Pin_WhenOnlyOneNodeIsChosenAndTheOthersCannotBeEmptied_ShouldPlanAndEmptyThatNodeOnly()
    {
        // Nodes too small: emptying any node is impossible, except the pinned one (its VMs stopped); the others are only targets.
        await _Factory.InitializeFakePveAsync(o => o with { CephFlags = [], CephRecovery = TimeSpan.Zero, NodeMemoryGb = 1 });
        var (dc, nodes) = await MisnamedAsync(DatacenterProtection.Test);
        _Factory.FakePveState.StopGuestsOnForTest(nodes[0]);
        var rolling = await GetAsync<ClusterUpdatePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/cluster/preview?action=Reboot");

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/network-alignment/nic-pin", new NicPinRequest { Nodes = nodes });
        var done = await WaitAsync(job.Id);
        var others = rolling.Nodes.Select(n => n.Node).Where(n => n != nodes[0]).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(rolling.Plan?.Steps.Select(s => s.Node), Is.EquivalentTo(rolling.Nodes.Select(n => n.Node)), "redémarrage tournant : les 3 nœuds");
            Assert.That(rolling.Plan?.Verdict, Is.EqualTo(ClusterPlanVerdict.Impossible), "redémarrage tournant impossible");
            Assert.That(done.Phases.Select(p => p.Group).OfType<string>().Distinct(), Is.EqualTo(new[] { nodes[0] }), "seul le nœud coché");
            // Started (plan possible); nodes too small to go through to the end: only what the job plans counts.
            Assert.That(done.Steps.Where(s => s.State == JobState.Error), Is.Empty, string.Join(" ; ", done.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));
            Assert.That(done.Steps.Select(s => s.Label), Has.Some.EqualTo(F(Messages.Maintenance_Check_Node, nodes[0])));
            Assert.That(done.Steps.Select(s => s.Label), Has.None.AnyOf(others.SelectMany(n => new[]
                { F(Messages.Maintenance_Check_Node, n), F(Messages.Maintenance_Step_Reboot, n) }).ToArray()), "autres nœuds ni vidés ni redémarrés");
        });
    }

    [Test]
    public async Task Pin_WhenTheFirstNodeFails_ShouldStopWithoutTouchingTheNextOne()
    {
        var (dc, nodes) = await MisnamedAsync(DatacenterProtection.Test, count: 2);
        _Factory.FakePveState.FailNicPinOn.Add(nodes[0]);

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/network-alignment/nic-pin", new NicPinRequest { Nodes = nodes });
        var stopped = await WaitAsync(job.Id);
        var pinned = _Factory.FakePveState.NicPinSsh(nodes[1], "nic-pin-check")!.Output;

        Assert.Multiple(() =>
        {
            Assert.That(stopped.State, Is.Not.EqualTo(JobState.Ok));
            Assert.That(stopped.Steps.Where(s => s.State == JobState.Error).Select(s => s.Message), Has.Some.Contain("ens18"));
            Assert.That(pinned, Is.EqualTo(new[] { "tool=1" }), "le nœud suivant n'est pas touché");
            Assert.That(_Factory.FakePveState.Network(nodes[1]).Select(i => (string?)i["iface"]), Does.Contain("ens19"));
        });
    }

    [Test]
    public async Task Pin_WhenTheNodeIsValid_ShouldPinAfterEmptyingAndCheckBeforeRestarting()
    {
        var (dc, nodes) = await MisnamedAsync(DatacenterProtection.Test);

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/network-alignment/nic-pin", new NicPinRequest { Nodes = nodes });
        var done = await WaitAsync(job.Id);
        int Index(string label) => done.Steps.Single(s => s.Label == label).Index;
        var (empty, pin, reboot) = (Index(F(Messages.Maintenance_Step_Empty, nodes[0])), Index(F(Messages.NicPin_Phase_Pin, nodes[0])),
            Index(F(Messages.Maintenance_Step_Reboot, nodes[0])));
        var pinStep = done.Steps.Single(s => s.Index == pin);

        Assert.Multiple(() =>
        {
            Assert.That(done.Steps.Where(s => s.State == JobState.Error), Is.Empty, string.Join(" ; ", done.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));
            Assert.That((pinStep.Phase, done.Steps.Single(s => s.Index == reboot).Phase), Is.EqualTo((done.Steps.Single(s => s.Index == empty).Phase, pinStep.Phase)),
                "épinglage dans la sous-tâche du redémarrage, après l'évacuation");
            Assert.That(empty < pin && pin < reboot, Is.True, "nœud vide, épinglage et contrôle, puis redémarrage");
            Assert.That(pinStep.Message, Is.EqualTo(F(Messages.NicPinVerify_Ok, nodes[0])));
            Assert.That(_Factory.FakePveState.NicPinUndone, Is.Empty);
        });
    }

    [Test]
    public async Task Pin_WhenTheCheckBeforeRestartFails_ShouldRollBackWithoutRestartingAndStopAfterBringingVmsBack()
    {
        var (dc, nodes) = await MisnamedAsync(DatacenterProtection.Test, count: 2);
        _Factory.FakePveState.BadNicPinVerifyOn.Add(nodes[0]);

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/network-alignment/nic-pin", new NicPinRequest { Nodes = nodes });
        var stopped = await WaitAsync(job.Id);
        var reboot = stopped.Steps.Single(s => s.Label == F(Messages.Maintenance_Step_Reboot, nodes[0]));
        var returned = stopped.Phases.Where(p => p.Group == nodes[0] && JobPhases.ShortLabel(p) == MaintenancePlanner.Label(MaintenanceOperations.Return))
            .SelectMany(p => stopped.Steps.Where(s => s.Phase == p.Index)).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(stopped.State, Is.Not.EqualTo(JobState.Ok));
            Assert.That(reboot.State, Is.EqualTo(JobState.Skipped), "jamais redémarré");
            Assert.That(_Factory.FakePveState.NicPinUndone, Is.EqualTo(new[] { $"{nodes[0]} ens18:eno3" }), "retour en arrière");
            Assert.That(returned.Where(s => s.State == JobState.Error), Is.Empty, "VM ramenées");
            Assert.That(stopped.Steps.Where(s => s.State == JobState.Error).Select(s => s.Message), Has.Some.Contain("10.0.0.12"));
            Assert.That(_Factory.FakePveState.NicPinSsh(nodes[0], "nic-pin-check")!.Output, Is.EqualTo(new[] { "tool=1" }));
            Assert.That(_Factory.FakePveState.NicPinSsh(nodes[1], "nic-pin-check")!.Output, Is.EqualTo(new[] { "tool=1" }), "nœud suivant pas touché");
        });
    }

    [Test]
    public async Task Pin_WhenTheInstallerPinIsStale_ShouldFixItAndRestart()
    {
        var (dc, nodes) = await MisnamedAsync(DatacenterProtection.Test);
        _Factory.FakePveState.StaleInstallerPins[nodes[0]] = "eno3";

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/network-alignment/nic-pin", new NicPinRequest { Nodes = nodes });
        var done = await WaitAsync(job.Id);

        Assert.Multiple(() =>
        {
            Assert.That(done.Steps.Where(s => s.State == JobState.Error), Is.Empty, string.Join(" ; ", done.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));
            Assert.That(_Factory.FakePveState.NicPinUndone, Is.Empty);
            Assert.That(_Factory.FakePveState.Network(nodes[0]).Select(i => (string?)i["iface"]), Does.Contain("eno3"));
        });
    }

    [Test]
    public async Task Pin_WhenTheInstallerPinIsStaleAndTheCheckFails_ShouldRollBackWithoutCallingItStillPinned()
    {
        var (dc, nodes) = await MisnamedAsync(DatacenterProtection.Test);
        _Factory.FakePveState.StaleInstallerPins[nodes[0]] = "eno3";
        _Factory.FakePveState.BadNicPinVerifyOn.Add(nodes[0]);

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/network-alignment/nic-pin", new NicPinRequest { Nodes = nodes });
        var stopped = await WaitAsync(job.Id);
        var errors = stopped.Steps.Where(s => s.State == JobState.Error).Select(s => s.Message).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(_Factory.FakePveState.NicPinUndone, Is.EqualTo(new[] { $"{nodes[0]} ens18:eno3" }), "retour en arrière");
            Assert.That(errors, Has.Some.Contain("10.0.0.12"), "vraie raison");
            Assert.That(errors, Has.None.Contain(F(Messages.NicPin_StillPinned, "eno3")), "le .link de l'installateur remis n'est pas un reste");
            Assert.That(_Factory.FakePveState.NicPinSsh(nodes[0], "nic-pin-check")!.Output, Is.EqualTo(new[] { "tool=1", "pinned=eno3", "stale=eno3" }));
        });
    }

    [Test]
    public async Task Pin_WhenTheNameIsNotTakenAfterRestart_ShouldStopBeforeBringingVmsBack()
    {
        var (dc, nodes) = await MisnamedAsync(DatacenterProtection.Test, count: 2);
        _Factory.FakePveState.IgnoreNicPinOn.Add(nodes[0]);

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/network-alignment/nic-pin", new NicPinRequest { Nodes = nodes });
        var stopped = await WaitAsync(job.Id);
        var back = stopped.Steps.Single(s => s.Label == F(Messages.NicPin_Phase_Verify, nodes[0]) && s.State == JobState.Error);

        Assert.Multiple(() =>
        {
            Assert.That(back.Message, Does.Contain("eno3"));
            Assert.That(_Factory.FakePveState.NicPinSsh(nodes[1], "nic-pin-check")!.Output, Is.EqualTo(new[] { "tool=1" }), "nœud suivant pas touché");
        });
    }

    [Test]
    public async Task Pin_WhenAnSdnVlanIsNotBackAfterRestart_ShouldStopTheJobWithoutBringingVmsBack()
    {
        var (dc, nodes) = await MisnamedAsync(DatacenterProtection.Test, count: 2);
        _Factory.FakePveState.LostVlanAfterPinOn.Add(nodes[0]);

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/network-alignment/nic-pin", new NicPinRequest { Nodes = [nodes[0]] });
        var stopped = await WaitAsync(job.Id);
        var back = stopped.Steps.Single(s => s.Label == F(Messages.NicPin_Phase_Verify, nodes[0]) && s.State == JobState.Error);

        Assert.Multiple(() =>
        {
            Assert.That(stopped.State, Is.EqualTo(JobState.Error));
            Assert.That(back.Message, Does.Contain("eno3.140"));
            Assert.That(stopped.Steps.Where(s => s.Phase > back.Phase && s.State == JobState.Ok), Is.Empty, "VM non ramenées, rien après");
            Assert.That(stopped.Steps.Select(s => s.Label), Has.None.EqualTo(F(Messages.Maintenance_Step_Reboot, nodes[1])), "seul le nœud coché redémarre");
        });
    }

    [Test]
    public async Task Pin_WhenTheNodeDoesNotComeBack_ShouldStopWithoutTouchingTheNextOne()
    {
        // Only very long wait of the class: API clock accelerated (back to real time on the next test).
        _Clock.Speed = 30;
        await ShouldStopWhenTheNodeDoesNotComeBackAsync();
    }

    private async Task ShouldStopWhenTheNodeDoesNotComeBackAsync()
    {
        var (dc, nodes) = await MisnamedAsync(DatacenterProtection.Test, count: 2);
        Assert.That((await _Client.PutAsJsonAsync($"/api/settings/{MaintenanceSettings.NodeReturnMinutes.Key}", new SettingUpdateRequest { Value = "2" })).StatusCode,
            Is.EqualTo(HttpStatusCode.OK));
        _Factory.FakePveState.NeverBackOn.Add(nodes[0]);

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/network-alignment/nic-pin", new NicPinRequest { Nodes = nodes });
        var stopped = await WaitAsync(job.Id, seconds: 300);

        Assert.Multiple(() =>
        {
            Assert.That(stopped.State, Is.Not.EqualTo(JobState.Ok));
            Assert.That(stopped.Steps.Where(s => s.State == JobState.Error).Select(s => s.Message), Has.Some.Contain(nodes[0]));
            Assert.That(_Factory.FakePveState.NicPinSsh(nodes[1], "nic-pin-check")!.Output, Is.EqualTo(new[] { "tool=1" }), "nœud suivant pas touché");
        });
    }

    [Test]
    public async Task Apply_WhenAPinningJobRuns_ShouldRefuse()
    {
        var (dc, nodes) = await MisnamedAsync(DatacenterProtection.Test);
        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/network-alignment/nic-pin", new NicPinRequest { Nodes = nodes });

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/network-alignment/apply",
            new NetworkAlignmentApplyRequest { Changes = [new NetworkAlignmentPick(nodes[0], "vmbr1", "vmbr2")] }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        await _Client.PostAsync($"/api/jobs/{job.Id}/cancel", null);
        await WaitAsync(job.Id);

        Assert.That(body!.Error?.Message, Does.Contain(F(Messages.NetworkAlign_MaintenanceRunning, job.Title)));
    }

    private static string F(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);

    [Test]
    public async Task Pin_WhenTheProductionDatacenterIsNotArmed_ShouldRefuseAndAudit()
    {
        var (dc, nodes) = await MisnamedAsync(DatacenterProtection.Production);

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/network-alignment/nic-pin", new NicPinRequest { Nodes = nodes }, ApiFactory.Json);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.NicPinning}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(audit.Items.Select(e => e.Success), Is.EqualTo(new[] { false }));
        });
    }

    [Test]
    public async Task Pin_WhenTheNodeHasNoCardToPin_ShouldRefuse()
    {
        var (dc, _) = await MisnamedAsync(DatacenterProtection.Test);

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/network-alignment/nic-pin", new NicPinRequest { Nodes = ["pve-inconnu"] }, ApiFactory.Json);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
    }

    private Task<T> PostAsync<T>(string url, object body) => _Client.PostDataAsync<T>(url, body);

    private Task<JobDto> WaitAsync(string id, int seconds = 150) => _Client.PollJobAsync(id, seconds, j => j.IsFinished || j.State == JobState.Waiting);

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);
}
