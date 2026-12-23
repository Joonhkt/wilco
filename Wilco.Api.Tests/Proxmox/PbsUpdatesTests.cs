using Entities.Models;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Updates of a PBS server (Reports › Updates): pending apt packages, new kernel, running version and kernel.</summary>
[TestFixture]
public sealed class PbsUpdatesTests
{
    private static readonly DatacenterRef _Server = new("pbs1", "PBS Paris", DatacenterProtection.Production);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("From_WhenPackagesAreRead_ShouldSortThemAndSpotTheNewKernel", From_WhenPackagesAreRead_ShouldSortThemAndSpotTheNewKernel),
            ("From_WhenPackagesCannotBeRead_ShouldGiveTheReasonAndNoPackage", From_WhenPackagesCannotBeRead_ShouldGiveTheReasonAndNoPackage),
            ("RunningKernel_ShouldPreferCurrentKernelReleaseThenKversion", RunningKernel_ShouldPreferCurrentKernelReleaseThenKversion),
            ("From_WhenNoPackageIsPending_ShouldGiveAnEmptyListWithoutError", From_WhenNoPackageIsPending_ShouldGiveAnEmptyListWithoutError));

        void From_WhenPackagesAreRead_ShouldSortThemAndSpotTheNewKernel()
        {
            var updates = PbsUpdates.From(_Server, "4.2.1",
            [
                new PveAptPackage { Package = "proxmox-kernel-6.14.11-2-pve-signed", Version = "6.14.11-2" },
                new PveAptPackage { Package = "proxmox-backup-server", OldVersion = "4.2.1-1", Version = "4.2.2-1", Title = "Proxmox Backup Server" },
                new PveAptPackage { Package = "" }
            ], null, "6.14.8-2-pve");

            Assert.Multiple(() =>
            {
                Assert.That(updates.Server, Is.EqualTo(_Server));
                Assert.That(updates.Version, Is.EqualTo("4.2.1"));
                Assert.That(updates.RunningKernel, Is.EqualTo("6.14.8-2-pve"));
                Assert.That(updates.Packages.Select(p => p.Package), Is.EqualTo(new[] { "proxmox-backup-server", "proxmox-kernel-6.14.11-2-pve-signed" }));
                Assert.That(updates.Packages[0].OldVersion, Is.EqualTo("4.2.1-1"));
                Assert.That(updates.KernelUpdatePending, Is.True);
                Assert.That(updates.Error, Is.Null);
            });
        }

        void From_WhenPackagesCannotBeRead_ShouldGiveTheReasonAndNoPackage()
        {
            var updates = PbsUpdates.From(_Server, " ", null, "permission check failed", null);

            Assert.Multiple(() =>
            {
                Assert.That(updates.Packages, Is.Empty);
                Assert.That(updates.KernelUpdatePending, Is.False);
                Assert.That(updates.Error, Is.EqualTo("permission check failed"));
                Assert.That(updates.Version, Is.Null);
                Assert.That(updates.RunningKernel, Is.Null);
            });
        }

        void RunningKernel_ShouldPreferCurrentKernelReleaseThenKversion()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PbsUpdates.RunningKernel(new PbsNodeStatus { CurrentKernel = new PbsKernel("6.14.8-2-pve"), Kversion = "Linux 6.1.0 #1" }),
                    Is.EqualTo("6.14.8-2-pve"));
                Assert.That(PbsUpdates.RunningKernel(new PbsNodeStatus { Kversion = "Linux 6.8.12-4-pve #1 SMP PREEMPT_DYNAMIC" }), Is.EqualTo("6.8.12-4-pve"));
                Assert.That(PbsUpdates.RunningKernel(new PbsNodeStatus()), Is.Null);
                Assert.That(PbsUpdates.RunningKernel(null), Is.Null);
            });
        }

        void From_WhenNoPackageIsPending_ShouldGiveAnEmptyListWithoutError()
        {
            var updates = PbsUpdates.From(_Server, "4.2.1", [], "ignorée", null);

            Assert.Multiple(() =>
            {
                Assert.That(updates.Packages, Is.Empty);
                Assert.That(updates.Error, Is.Null, "la liste a été lue : rien à signaler");
            });
        }
    }
}
