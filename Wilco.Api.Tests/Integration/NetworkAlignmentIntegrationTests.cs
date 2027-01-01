using System.Net;
using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>"Align names" against the fake Proxmox: proposal, application (bridge recreated, applied, card plugged back), failure → cancellation, arming.</summary>
[TestFixture]
public sealed class NetworkAlignmentIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: ApiFactory.NodeShell);
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
    }

    [SetUp]
    public Task SetUp() => _Factory.ResetAsync();

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    /// <summary>The last node names "vmbr7" the bridge the others name "vmbr1", and a VM is plugged into it.</summary>
    private async Task<(DatacenterDto Dc, string Node, int VmId)> MisnamedAsync(DatacenterProtection protection, bool joined = true)
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, protection);
        if (joined)
            await _Factory.JoinNodesAsync(_Client, dc.Id);
        var node = (await GetAsync<NetworkAlignmentDto>($"/api/datacenters/{dc.Id}/network-alignment")).Nodes[^1];
        _Factory.FakePveState.RenameBridgeForTest(node, "vmbr1", "vmbr7");
        // A node that carries VMs under HA refuses any change of its network.
        _Factory.FakePveState.ClearHaForTest();
        var vmId = _Factory.FakePveState.AttachGuestForTest(node, "vmbr7");
        return (dc, node, vmId);
    }

    [Test]
    public async Task Get_WhenOneNodeNamesABridgeDifferently_ShouldProposeTheMajorityNameAndTheGuest()
    {
        var (dc, node, vmId) = await MisnamedAsync(DatacenterProtection.Test);

        var proposal = await GetAsync<NetworkAlignmentDto>($"/api/datacenters/{dc.Id}/network-alignment");

        var change = proposal.Changes.Single();
        Assert.That((change.Node, change.From, change.To, change.Excluded, change.Guests.Single().VmId), Is.EqualTo((node, "vmbr7", "vmbr1", (string?)null, vmId)));
    }

    [Test]
    public async Task Apply_WhenAPickIsValid_ShouldRecreateTheBridgeApplyAndRewireTheGuest()
    {
        var (dc, node, vmId) = await MisnamedAsync(DatacenterProtection.Test);

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/network-alignment/apply",
            new NetworkAlignmentApplyRequest { Changes = [new NetworkAlignmentPick(node, "vmbr7", "vmbr1")] });
        var done = await WaitAsync(job.Id);
        var after = await GetAsync<NetworkAlignmentDto>($"/api/datacenters/{dc.Id}/network-alignment");
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.NetworkAlign}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", done.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));
            Assert.That(after.Changes, Is.Empty, "aligné");
            Assert.That(_Factory.FakePveState.Network(node).Single(i => Equals(i["iface"], "vmbr1"))["mtu"], Is.EqualTo(9000), "configuration recopiée");
            Assert.That(_Factory.FakePveState.Guest(node, "qemu", vmId).Config["net1"], Does.Contain("bridge=vmbr1"));
            Assert.That(audit.Items.Where(e => e.Success).Select(e => e.Details),
                Has.Some.StartsWith($"DELETE nodes/{node}/network/vmbr7").And.Some.StartsWith($"POST nodes/{node}/network iface=vmbr1")
                    .And.Some.EqualTo($"PUT nodes/{node}/network").And.Some.StartsWith($"PUT nodes/{node}/qemu/{vmId}/config net1="));
        });
    }

    [Test]
    public async Task Apply_WhenTheReloadFailsAfterTheFileIsReplaced_ShouldRollBackForReal()
    {
        var (dc, node, vmId) = await MisnamedAsync(DatacenterProtection.Test);
        _Factory.FakePveState.FailNetworkApply.Add(node);

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/network-alignment/apply",
            new NetworkAlignmentApplyRequest { Changes = [new NetworkAlignmentPick(node, "vmbr7", "vmbr1")] });
        var done = await WaitAsync(job.Id);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.NetworkAlign}&datacenterId={dc.Id}");
        var names = _Factory.FakePveState.Network(node).Select(i => i["iface"]).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.Not.EqualTo(JobState.Ok));
            Assert.That(_Factory.FakePveState.HasPendingNetwork(node), Is.False, "rien en attente");
            Assert.That(names, Does.Contain("vmbr7").And.Not.Contain("vmbr1"), "ancien pont recréé, nouveau retiré, réappliqué");
            Assert.That(_Factory.FakePveState.Network(node).Single(i => Equals(i["iface"], "vmbr7"))["mtu"], Is.EqualTo(9000), "configuration d'avant");
            Assert.That(_Factory.FakePveState.Guest(node, "qemu", vmId).Config["net1"], Does.Contain("bridge=vmbr7"), "VM non touchée");
            Assert.That(_Factory.FakePveState.HasNetGuard(node), Is.False, "retour fait : minuterie arrêtée");
            Assert.That(audit.Items.Any(e => e.Success), Is.True);
        });
    }

    [Test]
    public async Task Apply_WhenTheNodeHasNoMaintenanceKey_ShouldRefuseBeforeAnyWrite()
    {
        var (dc, node, vmId) = await MisnamedAsync(DatacenterProtection.Test, joined: false);

        using var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/network-alignment/apply",
            new NetworkAlignmentApplyRequest { Changes = [new NetworkAlignmentPick(node, "vmbr7", "vmbr1")] }, ApiFactory.Json);
        var said = await response.Content.ReadAsStringAsync();
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.NetworkAlign}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), said);
            Assert.That(said, Does.Contain(node));
            Assert.That(audit.Items.Select(e => e.Success), Is.EqualTo(new[] { false }), "refus noté, rien d'écrit");
            Assert.That(_Factory.FakePveState.HasPendingNetwork(node), Is.False);
            Assert.That(_Factory.FakePveState.Guest(node, "qemu", vmId).Config["net1"], Does.Contain("bridge=vmbr7"));
        });
    }

    [Test]
    public async Task Apply_WhenTheNodeAlreadyHasPendingChanges_ShouldExcludeAndRefuse()
    {
        var (dc, node, _) = await MisnamedAsync(DatacenterProtection.Test);
        _Factory.FakePveState.AddPendingNetworkForTest(node);

        var proposal = await GetAsync<NetworkAlignmentDto>($"/api/datacenters/{dc.Id}/network-alignment");
        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/network-alignment/apply",
            new NetworkAlignmentApplyRequest { Changes = [new NetworkAlignmentPick(node, "vmbr7", "vmbr1")] }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(proposal.Changes.Single().Excluded, Is.Not.Null, "changements saisis à la main en attente");
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(_Factory.FakePveState.HasPendingNetwork(node), Is.True, "les changements de la personne restent en attente");
        });
    }

    [Test]
    public async Task Apply_WhenTheProductionDatacenterIsNotArmed_ShouldRefuseAndAudit()
    {
        var (dc, node, _) = await MisnamedAsync(DatacenterProtection.Production);

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/network-alignment/apply",
            new NetworkAlignmentApplyRequest { Changes = [new NetworkAlignmentPick(node, "vmbr7", "vmbr1")] }, ApiFactory.Json);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.NetworkAlign}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(audit.Items.Select(e => e.Success), Is.EqualTo(new[] { false }));
            Assert.That(_Factory.FakePveState.HasPendingNetwork(node), Is.False);
        });
    }

    [Test]
    public async Task Apply_WhenTheTargetIsTakenOrExcluded_ShouldRefuseBeforeAnyWrite()
    {
        var (dc, node, _) = await MisnamedAsync(DatacenterProtection.Test);

        var taken = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/network-alignment/apply",
            new NetworkAlignmentApplyRequest { Changes = [new NetworkAlignmentPick(node, "vmbr7", "vmbr0")] }, ApiFactory.Json);
        var management = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/network-alignment/apply",
            new NetworkAlignmentApplyRequest { Changes = [new NetworkAlignmentPick(node, "vmbr0", "vmbr9")] }, ApiFactory.Json);

        Assert.That((taken.StatusCode, management.StatusCode), Is.EqualTo((HttpStatusCode.Conflict, HttpStatusCode.Conflict)));
    }

    private Task<T> PostAsync<T>(string url, object body) => _Client.PostDataAsync<T>(url, body);

    private Task<JobDto> WaitAsync(string id) => _Client.PollJobAsync(id, 60, j => j.IsFinished || j.State == JobState.Waiting);

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    [Test]
    public async Task Apply_WhenChangesContainsNull_ShouldRefuseWith400()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        using var content = new StringContent("{\"changes\":[null]}", System.Text.Encoding.UTF8, "application/json");

        using var response = await _Client.PostAsync($"/api/datacenters/{dc.Id}/network-alignment/apply", content);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task Cancel_WhenAlignmentRunning_ShouldRefuse()
    {
        var (dc, node, _) = await MisnamedAsync(DatacenterProtection.Test);
        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/network-alignment/apply",
            new NetworkAlignmentApplyRequest { Changes = [new NetworkAlignmentPick(node, "vmbr7", "vmbr1")] });

        // Fake Proxmox silent right after the launch: the alignment can no longer advance, so it is still running at the time of the cancellation,
        // whatever the machine load. The cancellation has a short timeout: refused, it does not touch Proxmox; accepted by mistake, it
        // would stay blocked on the silent fake, and the test fails quickly instead of waiting for the client timeout. Already finished before the
        // silence: the refusal no longer shows (not a failure of the code).
        HttpResponseMessage cancel;
        _Factory.FakePveState.Hold();
        try
        {
            if ((await _Client.GetDataAsync<JobDto>($"/api/jobs/{job.Id}")).IsFinished)
                Assert.Inconclusive("L'alignement était déjà fini avant l'annulation.");
            using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(10 * ApiFactory.SlowMachineFactor));
            cancel = await _Client.PostAsync($"/api/datacenters/{dc.Id}/nodes/{node}/network-edit/cancel", null, patience.Token);
        }
        finally
        {
            _Factory.FakePveState.Release();
        }

        using var cancelResponse = cancel;
        var done = await WaitAsync(job.Id);

        Assert.Multiple(() =>
        {
            Assert.That(cancel.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(done.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", done.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));
        });
    }
}
