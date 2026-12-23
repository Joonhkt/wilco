using Entities.Localization;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class PendingConfigRulesTests
{
    private const int Max = 5;

    private static readonly PendingConfigItem[] _Read =
    [
        new("net1", "virtio=BC:24:11:03:00:02,bridge=vmbr1,tag=20", null, true),
        new("name", "acme-db-01", null, false),
        new("memory", "8192", "16384", false),
        new("cores", "2", "2", false),
        new("cpu", "host", "x86-64-v2-AES,flags=+aes", false)
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Lines_WhenMoreThanFiveChanges_ShouldShowFiveThenTheRest", Lines_WhenMoreThanFiveChanges_ShouldShowFiveThenTheRest),
            ("Changes_WhenTheAgentOptionChangedOnARunningVm_ShouldBePendingUntilTheRestart", Changes_WhenTheAgentOptionChangedOnARunningVm_ShouldBePendingUntilTheRestart),
            ("Overview_WhenSeveralVmsWait_ShouldNameTheVmOfEachChange", Overview_WhenSeveralVmsWait_ShouldNameTheVmOfEachChange),
            ("BeforeAndAfter_WhenKnownKeys_ShouldReadLikeTheSheet", BeforeAndAfter_WhenKnownKeys_ShouldReadLikeTheSheet),
            ("PendingAgent_WhenEnabledFromNothingOrNotChanged_ShouldSayOnOrNothing", PendingAgent_WhenEnabledFromNothingOrNotChanged_ShouldSayOnOrNothing),
            ("CurrentValues_WhenConfigAlreadyShowsThePendingValues_ShouldTakeTheCurrentValueOfTheChange", CurrentValues_WhenConfigAlreadyShowsThePendingValues_ShouldTakeTheCurrentValueOfTheChange),
            ("StatusValues_WhenRunningWithChanges_ShouldAddPendingConfig", StatusValues_WhenRunningWithChanges_ShouldAddPendingConfig),
            ("Summary_WhenChangesWait_ShouldListEachOneInReadableWords", Summary_WhenChangesWait_ShouldListEachOneInReadableWords),
            ("PendingValues_WhenCpuAndMemoryChange_ShouldGiveTheValuesAtRestart", PendingValues_WhenCpuAndMemoryChange_ShouldGiveTheValuesAtRestart),
            ("Summary_WhenEnglish_ShouldUseTheEnglishWords", Summary_WhenEnglish_ShouldUseTheEnglishWords),
            ("Changes_WhenRunning_ShouldKeepOnlyPendingOrDeletedKeysInTheCardOrder", Changes_WhenRunning_ShouldKeepOnlyPendingOrDeletedKeysInTheCardOrder),
            ("Changes_WhenStopped_ShouldBeEmpty", Changes_WhenStopped_ShouldBeEmpty),
            ("Line_WhenOnlyADiskOptionChanges_ShouldNameTheOptionNotTheSameVolumeTwice", Line_WhenOnlyADiskOptionChanges_ShouldNameTheOptionNotTheSameVolumeTwice),
            ("Line_WhenTheBootOrderChanges_ShouldReadAsOrderedDevices", Line_WhenTheBootOrderChanges_ShouldReadAsOrderedDevices),
            ("""Label_WhenKeyGiven_ShouldNameIt ("memory", "Mémoire")""", () => Label_WhenKeyGiven_ShouldNameIt("memory", "Mémoire")),
            ("""Label_WhenKeyGiven_ShouldNameIt ("cpu", "Type de CPU")""", () => Label_WhenKeyGiven_ShouldNameIt("cpu", "Type de CPU")),
            ("""Label_WhenKeyGiven_ShouldNameIt ("net1", "Carte net1")""", () => Label_WhenKeyGiven_ShouldNameIt("net1", "Carte net1")),
            ("""Label_WhenKeyGiven_ShouldNameIt ("scsi1", "Disque scsi1")""", () => Label_WhenKeyGiven_ShouldNameIt("scsi1", "Disque scsi1")),
            ("""Label_WhenKeyGiven_ShouldNameIt ("hookscript", "hookscript")""", () => Label_WhenKeyGiven_ShouldNameIt("hookscript", "hookscript")),
            ("""IsValidKey_WhenKeyGiven_ShouldAcceptOnlyAProxmoxKey ("memory", true)""", () => IsValidKey_WhenKeyGiven_ShouldAcceptOnlyAProxmoxKey("memory", true)),
            ("""IsValidKey_WhenKeyGiven_ShouldAcceptOnlyAProxmoxKey ("net1", true)""", () => IsValidKey_WhenKeyGiven_ShouldAcceptOnlyAProxmoxKey("net1", true)),
            ("""IsValidKey_WhenKeyGiven_ShouldAcceptOnlyAProxmoxKey ("Memory", false)""", () => IsValidKey_WhenKeyGiven_ShouldAcceptOnlyAProxmoxKey("Memory", false)),
            ("""IsValidKey_WhenKeyGiven_ShouldAcceptOnlyAProxmoxKey ("memory,cpu", false)""", () => IsValidKey_WhenKeyGiven_ShouldAcceptOnlyAProxmoxKey("memory,cpu", false)),
            ("""IsValidKey_WhenKeyGiven_ShouldAcceptOnlyAProxmoxKey ("", false)""", () => IsValidKey_WhenKeyGiven_ShouldAcceptOnlyAProxmoxKey("", false)));

        void Line_WhenOnlyADiskOptionChanges_ShouldNameTheOptionNotTheSameVolumeTwice()
        {
            var ssd = new PendingConfigItem("scsi0", "ceph-test:vm-108-disk-0,size=10G", "ceph-test:vm-108-disk-0,size=10G,ssd=1", false);
            var cache = new PendingConfigItem("scsi0", "ceph-test:vm-108-disk-0,size=10G", "ceph-test:vm-108-disk-0,cache=writeback,size=10G", false);
            var grown = new PendingConfigItem("scsi0", "ceph-test:vm-108-disk-0,size=10G", "ceph-test:vm-108-disk-0,size=20G,ssd=1", false);
            Assert.Multiple(() =>
            {
                Assert.That(PendingConfigRules.Line(ssd), Is.EqualTo("Disque scsi0 : pas SSD → SSD"));
                Assert.That(PendingConfigRules.Line(cache), Is.EqualTo("Disque scsi0 : cache par défaut → cache writeback"));
                Assert.That(PendingConfigRules.Line(grown), Is.EqualTo("Disque scsi0 : ceph-test · 10,0 Go · pas SSD → ceph-test · 20,0 Go · SSD"));
            });
        }

        void Line_WhenTheBootOrderChanges_ShouldReadAsOrderedDevices()
        {
            var boot = new PendingConfigItem("boot", "order=scsi0", "order=net0;scsi0", false);
            Assert.Multiple(() =>
            {
                Assert.That(PendingConfigRules.Label("boot"), Is.EqualTo("Ordre de démarrage"));
                Assert.That(PendingConfigRules.Line(boot), Is.EqualTo("Ordre de démarrage : scsi0 → net0, scsi0"));
                Assert.That(PendingConfigRules.Display("boot", "order="), Is.EqualTo("aucun"));
            });
        }

        void Lines_WhenMoreThanFiveChanges_ShouldShowFiveThenTheRest()
        {
            var changes = Enumerable.Range(0, 8).Select(i => new PendingConfigItem($"scsi{i}", $"local-lvm:d{i},size=8G", $"local-lvm:d{i},size=16G", false)).ToList();
            var lines = PendingConfigRules.Lines(changes, Max);

            Assert.Multiple(() =>
            {
                Assert.That(lines, Has.Count.EqualTo(Max + 1));
                Assert.That(lines[0], Is.EqualTo("Disque scsi0 : local-lvm · 8,0 Go → local-lvm · 16,0 Go"));
                Assert.That(lines[^1], Is.EqualTo("et 3 autres"));
                Assert.That(PendingConfigRules.Lines(changes.Take(6).ToList(), Max)[^1], Is.EqualTo("et 1 autre"));
                Assert.That(PendingConfigRules.Lines(changes.Take(5).ToList(), Max), Has.Count.EqualTo(5), "5 : tout est montré");
                Assert.That(PendingConfigRules.Lines(changes, 2), Is.EqualTo(new[] { lines[0], lines[1], "et 6 autres" }), "réglage à 2");
                Assert.That(PendingConfigRules.Lines(changes, 0), Has.Count.EqualTo(2), "réglage hors bornes : 1 au moins");
            });
        }

        void Changes_WhenTheAgentOptionChangedOnARunningVm_ShouldBePendingUntilTheRestart()
        {
            PendingConfigItem[] read = [new("agent", "1", "0", false), new("memory", "8192", null, false)];
            var changes = PendingConfigRules.Changes(read, running: true);
            var agent = changes.Single();

            Assert.Multiple(() =>
            {
                Assert.That(agent.Key, Is.EqualTo("agent"));
                Assert.That(PendingConfigRules.Label(agent.Key), Is.EqualTo("Agent QEMU"));
                Assert.That((PendingConfigRules.Before(agent), PendingConfigRules.After(agent)), Is.EqualTo(("activé", "désactivé")));
                Assert.That(PendingConfigRules.PendingAgent(changes), Is.False);
                Assert.That(PendingConfigRules.Summary(changes, Max), Does.EndWith(":\nAgent QEMU : désactivé"));
                Assert.That(PendingConfigRules.Changes(read, running: false), Is.Empty, "VM arrêtée : appliqué au démarrage");
            });
        }

        void Overview_WhenSeveralVmsWait_ShouldNameTheVmOfEachChange()
        {
            GuestSummary Vm(int id, string name, string status, IReadOnlyList<PendingConfigItem> changes) =>
                new() { DatacenterId = "dc", DatacenterName = "DC", VmId = id, Name = name, Status = status, PendingChanges = changes };
            GuestSummary[] guests =
            [
                Vm(101, "web01", "running", [new("memory", "1024", "2048", false)]), Vm(102, "db01", "running", [new("cores", "2", "4", false)]),
                Vm(103, "old", "stopped", [new("cores", "2", "4", false)]), Vm(104, "idle", "running", [])
            ];

            Assert.Multiple(() =>
            {
                Assert.That(PendingConfigRules.Overview(guests, Max), Is.EqualTo("web01 · Mémoire : 1,0 Go → 2,0 Go\ndb01 · Cœurs : 2 → 4"), "VM arrêtée : rien n'attend");
                Assert.That(PendingConfigRules.Overview([guests[3]], Max), Is.Empty);
            });
        }

        void BeforeAndAfter_WhenKnownKeys_ShouldReadLikeTheSheet()
        {
            var changes = PendingConfigRules.Changes(_Read, running: true);

            Assert.Multiple(() =>
            {
                Assert.That((PendingConfigRules.Before(changes[0]), PendingConfigRules.After(changes[0])), Is.EqualTo(("host", "x86-64-v2-AES")));
                Assert.That(PendingConfigRules.After(changes[1]), Is.EqualTo(DisplayFormat.Bytes(16384L * 1024 * 1024)));
                Assert.That((PendingConfigRules.Before(changes[2]), PendingConfigRules.After(changes[2])), Is.EqualTo(("vmbr1 · VLAN 20", "retirée")));
                Assert.That(PendingConfigRules.Before(new PendingConfigItem("scsi1", null, "ceph-vm:vm-5001-disk-1,size=20G", false)), Is.EqualTo("—"));
                Assert.That(PendingConfigRules.After(new PendingConfigItem("scsi1", null, "ceph-vm:vm-5001-disk-1,size=20G", false)), Is.EqualTo("ceph-vm · 20,0 Go"));
            });
        }

        void PendingAgent_WhenEnabledFromNothingOrNotChanged_ShouldSayOnOrNothing()
        {
            PendingConfigItem[] enabled = [new("agent", null, "enabled=1,fstrim_cloned_disks=1", false)];

            Assert.Multiple(() =>
            {
                Assert.That(PendingConfigRules.PendingAgent(enabled), Is.True);
                Assert.That(PendingConfigRules.Before(enabled[0]), Is.EqualTo("désactivé"), "option absente : désactivé");
                Assert.That(PendingConfigRules.PendingAgent([new("agent", "1", null, true)]), Is.False, "option retirée");
                Assert.That(PendingConfigRules.PendingAgent([]), Is.Null);
                Assert.That(PendingConfigRules.PendingAgent(null), Is.Null);
            });
        }

        void CurrentValues_WhenConfigAlreadyShowsThePendingValues_ShouldTakeTheCurrentValueOfTheChange()
        {
            // Proxmox reads /config with the pending values: RAM 1 → 2 GB gives memory=2048 in the config, 1024 in /pending (value).
            IReadOnlyList<PendingConfigItem> changes = [new("cores", "1", "2", false), new("memory", "1024", "2048", false)];

            Assert.Multiple(() =>
            {
                Assert.That(PendingConfigRules.CurrentMemoryMb(changes, 2048), Is.EqualTo(1024));
                Assert.That(PendingConfigRules.CurrentVcpus(changes, 1, 2), Is.EqualTo(1));
                Assert.That(PendingConfigRules.CurrentMemoryMb([], 2048), Is.EqualTo(2048));
                Assert.That(PendingConfigRules.CurrentMemoryMb([new("memory", null, "2048", false)], 2048), Is.EqualTo(2048));
            });
        }

        void StatusValues_WhenRunningWithChanges_ShouldAddPendingConfig()
        {
            var running = new GuestSummary { DatacenterId = "dc", DatacenterName = "DC", VmId = 1, Status = "running", PendingChanges = [new("memory", "1024", "2048", false), new("cores", "2", "4", false)] };
            var stopped = running with { Status = "stopped" };

            Assert.Multiple(() =>
            {
                Assert.That(InventoryFigures.StatusValues(running), Is.EqualTo(new[] { "running", InventoryFigures.PendingConfig }));
                Assert.That(InventoryFigures.StatusValues(stopped), Is.EqualTo(new[] { "stopped" }));
                Assert.That(InventoryFigures.Count([running, stopped], _ => null).PendingConfig, Is.EqualTo(1));
            });
        }

        // <summary>"pending config" tooltip: each change in plain words, old value → new, like the Reboot window.</summary>
        void Summary_WhenChangesWait_ShouldListEachOneInReadableWords()
        {
            PendingConfigItem[] changes =
            [
                new("memory", "1024", "2048", false), new("cores", "2", "4", false), new("agent", null, "1", false),
                new("scsi1", null, "local-lvm:vm-101-disk-1,size=32G", false), new("net1", "virtio=BC:24:11:03:00:02,bridge=vmbr1", null, true)
            ];

            Assert.That(PendingConfigRules.Summary(changes, Max), Is.EqualTo(
                "5 changements de config en attente, pour le prochain redémarrage :\nMémoire : 1,0 Go → 2,0 Go\nCœurs : 2 → 4\nAgent QEMU : activé\n"
                + "Disque scsi1 : ajouté (local-lvm · 32,0 Go)\nCarte net1 : retirée"));
        }

        void PendingValues_WhenCpuAndMemoryChange_ShouldGiveTheValuesAtRestart()
        {
            IReadOnlyList<PendingConfigItem> changes = [new("cores", "2", "4", false), new("memory", "4096", "current=8192", false)];

            Assert.Multiple(() =>
            {
                Assert.That(PendingConfigRules.PendingVcpus(changes, 2, 2), Is.EqualTo(8));
                Assert.That(PendingConfigRules.PendingMemoryMb(changes), Is.EqualTo(8192));
                Assert.That(PendingConfigRules.PendingVcpus([], 1, 2), Is.Null);
            });
        }

        void Summary_WhenEnglish_ShouldUseTheEnglishWords()
        {
            PendingConfigItem[] changes = [new("memory", "1024", "2048", false), new("agent", "1", null, true)];

            Assert.That(LanguageScope.Render(Languages.English, () => PendingConfigRules.Summary(changes, Max)), Is.EqualTo(
                "2 pending config changes, for the next restart:\nMemory: 1.0 GB → 2.0 GB\nQEMU agent: disabled"));
        }

        void Changes_WhenRunning_ShouldKeepOnlyPendingOrDeletedKeysInTheCardOrder() =>
            Assert.That(PendingConfigRules.Changes(_Read, running: true).Select(c => c.Key), Is.EqualTo(new[] { "cpu", "memory", "net1" }));

        void Changes_WhenStopped_ShouldBeEmpty() =>
            Assert.That(PendingConfigRules.Changes(_Read, running: false), Is.Empty);

        void Label_WhenKeyGiven_ShouldNameIt(string key, string expected) =>
            Assert.That(PendingConfigRules.Label(key), Is.EqualTo(expected));

        void IsValidKey_WhenKeyGiven_ShouldAcceptOnlyAProxmoxKey(string key, bool expected) =>
            Assert.That(PendingConfigRules.IsValidKey(key), Is.EqualTo(expected));
    }
}
