using Entities.Models;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>Fleecing of a scheduled backup: hosts concerned, common storages, reading of "dirs", folder to create.</summary>
[TestFixture]
public sealed class FleecingRulesTests
{
    private static readonly string[] _Nodes = ["pve1", "pve2", "pve3"];

    private static GuestSummary Guest(int vmId, string node, string? pool = null) =>
        new() { DatacenterId = "dc", DatacenterName = "DC", VmId = vmId, Node = node, Pool = pool };

    private static readonly GuestSummary[] _Guests = [Guest(101, "pve1", "dev"), Guest(102, "pve2", "dev"), Guest(103, "pve3"), Guest(104, "pve2", "dev")];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("FleecingFolder_WhenPathOrNodesAreWrong_ShouldBeRefused", FleecingFolder_WhenPathOrNodesAreWrong_ShouldBeRefused),
            ("Choices_WhenStorageMissesAHost_ShouldOfferOnlyCommonOnesLocalFirst", Choices_WhenStorageMissesAHost_ShouldOfferOnlyCommonOnesLocalFirst),
            ("Parse_WhenFolderExists_ShouldReadFreeSpaceDiskAndSubfoldersWithoutKernelOnes", Parse_WhenFolderExists_ShouldReadFreeSpaceDiskAndSubfoldersWithoutKernelOnes),
            ("IsSystemPath_ShouldRefuseRootAndSystemFolders", IsSystemPath_ShouldRefuseRootAndSystemFolders),
            ("SameFolder_WhenStorageIsAlreadyDeclared_ShouldReuseOnlyAnIdenticalDirectory", SameFolder_WhenStorageIsAlreadyDeclared_ShouldReuseOnlyAnIdenticalDirectory),
            ("Paths_ShouldWalkTheTree", Paths_ShouldWalkTheTree),
            ("State_ShouldPutErrorsNetworkAndLowSpaceBeforeExistence", State_ShouldPutErrorsNetworkAndLowSpaceBeforeExistence),
            ("Hosts_WhenSelectionChanges_ShouldListTheNodesOfTheBackedUpVms", Hosts_WhenSelectionChanges_ShouldListTheNodesOfTheBackedUpVms),
            ("Form_ShouldCreateADirStorageForImagesLimitedToTheHosts", Form_ShouldCreateADirStorageForImagesLimitedToTheHosts),
            ("FreeStorageName_WhenFleecingIsTaken_ShouldNumberIt", FreeStorageName_WhenFleecingIsTaken_ShouldNumberIt));

        void FleecingFolder_WhenPathOrNodesAreWrong_ShouldBeRefused()
        {
            var valid = new FleecingFolderRequest { Storage = "fleecing", Path = "/var/lib/vz/fleecing", Nodes = ["pve1", "pve2"] };
            var job = new BackupJobRequest { Id = "nuit", Schedule = "21:00", Storage = "pbs", FleecingStorage = "fleecing", NewFleecingFolder = valid };

            Assert.Multiple(() =>
            {
                Assert.That(ProxmoxValidator.FleecingFolder(valid), Is.Null);
                Assert.That(ProxmoxValidator.FleecingFolder(valid with { Path = "var/lib" }), Is.Not.Null, "chemin relatif");
                Assert.That(ProxmoxValidator.FleecingFolder(valid with { Path = "/var/../etc" }), Is.Not.Null, "remontée");
                Assert.That(ProxmoxValidator.FleecingFolder(valid with { Path = "/var/lib/vz; rm" }), Is.Not.Null, "caractère refusé");
                Assert.That(ProxmoxValidator.FleecingFolder(valid with { Path = "/etc/pve/x" }), Is.Not.Null, "dossier du système");
                Assert.That(ProxmoxValidator.FleecingFolder(valid with { Nodes = [] }), Is.Not.Null, "aucun hôte");
                Assert.That(ProxmoxValidator.FleecingFolder(valid with { Nodes = null! }), Is.Not.Null, "« nodes »: null dans le JSON");
                Assert.That(ProxmoxValidator.BackupJob(job with { VmIds = null! }, true), Is.Not.Null, "« vmIds »: null dans le JSON");
                Assert.That(ProxmoxValidator.BackupJob(job with { Excluded = null! }, true), Is.Not.Null, "« excluded »: null dans le JSON");
                Assert.That(ProxmoxValidator.FleecingFolder(valid with { Nodes = ["pve1", "pve1"] }), Is.Not.Null, "hôte en double");
                Assert.That(ProxmoxValidator.FleecingFolder(valid with { Storage = "a b" }), Is.Not.Null, "nom de stockage");
                Assert.That(ProxmoxValidator.BackupJob(job, true), Is.Null);
                Assert.That(ProxmoxValidator.BackupJob(job with { FleecingStorage = "local-lvm" }, true), Is.Not.Null, "le fleecing va sur le stockage créé");
            });
        }

        void Choices_WhenStorageMissesAHost_ShouldOfferOnlyCommonOnesLocalFirst()
        {
            var storages = FleecingRules.Storages(
            [
                Storage("local-lvm", "pve1"), Storage("local-lvm", "pve2"), Storage("local-lvm", "pve3"),
                Storage("zfs-fast", "pve1"),
                Storage("ceph-dev", "pve1", shared: true), Storage("ceph-dev", "pve2", shared: true), Storage("ceph-dev", "pve3", shared: true),
                Storage("local", "pve1", content: "iso,backup"), Storage("off", "pve1", active: false)
            ]);

            var all = FleecingRules.Choices(storages, _Nodes);
            Assert.Multiple(() =>
            {
                Assert.That(storages.Select(s => s.Storage), Is.EqualTo(new[] { "ceph-dev", "local-lvm", "zfs-fast" }), "contenu images et actifs seulement");
                Assert.That(all.Select(s => s.Storage), Is.EqualTo(new[] { "local-lvm", "ceph-dev" }), "locaux d'abord, partagé ensuite");
                Assert.That(all[1].Shared, Is.True);
                Assert.That(FleecingRules.Choices(storages, ["pve1"]).Select(s => s.Storage), Is.EqualTo(new[] { "local-lvm", "zfs-fast", "ceph-dev" }));
                Assert.That(FleecingRules.Choices(storages, []).Count, Is.EqualTo(3), "pool vide : tous");
            });
        }

        void Parse_WhenFolderExists_ShouldReadFreeSpaceDiskAndSubfoldersWithoutKernelOnes()
        {
            const string output = "exists=1\nhere=ext4|442381631488|nvme\ndir=ext4|442381631488|nvme|dump\ndir=nfs4|8796093022208||cob-nas\n"
                                  + "dir=proc|0||proc\ndir=xfs|1000|hdd|data|x\ndir=ext4|5|ssd|bad name\n";

            var folder = FleecingRules.Parse("pve1", "/var/lib/vz", output, 500L << 30);

            Assert.Multiple(() =>
            {
                Assert.That((folder.Node, folder.Path, folder.Exists), Is.EqualTo(("pve1", "/var/lib/vz", true)));
                Assert.That(folder.FreeBytes, Is.EqualTo(442381631488));
                Assert.That(folder.Disk, Is.EqualTo(HostDisk.Nvme));
                Assert.That(folder.LowSpace, Is.True, "412 Gio sous un seuil de 500");
                Assert.That(folder.Folders.Select(f => (f.Name, f.Disk)),
                    Is.EqualTo(new[] { ("cob-nas", HostDisk.Network), ("dump", HostDisk.Nvme) }),
                    "proc caché ; un nom que le script refuserait (espace, « | ») écarté");
            });
        }

        void IsSystemPath_ShouldRefuseRootAndSystemFolders()
        {
            var fautes = new List<string>();
            foreach (var (path, expected) in IsSystemPath_ShouldRefuseRootAndSystemFoldersCases)
            {
                try { Check(path, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({path}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string path, bool expected)
            {
                Assert.That(FleecingRules.IsSystemPath(path), Is.EqualTo(expected));
            }
        }

        void SameFolder_WhenStorageIsAlreadyDeclared_ShouldReuseOnlyAnIdenticalDirectory()
        {
            var folder = new FleecingFolderRequest { Storage = "fleecing", Path = "/var/lib/vz/fleecing", Nodes = ["pve2", "pve1"] };

            Assert.Multiple(() =>
            {
                Assert.That(FleecingRules.SameFolder(folder, "dir", "/var/lib/vz/fleecing/", "pve1,pve2", "images"), Is.True);
                Assert.That(FleecingRules.SameFolder(folder, "dir", "/srv/fleecing", "pve1,pve2", "images"), Is.False, "autre chemin");
                Assert.That(FleecingRules.SameFolder(folder, "dir", "/var/lib/vz/fleecing", "pve1", "images"), Is.False, "autres nœuds");
                Assert.That(FleecingRules.SameFolder(folder, "nfs", "/var/lib/vz/fleecing", "pve1,pve2", "images"), Is.False, "autre type");
                Assert.That(FleecingRules.SameFolder(folder, "dir", "/var/lib/vz/fleecing", "pve1,pve2", "backup"), Is.False, "sans disques de VM");
                Assert.That(FleecingRules.SameFolder(folder, "dir", null, null, null), Is.False);
            });
        }

        void Paths_ShouldWalkTheTree()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FleecingRules.Join("/", "var"), Is.EqualTo("/var"));
                Assert.That(FleecingRules.Join("/var/lib", "vz"), Is.EqualTo("/var/lib/vz"));
                Assert.That(FleecingRules.Parent("/var/lib/vz"), Is.EqualTo("/var/lib"));
                Assert.That(FleecingRules.Parent("/var"), Is.EqualTo("/"));
                Assert.That(FleecingRules.Parent("/"), Is.EqualTo("/"));
                Assert.That(FleecingRules.Crumbs("/var/lib"), Is.EqualTo(new[] { ("/", "/"), ("var", "/var"), ("lib", "/var/lib") }));
            });
        }

        void State_ShouldPutErrorsNetworkAndLowSpaceBeforeExistence()
        {
            var ok = new HostFoldersDto { Exists = true, FreeBytes = 1, Disk = HostDisk.Ssd };
            Assert.Multiple(() =>
            {
                Assert.That(FleecingRules.State(ok), Is.EqualTo(FleecingHostState.Exists));
                Assert.That(FleecingRules.State(ok with { Exists = false }), Is.EqualTo(FleecingHostState.ToCreate));
                Assert.That(FleecingRules.State(ok with { LowSpace = true }), Is.EqualTo(FleecingHostState.LowSpace));
                Assert.That(FleecingRules.State(ok with { Disk = HostDisk.Network, LowSpace = true }), Is.EqualTo(FleecingHostState.Network));
                Assert.That(FleecingRules.State(ok with { Error = "clé absente" }), Is.EqualTo(FleecingHostState.Error));
            });
        }

        void Hosts_WhenSelectionChanges_ShouldListTheNodesOfTheBackedUpVms()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FleecingRules.Hosts(BackupSelection.All, [], null, null, _Guests, _Nodes), Is.EqualTo(_Nodes), "toutes : chaque nœud");
                Assert.That(FleecingRules.Hosts(BackupSelection.VmIds, [102, 104], null, null, _Guests, _Nodes), Is.EqualTo(new[] { "pve2" }));
                Assert.That(FleecingRules.Hosts(BackupSelection.Pool, [], "dev", null, _Guests, _Nodes), Is.EqualTo(new[] { "pve1", "pve2" }));
                Assert.That(FleecingRules.Hosts(BackupSelection.Pool, [], "", null, _Guests, _Nodes), Is.Empty, "pool non choisi");
                Assert.That(FleecingRules.Hosts(BackupSelection.All, [], null, "pve3", _Guests, _Nodes), Is.EqualTo(new[] { "pve3" }), "nœud imposé");
            });
        }

        void Form_ShouldCreateADirStorageForImagesLimitedToTheHosts()
        {
            var form = FleecingRules.Form(new FleecingFolderRequest { Storage = "fleecing", Path = "/var/lib/vz/fleecing/", Nodes = ["pve2", "pve1"] })
                .ToDictionary(p => p.Key, p => p.Value);

            Assert.That(form, Is.EqualTo(new Dictionary<string, string?>
            {
                ["storage"] = "fleecing", ["type"] = "dir", ["path"] = "/var/lib/vz/fleecing", ["content"] = "images", ["nodes"] = "pve1,pve2"
            }));
        }

        void FreeStorageName_WhenFleecingIsTaken_ShouldNumberIt()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FleecingRules.FreeStorageName(["local"]), Is.EqualTo("fleecing"));
                Assert.That(FleecingRules.FreeStorageName(["Fleecing", "fleecing2"]), Is.EqualTo("fleecing3"));
            });
        }
    }

    private static readonly (string path, bool expected)[] IsSystemPath_ShouldRefuseRootAndSystemFoldersCases =
    [
        ("/", true),
        ("/etc", true),
        ("/etc/pve", true),
        ("/usr/local", true),
        ("/var/lib/vz/fleecing", false),
        ("/etcetera", false),
        ("/srv/", false),
    ];

    private static StorageSummary Storage(string id, string node, bool shared = false, string content = "images,rootdir", bool active = true) =>
        new() { DatacenterId = "dc", Storage = id, Node = node, Shared = shared, Content = content, Active = active, Type = shared ? "rbd" : "lvmthin" };
}
