using Wilco.Connecteur.Proxmox;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>"Storage and disks" actions of Health: pure core, then diagnosis and application of each action.</summary>
[TestFixture]
public sealed class HealthFixesStorageTests
{
    private const string Old = "a5:3c:17:9e:2b:44:0f:81:6d:c2:97:30:5e:b8:14:aa:6f:02:d9:3b:71:c4:58:e6:0a:9d:23:f1:bc:47:86:15";
    private const string New = "11:22:33:44:55:66:77:88:99:aa:bb:cc:dd:ee:ff:00:11:22:33:44:55:66:77:88:99:aa:bb:cc:dd:ee:ff:00";

    private static readonly AppUser User = new("user:jules", "jules@example.com", ["DevOps"], null, null);
    private readonly List<ProxmoxClientFactory> _Factories = [];
    private readonly List<(string Method, string Path, string Body)> _Calls = [];
    private ArmingService _Arming = null!;
    private Dictionary<string, string> _Routes = null!;

    [SetUp]
    public void SetUp()
    {
        _Calls.Clear();
        _Routes = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    [TearDown]
    public void TearDown()
    {
        foreach (var factory in _Factories)
            factory.Dispose();
        _Factories.Clear();
    }

    private static HealthFixContext Context(string check, string? subject, string? shown = null) =>
        new(User, "dc1", new HealthFindingDto { Category = "c", Title = "t", Detail = "d", Check = check, Subject = subject, Items = [] }, Shown: shown);

    private ProxmoxClientFactory Factory()
    {
        var handlers = Substitute.For<IProxmoxHttpHandlerFactory>();
        handlers.Create(Arg.Any<ProxmoxConnection>(), Arg.Any<CertificateCapture?>()).Returns(_ => new RouteHandler(_Routes, _Calls));
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds).Returns(20);
        settings.GetInteger(SecuritySettings.ArmingMinutes).Returns(30);
        _Arming = new ArmingService(TimeProvider.System, settings);
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAsync("dc1", Arg.Any<CancellationToken>()).Returns(TestData.Datacenter());
        var factory = new ProxmoxClientFactory(handlers, _Arming, Substitute.For<ITokenArmingGrants>(), datacenters, Substitute.For<IPbsServerRepository>(), settings,
            TimeProvider.System, NullLoggerFactory.Instance);
        _Factories.Add(factory);
        return factory;
    }

    private static IInventoryService Inventory()
    {
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetDatacenterAsync("dc1", Arg.Any<CancellationToken>()).Returns(TestData.Datacenter());
        return inventory;
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunEachAsync(
            SetUp,
            TearDown,
            ("DiskReplacement_WhenTheDiskIsOutsideAnOsd_ShouldOfferALongSmartTestAndNeverTakeAnOsdOut", DiskReplacement_WhenTheDiskIsOutsideAnOsd_ShouldOfferALongSmartTestAndNeverTakeAnOsdOut),
            ("StorageFull_WhenApplied_ShouldDeleteOnlyTheCheckedVolumesOneStepEachAndAuditSuccessAndFailure", StorageFull_WhenApplied_ShouldDeleteOnlyTheCheckedVolumesOneStepEachAndAuditSuccessAndFailure),
            ("StorageFull_WhenOldBackupsExist_ShouldPreselectTheOldestJustUnderTheThresholdAndDeleteNothing", StorageFull_WhenOldBackupsExist_ShouldPreselectTheOldestJustUnderTheThresholdAndDeleteNothing),
            ("LvmThin_WhenTheGroupHasRoomOrIsFull_ShouldOfferTheGrowthOrSayItIsFull", LvmThin_WhenTheGroupHasRoomOrIsFull_ShouldOfferTheGrowthOrSayItIsFull),
            ("DiskReplacement_WhenTheDiskHoldsAnOsd_ShouldTakeItOutThroughCephSetup", DiskReplacement_WhenTheDiskHoldsAnOsd_ShouldTakeItOutThroughCephSetup),
            ("PbsStorage_WhenArmedAndTheShownFingerprintMatches_ShouldPutItAndAuditSuccess", PbsStorage_WhenArmedAndTheShownFingerprintMatches_ShouldPutItAndAuditSuccess),
            ("ProbeOf_WhenThePbsAnswersFromTheNode_ShouldReadReachPortAndFingerprint", () => { ProbeOf_WhenThePbsAnswersFromTheNode_ShouldReadReachPortAndFingerprint(); return Task.CompletedTask; }),
            ("Registry_WhenStorageFixesAreScanned_ShouldCoverEveryStorageCheckWithoutAutoRun", () => { Registry_WhenStorageFixesAreScanned_ShouldCoverEveryStorageCheckWithoutAutoRun(); return Task.CompletedTask; }),
            ("ProbeNode_WhenNodesDifferInScriptVersion_ShouldPickAJoinedNodeWithVersion49OrNameTheOutdatedOne", () => { ProbeNode_WhenNodesDifferInScriptVersion_ShouldPickAJoinedNodeWithVersion49OrNameTheOutdatedOne(); return Task.CompletedTask; }),
            ("RoleOf_WhenOsdZfsLvmOrNothing_ShouldPutTheOsdFirst", () => { RoleOf_WhenOsdZfsLvmOrNothing_ShouldPutTheOsdFirst(); return Task.CompletedTask; }),
            ("PbsStorage_WhenUnreachableOrSameFingerprint_ShouldBlockWithoutGesture", PbsStorage_WhenUnreachableOrSameFingerprint_ShouldBlockWithoutGesture),
            ("ZfsPool_WhenDegradedWithoutAFaultedDisk_ShouldShowTheTreeAndWriteNothing", ZfsPool_WhenDegradedWithoutAFaultedDisk_ShouldShowTheTreeAndWriteNothing),
            ("SameFingerprint_WhenCaseDiffersOrOneIsMissing_ShouldCompareIgnoringCaseOnly", () => { SameFingerprint_WhenCaseDiffersOrOneIsMissing_ShouldCompareIgnoringCaseOnly(); return Task.CompletedTask; }),
            ("PbsStorage_WhenTheFingerprintChanged_ShouldShowBothAndOfferTheUpdate", PbsStorage_WhenTheFingerprintChanged_ShouldShowBothAndOfferTheUpdate),
            ("PbsStorage_WhenCertificatePubliclyTrusted_ShouldRemoveTheFingerprintAndAudit", PbsStorage_WhenCertificatePubliclyTrusted_ShouldRemoveTheFingerprintAndAudit),
            ("PbsGesture_WhenTrustedOrSelfSigned_ShouldRemoveReplaceOrBlock", () => { PbsGesture_WhenTrustedOrSelfSigned_ShouldRemoveReplaceOrBlock(); return Task.CompletedTask; }),
            ("PbsStorage_WhenNotArmed_ShouldWriteNothingAndAuditTheFailure", PbsStorage_WhenNotArmed_ShouldWriteNothingAndAuditTheFailure),
            ("StorageFull_WhenNotArmed_ShouldDeleteNothingAndAuditTheFailure", StorageFull_WhenNotArmed_ShouldDeleteNothingAndAuditTheFailure),
            ("""StorageFull_WhenACheckedBackupIsNoLongerDeletable_ShouldRefuseWith409AndDeleteNothing ("local:backup/a3")""", () => StorageFull_WhenACheckedBackupIsNoLongerDeletable_ShouldRefuseWith409AndDeleteNothing("local:backup/a3")),
            ("""StorageFull_WhenACheckedBackupIsNoLongerDeletable_ShouldRefuseWith409AndDeleteNothing ("local:backup/b0")""", () => StorageFull_WhenACheckedBackupIsNoLongerDeletable_ShouldRefuseWith409AndDeleteNothing("local:backup/b0")),
            ("""StorageFull_WhenACheckedBackupIsNoLongerDeletable_ShouldRefuseWith409AndDeleteNothing ("local:backup/x")""", () => StorageFull_WhenACheckedBackupIsNoLongerDeletable_ShouldRefuseWith409AndDeleteNothing("local:backup/x")),
            ("""StorageFull_WhenACheckedBackupIsNoLongerDeletable_ShouldRefuseWith409AndDeleteNothing ("local:backup/gone")""", () => StorageFull_WhenACheckedBackupIsNoLongerDeletable_ShouldRefuseWith409AndDeleteNothing("local:backup/gone")),
            ("MetadataGrowth_WhenGroupIsFullOrHasRoom_ShouldDoubleWithinTheFreeSpace", () => { MetadataGrowth_WhenGroupIsFullOrHasRoom_ShouldDoubleWithinTheFreeSpace(); return Task.CompletedTask; }),
            ("PbsStorage_WhenAnotherFingerprintThanTheShownOneIsPresented_ShouldRefuse", () => { PbsStorage_WhenAnotherFingerprintThanTheShownOneIsPresented_ShouldRefuse(); return Task.CompletedTask; }),
            ("ZfsPool_WhenOnlineWithPastErrors_ShouldOfferToClearAndScrub", ZfsPool_WhenOnlineWithPastErrors_ShouldOfferToClearAndScrub),
            ("SplitSubject_WhenNodeAndPathOrSharedStorage_ShouldSplitOnTheFirstSlash", () => { SplitSubject_WhenNodeAndPathOrSharedStorage_ShouldSplitOnTheFirstSlash(); return Task.CompletedTask; }),
            ("VgFree_WhenTheGroupIsListed_ShouldReadItsFreeBytes", () => { VgFree_WhenTheGroupIsListed_ShouldReadItsFreeBytes(); return Task.CompletedTask; }),
            ("StorageFull_WhenNothingIsChecked_ShouldRefuse", StorageFull_WhenNothingIsChecked_ShouldRefuse),
            ("ZfsPool_WhenBackOnlineAndNoChoiceWasShown_ShouldRefuseWithTheChangedMessage", ZfsPool_WhenBackOnlineAndNoChoiceWasShown_ShouldRefuseWithTheChangedMessage),
            ("LvmThin_WhenThePoolVanished_ShouldSayGroupOrPoolUnreadable", LvmThin_WhenThePoolVanished_ShouldSayGroupOrPoolUnreadable));

        async Task DiskReplacement_WhenTheDiskIsOutsideAnOsd_ShouldOfferALongSmartTestAndNeverTakeAnOsdOut()
        {
            _Routes["GET nodes/pve1/disks/list"] = """{"data":[{"devpath":"/dev/sdc","used":"ZFS"},{"devpath":"/dev/sdd","used":"LVM"},{"devpath":"/dev/sde","used":""}]}""";
            var setup = Substitute.For<ICephSetupService>();
            var fix = new DiskReplacementFix(Inventory(), Factory(), Substitute.For<ICephService>(), setup, null!);
            foreach (var dev in new[] { "/dev/sdc", "/dev/sdd", "/dev/sde" })
            {
                var diagnosis = await fix.DiagnoseAsync(Context("disk-smart", $"pve1/{dev}"), CancellationToken.None);
                Assert.Multiple(() =>
                {
                    Assert.That(diagnosis.Gesture, Is.EqualTo(Messages.Sante_Fix_Disk_SmartGesture), dev);
                    Assert.That(diagnosis.Blocker, Is.Null, dev);
                    Assert.That(diagnosis.TargetLabel, Is.EqualTo($"{dev} (pve1)"));
                    Assert.That(diagnosis.Cause, Does.Contain(Messages.Sante_Fix_Disk_SmartNext));
                });
            }

            Assert.That(fix.IsSafeAuto, Is.False, "un test long n'est jamais lancé seul");
            var gone = await fix.DiagnoseAsync(Context("disk-smart", "pve1//dev/sdz"), CancellationToken.None);
            Assert.That((gone.Gesture, gone.Blocker is not null), Is.EqualTo(((string?)null, true)));
            Assert.That(async () => await fix.ApplyAsync(Context("disk-smart", "pve1//dev/sdz"), CancellationToken.None), Throws.InstanceOf<ApiException>());
            await setup.DidNotReceiveWithAnyArgs().TakeOutOsdAsync(default!, default, default!, default);
        }

        async Task StorageFull_WhenApplied_ShouldDeleteOnlyTheCheckedVolumesOneStepEachAndAuditSuccessAndFailure()
        {
            var fix = FullFix();
            DeleteRoute("local:backup/b1");
            _Arming.Arm(User.Id, TestData.Datacenter());
            var result = await fix.ApplyAsync(Context("storage-full", "pve1/local", "local:backup/b1\nlocal:backup/a2"), CancellationToken.None);
            Assert.That(result.Job, Is.Not.Null);
            Assert.That(_Steps, Has.Count.EqualTo(2));
            Assert.That(await _Steps[0].Execute(CancellationToken.None), Does.StartWith("UPID:"));
            await Assert.CatchAsync<ApiException>(() => _Steps[1].Execute(CancellationToken.None));
            var deletes = _Calls.Where(c => c.Method == "DELETE").Select(c => Uri.UnescapeDataString(c.Path)).ToList();
            Assert.That(deletes, Is.EqualTo(new[] { "nodes/pve1/storage/local/content/local:backup/b1", "nodes/pve1/storage/local/content/local:backup/a2" }));
            await _Audit.Received(1).LogAsync(User, AuditActions.StorageBackupDelete, Arg.Any<string>(), "101", Arg.Is<AuditContext>(c => c.Success));
            await _Audit.Received(1).LogAsync(User, AuditActions.StorageBackupDelete, Arg.Any<string>(), "100", Arg.Is<AuditContext>(c => !c.Success));
        }

        async Task StorageFull_WhenOldBackupsExist_ShouldPreselectTheOldestJustUnderTheThresholdAndDeleteNothing()
        {
            var fix = FullFix();
            Assert.That(fix.IsDeletion, Is.True);
            Assert.That(fix.IsSafeAuto, Is.False);
            var diagnosis = await fix.DiagnoseAsync(Context("storage-full", "pve1/local"), CancellationToken.None);
            Assert.That(diagnosis.Gesture, Is.EqualTo(Messages.Sante_Fix_Full_Gesture));
            Assert.That(diagnosis.Deletion, Is.True);
            Assert.That(diagnosis.Reclaim!.Need, Is.EqualTo(81));
            Assert.That(diagnosis.Reclaim.Items.Select(b => b.VolId), Is.EqualTo(new[] { "local:backup/b1", "local:backup/a1", "local:backup/a2" }));
            Assert.That(diagnosis.Reclaim.Kept.Select(b => b.VolId), Is.EquivalentTo(new[] { "local:backup/a3", "local:backup/b2", "local:backup/b0", "local:backup/x" }));
            Assert.That(StorageReclaimRules.Parse(diagnosis.Shown), Is.EqualTo(new[] { "local:backup/b1", "local:backup/a1" }));
            Assert.That(_Calls.All(c => c.Method == "GET"), Is.True);
        }

        async Task LvmThin_WhenTheGroupHasRoomOrIsFull_ShouldOfferTheGrowthOrSayItIsFull()
        {
            _Routes["GET nodes/pve1/disks/lvm"] = """{"data":{"leaf":0,"children":[{"name":"pve","size":100000000000,"free":4294967296}]}}""";
            _Routes["GET nodes/pve1/disks/lvmthin"] = """{"data":[{"lv":"data","vg":"pve","lv_size":1,"used":1,"metadata_size":1073741824,"metadata_used":1000000000}]}""";
            var fix = new LvmThinMetadataFix(Inventory(), Factory(), null!);
            var room = await fix.DiagnoseAsync(Context("disk-lvmthin-metadata", "pve1/pve/data"), CancellationToken.None);
            Assert.That(room.Blocker, Is.Null);
            Assert.That(room.Gesture, Is.EqualTo(Messages.Sante_Fix_Lvm_Gesture));
            Assert.That(room.Cause, Does.Contain("pve"));
            _Routes["GET nodes/pve1/disks/lvm"] = """{"data":{"leaf":0,"children":[{"name":"pve","size":100000000000,"free":0}]}}""";
            var full = await new LvmThinMetadataFix(Inventory(), Factory(), null!).DiagnoseAsync(Context("disk-lvmthin-metadata", "pve1/pve/data"), CancellationToken.None);
            Assert.That(full.Blocker, Does.Not.Contain("lvthin-meta"));
            Assert.That(full.Gesture, Is.Null);
        }

        // ------------------------------------------------------------------ disk-smart, disk-wearout
        async Task DiskReplacement_WhenTheDiskHoldsAnOsd_ShouldTakeItOutThroughCephSetup()
        {
            _Routes["GET nodes/pve1/disks/list"] = """{"data":[{"devpath":"/dev/sdb","used":"LVM","osdid":3,"health":"FAILED"}]}""";
            var ceph = Substitute.For<ICephService>();
            ceph.GetOverviewAsync("dc1", true, Arg.Any<CancellationToken>()).Returns(new CephOverviewDto { Datacenter = null! });
            var setup = Substitute.For<ICephSetupService>();
            setup.TakeOutOsdAsync("dc1", 3, User, Arg.Any<CancellationToken>()).Returns(new JobDto { Id = "j1", Title = "t", Tool = "ceph", DatacenterId = "dc1", DatacenterName = "dc", RequestedBy = "jules", OperationNumber = "3261-1" });
            var fix = new DiskReplacementFix(Inventory(), Factory(), ceph, setup, null!);
            var diagnosis = await fix.DiagnoseAsync(Context("disk-smart", "pve1//dev/sdb"), CancellationToken.None);
            Assert.That(diagnosis.Gesture, Is.Not.Null);
            Assert.That(diagnosis.TargetLabel, Is.EqualTo("osd.3"));
            var result = await fix.ApplyShownAsync(Context("disk-wearout", "pve1//dev/sdb"));
            Assert.That(result.OperationNumber, Is.EqualTo("3261-1"));
        }

        async Task PbsStorage_WhenArmedAndTheShownFingerprintMatches_ShouldPutItAndAuditSuccess()
        {
            PbsConfig();
            _Routes["PUT storage/pbs1"] = """{"data":null}""";
            var audit = Substitute.For<IAuditService>();
            var fix = PbsFix(Presenting(New), audit);
            _Arming.Arm(User.Id, TestData.Datacenter());
            await fix.ApplyAsync(Context("pbs-storage-inactive", "pbs1", New), CancellationToken.None);
            var put = _Calls.Single(c => c.Method == "PUT");
            Assert.That(put.Path, Is.EqualTo("storage/pbs1"));
            Assert.That(WebUtility.UrlDecode(put.Body), Is.EqualTo($"fingerprint={New}"));
            await audit.Received(1).LogAsync(User, AuditActions.Update, AuditEntityTypes.Datacenter, "dc1",
                Arg.Is<AuditContext>(c => c.Success && c.Code!.Value.Object == 33 && c.Code.Value.Function == 75));
        }

        void ProbeOf_WhenThePbsAnswersFromTheNode_ShouldReadReachPortAndFingerprint()
        {
            var fingerprint = string.Join(":", Enumerable.Repeat("AB", 32));
            var seen = StorageFixRules.ProbeOf($"reach=1\nport=1\nfingerprint={fingerprint}\n");
            var silent = StorageFixRules.ProbeOf("reach=0\nport=0\n");
            Assert.Multiple(() =>
            {
                Assert.That(seen, Is.EqualTo(new PbsProbeResult(true, true, fingerprint)));
                Assert.That(silent, Is.EqualTo(new PbsProbeResult(false, false, null)));
                Assert.That(StorageFixRules.ProbeOf("reach=1\nport=1\nfingerprint=pas-une-empreinte").Fingerprint, Is.Null);
            });
        }

        void Registry_WhenStorageFixesAreScanned_ShouldCoverEveryStorageCheckWithoutAutoRun()
        {
            IHealthFix[] fixes =
            [
                new PbsStorageFingerprintFix(null!, null!, null!, null!, TimeProvider.System), new DiskReplacementFix(null!, null!, null!, null!, null!),
                new ZfsPoolFix(null!, null!, null!), new LvmThinMetadataFix(null!, null!, null!), new StorageFullFix(null!, null!, null!, null!, null!, null!)
            ];
            var registry = new HealthFixRegistry(fixes);
            foreach (var check in new[] { "pbs-storage-inactive", "disk-smart", "disk-wearout", "disk-zfs", "disk-lvmthin-metadata", "storage-full" })
                Assert.That(registry.Find(check), Is.Not.Null, check);
            Assert.That(fixes.Any(f => f.IsSafeAuto), Is.False);
        }

        void ProbeNode_WhenNodesDifferInScriptVersion_ShouldPickAJoinedNodeWithVersion49OrNameTheOutdatedOne()
        {
            var joined = new Dictionary<string, int?> { ["pve1"] = 48, ["pve2"] = 49, ["pve3"] = 49 };
            Assert.Multiple(() =>
            {
                Assert.That(StorageFixRules.ProbeNode(["pve1", "pve2", "pve3"], null, joined), Is.EqualTo(((string?)"pve2", (string?)null)));
                Assert.That(StorageFixRules.ProbeNode(["pve1", "pve3"], "pve3", joined), Is.EqualTo(((string?)"pve3", (string?)null)), "stockage limité à pve3");
                Assert.That(StorageFixRules.ProbeNode(["pve1"], null, joined), Is.EqualTo(((string?)null, (string?)"pve1")), "repli : pve1 en version 48");
                Assert.That(StorageFixRules.ProbeNode(["pve4"], null, joined), Is.EqualTo(((string?)null, (string?)null)), "aucun nœud joint");
            });
        }

        void RoleOf_WhenOsdZfsLvmOrNothing_ShouldPutTheOsdFirst()
        {
            Assert.That(StorageFixRules.RoleOf("LVM", 3, null), Is.EqualTo(StorageDiskRole.Osd));
            Assert.That(StorageFixRules.RoleOf("LVM", -1, [4, 2]), Is.EqualTo(StorageDiskRole.Osd));
            Assert.That(StorageFixRules.OsdOf(-1, [4, 2]), Is.EqualTo(2));
            Assert.That(StorageFixRules.RoleOf("ZFS", -1, null), Is.EqualTo(StorageDiskRole.Zfs));
            Assert.That(StorageFixRules.RoleOf("LVM", null, null), Is.EqualTo(StorageDiskRole.Lvm));
            Assert.That(StorageFixRules.RoleOf("mounted", null, null), Is.EqualTo(StorageDiskRole.Other));
            Assert.That(StorageFixRules.RoleOf(null, null, null), Is.EqualTo(StorageDiskRole.Unused));
        }

        async Task PbsStorage_WhenUnreachableOrSameFingerprint_ShouldBlockWithoutGesture()
        {
            PbsConfig();
            var silent = await PbsFix(Presenting(null, "timeout"), Substitute.For<IAuditService>()).DiagnoseAsync(Context("pbs-storage-inactive", "pbs1"), CancellationToken.None);
            Assert.That(silent.Gesture, Is.Null);
            Assert.That(silent.Blocker, Does.Contain("timeout"));
            var same = await PbsFix(Presenting(Old.ToUpperInvariant()), Substitute.For<IAuditService>()).DiagnoseAsync(Context("pbs-storage-inactive", "pbs1"), CancellationToken.None);
            Assert.That(same.Gesture, Is.Null);
            Assert.That(same.Blocker, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Pbs_SameFingerprint, "10.0.0.50")));
        }

        // ------------------------------------------------------------------ disk-zfs, disk-lvmthin-metadata, storage-full
        async Task ZfsPool_WhenDegradedWithoutAFaultedDisk_ShouldShowTheTreeAndWriteNothing()
        {
            _Routes["GET nodes/pve1/disks/zfs"] = """{"data":[{"name":"rpool","health":"DEGRADED","size":1,"alloc":1,"free":0,"frag":0,"dedup":1}]}""";
            // zpool status names no faulty leaf (resilver finished, state not reread yet): the tree shown, no action.
            _Routes["GET nodes/pve1/disks/zfs/rpool"] = """{"data":{"name":"rpool","state":"DEGRADED","children":[{"name":"rpool","state":"DEGRADED","children":[{"name":"mirror-0","state":"DEGRADED","children":[{"name":"sda3","state":"ONLINE","leaf":1},{"name":"sdb3","state":"ONLINE","leaf":1}]}]}]}}""";
            var fix = new ZfsPoolFix(Inventory(), Factory(), null!);
            var diagnosis = await fix.DiagnoseAsync(Context("disk-zfs", "pve1/rpool"), CancellationToken.None);
            Assert.That(diagnosis.Cause, Does.Contain("DEGRADED"));
            Assert.That(diagnosis.Gesture, Is.Null);
            Assert.That(diagnosis.Blocker, Is.EqualTo(Messages.Sante_Fix_Zfs_NoFaulted));
            Assert.That(diagnosis.Zfs!.Devices.Select(d => d.Name), Is.EqualTo(new[] { "rpool", "mirror-0", "sda3", "sdb3" }));
            Assert.That(async () => await fix.ApplyAsync(Context("disk-zfs", "pve1/rpool"), CancellationToken.None), Throws.InstanceOf<ApiException>());
        }

        // ------------------------------------------------------------------ pure core
        void SameFingerprint_WhenCaseDiffersOrOneIsMissing_ShouldCompareIgnoringCaseOnly()
        {
            Assert.That(StorageFixRules.SameFingerprint(Old, Old.ToUpperInvariant()), Is.True);
            Assert.That(StorageFixRules.SameFingerprint(Old, New), Is.False);
            Assert.That(StorageFixRules.SameFingerprint(null, null), Is.False);
            Assert.That(StorageFixRules.IsFingerprint(New), Is.True);
            Assert.That(StorageFixRules.IsFingerprint("aa:bb"), Is.False);
            Assert.That(StorageFixRules.IsFingerprint("x; rm -rf /"), Is.False);
        }

        // Let's Encrypt or equivalent: the fingerprint is removed (delete=fingerprint), not replaced by one that would break at renewal.
        async Task PbsStorage_WhenCertificatePubliclyTrusted_ShouldRemoveTheFingerprintAndAudit()
        {
            PbsConfig();
            _Routes["PUT storage/pbs1"] = """{"data":null}""";
            var audit = Substitute.For<IAuditService>();
            var fix = PbsFix(Presenting(New, trusted: true), audit);
            var diagnosis = await fix.DiagnoseAsync(Context("pbs-storage-inactive", "pbs1"), CancellationToken.None);
            _Arming.Arm(User.Id, TestData.Datacenter());
            await fix.ApplyShownAsync(Context("pbs-storage-inactive", "pbs1", New));
            var put = _Calls.Single(c => c.Method == "PUT");

            Assert.Multiple(() =>
            {
                Assert.That(diagnosis.Gesture, Is.EqualTo(Messages.Sante_Fix_Pbs_GestureRemove));
                Assert.That(diagnosis.Cause, Does.Contain("Let's Encrypt"));
                Assert.That(WebUtility.UrlDecode(put.Body), Is.EqualTo("delete=fingerprint"));
            });
            await audit.Received(1).LogAsync(User, AuditActions.Update, AuditEntityTypes.Datacenter, "dc1",
                Arg.Is<AuditContext>(c => c.Success && c.Detail!.Parts.Any(p => p.Key == nameof(Messages.Sante_Fix_Pbs_AuditRemove))));
        }

        void PbsGesture_WhenTrustedOrSelfSigned_ShouldRemoveReplaceOrBlock() =>
            Assert.Multiple(() =>
            {
                Assert.That(StorageFixRules.PbsGesture(Old, New, trusted: true), Is.EqualTo(PbsFingerprintGesture.Remove));
                Assert.That(StorageFixRules.PbsGesture(Old, New, trusted: false), Is.EqualTo(PbsFingerprintGesture.Replace), "auto-signé : inchangé");
                Assert.That(StorageFixRules.PbsGesture(Old, Old.ToUpperInvariant(), trusted: true), Is.EqualTo(PbsFingerprintGesture.None));
                Assert.That(StorageFixRules.PbsGesture(null, New, trusted: true), Is.EqualTo(PbsFingerprintGesture.NothingStored));
                Assert.That(StorageFixRules.PbsGesture(null, New, trusted: false), Is.EqualTo(PbsFingerprintGesture.Replace));
            });

        async Task PbsStorage_WhenTheFingerprintChanged_ShouldShowBothAndOfferTheUpdate()
        {
            PbsConfig();
            var diagnosis = await PbsFix(Presenting(New), Substitute.For<IAuditService>()).DiagnoseAsync(Context("pbs-storage-inactive", "pbs1"), CancellationToken.None);
            Assert.That(diagnosis.Gesture, Is.Not.Null);
            Assert.That(diagnosis.Blocker, Is.Null);
            Assert.That(diagnosis.Shown, Is.EqualTo(New));
            Assert.That(diagnosis.Comparisons!.Select(c => c.Value), Is.EqualTo(new[] { Old, New }));
        }

        async Task PbsStorage_WhenNotArmed_ShouldWriteNothingAndAuditTheFailure()
        {
            PbsConfig();
            var audit = Substitute.For<IAuditService>();
            var fix = PbsFix(Presenting(New), audit);
            Assert.That(async () => await fix.ApplyAsync(Context("pbs-storage-inactive", "pbs1", New), CancellationToken.None), Throws.InstanceOf<ApiException>());
            Assert.That(_Calls.Any(c => c.Method == "PUT"), Is.False);
            await audit.Received(1).LogAsync(User, AuditActions.Update, AuditEntityTypes.Datacenter, "dc1", Arg.Is<AuditContext>(c => !c.Success));
        }

        async Task StorageFull_WhenNotArmed_ShouldDeleteNothingAndAuditTheFailure()
        {
            var fix = FullFix();
            DeleteRoute("local:backup/b1");
            await fix.ApplyAsync(Context("storage-full", "pve1/local", "local:backup/b1"), CancellationToken.None);
            await Assert.CatchAsync<ApiException>(() => _Steps[0].Execute(CancellationToken.None));
            Assert.That(_Calls.Any(c => c.Method == "DELETE"), Is.False);
            await _Audit.Received(1).LogAsync(User, AuditActions.StorageBackupDelete, Arg.Any<string>(), "101", Arg.Is<AuditContext>(c => !c.Success));
        }

        async Task StorageFull_WhenACheckedBackupIsNoLongerDeletable_ShouldRefuseWith409AndDeleteNothing(string volId)
        {
            var fix = FullFix();
            var ex = await Assert.ThrowsAsync<ApiException>(() => fix.ApplyAsync(Context("storage-full", "pve1/local", $"local:backup/b1\n{volId}"), CancellationToken.None));
            Assert.That(ex!.StatusCode, Is.EqualTo(409));
            Assert.That(_Calls.Any(c => c.Method == "DELETE"), Is.False);
            Assert.That(_Jobs.ReceivedCalls(), Is.Empty);
        }

        void MetadataGrowth_WhenGroupIsFullOrHasRoom_ShouldDoubleWithinTheFreeSpace()
        {
            Assert.That(StorageFixRules.MetadataGrowth(1024, 10_000), Is.EqualTo(1024));
            Assert.That(StorageFixRules.MetadataGrowth(1024, 300), Is.EqualTo(300));
            Assert.That(StorageFixRules.MetadataGrowth(1024, 0), Is.Null);
            Assert.That(StorageFixRules.MetadataGrowth(null, 5000), Is.Null);
        }

        void PbsStorage_WhenAnotherFingerprintThanTheShownOneIsPresented_ShouldRefuse()
        {
            PbsConfig();
            var fix = PbsFix(Presenting(New), Substitute.For<IAuditService>());
            Assert.That(async () => await fix.ApplyAsync(Context("pbs-storage-inactive", "pbs1", Old), CancellationToken.None), Throws.InstanceOf<ApiException>());
            Assert.That(_Calls.Any(c => c.Method == "PUT"), Is.False);
        }

        async Task ZfsPool_WhenOnlineWithPastErrors_ShouldOfferToClearAndScrub()
        {
            _Routes["GET nodes/pve1/disks/zfs"] = """{"data":[{"name":"rpool","health":"ONLINE","size":1,"alloc":1,"free":0,"frag":0,"dedup":1}]}""";
            var diagnosis = await new ZfsPoolFix(Inventory(), Factory(), null!).DiagnoseAsync(Context("disk-zfs", "pve1/rpool"), CancellationToken.None);
            Assert.That(diagnosis.Gesture, Is.EqualTo(Messages.Sante_Fix_Zfs_Clear));
            Assert.That(diagnosis.Blocker, Is.Null);
        }

        void SplitSubject_WhenNodeAndPathOrSharedStorage_ShouldSplitOnTheFirstSlash()
        {
            Assert.That(StorageFixRules.SplitSubject("pve1//dev/sda"), Is.EqualTo(((string?)"pve1", "/dev/sda")));
            Assert.That(StorageFixRules.SplitSubject("pve1/pve/data"), Is.EqualTo(((string?)"pve1", "pve/data")));
            Assert.That(StorageFixRules.SplitSubject("ceph-pool"), Is.EqualTo(((string?)null, "ceph-pool")));
        }

        void VgFree_WhenTheGroupIsListed_ShouldReadItsFreeBytes()
        {
            using var doc = JsonDocument.Parse("""{"leaf":0,"children":[{"name":"pve","size":1000,"free":250,"children":[{"leaf":1,"name":"/dev/sda3"}]}]}""");
            Assert.That(StorageFixRules.VgFree(doc.RootElement, "pve"), Is.EqualTo(250));
            Assert.That(StorageFixRules.VgFree(doc.RootElement, "autre"), Is.Null);
        }

        async Task ZfsPool_WhenBackOnlineAndNoChoiceWasShown_ShouldRefuseWithTheChangedMessage()
        {
            _Routes["GET nodes/pve1/disks/zfs"] = """{"data":[{"name":"rpool","health":"ONLINE","size":1,"alloc":1,"free":0,"frag":0,"dedup":1}]}""";
            var fix = new ZfsPoolFix(Inventory(), Factory(), null!);
            var shownBefore = await Assert.ThrowsAsync<ApiException>(() => fix.ApplyAsync(Context("disk-zfs", "pve1/rpool", DiskFixRules.Online), CancellationToken.None));
            Assert.That(shownBefore!.Message, Is.EqualTo(Messages.Sante_Fix_Zfs_Changed));
        }

        async Task LvmThin_WhenThePoolVanished_ShouldSayGroupOrPoolUnreadable()
        {
            _Routes["GET nodes/pve1/disks/lvm"] = """{"data":{"leaf":0,"children":[{"name":"pve","size":100000000000,"free":4294967296}]}}""";
            _Routes["GET nodes/pve1/disks/lvmthin"] = """{"data":[]}""";
            var diagnosis = await new LvmThinMetadataFix(Inventory(), Factory(), null!).DiagnoseAsync(Context("disk-lvmthin-metadata", "pve1/pve/data"), CancellationToken.None);
            Assert.That(diagnosis.Blocker, Is.EqualTo(Messages.Sante_Fix_Lvm_Blocked));
            Assert.That(diagnosis.Gesture, Is.Null);
        }

        async Task StorageFull_WhenNothingIsChecked_ShouldRefuse()
        {
            var fix = FullFix();
            await Assert.ThrowsAsync<ApiException>(() => fix.ApplyAsync(Context("storage-full", "pve1/local", ""), CancellationToken.None));
            Assert.That(_Jobs.ReceivedCalls(), Is.Empty);
        }
    }

    // ------------------------------------------------------------------ pbs-storage-inactive

    private PbsStorageFingerprintFix PbsFix(IStorageAddService storages, IAuditService audit) =>
        new(Inventory(), Factory(), storages, audit, TimeProvider.System);

    private static IStorageAddService Presenting(string? fingerprint, string? error = null, bool trusted = false)
    {
        var storages = Substitute.For<IStorageAddService>();
        storages.PbsFingerprintAsync("dc1", "10.0.0.50", Arg.Any<CancellationToken>())
            .Returns(new StorageFingerprintDto { Fingerprint = fingerprint, Error = error, Trusted = trusted });
        return storages;
    }

    private void PbsConfig(string fingerprint = Old) =>
        _Routes["GET storage/pbs1"] = $$$"""{"data":{"storage":"pbs1","type":"pbs","server":"10.0.0.50","datastore":"ds","fingerprint":"{{{fingerprint}}}","content":"backup"}}""";

    // ------------------------------------------------------------------ storage-full: "Free"

    private const string Content = """
        {"data":[{"volid":"local:backup/a1","vmid":100,"ctime":10,"size":60,"protected":0},
                 {"volid":"local:backup/a2","vmid":100,"ctime":20,"size":40,"protected":0},
                 {"volid":"local:backup/a3","vmid":100,"ctime":30,"size":70,"protected":0},
                 {"volid":"local:backup/b0","vmid":101,"ctime":5,"size":999,"protected":1},
                 {"volid":"local:backup/b1","vmid":101,"ctime":8,"size":30,"protected":0},
                 {"volid":"local:backup/b2","vmid":101,"ctime":40,"size":10,"protected":0},
                 {"volid":"local:backup/x","ctime":1,"size":500,"protected":0}]}
        """;

    private readonly IJobRunner _Jobs = Substitute.For<IJobRunner>();
    private readonly IAuditService _Audit = Substitute.For<IAuditService>();
    private IReadOnlyList<JobStep> _Steps = [];

    private StorageFullFix FullFix()
    {
        var inventory = Inventory();
        inventory.GetStoragesAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns(new List<StorageSummary>
        {
            new() { DatacenterId = "dc1", Storage = "local", Node = "pve1", Active = true, Used = 930, Total = 1000, Content = "backup,iso" }
        });
        // VMs 100 and 101 are those of the datacenter: the backups of a VM unknown here (shared storage) are never offered.
        inventory.GetGuestsAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns(new List<GuestSummary>
        {
            new() { DatacenterId = "dc1", DatacenterName = "DC 1", VmId = 100, Name = "a" }, new() { DatacenterId = "dc1", DatacenterName = "DC 1", VmId = 101, Name = "b" }
        });
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(HealthSettings.StorageWarningPercent).Returns(85);
        _Jobs.ClearReceivedCalls();
        _Audit.ClearReceivedCalls();
        _Steps = [];
        _Jobs.StartAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<DatacenterRecord>(), Arg.Any<AppUser>(), Arg.Do<IReadOnlyList<JobStep>>(s => _Steps = s),
                Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<global::Entities.Services.OperationCode?>())
            .Returns(new JobDto { Id = "job1", Title = "t", Tool = ToolIds.StorageReclaim, DatacenterId = "dc1", DatacenterName = "DC 1", RequestedBy = "jules" });
        _Routes["GET nodes/pve1/storage/local/content"] = Content;
        var writers = Substitute.For<IPbsWriterService>();
        writers.BackupStorageSharingAsync(default!, default!, default).ReturnsForAnyArgs(new StorageSharing(false, []));
        return new StorageFullFix(inventory, Factory(), settings, _Jobs, _Audit, writers);
    }

    private void DeleteRoute(string volId)
    {
        _Routes[$"DELETE nodes/pve1/storage/local/content/{Uri.EscapeDataString(volId)}"] = """{"data":"UPID:pve1:00001:00002:00000003:imgdel::user@pve:"}""";
        _Routes[$"DELETE nodes/pve1/storage/local/content/{volId}"] = """{"data":"UPID:pve1:00001:00002:00000003:imgdel::user@pve:"}""";
    }

    private sealed class RouteHandler(Dictionary<string, string> routes, List<(string Method, string Path, string Body)> calls) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var index = path.IndexOf("/api2/json/", StringComparison.Ordinal);
            path = index >= 0 ? path[(index + "/api2/json/".Length)..] : path.TrimStart('/');
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            calls.Add((request.Method.Method, path, body));
            return routes.TryGetValue($"{request.Method.Method} {path}", out var json)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json"), RequestMessage = request }
                : new HttpResponseMessage(HttpStatusCode.InternalServerError) { ReasonPhrase = $"no route {path}", RequestMessage = request };
        }
    }
}
