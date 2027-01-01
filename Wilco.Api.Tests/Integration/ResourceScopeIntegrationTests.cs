using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Resources of a person through their object groups: "New VM" choices reduced, creation, clone, restore,
///     disk, card and ISO refused (403 named, traced) outside their groups; allowed inside; the whole datacenter is never restricted.
/// </summary>
[TestFixture]
[Category("Integration")]
public sealed class ResourceScopeIntegrationTests
{
    private const string Debian = "local:iso/debian-12.7.0-amd64-netinst.iso";
    private const string Windows = "local:iso/fr-fr_windows_server_2022.iso";
    private const string NewPassword = "Bleu-Horizon-2026";
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private readonly List<HttpClient> _Clients = [];
    private ApiFactory _Factory = null!;
    private HttpClient _Admin = null!;
    private HttpClient _Zoe = null!;
    private HttpClient _Mia = null!;
    private string _MiaNode = null!;
    private string _OtherNode = null!;
    private DatacenterDto _Dc = null!;
    private int _VmId;
    private string _GroupId = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local", ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key)
        });
        await _Factory.InitializeFakeMetzAsync();
        _Admin = Client("local:admin", "admin", [UserRoles.DevOps]);
        _Dc = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("Metz", DatacenterProtection.Test));

        var inventory = _Factory.Services.GetRequiredService<IInventoryService>();
        var guests = await inventory.GetGuestsAsync(await inventory.GetDatacenterAsync(_Dc.Id, CancellationToken.None), CancellationToken.None);
        _VmId = guests.First(g => g.Pool == "acme" && !g.IsTemplate && g.Type == GuestType.Qemu).VmId;

        // "dev" group: the acme pool, the ceph-vm storage, the v200 VNet (vlans zone) and the Debian ISO, nothing else.
        var group = await SendAsync<ObjectGroupDto>(_Admin, HttpMethod.Post, "/api/rights/objects/groups", new ObjectGroupUpsertRequest
        {
            Name = "dev-" + Guid.NewGuid().ToString("N")[..6],
            Members =
            [
                Member(ObjectMemberType.Pool, AccessRules.PoolScopeId(_Dc.Id, "acme")),
                Member(ObjectMemberType.Storage, AccessRules.StorageScopeId(_Dc.Id, "ceph-vm")),
                Member(ObjectMemberType.Network, AccessRules.NetworkScopeId(_Dc.Id, "vlans", "v200")),
                Member(ObjectMemberType.Iso, AccessRules.IsoScopeId(_Dc.Id, Debian))
            ]
        });
        _GroupId = group.Id;
        _Zoe = await PersonAsync("zoe.dev", Profiles.AdminInfra, group.Id);

        // "dev-nœud" group: the same resources and a single member node (the one carrying ceph-vm), not another.
        var whole = await GetAsync<NewVmOptionsDto>(_Admin, $"/api/datacenters/{_Dc.Id}/new-vm/options");
        _MiaNode = whole.Storages.First(st => st.Storage == "ceph-vm").Node;
        _OtherNode = whole.Nodes.First(n => n.Name != _MiaNode && n.Online).Name;
        var withNode = await SendAsync<ObjectGroupDto>(_Admin, HttpMethod.Post, "/api/rights/objects/groups", new ObjectGroupUpsertRequest
        {
            Name = "dev-noeud-" + Guid.NewGuid().ToString("N")[..6],
            Members = [.. group.Members.Select(m => Member(m.Type, m.Id)), Member(ObjectMemberType.Node, AccessRules.NodeScopeId(_Dc.Id, _MiaNode))]
        });
        _Mia = await PersonAsync("mia.dev", Profiles.AdminInfra, withNode.Id);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Admin.Dispose();
        _Zoe.Dispose();
        _Mia.Dispose();
        foreach (var client in _Clients)
            client.Dispose();
        await _Factory.DisposeAsync();
    }

    private string NewVm => $"/api/datacenters/{_Dc.Id}/new-vm";

    private string Guest => $"/api/datacenters/{_Dc.Id}/guests/{_VmId}";

    [Test]
    public async Task NewVmOptions_WhenCallerHasOnlyGroups_ShouldListOnlyTheirStoragesNetworksAndIsos()
    {
        var options = await GetAsync<NewVmOptionsDto>(_Zoe, $"{NewVm}/options");

        Assert.Multiple(() =>
        {
            Assert.That(options.NodesRestricted, Is.True);
            Assert.That(options.Vnets.Select(v => v.Name), Is.EqualTo(new[] { "v200" }));
            Assert.That(options.Storages.Select(s => s.Storage).Distinct(), Is.EqualTo(new[] { "ceph-vm" }));
            Assert.That(options.Isos.Select(i => i.VolId).Distinct(), Is.EqualTo(new[] { Debian }));
            Assert.That(options.Pools.Select(p => p.Id), Is.EqualTo(new[] { "acme" }));
            Assert.That(options.Templates, Is.Empty);
            Assert.That(options.ContainerStorages, Is.Empty);
        });
    }

    [Test]
    public async Task NewVmOptions_WhenCallerHasOnlyGroups_ShouldNameNoNodeAndShowOnlyFreeRam()
    {
        var options = await GetAsync<NewVmOptionsDto>(_Zoe, $"{NewVm}/options");
        var full = await GetAsync<NewVmOptionsDto>(_Admin, $"{NewVm}/options");
        var raw = await _Zoe.GetStringAsync($"{NewVm}/options");

        Assert.Multiple(() =>
        {
            Assert.That(full.NodesRestricted, Is.False);
            Assert.That(options.Nodes, Is.Not.Empty);
            Assert.That(options.Nodes.All(n => n is { MemUsed: 0, MemTotal: 0, Cores: 0, AllocatedCores: 0, MemFree: > 0 }), Is.True);
            // A single "(auto)" node, no node name in the answer.
            Assert.That(options.Nodes.Select(n => n.Name), Is.EqualTo(new[] { ResourceScopeRules.AutoNodeAlias }));
            Assert.That(full.Nodes.Where(n => raw.Contains($"\"{n.Name}\"", StringComparison.Ordinal)).Select(n => n.Name), Is.Empty);
        });
    }

    [Test]
    public async Task CreateVm_WhenPoolStorageAndNetworkAreInHerGroups_ShouldCreateInThePool()
    {
        var options = await GetAsync<NewVmOptionsDto>(_Zoe, $"{NewVm}/options");
        var request = Request(options) with { Name = "zoe-auto" };

        var response = await _Zoe.PostAsJsonAsync(NewVm, request, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        var job = await _Zoe.PollJobAsync(body.Data!.Id, 30);

        var inventory = _Factory.Services.GetRequiredService<IInventoryService>();
        var datacenter = await inventory.GetDatacenterAsync(_Dc.Id, CancellationToken.None);
        inventory.Invalidate(_Dc.Id);
        var created = (await inventory.GetGuestsAsync(datacenter, CancellationToken.None)).FirstOrDefault(g => g.Name == "zoe-auto");
        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok), job.Title);
            Assert.That(created?.Pool, Is.EqualTo("acme"));
        });
    }

    [Test]
    public async Task CreateVm_WhenStorageIsOutsideHerGroups_ShouldAnswerForbiddenAndAudit()
    {
        var options = await GetAsync<NewVmOptionsDto>(_Admin, $"{NewVm}/options");

        var (status, message) = await PostAsync(_Zoe, NewVm, Request(options) with { Storage = "local-lvm" });

        var denied = await DeniedAsync("local-lvm");

        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(message, Does.Contain("local-lvm"));
            Assert.That(denied, Is.True);
        });
    }

    [Test]
    public async Task CreateVm_WhenNetworkIsOutsideHerGroups_ShouldAnswerForbiddenAndAudit()
    {
        var options = await GetAsync<NewVmOptionsDto>(_Admin, $"{NewVm}/options");

        var (status, message) = await PostAsync(_Zoe, NewVm, Request(options) with { Vnet = "v201" });

        var denied = await DeniedAsync("v201");

        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(message, Does.Contain("v201"));
            Assert.That(denied, Is.True);
        });
    }

    [Test]
    public async Task CreateVm_WhenNoPoolOrAnotherPoolIsAsked_ShouldRefuse()
    {
        var options = await GetAsync<NewVmOptionsDto>(_Admin, $"{NewVm}/options");

        var (none, _) = await PostAsync(_Zoe, NewVm, Request(options) with { Pool = null });
        var (other, message) = await PostAsync(_Zoe, NewVm, Request(options) with { Pool = "boreal" });

        Assert.Multiple(() =>
        {
            Assert.That(none, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(other, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(message, Does.Contain("boreal"));
        });
    }

    [Test]
    public async Task CreateVm_WhenIsoOrTemplateIsOutsideHerGroups_ShouldRefuse()
    {
        var options = await GetAsync<NewVmOptionsDto>(_Admin, $"{NewVm}/options");

        var (iso, _) = await PostAsync(_Zoe, NewVm, Request(options) with { Iso = Windows });
        var (template, _) = await PostAsync(_Zoe, NewVm, Request(options) with { Iso = "", Template = 9010, DiskGb = 20, CloudInitUser = "debian" });

        Assert.Multiple(() =>
        {
            Assert.That(iso, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(template, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task AddDisk_WhenStorageIsOutsideHerGroups_ShouldRefuseAndInsideShouldPass()
    {
        var (outside, message) = await PostAsync(_Zoe, $"{Guest}/disks", new AddDiskRequest { Storage = "local-lvm", SizeGb = 1 });
        var (inside, _) = await PostAsync(_Zoe, $"{Guest}/disks", new AddDiskRequest { Storage = "ceph-vm", SizeGb = 1 });

        Assert.Multiple(() =>
        {
            Assert.That(outside, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(message, Does.Contain("local-lvm"));
            Assert.That(inside, Is.Not.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task MoveDisk_WhenTargetStorageIsOutsideHerGroups_ShouldRefuse()
    {
        var (one, _) = await PostAsync(_Zoe, $"{Guest}/disks/move", new MoveDiskRequest { Disk = "scsi0", TargetStorage = "local-lvm" });
        var (many, _) = await PostAsync(_Zoe, $"{Guest}/disks/move-many",
            new MoveDisksRequest { Moves = [new DiskMoveItem { Disk = "scsi0", TargetStorage = "local-lvm" }] });

        Assert.Multiple(() =>
        {
            Assert.That(one, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(many, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task SetNic_WhenNetworkIsOutsideHerGroups_ShouldRefuse()
    {
        var (add, _) = await PostAsync(_Zoe, $"{Guest}/network", new AddNetworkRequest { Bridge = "v201" });
        var (bridge, _) = await PostAsync(_Zoe, $"{Guest}/network", new AddNetworkRequest { Bridge = "vmbr0", VlanTag = 200 });
        var (edit, _) = await SendRawAsync(_Zoe, HttpMethod.Put, $"{Guest}/network/net0", new UpdateNetworkRequest { Bridge = "v201", Model = "virtio" });
        var (inside, _) = await PostAsync(_Zoe, $"{Guest}/network", new AddNetworkRequest { Bridge = "v200" });

        Assert.Multiple(() =>
        {
            Assert.That(add, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(bridge, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(edit, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(inside, Is.Not.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task MountIso_WhenIsoIsOutsideHerGroups_ShouldRefuse()
    {
        var (outside, message) = await SendRawAsync(_Zoe, HttpMethod.Put, $"{Guest}/cdrom", new GuestCdromRequest { Iso = Windows });
        var (inside, _) = await SendRawAsync(_Zoe, HttpMethod.Put, $"{Guest}/cdrom", new GuestCdromRequest { Iso = Debian });

        Assert.Multiple(() =>
        {
            Assert.That(outside, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(message, Does.Contain("fr-fr_windows_server_2022.iso"));
            Assert.That(inside, Is.Not.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task Clone_WhenStorageIsOutsideHerGroupsOrLeftToTheSource_ShouldRefuse()
    {
        var (outside, _) = await PostAsync(_Zoe, $"{Guest}/clone", new CloneRequest { Name = "zoe-clone", VmId = 9701, Storage = "local-lvm" });
        var (source, message) = await PostAsync(_Zoe, $"{Guest}/clone", new CloneRequest { Name = "zoe-clone", VmId = 9701 });

        Assert.Multiple(() =>
        {
            Assert.That(outside, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(source, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(message, Is.Not.Empty);
        });
    }

    [Test]
    public async Task Clone_WhenAMemberTemplateHasNoPoolOfHersOrAnOutsideNetwork_ShouldRefuseElseLandInHerPool()
    {
        // Security: member template without a pool, card on vmbr0; the clone must be born in one of their pools, on their networks.
        var withTemplate = await SendAsync<ObjectGroupDto>(_Admin, HttpMethod.Post, "/api/rights/objects/groups", new ObjectGroupUpsertRequest
        {
            Name = "dev-modele-" + Guid.NewGuid().ToString("N")[..6],
            Members =
            [
                Member(ObjectMemberType.Pool, AccessRules.PoolScopeId(_Dc.Id, "acme")),
                Member(ObjectMemberType.Storage, AccessRules.StorageScopeId(_Dc.Id, "ceph-vm")),
                Member(ObjectMemberType.Network, AccessRules.NetworkScopeId(_Dc.Id, "vlans", "v200")),
                Member(ObjectMemberType.Template, AccessRules.VmScopeId(_Dc.Id, 9011))
            ]
        });
        var lea = await PersonAsync("lea.modele", Profiles.AdminInfra, withTemplate.Id);
        var url = $"/api/datacenters/{_Dc.Id}/guests/9011/clone";
        var inventory = _Factory.Services.GetRequiredService<IInventoryService>();
        var template = _Factory.FakePveState.Guest((await inventory.FindGuestAsync(_Dc.Id, 9011, CancellationToken.None)).Guest.Node, "qemu", 9011);
        var net0 = template.Config["net0"];
        var clone = new CloneRequest { Name = "lea-clone", VmId = 9721, Storage = "ceph-vm" };

        var options = await GetAsync<CloneOptionsDto>(lea, $"/api/datacenters/{_Dc.Id}/guests/9011/clone-options");
        var (noPool, noPoolMessage) = await PostAsync(lea, url, clone);
        var (outsideNet, outsideNetMessage) = await PostAsync(lea, url, clone with { Pool = "acme" });
        template.Config["net0"] = net0!.Replace("bridge=vmbr0", "bridge=v200", StringComparison.Ordinal);
        try
        {
            // Without a member node, "(auto)": the destination node taken by the API.
            var response = await lea.PostAsJsonAsync(url, clone with { Pool = "acme", TargetNode = ResourceScopeRules.AutoNodeAlias }, ApiFactory.Json);
            var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
            Assert.That(body!.Success, Is.True, body.Error?.Message);
            var job = await lea.PollJobAsync(body.Data!.Job!.Id, 30);
            inventory.Invalidate(_Dc.Id);
            var created = (await inventory.GetGuestsAsync(await inventory.GetDatacenterAsync(_Dc.Id, CancellationToken.None), CancellationToken.None))
                .FirstOrDefault(g => g.VmId == 9721);
            Assert.Multiple(() =>
            {
                Assert.That(options.Pools, Is.EqualTo(new[] { "acme" }));
                Assert.That(noPool, Is.EqualTo(HttpStatusCode.BadRequest));
                Assert.That(noPoolMessage, Is.EqualTo(Messages.Clone_PoolRequired));
                Assert.That(outsideNet, Is.EqualTo(HttpStatusCode.BadRequest));
                Assert.That(outsideNetMessage, Is.EqualTo(Messages.Clone_NetworkRefused));
                Assert.That(job.State, Is.EqualTo(JobState.Ok), job.Title);
                Assert.That(created?.Pool, Is.EqualTo("acme"));
            });
        }
        finally
        {
            template.Config["net0"] = net0;
        }
    }

    [Test]
    public async Task Restore_WhenStorageIsOutsideHerGroups_ShouldRefuse()
    {
        var (status, message) = await PostAsync(_Zoe, $"{Guest}/backups/restore",
            new RestoreRequest { VolId = "pbs:backup/vm/1/2026-01-01T00:00:00Z", Storage = "local-lvm", ConfirmName = _VmId.ToString(System.Globalization.CultureInfo.InvariantCulture) });

        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(message, Does.Contain("local-lvm"));
        });
    }

    /// <summary>VMA backup of Zoé's VM (written by the admin): its original disks are those of the VM, outside their groups except ceph-vm.</summary>
    private async Task<(GuestSummary Guest, BackupDto Backup)> BackupOfHerVmAsync()
    {
        // The storage keeps three of them for each VM: the other tests of the class made some.
        _Factory.FakePveState.ForgetBackups(_VmId);
        // The file name carries the second: two tests in the same one would write the same name.
        await Task.Delay(TimeSpan.FromSeconds(1));
        var started = await SendAsync<OperationResult>(_Admin, HttpMethod.Post, $"{Guest}/backups", new BackupRequest { Storage = "nfs-backup" });
        for (var attempt = 0; attempt < 100 && (await GetAsync<IReadOnlyList<TaskDto>>(_Admin, "/api/tasks/tracked")).FirstOrDefault(t => t.Upid == started.Upid) is not { IsFinished: true }; attempt++)
            await Task.Delay(200);
        var guest = (await GetAsync<GuestDetailDto>(_Admin, Guest)).Summary;
        return (guest, (await GetAsync<GuestBackupsDto>(_Admin, $"{Guest}/backups")).Backups.First(b => b.Storage == "nfs-backup"));
    }

    [Test]
    public async Task Restore_WhenNoStorageIsChosenAndTheBackupDisksAreOutsideHerGroups_ShouldAnswerForbiddenAndAudit()
    {
        // Disk outside their groups set here (the acme VM only has ceph-vm): the test no longer depends on the order (AddDisk_… set it before it).
        if ((await GetAsync<GuestDetailDto>(_Admin, Guest)).Disks.All(d => d.Storage == "ceph-vm"))
            Assert.That((await PostAsync(_Admin, $"{Guest}/disks", new AddDiskRequest { Storage = "local-lvm", SizeGb = 1 })).Status, Is.EqualTo(HttpStatusCode.OK));
        var (guest, backup) = await BackupOfHerVmAsync();
        var outside = (await GetAsync<GuestDetailDto>(_Admin, Guest)).Disks.Select(d => d.Storage).OfType<string>().First(d => d != "ceph-vm");

        var (status, message) = await PostAsync(_Zoe, $"{Guest}/backups/restore", new RestoreRequest { VolId = backup.VolId, ConfirmName = guest.Name, StopFirst = true });
        var denied = await DeniedAsync(outside);

        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(message, Does.Contain(outside));
            Assert.That(denied, Is.True);
        });
    }

    [Test]
    public async Task Restore_WhenTheStorageIsInHerGroupsOrCallerHasTheWholeDatacenter_ShouldBeAccepted()
    {
        var (guest, backup) = await BackupOfHerVmAsync();

        var hers = await SendAsync<OperationResult>(_Zoe, HttpMethod.Post, $"{Guest}/backups/restore",
            new RestoreRequest { VolId = backup.VolId, Storage = "ceph-vm", ConfirmName = guest.Name, StopFirst = true });
        if (hers.Job is { } job)
            await _Admin.WaitJobAsync(job.Id, 60);
        var admin = await SendAsync<OperationResult>(_Admin, HttpMethod.Post, $"{Guest}/backups/restore",
            new RestoreRequest { VolId = backup.VolId, ConfirmName = guest.Name, StopFirst = true });
        // VM freed before the next test of the class (otherwise "already running a task: restore in progress").
        if (admin.Job is { } adminJob)
            await _Admin.WaitJobAsync(adminJob.Id, 60);

        Assert.That(hers.Job?.Id ?? hers.Upid, Is.Not.Null);
        Assert.That(admin.Job?.Id ?? admin.Upid, Is.Not.Null, "datacenter entier : stockages d'origine, rien de limité");
    }

    [Test]
    public async Task Backup_WhenTheTargetStorageIsOutsideHerGroups_ShouldNotBeOfferedAndAnswerForbiddenAndAudit()
    {
        var offered = await GetAsync<GuestBackupsDto>(_Zoe, $"{Guest}/backups");
        var (status, message) = await PostAsync(_Zoe, $"{Guest}/backups", new BackupRequest { Storage = "nfs-backup" });
        var denied = await DeniedAsync("nfs-backup");

        Assert.Multiple(() =>
        {
            Assert.That(offered.Storages.Select(st => st.Storage), Does.Not.Contain("nfs-backup"));
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(message, Does.Contain("nfs-backup"));
            Assert.That(denied, Is.True);
        });
    }

    [Test]
    public async Task Backups_WhenTheVmNumberWasReused_ShouldHideTheEarlierVmBackupsFromHerAndAnswerNotFound()
    {
        var (guest, backup) = await BackupOfHerVmAsync();
        var fake = _Factory.FakePveState.Guest(guest.Node, "qemu", _VmId);
        // VM "born" tomorrow: today's backup is that of a previous VM with the same number.
        fake.Config["meta"] = $"creation-qemu=9.0.2,ctime={DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds()}";
        try
        {
            var hers = await GetAsync<GuestBackupsDto>(_Zoe, $"{Guest}/backups");
            var all = await GetAsync<GuestBackupsDto>(_Admin, $"{Guest}/backups");
            var (status, _) = await PostAsync(_Zoe, $"{Guest}/backups/restore",
                new RestoreRequest { VolId = backup.VolId, Storage = "ceph-vm", ConfirmName = guest.Name, StopFirst = true });
            var denied = await DeniedAsync(backup.VolId);

            Assert.Multiple(() =>
            {
                Assert.That(hers.Backups.Select(b => b.VolId), Does.Not.Contain(backup.VolId));
                Assert.That(all.Backups.Single(b => b.VolId == backup.VolId).OfEarlierGuest, Is.True, "datacenter entier : montrée, marquée");
                Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound));
                Assert.That(denied, Is.True);
            });
        }
        finally
        {
            fake.Config.Remove("meta");
        }
    }

    /// <summary>A second datacenter that writes on the same storage: the number alone does not say whose backup it is, she sees none.</summary>
    [Test]
    public async Task Backups_WhenAnotherDatacenterWritesToTheSameStorage_ShouldHideThemFromHerAndNotFromTheWholeDatacenter()
    {
        var (guest, backup) = await BackupOfHerVmAsync();
        var second = await SendAsync<DatacenterDto>(_Admin, HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("Metz bis", DatacenterProtection.Test));
        try
        {
            var hers = await GetAsync<GuestBackupsDto>(_Zoe, $"{Guest}/backups");
            var all = await GetAsync<GuestBackupsDto>(_Admin, $"{Guest}/backups");
            var (status, _) = await PostAsync(_Zoe, $"{Guest}/backups/restore",
                new RestoreRequest { VolId = backup.VolId, Storage = "ceph-vm", ConfirmName = guest.Name, StopFirst = true });

            Assert.Multiple(() =>
            {
                Assert.That(hers.Backups.Select(b => b.VolId), Does.Not.Contain(backup.VolId));
                Assert.That(all.Backups.Select(b => b.VolId), Does.Contain(backup.VolId));
                Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound));
            });
        }
        finally
        {
            await _Admin.DeleteAsync($"/api/datacenters/{second.Id}");
        }
    }

    [Test]
    public async Task AddDisk_WhenCallerHasTheWholeDatacenter_ShouldNeverBeRestrictedByGroups()
    {
        var (status, _) = await PostAsync(_Admin, $"{Guest}/disks", new AddDiskRequest { Storage = "local-lvm", SizeGb = 1 });

        Assert.That(status, Is.Not.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task DiskStorages_WhenARestorerWithoutDiskMoveAsksForBackups_ShouldListOnlyHerStorages()
    {
        // Infra operator on a group (Backups, not Disk moving) restores by overwriting.
        var tom = await PersonAsync("tom.ops", Profiles.OperateurInfra, _GroupId);
        var response = await tom.GetAsync($"{Guest}/disk-storages?use=backups");
        var move = await tom.GetAsync($"{Guest}/disk-storages");
        var hers = (await response.Content.ReadFromJsonAsync<ApiResponse<List<StorageSummary>>>(ApiFactory.Json))?.Data ?? [];

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(hers.Select(st => st.Storage).Distinct(), Is.EqualTo(new[] { "ceph-vm" }));
            Assert.That(move.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "déplacement : la fonction reste exigée");
        });
    }

    // ------------------------------------------------------------------------------------------- Creation screens

    [Test]
    public async Task DiskStorages_WhenCallerHasOnlyGroups_ShouldListOnlyHerStoragesAndCreatingOnAnotherIsRefused()
    {
        var hers = await GetAsync<List<StorageSummary>>(_Zoe, $"{Guest}/disk-storages?use=config");
        var all = await GetAsync<List<StorageSummary>>(_Admin, $"{Guest}/disk-storages?use=config");
        var (status, _) = await PostAsync(_Zoe, $"{Guest}/disks", new AddDiskRequest { Storage = all.First(st => st.Storage != "ceph-vm").Storage, SizeGb = 1 });

        Assert.Multiple(() =>
        {
            Assert.That(hers.Select(st => st.Storage).Distinct(), Is.EqualTo(new[] { "ceph-vm" }));
            Assert.That(all.Select(st => st.Storage).Distinct().Count(), Is.GreaterThan(1));
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task NetworkChoices_WhenCallerHasOnlyGroups_ShouldListOnlyHerVnet()
    {
        var hers = await GetAsync<GuestNetworkChoicesDto>(_Zoe, $"{Guest}/network-choices");
        var all = await GetAsync<GuestNetworkChoicesDto>(_Admin, $"{Guest}/network-choices");

        Assert.Multiple(() =>
        {
            Assert.That(hers.Choices.Select(c => c.Name), Is.EqualTo(new[] { "v200" }));
            Assert.That(all.Choices.Count, Is.GreaterThan(1));
        });
    }

    [Test]
    public async Task IsoChoices_WhenCallerHasOnlyGroups_ShouldListOnlyHerIso()
    {
        var hers = await GetAsync<List<IsoFileDto>>(_Zoe, $"{Guest}/isos");
        var all = await GetAsync<List<IsoFileDto>>(_Admin, $"{Guest}/isos");

        Assert.Multiple(() =>
        {
            Assert.That(hers.Select(i => i.VolId).Distinct(), Is.EqualTo(new[] { Debian }));
            Assert.That(all.Select(i => i.VolId).Distinct().Count(), Is.GreaterThan(1));
        });
    }

    [Test]
    public async Task CloneOptions_WhenCallerHasOnlyGroups_ShouldListOnlyHerStoragesAndNotTheSourceStorage()
    {
        var hers = await GetAsync<CloneOptionsDto>(_Zoe, $"{Guest}/clone-options");
        var all = await GetAsync<CloneOptionsDto>(_Admin, $"{Guest}/clone-options");
        var raw = await _Zoe.GetStringAsync($"{Guest}/clone-options");

        Assert.Multiple(() =>
        {
            Assert.That(hers.Nodes, Is.Not.Empty);
            Assert.That(hers.Nodes.SelectMany(n => n.Storages).Select(st => st.Storage).Distinct(), Is.EqualTo(new[] { "ceph-vm" }));
            Assert.That(hers.SourceStorageAllowed, Is.False);
            Assert.That(all.SourceStorageAllowed, Is.True);
            Assert.That(all.Nodes.SelectMany(n => n.Storages).Select(st => st.Storage).Distinct().Count(), Is.GreaterThan(1));
            // Without a member node, "Automatic" on screen, no node named.
            Assert.That(hers.NodesPickable, Is.False);
            Assert.That(all.NodesPickable, Is.True);
            // A single destination node, no node other than that of their VM named in the answer.
            Assert.That(hers.Nodes, Has.Count.EqualTo(1));
            Assert.That(all.Nodes.Where(n => n.Name != all.SourceNode && raw.Contains($"\"{n.Name}\"", StringComparison.Ordinal)).Select(n => n.Name), Is.Empty);
        });
    }

    [Test]
    public async Task CreateVm_WhenNoNodeIsAsked_ShouldTakeTheFreestNodeCarryingHerStorage()
    {
        var options = await GetAsync<NewVmOptionsDto>(_Zoe, $"{NewVm}/options");
        var full = await GetAsync<NewVmOptionsDto>(_Admin, $"{NewVm}/options");
        var expected = ResourceScopeRules.AutomaticNode(full.Nodes, n => full.Storages.Any(st => st.Node == n && st.Storage == "ceph-vm")
                                                                      && full.Isos.Any(i => i.Node == n && i.VolId == Debian));
        var name = "zoe-node-" + Guid.NewGuid().ToString("N")[..6];

        var response = await _Zoe.PostAsJsonAsync(NewVm, Request(options) with { Name = name, Node = ResourceScopeRules.AutoNodeAlias }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        await _Zoe.PollJobAsync(body.Data!.Id, 30);

        var inventory = _Factory.Services.GetRequiredService<IInventoryService>();
        inventory.Invalidate(_Dc.Id);
        var created = (await inventory.GetGuestsAsync(await inventory.GetDatacenterAsync(_Dc.Id, CancellationToken.None), CancellationToken.None))
            .FirstOrDefault(g => g.Name == name);
        Assert.Multiple(() =>
        {
            Assert.That(expected, Is.Not.Null);
            Assert.That(created?.Node, Is.EqualTo(expected));
        });
    }

    [Test]
    public async Task NewVmOptions_WhenCallerHasAMemberNode_ShouldOfferOnlyThatNodeToPick()
    {
        var options = await GetAsync<NewVmOptionsDto>(_Mia, $"{NewVm}/options");
        var zoe = await GetAsync<NewVmOptionsDto>(_Zoe, $"{NewVm}/options");
        var raw = await _Mia.GetStringAsync($"{NewVm}/options");

        Assert.Multiple(() =>
        {
            Assert.That(options.NodesRestricted && options.NodesPickable, Is.True);
            Assert.That(options.Nodes.Select(n => n.Name), Is.EqualTo(new[] { _MiaNode }));
            Assert.That(zoe.NodesPickable, Is.False);
            Assert.That(zoe.Nodes.Count, Is.EqualTo(1));
            Assert.That(options.Storages.Select(st => st.Node).Distinct(), Is.EqualTo(new[] { _MiaNode }));
            Assert.That(raw, Does.Not.Contain($"\"{_OtherNode}\""));
        });
    }

    [Test]
    public async Task CreateVm_WhenTheNodeIsOutsideHerMemberNodes_ShouldAnswerForbiddenAndAudit()
    {
        var options = await GetAsync<NewVmOptionsDto>(_Admin, $"{NewVm}/options");

        var (status, message) = await PostAsync(_Mia, NewVm, Request(options) with { Node = _OtherNode });

        Assert.Multiple(async () =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
            // A node they do not see is not named (foreign = nonexistent); the audit trace names it.
            Assert.That(message, Does.Not.Contain(_OtherNode).And.Contain(Messages.Maintenance_Hidden_Node));
            Assert.That(await DeniedAsync(_OtherNode), Is.True);
        });
    }

    [Test]
    public async Task Clone_WhenTheTargetNodeIsOutsideHerMemberNodes_ShouldAnswerForbidden()
    {
        var (status, message) = await PostAsync(_Mia, $"{Guest}/clone",
            new CloneRequest { Name = "mia-clone", VmId = 9876, TargetNode = _OtherNode, Storage = "ceph-vm" });

        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(message, Does.Not.Contain(_OtherNode));
        });
    }

    [Test]
    public async Task MigrateAndMoveDisks_WhenTheTargetStorageIsOutsideHerGroups_ShouldAnswerForbidden()
    {
        var (status, message) = await PostAsync(_Zoe, $"{Guest}/migrate-and-move-disks",
            new MigrateRequest { TargetNode = _OtherNode, MovesAfter = [new DiskMoveItem { Disk = "scsi0", TargetStorage = "local-lvm" }] });

        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(message, Does.Contain("local-lvm"));
        });
    }

    // ------------------------------------------------------------------------------------------- Closed holes

    [Test]
    public async Task AddMountPoint_WhenStorageIsOutsideHerGroups_ShouldAnswerForbiddenAndAudit()
    {
        var (status, message) = await PostAsync(_Zoe, $"{Guest}/container/mounts", new AddMountPointRequest { Storage = "nfs-mount-zoe", SizeGb = 1, Path = "/data" });

        var denied = await DeniedAsync("nfs-mount-zoe");

        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(message, Does.Contain("nfs-mount-zoe"));
            Assert.That(denied, Is.True);
        });
    }

    [Test]
    public async Task ConvertContainer_WhenBackupStorageIsOutsideHerGroups_ShouldAnswerForbiddenAndAudit()
    {
        var (status, message) = await PostAsync(_Zoe, $"{Guest}/container/convert", new ConvertContainerRequest { ConfirmName = "x", BackupStorage = "nas-convert-zoe" });

        var denied = await DeniedAsync("nas-convert-zoe");

        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(message, Does.Contain("nas-convert-zoe"));
            Assert.That(denied, Is.True);
        });
    }

    [Test]
    public async Task AddDevice_WhenSheHasNoMappingRightOnTheNodeOfTheVm_ShouldAnswerForbiddenAndWholeDatacenterShouldPass()
    {
        var (status, message) = await PostAsync(_Zoe, $"{Guest}/devices", new GuestDeviceAddRequest { Type = "pci", Mapping = "gpu-zoe" });
        var (admin, _) = await PostAsync(_Admin, $"{Guest}/devices", new GuestDeviceAddRequest { Type = "pci", Mapping = "gpu-inexistant" });

        var denied = await DeniedAsync("gpu-zoe");

        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(message, Does.Contain("gpu-zoe"));
            Assert.That(denied, Is.True);
            Assert.That(admin, Is.Not.EqualTo(HttpStatusCode.Forbidden), "le datacenter entier n'est jamais restreint");
        });
    }

    [Test]
    public async Task Migrate_WhenTheTargetStorageIsOutsideHerGroups_ShouldAnswerForbiddenAndAudit()
    {
        var (target, message) = await PostAsync(_Zoe, $"{Guest}/migrate", new MigrateRequest { TargetNode = _OtherNode, TargetStorage = "local-migr-zoe" });
        var (mapped, _) = await PostAsync(_Zoe, $"{Guest}/migrate",
            new MigrateRequest { TargetNode = _OtherNode, WithLocalDisks = true, StorageMap = new Dictionary<string, string> { ["local-lvm"] = "local-map-zoe" } });

        var denied = await DeniedAsync("local-migr-zoe");

        Assert.Multiple(() =>
        {
            Assert.That(target, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(message, Does.Contain("local-migr-zoe"));
            Assert.That(mapped, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(denied, Is.True);
        });
    }

    // Entered node returned as is, existing node out of scope distinct from a nonexistent node; without a member node, "(auto)" alone,
    // taken by the API, never named in the answer.
    [Test]
    public async Task Migrate_WhenALimitedCallerNamesAForeignOrUnknownNode_ShouldAnswerUnknownAndAutoShouldPickWithoutNamingIt()
    {
        var asked = "pve-zz-" + Guid.NewGuid().ToString("N")[..6];
        var inventory = _Factory.Services.GetRequiredService<IInventoryService>();
        async Task<string> HostAsync()
        {
            inventory.Invalidate(_Dc.Id);
            return (await inventory.FindGuestAsync(_Dc.Id, _VmId, CancellationToken.None)).Guest.Node;
        }

        var host = await HostAsync();
        var nodes = (await GetAsync<NewVmOptionsDto>(_Admin, $"{NewVm}/options")).Nodes.Select(n => n.Name).ToList();
        var foreign = nodes.First(n => n != host);

        var unknown = await PostAsync(_Zoe, $"{Guest}/migrate", new MigrateRequest { TargetNode = asked });
        var named = await PostAsync(_Zoe, $"{Guest}/migrate", new MigrateRequest { TargetNode = foreign });
        var (_, admin) = await PostAsync(_Admin, $"{Guest}/migrate", new MigrateRequest { TargetNode = asked });
        var plan = await GetAsync<MigrationPlanDto>(_Zoe, $"{Guest}/migration-plan");
        // VM stopped for the duration of the test: it fits everywhere (the fake Proxmox nodes are full for it while running).
        var guest = _Factory.FakePveState.Guest(host, "qemu", _VmId);
        var status = guest.Status;
        guest.Status = "stopped";
        inventory.Invalidate(_Dc.Id);
        var auto = await _Zoe.PostAsJsonAsync($"{Guest}/migrate", new MigrateRequest { TargetNode = ResourceScopeRules.AutoNodeAlias }, ApiFactory.Json);
        var body = await auto.Content.ReadAsStringAsync();
        var moved = host;
        for (var i = 0; i < 30 && moved == host; i++)
        {
            await Task.Delay(1000);
            moved = await HostAsync();
        }

        try
        {
            Assert.Multiple(() =>
            {
                Assert.That(unknown.Status, Is.EqualTo(HttpStatusCode.BadRequest));
                Assert.That(unknown.Message, Does.Contain("un autre nœud").And.Not.Contain(asked));
                Assert.That(admin, Does.Contain(asked), "le datacenter entier lit le nœud saisi");
                Assert.That(named, Is.EqualTo(unknown), "nœud existant hors périmètre = nœud inexistant");
                Assert.That(plan.AutoTarget, Is.True);
                Assert.That(auto.IsSuccessStatusCode, Is.True, body);
                Assert.That(moved, Is.Not.EqualTo(host), "la VM a migré sur le nœud pris par l'API");
                Assert.That(nodes.Where(n => n != host && body.Contains(n, StringComparison.Ordinal)), Is.Empty, body);
            });
        }
        finally
        {
            // The other tests expect the VM on its original node.
            if (moved != host)
            {
                await _Admin.PostAsJsonAsync($"{Guest}/migrate", new MigrateRequest { TargetNode = host }, ApiFactory.Json);
                for (var i = 0; i < 30 && await HostAsync() != host; i++)
                    await Task.Delay(1000);
            }

            _Factory.FakePveState.Guest(host, "qemu", _VmId).Status = status;
            inventory.Invalidate(_Dc.Id);
        }
    }

    [Test]
    public async Task MigrationPlan_WhenCallerHasOnlyGroups_ShouldOfferOnlyHerStorages()
    {
        var plan = await GetAsync<MigrationPlanDto>(_Zoe, $"{Guest}/migration-plan");
        var whole = await GetAsync<MigrationPlanDto>(_Admin, $"{Guest}/migration-plan");
        var raw = await _Zoe.GetStringAsync($"{Guest}/migration-plan");
        string[] offered = [.. plan.TargetStorages, .. plan.Candidates.SelectMany(c => c.TargetStorages.Concat(c.StorageChoices.Select(s => s.Storage)))];

        Assert.Multiple(() =>
        {
            Assert.That(offered, Is.All.EqualTo("ceph-vm"));
            Assert.That(plan.Candidates.Select(c => c.DefaultTargetStorage).OfType<string>(), Is.All.EqualTo("ceph-vm"));
            Assert.That(whole.Candidates.SelectMany(c => c.TargetStorages).Distinct().Count(), Is.GreaterThan(1), "le datacenter entier voit tout");
            // Without a member node, no target node, no node name other than that of their VM.
            Assert.That(plan.Candidates, Is.Empty);
            Assert.That(whole.Candidates.Select(c => c.Node).Where(n => raw.Contains($"\"{n}\"", StringComparison.Ordinal)), Is.Empty);
            // Raw Proxmox answer never shown ("another node" repeated would tell how many there are).
            Assert.That(plan.ProxmoxPrecondition, Is.Null);
        });
    }

    // ------------------------------------------------------------------------------------------- Scope guards

    [Test]
    public async Task ScheduledMigration_WhenALimitedCallerProgramsIt_ShouldAnswerTheSameForAForeignOrUnknownNode()
    {
        var foreign = (await GetAsync<NewVmOptionsDto>(_Admin, $"{NewVm}/options")).Nodes.Select(n => n.Name).First(n => n != _MiaNode);
        ActionScheduleRequest Schedule(string node) => new()
        {
            DatacenterId = _Dc.Id, Name = "t13-migrer", TargetKind = PlanTargetKind.Vm, VmIds = [_VmId],
            Steps = [new ActionStepDto { Kind = ActionStepKind.Migrate, TargetNode = node }],
            When = new ActionScheduleWhen { Repeat = ActionRepeat.Once, RunAt = DateTimeOffset.UtcNow.AddDays(1) }
        };

        var named = await PostAsync(_Mia, "/api/action-planner", Schedule(foreign));
        var unknown = await PostAsync(_Mia, "/api/action-planner", Schedule("pve-zz-" + Guid.NewGuid().ToString("N")[..6]));

        // Limited account: target node outside their groups = unknown node; neutral refusal, without a node name.
        Assert.Multiple(() =>
        {
            Assert.That(named.Status, Is.EqualTo(HttpStatusCode.NotFound), named.Message);
            Assert.That(named, Is.EqualTo(unknown));
            Assert.That(named.Message, Does.Not.Contain(foreign).And.Not.Contain("n'existe plus"), "refus d'une création");
        });
    }

    [Test]
    public async Task Planner_WhenALimitedCallerProgramsHerVms_ShouldSeeOnlyHersAndAnswerAForeignOneLikeAnUnknownOne()
    {
        // The action scheduler too: their VMs only; a VM or a schedule from elsewhere = unknown.
        var inventory = _Factory.Services.GetRequiredService<IInventoryService>();
        var guests = await inventory.GetGuestsAsync(await inventory.GetDatacenterAsync(_Dc.Id, CancellationToken.None), CancellationToken.None);
        var foreignVm = guests.First(g => g.Pool != "acme" && !g.IsTemplate && g.Type == GuestType.Qemu).VmId;
        ActionScheduleRequest Schedule(int vm, PlanTargetKind kind = PlanTargetKind.Vm) => new()
        {
            DatacenterId = _Dc.Id, Name = "p251-" + vm, TargetKind = kind, VmIds = kind == PlanTargetKind.Vm ? [vm] : [], Active = false,
            NodeNames = kind == PlanTargetKind.Node ? [_MiaNode] : [], Steps = [new ActionStepDto { Kind = ActionStepKind.Reboot }],
            When = new ActionScheduleWhen { Repeat = ActionRepeat.Once, RunAt = DateTimeOffset.UtcNow.AddDays(1) }
        };
        async Task<(HttpStatusCode Status, string? Message)> ReadAsync(string url)
        {
            var response = await _Zoe.GetAsync(url);
            return (response.StatusCode, (await response.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json))?.Error?.Message);
        }

        var other = await SendAsync<ActionScheduleDto>(_Admin, HttpMethod.Post, "/api/action-planner", Schedule(foreignVm));
        var mine = await SendAsync<ActionScheduleDto>(_Zoe, HttpMethod.Post, "/api/action-planner", Schedule(_VmId));
        var foreign = await PostAsync(_Zoe, "/api/action-planner", Schedule(foreignVm));
        var unknown = await PostAsync(_Zoe, "/api/action-planner", Schedule(999_999));
        var node = await PostAsync(_Zoe, "/api/action-planner", Schedule(0, PlanTargetKind.Node));
        var hers = (await GetAsync<List<ActionScheduleDto>>(_Zoe, "/api/action-planner")).Select(s => s.Id).ToList();
        var all = (await GetAsync<List<ActionScheduleDto>>(_Admin, "/api/action-planner")).Select(s => s.Id).ToList();
        var hidden = await ReadAsync($"/api/action-planner/{other.Id}");
        var missing = await ReadAsync($"/api/action-planner/{int.MaxValue}");
        var run = await PostAsync(_Zoe, $"/api/action-planner/{other.Id}/run-now", new { });
        // Their VM, but an action whose function they do not have: the function and the VM named, never the internal identifier.
        var operateur = await PersonAsync("leo.plan", Profiles.OperateurInfra, _GroupId);
        var protect = await PostAsync(operateur, "/api/action-planner", Schedule(_VmId) with { Steps = [new ActionStepDto { Kind = ActionStepKind.Protect }] });

        Assert.Multiple(() =>
        {
            Assert.That(protect.Status, Is.EqualTo(HttpStatusCode.Forbidden), protect.Message);
            Assert.That(protect.Message, Does.Contain(FunctionCatalog.Find(Capabilities.VmConfig)!.Label).And.Contain($"({_VmId})")
                .And.Not.Contain(Capabilities.VmConfig + "."), "fonction et VM nommées");
            Assert.That(hers, Does.Contain(mine.Id).And.Not.Contain(other.Id));
            Assert.That(all, Does.Contain(mine.Id).And.Contain(other.Id), "le datacenter entier voit tout, comme avant");
            Assert.That(foreign.Status, Is.EqualTo(HttpStatusCode.BadRequest), foreign.Message);
            Assert.That(foreign.Message?.Replace(foreignVm.ToString(CultureInfo.InvariantCulture), "#", StringComparison.Ordinal), Is.EqualTo(unknown.Message?.Replace("999999", "#", StringComparison.Ordinal)));
            Assert.That(node.Status, Is.EqualTo(HttpStatusCode.NotFound), "jamais un nœud");
            Assert.That(hidden, Is.EqualTo(missing));
            Assert.That(run, Is.EqualTo(missing), "rien à lancer d'ailleurs");
        });
    }

    [Test]
    public async Task DockerCopy_WhenTheOriginIsAForeignHost_ShouldAnswerLikeAHostThatIsNotConnected()
    {
        // The source host of a copy, a VM from elsewhere connected to Docker, answered 403 with its name (oracle).
        var inventory = _Factory.Services.GetRequiredService<IInventoryService>();
        var guests = await inventory.GetGuestsAsync(await inventory.GetDatacenterAsync(_Dc.Id, CancellationToken.None), CancellationToken.None);
        var foreign = guests.First(g => g.Pool != "acme" && !g.IsTemplate && g.Type == GuestType.Qemu);
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            db.DockerHosts.Add(new DockerHostRow { DatacenterId = _Dc.Id, VmId = foreign.VmId, Address = "10.0.0.9", User = "wilco", StacksDir = "/opt/stacks", CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        DockerStackCopyRequest Copy(int from) => new()
        {
            FromDatacenterId = _Dc.Id, FromVmId = from, Stack = "outils", Name = "outils", Compose = "services:\n  x:\n    image: y\n", Env = ""
        };
        var url = $"/api/datacenters/{_Dc.Id}/guests/{_VmId}/docker/stacks/copy";
        var hidden = await PostAsync(_Zoe, url, Copy(foreign.VmId));
        var unknown = await PostAsync(_Zoe, url, Copy(999_999));

        Assert.Multiple(() =>
        {
            Assert.That(hidden.Status, Is.EqualTo(unknown.Status).And.EqualTo(HttpStatusCode.NotFound), hidden.Message);
            Assert.That(hidden.Message?.Replace(foreign.VmId.ToString(CultureInfo.InvariantCulture), "#", StringComparison.Ordinal),
                Is.EqualTo(unknown.Message?.Replace("999999", "#", StringComparison.Ordinal)));
            Assert.That(hidden.Message, Does.Not.Contain(foreign.Name));
        });
    }

    /// <summary>A compose file is root in the VM: a copy asks the same right on its destination as the creation of a stack.</summary>
    [Test]
    public async Task DockerCopy_WhenTheCallerMayConfigureButNotRunCommands_ShouldBeRefusedLikeACreation()
    {
        var configures = Client("local:config-only", "config-only", [UserRoles.Proxmox]);
        var docker = $"/api/datacenters/{_Dc.Id}/guests/{_VmId}/docker/stacks";
        const string compose = "services:\n  x:\n    image: y\n";

        var copy = await PostAsync(configures, $"{docker}/copy", new DockerStackCopyRequest
        {
            FromDatacenterId = _Dc.Id, FromVmId = 999_999, Stack = "outils", Name = "outils", Compose = compose, Env = ""
        });
        var creation = await PostAsync(configures, docker, new { Name = "outils", Compose = compose, Env = "" });

        Assert.That(creation.Status, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(copy.Status, Is.EqualTo(HttpStatusCode.Forbidden), copy.Message);
    }

    /// <summary>The files of the folder say what runs in the VM: another folder asks for the right of a command, before anything else is read.</summary>
    [Test]
    public async Task DockerFolder_WhenTheCallerMayConfigureButNotRunCommands_ShouldStayTheOneOfTheSettings()
    {
        var configures = Client("local:config-only", "config-only", [UserRoles.Proxmox]);
        var url = $"{Guest}/docker";
        // An address that is not one of the VM: the same folder goes on to this refusal, nothing is connected.
        DockerHostRequest To(string folder) => new() { Address = "192.0.2.77", User = "wilco", StacksDir = folder };

        using var same = await configures.PutAsJsonAsync(url, To("/opt/stacks/"));
        using var other = await configures.PutAsJsonAsync(url, To("/srv/other"));
        var agent = await PostAsync(configures, $"{url}/agent-key", new DockerAgentKeyRequest { User = "wilco", Step = DockerAccessStep.ReadWrite, StacksDir = "/srv/other" });

        Assert.Multiple(() =>
        {
            Assert.That(same.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(other.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(agent.Status, Is.EqualTo(HttpStatusCode.Forbidden), agent.Message);
        });
    }

    private async Task<BulkMigrateRequest> BulkAsync(string node) =>
        new() { Targets = [new GuestTarget { DatacenterId = _Dc.Id, VmId = _VmId, Name = (await GetAsync<GuestDetailDto>(_Admin, Guest)).Summary.Name }], TargetNode = node };

    [Test]
    public async Task BulkMigrate_WhenALimitedCallerNamesAForeignNode_ShouldAnswerLikeAnUnknownNodeBeforeAnyJob()
    {
        var inventory = _Factory.Services.GetRequiredService<IInventoryService>();
        var host = (await inventory.FindGuestAsync(_Dc.Id, _VmId, CancellationToken.None)).Guest.Node;
        var foreign = (await GetAsync<NewVmOptionsDto>(_Admin, $"{NewVm}/options")).Nodes.Select(n => n.Name).First(n => n != host && n != _MiaNode);
        var asked = "pve-zz-" + Guid.NewGuid().ToString("N")[..6];

        var unknown = await PostAsync(_Zoe, "/api/guests/bulk-migrate", await BulkAsync(asked));
        var zoe = await PostAsync(_Zoe, "/api/guests/bulk-migrate", await BulkAsync(foreign));
        var mia = await PostAsync(_Mia, "/api/guests/bulk-migrate", await BulkAsync(foreign));
        var single = await PostAsync(_Mia, $"{Guest}/migrate", new MigrateRequest { TargetNode = foreign });

        Assert.Multiple(() =>
        {
            Assert.That(unknown.Status, Is.EqualTo(HttpStatusCode.BadRequest), unknown.Message);
            Assert.That(unknown.Message, Does.Contain("un autre nœud").And.Not.Contain(asked));
            Assert.That(zoe, Is.EqualTo(unknown), "groupe sans nœud : nœud étranger = nœud inexistant, sans job");
            Assert.That(mia, Is.EqualTo(unknown), "membre d'un nœud : un autre nœud refusé de même");
            Assert.That(single, Is.EqualTo(unknown), "migration seule d'un membre de nœud");
        });
    }

    [Test]
    public async Task BulkMigrate_WhenTheTargetStorageIsOutsideHerGroups_ShouldAnswerForbiddenAndAuditBeforeAnyJob()
    {
        var (status, message) = await PostAsync(_Zoe, "/api/guests/bulk-migrate",
            await BulkAsync(global::Entities.Services.ResourceScopeRules.AutoNodeAlias) with { TargetStorage = "local-lot-zoe" });

        var denied = await DeniedAsync("local-lot-zoe");

        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(message, Does.Contain("local-lot-zoe"));
            Assert.That(denied, Is.True);
        });
    }

    [Test]
    public async Task CheckIp_WhenTheNodeIsOutsideHerGroups_ShouldAnswerForbiddenWithoutPingingFromIt()
    {
        using var foreign = await _Mia.GetAsync($"{NewVm}/check?vnet=v200&octet=77&node={_OtherNode}");
        using var own = await _Mia.GetAsync($"{NewVm}/check?vnet=v200&octet=77&node={_MiaNode}");

        Assert.Multiple(() =>
        {
            Assert.That(foreign.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(own.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task BulkMigrationPlan_WhenCallerIsLimited_ShouldListOnlyHerNodesOrAuto()
    {
        var request = new BulkMigrationPlanRequest { Targets = [new GuestTarget { DatacenterId = _Dc.Id, VmId = _VmId }] };
        const string Plan = "/api/guests/bulk-migration-plan";
        var zoe = await SendAsync<BulkMigrationPlanDto>(_Zoe, HttpMethod.Post, Plan, request);
        var mia = await SendAsync<BulkMigrationPlanDto>(_Mia, HttpMethod.Post, Plan, request);
        var whole = await SendAsync<BulkMigrationPlanDto>(_Admin, HttpMethod.Post, Plan, request);
        using var response = await _Zoe.PostAsJsonAsync(Plan, request, ApiFactory.Json);
        var raw = await response.Content.ReadAsStringAsync();
        var targets = await GetAsync<List<MigrationTargetNodeDto>>(_Mia, $"/api/guests/migration-targets?datacenterId={_Dc.Id}&vmIds={_VmId}");
        var single = await GetAsync<MigrationPlanDto>(_Mia, $"{Guest}/migration-plan");

        Assert.Multiple(() =>
        {
            Assert.That(zoe is { AutoTarget: true, Candidates.Count: 0 }, Is.True, "sans nœud membre : « (auto) », aucune cible");
            Assert.That(mia.AutoTarget, Is.False);
            Assert.That(mia.Candidates.Select(c => c.Node), Is.SubsetOf(new[] { _MiaNode }));
            Assert.That(whole.Candidates.Count, Is.GreaterThan(1), "le datacenter entier voit tout");
            Assert.That(whole.Candidates.Select(c => c.Node).Except(whole.SourceNodes).Where(n => raw.Contains($"\"{n}\"", StringComparison.Ordinal)), Is.Empty, raw);
            Assert.That(targets.Select(t => t.Name), Is.EqualTo(new[] { _MiaNode }), "cibles d'une migration groupée");
            Assert.That(single.Candidates.Select(c => c.Node), Is.SubsetOf(new[] { _MiaNode }), "plan d'une VM");
        });
    }

    // ------------------------------------------------------------------------------------------- Outils

    private static NewVmRequest Request(NewVmOptionsDto options) => new()
    {
        Name = "zoe-" + Guid.NewGuid().ToString("N")[..6], Vnet = "v200", Octet = options.Vnets.FirstOrDefault(v => v.Name == "v200")?.SuggestedOctet ?? 50,
        Node = "", Storage = "ceph-vm", DiskGb = 32, Iso = Debian, Cores = 2, MemoryGb = 2, Start = false, Pool = "acme"
    };

    private static ObjectGroupMemberDto Member(ObjectMemberType type, string id) => new() { Type = type, Id = id, Label = id[(id.IndexOf('/', StringComparison.Ordinal) + 1)..] };

    /// <summary>An "access denied" refusal that names the resource is in the journal.</summary>
    private async Task<bool> DeniedAsync(string resource)
    {
        for (var attempt = 0; attempt < 25; attempt++)
        {
            if ((await _Admin.GetStringAsync($"/api/audit?action={AuditActions.AccessDenied}")).Contains(resource, StringComparison.Ordinal))
                return true;
            await Task.Delay(200);
        }

        return false;
    }

    private Task<HttpClient> PersonAsync(string login, string role, string groupId) => PersonAsync(login, role, ScopeType.Group, groupId);

    private async Task<HttpClient> PersonAsync(string login, string role, ScopeType scope, string scopeId)
    {
        var created = await SendAsync<TemporaryPasswordDto>(_Admin, HttpMethod.Post, "/api/rights/users",
            new UserUpsertRequest { Login = login, DisplayName = login, Email = login + "@example.com" });
        await _Factory.GrantAsync(_Admin, new AssignmentRequest
        {
            PrincipalType = PrincipalType.User, PrincipalId = created.User.Id, Profile = role, ScopeType = scope, ScopeId = scopeId
        });
        var client = Client("user:" + created.User.Id, login, []);
        await SendAsync<bool>(client, HttpMethod.Post, "/api/me/password", new PasswordChangeRequest { CurrentPassword = created.Password, NewPassword = NewPassword });
        return client;
    }

    private HttpClient Client(string subject, string name, string[] roles)
    {
        var client = _Factory.CreateClient();
        var now = DateTime.UtcNow;
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = LocalAuth.Issuer, Audience = LocalAuth.Audience,
            Claims = new Dictionary<string, object> { ["sub"] = subject, ["preferred_username"] = name, ["roles"] = roles },
            NotBefore = now, IssuedAt = now, Expires = now + LocalAuth.TokenLifetime,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(_Key), SecurityAlgorithms.HmacSha256)
        });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        _Clients.Add(client);
        return client;
    }

    private static Task<(HttpStatusCode Status, string? Message)> PostAsync(HttpClient client, string url, object payload) =>
        SendRawAsync(client, HttpMethod.Post, url, payload);

    private static async Task<(HttpStatusCode Status, string? Message)> SendRawAsync(HttpClient client, HttpMethod method, string url, object payload)
    {
        using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(payload, payload.GetType(), options: ApiFactory.Json) };
        var response = await client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json);
        return (response.StatusCode, body?.Error?.Message);
    }

    private static Task<T> GetAsync<T>(HttpClient client, string url) => client.GetDataAsync<T>(url);

    private static async Task<T> SendAsync<T>(HttpClient client, HttpMethod method, string url, object payload)
    {
        using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(payload, payload.GetType(), options: ApiFactory.Json) };
        var response = await client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    [Test]
    public async Task UpdateConfig_WhenNetworkIsOutsideHerGroups_ShouldRefuse403()
    {
        var (outsideBridge, _) = await SendRawAsync(_Zoe, HttpMethod.Put, $"{Guest}/config",
            new GuestConfigUpdateRequest { Networks = [new NetworkUpdate { Key = "net0", Bridge = "v201" }] });
        var (outsideVlan, _) = await SendRawAsync(_Zoe, HttpMethod.Put, $"{Guest}/config",
            new GuestConfigUpdateRequest { Networks = [new NetworkUpdate { Key = "net0", Bridge = "vmbr0", VlanTag = 200 }] });
        var (inside, _) = await SendRawAsync(_Zoe, HttpMethod.Put, $"{Guest}/config",
            new GuestConfigUpdateRequest { Networks = [new NetworkUpdate { Key = "net0", Bridge = "v200" }] });

        Assert.Multiple(() =>
        {
            Assert.That(outsideBridge, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(outsideVlan, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(inside, Is.Not.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task SetGuestNetworkTool_WhenNetworkIsOutsideHerGroups_ShouldRefuseLikeTheApi()
    {
        var created = await SendAsync<ApiTokenCreatedDto>(_Zoe, HttpMethod.Post, "/api/me/tokens", new ApiTokenCreateRequest { Name = "mcp-zoe", Scope = ApiTokenScopes.WriteAll });
        var http = _Factory.CreateClient();
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(http.BaseAddress!, "/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + created.Token }
        }, http, NullLoggerFactory.Instance, ownsHttpClient: true));
        Dictionary<string, object?> Call(string bridge, int? vlan) =>
            new() { ["datacenter"] = _Dc.Id, ["vmId"] = _VmId, ["nic"] = "net0", ["bridge"] = bridge, ["vlan"] = vlan };

        var outsideBridge = await mcp.CallToolAsync("set_guest_network", Call("v201", null));
        var outsideVlan = await mcp.CallToolAsync("set_guest_network", Call("vmbr0", 200));
        var inside = await mcp.CallToolAsync("set_guest_network", Call("v200", null));

        Assert.Multiple(() =>
        {
            Assert.That(outsideBridge.IsError, Is.True, "pont hors de ses groupes");
            Assert.That(outsideVlan.IsError, Is.True, "VLAN hors de ses groupes");
            Assert.That(inside.IsError, Is.Not.True, string.Concat(inside.Content.OfType<TextContentBlock>().Select(c => c.Text)));
        });
    }

    [Test]
    public async Task CloudInitNetwork_WhenBridgeIsOutsideHerNetworks_ShouldRefuse403LikeTheOtherNetworkGestures()
    {
        var url = $"{Guest}/cloudinit/network?bridge=";
        var outside = await _Zoe.GetAsync(url + "v201");
        var inside = await _Zoe.GetAsync(url + "v200");
        var admin = await _Admin.GetAsync(url + "v201");

        Assert.Multiple(() =>
        {
            Assert.That(outside.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "VNet d'un autre réseau : refusé");
            Assert.That(inside.StatusCode, Is.Not.EqualTo(HttpStatusCode.Forbidden), "son VNet : permis");
            Assert.That(admin.StatusCode, Is.Not.EqualTo(HttpStatusCode.Forbidden), "le datacenter entier n'est jamais restreint");
        });
    }

    [Test]
    public async Task Migrate_WhenALimitedCallerMigratesALockedVmInAuto_ShouldOfferTheQueueInsteadOfARawRefusal()
    {
        var inventory = _Factory.Services.GetRequiredService<IInventoryService>();
        var guests = await inventory.GetGuestsAsync(await inventory.GetDatacenterAsync(_Dc.Id, CancellationToken.None), CancellationToken.None);
        var locked = guests.First(g => g.Pool == "acme" && !g.IsTemplate && g.Type == GuestType.Qemu && g.VmId != _VmId);
        _Factory.FakePveState.SetLock(locked.VmId, "backup");
        inventory.Invalidate(_Dc.Id);

        var response = await _Zoe.PostAsJsonAsync($"/api/datacenters/{_Dc.Id}/guests/{locked.VmId}/migrate",
            new MigrateRequest { TargetNode = ResourceScopeRules.AutoNodeAlias }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body?.Error?.Code, Is.EqualTo(ApiErrorCodes.GuestBusy), "« VM occupée » que la fenêtre propose de mettre en file, pas le refus brut : " + body?.Error?.Message);
        });
    }
}
