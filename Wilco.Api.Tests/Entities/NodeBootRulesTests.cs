using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Boot and kernels of a node: reading of "boot-facts", place of a kernel, kernels to prune, UEFI defects (pure core).</summary>
[TestFixture]
public sealed class NodeBootRulesTests
{
    /// <summary>Grub, /boot on the root, EFI partition mounted on /boot/efi (without proxmox-boot-tool).</summary>
    private const string Grub = """
        running=6.8.12-9-pve
        efi=1
        boot-free=30000000
        boot-total=98000000
        boot-own=0
        kernel=proxmox-kernel-6.8.12-4-pve-signed
        kernel=proxmox-kernel-6.8.12-9-pve-signed
        kernel=proxmox-kernel-6.8.12-10-pve-signed
        kernel=proxmox-kernel-6.5.13-6-pve-signed
        kernel-size=98000
        pbt=0
        esp=/dev/sda2 uuid=1A2B-3C4D total=524288 free=500000 mounted=/boot/efi tracked=0
        efibootmgr-begin
        BootCurrent: 0003
        Timeout: 1 seconds
        BootOrder: 0003,0001
        Boot0001* UEFI OS
        Boot0003* proxmox
        efibootmgr-end
        boot-facts-end
        """;

    /// <summary>proxmox-boot-tool, two EFI partitions tracked (ZFS mirror), one almost full, the other with unknown space.</summary>
    private const string TwoTracked = """
        running=6.14.8-2-pve
        efi=1
        boot-free=40000000
        boot-total=90000000
        boot-own=0
        kernel=proxmox-kernel-6.14.8-2-pve-signed
        kernel=proxmox-kernel-6.14.5-1-pve-signed
        kernel-size=95000
        pbt=1
        esp=/dev/nvme0n1p2 uuid=AAAA-0001 total=1046528 free=60000 mounted=- tracked=1
        esp=/dev/nvme1n1p2 uuid=AAAA-0002 total=1046528 free=? mounted=- tracked=1
        boot-facts-end
        """;

    /// <summary>Case of PO's pve8to9 bug: two EFI partitions, only one tracked; current entry outside the UEFI order.</summary>
    private const string OneOfTwo = """
        running=6.14.8-2-pve
        efi=1
        boot-free=40000000
        boot-total=90000000
        boot-own=0
        kernel=proxmox-kernel-6.14.8-2-pve-signed
        kernel-size=95000
        pbt=1
        esp=/dev/nvme0n1p2 uuid=AAAA-0001 total=1046528 free=700000 mounted=- tracked=1
        esp=/dev/nvme1n1p2 uuid=AAAA-0002 total=1046528 free=700000 mounted=- tracked=0
        efibootmgr-begin
        BootCurrent: 0004
        BootOrder: 0001,0002
        efibootmgr-end
        boot-facts-end
        """;

    [Test]
    public void Rules_WhenBootFactsAreRead_ShouldFindRoomKernelsToPurgeAndEspProblems()
    {
        var grub = NodeBootRules.Parse("pve1", Grub)!;
        var mirror = NodeBootRules.Parse("pve2", TwoTracked)!;
        var half = NodeBootRules.Parse("pve3", OneOfTwo)!;
        Scenarios.Run(
            ("sortie coupée (sans boot-facts-end) : rien", () =>
            {
                Assert.That(NodeBootRules.Parse("pve1", Grub.Replace("boot-facts-end", "", StringComparison.Ordinal)), Is.Null);
                Assert.That(NodeBootRules.Parse("pve1", null), Is.Null);
                Assert.That(NodeBootRules.Parse("pve1", Grub.Replace("running=6.8.12-9-pve", "running=?", StringComparison.Ordinal)), Is.Null,
                    "noyau en cours illisible : la purge le listerait");
            }),
            ("partitions EFI des disques de VM (zvol, rbd, nbd, loop) : pas celles du nœud", () =>
            {
                var guests = Grub.Replace("efibootmgr-begin", """
                    esp=/dev/zd16p1 uuid=5E6F-0001 total=102400 free=? mounted=- tracked=0
                    esp=/dev/rbd0p1 uuid=5E6F-0002 total=102400 free=? mounted=- tracked=0
                    esp=/dev/nbd0p1 uuid=5E6F-0003 total=102400 free=? mounted=- tracked=0
                    esp=/dev/loop3p1 uuid=5E6F-0004 total=102400 free=? mounted=- tracked=0
                    efibootmgr-begin
                    """, StringComparison.Ordinal);
                var read = NodeBootRules.Parse("pve1", guests)!;
                Assert.That(read.Esps.Select(e => e.Device), Is.EqualTo(new[] { "/dev/sda2" }));
                Assert.That(NodeBootRules.EspProblems(read), Is.Empty);
            }),
            ("grub lu : /boot, noyaux, partition montée, efibootmgr", () =>
            {
                Assert.That((grub.Running, grub.Efi, grub.BootFreeKb, grub.ProxmoxBootTool, grub.Kernels.Count), Is.EqualTo(("6.8.12-9-pve", true, 30000000L, false, 4)));
                Assert.That(grub.Esps.Single(), Is.EqualTo(new NodeEsp("/dev/sda2", "1A2B-3C4D", 524288, 500000, "/boot/efi", false)));
                Assert.That(grub.Efibootmgr, Has.Count.EqualTo(5));
            }),
            ("grub : seul /boot reçoit les noyaux, la partition EFI montée n'est pas une cible", () =>
                Assert.That(NodeBootRules.KernelTargets(grub), Is.EqualTo(new[] { new NodeBootTarget("/boot", 30000000) }))),
            ("place demandée : le minimum, ou la taille d'un noyau + 20 %", () =>
            {
                Assert.That(NodeBootRules.NeededKb(grub, 150), Is.EqualTo(150 * 1024));
                Assert.That(NodeBootRules.NeededKb(grub with { KernelSizeKb = 200000 }, 150), Is.EqualTo(240000));
            }),
            ("proxmox-boot-tool : la partition suivie trop petite est courte (critique), la place inconnue jamais", () =>
            {
                Assert.That(NodeBootRules.Short(mirror, 150).Select(t => t.Name), Is.EqualTo(new[] { "/dev/nvme0n1p2" }));
                Assert.That(NodeBootRules.IsCritical(mirror, 150), Is.True, "60 000 Ko < la moitié de 153 600 Ko");
                Assert.That(NodeBootRules.Short(grub, 150), Is.Empty);
            }),
            ("purge : jamais celui en cours ni le plus récent (6.8.12-10 après 6.8.12-9)", () =>
            {
                Assert.That(NodeBootRules.Purgeable(grub), Is.EqualTo(new[] { "proxmox-kernel-6.5.13-6-pve-signed", "proxmox-kernel-6.8.12-4-pve-signed" }));
                Assert.That(NodeBootRules.Newest(grub), Is.EqualTo("6.8.12-10-pve"));
                Assert.That(NodeBootRules.TooMany(grub, 3), Is.True);
                Assert.That(NodeBootRules.Purgeable(mirror), Is.EqualTo(new[] { "proxmox-kernel-6.14.5-1-pve-signed" }), "en cours = le plus récent");
                Assert.That(NodeBootRules.Purgeable(half), Is.Empty, "un seul noyau");
                var pinned = NodeBootRules.Parse("pve1", Grub.Replace("kernel-size=98000", "kernel-size=98000\npin=6.5.13-6-pve", StringComparison.Ordinal))!;
                Assert.That(NodeBootRules.Purgeable(pinned), Is.EqualTo(new[] { "proxmox-kernel-6.8.12-4-pve-signed" }), "épinglé par proxmox-boot-tool : gardé");
                var unread = NodeBootRules.Parse("pve1", Grub.Replace("kernel-size=98000", "kernel-size=98000\npin=?", StringComparison.Ordinal))!;
                Assert.That(NodeBootRules.Purgeable(unread), Is.Empty, "épingle illisible : la purge ne retire rien");
            }),
            ("défauts UEFI : partition non tenue à jour, entrée hors de l'ordre ; grub sain ; inconnu = rien", () =>
            {
                Assert.That(NodeBootRules.EspProblems(half), Is.EqualTo(new[] { NodeBootProblem.EspNotMaintained, NodeBootProblem.EntryNotInOrder }));
                Assert.That(NodeBootRules.EspProblems(grub), Is.Empty);
                Assert.That(NodeBootRules.EspProblems(grub with { Esps = [grub.Esps[0] with { Mounted = null }] }), Is.EqualTo(new[] { NodeBootProblem.EspNotMounted }));
                Assert.That(NodeBootRules.EspProblems(grub with { Esps = [], Efibootmgr = [] }), Is.Empty);
                Assert.That(NodeBootRules.EspProblems(half with { Efi = false }), Is.Empty);
            }));
    }
}
