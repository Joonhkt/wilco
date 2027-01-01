using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Entities.Resources;
using Entities.Settings;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Cluster operations, end to end against the fake Proxmox: ordered full shutdown then restart (VMs kept, Ceph paused then
///     resumed, nodes powered off then on); addition of the spare node by the played SSH key (checks, pvecm add, arrival in the cluster).
/// </summary>
[TestFixture]
// One API per test: the class tests run in parallel, each on its instance (class too long in one piece).
[Parallelizable(ParallelScope.Children)]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Fabrique et client libérés par TearDown, un jeu par test.")]
public sealed class ClusterOpsIntegrationTests
{
    private ApiFactory _Factory = null!;
    /// <summary>Served server, clock 10 times faster (return waits, retries, intervals): client and services use it.</summary>
    private WebApplicationFactory<Program> _Api = null!;
    private HttpClient _Client = null!;

    [TearDown]
    public async Task TearDown()
    {
        _Client.Dispose();
        await _Api.DisposeAsync();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task ShutdownThenStart_ShouldStopEverythingInOrderAndBringBackWhatWasRunning()
    {
        // VMs under HA stopped like Proxmox: the request goes to the HA manager, the VM stops 3 s later.
        var dc = await SetUpAsync(o => o with { HaStopAfter = TimeSpan.FromSeconds(3) });
        var running = _Factory.FakePveState.RunningGuests();
        _Factory.FakePveState.SetStartupOrder(running[0], 1);
        _Factory.FakePveState.SetStartupOrder(running[1], 2);

        var before = await GetAsync<ClusterPowerDto>(Url(dc.Id));
        var refusedStart = await _Client.PostAsync($"{Url(dc.Id)}/start", null);
        var shutdown = await PostAsync<JobDto>($"{Url(dc.Id)}/shutdown");
        var off = await WaitAsync(shutdown.Id);
        Assert.That(off.State, Is.EqualTo(JobState.Ok), Summary(off));
        var stopped = await GetAsync<ClusterPowerDto>(Url(dc.Id));
        var haOff = _Factory.FakePveState.HaArmedState;
        var nodesOff = _Factory.FakePveState.NodeStates();
        var flagsOff = _Factory.FakePveState.CephFlags().Where(f => (int)f["value"]! == 1).Select(f => (string)f["name"]!).ToList();
        var again = await _Client.PostAsync($"{Url(dc.Id)}/shutdown", null);

        foreach (var (name, _) in nodesOff)
            _Factory.FakePveState.PowerOn(name);
        var start = await PostAsync<JobDto>($"{Url(dc.Id)}/start");
        var on = await WaitAsync(start.Id);
        var after = await GetAsync<ClusterPowerDto>(Url(dc.Id));
        var haOn = _Factory.FakePveState.HaArmedState;
        var flagsOn = _Factory.FakePveState.CephFlags().Where(f => (int)f["value"]! == 1).Select(f => (string)f["name"]!).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(before.Guests.Select(g => g.VmId), Is.EquivalentTo(running), "les VM en marche");
            Assert.That(before.Guests[^1].VmId, Is.EqualTo(running[0]), "ordre 1 arrêté en dernier");
            Assert.That(before.Guests[^2].VmId, Is.EqualTo(running[1]));
            Assert.That(before.Nodes, Has.Count.EqualTo(3));
            Assert.That(before.ShutdownBlocked, Is.Null);
            Assert.That(before.StartBlocked, Is.Not.Null, "rien à redémarrer");
            Assert.That(refusedStart.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(shutdown.Tool, Is.EqualTo(ToolIds.ClusterPower));
            Assert.That(off.State, Is.EqualTo(JobState.Ok), Summary(off));
            Assert.That((before.HaDisarm, stopped.HaDisarmed, haOff), Is.EqualTo((true, true, "disarmed")), "PVE 9.1 : HA désarmée avant d'éteindre");
            Assert.That((after.HaDisarmed, haOn), Is.EqualTo((false, "armed")), "HA réarmée à la remise en route");
            Assert.That(off.Phases[0].Label, Does.StartWith("Arrêter les VM (sans ordre)"));
            Assert.That(nodesOff.Select(n => n.Online), Is.All.False, "nœuds éteints");
            Assert.That(_Factory.FakePveState.GuestsStoppedWithTheirNode(), Is.Empty, "VM (HA comprises) vues arrêtées avant d'éteindre leur nœud");
            Assert.That(off.Phases.Select(p => p.Label), Does.Contain("Attendre la HA au repos"));
            Assert.That(flagsOff, Is.SupersetOf(Flags));
            Assert.That(stopped.StoppedAt, Is.Not.Null);
            Assert.That(stopped.Guests.Select(g => g.VmId), Is.EquivalentTo(running), "VM gardées");
            Assert.That(stopped.Guests[0].VmId, Is.EqualTo(running[0]), "ordre 1 relancé en premier");
            Assert.That(stopped.CephFlags, Is.EquivalentTo(Flags));
            Assert.That(stopped.Interrupted, Is.False, "arrêt allé au bout");
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "déjà arrêté");
            Assert.That(start.Title, Does.StartWith("Remise en route"), "nom distinct du redémarrage tournant");
            Assert.That(on.State, Is.EqualTo(JobState.Ok), Summary(on));
            Assert.That(_Factory.FakePveState.RunningGuests(), Is.SupersetOf(running), "VM relancées");
            Assert.That(flagsOn, Is.Empty, "flags de l'arrêt retirés");
            Assert.That(after.StoppedAt, Is.Null);
            Assert.That(after.ShutdownBlocked, Is.Null);
        });
    }

    [Test]
    public async Task Read_WhenAVmIsPausedOrUnknown_ShouldCountItAsRunningUnlessItsNodeIsOff()
    {
        var dc = await SetUpAsync(null);
        var state = _Factory.FakePveState;
        FakeGuest Fake(GuestSummary guest) => state.Guest(guest.Node, guest.Type == GuestType.Lxc ? "lxc" : "qemu", guest.VmId);
        var guests = (await GetAsync<DashboardDto>($"/api/dashboard?datacenterId={dc.Id}")).Guests.Where(g => g.IsRunning).ToList();
        var cut = guests.First(g => g.Node == "pve-node-02");
        var on = guests.Where(g => g.Node != cut.Node).Take(2).ToList();
        state.NodeCommand(cut.Node, "shutdown");
        Fake(on[0]).Status = "paused";
        Fake(on[1]).Status = "unknown";
        Fake(cut).Status = "unknown";

        var read = (await GetAsync<ClusterPowerDto>(Url(dc.Id))).Guests.Select(g => g.VmId).ToList();

        Assert.That((read.Contains(on[0].VmId), read.Contains(on[1].VmId), read.Contains(cut.VmId)), Is.EqualTo((true, true, false)));
    }

    [Test]
    public async Task Start_WhenANodeStaysOff_ShouldGoOnAsSoonAsQuorateAndSayItIsAbsent()
    {
        var dc = await SetUpAsync(null);
        var before = _Factory.FakePveState.RunningGuests();
        var off = await WaitAsync((await PostAsync<JobDto>($"{Url(dc.Id)}/shutdown")).Id);
        var nodes = _Factory.FakePveState.NodeStates().Select(n => n.Name).Order(StringComparer.Ordinal).ToList();
        foreach (var name in nodes.Take(2))
            _Factory.FakePveState.PowerOn(name);
        var stranded = before.Intersect(_Factory.FakePveState.GuestsOn(nodes[2])).ToList();

        var on = await WaitAsync((await PostAsync<JobDto>($"{Url(dc.Id)}/start")).Id);
        var after = await GetAsync<ClusterPowerDto>(Url(dc.Id));

        // The missing node is powered on later: a second start takes the VMs kept.
        _Factory.FakePveState.PowerOn(nodes[2]);
        var second = await WaitAsync((await PostAsync<JobDto>($"{Url(dc.Id)}/start")).Id);
        var end = await GetAsync<ClusterPowerDto>(Url(dc.Id));

        Assert.Multiple(() =>
        {
            Assert.That(off.State, Is.EqualTo(JobState.Ok), Summary(off));
            Assert.That(on.State, Is.Not.EqualTo(JobState.Error), Summary(on));
            Assert.That(on.Steps.Select(st => st.Message ?? ""), Has.Some.Contains(nodes[2]).And.Some.Contains("absent"), Summary(on));
            Assert.That(_Factory.FakePveState.CephFlags().Where(f => (int)f["value"]! == 1), Is.Empty, "flags retirés malgré le nœud absent");
            Assert.That(stranded, Is.Not.Empty, "des VM sur le nœud absent");
            Assert.That(after.StoppedAt, Is.Not.Null, "des VM restent à relancer");
            Assert.That(after.Guests.Select(g => g.VmId), Is.EquivalentTo(stranded), "gardées : celles du nœud absent seulement");
            Assert.That((after.CephFlags.Count, after.HaDisarmed), Is.EqualTo((0, false)), "déjà faits, plus à refaire");
            Assert.That(after.StartBlocked, Is.Null);
            Assert.That(on.Steps[^1].Message, Does.Contain((before.Count - stranded.Count).ToString(System.Globalization.CultureInfo.InvariantCulture))
                .And.Not.Contain($" {before.Count} VM"), "compte les VM vraiment en marche");
            Assert.That(second.State, Is.EqualTo(JobState.Ok), Summary(second));
            Assert.That(_Factory.FakePveState.RunningGuests(), Is.SupersetOf(before));
            Assert.That(end.StoppedAt, Is.Null, "tout est relancé : arrêt oublié");
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Start_WhenAnotherVmTookTheNumberOfAKeptOne_ShouldNotStartItAndSayIt(bool sameName)
    {
        var dc = await SetUpAsync(null);
        var state = _Factory.FakePveState;
        var off = await WaitAsync((await PostAsync<JobDto>($"{Url(dc.Id)}/shutdown")).Id);
        var kept = (await GetAsync<ClusterPowerDto>(Url(dc.Id))).Guests.First(g => g.Type == GuestType.Qemu);
        var newName = sameName ? kept.Name : "another-vm";
        foreach (var (name, _) in state.NodeStates())
            state.PowerOn(name);
        state.RemoveVmForTest(kept.VmId);
        using (var pve = _Factory.CreateFakePveClient())
        using (var form = new FormUrlEncodedContent(new Dictionary<string, string>
               {
                   ["vmid"] = kept.VmId.ToString(System.Globalization.CultureInfo.InvariantCulture), ["name"] = newName, ["memory"] = "1024", ["cores"] = "1",
                   ["scsi0"] = "ceph-vm:8"
               }))
        {
            using var created = await pve.PostAsync($"api2/json/nodes/{kept.Node}/qemu", form);
            Assert.That(created.IsSuccessStatusCode, Is.True, await created.Content.ReadAsStringAsync());
            await Task.Delay(1500);
        }

        var on = await WaitAsync((await PostAsync<JobDto>($"{Url(dc.Id)}/start")).Id);
        var after = await GetAsync<ClusterPowerDto>(Url(dc.Id));

        Assert.Multiple(() =>
        {
            Assert.That(off.State, Is.EqualTo(JobState.Ok), Summary(off));
            Assert.That(state.RunningGuests(), Does.Not.Contain(kept.VmId), "une autre machine porte ce numéro : jamais démarrée");
            Assert.That(on.Steps.Select(s => s.Message ?? ""), Has.Some.Contains(newName), Summary(on));
            // Same name: only the markers tell them apart, the shutdown stays offered and the person decides.
            Assert.That(after.StoppedAt, sameName ? Is.Not.Null : Is.Null, "rien d'autre à relancer");
        });
    }

    [Test]
    public async Task Shutdown_WhenTheWilcoRunsInAVmOfTheCluster_ShouldRefuse()
    {
        var dc = await SetUpAsync(null);
        var (vmId, ip) = (0, "");
        foreach (var id in _Factory.FakePveState.RunningGuests())
        {
            if (await GetAsync<IReadOnlyList<GuestIpAddress>>($"/api/datacenters/{dc.Id}/guests/{id}/addresses") is [var address, ..])
            {
                (vmId, ip) = (id, address.Address);
                break;
            }
        }

        Assert.That(ip, Is.Not.Empty, "une VM en marche avec une adresse");
        var forced = await _Client.PutAsJsonAsync($"/api/settings/{ServicesSettings.LinksWilcoAddress.Key}", new SettingUpdateRequest { Value = ip });

        var refused = await _Client.PostAsync($"{Url(dc.Id)}/shutdown", null);
        var body = await refused.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(forced.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body?.Error?.Message, Does.Contain($"({vmId})").And.Contain("Proxmox"));
            Assert.That(_Factory.FakePveState.RunningGuests(), Does.Contain(vmId), "rien d'arrêté");
        });
    }

    [Test]
    public async Task Shutdown_WhenANetworkChangeIsPendingOnANode_ShouldRefuseNameItAndStopNothing()
    {
        // Proxmox applies the change when the node comes back, without any automatic rollback.
        var dc = await SetUpAsync(null);
        var running = _Factory.FakePveState.RunningGuests();
        var node = _Factory.FakePveState.NodeStates()[^1].Name;
        _Factory.FakePveState.AddPendingNetworkForTest(node);

        using var refused = await _Client.PostAsync($"{Url(dc.Id)}/shutdown", null);
        var body = await refused.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), body?.Error?.Message ?? "lancé");
            Assert.That(body?.Error?.Message, Does.Contain(node).And.Contain("réseau"));
            Assert.That(_Factory.FakePveState.RunningGuests(), Is.EquivalentTo(running), "aucune VM arrêtée");
        });
    }

    [Test]
    public async Task Shutdown_WhenAVmDoesNotStop_ShouldAskBeforeTouchingCephOrTheNodes()
    {
        var dc = await SetUpAsync(null);
        var guest = (await GetAsync<ClusterPowerDto>(Url(dc.Id))).Guests.First(g => g.Type == GuestType.Qemu);
        _Factory.FakePveState.FailPower(guest.VmId, 99, 99);

        var job = await PostAsync<JobDto>($"{Url(dc.Id)}/shutdown");
        var asked = await WaitAsync(job.Id);
        var question = asked.Steps.FirstOrDefault(s => s is { State: JobState.Waiting, Manual: not null });
        var paused = _Factory.FakePveState.CephFlags().Any(f => (int)f["value"]! == 1);
        var online = _Factory.FakePveState.NodeStates().Count(n => n.Online);
        if (question is not null)
            await PostAsync<JobDto>($"/api/jobs/{job.Id}/steps/{question.Index}/manual", new JobManualRequest { Resolution = JobManualResolution.Done, Choice = "stop" });
        var ended = await WaitAsync(job.Id, untilFinished: question is not null);

        Assert.Multiple(() =>
        {
            Assert.That(question?.Manual?.Instruction, Does.Contain(guest.Name), Summary(asked));
            Assert.That((paused, online), Is.EqualTo((false, _Factory.FakePveState.NodeStates().Count)), "ni Ceph en pause ni nœud éteint avant la réponse");
            Assert.That(_Factory.FakePveState.NodeStates().Select(n => n.Online), Is.All.True, "réponse « arrêter là » : aucun nœud éteint");
            Assert.That(ended.State, Is.Not.EqualTo(JobState.Ok), Summary(ended));
        });
    }

    [Test]
    public async Task Shutdown_WhenTheIdentityOfAVmCannotBeRead_ShouldLeaveItRunningAndNameIt()
    {
        var dc = await SetUpAsync(null);
        var guest = (await GetAsync<ClusterPowerDto>(Url(dc.Id))).Guests.First(g => g.Type == GuestType.Qemu);
        _Factory.Network.Tamper($"/qemu/{guest.VmId}/config", "unreadable");

        var job = await PostAsync<JobDto>($"{Url(dc.Id)}/shutdown");
        var asked = await WaitAsync(job.Id);
        var question = asked.Steps.FirstOrDefault(s => s is { State: JobState.Waiting, Manual: not null });
        if (question is not null)
            await PostAsync<JobDto>($"/api/jobs/{job.Id}/steps/{question.Index}/manual", new JobManualRequest { Resolution = JobManualResolution.Done, Choice = "stop" });
        await WaitAsync(job.Id, untilFinished: question is not null);

        Assert.Multiple(() =>
        {
            Assert.That(question?.Manual?.Instruction, Does.Contain(guest.Name), Summary(asked));
            Assert.That(_Factory.FakePveState.RunningGuests(), Is.EqualTo(new[] { guest.VmId }), "the others are stopped, this one never is");
        });
    }

    [Test]
    public async Task Launch_WhenAnotherClusterOperationIsBeingLaunched_ShouldRefuseTheStopAndTheRemoval()
    {
        var dc = await SetUpAsync(null);
        var registry = _Api.Services.GetRequiredService<MaintenanceRegistry>();
        var node = _Factory.FakePveState.NodeStates()[^1].Name;
        Assert.That(registry.TryReserve(dc.Id), Is.True);

        using var removal = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/node-removal/{node}", new NodeRemovalRequest { Confirm = node }, ApiFactory.Json);
        using var stop = await _Client.PostAsJsonAsync($"{Url(dc.Id)}/shutdown", new { }, ApiFactory.Json);
        var texts = new[] { await removal.Content.ReadAsStringAsync(), await stop.Content.ReadAsStringAsync() };
        registry.Release(dc.Id);

        Assert.Multiple(() =>
        {
            Assert.That((removal.StatusCode, stop.StatusCode), Is.EqualTo((HttpStatusCode.Conflict, HttpStatusCode.Conflict)));
            Assert.That(texts, Is.All.Contain("cours de lancement"));
            Assert.That(registry.TryReserve(dc.Id), Is.True, "la réservation d'un autre n'est pas rendue à sa place");
        });
        registry.Release(dc.Id);
    }

    [Test]
    public async Task Shutdown_WhenItFailsBeforeTheEnd_ShouldOfferToResumeOrForgetIt()
    {
        // noout set before the shutdown: the shutdown only sets the other flags, forgetting only removes those.
        var dc = await SetUpAsync(o => o with { DeniedPrivileges = ["Sys.PowerMgmt"], CephFlags = ["noout"] });

        // Node refusing to power off: the job waits for a decision; the person stops it.
        var job = await PostAsync<JobDto>($"{Url(dc.Id)}/shutdown");
        var waiting = await WaitAsync(job.Id);
        var cancel = await _Client.PostAsJsonAsync($"/api/jobs/{job.Id}/cancel", new { }, ApiFactory.Json);
        var failed = await WaitAsync(job.Id, untilFinished: true);
        var state = await GetAsync<ClusterPowerDto>(Url(dc.Id));
        var paused = _Factory.FakePveState.CephFlag("norebalance");
        var haBefore = _Factory.FakePveState.HaArmedState;
        var forgotten = await PostAsync<ClusterPowerDto>($"{Url(dc.Id)}/forget");
        var haAfter = _Factory.FakePveState.HaArmedState;
        var nothing = await _Client.PostAsync($"{Url(dc.Id)}/forget", null);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.RunTool}&datacenterId={dc.Id}&pageSize=50");

        Assert.Multiple(() =>
        {
            Assert.That(waiting.State, Is.EqualTo(JobState.Waiting), Summary(waiting));
            Assert.That(cancel.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(failed.IsFinished, Is.True, Summary(failed));
            Assert.That(state.StoppedAt, Is.Not.Null);
            Assert.That(state.Interrupted, Is.True);
            Assert.That(state.ShutdownBlocked, Is.Null, "« Reprendre » possible, pas « déjà arrêté »");
            Assert.That(state.StartBlocked, Is.Null, "« Remettre en route » possible");
            Assert.That(forgotten.StoppedAt, Is.Null, "arrêt oublié");
            Assert.That((state.CephFlags.Count > 0, paused), Is.EqualTo((true, 1)), "l'arrêt avait mis Ceph en pause");
            Assert.That(_Factory.FakePveState.CephFlag("norebalance"), Is.EqualTo(0), "flags de l'arrêt retirés en l'oubliant");
            Assert.That(_Factory.FakePveState.CephFlag("noout"), Is.EqualTo(1), "flag posé avant l'arrêt gardé");
            Assert.That(forgotten.Interrupted, Is.False);
            Assert.That((state.HaDisarmed, haBefore), Is.EqualTo((true, "disarmed")), "PVE 9.1 : HA désarmée par l'arrêt interrompu");
            Assert.That((forgotten.HaDisarmed, haAfter), Is.EqualTo((false, "armed")), "« Oublier l'arrêt » réarme la HA, jamais laissée désarmée");
            Assert.That(nothing.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "rien à oublier");
            Assert.That(audit.Items.Where(a => a.Success).Select(a => a.Details), Has.Some.Contains("Oubli de l'arrêt complet"));
        });
    }

    /// <summary>Task of the flags stopped by hand: the flags are not set, no node may power off.</summary>
    [Test]
    public async Task Shutdown_WhenTheCephFlagsTaskIsInterrupted_ShouldNotPowerOffTheNodes()
    {
        var dc = await SetUpAsync(null);
        _Factory.FakePveState.EndsAs["cephsetflags"] = "interrupted by signal";

        var job = await PostAsync<JobDto>($"{Url(dc.Id)}/shutdown");
        var stopped = await WaitAsync(job.Id);
        var online = _Factory.FakePveState.NodeStates().Select(n => n.Online).ToList();
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephFlag}&datacenterId={dc.Id}&pageSize=50");
        _Factory.FakePveState.EndsAs.Clear();
        if (!stopped.IsFinished)
            await _Client.PostAsJsonAsync($"/api/jobs/{job.Id}/cancel", new { }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(stopped.State, Is.Not.EqualTo(JobState.Ok), Summary(stopped));
            Assert.That(online, Is.All.True, "aucun nœud éteint sans les drapeaux : " + Summary(stopped));
            Assert.That(_Factory.FakePveState.CephFlag("norebalance"), Is.Zero);
            Assert.That(audit.Items, Is.Not.Empty);
            Assert.That(audit.Items.Where(a => a.Success), Is.Empty, "une tâche interrompue n'est pas une réussite au journal");
            Assert.That(audit.Items.Select(AuditDisplay.Status), Has.Some.EqualTo(AuditEntryStatus.Interrupted));
        });
    }

    [Test]
    public async Task PreviewCluster_WhenAClusterShutdownIsRunning_ShouldSayTheClusterIsBusy()
    {
        var dc = await SetUpAsync(o => o with { DeniedPrivileges = ["Sys.PowerMgmt"] });
        var job = await PostAsync<JobDto>($"{Url(dc.Id)}/shutdown");
        var waiting = await WaitAsync(job.Id);

        var reboot = await GetAsync<ClusterUpdatePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/cluster/preview?rebootOnly=true");

        Assert.Multiple(() =>
        {
            Assert.That(waiting.State, Is.EqualTo(JobState.Waiting), Summary(waiting));
            Assert.That(reboot.Blocked, Does.StartWith("Opération en cours sur le cluster").And.Contain(job.Title), "pas « opération Ceph »");
        });
    }

    [Test]
    public async Task PreviewNodeMaintenance_WhenAClusterShutdownIsRunning_ShouldSayTheClusterIsBusy()
    {
        var dc = await SetUpAsync(o => o with { DeniedPrivileges = ["Sys.PowerMgmt"] });
        var job = await PostAsync<JobDto>($"{Url(dc.Id)}/shutdown");
        var waiting = await WaitAsync(job.Id);

        // Same refusal as the cluster update: a node maintenance does not start during a shutdown, an addition, a removal, All nodes.
        var node = await GetAsync<MaintenancePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/pve-node-02/preview");

        Assert.Multiple(() =>
        {
            Assert.That(waiting.State, Is.EqualTo(JobState.Waiting), Summary(waiting));
            Assert.That(node.Blocked, Does.StartWith("Opération en cours sur le cluster").And.Contain(job.Title), "pas « opération Ceph »");
        });
    }

    [Test]
    public async Task Join_WhenTheSpareNodeHasTheKey_ShouldCheckThenAddItToTheCluster()
    {
        var dc = await SetUpAsync(o => o with { CorosyncLinks = 2 }, simulatedShell: true);
        var spare = _Factory.FakePveState.SpareNode;
        var address = _Factory.FakePveState.SpareAddress;

        var opening = await PostAsync<NodeJoinPreviewDto>(JoinUrl(dc.Id, "preview"), new NodeJoinRequest());
        var oneLink = await PostAsync<NodeJoinPreviewDto>(JoinUrl(dc.Id, "preview"), new NodeJoinRequest { Name = spare, Address = address });
        var takenAddress = await PostAsync<NodeJoinPreviewDto>(JoinUrl(dc.Id, "preview"), new NodeJoinRequest { Name = "pve-node-09", Address = "10.0.100.11" });
        var wrongName = await PostAsync<NodeJoinPreviewDto>(JoinUrl(dc.Id, "preview"), new NodeJoinRequest { Name = "pve-node-09", Address = address, Link1 = "172.27.1.4" });
        var taken = await PostAsync<NodeJoinPreviewDto>(JoinUrl(dc.Id, "preview"), new NodeJoinRequest { Name = "pve-node-01", Address = address });
        var request = new NodeJoinRequest { Name = spare, Address = address, Link1 = "172.27.1.4", Password = "s3cret-root" };
        var ready = await PostAsync<NodeJoinPreviewDto>(JoinUrl(dc.Id, "preview"), request);
        var noPassword = await _Client.PostAsJsonAsync(JoinUrl(dc.Id, null), request with { Password = null }, ApiFactory.Json);
        var job = await PostAsync<JobDto>(JoinUrl(dc.Id, null), request with { HostKey = ready.HostKey });
        var done = await WaitAsync(job.Id);
        var nodes = _Factory.FakePveState.NodeStates();
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.NodeAdd}&datacenterId={dc.Id}&pageSize=50");

        Assert.Multiple(() =>
        {
            Assert.That(opening.Links, Is.EqualTo(2), "second lien montré dès l'ouverture");
            Assert.That(opening.Checks, Is.Empty);
            Assert.That(opening.Blocked, Is.Not.Null);
            Assert.That(takenAddress.Blocked, Does.Contain("déjà dans le cluster").And.Contain("pve-node-01"), "adresse d'un membre");
            Assert.That(takenAddress.Checks.Select(c => c.Code), Is.EqualTo(new[] { "name", "address" }), "ni clé ni script ; refus sous « Adresse »");
            Assert.That(takenAddress.InstallCommand, Is.Null);
            Assert.That(oneLink.Links, Is.EqualTo(2));
            Assert.That(oneLink.Blocked, Does.Contain("2e lien"));
            Assert.That(oneLink.Member, Is.EqualTo("pve-node-01"));
            Assert.That(wrongName.Blocked, Does.Contain("commande d'installation"), "nœud qui ne répond pas à la clé");
            Assert.That(wrongName.InstallCommand, Is.Not.Null.And.Contains("wilco-maint"));
            Assert.That(taken.Blocked, Does.Contain("déjà dans le cluster"));
            Assert.That(taken.InstallCommand, Is.Null, "nom d'un membre : pas de script à coller");
            Assert.That(ready.Blocked, Is.Null, string.Join(" ; ", ready.Checks.Select(c => $"{c.Code} : {c.Message}")));
            Assert.That(ready.Checks.Select(c => c.Status), Is.All.EqualTo(MaintenanceCheckStatus.Ok));
            Assert.That(noPassword.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(job.Tool, Is.EqualTo(ToolIds.NodeAdd));
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Summary(done));
            Assert.That(nodes, Does.Contain((spare, true)), "nœud entré dans le cluster");
            Assert.That(audit.Items.Where(a => a.Success).Select(a => a.Details), Has.Some.Contains($"join 10.0.100.11,"));
            Assert.That(audit.Items.Select(a => a.Details), Has.None.Contains("s3cret"), "jamais le mot de passe");
        });
    }

    /// <summary>
    ///     Addition stopped after pvecm add: "Resume" carries out the wait and the rest without redoing the join; an addition whose join did not
    ///     succeed cannot be resumed (the password is not kept).
    /// </summary>
    [Test]
    public async Task Resume_WhenANodeAddStoppedAfterTheJoin_ShouldFinishWithoutJoiningAgainButRefuseAFailedJoin()
    {
        var dc = await SetUpAsync(null);
        var record = await _Api.Services.GetRequiredService<IInventoryService>().GetDatacenterAsync(dc.Id, CancellationToken.None);
        var runner = _Api.Services.GetRequiredService<IJobRunner>();
        var user = new AppUser("user:jules", "jules@example.com", [], null, null);
        const string node = "pve-node-02";
        var joins = 0;
        var resume = JsonSerializer.Serialize(new { Name = node, Address = "10.0.100.12" });
        static JobPhase Phase(string label, Func<Task> run) => JobPhase.Of(label, [new JobStep(label, async _ =>
        {
            await run();
            return (string?)null;
        })]);
        List<JobPhase> Phases(Func<Task> join, Func<Task> wait) =>
            [Phase(F(Messages.NodeJoin_Step_Join, node), join), Phase(F(Messages.NodeJoin_Step_Wait, node), wait), Phase(Messages.NodeJoin_Step_Next, () => Task.CompletedTask)];
        // Job stopped during a step (like "Stop", or a restart of the API): the step ends in failure, the rest is not started.
        async Task<JobDto> StopDuringAsync(string title, bool duringJoin)
        {
            var hold = new TaskCompletionSource();
            async Task Held()
            {
                await hold.Task;
                throw new InvalidOperationException("arrêtée");
            }

            var job = await runner.StartPhasesAsync(ToolIds.NodeAdd, title, record, user, duringJoin ? Phases(Held, () => Task.CompletedTask) : Phases(() =>
            {
                joins++;
                return Task.CompletedTask;
            }, Held), null, resume);
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (runner.Get(job.Id)?.Steps.Any(s => s.Phase == (duringJoin ? 0 : 1) && s.State == JobState.Running) != true && DateTime.UtcNow < deadline)
                await Task.Delay(50);
            await runner.CancelAsync(job.Id, user);
            hold.SetResult();
            return await WaitAsync(job.Id, untilFinished: true);
        }

        var before = await StopDuringAsync("Ajout arrêté", duringJoin: false);
        var failedJoin = await StopDuringAsync("Entrée ratée", duringJoin: true);

        var resumed = await PostAsync<JobDto>(JoinUrl(dc.Id, $"resume/{before.Id}"));
        var after = await WaitAsync(resumed.Id, untilFinished: true);
        using var refused = await _Client.PostAsync(JoinUrl(dc.Id, $"resume/{failedJoin.Id}"), null);
        var refusal = await refused.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(before.Resumable, Is.True, Summary(before));
            Assert.That(resumed.Id, Is.EqualTo(before.Id), "même job, même n°");
            Assert.That(after.State, Is.EqualTo(JobState.Ok), Summary(after));
            Assert.That(joins, Is.EqualTo(1), "pvecm add jamais refait");
            Assert.That(refused.IsSuccessStatusCode, Is.False);
            Assert.That(refusal?.Error?.Message, Does.Contain("n'a pas abouti"));
        });
    }

    private static string F(string format, params object?[] args) => string.Format(System.Globalization.CultureInfo.CurrentCulture, format, args);

    // ------------------------------------------------------------------------------------------------

    private static readonly string[] Flags = ["noout", "norecover", "norebalance", "nobackfill", "nodown", "pause"];

    private static string Url(string dcId) => $"/api/datacenters/{dcId}/cluster-power";

    private static string JoinUrl(string dcId, string? action) => $"/api/datacenters/{dcId}/node-join" + (action is null ? "" : $"/{action}");

    private static string Summary(JobDto job) =>
        string.Join(" ; ", job.Phases.Where(p => p.Message is not null).Select(p => $"{p.Label} : {p.State} {p.Message}")
            .Concat(job.Steps.Where(s => s.State != JobState.Ok).Select(s => $"{s.Label} : {s.State} {s.Message}")));

    /// <summary>Fake cluster (healthy Ceph), test datacenter, wait interval at 1 s; SSH key created for the addition of a node.</summary>
    private async Task<DatacenterDto> SetUpAsync(Func<FakePveOptions, FakePveOptions>? options, bool simulatedShell = false)
    {
        _Factory = simulatedShell ? new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" }) : new ApiFactory();
        await _Factory.InitializeFakePveAsync(o => (options ?? (x => x))(o with { CephFlags = [], CephRecovery = TimeSpan.Zero }));
        _Api = _Factory.WithClock(new AcceleratedTimeProvider(10));
        _Client = _Api.CreateClient();
        await ApiFactory.AllowSlowMachineAsync(_Client);
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var saved = await _Client.PutAsJsonAsync($"/api/settings/{MaintenanceSettings.PollSeconds.Key}", new SettingUpdateRequest { Value = "1" });
        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        // The API clock runs 10 times faster than the fake Proxmox: the shutdown delay of a node (10 min by default) would only be 1 real min.
        var downLimit = await _Client.PutAsJsonAsync($"/api/settings/{MaintenanceSettings.NodeDownMinutes.Key}", new SettingUpdateRequest { Value = "60" });
        Assert.That(downLimit.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        if (simulatedShell)
            Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        return dc;
    }

    /// <summary>Finished job, or "pending" a decision (unless <paramref name="untilFinished" />: stopping is not immediate).</summary>
    private Task<JobDto> WaitAsync(string id, bool untilFinished = false) => _Client.WaitJobAsync(id, 180 * ApiFactory.SlowMachineFactor, j => j.IsFinished || (!untilFinished && j.State == JobState.Waiting));

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private async Task<T> PostAsync<T>(string url, object? request = null)
    {
        var response = await _Client.PostAsJsonAsync(url, request ?? new { }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
        return body!.Data!;
    }
}
