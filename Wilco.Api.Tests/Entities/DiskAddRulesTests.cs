using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Add a disk": drive slot of the new disk, configuration value.</summary>
[TestFixture]
public sealed class DiskAddRulesTests
{
    private static GuestDisk Disk(string key, bool cdrom = false) => new() { Key = key, Storage = cdrom ? null : "ceph-vm", IsCdrom = cdrom };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Options_ShouldKeepOnlyWhatTheBusAccepts", Options_ShouldKeepOnlyWhatTheBusAccepts),
            ("NextKey_ShouldTakeTheFirstFreeNumberOnTheBusOfTheDataDisks", NextKey_ShouldTakeTheFirstFreeNumberOnTheBusOfTheDataDisks),
            ("Changes_ShouldNameWhatDiffersFromTheDefaults", Changes_ShouldNameWhatDiffersFromTheDefaults),
            ("Options_WhenBoxesAreUnchecked_ShouldLeaveThemOutButKeepTheSsd", Options_WhenBoxesAreUnchecked_ShouldLeaveThemOutButKeepTheSsd),
            ("Value_ShouldLetProxmoxCreateTheVolumeWithTheOptions", Value_ShouldLetProxmoxCreateTheVolumeWithTheOptions),
            ("NextKey_WhenTheBusIsFull_ShouldGiveNothing", NextKey_WhenTheBusIsFull_ShouldGiveNothing),
            ("""AcceptsIoThread_ShouldFollowTheBusAndController ("scsi1", "virtio-scsi-single", true)""", () => AcceptsIoThread_ShouldFollowTheBusAndController("scsi1", "virtio-scsi-single", true)),
            ("""AcceptsIoThread_ShouldFollowTheBusAndController ("scsi1", "lsi", false)""", () => AcceptsIoThread_ShouldFollowTheBusAndController("scsi1", "lsi", false)),
            ("""AcceptsIoThread_ShouldFollowTheBusAndController ("virtio1", null, true)""", () => AcceptsIoThread_ShouldFollowTheBusAndController("virtio1", null, true)),
            ("""AcceptsIoThread_ShouldFollowTheBusAndController ("sata1", null, false)""", () => AcceptsIoThread_ShouldFollowTheBusAndController("sata1", null, false)));

        void Options_ShouldKeepOnlyWhatTheBusAccepts()
        {
            var fautes = new List<string>();
            foreach (var (key, controller, expected) in Options_ShouldKeepOnlyWhatTheBusAcceptsCases)
            {
                try { Check(key, controller, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({key}, {controller}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string key, string? controller, string expected)
            {
                Assert.That(DiskAddRules.Options(key, controller, DiskOptions.Default(true)), Is.EqualTo(expected));
            }
        }

        void NextKey_ShouldTakeTheFirstFreeNumberOnTheBusOfTheDataDisks()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DiskAddRules.NextKey([Disk("scsi0"), Disk("ide2", cdrom: true)], ["scsi0", "ide2", "scsi1", "net0"]), Is.EqualTo("scsi2"),
                    "scsi1 pris (lecteur CD ajouté à chaud)");
                Assert.That(DiskAddRules.NextKey([Disk("virtio0")], ["virtio0"]), Is.EqualTo("virtio1"));
                Assert.That(DiskAddRules.NextKey([Disk("ide0")], ["ide0"]), Is.EqualTo("scsi0"), "IDE : le disque neuf part en SCSI");
                Assert.That(DiskAddRules.NextKey([], []), Is.EqualTo("scsi0"));
            });
        }

        void Changes_ShouldNameWhatDiffersFromTheDefaults()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DiskAddRules.Changes(DiskOptions.Default(true), defaultWriteBack: true), Is.Empty);
                Assert.That(DiskAddRules.Changes(new DiskOptions(false, false, true), defaultWriteBack: true), Is.EqualTo(new[] { "sans write back", "sans discard" }));
                Assert.That(DiskAddRules.Changes(new DiskOptions(true, true, true), defaultWriteBack: false), Is.EqualTo(new[] { "avec write back" }));
                Assert.That(DiskAddRules.Changes(new DiskOptions(true, true, false), defaultWriteBack: true, ioThreadAccepted: false), Is.Empty,
                    "case grisée : ne compte pas");
            });
        }

        void Options_WhenBoxesAreUnchecked_ShouldLeaveThemOutButKeepTheSsd()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DiskAddRules.Options("scsi0", "virtio-scsi-single", new DiskOptions(false, false, false)), Is.EqualTo(",ssd=1"));
                Assert.That(DiskAddRules.Options("virtio0", null, new DiskOptions(false, true, false)), Is.EqualTo(",discard=on"));
            });
        }

        void Value_ShouldLetProxmoxCreateTheVolumeWithTheOptions() =>
            Assert.That(DiskAddRules.Value("ceph-vm", 20, "scsi1", "virtio-scsi-single", DiskOptions.Default(true)),
                Is.EqualTo("ceph-vm:20,cache=writeback,discard=on,iothread=1,ssd=1"));

        void NextKey_WhenTheBusIsFull_ShouldGiveNothing() =>
            Assert.That(DiskAddRules.NextKey([Disk("sata0")], [.. Enumerable.Range(0, 6).Select(i => $"sata{i}")]), Is.Null);

        void AcceptsIoThread_ShouldFollowTheBusAndController(string key, string? controller, bool expected) =>
            Assert.That(DiskAddRules.AcceptsIoThread(key, controller), Is.EqualTo(expected));
    }

    private static readonly (string key, string? controller, string expected)[] Options_ShouldKeepOnlyWhatTheBusAcceptsCases =
    [
        ("scsi0", "virtio-scsi-single", ",cache=writeback,discard=on,iothread=1,ssd=1"),
        ("scsi0", "lsi", ",cache=writeback,discard=on,ssd=1"),
        ("scsi0", null, ",cache=writeback,discard=on,ssd=1"),
        ("virtio0", null, ",cache=writeback,discard=on,iothread=1"),
        ("sata0", "virtio-scsi-single", ",cache=writeback,discard=on,ssd=1"),
        ("ide0", null, ",cache=writeback,discard=on,ssd=1"),
    ];
}
