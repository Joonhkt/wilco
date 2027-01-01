using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Moving against two fake clusters that can reach each other: plan (path, missing VLAN), addresses checked,
///     direct link (remote_migrate, live, new address through cloud-init, original kept locked), reminder pushed back, deletion of
///     the original; and, without Sys.Incoming at the destination, the route through the shared PBS (backup, restore, start).
/// </summary>
[TestFixture]
public sealed class RelocationIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    internal const int VmId = 4321;

    [Test]
    public async Task Relocate_WhenDirectLinkAndVlanMissing_ShouldMoveLiveWithTheNewIpAndKeepTheOriginal()
    {
        var factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await factory.InitializeTwoFakePvesAsync();
        using var client = factory.CreateClient();
        await PrepareAsync(factory);
        var (paris, lyon) = await DatacentersAsync(client);
        await SshAsync(client, paris.Id);
        var targets = new[] { new GuestTarget { DatacenterId = paris.Id, VmId = VmId } };

        var plan = await PostAsync<RelocationPlanDto>(client, "/api/relocations/plan", new RelocationPlanRequest { Targets = targets });
        var nic = plan.Guests.Single().Nics.Single();
        var taken = (await PostAsync<RelocationCheckDto>(client, "/api/relocations/check", Check(targets, lyon.Id, "172.22.40.1"))).Ips;
        var free = (await PostAsync<RelocationCheckDto>(client, "/api/relocations/check", Check(targets, lyon.Id, "172.22.40.21"))).Ips;
        var proposed = (await PostAsync<RelocationCheckDto>(client, "/api/relocations/check", Check(targets, lyon.Id, "172.22.40.1", true))).Ips;

        Assert.Multiple(() =>
        {
            Assert.That(plan.DestinationId, Is.EqualTo(lyon.Id));
            Assert.That(plan.Mode, Is.EqualTo(RelocationMode.Direct));
            Assert.That(plan.Destinations.Single().Mode, Is.EqualTo(RelocationMode.Direct));
            Assert.That(plan.Nodes, Has.Count.EqualTo(3));
            Assert.That(plan.Storages, Does.Contain("ceph-vm"));
            Assert.That(plan.Networks.Select(n => n.Name), Does.Contain("vnet40").And.Not.Contain("vnet30"));
            Assert.That((nic.Present, nic.Vlan, nic.Ip), Is.EqualTo((false, (int?)30, "10.0.130.21")));
            Assert.That(plan.Guests.Single().AutoIp, Is.True, "cloud-init");
            Assert.That(taken.Single().Refusal, Is.EqualTo(Messages.Relocation_Ip_Reserved), "passerelle");
            Assert.That(free.Single().Refusal, Is.Null);
            Assert.That((proposed.Single().Refusal, proposed.Single().Ip), Is.EqualTo(((string?)null, "172.22.40.2")), "passerelle proposée : la première libre");
        });

        var job = await PostAsync<JobDto>(client, "/api/relocations", new RelocateRequest
        {
            Targets = targets, DestinationId = lyon.Id, Storage = "ceph-vm",
            Nics = [new RelocationNicChoice { VmId = VmId, Key = "net0", Network = "vnet40", Ip = "172.22.40.21" }]
        });
        var finished = await WaitForJobAsync(client, job.Id);
        var row = (await GetAsync<IReadOnlyList<RelocationDto>>(client, $"/api/relocations/job/{job.Id}")).Single();
        var arrived = await GuestAsync(factory.CreateFakePve2Client(), VmId);
        var original = await GuestAsync(factory.CreateFakePveClient(), VmId);

        Assert.Multiple(() =>
        {
            Assert.That(finished.State, Is.EqualTo(JobState.Ok), string.Join(" | ", finished.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(row.State, Is.EqualTo(RelocationState.Done));
            Assert.That(row.NewIp, Is.EqualTo("172.22.40.21"));
            Assert.That(row.TargetVmId, Is.EqualTo(VmId), "même n° d'office");
            Assert.That(row.ManualIp, Is.False);
            Assert.That(row.Interrupted, Is.True, "redémarrage pour la nouvelle adresse");
            Assert.That(row.ReminderAt, Is.GreaterThan(DateTimeOffset.UtcNow.AddDays(6)));
            Assert.That(arrived.Status, Is.EqualTo("running"));
            Assert.That(arrived.Config["net0"], Does.Contain("bridge=vnet40").And.Contain("BC:24:11:AA:00:01"), "MAC gardée");
            Assert.That(arrived.Config["ipconfig0"], Is.EqualTo("ip=172.22.40.21/24,gw=172.22.40.1"));
            Assert.That(arrived.Config["scsi0"], Does.StartWith("ceph-vm:"));
            Assert.That((original.Status, original.Lock), Is.EqualTo(("stopped", "migrate")), "originale gardée arrêtée");
        });

        var kept = await GetAsync<IReadOnlyList<RelocationDto>>(client, "/api/relocations/kept");
        // Rights: a key narrowed to a Paris storage touches the datacenter without seeing the VM: neither named nor listed.
        var storageOnly = await PostAsync<ObjectGroupDto>(client, "/api/rights/objects/groups", new ObjectGroupUpsertRequest
        {
            Name = "stockage-" + Guid.NewGuid().ToString("N")[..6],
            Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.Storage, Id = global::Entities.Services.AccessRules.StorageScopeId(paris.Id, "ceph-vm"), Label = "ceph-vm" }]
        });
        var narrowedKey = await PostAsync<ApiTokenCreatedDto>(client, "/api/me/tokens", new ApiTokenCreateRequest
        {
            Name = "stockage-" + Guid.NewGuid().ToString("N")[..6], Days = 1, Scope = global::Entities.Services.ApiTokenScopes.ReadAll, Perimeter = [storageOnly.Id]
        });
        using var narrowed = factory.CreateClient();
        narrowed.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", narrowedKey.Token);
        var keptNarrowed = await GetAsync<IReadOnlyList<RelocationDto>>(narrowed, "/api/relocations/kept");
        Assert.That(keptNarrowed, Is.Empty, "VM gardée hors des droits de la clé");
        var reminders = await GetAsync<IReadOnlyList<RelocationDto>>(client, "/api/relocations/reminders");
        var kept7 = await PostAsync<IReadOnlyList<RelocationDto>>(client, "/api/relocations/keep", new RelocationIdsRequest { Ids = [row.Id] });
        var delete = await PostAsync<JobDto>(client, "/api/relocations/delete-kept", new RelocationIdsRequest { Ids = [row.Id] });
        var deleted = await WaitForJobAsync(client, delete.Id);
        var after = (await GetAsync<IReadOnlyList<RelocationDto>>(client, $"/api/relocations/job/{job.Id}")).Single();
        using var pve = factory.CreateFakePveClient();
        var gone = await pve.GetAsync($"api2/json/nodes/{original.Node}/qemu/{VmId}/status/current");

        Assert.Multiple(() =>
        {
            Assert.That(kept.Select(k => (k.KeptDatacenterId, k.VmId)), Does.Contain((paris.Id, VmId)));
            Assert.That(reminders, Is.Empty, "rappel pas encore dû");
            Assert.That(kept7.Single().ReminderAt, Is.GreaterThanOrEqualTo(row.ReminderAt));
            Assert.That(deleted.State, Is.EqualTo(JobState.Ok), string.Join(" | ", deleted.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(after.State, Is.EqualTo(RelocationState.Deleted));
            Assert.That(gone.IsSuccessStatusCode, Is.False, "originale supprimée");
        });
    }

    [Test]
    public async Task Return_WhenTheVmWasStopped_ShouldLeaveTheOriginalStopped()
    {
        var factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await factory.InitializeTwoFakePvesAsync();
        using var client = factory.CreateClient();
        await PrepareAsync(factory, start: false);
        var (paris, lyon) = await DatacentersAsync(client);
        await SshAsync(client, paris.Id);
        var targets = new[] { new GuestTarget { DatacenterId = paris.Id, VmId = VmId } };
        var job = await PostAsync<JobDto>(client, "/api/relocations", new RelocateRequest
        {
            Targets = targets, DestinationId = lyon.Id, Storage = "ceph-vm",
            Nics = [new RelocationNicChoice { VmId = VmId, Key = "net0", Network = "vnet40", Ip = "172.22.40.21" }]
        });
        var moved = await WaitForJobAsync(client, job.Id);
        var row = (await GetAsync<IReadOnlyList<RelocationDto>>(client, $"/api/relocations/job/{job.Id}")).Single();
        var back = await WaitForJobAsync(client, (await PostAsync<JobDto>(client, "/api/relocations/return", new RelocationIdsRequest { Ids = [row.Id] })).Id);
        var original = await GuestAsync(factory.CreateFakePveClient(), VmId);
        var copy = await GuestAsync(factory.CreateFakePve2Client(), VmId);

        Assert.Multiple(() =>
        {
            Assert.That(moved.State, Is.EqualTo(JobState.Ok), string.Join(" | ", moved.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(back.State, Is.EqualTo(JobState.Ok), string.Join(" | ", back.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That((original.Status, original.Lock), Is.EqualTo(("stopped", (string?)null)), "arrêtée avant le déménagement : revenue arrêtée, déverrouillée");
            Assert.That(copy.Status, Is.EqualTo("stopped"));
        });
    }

    [Test]
    public async Task ReturnAndDeleteKept_WhenTheNumberCarriesAnotherVmThanTheRelocatedOne_ShouldRefuseAndTouchNothing()
    {
        var factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await factory.InitializeTwoFakePvesAsync();
        using var client = factory.CreateClient();
        await PrepareAsync(factory, start: false);
        var (paris, lyon) = await DatacentersAsync(client);
        await SshAsync(client, paris.Id);
        var job = await PostAsync<JobDto>(client, "/api/relocations", new RelocateRequest
        {
            Targets = [new GuestTarget { DatacenterId = paris.Id, VmId = VmId }], DestinationId = lyon.Id, Storage = "ceph-vm",
            Nics = [new RelocationNicChoice { VmId = VmId, Key = "net0", Network = "vnet40", Ip = "172.22.40.21" }]
        });
        await WaitForJobAsync(client, job.Id);
        var row = (await GetAsync<IReadOnlyList<RelocationDto>>(client, $"/api/relocations/job/{job.Id}")).Single();
        // Original deleted by hand then number reused: the VM with the number no longer carries the name noted by the move.
        await using (var db = await factory.Services.GetRequiredService<IDbContextFactory<Wilco.Api.Data.WilcoDbContext>>().CreateDbContextAsync())
            await db.Relocations.Where(r => r.Id == row.Id).ExecuteUpdateAsync(set => set.SetProperty(r => r.Name, "vm-d-avant"));

        var back = await client.PostAsJsonAsync("/api/relocations/return", new RelocationIdsRequest { Ids = [row.Id] }, ApiFactory.Json);
        var delete = await client.PostAsJsonAsync("/api/relocations/delete-kept", new RelocationIdsRequest { Ids = [row.Id] }, ApiFactory.Json);
        var stranger = await GuestAsync(factory.CreateFakePveClient(), VmId);

        Assert.Multiple(() =>
        {
            Assert.That(back.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "« Retour » ne démarre pas la VM qui a repris le n°");
            Assert.That(delete.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "« Supprimer la VM gardée » ne la détruit pas");
            Assert.That((stranger.Status, stranger.Lock), Is.EqualTo(("stopped", "migrate")), "ni déverrouillée, ni démarrée, ni supprimée");
        });
    }

    [Test]
    public async Task DeleteKept_WhenOtherVmReusedTheNumber_ShouldRefuse()
    {
        var factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await factory.InitializeTwoFakePvesAsync();
        using var client = factory.CreateClient();
        await PrepareAsync(factory, start: false);
        var (paris, lyon) = await DatacentersAsync(client);
        await SshAsync(client, paris.Id);
        var job = await PostAsync<JobDto>(client, "/api/relocations", new RelocateRequest
        {
            Targets = [new GuestTarget { DatacenterId = paris.Id, VmId = VmId }], DestinationId = lyon.Id, Storage = "ceph-vm",
            Nics = [new RelocationNicChoice { VmId = VmId, Key = "net0", Network = "vnet40", Ip = "172.22.40.21" }]
        });
        await WaitForJobAsync(client, job.Id);
        var row = (await GetAsync<IReadOnlyList<RelocationDto>>(client, $"/api/relocations/job/{job.Id}")).Single();
        // Destination copy deleted then number reused by another VM: it no longer carries the name of the moved VM.
        using (var lyonPve = factory.CreateFakePve2Client())
        {
            var copy = await GuestAsync(lyonPve, VmId);
            var renamed = await lyonPve.PutAsync($"api2/json/nodes/{copy.Node}/qemu/{VmId}/config", new FormUrlEncodedContent(new Dictionary<string, string> { ["name"] = "autre-vm" }));
            Assert.That(renamed.IsSuccessStatusCode, Is.True, await renamed.Content.ReadAsStringAsync());
        }

        factory.Services.GetRequiredService<Wilco.Api.Services.IInventoryService>().Invalidate(lyon.Id);
        var delete = await client.PostAsJsonAsync("/api/relocations/delete-kept", new RelocationIdsRequest { Ids = [row.Id] }, ApiFactory.Json);
        var back = await client.PostAsJsonAsync("/api/relocations/return", new RelocationIdsRequest { Ids = [row.Id] }, ApiFactory.Json);
        var original = await GuestAsync(factory.CreateFakePveClient(), VmId);

        Assert.Multiple(() =>
        {
            Assert.That(delete.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "la VM gardée n'est pas supprimée : l'autre côté n'est plus la copie");
            Assert.That(back.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "« Retour » n'arrête pas la VM qui a repris le n°");
            Assert.That(original.Lock, Is.EqualTo("migrate"), "originale ni supprimée ni déverrouillée");
        });
    }

    [Test]
    public async Task Relocate_WhenNoIncomingRightButSharedPbs_ShouldGoThroughThePbs()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeTwoFakePvesAsync(o => o with { PbsNamespace = "commun" },
            o => o with { PbsNamespace = "commun", DeniedPrivileges = [RelocationRulesPrivilege] });
        using var client = factory.CreateClient();
        await PrepareAsync(factory);
        var (paris, lyon) = await DatacentersAsync(client);
        var targets = new[] { new GuestTarget { DatacenterId = paris.Id, VmId = VmId } };

        var plan = await PostAsync<RelocationPlanDto>(client, "/api/relocations/plan", new RelocationPlanRequest { Targets = targets });

        Assert.Multiple(() =>
        {
            Assert.That(plan.Mode, Is.EqualTo(RelocationMode.Pbs));
            Assert.That((plan.PbsStorage, plan.PbsTargetStorage), Is.EqualTo(("pbs", "pbs")));
            Assert.That(plan.Estimate, Is.Not.Null);
            Assert.That(plan.Destinations.Single().Detail, Does.Contain(RelocationRulesPrivilege));
        });

        var job = await PostAsync<JobDto>(client, "/api/relocations", new RelocateRequest
        {
            Targets = targets, DestinationId = lyon.Id, Storage = "ceph-vm", Nics = [new RelocationNicChoice { VmId = VmId, Key = "net0", Network = "vnet40", Ip = "172.22.40.21" }]
        });
        var finished = await WaitForJobAsync(client, job.Id);
        var row = (await GetAsync<IReadOnlyList<RelocationDto>>(client, $"/api/relocations/job/{job.Id}")).Single();
        var arrived = await GuestAsync(factory.CreateFakePve2Client(), VmId);
        var original = await GuestAsync(factory.CreateFakePveClient(), VmId);

        Assert.Multiple(() =>
        {
            Assert.That(finished.State, Is.EqualTo(JobState.Ok), string.Join(" | ", finished.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That((row.State, row.Mode, row.Interrupted), Is.EqualTo((RelocationState.Done, RelocationMode.Pbs, true)));
            Assert.That(arrived.Status, Is.EqualTo("running"));
            Assert.That(arrived.Config["name"], Is.EqualTo("db-01"));
            Assert.That(arrived.Config["net0"], Does.Contain("bridge=vnet40").And.Contain("BC:24:11:AA:00:01"));
            Assert.That(arrived.Config["ipconfig0"], Is.EqualTo("ip=172.22.40.21/24,gw=172.22.40.1"));
            Assert.That((original.Status, original.Lock), Is.EqualTo(("stopped", (string?)null)));
        });
    }

    [Test]
    public async Task Relocate_WhenThePbsHoldsItsMaximumOfBackups_ShouldLeaveTheVmRunning()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeTwoFakePvesAsync(o => o with { PbsNamespace = "commun" },
            o => o with { PbsNamespace = "commun", DeniedPrivileges = [RelocationRulesPrivilege] });
        using var client = factory.CreateClient();
        await PrepareAsync(factory);
        factory.FakePveState.AddBackupForPurge("pbs", VmId, 1);
        factory.FakePveState.UpdateStorage("pbs", nodes: null, prune: "keep-last=1");
        var (paris, lyon) = await DatacentersAsync(client);

        var job = await PostAsync<JobDto>(client, "/api/relocations", new RelocateRequest
        {
            Targets = [new GuestTarget { DatacenterId = paris.Id, VmId = VmId }], DestinationId = lyon.Id, Storage = "ceph-vm",
            Nics = [new RelocationNicChoice { VmId = VmId, Key = "net0", Network = "vnet40", Ip = "172.22.40.21" }]
        });
        var held = await WaitForJobAsync(client, job.Id);
        var original = await GuestAsync(factory.CreateFakePveClient(), VmId);

        Assert.That(string.Join(" | ", held.Steps.Select(s => $"{s.Message} {s.Manual?.Instruction}")), Does.Contain("maximum de sauvegardes"));
        Assert.That(original.Status, Is.EqualTo("running"));
    }

    [Test]
    public async Task Relocate_WhenNumberTakenAtTheDestination_ShouldProposeAnotherAndRefuseTheTakenOne()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeTwoFakePvesAsync();
        using var client = factory.CreateClient();
        await PrepareAsync(factory);
        using (var lyonPve = factory.CreateFakePve2Client())
        {
            var occupied = await lyonPve.PostAsync("api2/json/nodes/lyon-pve-01/qemu", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["vmid"] = VmId.ToString(CultureInfo.InvariantCulture), ["name"] = "dns-01", ["memory"] = "512", ["cores"] = "1"
            }));
            Assert.That(occupied.IsSuccessStatusCode, Is.True, await occupied.Content.ReadAsStringAsync());
        }

        var (paris, lyon) = await DatacentersAsync(client);
        var targets = new[] { new GuestTarget { DatacenterId = paris.Id, VmId = VmId } };
        var nics = new[] { new RelocationNicChoice { VmId = VmId, Key = "net0", Network = "vnet40", Ip = "172.22.40.21" } };

        var plan = await PostAsync<RelocationPlanDto>(client, "/api/relocations/plan", new RelocationPlanRequest { Targets = targets });
        var check = await PostAsync<RelocationCheckDto>(client, "/api/relocations/check", new RelocationIpCheckRequest
        {
            Targets = targets, DestinationId = lyon.Id, Items = nics, VmIds = [new RelocationVmIdChoice { VmId = VmId, Propose = true }]
        });
        var typed = await PostAsync<RelocationCheckDto>(client, "/api/relocations/check", new RelocationIpCheckRequest
        {
            Targets = targets, DestinationId = lyon.Id, Items = nics, VmIds = [new RelocationVmIdChoice { VmId = VmId, TargetVmId = VmId }]
        });
        var refused = await client.PostAsJsonAsync("/api/relocations", new RelocateRequest
        {
            Targets = targets, DestinationId = lyon.Id, Storage = "ceph-vm", Nics = nics
        }, ApiFactory.Json);
        var refusal = await refused.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var takenReason = string.Format(CultureInfo.CurrentCulture, Messages.Relocation_VmId_Taken, VmId, lyon.Name, "dns-01");

        Assert.Multiple(() =>
        {
            Assert.That((plan.Guests.Single().VmIdTaken, plan.Guests.Single().Refusal), Is.EqualTo((true, (string?)null)), "n° pris : plus un refus");
            Assert.That(check.VmIds.Single(), Is.EqualTo(new RelocationVmIdVerdictDto
            {
                VmId = VmId, TargetVmId = 2240021, Origin = RelocationVmIdOrigin.Rule, Vlan = 40, Network = "vnet40"
            }), "tiré de la nouvelle IP");
            Assert.That(typed.VmIds.Single().Refusal, Is.EqualTo(takenReason));
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(refusal?.Error?.Message, Does.Contain(takenReason));
        });

        var job = await PostAsync<JobDto>(client, "/api/relocations", new RelocateRequest
        {
            Targets = targets, DestinationId = lyon.Id, Storage = "ceph-vm", Nics = nics, VmIds = [new RelocationVmIdChoice { VmId = VmId, TargetVmId = 2240021 }]
        });
        var finished = await WaitForJobAsync(client, job.Id);
        var row = (await GetAsync<IReadOnlyList<RelocationDto>>(client, $"/api/relocations/job/{job.Id}")).Single();
        var arrived = await GuestAsync(factory.CreateFakePve2Client(), 2240021);
        var kept = await GetAsync<IReadOnlyList<RelocationDto>>(client, "/api/relocations/kept");

        Assert.Multiple(() =>
        {
            Assert.That(finished.State, Is.EqualTo(JobState.Ok), string.Join(" | ", finished.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That((row.State, row.VmId, row.TargetVmId), Is.EqualTo((RelocationState.Done, VmId, 2240021)));
            Assert.That(arrived.Status, Is.EqualTo("running"));
            Assert.That(arrived.Config["name"], Is.EqualTo("db-01"));
            Assert.That(kept.Select(k => (k.KeptDatacenterId, k.KeptVmId)), Does.Contain((paris.Id, VmId)), "originale gardée sous son n°");
        });
    }

    [Test]
    public async Task Relocate_WhenSameVlanButIpOutsideTheArrivalSubnet_ShouldAskForANewIpAndRefuseToKeepIt()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeTwoFakePvesAsync();
        using var client = factory.CreateClient();
        await PrepareAsync(factory, replaceVlan30: false);
        var (paris, lyon) = await DatacentersAsync(client);
        var targets = new[] { new GuestTarget { DatacenterId = paris.Id, VmId = VmId } };

        var plan = await PostAsync<RelocationPlanDto>(client, "/api/relocations/plan", new RelocationPlanRequest { Targets = targets });
        var nic = plan.Guests.Single().Nics.Single();
        var proposed = (await PostAsync<RelocationCheckDto>(client, "/api/relocations/check", new RelocationIpCheckRequest
        {
            Targets = targets, DestinationId = lyon.Id,
            Items = [new RelocationNicChoice { VmId = VmId, Key = "net0", Network = "vnet30", Ip = "172.22.30.21", Propose = true }]
        })).Ips.Single();
        var kept = await client.PostAsJsonAsync("/api/relocations", new RelocateRequest { Targets = targets, DestinationId = lyon.Id, Storage = "ceph-vm" },
            ApiFactory.Json);
        var refusal = await kept.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That((nic.Present, nic.TargetNetwork, nic.OutOfSubnet), Is.EqualTo((true, "vnet30", "172.22.30.0/24")), "même VLAN, autre sous-réseau");
            Assert.That((proposed.Refusal, proposed.Ip), Is.EqualTo(((string?)null, "172.22.30.21")), "même fin d'adresse, libre");
            Assert.That(kept.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(refusal?.Error?.Message, Does.Contain("10.0.130.21").And.Contain("172.22.30.0/24"));
        });

        var job = await PostAsync<JobDto>(client, "/api/relocations", new RelocateRequest
        {
            Targets = targets, DestinationId = lyon.Id, Storage = "ceph-vm",
            Nics = [new RelocationNicChoice { VmId = VmId, Key = "net0", Network = "vnet30", Ip = "172.22.30.21" }]
        });
        var finished = await WaitForJobAsync(client, job.Id);
        var arrived = await GuestAsync(factory.CreateFakePve2Client(), VmId);

        Assert.Multiple(() =>
        {
            Assert.That(finished.State, Is.EqualTo(JobState.Ok), string.Join(" | ", finished.Steps.Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(arrived.Config["net0"], Does.Contain("bridge=vnet30"));
            Assert.That(arrived.Config["ipconfig0"], Does.StartWith("ip=172.22.30.21/24"));
        });
    }

    internal const string RelocationRulesPrivilege = "Sys.Incoming";

    /// <summary>
    ///     Departure: VM db-01 (number free on both sides), cloud-init, on the VNet of VLAN 30, running. Arrival: VLAN 30 removed, a VNet
    ///     vnet40 (VLAN 40, 172.22.40.0/24) in its place.
    /// </summary>
    internal static async Task PrepareAsync(ApiFactory factory, bool replaceVlan30 = true, bool start = true)
    {
        using var paris = factory.CreateFakePveClient();
        var created = await paris.PostAsync("api2/json/nodes/pve-node-01/qemu", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["vmid"] = VmId.ToString(CultureInfo.InvariantCulture), ["name"] = "db-01", ["memory"] = "2048", ["cores"] = "2", ["scsi0"] = "ceph-vm:8",
            ["ide2"] = "ceph-vm:cloudinit", ["net0"] = "virtio=BC:24:11:AA:00:01,bridge=vnet30", ["ipconfig0"] = "ip=10.0.130.21/24,gw=10.0.130.1", ["start"] = start ? "1" : "0"
        }));
        Assert.That(created.IsSuccessStatusCode, Is.True, await created.Content.ReadAsStringAsync());
        // A new VM is "stopped" at once, but locked until its creation ends: the inventory would keep that lock for a moment.
        await WaitAsync(async () => await GuestAsync(paris, VmId) is { Lock: null } guest && guest.Status == (start ? "running" : "stopped"));
        if (!replaceVlan30)
            return;

        using var lyon = factory.CreateFakePve2Client();
        foreach (var (method, path, form) in new (HttpMethod, string, Dictionary<string, string>?)[]
                 {
                     (HttpMethod.Delete, "api2/json/cluster/sdn/vnets/vnet30/subnets/vlans-172.22.30.0-24", null),
                     (HttpMethod.Delete, "api2/json/cluster/sdn/vnets/vnet30", null),
                     (HttpMethod.Post, "api2/json/cluster/sdn/vnets", new() { ["vnet"] = "vnet40", ["zone"] = "vlans", ["tag"] = "40" }),
                     (HttpMethod.Post, "api2/json/cluster/sdn/vnets/vnet40/subnets", new() { ["subnet"] = "172.22.40.0/24", ["type"] = "subnet", ["gateway"] = "172.22.40.1" })
                 })
        {
            using var request = new HttpRequestMessage(method, path) { Content = form is null ? null : new FormUrlEncodedContent(form) };
            var response = await lyon.SendAsync(request);
            Assert.That(response.IsSuccessStatusCode, Is.True, $"{method} {path} : {await response.Content.ReadAsStringAsync()}");
        }
    }

    internal static async Task<(DatacenterDto Paris, DatacenterDto Lyon)> DatacentersAsync(HttpClient client)
    {
        var paris = await PostAsync<DatacenterDto>(client, "/api/datacenters", ApiFactory.FakeDatacenter("Paris", DatacenterProtection.Test));
        var lyon = await PostAsync<DatacenterDto>(client, "/api/datacenters", ApiFactory.FakeDatacenter2());
        return (paris, lyon);
    }

    /// <summary>SSH key of the source nodes (unlock the original before deleting it).</summary>
    internal static async Task SshAsync(HttpClient client, string datacenterId)
    {
        Assert.That((await client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            Assert.That((await PostAsync<NodeSshTestDto>(client, $"/api/node-ssh/test/{datacenterId}/{node}", new { })).Success, Is.True, node);
    }

    private static RelocationIpCheckRequest Check(IReadOnlyList<GuestTarget> targets, string destinationId, string ip, bool propose = false) => new()
    {
        Targets = targets, DestinationId = destinationId, Items = [new RelocationNicChoice { VmId = VmId, Key = "net0", Network = "vnet40", Ip = ip, Propose = propose }]
    };

    internal sealed record FakeGuestView(string Node, string Status, string? Lock, Dictionary<string, string> Config);

    /// <summary>The VM as the fake cluster sees it: node, state, lock, configuration.</summary>
    internal static async Task<FakeGuestView> GuestAsync(HttpClient pve, int vmId)
    {
        using var resources = JsonDocument.Parse(await pve.GetStringAsync("api2/json/cluster/resources?type=vm"));
        var item = resources.RootElement.GetProperty("data").EnumerateArray().First(r => r.GetProperty("vmid").GetInt32() == vmId);
        var node = item.GetProperty("node").GetString()!;
        using var status = JsonDocument.Parse(await pve.GetStringAsync($"api2/json/nodes/{node}/qemu/{vmId}/status/current"));
        using var config = JsonDocument.Parse(await pve.GetStringAsync($"api2/json/nodes/{node}/qemu/{vmId}/config"));
        var data = status.RootElement.GetProperty("data");
        return new FakeGuestView(node, data.GetProperty("status").GetString()!, data.TryGetProperty("lock", out var held) ? held.GetString() : null,
            config.RootElement.GetProperty("data").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString()));
    }

    private static Task<T> PostAsync<T>(HttpClient client, string url, object body) => client.PostDataAsync<T>(url, body);

    private static Task<T> GetAsync<T>(HttpClient client, string url) => client.GetDataAsync<T>(url);

    internal static Task<JobDto> WaitForJobAsync(HttpClient client, string id) => client.PollJobAsync(id, 60, j => j.IsFinished || j.IsWaiting);

    private static async Task WaitAsync(Func<Task<bool>> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!await done() && DateTime.UtcNow < deadline)
            await Task.Delay(100);
    }
}
