using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Configuring a PBS from wilco: jobs, remotes, namespaces, and formatting a disk (no going back) refused
///     in every case where the disk is not free.
/// </summary>
[TestFixture]
public sealed class PbsConfigRulesTests
{
    private static readonly string[] _Stores = ["backups", "archive"];
    private static readonly string[] _Remotes = ["offsite"];

    private static readonly PbsJobConfigDto[] _Jobs =
    [
        new() { Kind = PbsJobKind.Sync, Id = "s-offsite", Store = "archive", Remote = "offsite", RemoteStore = "backups", RemoveVanished = true, Comment = "hors site" },
        new() { Kind = PbsJobKind.Prune, Id = "p-root", Store = "backups", KeepDaily = 14 }
    ];

    private static readonly PbsDatastoreConfigDto[] _Datastores =
    [
        new() { Name = "backups", Path = "/mnt/datastore/backups" }, new() { Name = "data", Path = "/srv/pbs/data" }
    ];

    private static string F(string format, params object[] args) => string.Format(CultureInfo.CurrentCulture, format, args);

    private static PbsDiskDto Free(string name = "sdc") => new() { Name = name, DevPath = $"/dev/{name}", Size = 2L << 40, Used = "unused", Model = "WDC", Serial = "WD-1" };

    private static PbsJobRequest Sync(string id = "sync-lyon") => new()
    {
        Kind = PbsJobKind.Sync, Id = id, Store = "backups", Schedule = "daily", Remote = "offsite", RemoteStore = "backups"
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("DiskRefusal_WhenTheDiskIsGone_ShouldRefuse", DiskRefusal_WhenTheDiskIsGone_ShouldRefuse),
            ("DiskRefusal_WhenPbsDoesNotSayUnused_ShouldRefuseEveryUsage", DiskRefusal_WhenPbsDoesNotSayUnused_ShouldRefuseEveryUsage),
            ("DiskRefusal_WhenTheDiskHasPartitions_ShouldRefuse", DiskRefusal_WhenTheDiskHasPartitions_ShouldRefuse),
            ("DiskRefusal_WhenADatastoreIsMountedOnIt_ShouldRefuse", DiskRefusal_WhenADatastoreIsMountedOnIt_ShouldRefuse),
            ("DiskRefusal_WhenTheNameIsNotRetyped_ShouldRefuse", DiskRefusal_WhenTheNameIsNotRetyped_ShouldRefuse),
            ("DiskRefusal_WhenFreeAndRetyped_ShouldAccept", DiskRefusal_WhenFreeAndRetyped_ShouldAccept),
            ("DatastoreRefusal_WhenTheNameIsTakenOrInvalid_ShouldRefuse", DatastoreRefusal_WhenTheNameIsTakenOrInvalid_ShouldRefuse),
            ("DatastoreRefusal_WhenAnUnknownFilesystem_ShouldRefuse", DatastoreRefusal_WhenAnUnknownFilesystem_ShouldRefuse),
            ("DatastoreRefusal_WhenTheFolderOverlapsADatastore_ShouldRefuse", DatastoreRefusal_WhenTheFolderOverlapsADatastore_ShouldRefuse),
            ("PathRefusal_WhenRootRelativeOrSystem_ShouldRefuse", PathRefusal_WhenRootRelativeOrSystem_ShouldRefuse),
            ("JobRefusal_WhenSyncRemovesVanishedWithoutTheJobName_ShouldRefuse", JobRefusal_WhenSyncRemovesVanishedWithoutTheJobName_ShouldRefuse),
            ("JobRefusal_WhenTheJobAlreadyRemovedVanished_ShouldNotAskAgain", JobRefusal_WhenTheJobAlreadyRemovedVanished_ShouldNotAskAgain),
            ("JobRefusal_WhenASyncThatRemovesVanishedChangesItsSourceOrTarget_ShouldAskAgain", JobRefusal_WhenASyncThatRemovesVanishedChangesItsSourceOrTarget_ShouldAskAgain),
            ("JobRefusal_WhenRemoteStoreScheduleOrKeepIsWrong_ShouldRefuse", JobRefusal_WhenRemoteStoreScheduleOrKeepIsWrong_ShouldRefuse),
            ("JobRefusal_WhenCreatingATakenIdOrEditingAMissingOne_ShouldRefuse", JobRefusal_WhenCreatingATakenIdOrEditingAMissingOne_ShouldRefuse),
            ("JobForm_WhenEditingAndAFieldIsEmptied_ShouldSendItInDelete", JobForm_WhenEditingAndAFieldIsEmptied_ShouldSendItInDelete),
            ("JobForm_WhenCreating_ShouldSendTheIdAndTheRateInMiB", JobForm_WhenCreating_ShouldSendTheIdAndTheRateInMiB),
            ("RateMib_ShouldReadPbsHumanBytes", RateMib_ShouldReadPbsHumanBytes),
            ("RemoteRefusal_WhenNameAuthIdOrFingerprintIsWrong_ShouldRefuse", RemoteRefusal_WhenNameAuthIdOrFingerprintIsWrong_ShouldRefuse),
            ("RemoteForm_ShouldNeverHoldTheSecretInToString", RemoteForm_ShouldNeverHoldTheSecretInToString),
            ("RemoteDeleteRefusal_WhenASyncJobUsesIt_ShouldNameTheJob", RemoteDeleteRefusal_WhenASyncJobUsesIt_ShouldNameTheJob),
            ("NamespaceRefusal_WhenTakenParentMissingOrTooDeep_ShouldRefuse", NamespaceRefusal_WhenTakenParentMissingOrTooDeep_ShouldRefuse),
            ("DatastoreOn_WhenAPartitionOfTheDiskIsMounted_ShouldNameTheDatastore", DatastoreOn_WhenAPartitionOfTheDiskIsMounted_ShouldNameTheDatastore),
            ("DatastoreOn_WhenSiblingDeviceNumbers_ShouldNotMatch", DatastoreOn_WhenSiblingDeviceNumbers_ShouldNotMatch),
            ("Mounts_WhenSimilarNvmeName_ShouldNotMatchWholeDisk", Mounts_WhenSimilarNvmeName_ShouldNotMatchWholeDisk),
            ("Tree_WhenNamespaceHasDashSibling_ShouldNestUnderParent", Tree_WhenNamespaceHasDashSibling_ShouldNestUnderParent));
    }

    private static void DiskRefusal_WhenTheDiskIsGone_ShouldRefuse() =>
        Assert.That(PbsConfigRules.DiskRefusal(null, "sdc", "sdc"), Is.EqualTo(F(Messages.PbsConfig_DiskNotFound, "sdc")));

    private static void DiskRefusal_WhenPbsDoesNotSayUnused_ShouldRefuseEveryUsage()
    {
        foreach (var used in new[] { "mounted", "lvm", "zfs", "devicemapper", "partitions", "filesystem", "" })
        {
            Assert.That(PbsConfigRules.DiskRefusal(Free() with { Used = used }, "sdc", "sdc"),
                Is.EqualTo(F(Messages.PbsConfig_DiskInUse, "sdc", used.Length == 0 ? "?" : used)), used);
        }
    }

    private static void DiskRefusal_WhenTheDiskHasPartitions_ShouldRefuse()
    {
        var disk = Free() with { Partitions = [new PbsPartitionDto { Name = "sdc1", Size = 1 << 30 }] };

        Assert.That(PbsConfigRules.DiskRefusal(disk, "sdc", "sdc"), Is.EqualTo(F(Messages.PbsConfig_DiskPartitions, "sdc")));
    }

    private static void DiskRefusal_WhenADatastoreIsMountedOnIt_ShouldRefuse() =>
        Assert.That(PbsConfigRules.DiskRefusal(Free() with { Datastore = "backups" }, "sdc", "sdc"), Does.Contain("backups"));

    private static void DiskRefusal_WhenTheNameIsNotRetyped_ShouldRefuse()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PbsConfigRules.DiskRefusal(Free(), "sdc", null), Is.EqualTo(F(Messages.PbsConfig_DiskConfirm, "sdc")));
            Assert.That(PbsConfigRules.DiskRefusal(Free(), "sdc", "sdb"), Is.EqualTo(F(Messages.PbsConfig_DiskConfirm, "sdc")));
        });
    }

    private static void DiskRefusal_WhenFreeAndRetyped_ShouldAccept()
    {
        var request = new PbsDatastoreRequest { Name = "paris-archive", Source = PbsDatastoreSource.Disk, Disk = "sdc", Filesystem = "ext4", Confirm = "sdc" };

        Assert.That(PbsConfigRules.DatastoreRefusal(request, _Datastores, [Free(), Free("sdd") with { Used = "zfs" }]), Is.Null);
    }

    private static void DatastoreRefusal_WhenTheNameIsTakenOrInvalid_ShouldRefuse()
    {
        var request = new PbsDatastoreRequest { Name = "backups", Source = PbsDatastoreSource.Directory, Path = "/srv/new" };

        Assert.Multiple(() =>
        {
            Assert.That(PbsConfigRules.DatastoreRefusal(request, _Datastores, []), Is.EqualTo(F(Messages.PbsConfig_DatastoreExists, "backups")));
            Assert.That(PbsConfigRules.DatastoreRefusal(request with { Name = "a b" }, _Datastores, []), Is.EqualTo(Messages.PbsConfig_Name));
        });
    }

    private static void DatastoreRefusal_WhenAnUnknownFilesystem_ShouldRefuse()
    {
        var request = new PbsDatastoreRequest { Name = "x", Source = PbsDatastoreSource.Disk, Disk = "sdc", Filesystem = "btrfs", Confirm = "sdc" };

        Assert.That(PbsConfigRules.DatastoreRefusal(request, _Datastores, [Free()]), Is.EqualTo(Messages.PbsConfig_Filesystem));
    }

    private static void DatastoreRefusal_WhenTheFolderOverlapsADatastore_ShouldRefuse()
    {
        var request = new PbsDatastoreRequest { Name = "x", Source = PbsDatastoreSource.Directory };

        Assert.Multiple(() =>
        {
            Assert.That(PbsConfigRules.DatastoreRefusal(request with { Path = "/srv/pbs/data/sous" }, _Datastores, []), Does.Contain("data"), "dans un datastore");
            Assert.That(PbsConfigRules.DatastoreRefusal(request with { Path = "/srv/pbs" }, _Datastores, []), Does.Contain("data"), "au-dessus d'un datastore");
            Assert.That(PbsConfigRules.DatastoreRefusal(request with { Path = "/srv/pbs/autre/" }, _Datastores, []), Is.Null);
        });
    }

    private static void PathRefusal_WhenRootRelativeOrSystem_ShouldRefuse()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PbsConfigRules.PathRefusal("/"), Is.EqualTo(Messages.PbsConfig_Path));
            Assert.That(PbsConfigRules.PathRefusal("mnt/x"), Is.EqualTo(Messages.PbsConfig_Path));
            Assert.That(PbsConfigRules.PathRefusal("/mnt/../etc"), Is.EqualTo(Messages.PbsConfig_Path));
            Assert.That(PbsConfigRules.PathRefusal("/etc/pbs"), Is.EqualTo(F(Messages.PbsConfig_PathSystem, "/etc/pbs")));
            Assert.That(PbsConfigRules.PathRefusal("/var"), Is.EqualTo(F(Messages.PbsConfig_PathSystem, "/var")));
            Assert.That(PbsConfigRules.PathRefusal("/mnt/backup"), Is.Null);
        });
    }

    private static void JobRefusal_WhenSyncRemovesVanishedWithoutTheJobName_ShouldRefuse()
    {
        var request = Sync() with { RemoveVanished = true };

        Assert.Multiple(() =>
        {
            Assert.That(PbsConfigRules.JobRefusal(request, _Stores, _Remotes, _Jobs), Is.EqualTo(F(Messages.PbsConfig_VanishedConfirm, "sync-lyon")));
            Assert.That(PbsConfigRules.JobRefusal(request with { Confirm = "sync-paris" }, _Stores, _Remotes, _Jobs), Is.Not.Null);
            Assert.That(PbsConfigRules.JobRefusal(request with { Confirm = " sync-lyon " }, _Stores, _Remotes, _Jobs), Is.Null);
            Assert.That(PbsConfigRules.JobRefusal(Sync(), _Stores, _Remotes, _Jobs), Is.Null, "case décochée : rien à retaper");
        });
    }

    private static void JobRefusal_WhenTheJobAlreadyRemovedVanished_ShouldNotAskAgain()
    {
        var request = Sync("s-offsite") with { Existing = true, Store = "archive", RemoveVanished = true };

        Assert.That(PbsConfigRules.JobRefusal(request, _Stores, _Remotes, _Jobs), Is.Null);
    }

    /// <summary>From another source, everything it does not have would be removed here.</summary>
    private static void JobRefusal_WhenASyncThatRemovesVanishedChangesItsSourceOrTarget_ShouldAskAgain()
    {
        var same = Sync("s-offsite") with { Existing = true, Store = "archive", RemoveVanished = true };

        Assert.Multiple(() =>
        {
            foreach (var request in new[]
                     {
                         same with { Remote = "other" }, same with { RemoteStore = "main" }, same with { RemoteNs = "paris" }, same with { Store = "backups" },
                         same with { Ns = "paris" }, same with { MaxDepth = 1 }
                     })
            {
                Assert.That(PbsConfigRules.JobRefusal(request, _Stores, ["offsite", "other"], _Jobs), Is.EqualTo(F(Messages.PbsConfig_VanishedConfirm, "s-offsite")), request.ToString());
                Assert.That(PbsConfigRules.JobRefusal(request with { Confirm = "s-offsite" }, _Stores, ["offsite", "other"], _Jobs), Is.Null, request.ToString());
            }
        });
    }

    private static void JobRefusal_WhenRemoteStoreScheduleOrKeepIsWrong_ShouldRefuse()
    {
        var prune = new PbsJobRequest { Kind = PbsJobKind.Prune, Id = "p-new", Store = "backups", Schedule = "sun 03:00" };
        var verify = new PbsJobRequest { Kind = PbsJobKind.Verify, Id = "v-new", Store = "backups", Schedule = "sat 05:00", OutdatedAfter = 0 };

        Assert.Multiple(() =>
        {
            Assert.That(PbsConfigRules.JobRefusal(Sync() with { Remote = "lyon" }, _Stores, _Remotes, _Jobs), Is.EqualTo(F(Messages.PbsConfig_RemoteUnknown, "lyon")));
            // Empty remote, never "Remote inconnu de ce PBS : . ".
            Assert.That(PbsConfigRules.JobRefusal(Sync() with { Remote = "" }, _Stores, _Remotes, _Jobs), Is.EqualTo(Messages.PbsConfig_RemoteMissing));
            Assert.That(PbsConfigRules.JobRefusal(Sync() with { Remote = "" }, _Stores, [], _Jobs), Is.EqualTo(Messages.PbsConfig_NoRemote));
            Assert.That(PbsConfigRules.JobRefusal(Sync() with { Store = "inconnu" }, _Stores, _Remotes, _Jobs), Is.EqualTo(F(Messages.PbsConfig_StoreUnknown, "inconnu")));
            Assert.That(PbsConfigRules.JobRefusal(Sync() with { Schedule = "" }, _Stores, _Remotes, _Jobs), Is.EqualTo(Messages.PbsConfig_Schedule));
            Assert.That(PbsConfigRules.JobRefusal(Sync() with { Schedule = "daily; rm -rf /" }, _Stores, _Remotes, _Jobs), Is.EqualTo(Messages.PbsConfig_Schedule));
            Assert.That(PbsConfigRules.JobRefusal(prune, _Stores, _Remotes, _Jobs), Is.EqualTo(Messages.PbsConfig_Keep), "aucune règle « garder »");
            Assert.That(PbsConfigRules.JobRefusal(prune with { KeepDaily = 7, KeepWeekly = 4 }, _Stores, _Remotes, _Jobs), Is.Null);
            Assert.That(PbsConfigRules.JobRefusal(verify, _Stores, _Remotes, _Jobs), Is.EqualTo(Messages.PbsConfig_OutdatedAfter));
            Assert.That(PbsConfigRules.JobRefusal(verify with { OutdatedAfter = 30 }, _Stores, _Remotes, _Jobs), Is.Null);
        });
    }

    private static void JobRefusal_WhenCreatingATakenIdOrEditingAMissingOne_ShouldRefuse()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PbsConfigRules.JobRefusal(Sync("s-offsite"), _Stores, _Remotes, _Jobs), Is.EqualTo(F(Messages.PbsConfig_JobExists, "s-offsite")));
            Assert.That(PbsConfigRules.JobRefusal(Sync() with { Existing = true }, _Stores, _Remotes, _Jobs),
                Is.EqualTo(F(Messages.PbsConfig_JobNotFound, "sync-lyon")));
            Assert.That(PbsConfigRules.JobRefusal(Sync("bad id"), _Stores, _Remotes, _Jobs), Is.EqualTo(Messages.PbsConfig_Name));
        });
    }

    private static void JobForm_WhenEditingAndAFieldIsEmptied_ShouldSendItInDelete()
    {
        var request = Sync("s-offsite") with { Existing = true, Store = "archive", RemoveVanished = true, Comment = "" };

        var form = PbsConfigRules.JobForm(request, _Jobs[0]);

        Assert.Multiple(() =>
        {
            Assert.That(form.Any(f => f.Key == "id"), Is.False, "l'identifiant est dans l'adresse");
            Assert.That(form.Where(f => f.Key == "delete").Select(f => f.Value), Is.EqualTo(new[] { "comment" }));
            Assert.That(form.First(f => f.Key == "remove-vanished").Value, Is.EqualTo("true"));
        });
    }

    private static void JobForm_WhenCreating_ShouldSendTheIdAndTheRateInMiB()
    {
        var form = PbsConfigRules.JobForm(Sync() with { RateIn = 50, RemoteNs = "clients/lima" }, null);

        Assert.Multiple(() =>
        {
            Assert.That(form.First(f => f.Key == "id").Value, Is.EqualTo("sync-lyon"));
            Assert.That(form.First(f => f.Key == "rate-in").Value, Is.EqualTo("50 MiB"));
            Assert.That(form.First(f => f.Key == "remote-ns").Value, Is.EqualTo("clients/lima"));
            Assert.That(form.Any(f => f.Key == "delete"), Is.False);
        });
    }

    private static void RateMib_ShouldReadPbsHumanBytes()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PbsConfigRules.RateMib("10 MiB"), Is.EqualTo(10));
            Assert.That(PbsConfigRules.RateMib("10MiB"), Is.EqualTo(10));
            Assert.That(PbsConfigRules.RateMib("1 GiB"), Is.EqualTo(1024));
            Assert.That(PbsConfigRules.RateMib("2097152"), Is.EqualTo(2));
            Assert.That(PbsConfigRules.RateMib("512KiB"), Is.EqualTo(1), "jamais 0 : ce serait « sans limite »");
            Assert.That(PbsConfigRules.RateMib("vite"), Is.Null);
        });
    }

    private static void RemoteRefusal_WhenNameAuthIdOrFingerprintIsWrong_ShouldRefuse()
    {
        var ok = new PbsRemoteRequest
        {
            Name = "pbs-lyon", Host = "10.9.1.40", Port = 8007, AuthId = "sync@pbs!wilco", Password = "secret",
            Fingerprint = string.Join(":", Enumerable.Repeat("4c", 32))
        };

        Assert.Multiple(() =>
        {
            Assert.That(PbsConfigRules.RemoteRefusal(ok, []), Is.Null);
            Assert.That(PbsConfigRules.RemoteRefusal(ok with { Name = "offsite" }, [new PbsRemoteDto { Name = "offsite", Host = "h" }]),
                Is.EqualTo(F(Messages.PbsConfig_RemoteExists, "offsite")));
            Assert.That(PbsConfigRules.RemoteRefusal(ok with { AuthId = "sync" }, []), Is.EqualTo(Messages.PbsConfig_AuthId));
            Assert.That(PbsConfigRules.RemoteRefusal(ok with { Password = "" }, []), Is.EqualTo(Messages.PbsConfig_Password));
            Assert.That(PbsConfigRules.RemoteRefusal(ok with { Fingerprint = "4c:9a" }, []), Is.EqualTo(Messages.PbsConfig_Fingerprint));
            Assert.That(PbsConfigRules.RemoteRefusal(ok with { Port = 0 }, []), Is.EqualTo(Messages.PbsConfig_Port));
        });
    }

    private static void RemoteForm_ShouldNeverHoldTheSecretInToString()
    {
        var request = new PbsRemoteRequest { Name = "pbs-lyon", Host = "10.9.1.40", AuthId = "sync@pbs", Password = "tres-secret" };

        Assert.Multiple(() =>
        {
            Assert.That(request.ToString(), Does.Not.Contain("tres-secret"));
            Assert.That(PbsConfigRules.RemoteForm(request).First(f => f.Key == "password").Value, Is.EqualTo("tres-secret"));
        });
    }

    private static void RemoteDeleteRefusal_WhenASyncJobUsesIt_ShouldNameTheJob()
    {
        PbsRemoteDto[] remotes = [new() { Name = "offsite", Host = "172.23.0.20" }];

        Assert.Multiple(() =>
        {
            Assert.That(PbsConfigRules.RemoteDeleteRefusal("offsite", remotes, _Jobs), Is.EqualTo(F(Messages.PbsConfig_RemoteInUse, "offsite", ObjectList.Block("s-offsite"))));
            Assert.That(PbsConfigRules.RemoteDeleteRefusal("offsite", remotes, []), Is.Null);
            Assert.That(PbsConfigRules.RemoteDeleteRefusal("lyon", remotes, []), Is.EqualTo(F(Messages.PbsConfig_RemoteNotFound, "lyon")));
        });
    }

    private static void NamespaceRefusal_WhenTakenParentMissingOrTooDeep_ShouldRefuse()
    {
        string[] existing = ["", "clients", "clients/delta", "a/b/c/d/e/f/g"];

        Assert.Multiple(() =>
        {
            Assert.That(PbsConfigRules.NamespaceRefusal(new PbsNamespaceRequest { Parent = "clients", Name = "lima" }, existing), Is.Null);
            Assert.That(PbsConfigRules.NamespaceRefusal(new PbsNamespaceRequest { Parent = "clients", Name = "delta" }, existing),
                Is.EqualTo(F(Messages.PbsConfig_NamespaceExists, "clients/delta")));
            Assert.That(PbsConfigRules.NamespaceRefusal(new PbsNamespaceRequest { Parent = "partis", Name = "x" }, existing),
                Is.EqualTo(F(Messages.PbsConfig_NamespaceParent, "partis")));
            Assert.That(PbsConfigRules.NamespaceRefusal(new PbsNamespaceRequest { Parent = "a/b/c/d/e/f/g", Name = "h" }, existing),
                Is.EqualTo(Messages.Pbs_Validation_Namespace), "8 niveaux");
            Assert.That(PbsConfigRules.NamespaceRefusal(new PbsNamespaceRequest { Name = "a/b" }, existing), Is.EqualTo(Messages.Pbs_Validation_Namespace));
        });
    }

    private static void DatastoreOn_WhenAPartitionOfTheDiskIsMounted_ShouldNameTheDatastore()
    {
        (string, string)[] mounts = [("/dev/sdb1", "/mnt/datastore/backups"), ("/dev/nvme0n1p1", "/srv/pbs/data")];

        Assert.Multiple(() =>
        {
            Assert.That(PbsConfigRules.DatastoreOn("/dev/sdb", mounts, _Datastores), Is.EqualTo("backups"));
            Assert.That(PbsConfigRules.DatastoreOn("/dev/nvme0n1", mounts, _Datastores), Is.EqualTo("data"));
            Assert.That(PbsConfigRules.DatastoreOn("/dev/sd", mounts, _Datastores), Is.Null, "sdb n'est pas une partition de « sd »");
            Assert.That(PbsConfigRules.DatastoreOn("/dev/sdc", mounts, _Datastores), Is.Null);
        });
    }

    // nvme0n10 and md10 are other disks than nvme0n1 and md1; a partition of a name ending in a digit takes "p" then digits.
    private static void DatastoreOn_WhenSiblingDeviceNumbers_ShouldNotMatch()
    {
        (string, string)[] mounts = [("/dev/nvme0n10", "/srv/pbs/data"), ("/dev/md10", "/mnt/datastore/backups"), ("/dev/nvme1n1p2", "/srv/pbs/data"),
            ("/dev/sdb12", "/mnt/datastore/backups")];

        Assert.Multiple(() =>
        {
            Assert.That(PbsConfigRules.DatastoreOn("/dev/nvme0n1", mounts, _Datastores), Is.Null, "nvme0n10 n'est pas une partition de nvme0n1");
            Assert.That(PbsConfigRules.DatastoreOn("/dev/md1", mounts, _Datastores), Is.Null, "md10 n'est pas une partition de md1");
            Assert.That(PbsConfigRules.DatastoreOn("/dev/nvme1n1", mounts, _Datastores), Is.EqualTo("data"), "p2 est une partition");
            Assert.That(PbsConfigRules.DatastoreOn("/dev/sdb", mounts, _Datastores), Is.EqualTo("backups"), "sdb12 est une partition de sdb");
            Assert.That(PbsConfigRules.DatastoreOn("/dev/nvme0n10", mounts, _Datastores), Is.EqualTo("data"), "le disque lui-même");
        });
    }

    private static void Mounts_WhenSimilarNvmeName_ShouldNotMatchWholeDisk()
    {
        (string, string)[] mounts = [("/dev/nvme0n10", "/srv/pbs/data")];

        Assert.That(PbsConfigRules.DatastoreOn("/dev/nvme0n1", mounts, _Datastores), Is.Null);
    }

    private static void Tree_WhenNamespaceHasDashSibling_ShouldNestUnderParent() =>
        Assert.That(PbsConfigRules.NamespaceTree(["client-old", "client/prod", "client", "a.b", "a/b"]),
            Is.EqualTo(new[] { "", "a/b", "a.b", "client", "client/prod", "client-old" }), "un parent est suivi de ses enfants, « - » et « . » ne s'intercalent pas");
}
