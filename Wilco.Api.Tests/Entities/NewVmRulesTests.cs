using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     "New VM…": start of the IP taken from the VNet's network, last free number (DHCP range, gateway, taken addresses and numbers),
///     number derived from the IP, recommended node, storage and ISO suggested, hardware according to the ISO.
/// </summary>
[TestFixture]
public sealed class NewVmRulesTests
{
    private static readonly HashSet<string> _NoIp = [];
    private static readonly HashSet<int> _NoVmId = [];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Vnets_WhenTheSdnIsNotAppliedYet_ShouldListTheNewVnetGreyedWithItsReason", Vnets_WhenTheSdnIsNotAppliedYet_ShouldListTheNewVnetGreyedWithItsReason),
            ("RequiredRights_ShouldAskCpuMemoryTheIsoStorageAndPowerWhenStarting", RequiredRights_ShouldAskCpuMemoryTheIsoStorageAndPowerWhenStarting),
            ("OctetRefusal_ShouldExplainInAFewWords", OctetRefusal_ShouldExplainInAFewWords),
            ("DefaultStorage_ShouldPreferTheMostFreeSharedStorageThatHasRoom", DefaultStorage_ShouldPreferTheMostFreeSharedStorageThatHasRoom),
            ("UnusableVnets_ShouldListTheVnetsWithoutAKnownIpv4NetworkWithTheirReason", UnusableVnets_ShouldListTheVnetsWithoutAKnownIpv4NetworkWithTheirReason),
            ("VmIdFromIp_WhenIpv4_ShouldJoinTheLastThreeOctets", VmIdFromIp_WhenIpv4_ShouldJoinTheLastThreeOctets),
            ("OwnAddressNumber_WhenACloneHasItsOwnNumber_ShouldGiveTheNumberThatHoldsItsAddress", OwnAddressNumber_WhenACloneHasItsOwnNumber_ShouldGiveTheNumberThatHoldsItsAddress),
            ("VmIdFromIp_WhenNotIpv4OrOutOfRange_ShouldGiveNull", VmIdFromIp_WhenNotIpv4OrOutOfRange_ShouldGiveNull),
            ("Vnets_ShouldOfferOnlyTheVnetsWithAKnownNetworkWithTheirFirstFreeNumber", Vnets_ShouldOfferOnlyTheVnetsWithAKnownNetworkWithTheirFirstFreeNumber),
            ("OctetRefusal_WhenTheRangeIsNarrowed_ShouldRefuseOutsideItWithTheRange", OctetRefusal_WhenTheRangeIsNarrowed_ShouldRefuseOutsideItWithTheRange),
            ("RequiredRights_ShouldAskTheVmPrivilegesTheDiskStorageAndTheVnet", RequiredRights_ShouldAskTheVmPrivilegesTheDiskStorageAndTheVnet),
            ("DefaultStorage_WhenCephAndANasWithMoreRoom_ShouldProposeCephThenOtherSharedThenNas", DefaultStorage_WhenCephAndANasWithMoreRoom_ShouldProposeCephThenOtherSharedThenNas),
            ("InstallIsos_ShouldListTheNodeIsosNewestFirstWithoutTheVirtioDriversNorTheAnswers", InstallIsos_ShouldListTheNodeIsosNewestFirstWithoutTheVirtioDriversNorTheAnswers),
            ("ProposedVnet_WhenALastChoiceIsKept_ShouldProposeItAndSaySo", ProposedVnet_WhenALastChoiceIsKept_ShouldProposeItAndSaySo),
            ("DefaultVnet_WhenTheBusiestVnetIsFull_ShouldTakeTheNextOne", DefaultVnet_WhenTheBusiestVnetIsFull_ShouldTakeTheNextOne),
            ("RequiredRights_WhenTheDriversAreDownloadedFirst_ShouldAskAllocateTemplateOnTheirStorage", RequiredRights_WhenTheDriversAreDownloadedFirst_ShouldAskAllocateTemplateOnTheirStorage),
            ("VmIpRange_ShouldDefaultToTheWholeNetworkAndNeverEndBeforeItsStart", VmIpRange_ShouldDefaultToTheWholeNetworkAndNeverEndBeforeItsStart),
            ("CpuRatio_ShouldCountAllocatedAndAddedVcpusPerRealCore", CpuRatio_ShouldCountAllocatedAndAddedVcpusPerRealCore),
            ("IsOccupied_ShouldOnlyBeTrueForATakenAddressOrNumber", IsOccupied_ShouldOnlyBeTrueForATakenAddressOrNumber),
            ("StorageRefusal_WhenTheDiskDoesNotFit_ShouldSaySo", StorageRefusal_WhenTheDiskDoesNotFit_ShouldSaySo),
            ("CloneStorageRefusal_WhenTargetNodeDiffersAndStorageIsLocal_ShouldRefuseWithBothNodes", CloneStorageRefusal_WhenTargetNodeDiffersAndStorageIsLocal_ShouldRefuseWithBothNodes),
            ("CloneNoSharedStorageRefusal_WhenOtherNodeAndNoSharedStorage_ShouldSayWhy", CloneNoSharedStorageRefusal_WhenOtherNodeAndNoSharedStorage_ShouldSayWhy),
            ("CreateValues_WhenWindowsWithDrivers_ShouldAttachThemAsASecondCd", CreateValues_WhenWindowsWithDrivers_ShouldAttachThemAsASecondCd),
            ("DiskPlacementRefusal_WhenTheStorageCannotHoldAllTheDisks_ShouldCountThemAll", DiskPlacementRefusal_WhenTheStorageCannotHoldAllTheDisks_ShouldCountThemAll),
            ("CreateValues_ShouldDescribeAnEmptyVmThatBootsOnItsDiskThenTheIso", CreateValues_ShouldDescribeAnEmptyVmThatBootsOnItsDiskThenTheIso),
            ("NodeRefusal_ShouldExplainOfflineAndMaintenance", NodeRefusal_ShouldExplainOfflineAndMaintenance),
            ("NodeRefusal_WhenTheNodeHasNoKvm_ShouldSayKvmForAVmAndAllowAContainer", NodeRefusal_WhenTheNodeHasNoKvm_ShouldSayKvmForAVmAndAllowAContainer),
            ("FirstFreeOctet_WhenOnlyTheDhcpRangeIsLeft_ShouldNeverProposeIt", FirstFreeOctet_WhenOnlyTheDhcpRangeIsLeft_ShouldNeverProposeIt),
            ("RecommendNode_ShouldPickTheOnlineNodeOutOfMaintenanceWithTheMostFreeRam", RecommendNode_ShouldPickTheOnlineNodeOutOfMaintenanceWithTheMostFreeRam),
            ("RecommendNode_WhenACeilingIsGiven_ShouldKeepTheNodeUnderItElseAdviseTheLeastLoadedAndSayTight", RecommendNode_WhenACeilingIsGiven_ShouldKeepTheNodeUnderItElseAdviseTheLeastLoadedAndSayTight),
            ("NoAdvisedNodeReason_WhenTheVmFitsNowhere_ShouldSayHowMuchRamIsMissing", NoAdvisedNodeReason_WhenTheVmFitsNowhere_ShouldSayHowMuchRamIsMissing),
            ("BackupGroupWarning_WhenAPbsGroupHasTheNumber_ShouldWarnWithoutRefusing", BackupGroupWarning_WhenAPbsGroupHasTheNumber_ShouldWarnWithoutRefusing),
            ("AdvisedNode_WhenTheVmFitsNowhere_ShouldAdviseNoNode", AdvisedNode_WhenTheVmFitsNowhere_ShouldAdviseNoNode),
            ("CountRefusal_WhenZeroNegativeEmptyOrTooMany_ShouldSayTheRange", CountRefusal_WhenZeroNegativeEmptyOrTooMany_ShouldSayTheRange),
            ("NextFreeVmId_WhenTheTypedNumberIsTaken_ShouldGiveTheNextFreeOne", NextFreeVmId_WhenTheTypedNumberIsTaken_ShouldGiveTheNextFreeOne),
            ("FirstFreeOctet_WhenNothingIsTaken_ShouldStartAtTheRange", FirstFreeOctet_WhenNothingIsTaken_ShouldStartAtTheRange),
            ("UsedIps_WhenUnreachableOrAGuestConfigIsUnread_ShouldGiveNull", UsedIps_WhenUnreachableOrAGuestConfigIsUnread_ShouldGiveNull),
            ("FirstFreeOctet_WhenAddressesNumbersOrTheGatewayAreTaken_ShouldSkipThem", FirstFreeOctet_WhenAddressesNumbersOrTheGatewayAreTaken_ShouldSkipThem),
            ("CreateValues_WhenWindowsWithoutDrivers_ShouldGiveTheSataDiskNoIoThread", CreateValues_WhenWindowsWithoutDrivers_ShouldGiveTheSataDiskNoIoThread),
            ("DiskForTemplate_WhenNothingIsTyped_ShouldBeTheTemplateOwnSizeWithinTheBounds", DiskForTemplate_WhenNothingIsTyped_ShouldBeTheTemplateOwnSizeWithinTheBounds),
            ("TemplateGrowGb_WhenTheTemplateDiskIsNotWholeGb_ShouldNeverLeaveTheCloneSmallerThanAsked (3584L << 20, 20, 17)", () => TemplateGrowGb_WhenTheTemplateDiskIsNotWholeGb_ShouldNeverLeaveTheCloneSmallerThanAsked(3584L << 20, 20, 17)),
            ("TemplateGrowGb_WhenTheTemplateDiskIsNotWholeGb_ShouldNeverLeaveTheCloneSmallerThanAsked (3584L << 20, 4, 0)", () => TemplateGrowGb_WhenTheTemplateDiskIsNotWholeGb_ShouldNeverLeaveTheCloneSmallerThanAsked(3584L << 20, 4, 0)),
            ("TemplateGrowGb_WhenTheTemplateDiskIsNotWholeGb_ShouldNeverLeaveTheCloneSmallerThanAsked (3584L << 20, 5, 2)", () => TemplateGrowGb_WhenTheTemplateDiskIsNotWholeGb_ShouldNeverLeaveTheCloneSmallerThanAsked(3584L << 20, 5, 2)),
            ("TemplateGrowGb_WhenTheTemplateDiskIsNotWholeGb_ShouldNeverLeaveTheCloneSmallerThanAsked (2L << 30, 2, 0)", () => TemplateGrowGb_WhenTheTemplateDiskIsNotWholeGb_ShouldNeverLeaveTheCloneSmallerThanAsked(2L << 30, 2, 0)),
            ("TemplateGrowGb_WhenTheTemplateDiskIsNotWholeGb_ShouldNeverLeaveTheCloneSmallerThanAsked (2L << 30, 10, 8)", () => TemplateGrowGb_WhenTheTemplateDiskIsNotWholeGb_ShouldNeverLeaveTheCloneSmallerThanAsked(2L << 30, 10, 8)),
            ("TemplateGrowGb_WhenTheTemplateDiskIsNotWholeGb_ShouldNeverLeaveTheCloneSmallerThanAsked (10L << 30, 8, 0)", () => TemplateGrowGb_WhenTheTemplateDiskIsNotWholeGb_ShouldNeverLeaveTheCloneSmallerThanAsked(10L << 30, 8, 0)),
            ("FirstFreeOctet_WhenOnlyNumbersOutsideTheRangeAreFree_ShouldNeverProposeThem", FirstFreeOctet_WhenOnlyNumbersOutsideTheRangeAreFree_ShouldNeverProposeThem),
            ("FirstFreeOctet_WhenNumbersWouldBeOutOfRange_ShouldSkipThem", FirstFreeOctet_WhenNumbersWouldBeOutOfRange_ShouldSkipThem),
            ("Hardware_WhenLinuxIso_ShouldUseVirtioOnScsi", Hardware_WhenLinuxIso_ShouldUseVirtioOnScsi),
            ("Hardware_WhenWindowsIsoAndVirtioDrivers_ShouldKeepScsiAndAddTheDriversCd", Hardware_WhenWindowsIsoAndVirtioDrivers_ShouldKeepScsiAndAddTheDriversCd),
            ("OctetRefusal_WhenDhcpStartIsAfterItsEnd_ShouldHaveNoDhcpRange", OctetRefusal_WhenDhcpStartIsAfterItsEnd_ShouldHaveNoDhcpRange),
            ("Hardware_WhenWindowsIsoWithoutVirtioDrivers_ShouldUseSataAndE1000", Hardware_WhenWindowsIsoWithoutVirtioDrivers_ShouldUseSataAndE1000),
            ("UsedIps_WhenTheReadIsComplete_ShouldListGuestAndNodeAddresses", UsedIps_WhenTheReadIsComplete_ShouldListGuestAndNodeAddresses),
            ("DiskGbByStorage_ShouldAddDisksOfTheSameStorage", DiskGbByStorage_ShouldAddDisksOfTheSameStorage),
            ("""Prefix_WhenIpv4Network_ShouldGiveTheFirstThreeNumbers ("172.21.3.0/24", "172.21.3")""", () => Prefix_WhenIpv4Network_ShouldGiveTheFirstThreeNumbers("172.21.3.0/24", "172.21.3")),
            ("""Prefix_WhenIpv4Network_ShouldGiveTheFirstThreeNumbers ("172.21.3.77/24", "172.21.3")""", () => Prefix_WhenIpv4Network_ShouldGiveTheFirstThreeNumbers("172.21.3.77/24", "172.21.3")),
            ("""Prefix_WhenIpv4Network_ShouldGiveTheFirstThreeNumbers ("172.21.0.0/16", "172.21.0")""", () => Prefix_WhenIpv4Network_ShouldGiveTheFirstThreeNumbers("172.21.0.0/16", "172.21.0")),
            ("""Prefix_WhenIpv4Network_ShouldGiveTheFirstThreeNumbers ("192.168.8.128/25", "192.168.8")""", () => Prefix_WhenIpv4Network_ShouldGiveTheFirstThreeNumbers("192.168.8.128/25", "192.168.8")),
            ("""GatewayOctet_ShouldTakeTheGatewayOfTheVnetElseOne ("172.21.3.254", 254)""", () => GatewayOctet_ShouldTakeTheGatewayOfTheVnetElseOne("172.21.3.254", 254)),
            ("""GatewayOctet_ShouldTakeTheGatewayOfTheVnetElseOne ("172.21.3.1", 1)""", () => GatewayOctet_ShouldTakeTheGatewayOfTheVnetElseOne("172.21.3.1", 1)),
            ("""GatewayOctet_ShouldTakeTheGatewayOfTheVnetElseOne ("172.21.4.254", 1)""", () => GatewayOctet_ShouldTakeTheGatewayOfTheVnetElseOne("172.21.4.254", 1)),
            ("GatewayOctet_ShouldTakeTheGatewayOfTheVnetElseOne (null, 1)", () => GatewayOctet_ShouldTakeTheGatewayOfTheVnetElseOne(null, 1)),
            ("DiskPlacementRefusal_WhenTheStorageHoldsEverything_ShouldAllowIt", DiskPlacementRefusal_WhenTheStorageHoldsEverything_ShouldAllowIt),
            ("Choices_WhenTextHasJunkOrOutOfBounds_ShouldKeepValidSortedSizes", Choices_WhenTextHasJunkOrOutOfBounds_ShouldKeepValidSortedSizes),
            ("""Prefix_WhenNotAnIpv4Network_ShouldGiveNull ("fd00::/64")""", () => Prefix_WhenNotAnIpv4Network_ShouldGiveNull("fd00::/64")),
            ("""Prefix_WhenNotAnIpv4Network_ShouldGiveNull ("pas un réseau")""", () => Prefix_WhenNotAnIpv4Network_ShouldGiveNull("pas un réseau")),
            ("Prefix_WhenNotAnIpv4Network_ShouldGiveNull (null)", () => Prefix_WhenNotAnIpv4Network_ShouldGiveNull(null)),
            ("""IsoName_ShouldKeepTheFileName ("local:iso/debian-12.7.0-amd64-netinst.iso", "debian-12.7.0-amd64-netinst.iso")""", () => IsoName_ShouldKeepTheFileName("local:iso/debian-12.7.0-amd64-netinst.iso", "debian-12.7.0-amd64-netinst.iso")),
            ("""IsoName_ShouldKeepTheFileName ("nfs:iso/sub/ubuntu.iso", "ubuntu.iso")""", () => IsoName_ShouldKeepTheFileName("nfs:iso/sub/ubuntu.iso", "ubuntu.iso")),
            ("""IsoName_ShouldKeepTheFileName ("local:win.iso", "win.iso")""", () => IsoName_ShouldKeepTheFileName("local:win.iso", "win.iso")));

        void Vnets_WhenTheSdnIsNotAppliedYet_ShouldListTheNewVnetGreyedWithItsReason()
        {
            NetworkVnetNetwork[] networks =
            [
                new(new NetworkVnet("vnet20", null, 20, "vlans"), "10.0.120.0/24", Guessed: false, Gateway: null, Guests: 1),
                new(new NetworkVnet("vnet41", "neuf", 41, "vlans", NotApplied: true), "10.0.141.0/24", Guessed: false, Gateway: "10.0.141.1", Guests: 0),
                new(new NetworkVnet("vnet42", null, 42, "vlans", NotApplied: true), null, Guessed: false, Gateway: null, Guests: 0),
                new(new NetworkVnet("v1300", null, 1300, "vlans"), null, Guessed: false, Gateway: null, Guests: 0)
            ];

            var vnets = NewVmRules.Vnets(networks, VmIpRange.Default, 151, 199, new HashSet<string>(), _NoVmId);
            var unusable = NewVmRules.UnusableVnets(networks);

            Assert.Multiple(() =>
            {
                Assert.That(vnets.Select(v => v.Name), Is.EqualTo(new[] { "vnet20" }), "pas encore appliqué : pas choisissable, même avec un réseau");
                Assert.That(unusable.Select(v => v.Name), Is.EqualTo(new[] { "vnet41", "vnet42", "v1300" }), "rangés par VLAN");
                Assert.That(unusable[0] is { Alias: "neuf", Tag: 41, NotApplied: true }, Is.True);
                Assert.That(unusable[1].Reason, Is.EqualTo(Messages.NewVm_Vnet_NotApplied), "pas encore appliqué l'emporte sur sans réseau");
                Assert.That(unusable[0].Reason, Is.EqualTo(Messages.NewVm_Vnet_NotApplied));
                Assert.That(unusable[2] is { NotApplied: false }, Is.True);
                Assert.That(unusable[2].Reason, Is.EqualTo(Messages.NewVm_Vnet_NoIpv4Subnet));
            });
        }

        // <summary>
        // The clone sets cores and memory (VM.Config.CPU, VM.Config.Memory), the ISO requires Datastore.Audit or AllocateSpace on
        // its storage, "Start" requires VM.PowerMgmt; without them Proxmox refused in the middle of the job.
        // </summary>
        void RequiredRights_ShouldAskCpuMemoryTheIsoStorageAndPowerWhenStarting()
        {
            var clone = NewVmRules.RequiredRights(213102, "ceph-vm", "vmbr0", null, fromTemplate: true, start: true);
            var iso = NewVmRules.RequiredRights(213102, "ceph-vm", "vmbr0", null, fromTemplate: false, ["local:iso/debian.iso", "local:iso/virtio-win.iso"]);
            var isoRight = iso.Single(r => r.Path == "/storage/local");
            var vm = "/vms/213102";

            Assert.Multiple(() =>
            {
                Assert.That(clone.Where(r => r.Path == vm).Select(r => r.Privilege), Does.Contain("VM.Config.CPU").And.Contain("VM.Config.Memory").And.Contain("VM.PowerMgmt"));
                Assert.That(iso.Select(r => r.Privilege), Does.Not.Contain("VM.PowerMgmt"), "« Démarrer » décoché");
                Assert.That(isoRight, Is.EqualTo(new RestoreRight("/storage/local", "Datastore.Audit", "Datastore.AllocateSpace")), "un seul droit par stockage d'ISO");
                Assert.That(isoRight.IsGranted(new HashSet<string> { "Datastore.AllocateSpace" }), Is.True, "l'un ou l'autre suffit");
                Assert.That(RestoreAccessRules.Missing(iso, new Dictionary<string, IReadOnlySet<string>>
                    {
                        [vm] = NewVmRules.CreatePrivileges.ToHashSet(), ["/storage/ceph-vm"] = new HashSet<string> { "Datastore.AllocateSpace" },
                        ["/storage/local"] = new HashSet<string>(), ["/sdn/zones/localnetwork/vmbr0"] = new HashSet<string> { "SDN.Use" }
                    }), Is.EqualTo(new[] { isoRight }));
                Assert.That(RestoreAccessRules.Describe([isoRight]), Is.EqualTo("Datastore.Audit ou Datastore.AllocateSpace sur /storage/local"));
            });
        }

        void OctetRefusal_ShouldExplainInAFewWords()
        {
            (int octet, string? expected)[] table =
            [
                (1, "De 2 à 254"),
                (255, "De 2 à 254"),
                (151, "Plage DHCP"),
                (199, "Plage DHCP"),
                (254, "Passerelle"),
                (50, "IP déjà prise"),
                (60, "N° 213060 déjà pris"),
                (150, null),
                (200, null),
            ];
            var fautes = new List<string>();
            foreach (var (octet, expected) in table)
                try { OctetRefusal_ShouldExplainInAFewWordsCas(octet, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({octet}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void DefaultStorage_ShouldPreferTheMostFreeSharedStorageThatHasRoom()
        {
            NewVmStorageDto[] storages =
            [
                new() { Storage = "ceph-vm", Node = "pve-1", Shared = true, Total = 1000L << 30, Used = 900L << 30 },
                new() { Storage = "ceph-bulk", Node = "pve-1", Shared = true, Total = 1000L << 30, Used = 700L << 30 },
                new() { Storage = "local-lvm", Node = "pve-1", Total = 2000L << 30, Used = 10L << 30 },
                new() { Storage = "local-lvm", Node = "pve-2", Total = 100L << 30, Used = 50L << 30 }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(NewVmRules.DefaultStorage(storages, "pve-1", 50), Is.EqualTo("ceph-bulk"), "partagé d'abord, le plus libre");
                Assert.That(NewVmRules.DefaultStorage(storages, "pve-1", 500), Is.EqualTo("local-lvm"), "aucun partagé n'a la place");
                Assert.That(NewVmRules.DefaultStorage(storages, "pve-2", 50), Is.EqualTo("local-lvm"), "pas de partagé : le local");
                Assert.That(NewVmRules.DefaultStorage(storages, "pve-3", 50), Is.Null);
                Assert.That(NewVmRules.NodeStorages(storages, "pve-1").Select(s => s.Storage), Is.EqualTo(new[] { "ceph-vm", "ceph-bulk", "local-lvm" }));
            });
        }

        void UnusableVnets_ShouldListTheVnetsWithoutAKnownIpv4NetworkWithTheirReason()
        {
            NetworkVnetNetwork[] networks =
            [
                new(new NetworkVnet("vnet20", null, 20, "vlans"), "10.0.120.0/24", Guessed: false, Gateway: null, Guests: 1),
                new(new NetworkVnet("v1300", " vide ", 1300, "vlans"), null, Guessed: false, Gateway: null, Guests: 0),
                new(new NetworkVnet("v6", null, 6, "vlans"), "fd00:6::/64", Guessed: false, Gateway: null, Guests: 0),
                new(new NetworkVnet("simple", "  ", null, "simple"), null, Guessed: false, Gateway: null, Guests: 0)
            ];

            var unusable = NewVmRules.UnusableVnets(networks);

            Assert.Multiple(() =>
            {
                Assert.That(unusable.Select(v => v.Name), Is.EqualTo(new[] { "v6", "v1300", "simple" }), "rangés par VLAN, sans VLAN à la fin ; réseau connu : absent");
                Assert.That(unusable[1] is { Alias: "vide", Tag: 1300 }, Is.True);
                Assert.That(unusable[2].Alias, Is.Null);
                Assert.That(unusable.Select(v => v.Reason), Is.All.EqualTo(Messages.NewVm_Vnet_NoIpv4Subnet));
            });
        }

        void OwnAddressNumber_WhenACloneHasItsOwnNumber_ShouldGiveTheNumberThatHoldsItsAddress() =>
            Assert.Multiple(() =>
            {
                Assert.That(NewVmRules.OwnAddressNumber(9000, NewVmRules.VmIdFromIp("198.51.100.50")), Is.EqualTo(51100050), "adresse tenue aussi, pas seulement le n° du clone");
                Assert.That(NewVmRules.OwnAddressNumber(51100050, NewVmRules.VmIdFromIp("198.51.100.50")), Is.Null, "même n° : rien de plus");
                Assert.That(NewVmRules.OwnAddressNumber(9000, null), Is.Null);
            });

        void VmIdFromIp_WhenIpv4_ShouldJoinTheLastThreeOctets()
        {
            (string ip, int expected)[] table =
            [
                ("172.21.3.2", 213002),
                ("10.168.8.40", 1688040),
                ("10.0.120.2", 120002),
                ("10.0.123.4", 123004),
                ("10.12.3.4", 123004),
                ("192.255.255.254", 255255254),
                ("10.0.1.5", 1005),
            ];
            var fautes = new List<string>();
            foreach (var (ip, expected) in table)
                try { VmIdFromIp_WhenIpv4_ShouldJoinTheLastThreeOctetsCas(ip, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({ip}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void VmIdFromIp_WhenNotIpv4OrOutOfRange_ShouldGiveNull()
        {
            string?[] table =
            [
                "10.0.0.5",
                "10.0.0.99",
                "fe80::1",
                "10.0.120",
                "web-01",
                "",
                null,
            ];
            var fautes = new List<string>();
            foreach (var ip in table)
                try { VmIdFromIp_WhenNotIpv4OrOutOfRange_ShouldGiveNullCas(ip); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"{ip} : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Vnets_ShouldOfferOnlyTheVnetsWithAKnownNetworkWithTheirFirstFreeNumber()
        {
            NetworkVnetNetwork[] networks =
            [
                new(new NetworkVnet("v1103", "dmz", 103, "vlans"), "172.21.3.0/24", Guessed: true, Gateway: null, Guests: 4),
                new(new NetworkVnet("vnet20", "  ", 20, "vlans"), "10.0.120.0/24", Guessed: false, Gateway: "10.0.120.2", Guests: 1),
                new(new NetworkVnet("v1300", "vide", 1300, "vlans"), null, Guessed: false, Gateway: null, Guests: 0)
            ];

            var vnets = NewVmRules.Vnets(networks, VmIpRange.Default, 151, 199, new HashSet<string> { "172.21.3.2" }, _NoVmId);

            Assert.Multiple(() =>
            {
                Assert.That(vnets.Select(v => v.Name), Is.EqualTo(new[] { "vnet20", "v1103" }), "rangés par VLAN ; sans réseau connu : absent");
                Assert.That(vnets[0] is { Prefix: "10.0.120", Gateway: 2, Alias: null, SuggestedOctet: 3, SuggestedVmId: 120003 }, Is.True);
                Assert.That(vnets[1] is { Prefix: "172.21.3", Gateway: 1, Alias: "dmz", Tag: 103, Guests: 4, SuggestedOctet: 3, SuggestedVmId: 213003 }, Is.True);
                Assert.That(NewVmRules.DefaultVnet(vnets)?.Name, Is.EqualTo("v1103"), "le plus de VM");
            });
        }

        void OctetRefusal_WhenTheRangeIsNarrowed_ShouldRefuseOutsideItWithTheRange()
        {
            (int octet, string? expected)[] table =
            [
                (2, "De 50 à 149"),
                (49, "De 50 à 149"),
                (150, "De 50 à 149"),
                (254, "De 50 à 149"),
                (50, null),
                (149, null),
            ];
            var fautes = new List<string>();
            foreach (var (octet, expected) in table)
                try { OctetRefusal_WhenTheRangeIsNarrowed_ShouldRefuseOutsideItWithTheRangeCas(octet, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({octet}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void RequiredRights_ShouldAskTheVmPrivilegesTheDiskStorageAndTheVnet()
        {
            var iso = NewVmRules.RequiredRights(213102, "ceph-vm", "Dev", "Clients", fromTemplate: false);
            var clone = NewVmRules.RequiredRights(213102, "ceph-vm", "vmbr0", null, fromTemplate: true);

            Assert.Multiple(() =>
            {
                Assert.That(iso.Where(r => r.Path == "/vms/213102").Select(r => r.Privilege), Does.Contain("VM.Allocate").And.Contain("VM.Config.HWType"),
                    "scsihw : VM.Config.HWType, absent de l'ancien rôle");
                Assert.That(iso, Does.Contain(new RestoreRight("/storage/ceph-vm", "Datastore.AllocateSpace")));
                Assert.That(iso, Does.Contain(new RestoreRight("/sdn/zones/Clients/Dev", "SDN.Use")));
                Assert.That(clone, Does.Contain(new RestoreRight("/sdn/zones/localnetwork/vmbr0", "SDN.Use")), "pont hors SDN");
                Assert.That(clone.Select(r => r.Privilege), Does.Contain("VM.Config.Cloudinit").And.Not.Contain("VM.Config.HWType"));
                Assert.That(NewVmRules.CreatePrivileges, Is.SubsetOf(TokenCommands.PveRolePrivileges.Split(',')), "le rôle conseillé suffit");
                Assert.That(NewVmRules.ClonePrivileges, Is.SubsetOf(TokenCommands.PveRolePrivileges.Split(',')), "le rôle conseillé suffit");
            });
        }

        void DefaultStorage_WhenCephAndANasWithMoreRoom_ShouldProposeCephThenOtherSharedThenNas()
        {
            NewVmStorageDto[] storages =
            [
                new() { Storage = "nas", Node = "pve-1", Shared = true, Type = "nfs", Total = 4000L << 30, Used = 100L << 30 },
                new() { Storage = "iscsi-vm", Node = "pve-1", Shared = true, Type = "iscsi", Total = 1000L << 30, Used = 500L << 30 },
                new() { Storage = "ceph-vm", Node = "pve-1", Shared = true, Type = "rbd", Total = 1000L << 30, Used = 800L << 30 },
                new() { Storage = "local-lvm", Node = "pve-1", Type = "lvmthin", Total = 2000L << 30, Used = 10L << 30 }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(NewVmRules.DefaultStorage(storages, "pve-1", 50), Is.EqualTo("ceph-vm"), "Ceph plutôt que le NAS, plus libre");
                Assert.That(NewVmRules.DefaultStorage(storages, "pve-1", 300), Is.EqualTo("iscsi-vm"), "Ceph sans la place : un autre partagé");
                Assert.That(NewVmRules.DefaultStorage(storages, "pve-1", 1000), Is.EqualTo("nas"), "puis le NAS, avant un local");
            });
        }

        void InstallIsos_ShouldListTheNodeIsosNewestFirstWithoutTheVirtioDriversNorTheAnswers()
        {
            NewVmIsoDto[] isos =
            [
                Iso("pve-1", "debian-12.7.0-amd64-netinst.iso", 100), Iso("pve-1", "virtio-win-0.1.262.iso", 900), Iso("pve-1", "VirtIO-Win-0.1.240.iso", 50),
                Iso("pve-1", "ubuntu-24.04.1-live-server-amd64.iso", 300), Iso("pve-2", "fr-fr_windows_server_2022.iso", 999),
                Iso("pve-1", "autounattend.iso", 950)
            ];

            Assert.Multiple(() =>
            {
                Assert.That(NewVmRules.InstallIsos(isos, "pve-1").Select(i => i.Name),
                    Is.EqualTo(new[] { "ubuntu-24.04.1-live-server-amd64.iso", "debian-12.7.0-amd64-netinst.iso" }));
                Assert.That(NewVmRules.DriversIso(isos, "pve-1"), Is.EqualTo("local:iso/virtio-win-0.1.262.iso"), "les pilotes les plus récents");
                Assert.That(NewVmRules.DriversIso(isos, "pve-2"), Is.Null);
            });
        }

        void ProposedVnet_WhenALastChoiceIsKept_ShouldProposeItAndSaySo()
        {
            NewVmVnetDto[] vnets =
            [
                new() { Name = "a", Guests = 9, SuggestedOctet = 2 },
                new() { Name = "b", Guests = 2, SuggestedOctet = 2 },
                new() { Name = "c", Guests = 1, SuggestedOctet = null }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(NewVmRules.ProposedVnet(vnets, "b") is ({ Name: "b" }, true), "votre dernier VNet");
                Assert.That(NewVmRules.ProposedVnet(vnets, "c") is ({ Name: "a" }, false), "plein : le plus utilisé");
                Assert.That(NewVmRules.ProposedVnet(vnets, null) is ({ Name: "a" }, false));
            });
        }

        void DefaultVnet_WhenTheBusiestVnetIsFull_ShouldTakeTheNextOne()
        {
            NewVmVnetDto[] vnets =
            [
                new() { Name = "a", Guests = 9, SuggestedOctet = null },
                new() { Name = "b", Guests = 2, SuggestedOctet = 2 },
                new() { Name = "c", Guests = 2, SuggestedOctet = 2 }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(NewVmRules.DefaultVnet(vnets)?.Name, Is.EqualTo("b"), "à égalité : le premier de la liste");
                Assert.That(NewVmRules.DefaultVnet([]), Is.Null);
            });
        }

        void RequiredRights_WhenTheDriversAreDownloadedFirst_ShouldAskAllocateTemplateOnTheirStorage()
        {
            var rights = NewVmRules.RequiredRights(213102, "ceph-vm", "vmbr0", null, fromTemplate: false, ["local:iso/win.iso", "local:iso/virtio-win.iso"],
                driversStorage: "local");

            Assert.Multiple(() =>
            {
                Assert.That(rights, Does.Contain(new RestoreRight("/storage/local", TokenCommands.IsoPrivilege)));
                Assert.That(NewVmRules.RequiredRights(213102, "ceph-vm", "vmbr0", null, fromTemplate: false).Select(r => r.Privilege),
                    Does.Not.Contain(TokenCommands.IsoPrivilege), "rien à télécharger");
                Assert.That(NewVmRules.Hardware("fr-fr_windows_server_2022.iso", "local:iso/virtio-win.iso"),
                    Is.EqualTo(new NewVmHardware("win11", "scsi0", "virtio", "local:iso/virtio-win.iso")), "la VM passe en SCSI et virtio");
            });
        }

        void VmIpRange_ShouldDefaultToTheWholeNetworkAndNeverEndBeforeItsStart()
        {
            Assert.Multiple(() =>
            {
                Assert.That(VmIpRange.Default, Is.EqualTo(new VmIpRange(2, 254)));
                Assert.That(VmIpRange.Of(2, 254), Is.EqualTo(VmIpRange.Default), "défauts des Paramètres");
                Assert.That(VmIpRange.Of(80, 60), Is.EqualTo(new VmIpRange(80, 80)), "fin avant le début : le début");
                Assert.That(new VmIpRange(50, 149).Refusal(null), Is.EqualTo("De 50 à 149"), "rien de tapé");
                Assert.That(new VmIpRange(50, 149).Octets().Count(), Is.EqualTo(100));
            });
        }

        void CpuRatio_ShouldCountAllocatedAndAddedVcpusPerRealCore()
        {
            var node = new NewVmNodeDto { Name = "pve1", Cores = 32, AllocatedCores = 72 };

            Assert.Multiple(() =>
            {
                Assert.That(NewVmRules.CpuRatio(node), Is.EqualTo(2.25));
                Assert.That(NewVmRules.CpuRatio(node, 8), Is.EqualTo(2.5));
                Assert.That(NewVmRules.RatioText(2.5), Is.EqualTo("×2,5"));
                Assert.That(NewVmRules.CpuRatio(node with { Cores = 0 }), Is.Zero);
            });
        }

        void IsOccupied_ShouldOnlyBeTrueForATakenAddressOrNumber()
        {
            var used = new HashSet<string> { "172.21.3.50" };
            var taken = new HashSet<int> { 213060 };

            Assert.Multiple(() =>
            {
                Assert.That(NewVmRules.IsOccupied("172.21.3", 50, used, taken), Is.True);
                Assert.That(NewVmRules.IsOccupied("172.21.3", 60, used, taken), Is.True);
                Assert.That(NewVmRules.IsOccupied("172.21.3", 160, used, taken), Is.False, "plage DHCP : refus, pas conflit");
            });
        }

        void CloneStorageRefusal_WhenTargetNodeDiffersAndStorageIsLocal_ShouldRefuseWithBothNodes()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NewVmRules.CloneStorageRefusal("local-lvm", false, "pve-demo2", "pve-demo3"),
                    Is.EqualTo("Clone de pve-demo2 vers pve-demo3 : « local-lvm » est local, un stockage partagé est demandé."));
                Assert.That(NewVmRules.CloneStorageRefusal("ceph-test", true, "pve-demo2", "pve-demo3"), Is.Null, "partagé : joignable des deux nœuds");
                Assert.That(NewVmRules.CloneStorageRefusal("local-lvm", false, "pve-demo2", "pve-demo2"), Is.Null, "même nœud : le local convient");
                Assert.That(NewVmRules.CloneStorageRefusal("local-lvm", false, null, "pve-demo3"), Is.Null, "pas de template cloné : rien à refuser");
            });
        }

        void CloneNoSharedStorageRefusal_WhenOtherNodeAndNoSharedStorage_ShouldSayWhy()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NewVmRules.CloneNoSharedStorageRefusal([false, false], "pve-demo2", "pve-demo3"),
                    Is.EqualTo("Clone de pve-demo2 vers pve-demo3 : aucun stockage partagé, choisir pve-demo2 ou un autre modèle."));
                Assert.That(NewVmRules.CloneNoSharedStorageRefusal([false, true], "pve-demo2", "pve-demo3"), Is.Null);
                Assert.That(NewVmRules.CloneNoSharedStorageRefusal([false], "pve-demo2", "pve-demo2"), Is.Null);
            });
        }

        void StorageRefusal_WhenTheDiskDoesNotFit_ShouldSaySo()
        {
            var storage = new NewVmStorageDto { Storage = "local-lvm", Node = "pve-1", Total = 100L << 30, Used = 60L << 30 };

            Assert.Multiple(() =>
            {
                Assert.That(NewVmRules.StorageRefusal(storage, 41), Is.EqualTo("Place insuffisante, il manque 1 Go sur local-lvm"));
                Assert.That(NewVmRules.StorageRefusal(storage, 40), Is.Null);
                // 3 VMs of 50 GB on 130 GB free, the message says how much is missing.
                Assert.That(NewVmRules.StorageRefusal(storage with { Storage = "ceph-test", Total = 130L << 30, Used = 0 }, 150), Is.EqualTo("Place insuffisante, il manque 20 Go sur ceph-test"));
            });
        }

        void CreateValues_WhenWindowsWithDrivers_ShouldAttachThemAsASecondCd()
        {
            var values = NewVmRules.CreateValues(213003, "srv-01", 4, 8, "ceph-vm", 80, "local:iso/fr-fr_windows_server_2022.iso", "v1103",
                NewVmRules.Hardware("fr-fr_windows_server_2022.iso", "local:iso/virtio-win-0.1.262.iso"), DiskOptions.Default(true));

            Assert.Multiple(() =>
            {
                Assert.That(values["ostype"], Is.EqualTo("win11"));
                Assert.That(values["ide0"], Is.EqualTo("local:iso/virtio-win-0.1.262.iso,media=cdrom"));
                Assert.That(values["memory"], Is.EqualTo("8192"));
            });
        }

        void DiskPlacementRefusal_WhenTheStorageCannotHoldAllTheDisks_ShouldCountThemAll()
        {
            var storage = new NewVmStorageDto { Storage = "local-lvm", Node = "pve-1", Total = 150L << 30, Used = 60L << 30 };

            Assert.Multiple(() =>
            {
                Assert.That(NewVmRules.DiskPlacementRefusal(storage, [("ceph-prod", 50), ("cob-nas", 50)]), Is.EqualTo("Place insuffisante (100 Go demandés en tout)"),
                    "2 × 50 Go : 100 Go en tout pour 90 libres, même posés ailleurs");
                Assert.That(NewVmRules.DiskPlacementRefusal(storage, [("ceph-prod", 100), ("local-lvm", 50)]), Is.EqualTo("Place insuffisante (150 Go demandés en tout)"),
                    "cumul de tous les disques");
            });
        }

        void CreateValues_ShouldDescribeAnEmptyVmThatBootsOnItsDiskThenTheIso()
        {
            var values = NewVmRules.CreateValues(213002, "web-01", 2, 4, "ceph-vm", 50, "local:iso/debian.iso", "v1103",
                NewVmRules.Hardware("debian.iso", null), DiskOptions.Default(true));

            Assert.That(values, Is.EquivalentTo(new Dictionary<string, string?>
            {
                ["vmid"] = "213002", ["name"] = "web-01", ["ostype"] = "l26", ["cpu"] = "x86-64-v2-AES", ["cores"] = "2", ["memory"] = "4096", ["scsihw"] = "virtio-scsi-single",
                ["scsi0"] = "ceph-vm:50,cache=writeback,discard=on,iothread=1,ssd=1", ["ide2"] = "local:iso/debian.iso,media=cdrom", ["net0"] = "virtio,bridge=v1103", ["agent"] = "1",
                ["boot"] = "order=scsi0;ide2"
            }));
        }

        // pve-demo3 without KVM said "In maintenance" and was refused for an LXC.
        void NodeRefusal_WhenTheNodeHasNoKvm_ShouldSayKvmForAVmAndAllowAContainer()
        {
            var noKvm = Node("pve-demo3", 60) with { NoKvm = true };
            var both = noKvm with { Maintenance = "maintenance" };
            Assert.Multiple(() =>
            {
                Assert.That(NewVmRules.NodeRefusal(noKvm), Is.EqualTo(NodeKvmRules.Reason), "VM : la raison KVM");
                Assert.That(NewVmRules.NodeRefusal(both), Is.EqualTo(NodeKvmRules.Reason), "VM : KVM l'emporte sur la maintenance");
                Assert.That(NewVmRules.NodeRefusal(noKvm, container: true), Is.Null, "conteneur : démarre sans KVM");
                Assert.That(NewVmRules.NodeRefusal(both, container: true), Is.EqualTo("En maintenance"), "conteneur : la maintenance le refuse");
                Assert.That(NewVmRules.RecommendNode([noKvm, Node("pve-demo1", 10)]), Is.EqualTo("pve-demo1"), "VM : jamais conseillé");
                Assert.That(NewVmRules.RecommendNode([noKvm, Node("pve-demo1", 10)], container: true), Is.EqualTo("pve-demo3"), "conteneur : le plus de RAM libre");
                // Manual choice refused before sending, the reason stated; no node with KVM, clear refusal.
                Assert.That(NodeKvmRules.TargetRefusal("pve-demo2", NodeKvmRules.Reason), Is.EqualTo("pve-demo2 n'a pas KVM : une VM n'y démarre pas"));
                Assert.That(NodeKvmRules.TargetRefusal("pve-demo2", "en maintenance HA"), Is.EqualTo("pve-demo2 ne peut pas recevoir de VM : en maintenance HA."));
                Assert.That(NodeKvmRules.ChoiceRefusal("pve-demo2", ["pve-demo1", "pve-demo2"], new HashSet<string> { "pve-demo2" }, qemu: true),
                    Is.EqualTo("pve-demo2 n'a pas KVM : une VM n'y démarre pas"), "choisi à la main");
                Assert.That(NodeKvmRules.ChoiceRefusal(null, ["pve-demo1", "pve-demo2"], new HashSet<string> { "pve-demo2" }, qemu: true), Is.Null, "auto : pve-demo1");
                Assert.That(NodeKvmRules.ChoiceRefusal(null, ["pve-demo2", "pve-demo3"], new HashSet<string> { "pve-demo2", "pve-demo3" }, qemu: true),
                    Does.StartWith("Aucun nœud n'a KVM, une VM n'y démarre pas :").And.Contain("pve-demo2").And.Contain("pve-demo3"), "que des nœuds sans KVM");
                Assert.That(NodeKvmRules.ChoiceRefusal("pve-demo2", ["pve-demo2"], new HashSet<string> { "pve-demo2" }, qemu: false), Is.Null, "conteneur");
            });
        }

        void NodeRefusal_ShouldExplainOfflineAndMaintenance()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NewVmRules.NodeRefusal(Node("pve-2", 10, online: false)), Is.EqualTo("Hors ligne"));
                Assert.That(NewVmRules.NodeRefusal(Node("pve-2", 10, maintenance: "maintenance")), Is.EqualTo("En maintenance"));
                Assert.That(NewVmRules.NodeRefusal(Node("pve-1", 10)), Is.Null);
            });
        }

        void FirstFreeOctet_WhenOnlyTheDhcpRangeIsLeft_ShouldNeverProposeIt()
        {
            var used = Enumerable.Range(2, 149).Select(o => $"172.21.3.{o}").ToHashSet();

            Assert.Multiple(() =>
            {
                Assert.That(NewVmRules.FirstFreeOctet("172.21.3", 1, VmIpRange.Default, 151, 199, used, _NoVmId), Is.EqualTo(200), "151 à 199 : DHCP");
                Assert.That(NewVmRules.FirstFreeOctet("172.21.3", 1, VmIpRange.Default, 151, 254, used, _NoVmId), Is.Null, "DHCP jusqu'au bout : plein");
            });
        }

        void RecommendNode_ShouldPickTheOnlineNodeOutOfMaintenanceWithTheMostFreeRam()
        {
            NewVmNodeDto[] nodes = [Node("pve-1", 10), Node("pve-2", 40), Node("pve-3", 50, online: false), Node("pve-4", 60, maintenance: "maintenance HA")];

            Assert.Multiple(() =>
            {
                Assert.That(NewVmRules.RecommendNode(nodes), Is.EqualTo("pve-2"));
                Assert.That(NewVmRules.RecommendNode([Node("pve-3", 50, online: false)]), Is.Null);
                // More free RAM in GB but more loaded in % after creation: the least loaded wins, like the rings.
                NewVmNodeDto big = new() { Name = "pve-big", Online = true, MemTotal = 256L << 30, MemUsed = 240L << 30 };
                NewVmNodeDto small = new() { Name = "pve-small", Online = true, MemTotal = 64L << 30, MemUsed = 32L << 30 };
                Assert.That(NewVmRules.RecommendNode([big, small], 8L << 30), Is.EqualTo("pve-small"), "16 Go libres à 97 % contre 32 Go à 62 %");
            });
        }

        void NoAdvisedNodeReason_WhenTheVmFitsNowhere_ShouldSayHowMuchRamIsMissing()
        {
            NewVmNodeDto[] nodes = [Node("pve-1", 2), Node("pve-2", 1)];
            Assert.Multiple(() =>
            {
                Assert.That(NewVmRules.NoAdvisedNodeReason(nodes, 14L << 30), Is.EqualTo("Aucun nœud conseillé : il manque 12 Go de RAM partout"));
                Assert.That(NewVmRules.NoAdvisedNodeReason(nodes, 1L << 30), Is.Null, "un nœud la reçoit");
                Assert.That(NewVmRules.NoAdvisedNodeReason([Node("pve-3", 1, online: false)], 14L << 30), Is.Null, "aucun nœud utilisable");
            });
        }

        void BackupGroupWarning_WhenAPbsGroupHasTheNumber_ShouldWarnWithoutRefusing()
        {
            var groups = new HashSet<int> { 108, 109 };
            Assert.Multiple(() =>
            {
                Assert.That(NewVmRules.BackupGroupWarning(108, groups), Does.Contain("108").And.Contain("PBS"));
                Assert.That(NewVmRules.BackupGroupWarning(110, groups), Is.Null);
                Assert.That(NewVmRules.BackupGroupWarning(null, groups), Is.Null);
            });
        }

        void AdvisedNode_WhenTheVmFitsNowhere_ShouldAdviseNoNode()
        {
            // pve-demo1 "recommended" at 106% (4 GB on 2 GB free), and again at 22 GB (more than its RAM).
            NewVmNodeDto[] nodes = [Node("pve-1", 2), Node("pve-2", 1)];
            Assert.Multiple(() =>
            {
                Assert.That(NewVmRules.AdvisedNode(nodes, 4L << 30, 80), Is.Null, "4 Go sur 2 Go libres : aucun conseillé");
                Assert.That(NewVmRules.AdvisedNode(nodes, 22L << 30, 80), Is.Null);
                Assert.That(NewVmRules.AdvisedNode(nodes, 1L << 30, 80), Is.EqualTo("pve-1"), "serré mais tient : conseillé, avec « serré »");
                Assert.That(NewVmRules.RecommendNode(nodes, 4L << 30, 80), Is.EqualTo("pve-1"), "le choix d'office reste");
            });
        }

        void RecommendNode_WhenACeilingIsGiven_ShouldKeepTheNodeUnderItElseAdviseTheLeastLoadedAndSayTight()
        {
            var high = Node("pve-1", 4); // 94% used
            var mid = Node("pve-2", 19); // 70 %
            var added = 1L << 30;
            Assert.Multiple(() =>
            {
                Assert.That(NewVmRules.RecommendNode([high, mid], added, 80), Is.EqualTo("pve-2"));
                Assert.That(NewVmRules.TightNote(mid, added, 80), Is.Null);
                // No node under the cap: the least loaded anyway, with the "tight" line.
                var tight = Node("pve-3", 10); // 84 % + 1 Go
                Assert.That(NewVmRules.RecommendNode([high, tight], added, 80), Is.EqualTo("pve-3"));
                Assert.That(NewVmRules.TightNote(tight, added, 80), Does.Contain("86 %"));
                // Absurd RAM (99999 GB on a 64 GB node): the refusal, never "156348% of RAM".
                Assert.That(NewVmRules.TightNote(tight, 99999L << 30, 80), Is.EqualTo(NewVmSizeRules.NodeMemoryRefusal(tight, 99999L << 30)).And.Not.Contain("%"));
            });
        }

        void CountRefusal_WhenZeroNegativeEmptyOrTooMany_ShouldSayTheRange() =>
            Assert.Multiple(() =>
            {
                Assert.That(NewVmFormRules.CountRefusal(1, 10), Is.Null);
                Assert.That(NewVmFormRules.CountRefusal(10, 10), Is.Null);
                Assert.That(NewVmFormRules.CountRefusal(0, 10), Does.Contain("1").And.Contain("10"));
                Assert.That(NewVmFormRules.CountRefusal(-1, 10), Is.Not.Null);
                Assert.That(NewVmFormRules.CountRefusal(null, 10), Is.Not.Null);
                Assert.That(NewVmFormRules.CountRefusal(11, 10), Is.Not.Null);
                Assert.That(DiskAddRules.SizeRefusal(0), Is.Not.Null);
                Assert.That(DiskAddRules.SizeRefusal(20), Is.Null);
            });

        void NextFreeVmId_WhenTheTypedNumberIsTaken_ShouldGiveTheNextFreeOne() =>
            Assert.Multiple(() =>
            {
                Assert.That(CloneFormRules.NextFreeVmId(100, [100, 101, 103]), Is.EqualTo(102), "clone « N° 100 déjà pris »");
                Assert.That(CloneFormRules.NextFreeVmId(5, [100]), Is.EqualTo(101), "jamais sous le minimum");
            });

        void FirstFreeOctet_WhenNothingIsTaken_ShouldStartAtTheRange()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NewVmRules.FirstFreeOctet("172.21.3", 1, VmIpRange.Default, 151, 199, _NoIp, _NoVmId), Is.EqualTo(2), "2 à 254 d'office");
                Assert.That(NewVmRules.FirstFreeOctet("172.21.3", 1, new VmIpRange(50, 149), 151, 199, _NoIp, _NoVmId), Is.EqualTo(50), "plage resserrée");
            });
        }

        void UsedIps_WhenUnreachableOrAGuestConfigIsUnread_ShouldGiveNull()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NewVmRules.UsedIps(Facts(reachable: false)), Is.Null, "datacenter injoignable : aucune adresse connue");
                Assert.That(NewVmRules.UsedIps(Facts(configUnread: true)), Is.Null, "VM illisible : ses adresses sont inconnues");
            });
        }

        void FirstFreeOctet_WhenAddressesNumbersOrTheGatewayAreTaken_ShouldSkipThem()
        {
            // .2 is the gateway, .3 is taken, .4 gives number 213004, already taken (a VM of another network): .5 is free.
            var free = NewVmRules.FirstFreeOctet("172.21.3", 2, VmIpRange.Default, 151, 199, new HashSet<string> { "172.21.3.3" }, new HashSet<int> { 213004 });

            Assert.That(free, Is.EqualTo(5));
        }

        void CreateValues_WhenWindowsWithoutDrivers_ShouldGiveTheSataDiskNoIoThread()
        {
            var values = NewVmRules.CreateValues(213004, "srv-02", 4, 8, "ceph-vm", 80, "local:iso/fr-fr_windows_server_2022.iso", "v1103",
                NewVmRules.Hardware("fr-fr_windows_server_2022.iso", null), DiskOptions.Default(true));

            Assert.That(values["sata0"], Is.EqualTo("ceph-vm:80,cache=writeback,discard=on,ssd=1"), "Proxmox ignore l'IO thread d'un disque SATA");
        }

        void DiskForTemplate_WhenNothingIsTyped_ShouldBeTheTemplateOwnSizeWithinTheBounds()
        {
            static CloudTemplateDto Of(long gib) => new() { DiskBytes = gib << 30 };

            Assert.Multiple(() =>
            {
                Assert.That(NewVmRules.DiskForTemplate(Of(10), 8, 4096), Is.EqualTo(10), "10 Go : pas de 50 Go d'office");
                Assert.That(NewVmRules.DiskForTemplate(Of(3), 8, 4096), Is.EqualTo(8), "sous le minimum du réglage : le minimum");
                Assert.That(NewVmRules.DiskForTemplate(Of(5000), 8, 4096), Is.EqualTo(4096), "au-dessus du maximum : le maximum");
            });
        }

        void TemplateGrowGb_WhenTheTemplateDiskIsNotWholeGb_ShouldNeverLeaveTheCloneSmallerThanAsked(long bytes, int wanted, int expected)
        {
            var grow = NewVmRules.TemplateGrowGb(new CloudTemplateDto { DiskBytes = bytes }, wanted);

            Assert.That(grow, Is.EqualTo(expected), "agrandi : jamais plus petit que demandé ; jusqu'à la taille affichée du template, laissé tel quel");
        }

        void FirstFreeOctet_WhenOnlyNumbersOutsideTheRangeAreFree_ShouldNeverProposeThem()
        {
            var used = Enumerable.Range(50, 100).Select(o => $"172.21.3.{o}").ToHashSet();

            Assert.That(NewVmRules.FirstFreeOctet("172.21.3", 1, new VmIpRange(50, 149), 255, 0, used, _NoVmId), Is.Null, "2 à 49 et 150 à 254 libres, hors plage : plein");
        }

        void FirstFreeOctet_WhenNumbersWouldBeOutOfRange_ShouldSkipThem()
        {
            // 10.0.0.x gives 0 to 254: only the numbers whose VM number reaches 100 are suitable.
            Assert.That(NewVmRules.FirstFreeOctet("10.0.0", 1, VmIpRange.Default, 151, 199, _NoIp, _NoVmId), Is.EqualTo(100));
        }

        void Hardware_WhenLinuxIso_ShouldUseVirtioOnScsi()
        {
            Assert.That(NewVmRules.Hardware("debian-12.7.0-amd64-netinst.iso", "local:iso/virtio-win-0.1.262.iso"),
                Is.EqualTo(new NewVmHardware("l26", "scsi0", "virtio", null)));
        }

        void Hardware_WhenWindowsIsoAndVirtioDrivers_ShouldKeepScsiAndAddTheDriversCd()
        {
            Assert.That(NewVmRules.Hardware("fr-fr_WINDOWS_server_2022.iso", "local:iso/virtio-win-0.1.262.iso"),
                Is.EqualTo(new NewVmHardware("win11", "scsi0", "virtio", "local:iso/virtio-win-0.1.262.iso")));
        }

        void OctetRefusal_WhenDhcpStartIsAfterItsEnd_ShouldHaveNoDhcpRange()
        {
            Assert.That(NewVmRules.OctetRefusal("172.21.3", 160, 1, VmIpRange.Default, 199, 151, _NoIp, _NoVmId), Is.Null);
        }

        void Hardware_WhenWindowsIsoWithoutVirtioDrivers_ShouldUseSataAndE1000()
        {
            Assert.That(NewVmRules.Hardware("fr-fr_windows_server_2022.iso", null), Is.EqualTo(new NewVmHardware("win11", "sata0", "e1000", null)));
        }

        void UsedIps_WhenTheReadIsComplete_ShouldListGuestAndNodeAddresses()
        {
            Assert.That(NewVmRules.UsedIps(Facts()), Is.EquivalentTo(new[] { "10.0.120.50", "10.0.100.11", "172.22.0.11" }));
        }

        void DiskGbByStorage_ShouldAddDisksOfTheSameStorage() =>
            Assert.That(NewVmRules.DiskGbByStorage("ceph", 32, [new NewVmDiskRequest("ceph", 100), new NewVmDiskRequest("nas", 50)]),
                Is.EquivalentTo(new Dictionary<string, int> { ["ceph"] = 132, ["nas"] = 50 }));

        void Prefix_WhenIpv4Network_ShouldGiveTheFirstThreeNumbers(string network, string expected) =>
            Assert.That(NewVmRules.Prefix(network), Is.EqualTo(expected));

        void GatewayOctet_ShouldTakeTheGatewayOfTheVnetElseOne(string? gateway, int expected) =>
            Assert.That(NewVmRules.GatewayOctet("172.21.3", gateway), Is.EqualTo(expected));

        void DiskPlacementRefusal_WhenTheStorageHoldsEverything_ShouldAllowIt() =>
            Assert.That(NewVmRules.DiskPlacementRefusal(new NewVmStorageDto { Storage = "cob-nas", Total = 1L << 40 }, [(null, 100), ("cob-nas", 50)]), Is.Null);

        void Choices_WhenTextHasJunkOrOutOfBounds_ShouldKeepValidSortedSizes() =>
            Assert.That(NewVmRules.Choices("8, 2,abc,4,4,999", 1, 512), Is.EqualTo(new[] { 2, 4, 8 }));

        void Prefix_WhenNotAnIpv4Network_ShouldGiveNull(string? network) => Assert.That(NewVmRules.Prefix(network), Is.Null);

        void IsoName_ShouldKeepTheFileName(string volId, string expected) => Assert.That(NewVmRules.IsoName(volId), Is.EqualTo(expected));
    }

    private static void VmIdFromIp_WhenIpv4_ShouldJoinTheLastThreeOctetsCas(string ip, int expected) =>
        Assert.That(NewVmRules.VmIdFromIp(ip), Is.EqualTo(expected));

    private static void VmIdFromIp_WhenNotIpv4OrOutOfRange_ShouldGiveNullCas(string? ip) => Assert.That(NewVmRules.VmIdFromIp(ip), Is.Null);

    private static void OctetRefusal_ShouldExplainInAFewWordsCas(int octet, string? expected)
    {
        var refusal = NewVmRules.OctetRefusal("172.21.3", octet, 254, VmIpRange.Default, 151, 199, new HashSet<string> { "172.21.3.50" }, new HashSet<int> { 213060 });

        Assert.That(refusal, Is.EqualTo(expected));
    }

    private static void OctetRefusal_WhenTheRangeIsNarrowed_ShouldRefuseOutsideItWithTheRangeCas(int octet, string? expected) =>
        Assert.That(NewVmRules.OctetRefusal("172.21.3", octet, 1, new VmIpRange(50, 149), 151, 199, _NoIp, _NoVmId), Is.EqualTo(expected));

    private static NewVmNodeDto Node(string name, long freeGb, bool online = true, string? maintenance = null) =>
        new() { Name = name, Online = online, Maintenance = maintenance, MemTotal = 64L << 30, MemUsed = (64L - freeGb) << 30 };

    private static NewVmIsoDto Iso(string node, string file, long ctime) => new() { Node = node, VolId = $"local:iso/{file}", Name = file, CTime = ctime };

    private static NetworkDatacenterFacts Facts(bool reachable = true, bool configUnread = false) => new()
    {
        Id = "dc", Name = "DC", Reachable = reachable,
        Nodes = [new NetworkHostFacts { Name = "pve-1", ManagementIp = "10.0.100.11", Interfaces = [new NodeInterfaceDto { Name = "vmbr0", Cidr = "172.22.0.11/24" }] }],
        Guests =
        [
            new NetworkGuestFacts { DatacenterId = "dc", VmId = 120050, Ips = ["10.0.120.50"] },
            new NetworkGuestFacts { DatacenterId = "dc", VmId = 120051, ConfigUnread = configUnread }
        ]
    };
}
