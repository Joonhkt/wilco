using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Bulk snapshot of the inventory: suggested name, name validated like Proxmox, templates left out, RAM of running QEMU VMs only.</summary>
[TestFixture]
public sealed class BulkSnapshotRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("NameError_WhenNameTyped_ShouldFollowProxmoxRules", NameError_WhenNameTyped_ShouldFollowProxmoxRules),
            ("NameError_WhenTheVmAlreadyHasThatSnapshot_ShouldNameItInTheMessage", NameError_WhenTheVmAlreadyHasThatSnapshot_ShouldNameItInTheMessage),
            ("DefaultName_WhenOpened_ShouldBeSnapDateAndTime", DefaultName_WhenOpened_ShouldBeSnapDateAndTime),
            ("Eligible_WhenTemplatesTicked_ShouldLeaveThemOut", Eligible_WhenTemplatesTicked_ShouldLeaveThemOut),
            ("""RamApplies_WhenGuestGiven_ShouldOnlyBeARunningQemuVm (GuestType.Qemu, "running", true)""", () => RamApplies_WhenGuestGiven_ShouldOnlyBeARunningQemuVm(GuestType.Qemu, "running", true)),
            ("""RamApplies_WhenGuestGiven_ShouldOnlyBeARunningQemuVm (GuestType.Qemu, "stopped", false)""", () => RamApplies_WhenGuestGiven_ShouldOnlyBeARunningQemuVm(GuestType.Qemu, "stopped", false)),
            ("""RamApplies_WhenGuestGiven_ShouldOnlyBeARunningQemuVm (GuestType.Lxc, "running", false)""", () => RamApplies_WhenGuestGiven_ShouldOnlyBeARunningQemuVm(GuestType.Lxc, "running", false)));

        void NameError_WhenNameTyped_ShouldFollowProxmoxRules()
        {
            var fautes = new List<string>();
            foreach (var (name, valid) in NameError_WhenNameTyped_ShouldFollowProxmoxRulesCases)
            {
                try { Check(name, valid); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({name}, {valid}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? name, bool valid)
            {
                Assert.That(BulkSnapshotRules.NameError(name) is null, Is.EqualTo(valid));
            }
        }

        void NameError_WhenTheVmAlreadyHasThatSnapshot_ShouldNameItInTheMessage()
        {
            Assert.Multiple(() =>
            {
                Assert.That(BulkSnapshotRules.NameError("avant-maj", ["avant-maj", "autre"]), Does.Contain("« avant-maj »").And.Not.Contain("{0}"));
                Assert.That(BulkSnapshotRules.NameError("nouveau", ["avant-maj"]), Is.Null);
                Assert.That(BulkSnapshotRules.NameError("1abc", ["1abc"]), Is.EqualTo(BulkSnapshotRules.NameError("1abc")), "règles de Proxmox d'abord");
            });
        }

        void DefaultName_WhenOpened_ShouldBeSnapDateAndTime()
        {
            var name = BulkSnapshotRules.DefaultName(new DateTimeOffset(2026, 10, 22, 9, 5, 0, TimeSpan.FromHours(2)));

            Assert.Multiple(() =>
            {
                Assert.That(name, Is.EqualTo("snap-20261022-0905"));
                Assert.That(BulkSnapshotRules.NameError(name), Is.Null, "le nom proposé passe la validation de Proxmox");
            });
        }

        void Eligible_WhenTemplatesTicked_ShouldLeaveThemOut()
        {
            GuestSummary[] guests = [Guest(101, GuestType.Qemu, "running"), Guest(102, GuestType.Qemu, "stopped", template: true), Guest(103, GuestType.Lxc, "running")];

            Assert.That(BulkSnapshotRules.Eligible(guests).Select(g => g.VmId), Is.EqualTo(new[] { 101, 103 }));
        }

        void RamApplies_WhenGuestGiven_ShouldOnlyBeARunningQemuVm(GuestType type, string status, bool expected) =>
            Assert.That(BulkSnapshotRules.RamApplies(Guest(100, type, status)), Is.EqualTo(expected));
    }

    private static readonly (string? name, bool valid)[] NameError_WhenNameTyped_ShouldFollowProxmoxRulesCases =
    [
        ("avant-maj", true),
        ("  snap_1  ", true),
        ("1-snap", false),
        ("a", false),
        ("current", false),
        ("avec espace", false),
        ("", false),
        (null, false),
    ];

    private static GuestSummary Guest(int vmId, GuestType type, string status, bool template = false) => new()
    {
        DatacenterId = "dc", DatacenterName = "Paris", VmId = vmId, Type = type, Status = status, Name = $"vm{vmId}", Node = "pve1", IsTemplate = template
    };
}
