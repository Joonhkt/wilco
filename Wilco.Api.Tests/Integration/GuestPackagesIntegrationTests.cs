using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Package updates in VMs end to end against the fake Proxmox (SSH key played by it): pending ones read with
///     the software, window (excluded VMs and why), job of a VM (snapshot, apt output followed, reboot required), audit on the VM.
/// </summary>
[TestFixture]
public sealed class GuestPackagesIntegrationTests
{
    private ApiFactory _Factory = null!;
    /// <summary>Served server, clock 10 times faster (return waits, retries, intervals): client and services use it.</summary>
    private WebApplicationFactory<Program> _Api = null!;

    /// <summary>API time (accelerated clock), to judge a deadline it has set.</summary>
    private DateTimeOffset Now => _Api.Services.GetRequiredService<TimeProvider>().GetUtcNow();
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;
    private List<GuestPackagesGuestDto> _Guests = [];

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        // Demo Lab: its Windows VMs (simulated Windows Update).
        await _Factory.InitializeFakePveAsync(pve: o => o with { LaboDemo = true });
        _Api = _Factory.WithClock(new AcceleratedTimeProvider(10));
        _Client = _Api.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            await _Client.PostAsync($"/api/node-ssh/test/{_Datacenter.Id}/{node}", null);
        await _Api.Services.GetRequiredService<IGuestServicesService>().RefreshAllAsync(onlyNew: false, CancellationToken.None);
        var running = (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={_Datacenter.Id}", ApiFactory.Json))!.Data!.Guests
            .Where(g => g is { IsRunning: true, IsTemplate: false }).ToList();
        var plan = await _Client.PostAsJsonAsync("/api/guest-packages/plan",
            new GuestPackagesPlanRequest { Targets = [.. running.Select(g => new GuestTarget { DatacenterId = _Datacenter.Id, VmId = g.VmId })] }, ApiFactory.Json);
        _Guests = [.. (await plan.Content.ReadFromJsonAsync<ApiResponse<GuestPackagesPlanDto>>(ApiFactory.Json))!.Data!.Guests];
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Api.DisposeAsync();
        await _Factory.DisposeAsync();
    }

    [Test]
    public void Plan_WhenRead_ShouldGiveEachGuestItsToolPendingCountOrReason()
    {
        var ready = _Guests.Where(g => g.Blocked is null).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(ready, Is.Not.Empty);
            Assert.That(ready.Where(g => g.Manager == "apt").Select(g => g.Pending), Has.All.GreaterThan(0), "en attente lues avec les logiciels");
            Assert.That(ready.Where(g => g.Manager == "apt").Select(g => g.PendingSecurity), Has.All.GreaterThan(0));
            Assert.That(_Guests.Where(g => g.Blocked is not null), Is.Not.Empty, "Windows ou agent absent écartés, avec leur raison");
        });
    }

    [Test]
    public async Task Start_WhenOneGuest_ShouldSnapshotFollowAptAndSayTheRebootIsNeeded()
    {
        var guest = _Guests.First(g => g is { Blocked: null, Manager: "apt", Type: GuestType.Qemu } && g.VmId % 10 != 3);
        var software = _Api.Services.GetRequiredService<IGuestSoftwareStore>();
        var readBefore = software.Get(_Datacenter.Id, guest.VmId)?.ReadAt ?? DateTimeOffset.MinValue;
        var response = await _Client.PostAsJsonAsync("/api/guest-packages", new GuestPackagesRequest
        {
            Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = guest.VmId }], Mode = PackageUpdateMode.Security, Snapshot = true
        }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        var job = await WaitForJobAsync(body.Data!.Id);
        var output = (await _Client.GetFromJsonAsync<ApiResponse<JobStepOutputDto>>($"/api/jobs/{job.Id}/steps/1/output", ApiFactory.Json))!.Data!;
        var summary = (await _Client.GetFromJsonAsync<ApiResponse<GuestPackagesJobDto>>($"/api/guest-packages/jobs/{job.Id}", ApiFactory.Json))!.Data!;
        var snapshots = (await _Client.GetFromJsonAsync<ApiResponse<List<SnapshotDto>>>($"/api/datacenters/{_Datacenter.Id}/guests/{guest.VmId}/snapshots", ApiFactory.Json))!.Data!;
        var audit = await _Client.GetStringAsync($"/api/audit?action={AuditActions.GuestPackages}&datacenterId={_Datacenter.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(job.Tool, Is.EqualTo(ToolIds.GuestPackages));
            Assert.That(job.Steps.Select(s => s.State), Has.None.EqualTo(JobState.Error), string.Join(" ; ", job.Steps.Select(s => s.Message)));
            Assert.That(job.OperationNumber, Does.StartWith("1181"), "VM, mettre à jour (81)");
            Assert.That(output.Lines, Has.Some.StartsWith("Setting up "), "sortie d'apt suivie jusqu'au bout");
            Assert.That(summary.Guests.Single().Snapshot, Does.StartWith("avant-maj-"));
            Assert.That(snapshots.Select(s => s.Name), Has.Some.StartsWith("avant-maj-"), "snapshot gardé");
            Assert.That(snapshots.First(s => s.Name.StartsWith("avant-maj-", StringComparison.Ordinal)).Description, Is.EqualTo(Messages.Packages_SnapshotDescription));
            Assert.That(audit, Does.Contain(guest.Name), "audité sur la VM");
            Assert.That(software.Get(_Datacenter.Id, guest.VmId)?.ReadAt, Is.GreaterThan(readBefore),
                "logiciels relus à la fin : la faille corrigée ne reste pas affichée");
        });
    }

    /// <summary>
    ///     "Delete the N snapshots" of the job page: those the bulk update kept, a job (no. 43, one step per VM);
    ///     then the summary no longer shows them and a second request is refused.
    /// </summary>
    /// <summary>
    ///     Qualification R9 (V7A): the VM renamed since the update (same uuid, vmgenid, MAC and creation) keeps the deletion of its
    ///     snapshot: the gate confirms against the markers taken with the job, not against the name in the summary (before: "is no longer the one
    ///     confirmed").
    /// </summary>
    [Test]
    public async Task DeleteSnapshots_WhenTheVmWasRenamedSinceTheUpdateJob_ShouldStillDeleteIt()
    {
        // A VM that the other tests of the class do not update (their pending packages remain).
        var guest = _Guests.Where(g => g is { Blocked: null, Manager: "apt", Type: GuestType.Qemu } && g.VmId % 10 != 3).Reverse().Skip(2).First();
        var response = await _Client.PostAsJsonAsync("/api/guest-packages", new GuestPackagesRequest
        {
            Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = guest.VmId }], Mode = PackageUpdateMode.Security, Snapshot = true
        }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        var update = await WaitForJobAsync(body.Data!.Id);
        var kept = (await _Client.GetFromJsonAsync<ApiResponse<GuestPackagesJobDto>>($"/api/guest-packages/jobs/{update.Id}", ApiFactory.Json))!.Data!;
        var config = _Factory.FakePveState.Guest(guest.Node, "qemu", guest.VmId).Config;
        var name = config["name"];
        config["name"] = name + "-renommee";
        JobDto deleteJob;
        try
        {
            using var deleted = await _Client.PostAsJsonAsync($"/api/guest-packages/jobs/{update.Id}/snapshots/delete", new { }, ApiFactory.Json);
            var deleteBody = (await deleted.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
            Assert.That(deleteBody.Success, Is.True, deleteBody.Error?.Message);
            deleteJob = await WaitForJobAsync(deleteBody.Data!.Id);
        }
        finally
        {
            config["name"] = name;
        }

        var left = (await _Client.GetFromJsonAsync<ApiResponse<List<SnapshotDto>>>($"/api/datacenters/{_Datacenter.Id}/guests/{guest.VmId}/snapshots", ApiFactory.Json))!
            .Data!.Select(s => s.Name).Where(n => kept.Guests.Any(k => k.Snapshot == n)).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(kept.Guests.Single().Snapshot, Does.StartWith("avant-maj-"));
            Assert.That(deleteJob.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", deleteJob.Steps.Select(s => s.Message)));
            Assert.That(left, Is.Empty, "snapshot gardé supprimé malgré le renommage");
        });
    }

    [Test]
    public async Task DeleteSnapshots_WhenABulkUpdateKeptThem_ShouldDeleteThemInOneJobAndClearTheSummary()
    {
        var picked = _Guests.Where(g => g is { Blocked: null, Manager: "apt", Type: GuestType.Qemu } && g.VmId % 10 != 3).Reverse().Take(2).ToList();
        Assert.That(picked, Has.Count.EqualTo(2));
        var response = await _Client.PostAsJsonAsync("/api/guest-packages", new GuestPackagesRequest
        {
            Targets = [.. picked.Select(g => new GuestTarget { DatacenterId = _Datacenter.Id, VmId = g.VmId })], Mode = PackageUpdateMode.Security, Snapshot = true
        }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        var update = await WaitForJobAsync(body.Data!.Id);
        var kept = (await _Client.GetFromJsonAsync<ApiResponse<GuestPackagesJobDto>>($"/api/guest-packages/jobs/{update.Id}", ApiFactory.Json))!.Data!;

        using var deleted = await _Client.PostAsJsonAsync($"/api/guest-packages/jobs/{update.Id}/snapshots/delete", new { }, ApiFactory.Json);
        var deleteBody = (await deleted.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(deleteBody.Success, Is.True, deleteBody.Error?.Message);
        var deleteJob = await WaitForJobAsync(deleteBody.Data!.Id);
        var after = (await _Client.GetFromJsonAsync<ApiResponse<GuestPackagesJobDto>>($"/api/guest-packages/jobs/{update.Id}", ApiFactory.Json))!.Data!;
        var left = new List<string>();
        foreach (var guest in picked)
            left.AddRange((await _Client.GetFromJsonAsync<ApiResponse<List<SnapshotDto>>>($"/api/datacenters/{_Datacenter.Id}/guests/{guest.VmId}/snapshots", ApiFactory.Json))!
                .Data!.Select(s => s.Name).Where(n => kept.Guests.Any(k => k.Snapshot == n)));
        using var again = await _Client.PostAsJsonAsync($"/api/guest-packages/jobs/{update.Id}/snapshots/delete", new { }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(update.Tool, Is.EqualTo(ToolIds.BulkGuestPackages));
            Assert.That(kept.Guests.Select(g => g.Snapshot), Has.All.StartsWith("avant-maj-"), "un snapshot gardé par VM");
            Assert.That(deleteJob.Tool, Is.EqualTo(ToolIds.PackagesSnapshotDelete));
            Assert.That(deleteJob.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", deleteJob.Steps.Select(s => s.Message)));
            Assert.That(deleteJob.Steps, Has.Count.EqualTo(2), "une étape par VM");
            Assert.That(deleteJob.OperationNumber, Does.StartWith("1143"), "supprimer un snapshot (43)");
            Assert.That(left, Is.Empty, "snapshots supprimés dans Proxmox");
            Assert.That(after.Guests.Select(g => g.Snapshot), Has.All.Null, "le bilan ne les montre plus");
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "plus rien à supprimer");
        });
    }

    [Test]
    public async Task State_WhenOnlyTheServicesSayTheAgentIsBlocked_ShouldStillGiveTheReason()
    {
        var services = _Api.Services.GetRequiredService<IGuestServicesService>();
        var blocked = _Guests.First(g => services.GetGuest(_Datacenter.Id, g.VmId)?.Error == Messages.Services_ExecBlocked);
        // Software without the reason (read again differently, or not yet): the services still carry it; the button is never greyed out without a tooltip.
        _Api.Services.GetRequiredService<IGuestSoftwareStore>()
            .Record(new GuestSoftwareRecord(_Datacenter.Id, blocked.VmId, blocked.Name, null, null, [], new HashSet<int>(), DateTimeOffset.UtcNow, null));

        var state = (await _Client.GetFromJsonAsync<ApiResponse<GuestPackagesStateDto>>($"/api/datacenters/{_Datacenter.Id}/guests/{blocked.VmId}/packages", ApiFactory.Json))!.Data!;

        Assert.That(state.Blocked, Is.EqualTo(Messages.Packages_Blocked_Selinux));
    }

    [Test]
    public async Task Start_WhenAContainer_ShouldDescribeItsSnapshotAsAContainerOne()
    {
        var container = _Guests.First(g => g is { Blocked: null, Type: GuestType.Lxc });
        var response = await _Client.PostAsJsonAsync("/api/guest-packages", new GuestPackagesRequest
        {
            Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = container.VmId }], Mode = PackageUpdateMode.Security, Snapshot = true
        }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        await WaitForJobAsync(body.Data!.Id);
        var snapshots = (await _Client.GetFromJsonAsync<ApiResponse<List<SnapshotDto>>>($"/api/datacenters/{_Datacenter.Id}/guests/{container.VmId}/snapshots", ApiFactory.Json))!.Data!;

        Assert.That(snapshots.Where(s => s.Name.StartsWith("avant-maj-", StringComparison.Ordinal)).Select(s => s.Description),
            Has.Some.EqualTo(Messages.Packages_SnapshotDescriptionLxc), "« une fois le conteneur vérifié », pas « la VM »");
    }

    /// <summary>
    ///     Mount point on a storage without snapshots, the box was ticked by default and the job failed
    ///     ("snapshot feature is not available") without doing anything. The window knows it (Proxmox, …/feature) and the update starts without a
    ///     snapshot.
    /// </summary>
    [Test]
    public async Task Start_WhenTheStorageHasNoSnapshot_ShouldSayItAndUpdateWithoutOne()
    {
        var container = _Guests.Where(g => g is { Blocked: null, Type: GuestType.Lxc }).Last();
        var fake = _Factory.FakePveState.Guest(container.Node, "lxc", container.VmId);
        fake.Config["mp9"] = "/srv/donnees,mp=/donnees";
        JobDto job;
        GuestPackagesGuestDto planned;
        try
        {
            var plan = await _Client.PostAsJsonAsync("/api/guest-packages/plan",
                new GuestPackagesPlanRequest { Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = container.VmId }] }, ApiFactory.Json);
            planned = (await plan.Content.ReadFromJsonAsync<ApiResponse<GuestPackagesPlanDto>>(ApiFactory.Json))!.Data!.Guests.Single();
            var response = await _Client.PostAsJsonAsync("/api/guest-packages", new GuestPackagesRequest
            {
                Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = container.VmId }], Mode = PackageUpdateMode.Security, Snapshot = true
            }, ApiFactory.Json);
            var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
            Assert.That(body.Success, Is.True, body.Error?.Message);
            job = await WaitForJobAsync(body.Data!.Id);
        }
        finally
        {
            fake.Config.Remove("mp9");
        }

        Assert.Multiple(() =>
        {
            Assert.That(planned.SnapshotBlocked, Is.EqualTo(Messages.Packages_SnapshotUnavailableLxc), "la case grisée dit pourquoi");
            Assert.That(_Guests.Where(g => g.Blocked is null).Select(g => g.SnapshotBlocked), Has.All.Null, "les autres gardent leur snapshot");
            Assert.That(job.Steps.Select(s => s.State), Has.None.EqualTo(JobState.Error), string.Join(" ; ", job.Steps.Select(s => s.Message)));
            Assert.That(job.Steps.Count(s => s.Label.Contains("avant-", StringComparison.Ordinal)), Is.Zero, "pas d'étape de snapshot");
        });
    }

    [Test]
    public async Task Start_WhenOnePackage_ShouldLeaveTheOtherUpdatesPending()
    {
        var store = _Api.Services.GetRequiredService<IGuestPackageStore>();
        var guest = _Guests.Last(g => g is { Blocked: null, Manager: "apt", Type: GuestType.Qemu, Pending: >= 2 } && g.VmId % 10 != 3);
        var before = store.Pending(_Datacenter.Id, guest.VmId)!.Value.Read.Packages;
        var response = await _Client.PostAsJsonAsync("/api/guest-packages", new GuestPackagesRequest
        {
            Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = guest.VmId }], Mode = PackageUpdateMode.Package, Packages = [before[0]],
            Package = before[0], Snapshot = false
        }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        var job = await WaitForJobAsync(body.Data!.Id);
        var after = store.Pending(_Datacenter.Id, guest.VmId)!.Value.Read.Packages;

        Assert.Multiple(() =>
        {
            Assert.That(job.Steps.Select(s => s.State), Has.None.EqualTo(JobState.Error), string.Join(" ; ", job.Steps.Select(s => s.Message)));
            Assert.That(after, Does.Not.Contain(before[0]), "le paquet mis à jour sort de la liste");
            Assert.That(after, Is.EquivalentTo(before.Skip(1)), "les autres restent en attente");
        });
    }

    [Test]
    public async Task Start_WhenDebianIsEndOfLife_ShouldFailWithTheReasonSkipTheRebootCheckThenSucceedAfterTheArchive()
    {
        // Debian 11 at end of life: first pass fails (readable reason, never "Reboot required? no"), the next one archives and succeeds.
        var guest = _Guests.Where(g => g is { Blocked: null, Type: GuestType.Qemu, Windows: false } && g.VmId % 9 != 4 && g.VmId % 10 != 3).Skip(2).First();
        _Factory.FakePveState.PackagesEndOfLife[guest.VmId] = 0;
        try
        {
            var first = await RunAllAsync(guest.VmId);
            var second = await RunAllAsync(guest.VmId);
            Assert.Multiple(() =>
            {
                Assert.That(first.Steps.First(s => s.State == JobState.Error).Message, Does.Contain("bullseye-backports").And.Contain(Messages.Packages_Cause_MissingSecurity));
                Assert.That(first.Steps.Last(s => s.Label == Messages.Packages_Step_Reboot).State, Is.EqualTo(JobState.Skipped), "jamais « non » après un échec");
                Assert.That(second.Steps.Select(s => s.State), Has.None.EqualTo(JobState.Error), string.Join(" ; ", second.Steps.Select(s => s.Message)));
            });
        }
        finally
        {
            _Factory.FakePveState.PackagesEndOfLife.TryRemove(guest.VmId, out _);
        }
    }

    [TestCase("ubuntu")]
    [TestCase("centos")]
    [TestCase("almalinux")]
    [TestCase("rocky")]
    [TestCase("rhel")]
    public async Task Start_WhenAnotherOsIsEndOfLife_ShouldSucceedAfterTheVaultOrSayRhelIsOutOfSupport(string family)
    {
        // Ubuntu (old-releases), CentOS / AlmaLinux / Rocky (vault) archived and picked up in the same pass; RHEL says "end of life".
        var guest = _Guests.Where(g => g is { Blocked: null, Type: GuestType.Qemu, Windows: false } && g.VmId % 9 != 4 && g.VmId % 10 != 3).Skip(2).First();
        _Factory.FakePveState.PackagesVault[guest.VmId] = family;
        try
        {
            var job = await RunAllAsync(guest.VmId);
            if (family == "rhel")
                Assert.That(job.Steps.First(s => s.State == JobState.Error).Message, Does.Contain(Messages.Packages_Cause_RhelGone));
            else
                Assert.That(job.Steps.Select(s => s.State), Has.None.EqualTo(JobState.Error), string.Join(" ; ", job.Steps.Select(s => s.Message)));
        }
        finally
        {
            _Factory.FakePveState.PackagesVault.TryRemove(guest.VmId, out _);
        }
    }

    [TestCase("pfsense", null)]
    [TestCase("opnsense", null)]
    [TestCase("truenas", null)]
    [TestCase("pfsense-major", null)]
    [TestCase("truenas-core", "TrueNAS CORE")]
    public async Task Start_WhenGuestIsAnAppliance_ShouldUpdateTheSameBranchOnlyAndNeverTrueNasCore(string appliance, string? error)
    {
        // pfSense, OPNsense, TrueNAS SCALE through the same button; a new major alone is not pending (nothing started), TrueNAS CORE refused.
        var guest = _Guests.Where(g => g is { Blocked: null, Type: GuestType.Qemu, Windows: false } && g.VmId % 9 != 4 && g.VmId % 10 != 3).Skip(3).First();
        _Factory.FakePveState.PackagesAppliance[guest.VmId] = appliance;
        try
        {
            var job = await RunAllAsync(guest.VmId);
            var messages = string.Join(" ; ", job.Steps.Select(s => s.Message));
            if (error is null)
                Assert.That(job.Steps.Select(s => s.State), Has.None.EqualTo(JobState.Error), messages);
            else
                Assert.That(job.Steps.First(s => s.State == JobState.Error).Message, Does.Contain(error), messages);
        }
        finally
        {
            _Factory.FakePveState.PackagesAppliance.TryRemove(guest.VmId, out _);
        }
    }

    private async Task<JobDto> RunAllAsync(int vmId)
    {
        var response = await _Client.PostAsJsonAsync("/api/guest-packages", new GuestPackagesRequest
        {
            Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = vmId }], Mode = PackageUpdateMode.All, Snapshot = false
        }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        return await WaitForJobAsync(body.Data!.Id);
    }

    [Test]
    public async Task Start_WhenGuestExecIsRefused_ShouldSayTheAnswerWasUnreadableWithQmMessageAndHelpLink()
    {
        // QEMU agent that answers (software read) but qm refuses the command: stderr, no JSON, the script returns 125 (vm-certs).
        // A VM other than those of the other tests, without a snapshot (its name is unique to the minute).
        var guest = _Guests.Where(g => g is { Blocked: null, Type: GuestType.Qemu, Windows: false } && g.VmId % 9 != 4).Skip(1).First();
        _Factory.FakePveState.PackagesExecRefused[guest.VmId] = "Agent error: Command guest-exec has been disabled: the command is not allowed";
        JobDto job;
        try
        {
            var response = await _Client.PostAsJsonAsync("/api/guest-packages", new GuestPackagesRequest
            {
                Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = guest.VmId }], Mode = PackageUpdateMode.All, Snapshot = false
            }, ApiFactory.Json);
            var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
            Assert.That(body.Success, Is.True, body.Error?.Message);
            job = await WaitForJobAsync(body.Data!.Id);
        }
        finally
        {
            _Factory.FakePveState.PackagesExecRefused.TryRemove(guest.VmId, out _);
        }

        var failed = job.Steps.First(s => s.State == JobState.Error);

        Assert.Multiple(() =>
        {
            Assert.That(failed.Message, Does.StartWith(Messages.Packages_Exit125), "jamais « code 125 » seul");
            Assert.That(failed.Message, Does.Contain("Command guest-exec has been disabled"), "le message de qm joint");
            Assert.That(failed.Link?.Url, Is.EqualTo("/help/depannage"));
        });
    }

    /// <summary>Tunnel or node cut for longer than ten reads during the update: apt goes on inside the VM, wilco picks up its output on return.</summary>
    [Test]
    public async Task Start_WhenTheNodeIsCutForAMomentDuringTheUpdate_ShouldFollowItToItsEnd()
    {
        // Clock ×10, a read every 2 s: about 25 reads fail.
        var job = await StartWithACutAsync(TimeSpan.FromSeconds(5));

        Assert.That(job.Steps.Select(s => s.State), Has.None.EqualTo(JobState.Error), string.Join(" ; ", job.Steps.Select(s => $"{s.Label} : {s.Message}")));
    }

    [Test]
    public async Task Start_WhenTheCutLastsLongerThanTheSetting_ShouldStopFollowingAndSayForHowLong()
    {
        var setting = $"/api/settings/{PaquetsSettings.FollowCutMinutes.Key}";
        (await _Client.PutAsJsonAsync(setting, new SettingUpdateRequest { Value = "1" }, ApiFactory.Json)).EnsureSuccessStatusCode();
        try
        {
            // Clock ×10: 9 s make 90 s, more than the minute allowed.
            var job = await StartWithACutAsync(TimeSpan.FromSeconds(9));

            Assert.That(job.Steps.Where(s => s.State == JobState.Error).Select(s => s.Message), Has.Some.Contains("illisible depuis 1 min"));
        }
        finally
        {
            (await _Client.DeleteAsync(setting)).EnsureSuccessStatusCode();
        }
    }

    /// <summary>Update whose node stops answering right after the launch, for this time (real time).</summary>
    private async Task<JobDto> StartWithACutAsync(TimeSpan duration)
    {
        var guest = AutoGuest(1);
        var state = _Factory.FakePveState;
        var cut = new TaskCompletionSource();
        state.OnWrite = (_, path) =>
        {
            if (!path.EndsWith("/fake-ssh", StringComparison.Ordinal))
                return WriteFault.None;
            state.OnWrite = null;
            state.UnreadablePath = "/fake-ssh";
            cut.SetResult();
            return WriteFault.None;
        };
        try
        {
            var response = await _Client.PostAsJsonAsync("/api/guest-packages", new GuestPackagesRequest
            {
                Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = guest.VmId }], Mode = PackageUpdateMode.Security, Snapshot = false
            }, ApiFactory.Json);
            var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
            Assert.That(body.Success, Is.True, body.Error?.Message);
            await cut.Task.WaitAsync(TimeSpan.FromSeconds(60));
            await Task.Delay(duration);
            state.UnreadablePath = null;
            return await WaitForJobAsync(body.Data!.Id);
        }
        finally
        {
            (state.OnWrite, state.UnreadablePath) = (null, null);
        }
    }

    [Test]
    public async Task Start_WhenTheAgentStopsAnswering_ShouldRefuseBeforeLaunching()
    {
        var guest = _Guests.Where(g => g is { Blocked: null, Type: GuestType.Qemu, Windows: false } && g.VmId % 9 != 4).Skip(1).First();
        var fake = _Factory.FakePveState.Guest(guest.Node, "qemu", guest.VmId);
        var agent = fake.Config["agent"];
        fake.Config["agent"] = "0";
        try
        {
            var response = await _Client.PostAsJsonAsync("/api/guest-packages", new GuestPackagesRequest
            {
                Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = guest.VmId }], Mode = PackageUpdateMode.All, Snapshot = false
            }, ApiFactory.Json);
            var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
            Assert.Multiple(() =>
            {
                Assert.That(body.Success, Is.False, "refusé avant tout job");
                Assert.That(body.Error!.Message, Does.Contain(Messages.Packages_AgentSilent));
            });
        }
        finally
        {
            fake.Config["agent"] = agent;
        }
    }

    [Test]
    public async Task Start_WhenOnlyBlockedGuests_ShouldRefuseWithTheReason()
    {
        var blocked = _Guests.First(g => g.Blocked is not null);
        var response = await _Client.PostAsJsonAsync("/api/guest-packages", new GuestPackagesRequest
        {
            Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = blocked.VmId }]
        }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.Multiple(() =>
        {
            Assert.That(body.Success, Is.False);
            Assert.That(body.Error!.Message, Does.Contain(blocked.Blocked!));
        });
    }

    [Test]
    public async Task Start_WhenWindowsAndPackageMode_ShouldRefuseRatherThanInstallEverything()
    {
        var windows = _Guests.FirstOrDefault(g => g is { Windows: true, Blocked: null });
        if (windows is null)
            Assert.Ignore("aucune VM Windows simulée prête dans ce datacenter");
        var response = await _Client.PostAsJsonAsync("/api/guest-packages", new GuestPackagesRequest
        {
            Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = windows!.VmId }], Mode = PackageUpdateMode.Package, Packages = ["openssl"],
            Package = "openssl", Snapshot = false
        }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;

        Assert.Multiple(() =>
        {
            Assert.That(body.Success, Is.False, "« un paquet » deviendrait « Tout » sous Windows");
            Assert.That(body.Error?.Message, Does.Contain(windows.Name));
        });
    }

    [Test]
    public async Task Start_WhenWindowsAndKbsOnly_ShouldInstallThemRatherThanRefuse()
    {
        // "Install KB…" and "Fix" of a Windows vulnerability: the Windows VM goes in "one package" mode with KBs only.
        var windows = _Guests.FirstOrDefault(g => g is { Windows: true, Blocked: null } && g.VmId % 4 != 2 && g.Updates.Any(u => u.Kb is not null));
        if (windows is null)
            Assert.Ignore("aucune VM Windows simulée avec une KB en attente dans ce datacenter");
        var kb = windows!.Updates.First(u => u.Kb is not null).Kb!;
        var response = await _Client.PostAsJsonAsync("/api/guest-packages", new GuestPackagesRequest
        {
            Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = windows.VmId }], Mode = PackageUpdateMode.Package, Packages = [kb], Package = kb,
            Snapshot = false
        }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;

        Assert.That(body.Success, Is.True, body.Error?.Message);
        await WaitForJobAsync(body.Data!.Id);
    }

    [Test]
    public async Task Start_WhenWindowsAndRebootAllowed_ShouldRebootFollowAgainAndEndWithNothingPending()
    {
        var windows = _Guests.FirstOrDefault(g => g is { Windows: true, Blocked: null } && g.VmId % 4 == 3);
        if (windows is null)
            Assert.Ignore("aucune VM Windows avec winget simulée dans ce datacenter");
        Assert.That(windows!.Updates, Is.Not.Empty, "KB en attente lues avec les logiciels");
        var response = await _Client.PostAsJsonAsync("/api/guest-packages", new GuestPackagesRequest
        {
            Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = windows.VmId }], Mode = PackageUpdateMode.Security, Snapshot = false, Reboot = true
        }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        var job = await WaitForJobAsync(body.Data!.Id);
        var summary = (await _Client.GetFromJsonAsync<ApiResponse<GuestPackagesJobDto>>($"/api/guest-packages/jobs/{job.Id}", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(job.Steps.Select(s => s.State), Has.None.EqualTo(JobState.Error), string.Join(" ; ", job.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(summary.Guests.Single().Reboots, Is.GreaterThanOrEqualTo(1), "redémarrée quand Windows l'a demandé, suivi repris");
            Assert.That(summary.Guests.Single().RebootRequired, Is.False);
        });
    }

    [Test]
    public async Task Start_WhenTheAgentDoesNotComeBack_ShouldStopAfterTheWaitAndSayIt()
    {
        var silent = _Guests.FirstOrDefault(g => g is { Windows: true, Blocked: null } && g.VmId % 4 == 2);
        if (silent is null)
            Assert.Ignore("aucune VM Windows à agent muet simulée dans ce datacenter");
        // The VM stays without an agent after the requested reboot: reset it to new for the following tests that take the same Windows VM.
        try
        {
            await _Client.PutAsJsonAsync("/api/settings/operations.paquets.windows.attente-agent", new SettingUpdateRequest { Value = "1" }, ApiFactory.Json);
            var response = await _Client.PostAsJsonAsync("/api/guest-packages", new GuestPackagesRequest
            {
                Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = silent!.VmId }], Snapshot = false, Reboot = true
            }, ApiFactory.Json);
            var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
            Assert.That(body.Success, Is.True, body.Error?.Message);
            var job = await WaitForJobAsync(body.Data!.Id);
            var reboot = job.Steps.First(s => s.State == JobState.Error);
            var summary = (await _Client.GetFromJsonAsync<ApiResponse<GuestPackagesJobDto>>($"/api/guest-packages/jobs/{job.Id}", ApiFactory.Json))!.Data!;
            Assert.Multiple(() =>
            {
                Assert.That(reboot.Message, Does.Contain("1 min"), "attente bornée par le réglage, puis échec dit");
                Assert.That((summary.Guests.Single().AgentLost, summary.Guests.Single().AgentWaitMinutes), Is.EqualTo(((int?)1, 1)), "carte « Reprendre le suivi »");
                Assert.That(job.Steps.Where(s => s.Index > reboot.Index && !s.Label.StartsWith("Contr", StringComparison.Ordinal)).Select(s => s.State),
                    Has.None.EqualTo(JobState.Ok), "la suite n'est pas lancée");
            });
        }
        finally
        {
            _Factory.FakePveState.ResetWindowsUpdate(silent!.VmId);
        }
    }

    [Test]
    public void Plan_WhenWindowsUpdateIsDisabledByPolicy_ShouldGreyTheGuestWithTheReason()
    {
        var gpo = _Guests.FirstOrDefault(g => g.Windows && g.VmId % 4 == 1);
        if (gpo is null)
            Assert.Ignore("aucune VM Windows à stratégie simulée dans ce datacenter");
        Assert.That(gpo!.Blocked, Does.Contain("stratégie").Or.Contain("policy"));
    }

    // ------------------------------------------------------------------ automatic snapshot deletion

    /// <summary>apt VM (QEMU) whose update succeeds; the index picks a different one per test (one snapshot name per minute and per VM).</summary>
    private GuestPackagesGuestDto AutoGuest(int index)
    {
        // Neither the first nor the last two: those serve the other tests of this file (one snapshot name per minute and per VM).
        var middle = _Guests.Where(g => g is { Blocked: null, Manager: "apt", Type: GuestType.Qemu } && g.VmId % 10 != 3).Skip(1).SkipLast(2).ToList();
        Assert.That(middle, Has.Count.GreaterThan(index), "assez de VM apt dans le datacenter de test");
        return middle[index];
    }

    private async Task<(JobDto Job, GuestPackagesJobDto Summary)> StartAutoAsync(GuestPackagesGuestDto guest, SnapshotAutoDelete mode, int? hours = null, bool reboot = false)
    {
        var response = await _Client.PostAsJsonAsync("/api/guest-packages", new GuestPackagesRequest
        {
            Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = guest.VmId }], Mode = PackageUpdateMode.Security, Snapshot = true,
            AutoDelete = mode, AutoDeleteHours = hours, Reboot = reboot
        }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        var job = await WaitForJobAsync(body.Data!.Id);
        return (job, (await _Client.GetFromJsonAsync<ApiResponse<GuestPackagesJobDto>>($"/api/guest-packages/jobs/{job.Id}", ApiFactory.Json))!.Data!);
    }

    private async Task<List<string>> SnapshotNamesAsync(int vmId) =>
        [.. (await _Client.GetFromJsonAsync<ApiResponse<List<SnapshotDto>>>($"/api/datacenters/{_Datacenter.Id}/guests/{vmId}/snapshots", ApiFactory.Json))!.Data!
            .Select(s => s.Name)];

    /// <summary>Makes a scheduled deletion "due" (time passed) as if the delay had elapsed, then runs the scheduler once.</summary>
    private async Task RunDueAsync(long id)
    {
        var contexts = _Api.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        await using (var db = await contexts.CreateDbContextAsync())
            await db.SnapshotExpiries.Where(x => x.Id == id).ExecuteUpdateAsync(x => x.SetProperty(y => y.DueAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        await _Api.Services.GetRequiredService<ISnapshotExpiryService>().RunDueAsync(CancellationToken.None);
    }

    /// <summary>wilco stopped in the middle of the update: at the set time, the snapshot stays, the only way back.</summary>
    [Test]
    public async Task RunDueAsync_WhenTheUpdateWasInterrupted_ShouldKeepTheSnapshot()
    {
        var guest = AutoGuest(1);
        var (job, summary) = await StartAutoAsync(guest, SnapshotAutoDelete.Hour);
        var planned = summary.AutoDeletes.Single();
        await SetJobStateAsync(job.Id, JobState.Interrupted);

        await RunDueAsync(planned.Id);
        var after = (await _Client.GetFromJsonAsync<ApiResponse<GuestPackagesJobDto>>($"/api/guest-packages/jobs/{job.Id}", ApiFactory.Json))!.Data!.AutoDeletes.Single();
        var left = await SnapshotNamesAsync(guest.VmId);

        Assert.Multiple(() =>
        {
            Assert.That(planned.State, Is.EqualTo(SnapshotAutoState.Planned));
            Assert.That(after.State, Is.EqualTo(SnapshotAutoState.Kept), after.Detail);
            Assert.That(left, Has.Some.EqualTo(planned.Snapshot), "snapshot de retour supprimé");
        });
        await DeleteKeptSnapshotsAsync(job.Id);
    }

    /// <summary>State of the job in the database, as another start of the API reads it.</summary>
    private async Task SetJobStateAsync(string jobId, JobState state)
    {
        await using var db = await _Api.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        Assert.That(await db.Jobs.Where(j => j.Id == jobId).ExecuteUpdateAsync(j => j.SetProperty(x => x.State, state)), Is.EqualTo(1));
    }

    /// <summary>"0 min": successful update, VM rebooted, the QEMU agent answers (ping and simple command): the snapshot is deleted at the end of the job.</summary>
    [Test]
    public async Task Start_WhenAutoDeleteNowAndTheAgentAnswers_ShouldDeleteTheSnapshotAtTheEnd()
    {
        var guest = AutoGuest(0);
        var (job, summary) = await StartAutoAsync(guest, SnapshotAutoDelete.Now, reboot: true);
        var auto = summary.AutoDeletes.Single();
        var left = await SnapshotNamesAsync(guest.VmId);

        Assert.Multiple(() =>
        {
            Assert.That(job.Steps.Select(s => s.State), Has.None.EqualTo(JobState.Error), string.Join(" ; ", job.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(job.Steps[^1].Label, Does.Contain(guest.Name), "étape de contrôle de l'agent en dernier");
            Assert.That((auto.State, auto.Mode), Is.EqualTo((SnapshotAutoState.Done, SnapshotAutoDelete.Now)), auto.Detail);
            Assert.That(summary.Guests.Single().Snapshot, Is.Null, "le bilan ne montre plus le snapshot supprimé");
            Assert.That(left, Has.None.EqualTo(auto.Snapshot), "supprimé dans Proxmox");
        });
    }

    /// <summary>
    ///     "My tasks" banner: like any VM action, three bars stacked under the job, one after the other: the snapshot, the
    ///     update (no Proxmox UPID: local bar) then the snapshot deletion.
    /// </summary>
    [Test]
    public async Task Start_WhenAutoDeleteNow_ShouldShowTheSnapshotThenTheUpdateThenTheDeletionAsBars()
    {
        var guest = AutoGuest(0);
        var (job, _) = await StartAutoAsync(guest, SnapshotAutoDelete.Now, reboot: true);
        var bars = _Api.Services.GetRequiredService<ITaskTracker>().GetRecent().Where(t => t.JobId == job.Id && t.EndedAt is not null)
            .OrderBy(t => t.EndedAt).ToList();
        var order = bars.Select(t => t.IsLocal ? "update" : t.Type).Where(k => k is "qmsnapshot" or "vzsnapshot" or "update" or "qmdelsnapshot" or "vzdelsnapshot").ToList();

        Assert.Multiple(() =>
        {
            Assert.That(order, Has.Count.EqualTo(3), string.Join(" ; ", bars.Select(t => $"{t.Type}/{t.Description}")));
            Assert.That(order[0], Does.EndWith("snapshot").And.Not.Contain("del"), "la barre du snapshot d'abord");
            Assert.That(order[1], Is.EqualTo("update"), "puis celle de la mise à jour");
            Assert.That(order[2], Does.Contain("delsnapshot"), "puis celle de la suppression du snapshot");
            Assert.That(bars.Single(t => t.IsLocal), Has.Property(nameof(TaskDto.State)).EqualTo(TaskState.Ok).And.Property(nameof(TaskDto.Description)).Contain(guest.Name));
        });
    }

    /// <summary>VM page: the local bar of the update carries the VM number and the progress "done out of total".</summary>
    [Test]
    public async Task Start_WhenTheUpdateRuns_ShouldGiveTheLocalBarTheVmAndItsProgress()
    {
        var guest = AutoGuest(0);
        var (job, _) = await StartAutoAsync(guest, SnapshotAutoDelete.Now, reboot: true);
        var bar = _Api.Services.GetRequiredService<ITaskTracker>().GetRecent().Single(t => t.JobId == job.Id && t.IsLocal);

        Assert.Multiple(() =>
        {
            Assert.That(bar.TargetId, Is.EqualTo(guest.VmId.ToString(System.Globalization.CultureInfo.InvariantCulture)), "la fiche de cette VM la reconnaît");
            Assert.That(bar.ProgressDone, Is.Not.Null, "avancement annoncé pendant la mise à jour");
        });
    }

    /// <summary>"0 min": a reboot is still required (nothing did it): the VM has not proven it comes back up, the snapshot is kept and says so.</summary>
    [Test]
    public async Task Start_WhenAutoDeleteNowButARebootIsStillNeeded_ShouldKeepTheSnapshotAndSayWhy()
    {
        var guest = AutoGuest(1);
        var (_, summary) = await StartAutoAsync(guest, SnapshotAutoDelete.Now);
        var auto = summary.AutoDeletes.Single();
        var left = await SnapshotNamesAsync(guest.VmId);

        Assert.Multiple(() =>
        {
            Assert.That(auto.State, Is.EqualTo(SnapshotAutoState.Kept));
            Assert.That(auto.Detail, Is.EqualTo(Messages.Packages_Auto_Kept_RebootPending));
            Assert.That(left, Has.Some.EqualTo(auto.Snapshot), "snapshot gardé");
            Assert.That(summary.Guests.Single().Snapshot, Is.EqualTo(auto.Snapshot));
        });
    }

    /// <summary>One-hour delay: the scheduled time is recorded (in the database), the snapshot stays; once the time comes, the scheduler deletes it and audits it.</summary>
    [Test]
    public async Task Start_WhenAutoDeleteAfterAnHour_ShouldPlanItThenDeleteItWhenDue()
    {
        var guest = AutoGuest(2);
        var (_, summary) = await StartAutoAsync(guest, SnapshotAutoDelete.Hour);
        var planned = summary.AutoDeletes.Single();
        var before = await SnapshotNamesAsync(guest.VmId);

        await RunDueAsync(planned.Id);
        var after = (await _Client.GetFromJsonAsync<ApiResponse<GuestPackagesJobDto>>($"/api/guest-packages/jobs/{summary.JobId}", ApiFactory.Json))!.Data!;
        var left = await SnapshotNamesAsync(guest.VmId);
        var audit = await _Client.GetStringAsync($"/api/audit?datacenterId={_Datacenter.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(planned.State, Is.EqualTo(SnapshotAutoState.Planned));
            Assert.That(planned.DueAt, Is.GreaterThan(Now.AddMinutes(55)).And.LessThan(Now.AddMinutes(65)));
            Assert.That(before, Has.Some.EqualTo(planned.Snapshot), "gardé jusqu'à l'heure prévue");
            Assert.That(after.AutoDeletes.Single().State, Is.EqualTo(SnapshotAutoState.Done), after.AutoDeletes.Single().Detail);
            Assert.That(after.Guests.Single().Snapshot, Is.Null);
            Assert.That(left, Has.None.EqualTo(planned.Snapshot), "supprimé à l'heure dite");
            Assert.That(audit, Does.Contain(planned.Snapshot), "audité");
        });
    }

    /// <summary>Cancelled while still scheduled: the snapshot stays, even once the time has passed; a second cancellation is refused.</summary>
    [Test]
    public async Task CancelAutoDelete_WhenStillPlanned_ShouldKeepTheSnapshotEvenWhenDue()
    {
        var guest = AutoGuest(2);
        var (_, summary) = await StartAutoAsync(guest, SnapshotAutoDelete.Day);
        var planned = summary.AutoDeletes.Single();

        using var cancelled = await _Client.PostAsJsonAsync($"/api/guest-packages/snapshot-auto/{planned.Id}/cancel", new { }, ApiFactory.Json);
        var body = (await cancelled.Content.ReadFromJsonAsync<ApiResponse<SnapshotAutoDto>>(ApiFactory.Json))!;
        await RunDueAsync(planned.Id);
        var left = await SnapshotNamesAsync(guest.VmId);
        using var again = await _Client.PostAsJsonAsync($"/api/guest-packages/snapshot-auto/{planned.Id}/cancel", new { }, ApiFactory.Json);
        // Cleanup: the kept snapshot is deleted (the VM serves other tests of this file).
        await DeleteKeptSnapshotsAsync(summary.JobId);

        Assert.Multiple(() =>
        {
            Assert.That(planned.DueAt, Is.GreaterThan(Now.AddHours(23)));
            Assert.That(body.Success, Is.True, body.Error?.Message);
            Assert.That(body.Data!.State, Is.EqualTo(SnapshotAutoState.Cancelled));
            Assert.That(left, Has.Some.EqualTo(planned.Snapshot), "annulée : le snapshot reste");
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        });
    }

    /// <summary>"Delete the N snapshots" (by hand) while an automatic deletion is scheduled: it is cancelled, with the reason.</summary>
    [Test]
    public async Task DeleteSnapshots_WhenAnAutoDeleteIsPlanned_ShouldCancelThePlannedOne()
    {
        var guest = AutoGuest(2);
        var (_, summary) = await StartAutoAsync(guest, SnapshotAutoDelete.Week);
        var planned = summary.AutoDeletes.Single();

        await DeleteKeptSnapshotsAsync(summary.JobId);
        var after = (await _Client.GetFromJsonAsync<ApiResponse<GuestPackagesJobDto>>($"/api/guest-packages/jobs/{summary.JobId}", ApiFactory.Json))!.Data!;
        var left = await SnapshotNamesAsync(guest.VmId);
        await RunDueAsync(planned.Id);

        Assert.Multiple(() =>
        {
            Assert.That(planned.State, Is.EqualTo(SnapshotAutoState.Planned));
            Assert.That(after.AutoDeletes.Single().State, Is.EqualTo(SnapshotAutoState.Cancelled));
            Assert.That(after.AutoDeletes.Single().Detail, Is.EqualTo(Messages.Packages_Auto_ManualDelete));
            Assert.That(left, Has.None.EqualTo(planned.Snapshot));
        });
    }

    /// <summary>Snapshot deleted by hand from the Snapshots tab: its scheduled deletion is cancelled, so it does not target a future snapshot of the same name.</summary>
    [Test]
    public async Task DeleteSnapshot_WhenAnAutoDeleteIsPlannedForIt_ShouldCancelThePlannedOne()
    {
        var guest = AutoGuest(2);
        var (_, summary) = await StartAutoAsync(guest, SnapshotAutoDelete.Week);
        var planned = summary.AutoDeletes.Single();

        using var deleted = await _Client.DeleteAsync(
            $"/api/datacenters/{_Datacenter.Id}/guests/{guest.VmId}/snapshots/{Uri.EscapeDataString(planned.Snapshot)}?confirmName={Uri.EscapeDataString(guest.Name)}");
        // The cancellation is done before the request returns: no waiting.
        var after = (await _Client.GetFromJsonAsync<ApiResponse<GuestPackagesJobDto>>($"/api/guest-packages/jobs/{summary.JobId}", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(after.AutoDeletes.Single().State, Is.EqualTo(SnapshotAutoState.Cancelled));
            Assert.That(after.AutoDeletes.Single().Detail, Is.EqualTo(Messages.Packages_Auto_ManualDelete));
        });
    }

    private async Task DeleteKeptSnapshotsAsync(string jobId)
    {
        using var deleted = await _Client.PostAsJsonAsync($"/api/guest-packages/jobs/{jobId}/snapshots/delete", new { }, ApiFactory.Json);
        var body = (await deleted.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        Assert.That(body.Data!.Title, Does.StartWith("Supprimer le snapshot").Or.Contain(" snapshots "), "singulier pour une VM");
        Assert.That(body.Data.Title, Does.Not.Contain("1 snapshots"));
        await WaitForJobAsync(body.Data!.Id);
    }

    /// <summary>Failed update: the scheduled deletion is dropped, the snapshot is kept to roll back.</summary>
    [Test]
    public async Task Start_WhenTheUpdateFailsWithAnAutoDelete_ShouldKeepTheSnapshot()
    {
        var failing = _Guests.FirstOrDefault(g => g is { Blocked: null, Manager: "apt", Type: GuestType.Qemu } && g.VmId % 10 == 3);
        if (failing is null)
            Assert.Ignore("aucune VM à mise à jour en échec simulée dans ce datacenter");
        var (job, summary) = await StartAutoAsync(failing!, SnapshotAutoDelete.Hour);
        var auto = summary.AutoDeletes.Single();

        Assert.Multiple(() =>
        {
            Assert.That(job.Steps.Select(s => s.State), Has.Some.EqualTo(JobState.Error));
            Assert.That(auto.State, Is.EqualTo(SnapshotAutoState.Kept));
            Assert.That(auto.Detail, Is.EqualTo(Messages.Packages_Auto_Kept_UpdateFailed));
        });
    }

    [Test]
    public async Task Start_WhenTheCustomDelayIsOutOfRange_ShouldBeRefused()
    {
        var guest = AutoGuest(0);
        using var response = await _Client.PostAsJsonAsync("/api/guest-packages", new GuestPackagesRequest
        {
            Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = guest.VmId }], Snapshot = true, AutoDelete = SnapshotAutoDelete.Custom,
            AutoDeleteHours = SnapshotExpiryRules.CustomMaxHours + 1
        }, ApiFactory.Json);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    private Task<JobDto> WaitForJobAsync(string id) => _Client.PollJobAsync(id, 150);

    private static string Describe(JobDto job) => string.Join(" ; ", job.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}"));

    private async Task<(JobDto Job, GuestPackagesJobDto Summary)> StartAsync(GuestPackagesGuestDto guest, bool reboot)
    {
        var response = await _Client.PostAsJsonAsync("/api/guest-packages", new GuestPackagesRequest
        {
            Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = guest.VmId }], Mode = PackageUpdateMode.Security, Snapshot = false, Reboot = reboot
        }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        var job = await WaitForJobAsync(body.Data!.Id);
        return (job, (await _Client.GetFromJsonAsync<ApiResponse<GuestPackagesJobDto>>($"/api/guest-packages/jobs/{job.Id}", ApiFactory.Json))!.Data!);
    }

    /// <summary>
    ///     "Reboot if required": the reboot only counts as done when its Proxmox task ends successfully. The task
    ///     fails: the step is in failure, the summary does not say "rebooted" and the reboot requirement remains.
    /// </summary>
    [Test]
    public async Task Start_WhenTheRebootTaskFails_ShouldNotCountTheRebootDoneAndKeepTheRebootNeeded()
    {
        var guest = AutoGuest(2);
        _Factory.FakePveState.RebootTaskFailures.Add(guest.VmId);
        JobDto job;
        GuestPackagesJobDto summary;
        try
        {
            (job, summary) = await StartAsync(guest, reboot: true);
        }
        finally
        {
            _Factory.FakePveState.RebootTaskFailures.Remove(guest.VmId);
        }

        var outcome = summary.Guests.Single();
        Assert.Multiple(() =>
        {
            Assert.That(job.Steps.Where(s => s.Label == Messages.Packages_Step_Reboot).Select(s => s.State), Has.Some.EqualTo(JobState.Error), "l'échec du redémarrage est dit : " + Describe(job));
            Assert.That(outcome.Rebooted, Is.False, "jamais « redémarrée » quand la tâche a échoué");
            Assert.That(outcome.RebootRequired, Is.True, "le besoin de redémarrage reste affiché");
        });
    }

    /// <summary>
    ///     Out-of-support Windows Server: once everything Windows Update delivered is installed, a search that returns nothing is not
    ///     "up to date" but the "out of support" failure.
    /// </summary>
    [Test]
    public async Task Start_WhenWindowsServerIsOutOfSupportAndNothingIsDelivered_ShouldFailWithTheEndOfSupportReason()
    {
        var windows = _Guests.FirstOrDefault(g => g is { Windows: true, Blocked: null } && g.VmId % 5 == 0 && g.VmId % 4 == 2);
        Assert.That(windows, Is.Not.Null, "une VM Windows Server 2012 R2 sans KB permanente est attendue dans le labo de démo");

        // The first passes deliver what Windows Update offers (including what the previous pass brings up); the third one returns nothing.
        await StartAsync(windows!, reboot: false);
        await StartAsync(windows!, reboot: false);
        var (job, summary) = await StartAsync(windows!, reboot: false);

        var failure = string.Join(" ; ", job.Steps.Where(s => s.State == JobState.Error).Select(s => s.Message));
        Assert.Multiple(() =>
        {
            Assert.That(job.Steps.Select(s => s.State), Has.Some.EqualTo(JobState.Error), "jamais un faux succès : " + Describe(job));
            Assert.That(failure, Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Packages_Failed_WindowsEndOfSupport, windows!.System)));
            Assert.That(summary.Guests.Single().Updated, Is.EqualTo(0));
        });
    }

    [Test]
    public async Task VmEcarteesSontNommeesAvecLeurMotif()
    {
        var ready = _Guests.First(g => g is { Blocked: null, Manager: "apt", Type: GuestType.Qemu } && g.VmId % 10 != 3);
        var blocked = _Guests.First(g => g.Blocked is not null);
        var response = await _Client.PostAsJsonAsync("/api/guest-packages", new GuestPackagesRequest
        {
            Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = ready.VmId }, new GuestTarget { DatacenterId = _Datacenter.Id, VmId = blocked.VmId }],
            Mode = PackageUpdateMode.Security
        }, ApiFactory.Json);
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        var job = await WaitForJobAsync(body.Data!.Id);

        Assert.That(job.Steps.Select(s => s.Label), Has.Some.Contain(blocked.Name).And.Contain(blocked.Blocked!), "la VM écartée est nommée avec son motif");
    }
}
