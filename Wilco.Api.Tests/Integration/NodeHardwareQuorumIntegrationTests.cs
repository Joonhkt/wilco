using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>Shutdown of a host through its management card (IPMI) when the three-node cluster already has one down: quorum would be lost.</summary>
[TestFixture]
public sealed class NodeHardwareQuorumIntegrationTests
{
    private const string IpmiPassword = "mot-de-passe-ipmi";
    private const string RedfishPassword = "mot-de-passe-idrac";
    private const string Catalog = "BIOS|2.21.0|http://depot.test/bios-2.21.0.exe; PERC|52.30.0|http://depot.test/perc-52.30.0.exe";

    private WebApplication _Services = null!;
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [SetUp]
    public async Task SetUpAsync()
    {
        _Services = FakeServicesApp.Build(new FakeServicesOptions
        {
            SmtpPort = -1, Redfish = new FakeRedfishOptions { User = "root", Password = RedfishPassword, TaskDuration = TimeSpan.FromMilliseconds(200) },
            Ipmi = new FakeIpmiOptions { Port = 0, BindAddress = "127.0.0.1", Password = IpmiPassword }
        }, configure: builder => builder.WebHost.UseTestServer());
        await _Services.StartAsync();
        _Factory = new ApiFactory(extraServices: s => s.AddSingleton<Wilco.Api.Services.INodeShell>(sp =>
            new Wilco.Api.Services.SimulatedNodeShell(sp.GetRequiredService<Wilco.Api.Proxmox.IProxmoxClientFactory>())))
        {
            FakeServices = () => _Services.GetTestServer(),
            SavedSettings = new Dictionary<string, string>
            {
                [MaterielSettings.FirmwareCatalog.Key] = Catalog, [MaterielSettings.ReadAttempts.Key] = "1", [MaterielSettings.TaskPollSeconds.Key] = "1",
                [MaintenanceSettings.PollSeconds.Key] = "1", [MaintenanceSettings.GuardPollSeconds.Key] = "1"
            }
        };
        // Healthy Ceph with no flag: only what a test takes away counts.
        await _Factory.InitializeFakePveAsync(o => o with { CephFlags = [], CephRecovery = TimeSpan.Zero });
        _Client = _Factory.CreateClient();
    }

    [TearDown]
    public async Task TearDownAsync()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
        await _Services.DisposeAsync();
    }

    /// <summary>Test datacenter with three nodes, the first one down; the second, emptied of its VMs, is returned.</summary>
    private async Task<(DatacenterDto Datacenter, string Node)> OneNodeDownAsync()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var inventory = _Factory.Services.GetRequiredService<Wilco.Api.Services.IInventoryService>();
        var nodes = (await inventory.GetNodesAsync(await inventory.GetDatacenterAsync(dc.Id, CancellationToken.None), CancellationToken.None))
            .Select(n => n.Name).Order(StringComparer.Ordinal).ToList();
        Assert.That(nodes, Has.Count.EqualTo(3));
        // One node out of three already down: shutting down a second would cost the last one its quorum.
        _Factory.FakePveState.NodeCommand(nodes[0], "shutdown");
        _Factory.FakePveState.StopGuestsOn(nodes[1]);
        return (dc, nodes[1]);
    }

    [Test]
    public async Task UpdateFirmware_WhenTheRestartWouldBreakQuorum_ShouldRefuseBeforeAnyUpdate()
    {
        var (dc, node) = await OneNodeDownAsync();
        var card = new ManagementCardRequest { Kind = ManagementCardKind.Idrac, Address = $"http://bmc.test/{node}", Username = "root", Password = RedfishPassword };
        var saved = await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/nodes/{node}/hardware/card", card, ApiFactory.Json);
        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK), await saved.Content.ReadAsStringAsync());

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/nodes/{node}/hardware/firmware-update", new FirmwareUpdateRequest(), ApiFactory.Json);
        var raw = await response.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), raw);
            Assert.That(raw, Does.Contain("quorum"));
            Assert.That(_Services.Services.GetRequiredService<FakeRedfishState>().Get(node).Actions, Is.Empty, "aucune mise à jour posée");
        });
    }

    [Test]
    public async Task PowerOff_WhenANetworkChangeIsPendingOnTheNode_ShouldRefuseBeforeTouchingTheCard()
    {
        const string node = "pve-node-02";
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        _Factory.FakePveState.StopGuestsOn(node);
        _Factory.FakePveState.AddPendingNetworkForTest(node);
        var address = $"127.0.0.1:{_Services.Services.GetRequiredService<FakeIpmiServer>().Port}";
        var card = new ManagementCardRequest { Kind = ManagementCardKind.Ipmi, Address = address, Username = node, Password = IpmiPassword };
        Assert.That((await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/nodes/{node}/hardware/card", card, ApiFactory.Json)).StatusCode,
            Is.EqualTo(HttpStatusCode.OK));

        var response = await _Client.PostAsync($"/api/datacenters/{dc.Id}/nodes/{node}/hardware/power-off", null);
        var raw = await response.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), raw);
            Assert.That(raw, Does.Contain(node).And.Contain("réseau"));
            Assert.That(_Services.Services.GetRequiredService<FakeIpmiState>().Get(node).Actions, Is.Empty, "la carte n'est pas touchée");
        });
    }

    [Test]
    public async Task PowerOff_WhenPackagesAreInstalledByAnotherTool_ShouldRefuseUntilTheyEnd()
    {
        const string node = "pve-node-02";
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        await _Client.PostAsync("/api/node-ssh/key", null);
        Assert.That((await _Client.PostAsync($"/api/node-ssh/test/{dc.Id}/{node}", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        _Factory.FakePveState.StopGuestsOn(node);
        var maintenance = _Factory.Services.GetRequiredService<Wilco.Api.Services.IMaintenanceService>();
        var record = await _Factory.Services.GetRequiredService<Wilco.Api.Services.IInventoryService>().GetDatacenterAsync(dc.Id, CancellationToken.None);

        _Factory.FakePveState.PackagesBusy[node] = true;
        var busy = await maintenance.NodeStopRefusalAsync(record, node, CancellationToken.None);
        _Factory.FakePveState.PackagesBusy.Clear();
        var free = await maintenance.NodeStopRefusalAsync(record, node, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(busy, Does.Contain(node).And.Contain("paquets"));
            Assert.That(free, Is.Null);
        });
    }

    [Test]
    public async Task PowerOff_WhenTheNodeLossWouldBreakQuorum_ShouldRefuseBeforeTouchingTheCard()
    {
        var (dc, node) = await OneNodeDownAsync();
        var address = $"127.0.0.1:{_Services.Services.GetRequiredService<FakeIpmiServer>().Port}";
        var card = new ManagementCardRequest { Kind = ManagementCardKind.Ipmi, Address = address, Username = node, Password = IpmiPassword };
        Assert.That((await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/nodes/{node}/hardware/card", card, ApiFactory.Json)).StatusCode,
            Is.EqualTo(HttpStatusCode.OK));

        var response = await _Client.PostAsync($"/api/datacenters/{dc.Id}/nodes/{node}/hardware/power-off", null);
        var raw = await response.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), raw);
            Assert.That(raw, Does.Contain("quorum"));
            Assert.That(_Services.Services.GetRequiredService<FakeIpmiState>().Get(node).Actions, Is.Empty, "la carte n'est pas touchée");
        });
    }

    [Test]
    public async Task PowerOff_WhenTheHoldOfTheQuorumCannotBeChecked_ShouldRefuseBeforeTouchingTheCard()
    {
        // Three nodes, all on: the quorum without one of them depends on a QDevice that does not answer.
        const string node = "pve-node-02";
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        _Factory.FakePveState.StopGuestsOn(node);
        await SaveIpmiAsync(dc, node);
        _Factory.FakePveState.UnreadablePath = "/cluster/config/qdevice";

        var (off, raw) = await PowerOffAsync(dc, node);

        Assert.Multiple(() =>
        {
            Assert.That(off, Is.EqualTo(HttpStatusCode.Conflict), raw);
            Assert.That(raw, Does.Contain("QDevice"));
            Assert.That(Ipmis.Get(node).Actions, Is.Empty);
        });
    }

    [Test]
    public async Task PowerOff_WhenPackagesAreStillBeingInstalledOnTheNode_ShouldRefuseUntilTheyAreDone()
    {
        const string node = "pve-node-02";
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        _Factory.FakePveState.StopGuestsOn(node);
        await SaveIpmiAsync(dc, node);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var ssh = _Factory.Services.GetRequiredService<Wilco.Api.Services.NodeSshService>();
        var record = await _Factory.Services.GetRequiredService<Wilco.Api.Services.IInventoryService>().GetDatacenterAsync(dc.Id, CancellationToken.None);
        var started = new TaskCompletionSource();
        var finish = new TaskCompletionSource();
        var upgrade = ssh.RunAsync(record, node, global::Entities.Services.NodeSshCommand.Upgrade, new Wilco.Api.Auth.AppUser("user:tester", "tester@example.com", [], null, null), async _ =>
        {
            started.TrySetResult();
            await finish.Task;
        }, CancellationToken.None);
        await Task.WhenAny(started.Task, upgrade).WaitAsync(TimeSpan.FromSeconds(30));

        var (off, raw) = await PowerOffAsync(dc, node);
        finish.SetResult();
        await upgrade;
        var (then, thenRaw) = await PowerOffAsync(dc, node);

        Assert.Multiple(() =>
        {
            Assert.That(off, Is.EqualTo(HttpStatusCode.Conflict), raw);
            Assert.That(raw, Does.Contain("paquets").And.Contain(node));
            Assert.That(then, Is.EqualTo(HttpStatusCode.OK), thenRaw);
            Assert.That(started.Task.IsCompleted, Is.True, "the packages were being installed");
        });
    }

    [Test]
    public async Task PowerOff_WhenAnotherNodeIsAlreadyBeingStopped_ShouldCountItAsDownAndRefuse()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        const string first = "pve-node-01", second = "pve-node-02";
        foreach (var node in new[] { first, second })
        {
            _Factory.FakePveState.StopGuestsOn(node);
            await SaveIpmiAsync(dc, node);
        }

        // The card has the order, the node is still online for Proxmox.
        var (sent, sentRaw) = await PowerOffAsync(dc, first);
        var (refused, raw) = await PowerOffAsync(dc, second);
        var preview = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/{second}/preview",
            new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Reboot, Reboot = MaintenanceRebootMode.Always }, ApiFactory.Json);
        var checks = (await preview.Content.ReadFromJsonAsync<ApiResponse<MaintenancePreviewDto>>(ApiFactory.Json))!.Data!.Checks;

        Assert.Multiple(() =>
        {
            Assert.That(sent, Is.EqualTo(HttpStatusCode.OK), sentRaw);
            Assert.That(refused, Is.EqualTo(HttpStatusCode.Conflict), raw);
            Assert.That(raw, Does.Contain("quorum"));
            Assert.That(Ipmis.Get(second).Actions, Is.Empty, "la carte du second n'est pas touchée");
            Assert.That(checks.Where(c => c.Status == MaintenanceCheckStatus.Blocking).Select(c => c.Message), Has.Some.Contains("quorum"),
                "la maintenance d'un autre nœud compte aussi celui qui s'éteint");
        });
    }

    [Test]
    public async Task UpdateFirmware_WhenAnotherNodeIsAlreadyBeingStopped_ShouldRefuseBeforeAnyUpdate()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        const string first = "pve-node-01", second = "pve-node-02";
        _Factory.FakePveState.StopGuestsOn(first);
        _Factory.FakePveState.StopGuestsOn(second);
        await SaveIpmiAsync(dc, first);
        await SaveIdracAsync(dc, second);
        await PowerOffAsync(dc, first);

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/nodes/{second}/hardware/firmware-update", new FirmwareUpdateRequest(), ApiFactory.Json);
        var raw = await response.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), raw);
            Assert.That(raw, Does.Contain("quorum"));
            Assert.That(Bmcs.Get(second).Actions, Is.Empty);
        });
    }

    [Test]
    public async Task PowerOff_WhenAMaintenanceOrAFirmwareUpdateRunsOnAnotherNode_ShouldRefuseAndNameIt()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        const string busy = "pve-node-01", other = "pve-node-02";
        _Factory.FakePveState.StopGuestsOn(other);
        await SaveIpmiAsync(dc, other);
        await SaveIdracAsync(dc, other + "-fw", other);
        var started = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/{busy}", new MaintenanceRequest
        {
            Operations = MaintenanceOperations.Prepare | MaintenanceOperations.Control, ManualOperations = MaintenanceOperations.Control
        }, ApiFactory.Json);
        var job = (await started.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!.Data!;

        var (firmware, firmwareRaw) = await UpdateAsync(dc, other);
        await SaveIpmiAsync(dc, other);
        var (off, raw) = await PowerOffAsync(dc, other);

        Assert.Multiple(() =>
        {
            Assert.That(off, Is.EqualTo(HttpStatusCode.Conflict), raw);
            Assert.That(raw, Does.Contain(busy), job.Title);
            Assert.That(Ipmis.Get(other).Actions, Is.Empty);
            Assert.That(firmware, Is.EqualTo(HttpStatusCode.Conflict), firmwareRaw);
            Assert.That(firmwareRaw, Does.Contain(busy), job.Title);
            Assert.That(Bmcs.Get(other + "-fw").Actions, Is.Empty);
        });
    }

    [Test]
    public async Task PowerOff_WhenCephIsAlreadyMissingANode_ShouldRefuseEvenIfTheQuorumHolds()
    {
        await _Factory.InitializeFakePveAsync(o => o with { CephFlags = [], CephRecovery = TimeSpan.Zero, NodeCount = 5 });
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        const string node = "pve-node-02";
        _Factory.FakePveState.NodeCommand("pve-node-01", "shutdown");
        _Factory.FakePveState.StopGuestsOn(node);
        await SaveIpmiAsync(dc, node);

        var (off, raw) = await PowerOffAsync(dc, node);

        Assert.Multiple(() =>
        {
            Assert.That(off, Is.EqualTo(HttpStatusCode.Conflict), raw);
            Assert.That(raw, Does.Contain("OSD").And.Not.Contain("quorum"));
            Assert.That(Ipmis.Get(node).Actions, Is.Empty);
        });
    }

    [Test]
    public async Task PowerCycle_WhenAMaintenanceRunsOnThisNode_ShouldRefuseAndNameIt()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        const string node = "pve-node-03";
        await SaveIpmiAsync(dc, node);
        var started = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/{node}", new MaintenanceRequest
        {
            Operations = MaintenanceOperations.Prepare | MaintenanceOperations.Control, ManualOperations = MaintenanceOperations.Control
        }, ApiFactory.Json);
        Assert.That(started.StatusCode, Is.EqualTo(HttpStatusCode.OK), await started.Content.ReadAsStringAsync());
        // Emptied, silent for Proxmox, on for its card: what a frozen node looks like.
        _Factory.FakePveState.StopGuestsOn(node);
        _Factory.FakePveState.NodeCommand(node, "shutdown");

        var response = await _Client.PostAsync($"/api/datacenters/{dc.Id}/nodes/{node}/hardware/power-cycle", null);
        var raw = await response.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), raw);
            Assert.That(raw, Does.Contain("aintenance"));
            Assert.That(Ipmis.Get(node).Actions, Is.Empty, "la carte n'est pas touchée");
        });
    }

    [Test]
    public async Task DrainThenUpdate_WhenTheRestartIsRetriedAfterAnotherNodeWentDown_ShouldNotResetTheHost()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var guest = (await _Client.GetDataAsync<DashboardDto>($"/api/dashboard?datacenterId={dc.Id}")).Guests
            .First(g => g is { IsRunning: true, Type: GuestType.Qemu, HaState: null });
        var node = guest.Node;
        _Factory.FakePveState.StopGuestsOn(node);
        using var pve = _Factory.CreateFakePveClient();
        (await pve.PostAsync($"api2/json/nodes/{node}/qemu/{guest.VmId}/status/start", null)).EnsureSuccessStatusCode();
        await SaveIdracAsync(dc, node);
        Bmcs.Get(node).RefusedResets = 1;
        var preview = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/{node}/preview",
            new MaintenanceRequest { Operations = MaintenanceOperations.All, Reboot = MaintenanceRebootMode.Always }, ApiFactory.Json);
        var arrivals = (await preview.Content.ReadFromJsonAsync<ApiResponse<MaintenancePreviewDto>>(ApiFactory.Json))!.Data!.ArrivalChoices
            .ToDictionary(c => c.Node, c => c.Storages[0].Storage, StringComparer.Ordinal);
        var start = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/nodes/{node}/hardware/firmware-update",
            new FirmwareUpdateRequest { Drain = true, ArrivalStorages = arrivals }, ApiFactory.Json);
        var body = await start.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);

        // The card refuses the restart; before "Fixed, try again", another node of the three goes down.
        var failed = await DoneUntilAsync(body.Data!.Id, j => j.Phases.Any(p => p.AwaitingDecision));
        Assert.That(failed.Steps.Where(s => s.State == JobState.Error).Select(s => s.Message), Has.Some.Contains("503").Or.Some.Contains("temporarily"),
            string.Join(" | ", failed.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));
        _Factory.FakePveState.NodeCommand(new[] { "pve-node-01", "pve-node-02", "pve-node-03" }.First(n => n != node), "shutdown");
        (await _Client.PostAsync($"/api/jobs/{failed.Id}/retry-phase", null)).EnsureSuccessStatusCode();
        // The phase keeps its "awaiting" flag during the new try: only the refusal written on the step says that it is over.
        var after = await DoneUntilAsync(failed.Id, j => j.Steps.Any(s => s.State == JobState.Error && s.Message?.Contains("quorum", StringComparison.Ordinal) == true)
                                                         || Bmcs.Get(node).Actions.Any(a => a.StartsWith("Reset", StringComparison.Ordinal)));

        Assert.Multiple(() =>
        {
            Assert.That(Bmcs.Get(node).Actions, Has.None.StartsWith("Reset"), "aucun redémarrage : le quorum serait perdu");
            Assert.That(after.Steps.Where(s => s.State == JobState.Error).Select(s => s.Message), Has.Some.Contains("quorum"),
                string.Join(" | ", after.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));
        });
    }

    private FakeRedfishState Bmcs => _Services.Services.GetRequiredService<FakeRedfishState>();

    private FakeIpmiState Ipmis => _Services.Services.GetRequiredService<FakeIpmiState>();

    private async Task SaveIpmiAsync(DatacenterDto dc, string node)
    {
        var address = $"127.0.0.1:{_Services.Services.GetRequiredService<FakeIpmiServer>().Port}";
        var card = new ManagementCardRequest { Kind = ManagementCardKind.Ipmi, Address = address, Username = node, Password = IpmiPassword };
        var saved = await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/nodes/{node}/hardware/card", card, ApiFactory.Json);
        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK), await saved.Content.ReadAsStringAsync());
    }

    private Task SaveIdracAsync(DatacenterDto dc, string node) => SaveIdracAsync(dc, node, node);

    private async Task SaveIdracAsync(DatacenterDto dc, string board, string node)
    {
        var card = new ManagementCardRequest { Kind = ManagementCardKind.Idrac, Address = $"http://bmc.test/{board}", Username = "root", Password = RedfishPassword };
        var saved = await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/nodes/{node}/hardware/card", card, ApiFactory.Json);
        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK), await saved.Content.ReadAsStringAsync());
    }

    private async Task<(HttpStatusCode Status, string Raw)> PowerOffAsync(DatacenterDto dc, string node)
    {
        var response = await _Client.PostAsync($"/api/datacenters/{dc.Id}/nodes/{node}/hardware/power-off", null);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task<(HttpStatusCode Status, string Raw)> UpdateAsync(DatacenterDto dc, string node)
    {
        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/nodes/{node}/hardware/firmware-update", new FirmwareUpdateRequest(), ApiFactory.Json);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>Answers "Done" to each manual action (guided HA maintenance, no SSH key in the tests) until the condition or the end of the job.</summary>
    private async Task<JobDto> DoneUntilAsync(string id, Func<JobDto, bool> condition)
    {
        var answered = new HashSet<int>();
        while (true)
        {
            var job = await _Client.WaitJobAsync(id, 150, j => j.IsFinished || condition(j)
                                                               || j.Steps.Any(s => s is { State: JobState.Waiting, Manual: not null } && !answered.Contains(s.Index)));
            if (job.IsFinished || condition(job) || job.Steps.FirstOrDefault(s => s is { State: JobState.Waiting, Manual: not null } && answered.Add(s.Index)) is not { } step)
                return job;
            (await _Client.PostAsJsonAsync($"/api/jobs/{id}/steps/{step.Index}/manual", new JobManualRequest { Resolution = JobManualResolution.Done }, ApiFactory.Json)).Dispose();
        }
    }
}
