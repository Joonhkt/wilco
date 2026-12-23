using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Version upgrade of a Debian VM end to end against the fake Proxmox (node script played by it): button offered for Debian 12
///     only, checks read (not up to date: blocked), confirmation input, mandatory snapshot, upgrade followed, reboot, Debian 13 reread;
///     upgrade failure: stop without reboot, snapshot to restore stated; batch: stop at the first failure.
/// </summary>
[TestFixture]
[Category("Integration")]
public sealed class DistUpgradeIntegrationTests
{
    private ApiFactory _Factory = null!;
    private WebApplicationFactory<Program> _Api = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;
    private List<GuestSummary> _Debian = [];

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        // 30 more VMs (enough running Debian 12, agent installed).
        await _Factory.InitializeFakePveAsync(pve: o => o with { ExtraVms = 30 });
        _Api = _Factory.WithClock(new AcceleratedTimeProvider(10));
        _Client = _Api.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            await _Client.PostAsync($"/api/node-ssh/test/{_Datacenter.Id}/{node}", null);
        await _Api.Services.GetRequiredService<IGuestServicesService>().RefreshAllAsync(onlyNew: false, CancellationToken.None);
        var guests = (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={_Datacenter.Id}", ApiFactory.Json))!.Data!.Guests;
        // Simulated Debian 12 (button offered), running, agent answering (n° % 9 = 4 refuses guest-exec); the first pair (docker.list repository) first.
        foreach (var guest in guests.Where(g => g is { IsRunning: true, IsTemplate: false, Type: GuestType.Qemu } && g.VmId % 9 != 4))
            if ((await OfferAsync(guest.VmId)).Offered)
                _Debian.Add(guest);
        _Debian = [.. _Debian.OrderBy(g => g.VmId % 2)];
        Assert.That(_Debian, Has.Count.GreaterThanOrEqualTo(5), "assez de VM Debian 12 dans le faux cluster");
        Assert.That(_Debian[0].VmId % 2, Is.Zero, "une VM paire (dépôt tiers simulé)");
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Api.DisposeAsync();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Offer_WhenDebian12OrAnotherSystem_ShouldOfferOnlyDebian()
    {
        var other = (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={_Datacenter.Id}", ApiFactory.Json))!.Data!.Guests
            .First(g => g is { IsRunning: true, IsTemplate: false, Type: GuestType.Qemu } && _Debian.All(d => d.VmId != g.VmId) && g.VmId % 3 == 1);
        var debian = await OfferAsync(_Debian[0].VmId);
        var alma = await OfferAsync(other.VmId);
        Assert.Multiple(() =>
        {
            Assert.That((debian.Offered, debian.From, debian.To), Is.EqualTo((true, "Debian 12 (bookworm)", "Debian 13 (trixie)")));
            Assert.That(alma.Offered, Is.False, "AlmaLinux : pas de bouton");
        });
    }

    [Test]
    public async Task State_WhenPackagesArePending_ShouldBlockUntilTheSystemIsUpToDate()
    {
        var guest = _Debian[4];
        var before = await StateAsync(guest.VmId);
        _Factory.FakePveState.DistReady[guest.VmId] = true;
        var after = await StateAsync(guest.VmId);
        Assert.Multiple(() =>
        {
            Assert.That(before.Blocked, Does.Contain(Messages.Dist_Check_UpToDate), "pas à jour : « Lancer » grisé");
            Assert.That(after.Blocked, Is.Null, string.Join(" ; ", after.Checks.Select(c => $"{c.Label} {c.Status} {c.Detail}")));
            Assert.That(after.Snapshot, Does.StartWith("avant-trixie-"), "snapshot obligatoire, nommé d'office");
            Assert.That(after.Repos.Select(r => (r.Name, r.Proposed)), Is.EqualTo(guest.VmId % 2 == 0
                ? new[] { ("docker.list", "https://download.docker.com/linux/debian trixie") } : []));
            Assert.That(after.Checks.Single(c => c.Label == Messages.Dist_Check_Repos).Status, Is.EqualTo(guest.VmId % 2 == 0 ? DistCheckStatus.Warning : DistCheckStatus.Ok),
                "tiers : averti, pas bloquant");
        });
    }

    [Test]
    public async Task Start_WhenOneVm_ShouldSnapshotUpgradeRebootAndReadDebian13()
    {
        var guest = _Debian[0];
        _Factory.FakePveState.DistReady[guest.VmId] = true;
        var refused = await StartAsync(new DistUpgradeRequest { Targets = [Target(guest)], KeepRepos = ["docker.list"], Confirm = "autre" });
        var unknownRepo = await StartAsync(new DistUpgradeRequest { Targets = [Target(guest)], KeepRepos = ["evil.list"], Confirm = guest.Name });
        var started = await StartAsync(new DistUpgradeRequest { Targets = [Target(guest)], KeepRepos = ["docker.list"], Confirm = guest.Name });
        Assert.That(started.Success, Is.True, started.Error?.Message);
        var job = await WaitForJobAsync(started.Data!.Id);
        var output = string.Join('\n', await OutputAsync(job));
        var snapshots = (await _Client.GetFromJsonAsync<ApiResponse<List<SnapshotDto>>>($"/api/datacenters/{_Datacenter.Id}/guests/{guest.VmId}/snapshots", ApiFactory.Json))!.Data!;
        var audit = await _Client.GetStringAsync($"/api/audit?action={AuditActions.GuestDistUpgrade}&datacenterId={_Datacenter.Id}");
        var offer = await OfferAsync(guest.VmId);
        Assert.Multiple(() =>
        {
            Assert.That(refused.Success, Is.False, "saisie de contrôle fausse");
            Assert.That(refused.Error?.Message, Does.Contain(guest.Name));
            Assert.That(unknownRepo.Success, Is.False, "jamais un dépôt pas lu envoyé au script");
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", job.Steps.Select(s => $"{s.Label} {s.State} {s.Message}")));
            Assert.That(job.Steps, Has.Count.EqualTo(5), "contrôles, snapshot, montée, redémarrage, contrôle après");
            Assert.That(job.OperationNumber, Does.StartWith("1147"));
            Assert.That(snapshots.Select(s => s.Name), Has.Some.StartsWith("avant-trixie-"), "snapshot gardé");
            Assert.That(output, Does.Contain("wilco: repo enabled for trixie: /etc/apt/sources.list.d/docker.list"), "dépôt tiers accepté rendu");
            Assert.That(audit, Does.Contain(guest.Name), "audité sur la VM");
            Assert.That(offer.Offered, Is.False, "Debian 13 relu : plus de montée proposée");
        });
    }

    [Test]
    public async Task Start_WhenTheUpgradeFails_ShouldStopBeforeTheRebootAndNameTheSnapshot()
    {
        var guest = _Debian[1];
        _Factory.FakePveState.DistReady[guest.VmId] = true;
        _Factory.FakePveState.DistFail[guest.VmId] = 22;
        var started = await StartAsync(new DistUpgradeRequest { Targets = [Target(guest)], Confirm = guest.Name });
        Assert.That(started.Success, Is.True, started.Error?.Message);
        var job = await WaitForJobAsync(started.Data!.Id);
        Assert.Multiple(() =>
        {
            Assert.That(job.Steps.Select(s => s.State), Is.EqualTo(new[] { JobState.Ok, JobState.Ok, JobState.Error, JobState.Skipped, JobState.Skipped })
                .Or.EqualTo(new[] { JobState.Ok, JobState.Ok, JobState.Error, JobState.Pending, JobState.Pending }), "rien après l'échec, pas de redémarrage");
            Assert.That(job.Steps[2].Message, Does.Contain("avant-trixie-"), "snapshot à reprendre dit");
        });
    }

    [Test]
    public async Task Start_WhenABulkHitsAFailure_ShouldStopTheNextVms()
    {
        var picked = _Debian.Skip(2).Take(2).ToList();
        Assert.That(picked, Has.Count.EqualTo(2));
        foreach (var guest in picked)
            _Factory.FakePveState.DistReady[guest.VmId] = true;
        _Factory.FakePveState.DistFail[picked[0].VmId] = 20;
        var started = await StartAsync(new DistUpgradeRequest { Targets = [.. picked.Select(Target)], Confirm = "2" });
        Assert.That(started.Success, Is.True, started.Error?.Message);
        var job = await WaitForJobAsync(started.Data!.Id);
        var second = await OfferAsync(picked[1].VmId);
        Assert.Multiple(() =>
        {
            Assert.That(job.Steps.Select(s => s.State).First(), Is.EqualTo(JobState.Error));
            Assert.That(job.Steps[1].State, Is.Not.EqualTo(JobState.Ok), "une VM à la fois, arrêt au premier échec");
            Assert.That(second.Offered, Is.True, "la seconde VM n'a pas bougé");
        });
    }

    private GuestTarget Target(GuestSummary guest) => new() { DatacenterId = _Datacenter.Id, VmId = guest.VmId };

    private async Task<DistUpgradeOfferDto> OfferAsync(int vmId) =>
        (await _Client.GetFromJsonAsync<ApiResponse<DistUpgradeOfferDto>>($"/api/datacenters/{_Datacenter.Id}/guests/{vmId}/dist-upgrade/offer", ApiFactory.Json))!.Data!;

    private async Task<DistUpgradeStateDto> StateAsync(int vmId)
    {
        var body = (await _Client.GetFromJsonAsync<ApiResponse<DistUpgradeStateDto>>($"/api/datacenters/{_Datacenter.Id}/guests/{vmId}/dist-upgrade", ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    private async Task<ApiResponse<JobDto>> StartAsync(DistUpgradeRequest request)
    {
        var response = await _Client.PostAsJsonAsync("/api/guest-packages/dist-upgrade", request, ApiFactory.Json);
        return (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
    }

    private async Task<List<string>> OutputAsync(JobDto job)
    {
        var lines = new List<string>();
        foreach (var step in job.Steps)
        {
            var output = await _Client.GetFromJsonAsync<ApiResponse<JobStepOutputDto>>($"/api/jobs/{job.Id}/steps/{step.Index}/output", ApiFactory.Json);
            lines.AddRange(output?.Data?.Lines ?? []);
        }

        return lines;
    }

    private async Task<JobDto> WaitForJobAsync(string id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(150);
        while (true)
        {
            var job = (await _Client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{id}", ApiFactory.Json))!.Data!;
            if (job.IsFinished || DateTime.UtcNow > deadline)
                return job;
            await Task.Delay(250);
        }
    }
}
