using System.Globalization;
using Entities.Models;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>
///     Enlarging the disk of a container: the plan targets `rootfs` or a `mpN` mount point,
///     refuses a host mount (no storage), and the fake Proxmox enlarges the line like Proxmox (`PUT /lxc/{id}/resize`, "resize" task).
/// </summary>
[TestFixture]
public sealed class ContainerDiskResizeTests
{
    private static readonly Dictionary<string, string> _Lxc = new()
    {
        ["hostname"] = "ct-web",
        ["cores"] = "2",
        ["memory"] = "1024",
        ["rootfs"] = "local-lvm:vm-200-disk-0,size=8G",
        ["mp0"] = "local-lvm:vm-200-disk-1,mp=/srv/data,backup=1,size=20G",
        ["mp1"] = "/mnt/hote,mp=/srv/hote",
        ["net0"] = "name=eth0,bridge=vmbr0,hwaddr=BC:24:11:00:00:10,ip=dhcp,type=veth"
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("PlanConfigChanges_WhenResizingTheContainerRootfs_ShouldPlanOnlyTheResize", PlanConfigChanges_WhenResizingTheContainerRootfs_ShouldPlanOnlyTheResize),
            ("PlanConfigChanges_WhenResizingAContainerMountPoint_ShouldPlanIt", PlanConfigChanges_WhenResizingAContainerMountPoint_ShouldPlanIt),
            ("PlanConfigChanges_WhenResizingAHostBindMount_ShouldRefuse", PlanConfigChanges_WhenResizingAHostBindMount_ShouldRefuse),
            ("PlanConfigChanges_WhenResizingAnUnknownContainerDisk_ShouldRefuse", PlanConfigChanges_WhenResizingAnUnknownContainerDisk_ShouldRefuse),
            ("FakeResize_WhenTheContainerRootfsGrows_ShouldUpdateTheSizeLikeProxmox", FakeResize_WhenTheContainerRootfsGrows_ShouldUpdateTheSizeLikeProxmox));

        void PlanConfigChanges_WhenResizingTheContainerRootfs_ShouldPlanOnlyTheResize()
        {
            var plan = GuestOperationsService.PlanConfigChanges(GuestType.Lxc, _Lxc,
                new GuestConfigUpdateRequest { DiskResizes = [new DiskResize { Disk = "rootfs", AddGb = 4 }] });

            Assert.Multiple(() =>
            {
                Assert.That(plan.Form, Is.Empty, "pas de PUT config pour un agrandissement");
                Assert.That(plan.Resizes.Single().Disk, Is.EqualTo("rootfs"));
                Assert.That(plan.Resizes.Single().AddGb, Is.EqualTo(4));
            });
        }

        void PlanConfigChanges_WhenResizingAContainerMountPoint_ShouldPlanIt()
        {
            var plan = GuestOperationsService.PlanConfigChanges(GuestType.Lxc, _Lxc,
                new GuestConfigUpdateRequest { DiskResizes = [new DiskResize { Disk = "mp0", AddGb = 10 }] });

            Assert.That(plan.Resizes.Select(r => r.Disk), Is.EqualTo(new[] { "mp0" }));
        }

        void PlanConfigChanges_WhenResizingAHostBindMount_ShouldRefuse() =>
            Assert.Throws<ApiException>(() => GuestOperationsService.PlanConfigChanges(GuestType.Lxc, _Lxc,
                new GuestConfigUpdateRequest { DiskResizes = [new DiskResize { Disk = "mp1", AddGb = 1 }] }));

        void PlanConfigChanges_WhenResizingAnUnknownContainerDisk_ShouldRefuse() =>
            Assert.Throws<ApiException>(() => GuestOperationsService.PlanConfigChanges(GuestType.Lxc, _Lxc,
                new GuestConfigUpdateRequest { DiskResizes = [new DiskResize { Disk = "scsi0", AddGb = 1 }] }));

        void FakeResize_WhenTheContainerRootfsGrows_ShouldUpdateTheSizeLikeProxmox()
        {
            var state = new FakePveState(new FakePveOptions { ClusterName = "pve-test", Seed = 1, NodeCount = 3, TaskDuration = TimeSpan.Zero });
            var ct = state.Resources().First(r => r.ContainsKey("vmid") && Equals(r["type"], "lxc"));
            var guest = state.Guest((string)ct["node"]!, "lxc", Convert.ToInt32(ct["vmid"], CultureInfo.InvariantCulture));
            guest.Config["rootfs"] = "local-lvm:vm-200-disk-0,size=8G";

            var upid = state.Resize(guest, "rootfs", "+4G");
            _ = state.Resources();

            Assert.Multiple(() =>
            {
                Assert.That(upid, Does.Contain(":resize:"), "tâche « resize » d'un conteneur, pas « qmresize »");
                Assert.That(guest.Config["rootfs"], Is.EqualTo("local-lvm:vm-200-disk-0,size=12G"));
                Assert.Throws<FakePveException>(() => state.Resize(guest, "rootfs", "4G"), "taille sans « + » refusée");
            });
        }
    }
}
