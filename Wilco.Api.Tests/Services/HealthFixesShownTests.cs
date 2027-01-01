using Entities.Constants;
using Entities.Models;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>Health actions on a list: only what the window showed runs; a list that changed before the click is refused (409).</summary>
[TestFixture]
public sealed class HealthFixesShownTests
{
    private const string Dc = "dc1";

    private static HealthFixContext Context(string check, string? subject = null, params HealthItemDto[] items) =>
        new(AppUser.System, Dc, new HealthFindingDto { Category = "c", Title = "t", Detail = "d", Check = check, Subject = subject, Items = items });

    private static GuestSummary Guest(int id, string? lockName = null) =>
        new() { DatacenterId = Dc, DatacenterName = "DC", VmId = id, Name = $"vm{id}", Node = "n1", Status = GuestStatuses.Running, Lock = lockName };

    private static NodeSummary Node(string name, bool online = true) =>
        new() { DatacenterId = Dc, DatacenterName = "DC", Name = name, Status = online ? "online" : "offline" };

    private static NodeHardwareDto Powerable(string node) =>
        new() { Card = new ManagementCardDto { DatacenterId = Dc, Node = node, Address = "10.0.0.1", Username = "u" }, Read = true, CanPowerOn = true };

    private static IInventoryService Inventory(IReadOnlyList<GuestSummary> guests, params NodeSummary[] nodes)
    {
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns(guests);
        inventory.GetNodesAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns(nodes);
        return inventory;
    }

    /// <summary>Window opened, then the ground changes: the click is refused in conflict; opened again, it runs.</summary>
    private static async Task RefusedThenRunAsync(IHealthFix fix, HealthFixContext context, Action change)
    {
        var shown = (await fix.DiagnoseAsync(context, CancellationToken.None)).Shown;
        change();

        var refused = await Assert.ThrowsAsync<ApiException>(() => fix.ApplyAsync(context with { Shown = shown }, CancellationToken.None));
        Assert.That(refused!.StatusCode, Is.EqualTo(409));

        await fix.ApplyShownAsync(context);
    }

    [Test]
    public async Task ApplyAsync_WhenAnotherVmCanBeBackedUpSinceTheWindowOpened_ShouldRefuse()
    {
        var inventory = Inventory([Guest(1), Guest(2, "backup")]);
        var guests = Substitute.For<IGuestOperationsService>();
        var fix = new BackupsLateFix(inventory, guests, Substitute.For<IPbsWriterService>());

        await RefusedThenRunAsync(fix, Context(HealthCheckIds.BackupsLate, null, new HealthItemDto { Label = "vm1 (1)" }, new HealthItemDto { Label = "vm2 (2)" }),
            () => inventory.GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([Guest(1), Guest(2)]));

        await guests.Received(1).BackupAsync(Dc, 1, Arg.Any<BackupRequest>(), AppUser.System, Arg.Any<CancellationToken>());
        await guests.Received(1).BackupAsync(Dc, 2, Arg.Any<BackupRequest>(), AppUser.System, Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task ApplyAsync_WhenAnotherReplicationFailedSinceTheWindowOpened_ShouldRefuse()
    {
        ReplicationJobState Failed(int vmId) => new($"{vmId}-0", vmId, "n2", true, "timeout", 1);
        var guests = Substitute.For<IGuestOperationsService>();
        guests.GetReplicationIssuesAsync(Dc, Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([Failed(100)]);
        var fix = new ReplicationRunFix(guests, Substitute.For<ISettingsService>(), null!, null!);

        await RefusedThenRunAsync(fix, Context(HealthCheckIds.ReplicationFailed),
            () => guests.GetReplicationIssuesAsync(Dc, Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([Failed(100), Failed(101)]));

        await guests.Received(2).ReplicateNowAsync(Dc, Arg.Any<int>(), Arg.Any<string>(), AppUser.System, Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task ApplyAsync_WhenTheReplicationRunsOnItsOwn_ShouldNotAskForWhatWasShown()
    {
        var guests = Substitute.For<IGuestOperationsService>();
        guests.GetReplicationIssuesAsync(Dc, Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([new ReplicationJobState("100-0", 100, "n2", true, "timeout", 1)]);

        await new ReplicationRunFix(guests, Substitute.For<ISettingsService>(), null!, null!).ApplyAsync(Context(HealthCheckIds.ReplicationFailed) with { Auto = true },
            CancellationToken.None);

        await guests.Received(1).ReplicateNowAsync(Dc, 100, "100-0", AppUser.System, Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task ApplyAsync_WhenTheNodeOfTheHaServiceWentDownSinceTheWindowOpened_ShouldNotPowerItOn()
    {
        var inventory = Inventory([Guest(100)], Node("n1"));
        var hardware = Substitute.For<INodeHardwareService>();
        hardware.GetAsync(Dc, "n1", Arg.Any<CancellationToken>()).Returns(Powerable("n1"));
        var guests = Substitute.For<IGuestOperationsService>();

        await RefusedThenRunAsync(new HaErrorFix(inventory, guests, hardware), Context(HealthCheckIds.HaError, "vm:100"),
            () => inventory.GetNodesAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([Node("n1", false)]));

        await hardware.Received(1).PowerOnAsync(Dc, "n1", AppUser.System, Arg.Any<CancellationToken>());
        await guests.DidNotReceiveWithAnyArgs().RepairHaAsync(default!, default, default!, default);
    }

    [Test]
    public async Task ApplyAsync_WhenAnotherFleecingStorageWouldBeChosen_ShouldRefuse()
    {
        StorageSummary Storage(string id, string node) => new() { DatacenterId = Dc, Storage = id, Node = node, Active = true, Content = "images,rootdir" };
        var config = Substitute.For<IClusterConfigService>();
        config.GetBackupJobsAsync(Dc, Arg.Any<CancellationToken>()).Returns(new BackupJobsDto
        {
            Jobs = [new BackupJobDto { Id = "j1", Selection = BackupSelection.All, FleecingStorage = "fast", Storage = "pbs1", Schedule = "21:00" }]
        });
        var inventory = Inventory([], Node("n1"), Node("n2"));
        inventory.GetStoragesAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([Storage("fast", "n1"), Storage("zfs", "n1"), Storage("zfs", "n2")]);

        await RefusedThenRunAsync(new BackupFleecingFix(inventory, config), Context(HealthCheckIds.BackupFleecing, "j1"),
            () => inventory.GetStoragesAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([Storage("fast", "n1"), Storage("lvm", "n1"), Storage("lvm", "n2")]));

        await config.Received(1).SaveBackupJobAsync(Dc, "j1", Arg.Is<BackupJobRequest>(r => r.FleecingStorage == "lvm"), AppUser.System, Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task ApplyAsync_WhenAnotherBalloonWasLeftInflatedSinceTheWindowOpened_ShouldRefuse()
    {
        RamReclaimInflation Note(int vmId) => new(Dc, vmId, $"vm{vmId}", 32768, "job1", "a@example.com", DateTimeOffset.UtcNow);
        var store = Substitute.For<IRamReclaimInflationStore>();
        store.ListAsync(Dc, Arg.Any<CancellationToken>()).Returns([Note(101)]);
        var guests = Substitute.For<IGuestOperationsService>();

        await RefusedThenRunAsync(new RamReclaimInflatedFix(store, Inventory([Guest(101), Guest(102)]), Substitute.For<IJobRunner>(), guests),
            Context(HealthCheckIds.RamReclaimInflated), () => store.ListAsync(Dc, Arg.Any<CancellationToken>()).Returns([Note(101), Note(102)]));

        await guests.Received(2).RamReclaimBalloonAsync(Dc, Arg.Any<int>(), 0, true, AppUser.System, Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task ApplyAsync_WhenAnotherNodeWentDownSinceTheWindowOpened_ShouldPowerNothingOn()
    {
        var inventory = Inventory([], Node("n1"), Node("n2", false), Node("n3"));
        var hardware = Substitute.For<INodeHardwareService>();
        hardware.GetAsync(Dc, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Powerable("n2"));

        await RefusedThenRunAsync(new QuorumLostFix(inventory, hardware, null!), Context(HealthCheckIds.QuorumLost),
            () => inventory.GetNodesAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([Node("n1"), Node("n2", false), Node("n3", false)]));

        await hardware.Received(2).PowerOnAsync(Dc, Arg.Any<string>(), AppUser.System, Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task ApplyAsync_WhenTheRestartOfTheOsdBecameItsExit_ShouldRefuse()
    {
        CephOverviewDto Overview(string status, bool isIn) => new()
        {
            Datacenter = new DatacenterRef(Dc, "DC", default),
            Hosts = [new CephOsdHostDto { Name = "pve1", Osds = [new CephOsdDto { Id = 1, Name = "osd.1", Host = "pve1", In = isIn, Status = status }] }]
        };
        var ceph = Substitute.For<ICephService>();
        ceph.GetOverviewAsync(Dc, true, Arg.Any<CancellationToken>()).Returns(Overview("down", true));
        var setup = Substitute.For<ICephSetupService>();
        setup.FailuresAsync(Dc, Arg.Any<CancellationToken>()).Returns(new CephFailuresDto { Items = [] });
        var job = new JobDto { Id = "job1", Tool = ToolIds.CephOsd, Title = "t", DatacenterId = Dc, DatacenterName = "DC", RequestedBy = "x" };
        setup.RestartOsdAsync(default!, default, default!, default, default).ReturnsForAnyArgs(job);
        setup.BackInOsdAsync(default!, default, default!, default).ReturnsForAnyArgs(job);
        var fix = new CephOsdHealthFix(ceph, setup, Substitute.For<ISettingsService>(), TimeProvider.System, Substitute.For<ICephRestartLog>());
        var before = await fix.DiagnoseAsync(Context(HealthCheckIds.CephOsd), CancellationToken.None);

        ceph.GetOverviewAsync(Dc, true, Arg.Any<CancellationToken>()).Returns(new CephOverviewDto
        {
            Datacenter = new DatacenterRef(Dc, "DC", default),
            Hosts = [new CephOsdHostDto { Name = "pve2", Osds = [new CephOsdDto { Id = 7, Name = "osd.7", Host = "pve2", In = true, Status = "down" }] }]
        });

        var refused = await Assert.ThrowsAsync<ApiException>(() => fix.ApplyAsync(Context(HealthCheckIds.CephOsd) with { Shown = before.Shown }, CancellationToken.None));
        Assert.That(refused!.StatusCode, Is.EqualTo(409));
        await setup.DidNotReceiveWithAnyArgs().RestartOsdAsync(default!, default, default!, default, default);
        await fix.ApplyShownAsync(Context(HealthCheckIds.CephOsd));
    }

    [Test]
    public async Task ApplyAsync_WhenAnotherGroupChangedOwnerSinceTheWindowOpened_ShouldRefuse()
    {
        PbsDatastoreContentDto Content(params string[] ids) => new()
        {
            Store = "backups",
            Groups = [.. ids.Select(id => new PbsGroupDto
            {
                BackupType = "vm", BackupId = id, OwnerAlert = new PbsOwnerAlertDto { Owner = "root@pam", ExpectedOwner = "wilco@pbs!backup", ChangeOwnerCommand = "x" }
            })]
        };
        var pbs = Substitute.For<IPbsService>();
        pbs.GetContentAsync(Dc, "backups", true, Arg.Any<CancellationToken>()).Returns(Content("100"));

        // Same number of groups, another one: the count of the window does not tell them apart.
        await RefusedThenRunAsync(new PbsOwnerFix(pbs, Substitute.For<ISettingsService>()), Context(HealthCheckIds.PbsOwner, "backups"),
            () => pbs.GetContentAsync(Dc, "backups", true, Arg.Any<CancellationToken>()).Returns(Content("200")));

        await pbs.Received(1).RunGroupsAsync(Dc, "backups", Arg.Is<PbsGroupsRequest>(r => r.Groups.Single().BackupId == "200"), AppUser.System, Arg.Any<CancellationToken>());
    }
}
