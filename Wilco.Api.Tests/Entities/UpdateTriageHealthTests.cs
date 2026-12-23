using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Pending updates reported by Health (UpdateTriage.HealthReason), rule of docs/sante.md.</summary>
[TestFixture]
public sealed class UpdateTriageHealthTests
{
    private static NodeUpdatesDto Node(params string[] packages) => new()
    {
        Node = "pve1", Online = true, Packages = [.. packages.Select(p => new PackageUpdateDto { Package = p })]
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("HealthReason_WhenTheNodeIsOfflineOrUnreadable_ShouldBeNone", HealthReason_WhenTheNodeIsOfflineOrUnreadable_ShouldBeNone),
            ("HealthReason_WhenPackagesStayBelowTheThreshold_ShouldBeNone", HealthReason_WhenPackagesStayBelowTheThreshold_ShouldBeNone),
            ("HealthReason_WhenThePackageCountReachesTheThreshold_ShouldBeMany", HealthReason_WhenThePackageCountReachesTheThreshold_ShouldBeMany),
            ("""HealthReason_WhenAProxmoxOrKernelPackageWaits_ShouldBeCoreBelowTheThreshold ("pve-manager")""", () => HealthReason_WhenAProxmoxOrKernelPackageWaits_ShouldBeCoreBelowTheThreshold("pve-manager")),
            ("""HealthReason_WhenAProxmoxOrKernelPackageWaits_ShouldBeCoreBelowTheThreshold ("proxmox-ve")""", () => HealthReason_WhenAProxmoxOrKernelPackageWaits_ShouldBeCoreBelowTheThreshold("proxmox-ve")),
            ("""HealthReason_WhenAProxmoxOrKernelPackageWaits_ShouldBeCoreBelowTheThreshold ("proxmox-kernel-6.14")""", () => HealthReason_WhenAProxmoxOrKernelPackageWaits_ShouldBeCoreBelowTheThreshold("proxmox-kernel-6.14")),
            ("""HealthReason_WhenAProxmoxOrKernelPackageWaits_ShouldBeCoreBelowTheThreshold ("pve-kernel-6.8")""", () => HealthReason_WhenAProxmoxOrKernelPackageWaits_ShouldBeCoreBelowTheThreshold("pve-kernel-6.8")),
            ("HealthReason_WhenOnlyANonCoreProxmoxPackageWaits_ShouldBeNone", HealthReason_WhenOnlyANonCoreProxmoxPackageWaits_ShouldBeNone));

        void HealthReason_WhenTheNodeIsOfflineOrUnreadable_ShouldBeNone()
        {
            Assert.Multiple(() =>
            {
                Assert.That(UpdateTriage.HealthReason(Node("pve-manager") with { Online = false }, 10), Is.EqualTo(UpdateHealthReason.None));
                Assert.That(UpdateTriage.HealthReason(Node("pve-manager") with { Error = "illisible" }, 10), Is.EqualTo(UpdateHealthReason.None));
            });
        }

        void HealthReason_WhenPackagesStayBelowTheThreshold_ShouldBeNone() =>
            Assert.That(UpdateTriage.HealthReason(Node("curl", "tzdata"), 10), Is.EqualTo(UpdateHealthReason.None));

        void HealthReason_WhenThePackageCountReachesTheThreshold_ShouldBeMany() =>
            Assert.That(UpdateTriage.HealthReason(Node(Enumerable.Range(0, 10).Select(i => $"pkg{i}").ToArray()), 10), Is.EqualTo(UpdateHealthReason.Many));

        void HealthReason_WhenAProxmoxOrKernelPackageWaits_ShouldBeCoreBelowTheThreshold(string package) =>
            Assert.That(UpdateTriage.HealthReason(Node("curl", package), 10), Is.EqualTo(UpdateHealthReason.Core));

        void HealthReason_WhenOnlyANonCoreProxmoxPackageWaits_ShouldBeNone() =>
            Assert.That(UpdateTriage.HealthReason(Node("proxmox-backup-client"), 10), Is.EqualTo(UpdateHealthReason.None));
    }
}
