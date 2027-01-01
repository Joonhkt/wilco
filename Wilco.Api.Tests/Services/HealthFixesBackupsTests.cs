using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>"Backups, replication, HA" actions of Health: pure core, then diagnosis and application of each action.</summary>
[TestFixture]
public sealed class HealthFixesBackupsTests
{
    private static HealthFixContext Context(string check, string? subject = null, IReadOnlyList<HealthItemDto>? items = null) =>
        new(AppUser.System, "dc1", new HealthFindingDto { Category = "c", Title = "t", Detail = "d", Check = check, Subject = subject, Items = items ?? [] });

    private static GuestSummary Guest(int id, string node = "n1", string? lockName = null, string? pool = null) => new()
    {
        DatacenterId = "dc1", DatacenterName = "dc", VmId = id, Name = $"vm{id}", Node = node, Status = "running", Lock = lockName, Pool = pool
    };

    private static NodeSummary Node(string name, bool online = true) => new() { DatacenterId = "dc1", DatacenterName = "dc", Name = name, Status = online ? "online" : "offline" };

    private static StorageSummary Storage(string id, string node, bool shared = false, bool active = true) =>
        new() { DatacenterId = "dc1", Storage = id, Node = node, Shared = shared, Active = active, Content = "images,rootdir" };

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("Replication_WhenAJobHasAnExtraSnapshot_ShouldOfferTheSeparateDeletionByHandOnly", Replication_WhenAJobHasAnExtraSnapshot_ShouldOfferTheSeparateDeletionByHandOnly),
            ("Replication_WhenTheJobIsBeingRemoved_ShouldNeverRunItNorTouchItsSnapshot", Replication_WhenTheJobIsBeingRemoved_ShouldNeverRunItNorTouchItsSnapshot),
            ("Replication_WhenFailedOrLate_ShouldRelaunchOnlyTheJobsOfThePointAndSkipStaleSnapshots", Replication_WhenFailedOrLate_ShouldRelaunchOnlyTheJobsOfThePointAndSkipStaleSnapshots),
            ("BackupsLate_WhenOneVmIsLockedAndOneFailedFull_ShouldBackUpOnlyTheThird", BackupsLate_WhenOneVmIsLockedAndOneFailedFull_ShouldBackUpOnlyTheThird),
            ("Registry_WhenScanned_ShouldGiveEachCheckOfTheFamilyItsOwnGesture", () => { Registry_WhenScanned_ShouldGiveEachCheckOfTheFamilyItsOwnGesture(); return Task.CompletedTask; }),
            ("HaError_WhenTheNodeIsOffline_ShouldPowerItOnOrBlockWithoutCard", HaError_WhenTheNodeIsOffline_ShouldPowerItOnOrBlockWithoutCard),
            ("Fleecing_WhenAStorageIsOnEveryHost_ShouldSaveTheJobWithItAndKeepTheRest", Fleecing_WhenAStorageIsOnEveryHost_ShouldSaveTheJobWithItAndKeepTheRest),
            ("HaError_WhenTheNodeIsOnline_ShouldRepairTheResourceWithoutStoppingTheVm", HaError_WhenTheNodeIsOnline_ShouldRepairTheResourceWithoutStoppingTheVm),
            ("BackupLateReason_WhenTheVmIsInNoJobOrADisabledOne_ShouldSayWhy", () => { BackupLateReason_WhenTheVmIsInNoJobOrADisabledOne_ShouldSayWhy(); return Task.CompletedTask; }),
            ("HaStartCause_WhenTheLogNamesStorageMemoryOrNode_ShouldSayWhy", () => { HaStartCause_WhenTheLogNamesStorageMemoryOrNode_ShouldSayWhy(); return Task.CompletedTask; }),
            ("BackupsLate_WhenEveryVmIsBlocked_ShouldRefuseWithoutAnyWrite", BackupsLate_WhenEveryVmIsBlocked_ShouldRefuseWithoutAnyWrite),
            ("StaleSnapshotOf_WhenTheErrorNamesAReplicationSnapshot_ShouldKeepOnlyTheFailedJobsOne", () => { StaleSnapshotOf_WhenTheErrorNamesAReplicationSnapshot_ShouldKeepOnlyTheFailedJobsOne(); return Task.CompletedTask; }),
            ("EachAsync_WhenOneItemFails_ShouldStillRunTheOthersAndReportTheFailure", EachAsync_WhenOneItemFails_ShouldStillRunTheOthersAndReportTheFailure),
            ("FleecingChoice_WhenALocalStorageIsOnEveryHost_ShouldPreferItOverSharedAndCurrent", () => { FleecingChoice_WhenALocalStorageIsOnEveryHost_ShouldPreferItOverSharedAndCurrent(); return Task.CompletedTask; }),
            ("Replication_WhenNothingIsLeft_ShouldBlock", Replication_WhenNothingIsLeft_ShouldBlock),
            ("BackupBlock_WhenLockedOrFull_ShouldSayWhy", () => { BackupBlock_WhenLockedOrFull_ShouldSayWhy(); return Task.CompletedTask; }),
            ("VmIdsOf_WhenLabelsEndWithAnId_ShouldReadThemOnce", () => { VmIdsOf_WhenLabelsEndWithAnId_ShouldReadThemOnce(); return Task.CompletedTask; }),
            ("""ReplicationBlock_WhenErrorIsRead_ShouldClassifyIt ("volume 'rpool/data/vm-100-disk-0@__replicate_100-0_1730000000__' already exists", BackupFixRules.Block.StaleSnapshot)""", () => { ReplicationBlock_WhenErrorIsRead_ShouldClassifyIt("volume 'rpool/data/vm-100-disk-0@__replicate_100-0_1730000000__' already exists", BackupFixRules.Block.StaleSnapshot); return Task.CompletedTask; }),
            ("""ReplicationBlock_WhenErrorIsRead_ShouldClassifyIt ("cannot receive: out of space", BackupFixRules.Block.Full)""", () => { ReplicationBlock_WhenErrorIsRead_ShouldClassifyIt("cannot receive: out of space", BackupFixRules.Block.Full); return Task.CompletedTask; }),
            ("""ReplicationBlock_WhenErrorIsRead_ShouldClassifyIt ("storage 'zfs-fast' is not available on node 'pve2'", BackupFixRules.Block.None)""", () => { ReplicationBlock_WhenErrorIsRead_ShouldClassifyIt("storage 'zfs-fast' is not available on node 'pve2'", BackupFixRules.Block.None); return Task.CompletedTask; }),
            ("ReplicationBlock_WhenErrorIsRead_ShouldClassifyIt (null, BackupFixRules.Block.None)", () => { ReplicationBlock_WhenErrorIsRead_ShouldClassifyIt(null, BackupFixRules.Block.None); return Task.CompletedTask; }),
            ("""VmIdOfSid_WhenGiven_ShouldReadTheVmid ("vm:100", 100)""", () => { VmIdOfSid_WhenGiven_ShouldReadTheVmid("vm:100", 100); return Task.CompletedTask; }),
            ("""VmIdOfSid_WhenGiven_ShouldReadTheVmid ("ct:7", 7)""", () => { VmIdOfSid_WhenGiven_ShouldReadTheVmid("ct:7", 7); return Task.CompletedTask; }),
            ("""VmIdOfSid_WhenGiven_ShouldReadTheVmid ("vm:abc", null)""", () => { VmIdOfSid_WhenGiven_ShouldReadTheVmid("vm:abc", null); return Task.CompletedTask; }),
            ("VmIdOfSid_WhenGiven_ShouldReadTheVmid (null, null)", () => { VmIdOfSid_WhenGiven_ShouldReadTheVmid(null, null); return Task.CompletedTask; }));

        async Task Replication_WhenAJobHasAnExtraSnapshot_ShouldOfferTheSeparateDeletionByHandOnly()
        {
            var guests = Substitute.For<IGuestOperationsService>();
            guests.GetReplicationIssuesAsync("dc1", Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([
                new ReplicationJobState("100-0", 100, "n2", true, "storage 'zfs-fast' is not available", 3),
                new ReplicationJobState("101-0", 101, "n2", true,
                    "cannot create snapshot 'rpool/data/vm-101-disk-0@__replicate_101-0_1700000000__': dataset already exists", 1)
            ]);
            var fix = new ReplicationRunFix(guests, Substitute.For<ISettingsService>(), null!, null!);

            var manual = await fix.DiagnoseAsync(Context(HealthCheckIds.ReplicationFailed), CancellationToken.None);
            var auto = Context(HealthCheckIds.ReplicationFailed) with { Auto = true };
            var alone = await fix.DiagnoseAsync(auto, CancellationToken.None);
            await fix.ApplyAsync(auto, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(manual.Gesture, Is.EqualTo(Messages.Sante_Fix_Replication_SnapGesture));
                Assert.That(manual.Deletion, Is.True);
                Assert.That(manual.Shown, Is.EqualTo("rpool/data/vm-101-disk-0@__replicate_101-0_1700000000__"));
                Assert.That(manual.TargetLabel, Does.Contain("__replicate_101-0_1700000000__").And.Contain("n2"));
                Assert.That(alone.Gesture, Is.EqualTo(Messages.Sante_Fix_Replication_Gesture), "fait seul : jamais la suppression");
            });
            await guests.Received(1).ReplicateNowAsync("dc1", 100, "100-0", AppUser.System, Arg.Any<CancellationToken>());
            await guests.DidNotReceive().ReplicateNowAsync("dc1", 101, Arg.Any<string>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
            Assert.That(async () => await fix.ApplyAsync(Context(HealthCheckIds.ReplicationFailed) with { Shown = "rpool/data/vm-101-disk-0@__replicate_101-0_1__" },
                CancellationToken.None), Throws.InstanceOf<ApiException>(), "seul le nom montré se supprime");
        }

        async Task Replication_WhenTheJobIsBeingRemoved_ShouldNeverRunItNorTouchItsSnapshot()
        {
            var guests = Substitute.For<IGuestOperationsService>();
            guests.GetReplicationIssuesAsync("dc1", Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([
                new ReplicationJobState("101-0", 101, "n2", true,
                    "cannot create snapshot 'rpool/data/vm-101-disk-0@__replicate_101-0_1700000000__': dataset already exists", 1, Removing: true)
            ]);
            var fix = new ReplicationRunFix(guests, Substitute.For<ISettingsService>(), null!, null!);

            var diagnosis = await fix.DiagnoseAsync(Context(HealthCheckIds.ReplicationFailed), CancellationToken.None);

            Assert.That((diagnosis.Gesture, diagnosis.Deletion), Is.EqualTo(((string?)null, false)));
            Assert.That(diagnosis.Blocker, Does.Contain("101-0"));
            Assert.That(async () => await fix.ApplyAsync(Context(HealthCheckIds.ReplicationFailed) with { Auto = true }, CancellationToken.None), Throws.InstanceOf<ApiException>());
            await guests.DidNotReceiveWithAnyArgs().ReplicateNowAsync(default!, default, default!, default!, default);
        }

        async Task Replication_WhenFailedOrLate_ShouldRelaunchOnlyTheJobsOfThePointAndSkipStaleSnapshots()
        {
            var guests = Substitute.For<IGuestOperationsService>();
            guests.GetReplicationIssuesAsync("dc1", 24, Arg.Any<CancellationToken>()).Returns([
                new ReplicationJobState("100-0", 100, "n2", true, "storage 'zfs-fast' is not available", 3),
                new ReplicationJobState("101-0", 101, "n2", true, "snapshot '__replicate_101-0_1__' already exists", 1),
                new ReplicationJobState("102-0", 102, "n2", false, null, 0)
            ]);
            var settings = Substitute.For<ISettingsService>();
            settings.GetInteger(HealthSettings.ReplicationLateHours).Returns(24);
            var fix = new ReplicationRunFix(guests, settings, null!, null!);

            var failed = await fix.DiagnoseAsync(Context(HealthCheckIds.ReplicationFailed), CancellationToken.None);
            await fix.ApplyShownAsync(Context(HealthCheckIds.ReplicationFailed));
            await fix.ApplyShownAsync(Context(HealthCheckIds.ReplicationLate));

            Assert.Multiple(() =>
            {
                Assert.That(fix.IsSafeAuto, Is.True);
                Assert.That(fix.IsDeletion, Is.False);
                Assert.That(failed.Gesture, Is.Not.Null);
                Assert.That(failed.Cause, Does.Contain("100-0").And.Contain("101-0"));
            });
            await guests.Received(1).ReplicateNowAsync("dc1", 100, "100-0", AppUser.System, Arg.Any<CancellationToken>());
            await guests.Received(1).ReplicateNowAsync("dc1", 102, "102-0", AppUser.System, Arg.Any<CancellationToken>());
            await guests.DidNotReceive().ReplicateNowAsync("dc1", 101, Arg.Any<string>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
        }

        async Task BackupsLate_WhenOneVmIsLockedAndOneFailedFull_ShouldBackUpOnlyTheThird()
        {
            var inventory = Substitute.For<IInventoryService>();
            inventory.GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([Guest(1, lockName: "backup"), Guest(2), Guest(3)]);
            var writers = Substitute.For<IPbsWriterService>();
            writers.GetVzdumpFailuresAsync(false, Arg.Any<CancellationToken>()).Returns([new PbsBackupFailureDto { DatacenterId = "dc1", DatacenterName = "dc", VmId = 2, Message = "No space left on device" }]);
            var guests = Substitute.For<IGuestOperationsService>();
            var fix = new BackupsLateFix(inventory, guests, writers);
            var context = Context(HealthCheckIds.BackupsLate, items: [new() { Label = "vm1 (1)" }, new() { Label = "vm2 (2)" }, new() { Label = "vm3 (3)" }]);

            var diagnosis = await fix.DiagnoseAsync(context, CancellationToken.None);
            await fix.ApplyShownAsync(context);

            Assert.Multiple(() =>
            {
                Assert.That(diagnosis.Gesture, Is.Not.Null);
                Assert.That(diagnosis.Blocker, Is.Null);
                Assert.That(diagnosis.Cause, Does.Contain("vm1").And.Contain("vm2").And.Contain("vm3"));
                Assert.That(fix.IsSafeAuto, Is.False);
            });
            await guests.Received(1).BackupAsync("dc1", 3, Arg.Any<BackupRequest>(), AppUser.System, Arg.Any<CancellationToken>());
            await guests.DidNotReceive().BackupAsync("dc1", Arg.Is<int>(id => id != 3), Arg.Any<BackupRequest>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>());
        }

        void Registry_WhenScanned_ShouldGiveEachCheckOfTheFamilyItsOwnGesture()
        {
            var guests = Substitute.For<IGuestOperationsService>();
            var inventory = Substitute.For<IInventoryService>();
            var registry = new HealthFixRegistry([
                new ExistingHealthGestures(), new BackupsLateFix(inventory, guests, Substitute.For<IPbsWriterService>()),
                new ReplicationRunFix(guests, Substitute.For<ISettingsService>(), null!, null!), new HaErrorFix(inventory, guests, Substitute.For<INodeHardwareService>()),
                new BackupFleecingFix(inventory, Substitute.For<IClusterConfigService>())
            ]);
            Assert.Multiple(() =>
            {
                Assert.That(registry.Find(HealthCheckIds.BackupsLate), Is.InstanceOf<BackupsLateFix>());
                Assert.That(registry.Find(HealthCheckIds.ReplicationFailed), Is.InstanceOf<ReplicationRunFix>());
                Assert.That(registry.Find(HealthCheckIds.ReplicationLate), Is.InstanceOf<ReplicationRunFix>());
                Assert.That(registry.Find(HealthCheckIds.HaError), Is.InstanceOf<HaErrorFix>());
                Assert.That(registry.Find(HealthCheckIds.BackupFleecing), Is.InstanceOf<BackupFleecingFix>());
            });
        }

        async Task HaError_WhenTheNodeIsOffline_ShouldPowerItOnOrBlockWithoutCard()
        {
            var inventory = Substitute.For<IInventoryService>();
            inventory.GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([Guest(100)]);
            inventory.GetNodesAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([Node("n1", online: false)]);
            var guests = Substitute.For<IGuestOperationsService>();
            var hardware = Substitute.For<INodeHardwareService>();
            hardware.GetAsync("dc1", "n1", Arg.Any<CancellationToken>()).Returns(new NodeHardwareDto());
            var fix = new HaErrorFix(inventory, guests, hardware);
            Assert.That((await fix.DiagnoseAsync(Context(HealthCheckIds.HaError, "vm:100"), CancellationToken.None)).Blocker, Does.Contain("n1"));

            hardware.GetAsync("dc1", "n1", Arg.Any<CancellationToken>()).Returns(new NodeHardwareDto
            {
                Card = new ManagementCardDto { DatacenterId = "dc1", Node = "n1", Address = "10.0.0.1", Username = "u" }, Read = true, CanPowerOn = true
            });
            await fix.ApplyShownAsync(Context(HealthCheckIds.HaError, "vm:100"));

            await hardware.Received(1).PowerOnAsync("dc1", "n1", AppUser.System, Arg.Any<CancellationToken>());
            await guests.DidNotReceiveWithAnyArgs().RepairHaAsync(default!, default, default!, default);
        }

        async Task Fleecing_WhenAStorageIsOnEveryHost_ShouldSaveTheJobWithItAndKeepTheRest()
        {
            var job = new BackupJobDto { Id = "j1", Selection = BackupSelection.All, FleecingStorage = "fast", Storage = "pbs1", Schedule = "21:00", Comment = "nuit" };
            var config = Substitute.For<IClusterConfigService>();
            config.GetBackupJobsAsync("dc1", Arg.Any<CancellationToken>()).Returns(new BackupJobsDto { Jobs = [job] });
            var inventory = Substitute.For<IInventoryService>();
            inventory.GetNodesAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([Node("n1"), Node("n2")]);
            inventory.GetStoragesAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([Storage("fast", "n1"), Storage("local-zfs", "n1"), Storage("local-zfs", "n2")]);
            inventory.GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([]);
            var fix = new BackupFleecingFix(inventory, config);

            var diagnosis = await fix.DiagnoseAsync(Context(HealthCheckIds.BackupFleecing, "j1"), CancellationToken.None);
            await fix.ApplyShownAsync(Context(HealthCheckIds.BackupFleecing, "j1"));

            Assert.That(diagnosis.Cause, Does.Contain("local-zfs"));
            await config.Received(1).SaveBackupJobAsync("dc1", "j1",
                Arg.Is<BackupJobRequest>(r => r.FleecingStorage == "local-zfs" && r.Storage == "pbs1" && r.Schedule == "21:00" && r.Comment == "nuit"), AppUser.System,
                Arg.Any<CancellationToken>());
        }

        void BackupLateReason_WhenTheVmIsInNoJobOrADisabledOne_ShouldSayWhy()
        {
            var guest = Guest(100);
            var disabled = new BackupJobDto { Id = "j1", Enabled = false, Selection = BackupSelection.All, Schedule = "21:00" };
            var active = disabled with { Id = "j2", Enabled = true };
            Assert.Multiple(() =>
            {
                Assert.That(BackupLateRules.Reason(guest, []), Is.EqualTo(Messages.Sante_LateReason_NoJob));
                Assert.That(BackupLateRules.Reason(guest, [disabled]), Does.Contain("j1"));
                Assert.That(BackupLateRules.Reason(guest, [disabled]), Does.Contain(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Sante_LateReason_Disabled, "j1")));
                Assert.That(BackupLateRules.Reason(guest, [disabled, active]), Does.Contain("j2").And.Not.Contain("j1"));
            });
        }

        void HaStartCause_WhenTheLogNamesStorageMemoryOrNode_ShouldSayWhy()
        {
            Assert.Multiple(() =>
            {
                Assert.That(HaStartCauseRules.Classify(["storage 'nas' is not online", "TASK ERROR: start failed"]), Is.EqualTo(HaStartCause.Storage));
                Assert.That(HaStartCauseRules.Classify(["TASK ERROR: start failed: not enough memory"]), Is.EqualTo(HaStartCause.Memory));
                Assert.That(HaStartCauseRules.Classify(["cluster not ready - no quorum?"]), Is.EqualTo(HaStartCause.Node));
                Assert.That(HaStartCauseRules.Classify(["TASK ERROR: boom"]), Is.EqualTo(HaStartCause.Unknown));
                Assert.That(HaStartCauseRules.Reason(["TASK ERROR: boom"]), Does.Contain("boom"));
                Assert.That(HaStartCauseRules.Reason([]), Is.Empty);
                Assert.That(HaStartCauseRules.IsStartTask("qmstart") && !HaStartCauseRules.IsStartTask("qmstop"), Is.True);
            });
        }

        async Task HaError_WhenTheNodeIsOnline_ShouldRepairTheResourceWithoutStoppingTheVm()
        {
            var inventory = Substitute.For<IInventoryService>();
            inventory.GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([Guest(100)]);
            inventory.GetNodesAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([Node("n1")]);
            var guests = Substitute.For<IGuestOperationsService>();
            var hardware = Substitute.For<INodeHardwareService>();
            var fix = new HaErrorFix(inventory, guests, hardware);

            var diagnosis = await fix.DiagnoseAsync(Context(HealthCheckIds.HaError, "vm:100"), CancellationToken.None);
            await fix.ApplyShownAsync(Context(HealthCheckIds.HaError, "vm:100"));

            Assert.That(diagnosis.Gesture, Is.Not.Null);
            await guests.Received(1).RepairHaAsync("dc1", 100, AppUser.System, Arg.Any<CancellationToken>());
            await hardware.DidNotReceiveWithAnyArgs().PowerOnAsync(default!, default!, default!, default);
        }

        async Task BackupsLate_WhenEveryVmIsBlocked_ShouldRefuseWithoutAnyWrite()
        {
            var inventory = Substitute.For<IInventoryService>();
            inventory.GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns([Guest(1, lockName: "migrate")]);
            var writers = Substitute.For<IPbsWriterService>();
            writers.GetVzdumpFailuresAsync(false, Arg.Any<CancellationToken>()).Returns([]);
            var guests = Substitute.For<IGuestOperationsService>();
            var fix = new BackupsLateFix(inventory, guests, writers);
            var context = Context(HealthCheckIds.BackupsLate, items: [new() { Label = "vm1 (1)" }]);

            Assert.That((await fix.DiagnoseAsync(context, CancellationToken.None)).Blocker, Does.Contain("vm1"));
            await Assert.ThrowsAsync<ApiException>(() => fix.ApplyAsync(context, CancellationToken.None));
            await guests.DidNotReceiveWithAnyArgs().BackupAsync(default!, default, default!, default!, default);
        }

        void StaleSnapshotOf_WhenTheErrorNamesAReplicationSnapshot_ShouldKeepOnlyTheFailedJobsOne()
        {
            const string error = "zfs error: cannot create snapshot 'rpool/data/vm-101-disk-0@__replicate_101-0_1700000000__': dataset already exists";
            Assert.Multiple(() =>
            {
                Assert.That(BackupFixRules.StaleSnapshotOf(error, "101-0", 101), Is.EqualTo("rpool/data/vm-101-disk-0@__replicate_101-0_1700000000__"));
                Assert.That(BackupFixRules.StaleSnapshotOf(error, "101-1", 101), Is.Null, "snapshot d'un autre job");
                Assert.That(BackupFixRules.StaleSnapshotOf(error, "100-0", 100), Is.Null, "autre VM");
                Assert.That(BackupFixRules.StaleSnapshotOf("snapshot 'rpool/data/vm-101-disk-0@avant-maj' already exists", "101-0", 101), Is.Null);
                Assert.That(BackupFixRules.StaleSnapshotOf("storage is full: no space left", "101-0", 101), Is.Null);
            });
        }

        async Task EachAsync_WhenOneItemFails_ShouldStillRunTheOthersAndReportTheFailure()
        {
            var ran = new List<int>();
            var error = await Assert.ThrowsAsync<ApiException>(() => HealthFixRuns.EachAsync([1, 2, 3], i => $"#{i}", i =>
            {
                ran.Add(i);
                return i == 2 ? throw ApiException.InvalidState("boom") : Task.FromResult(new OperationResult());
            }));
            Assert.That(ran, Is.EqualTo(new[] { 1, 2, 3 }));
            Assert.That(error!.Message, Does.Contain("#2"));
        }

        void FleecingChoice_WhenALocalStorageIsOnEveryHost_ShouldPreferItOverSharedAndCurrent()
        {
            var job = new BackupJobDto { Id = "j1", Selection = BackupSelection.All, FleecingStorage = "fast" };
            NodeSummary[] nodes = [Node("n1"), Node("n2")];
            StorageSummary[] storages = [Storage("fast", "n1"), Storage("ceph", "n1", shared: true), Storage("ceph", "n2", shared: true), Storage("local-zfs", "n1"), Storage("local-zfs", "n2")];
            Assert.That(BackupFixRules.FleecingChoice(job, [], nodes, storages), Is.EqualTo("local-zfs"));
            Assert.That(BackupFixRules.FleecingChoice(job, [], nodes, [Storage("fast", "n1")]), Is.Null);
        }

        async Task Replication_WhenNothingIsLeft_ShouldBlock()
        {
            var guests = Substitute.For<IGuestOperationsService>();
            guests.GetReplicationIssuesAsync("dc1", Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([]);
            var fix = new ReplicationRunFix(guests, Substitute.For<ISettingsService>(), null!, null!);
            Assert.That((await fix.DiagnoseAsync(Context(HealthCheckIds.ReplicationLate), CancellationToken.None)).Blocker, Is.Not.Null);
            await Assert.ThrowsAsync<ApiException>(() => fix.ApplyAsync(Context(HealthCheckIds.ReplicationLate), CancellationToken.None));
        }

        void BackupBlock_WhenLockedOrFull_ShouldSayWhy()
        {
            Assert.That(BackupFixRules.BackupBlock(Guest(1, lockName: "backup"), null), Is.EqualTo(BackupFixRules.Block.Locked));
            Assert.That(BackupFixRules.BackupBlock(Guest(1), "ERROR: vma_queue_write: write error - No space left on device"), Is.EqualTo(BackupFixRules.Block.Full));
            Assert.That(BackupFixRules.BackupBlock(Guest(1), "connection timed out"), Is.EqualTo(BackupFixRules.Block.None));
        }

        void VmIdsOf_WhenLabelsEndWithAnId_ShouldReadThemOnce() =>
            Assert.That(BackupFixRules.VmIdsOf([new() { Label = "web1 (101)" }, new() { Label = "db (7)" }, new() { Label = "web1 (101)" }, new() { Label = "sans id" }]),
                Is.EqualTo(new[] { 101, 7 }));

        void ReplicationBlock_WhenErrorIsRead_ShouldClassifyIt(string? error, BackupFixRules.Block expected) =>
            Assert.That(BackupFixRules.ReplicationBlock(error), Is.EqualTo(expected));

        void VmIdOfSid_WhenGiven_ShouldReadTheVmid(string? sid, int? expected) => Assert.That(BackupFixRules.VmIdOfSid(sid), Is.EqualTo(expected));
    }
}
