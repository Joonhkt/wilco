using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Package update bar on a VM page: fraction, "N of M" text, recognized task, cadence.</summary>
[TestFixture]
public sealed class PackageBarRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ShouldPush_WhenFirstOrOldEnoughAndChanged_ShouldBeTrue", ShouldPush_WhenFirstOrOldEnoughAndChanged_ShouldBeTrue),
            ("IsUpdateOf_WhenLocalAndSameVm_ShouldBeTrueAndFalseForAnotherVmOrAProxmoxTask", IsUpdateOf_WhenLocalAndSameVm_ShouldBeTrueAndFalseForAnotherVmOrAProxmoxTask),
            ("Fraction_WhenTheTotalIsKnown_ShouldBeTheDonePartClampedToOne (12, 34, 12d / 34)", () => Fraction_WhenTheTotalIsKnown_ShouldBeTheDonePartClampedToOne(12, 34, 12d / 34)),
            ("Fraction_WhenTheTotalIsKnown_ShouldBeTheDonePartClampedToOne (0, 10, 0d)", () => Fraction_WhenTheTotalIsKnown_ShouldBeTheDonePartClampedToOne(0, 10, 0d)),
            ("Fraction_WhenTheTotalIsKnown_ShouldBeTheDonePartClampedToOne (40, 34, 1d)", () => Fraction_WhenTheTotalIsKnown_ShouldBeTheDonePartClampedToOne(40, 34, 1d)),
            ("Fraction_WhenTheTotalIsNotAnnounced_ShouldBeUnknown (null, null)", () => Fraction_WhenTheTotalIsNotAnnounced_ShouldBeUnknown(null, null)),
            ("Fraction_WhenTheTotalIsNotAnnounced_ShouldBeUnknown (3, null)", () => Fraction_WhenTheTotalIsNotAnnounced_ShouldBeUnknown(3, null)),
            ("Fraction_WhenTheTotalIsNotAnnounced_ShouldBeUnknown (3, 0)", () => Fraction_WhenTheTotalIsNotAnnounced_ShouldBeUnknown(3, 0)),
            ("Fraction_WhenTheTotalIsNotAnnounced_ShouldBeUnknown (null, 10)", () => Fraction_WhenTheTotalIsNotAnnounced_ShouldBeUnknown(null, 10)),
            ("Count_WhenLinux_ShouldSayPackages", Count_WhenLinux_ShouldSayPackages),
            ("Count_WhenWindows_ShouldSayUpdates", Count_WhenWindows_ShouldSayUpdates),
            ("Count_WhenTheTotalIsNotAnnounced_ShouldBeNull", Count_WhenTheTotalIsNotAnnounced_ShouldBeNull));

        void ShouldPush_WhenFirstOrOldEnoughAndChanged_ShouldBeTrue()
        {
            var now = DateTimeOffset.UtcNow;
            var every = TimeSpan.FromSeconds(2);

            Assert.Multiple(() =>
            {
                Assert.That(PackageBarRules.ShouldPush(null, now, every, changed: true), Is.True, "le premier part tout de suite");
                Assert.That(PackageBarRules.ShouldPush(now.AddSeconds(-2), now, every, changed: true), Is.True);
                Assert.That(PackageBarRules.ShouldPush(now.AddSeconds(-1), now, every, changed: true), Is.False, "au plus un toutes les 2 s");
                Assert.That(PackageBarRules.ShouldPush(now.AddSeconds(-10), now, every, changed: false), Is.False, "rien de changé");
            });
        }

        void IsUpdateOf_WhenLocalAndSameVm_ShouldBeTrueAndFalseForAnotherVmOrAProxmoxTask()
        {
            var local = Make(TaskDto.LocalPrefix + "abc", "100");

            Assert.Multiple(() =>
            {
                Assert.That(PackageBarRules.IsUpdateOf(local, "dc1", 100), Is.True);
                Assert.That(PackageBarRules.IsUpdateOf(local, "dc1", 101), Is.False, "rien sur les autres VM");
                Assert.That(PackageBarRules.IsUpdateOf(local, "dc2", 100), Is.False, "ni sur un autre datacenter");
                Assert.That(PackageBarRules.IsUpdateOf(Make("UPID:pve1:0:0:0:qmstart:100:root@pam:", "100"), "dc1", 100), Is.False, "une tâche Proxmox n'est pas la mise à jour");
            });
        }

        void Fraction_WhenTheTotalIsKnown_ShouldBeTheDonePartClampedToOne(int done, int total, double expected) =>
            Assert.That(PackageBarRules.Fraction(done, total), Is.EqualTo(expected).Within(1e-9));

        void Fraction_WhenTheTotalIsNotAnnounced_ShouldBeUnknown(int? done, int? total) =>
            Assert.That(PackageBarRules.Fraction(done, total), Is.Null);

        void Count_WhenLinux_ShouldSayPackages() =>
            Assert.That(PackageBarRules.Count(12, 34, windows: false), Is.EqualTo("12 sur 34 paquets"));

        void Count_WhenWindows_ShouldSayUpdates() =>
            Assert.That(PackageBarRules.Count(12, 34, windows: true), Is.EqualTo("12 sur 34 mises à jour"));

        void Count_WhenTheTotalIsNotAnnounced_ShouldBeNull() =>
            Assert.That(PackageBarRules.Count(2, null, windows: false), Is.Null);
    }

    private static TaskDto Make(string upid, string target) => new()
    {
        Upid = upid, DatacenterId = "dc1", DatacenterName = "DC1", Node = "pve1", TargetId = target
    };
}
