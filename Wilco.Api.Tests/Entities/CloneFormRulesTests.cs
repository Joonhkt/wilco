using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     "Clone" with the rules of "New VM": Ceph or shared storage rather than a NAS, cloud-init IP of the source
///     recognized, IP of the clone among the free ones of the VNet, number derived from the IP.
/// </summary>
[TestFixture]
public sealed class CloneFormRulesTests
{
    private static readonly NewVmVnetDto _Vnet = new() { Name = "vnet25", Prefix = "172.21.3", Gateway = 1, FreeOctets = [41, 42, 60] };

    private static StorageSummary Storage(string name, string type, bool shared, long freeGb) =>
        new() { DatacenterId = "dc", Storage = name, Node = "pve1", Type = type, Shared = shared, Active = true, Total = 4000L << 30, Used = (4000L - freeGb) << 30 };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("VmIdCandidates_ShouldStartWithTheProposedIpThenTheOtherFreeOnesWithTheirVmId", VmIdCandidates_ShouldStartWithTheProposedIpThenTheOtherFreeOnesWithTheirVmId),
            ("WithFree_ShouldNeverProposeTheSourceIpAndTakeTheFirstFreeOne", WithFree_ShouldNeverProposeTheSourceIpAndTakeTheFirstFreeOne),
            ("DefaultStorage_WhenCephHasNoRoomOrNoCeph_ShouldFallBackOnTheNasThenLocal", DefaultStorage_WhenCephHasNoRoomOrNoCeph_ShouldFallBackOnTheNasThenLocal),
            ("IpRefusal_WhenMissingOutOfRangeTakenOrFree_ShouldSaySo", IpRefusal_WhenMissingOutOfRangeTakenOrFree_ShouldSaySo),
            ("DhcpRefusal_WhenTheSourceHasNoFixedIp_ShouldRefuseTheDhcpClone", DhcpRefusal_WhenTheSourceHasNoFixedIp_ShouldRefuseTheDhcpClone),
            ("FreeOctet_WhenTheFieldIsEmptyTakenOrFree_ShouldProposeAnotherFreeOneInTheRange", FreeOctet_WhenTheFieldIsEmptyTakenOrFree_ShouldProposeAnotherFreeOneInTheRange),
            ("VmIdAfterIp_WhenTheIpIsTyped_ShouldGiveTheNumberTheVmReceives", VmIdAfterIp_WhenTheIpIsTyped_ShouldGiveTheNumberTheVmReceives),
            ("SourceNetwork_WhenTheFixedIpIsOutsideAnyVnet_ShouldGiveItsSlash24AndGateway", SourceNetwork_WhenTheFixedIpIsOutsideAnyVnet_ShouldGiveItsSlash24AndGateway),
            ("IpRefusal_WhenOutsideTheRange_ShouldGiveTheRangeEvenForAFreeIp", IpRefusal_WhenOutsideTheRange_ShouldGiveTheRangeEvenForAFreeIp),
            ("Blocker_WhenOnlyTheIpIsWrong_ShouldNameTheIpLast", Blocker_WhenOnlyTheIpIsWrong_ShouldNameTheIpLast),
            ("DefaultStorage_WhenCephAndANasWithMoreRoom_ShouldProposeCeph", DefaultStorage_WhenCephAndANasWithMoreRoom_ShouldProposeCeph),
            ("""CloudInitStaticIp_WhenFixedDhcpOrNoDrive_ShouldOnlyGiveAFixedAddress (true, "ip=172.21.3.40/24,gw=172.21.3.1", "172.21.3.40/24")""", () => CloudInitStaticIp_WhenFixedDhcpOrNoDrive_ShouldOnlyGiveAFixedAddress(true, "ip=172.21.3.40/24,gw=172.21.3.1", "172.21.3.40/24")),
            ("""CloudInitStaticIp_WhenFixedDhcpOrNoDrive_ShouldOnlyGiveAFixedAddress (true, "ip=dhcp", null)""", () => CloudInitStaticIp_WhenFixedDhcpOrNoDrive_ShouldOnlyGiveAFixedAddress(true, "ip=dhcp", null)),
            ("CloudInitStaticIp_WhenFixedDhcpOrNoDrive_ShouldOnlyGiveAFixedAddress (true, null, null)", () => CloudInitStaticIp_WhenFixedDhcpOrNoDrive_ShouldOnlyGiveAFixedAddress(true, null, null)),
            ("""CloudInitStaticIp_WhenFixedDhcpOrNoDrive_ShouldOnlyGiveAFixedAddress (false, "ip=172.21.3.40/24,gw=172.21.3.1", null)""", () => CloudInitStaticIp_WhenFixedDhcpOrNoDrive_ShouldOnlyGiveAFixedAddress(false, "ip=172.21.3.40/24,gw=172.21.3.1", null)),
            ("""StartRefusal_WhenTheCloneKeepsTheSourceFixedIp_ShouldRefuse ("172.21.3.40/24", false, "Le clone garde l'IP de la source (172.21.3.40) : il ne démarre pas d'office.")""", () => StartRefusal_WhenTheCloneKeepsTheSourceFixedIp_ShouldRefuse("172.21.3.40/24", false, "Le clone garde l'IP de la source (172.21.3.40) : il ne démarre pas d'office.")),
            ("""StartRefusal_WhenTheCloneKeepsTheSourceFixedIp_ShouldRefuse ("172.21.3.40/24", true, null)""", () => StartRefusal_WhenTheCloneKeepsTheSourceFixedIp_ShouldRefuse("172.21.3.40/24", true, null)),
            ("StartRefusal_WhenTheCloneKeepsTheSourceFixedIp_ShouldRefuse (null, false, null)", () => StartRefusal_WhenTheCloneKeepsTheSourceFixedIp_ShouldRefuse(null, false, null)),
            ("VmIdFor_WhenAnOctetIsChosen_ShouldFollowTheIpLikeNewVm", VmIdFor_WhenAnOctetIsChosen_ShouldFollowTheIpLikeNewVm),
            ("Blocker_WhenTheNumberWaitsForTheIp_ShouldAskForTheIp", Blocker_WhenTheNumberWaitsForTheIp_ShouldAskForTheIp),
            ("StorageMissing_WhenTheSourceStorageIsNotAllowed_ShouldAskForAStorage", StorageMissing_WhenTheSourceStorageIsNotAllowed_ShouldAskForAStorage));

        void VmIdCandidates_ShouldStartWithTheProposedIpThenTheOtherFreeOnesWithTheirVmId()
        {
            var vnet = _Vnet with { SuggestedOctet = 42, SuggestedVmId = 213042 };

            Assert.That(CloneFormRules.VmIdCandidates(vnet), Is.EqualTo(new[] { (42, 213042), (41, 213041), (60, 213060) }));
            Assert.That(CloneFormRules.VmIdCandidates(vnet, 2), Has.Count.EqualTo(2));
            Assert.That(CloneFormRules.VmIdCandidates(_Vnet)[0], Is.EqualTo((41, 213041)), "sans proposition : l'ordre des IP libres");
        }

        void WithFree_ShouldNeverProposeTheSourceIpAndTakeTheFirstFreeOne()
        {
            var network = CloneFormRules.SourceNetwork("vmbr0", "172.21.9.213/24", "172.21.9.1")!;

            var free = CloneFormRules.WithFree(network, [213, 214, 220], "172.21.9.213/24");
            var none = CloneFormRules.WithFree(network, [213], "172.21.9.213/24");
            // VNet whose last reading does not yet know the source's IP: it appears there as "free", and would be the suggested one.
            var stale = CloneFormRules.WithFree(_Vnet with { SuggestedOctet = 41, SuggestedVmId = 213041 }, _Vnet.FreeOctets, "172.21.3.41/24");

            Assert.Multiple(() =>
            {
                Assert.That(free.FreeOctets, Is.EqualTo(new[] { 214, 220 }));
                Assert.That((free.SuggestedOctet, free.SuggestedVmId), Is.EqualTo(((int?)214, (int?)219214)));
                Assert.That(none.SuggestedOctet, Is.Null, "aucune libre : à saisir");
                Assert.That(stale.FreeOctets, Is.EqualTo(new[] { 42, 60 }), "VNet : jamais l'IP de la source non plus");
                Assert.That((stale.SuggestedOctet, stale.SuggestedVmId), Is.EqualTo(((int?)42, (int?)213042)), "la suivante proposée, et son n°");
                Assert.That(CloneFormRules.SourceOctet(_Vnet, "172.21.9.213/24"), Is.Null, "autre réseau");
            });
        }

        void DefaultStorage_WhenCephHasNoRoomOrNoCeph_ShouldFallBackOnTheNasThenLocal()
        {
            StorageSummary[] full = [Storage("nas", "nfs", true, 3000), Storage("ceph-vm", "rbd", true, 10), Storage("local-lvm", "lvmthin", false, 1500)];
            StorageSummary[] noShared = [Storage("local-lvm", "lvmthin", false, 1500), Storage("local-zfs", "zfspool", false, 2000)];

            Assert.Multiple(() =>
            {
                Assert.That(CloneFormRules.DefaultStorage(full, 50L << 30), Is.EqualTo("nas"), "Ceph sans la place : le NAS, partagé");
                Assert.That(CloneFormRules.DefaultStorage(noShared, 50L << 30), Is.EqualTo("local-zfs"), "local : le plus libre");
                Assert.That(CloneFormRules.DefaultStorage([], 50L << 30), Is.Null, "rien : comme la source");
            });
        }

        void DhcpRefusal_WhenTheSourceHasNoFixedIp_ShouldRefuseTheDhcpClone() =>
            Assert.Multiple(() =>
            {
                Assert.That(CloneFormRules.DhcpRefusal("172.21.3.40/24"), Is.Null);
                Assert.That(CloneFormRules.DhcpRefusal(null), Is.EqualTo("Nouvelle IP : VM cloud-init à IP fixe seulement."));
                Assert.That(CloneFormRules.StartRefusal("172.21.3.40/24", newIp: true), Is.Null, "en DHCP le clone ne partage plus l'IP de la source");
            });

        void IpRefusal_WhenMissingOutOfRangeTakenOrFree_ShouldSaySo()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CloneFormRules.IpRefusal(_Vnet, 41, VmIpRange.Default), Is.Null);
                Assert.That(CloneFormRules.IpRefusal(_Vnet, null, VmIpRange.Default), Is.EqualTo("à saisir"));
                Assert.That(CloneFormRules.IpRefusal(_Vnet, 255, VmIpRange.Default), Is.EqualTo("De 2 à 254"));
                Assert.That(CloneFormRules.IpRefusal(_Vnet, 40, VmIpRange.Default), Is.EqualTo("prise ou réservée"), "celle de la source");
            });
        }

        void FreeOctet_WhenTheFieldIsEmptyTakenOrFree_ShouldProposeAnotherFreeOneInTheRange()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CloneFormRules.FreeOctet(_Vnet, null, VmIpRange.Default), Is.EqualTo(41), "champ vide : la première libre");
                Assert.That(CloneFormRules.FreeOctet(_Vnet, 41, VmIpRange.Default), Is.EqualTo(42), "jamais celle du champ");
                Assert.That(CloneFormRules.FreeOctet(_Vnet, 40, new VmIpRange(50, 149)), Is.EqualTo(60), "dans la plage réglée");
                Assert.That(CloneFormRules.FreeOctet(_Vnet with { FreeOctets = [] }, 40, VmIpRange.Default), Is.Null, "réseau plein");
            });
        }

        void VmIdAfterIp_WhenTheIpIsTyped_ShouldGiveTheNumberTheVmReceives()
        {
            // The suggested number follows the typed IP, never an IP that is not displayed.
            Assert.Multiple(() =>
            {
                Assert.That(CloneFormRules.VmIdAfterIp(_Vnet, 41, null, null, typedByHand: false), Is.EqualTo(213041), "le n° suit l'IP tapée");
                Assert.That(CloneFormRules.VmIdAfterIp(_Vnet, 50, "pas libre", 213041, typedByHand: false), Is.Null, "IP refusée : aucun n° tiré d'elle");
                Assert.That(CloneFormRules.VmIdAfterIp(_Vnet, 42, null, 777, typedByHand: true), Is.EqualTo(777), "n° tapé à la main : jamais remplacé");
            });
        }

        void SourceNetwork_WhenTheFixedIpIsOutsideAnyVnet_ShouldGiveItsSlash24AndGateway()
        {
            var network = CloneFormRules.SourceNetwork("vmbr0", "172.21.9.213/24", "172.21.9.1");

            Assert.Multiple(() =>
            {
                Assert.That((network?.Name, network?.Prefix, network?.PrefixLength, network?.Gateway), Is.EqualTo(("vmbr0", "172.21.9", 24, 1)));
                Assert.That(CloneFormRules.SourceNetwork("vmbr0", "fd00::5/64", null), Is.Null, "IPv6 : pas de réseau, l'IP est dite gardée");
                Assert.That(CloneFormRules.SourceNetwork("vmbr0", null, null), Is.Null);
            });
        }

        void IpRefusal_WhenOutsideTheRange_ShouldGiveTheRangeEvenForAFreeIp()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CloneFormRules.IpRefusal(_Vnet, 41, new VmIpRange(50, 149)), Is.EqualTo("De 50 à 149"), "libre mais sous la plage");
                Assert.That(CloneFormRules.IpRefusal(_Vnet, 60, new VmIpRange(50, 149)), Is.Null);
                Assert.That(CloneFormRules.IpRefusal(_Vnet with { FreeOctets = [160] }, 160, new VmIpRange(50, 149)), Is.EqualTo("De 50 à 149"), "au-delà");
            });
        }

        void Blocker_WhenOnlyTheIpIsWrong_ShouldNameTheIpLast()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CloneFormRules.Blocker("compta2-clone", null, 213041, true, ipRefusal: "prise ou réservée"), Is.EqualTo("IP : prise ou réservée"));
                Assert.That(CloneFormRules.Blocker("compta2-clone", null, 213041, false, ipRefusal: "prise ou réservée"), Is.EqualTo("Nœud à choisir"),
                    "dans l'ordre de la fenêtre");
            });
        }

        void DefaultStorage_WhenCephAndANasWithMoreRoom_ShouldProposeCeph()
        {
            StorageSummary[] storages = [Storage("nas", "nfs", true, 3000), Storage("ceph-vm", "rbd", true, 800), Storage("local-lvm", "lvmthin", false, 1500)];

            Assert.That(CloneFormRules.DefaultStorage(storages, 50L << 30), Is.EqualTo("ceph-vm"));
        }

        void CloudInitStaticIp_WhenFixedDhcpOrNoDrive_ShouldOnlyGiveAFixedAddress(bool drive, string? ipConfig, string? expected) =>
            Assert.That(CloneFormRules.CloudInitStaticIp(drive, ipConfig), Is.EqualTo(expected));

        void StartRefusal_WhenTheCloneKeepsTheSourceFixedIp_ShouldRefuse(string? keptIp, bool newIp, string? expected) =>
            Assert.That(CloneFormRules.StartRefusal(keptIp, newIp), Is.EqualTo(expected));

        void VmIdFor_WhenAnOctetIsChosen_ShouldFollowTheIpLikeNewVm() =>
            Assert.That(CloneFormRules.VmIdFor(_Vnet, 41), Is.EqualTo(213041));

        void Blocker_WhenTheNumberWaitsForTheIp_ShouldAskForTheIp() =>
            Assert.That(CloneFormRules.Blocker("compta2-clone", null, null, true, ipRefusal: "à saisir"), Is.EqualTo("IP : à saisir"));

        // "Same as the source" was offered to a limited account, then refused on sending.
        void StorageMissing_WhenTheSourceStorageIsNotAllowed_ShouldAskForAStorage() =>
            Assert.That(new[] { CloneFormRules.StorageMissing(false, null, false), CloneFormRules.StorageMissing(false, "ceph", false),
                CloneFormRules.StorageMissing(true, null, false), CloneFormRules.StorageMissing(false, null, true),
                CloneFormRules.LinkedByDefault(true, false), CloneFormRules.LinkedByDefault(true, true) }, Is.EqualTo(new[] { true, false, false, false, false, true }));
    }
}
