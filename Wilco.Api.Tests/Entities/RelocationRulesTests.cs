using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Relocate, pure core: path to the other datacenter, fate of the network cards, new address proposed and
///     checked, values sent to Proxmox, duration of a run through the PBS, reminder of the original.
/// </summary>
[TestFixture]
public sealed class RelocationRulesTests
{
    private static readonly HashSet<string> _Full = ["Sys.Incoming", "VM.Allocate", "Datastore.AllocateSpace"];

    private static readonly RelocationTarget _Lyon = new(
        [new NetworkVnet("vnet20-lyon", null, 20, "zlyon"), new NetworkVnet("vnet40-lyon", null, 40, "zlyon"), new NetworkVnet("vnetmgmt", null, null, "zlyon")],
        new HashSet<int> { 20, 40, 50 }, new HashSet<string>(StringComparer.Ordinal) { "vmbr0" });

    private static readonly NetworkVnet[] _ParisVnets = [new("vnet20", null, 20, "zparis"), new("vnet30", null, 30, "zparis")];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("KeptCopy_WhenVmIsTheOriginalOrTheReturnedCopy_ShouldFindItsRelocation", KeptCopy_WhenVmIsTheOriginalOrTheReturnedCopy_ShouldFindItsRelocation),
            ("VmIdRefusal_WhenTakenOutOfRangeOrTwice_ShouldSayWhy", VmIdRefusal_WhenTakenOutOfRangeOrTwice_ShouldSayWhy),
            ("IpRefusal_WhenReservedOrInvalidOrTwice_ShouldRefuse", IpRefusal_WhenReservedOrInvalidOrTwice_ShouldRefuse),
            ("FreeIp_WhenProposedAddressIsTaken_ShouldTakeTheFirstFreeOne", FreeIp_WhenProposedAddressIsTaken_ShouldTakeTheFirstFreeOne),
            ("ReminderDue_WhenKeptAndDateReached_ShouldRemind", ReminderDue_WhenKeptAndDateReached_ShouldRemind),
            ("FreeIp_WhenTheRangeIsNarrowed_ShouldStayInsideIt", FreeIp_WhenTheRangeIsNarrowed_ShouldStayInsideIt),
            ("Choose_WhenNeitherDirectNorPbs_ShouldGiveTheShortReason", Choose_WhenNeitherDirectNorPbs_ShouldGiveTheShortReason),
            ("MapNic_WhenVnetVlanExistsAtDestination_ShouldKeepTheVlanOnItsVnet", MapNic_WhenVnetVlanExistsAtDestination_ShouldKeepTheVlanOnItsVnet),
            ("MapNic_WhenVlanMissingAtDestination_ShouldAskForANetwork", MapNic_WhenVlanMissingAtDestination_ShouldAskForANetwork),
            ("BridgeMap_WhenBridgesChange_ShouldPairEachSource", BridgeMap_WhenBridgesChange_ShouldPairEachSource),
            ("Estimate_WhenDisksKnown_ShouldCountBackupRestoreAndStart", Estimate_WhenDisksKnown_ShouldCountBackupRestoreAndStart),
            ("Endpoint_WhenFingerprintAndOtherPort_ShouldWriteTheRealFormat", Endpoint_WhenFingerprintAndOtherPort_ShouldWriteTheRealFormat),
            ("ProposeIp_WhenTheEndingIsOutsideTheRange_ShouldProposeNothing", ProposeIp_WhenTheEndingIsOutsideTheRange_ShouldProposeNothing),
            ("Fingerprint_WhenProxyCertificatePresent_ShouldPreferIt", Fingerprint_WhenProxyCertificatePresent_ShouldPreferIt),
            ("Parallelism_WhenAskedTooMuch_ShouldStayWithinTheCapAndTheCount", Parallelism_WhenAskedTooMuch_ShouldStayWithinTheCapAndTheCount),
            ("TargetVolume_WhenBackupOnTheSourceStorage_ShouldPointToTheTargetStorage", TargetVolume_WhenBackupOnTheSourceStorage_ShouldPointToTheTargetStorage),
            ("ProposeIp_WhenNewNetwork_ShouldKeepTheHostPart", ProposeIp_WhenNewNetwork_ShouldKeepTheHostPart),
            ("FreeIp_WhenNetworkIsFullOrUnreadable_ShouldProposeNothing", FreeIp_WhenNetworkIsFullOrUnreadable_ShouldProposeNothing),
            ("IpConfig_WhenGatewayKnown_ShouldWriteBoth", IpConfig_WhenGatewayKnown_ShouldWriteBoth),
            ("FirstFreeVmId_WhenLowNumbersTaken_ShouldStartFrom100", FirstFreeVmId_WhenLowNumbersTaken_ShouldStartFrom100),
            ("CommonPbs_WhenSameServerDatastoreAndNamespace_ShouldPairTheStorages", CommonPbs_WhenSameServerDatastoreAndNamespace_ShouldPairTheStorages),
            ("DirectRefusal_WhenTokenLacksIncoming_ShouldNameTheMissingPrivilege", DirectRefusal_WhenTokenLacksIncoming_ShouldNameTheMissingPrivilege),
            ("MapNic_WhenTaggedBridgeAndVlanSeenAtDestination_ShouldKeepTheBridgeAndTag", MapNic_WhenTaggedBridgeAndVlanSeenAtDestination_ShouldKeepTheBridgeAndTag),
            ("NicAddress_WhenCloudInitIpConfig_ShouldReadItsAddressAndPrefix", NicAddress_WhenCloudInitIpConfig_ShouldReadItsAddressAndPrefix),
            ("CommonPbs_WhenNamespacesDiffer_ShouldFindNothing", CommonPbs_WhenNamespacesDiffer_ShouldFindNothing),
            ("CommonPbs_WhenDisabled_ShouldIgnoreTheStorage", CommonPbs_WhenDisabled_ShouldIgnoreTheStorage),
            ("MapNic_WhenTaggedBridgeButVlanUnknown_ShouldAskForANetwork", MapNic_WhenTaggedBridgeButVlanUnknown_ShouldAskForANetwork),
            ("MapNic_WhenUntaggedBridgeExists_ShouldKeepIt", MapNic_WhenUntaggedBridgeExists_ShouldKeepIt),
            ("NicAddress_WhenNoCloudInit_ShouldTakeTheAgentAddressToChangeByHand", NicAddress_WhenNoCloudInit_ShouldTakeTheAgentAddressToChangeByHand),
            ("NicAddress_WhenContainer_ShouldReadTheCardAddress", NicAddress_WhenContainer_ShouldReadTheCardAddress),
            ("IpRefusal_WhenTaken_ShouldSayWhoHoldsIt", IpRefusal_WhenTaken_ShouldSayWhoHoldsIt),
            ("NetValue_WhenVmMovesToAVnet_ShouldChangeTheBridgeDropTheTagAndKeepTheRest", NetValue_WhenVmMovesToAVnet_ShouldChangeTheBridgeDropTheTagAndKeepTheRest),
            ("NetValue_WhenContainerGetsANewAddress_ShouldWriteTheAddressAndGateway", NetValue_WhenContainerGetsANewAddress_ShouldWriteTheAddressAndGateway),
            ("DirectRefusal_WhenTokenHasIncomingAndAllocate_ShouldAllowTheDirectLink", DirectRefusal_WhenTokenHasIncomingAndAllocate_ShouldAllowTheDirectLink),
            ("DirectRefusal_WhenTokenLacksAllocateOnVms_ShouldRefuse", DirectRefusal_WhenTokenLacksAllocateOnVms_ShouldRefuse),
            ("Choose_WhenDirectAllowed_ShouldPreferTheDirectLink", Choose_WhenDirectAllowed_ShouldPreferTheDirectLink),
            ("Choose_WhenNoDirectButCommonPbs_ShouldGoThroughThePbs", Choose_WhenNoDirectButCommonPbs_ShouldGoThroughThePbs),
            ("Choose_WhenNoRightToCreate_ShouldRefuseBeforeAnything", Choose_WhenNoRightToCreate_ShouldRefuseBeforeAnything),
            ("""OutOfSubnet_ShouldCompareOnlyReadableIpv4 ("172.22.30.42", "10.0.130.0/24", true)""", () => OutOfSubnet_ShouldCompareOnlyReadableIpv4("172.22.30.42", "10.0.130.0/24", true)),
            ("""OutOfSubnet_ShouldCompareOnlyReadableIpv4 ("10.0.130.42", "10.0.130.0/24", false)""", () => OutOfSubnet_ShouldCompareOnlyReadableIpv4("10.0.130.42", "10.0.130.0/24", false)),
            ("""OutOfSubnet_ShouldCompareOnlyReadableIpv4 (null, "10.0.130.0/24", false)""", () => OutOfSubnet_ShouldCompareOnlyReadableIpv4(null, "10.0.130.0/24", false)),
            ("""OutOfSubnet_ShouldCompareOnlyReadableIpv4 ("172.22.30.42", null, false)""", () => OutOfSubnet_ShouldCompareOnlyReadableIpv4("172.22.30.42", null, false)),
            ("""OutOfSubnet_ShouldCompareOnlyReadableIpv4 ("172.22.30.42", "fd00::/64", false)""", () => OutOfSubnet_ShouldCompareOnlyReadableIpv4("172.22.30.42", "fd00::/64", false)),
            ("NicAddress_WhenDhcp_ShouldHaveNoAddress", NicAddress_WhenDhcp_ShouldHaveNoAddress),
            ("ProposeIp_WhenItLandsOnTheGateway_ShouldProposeNothing", ProposeIp_WhenItLandsOnTheGateway_ShouldProposeNothing),
            ("""IpRefusal_WhenTheEndingIsOutsideTheRange_ShouldGiveTheRange ("10.40.0.21", "IP des VM : dernier nombre de 50 à 149.")""", () => IpRefusal_WhenTheEndingIsOutsideTheRange_ShouldGiveTheRange("10.40.0.21", "IP des VM : dernier nombre de 50 à 149.")),
            ("""IpRefusal_WhenTheEndingIsOutsideTheRange_ShouldGiveTheRange ("10.40.0.150", "IP des VM : dernier nombre de 50 à 149.")""", () => IpRefusal_WhenTheEndingIsOutsideTheRange_ShouldGiveTheRange("10.40.0.150", "IP des VM : dernier nombre de 50 à 149.")),
            ("""IpRefusal_WhenTheEndingIsOutsideTheRange_ShouldGiveTheRange ("10.40.0.50", null)""", () => IpRefusal_WhenTheEndingIsOutsideTheRange_ShouldGiveTheRange("10.40.0.50", null)),
            ("""IpRefusal_WhenTheEndingIsOutsideTheRange_ShouldGiveTheRange ("10.40.0.149", null)""", () => IpRefusal_WhenTheEndingIsOutsideTheRange_ShouldGiveTheRange("10.40.0.149", null)),
            ("FreeIp_WhenProposedAddressIsFree_ShouldKeepIt", FreeIp_WhenProposedAddressIsFree_ShouldKeepIt),
            ("IpRefusal_WhenFreeInTheNetwork_ShouldAccept", IpRefusal_WhenFreeInTheNetwork_ShouldAccept),
            ("IpRefusal_WhenOutsideTheNetwork_ShouldNameTheNetwork", IpRefusal_WhenOutsideTheNetwork_ShouldNameTheNetwork),
            ("NetValue_WhenTagKept_ShouldWriteIt", NetValue_WhenTagKept_ShouldWriteIt),
            ("LeastLoaded_WhenNodesDiffer_ShouldTakeTheOnlineNodeWithTheMostFreeRam", LeastLoaded_WhenNodesDiffer_ShouldTakeTheOnlineNodeWithTheMostFreeRam),
            ("ProposeVmId_WhenIpOnAVnetOfTheDestination_ShouldTakeTheNumberFromTheIp", ProposeVmId_WhenIpOnAVnetOfTheDestination_ShouldTakeTheNumberFromTheIp),
            ("ProposeVmId_WhenNoRuleAndOwnNumberFree_ShouldKeepIt", ProposeVmId_WhenNoRuleAndOwnNumberFree_ShouldKeepIt),
            ("ProposeVmId_WhenOwnNumberTakenAndNoRule_ShouldGiveTheFirstFreeOne", ProposeVmId_WhenOwnNumberTakenAndNoRule_ShouldGiveTheFirstFreeOne),
            ("ProposeVmId_WhenNumberFromTheIpIsTaken_ShouldFallBackToTheOwnNumber", ProposeVmId_WhenNumberFromTheIpIsTaken_ShouldFallBackToTheOwnNumber));

        void KeptCopy_WhenVmIsTheOriginalOrTheReturnedCopy_ShouldFindItsRelocation()
        {
            RelocationDto Moved(RelocationState state) => new()
            {
                SourceId = "lyon", SourceName = "Lyon Lab", VmId = 220064, TargetVmId = 120064, Name = "t1-clone", DestinationId = "paris",
                DestinationName = "Paris DC1", State = state, KeptOnSource = state == RelocationState.Done
            };
            Assert.Multiple(() =>
            {
                Assert.That(RelocationRules.KeptCopy([Moved(RelocationState.Done)], "lyon", 220064)?.DestinationName, Is.EqualTo("Paris DC1"));
                Assert.That(RelocationRules.KeptCopy([Moved(RelocationState.Done)], "paris", 120064), Is.Null);
                Assert.That(RelocationRules.KeptCopy([Moved(RelocationState.Returned)], "paris", 120064), Is.Not.Null);
                Assert.That(RelocationRules.KeptCopy([Moved(RelocationState.Done)], "lyon", 220061), Is.Null);
            });
        }

        void VmIdRefusal_WhenTakenOutOfRangeOrTwice_ShouldSayWhy()
        {
            var owners = new Dictionary<int, string> { [200] = "dns-01" };
            Assert.Multiple(() =>
            {
                Assert.That(RelocationRules.VmIdRefusal(200, "Paris DC1", owners, null),
                    Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Relocation_VmId_Taken, 200, "Paris DC1", "dns-01")));
                Assert.That(RelocationRules.VmIdRefusal(99, "Paris DC1", owners, null),
                    Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Relocation_VmId_Range, 100, 999_999_999)));
                Assert.That(RelocationRules.VmIdRefusal(150, "Paris DC1", owners, "acme-app-01"),
                    Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Relocation_VmId_Twice, 150, "acme-app-01")));
                Assert.That(RelocationRules.VmIdRefusal(150, "Paris DC1", owners, null), Is.Null);
            });
        }

        void IpRefusal_WhenReservedOrInvalidOrTwice_ShouldRefuse()
        {
            var none = new Dictionary<string, string>();
            Assert.Multiple(() =>
            {
                Assert.That(RelocationRules.IpRefusal("10.40.0.255", "10.40.0.0/24", null, VmIpRange.Default, "Lyon", none, null), Is.EqualTo(Messages.Relocation_Ip_Reserved));
                Assert.That(RelocationRules.IpRefusal("10.40.0.1", "10.40.0.0/24", "10.40.0.1", VmIpRange.Default, "Lyon", none, null), Is.EqualTo(Messages.Relocation_Ip_Reserved));
                Assert.That(RelocationRules.IpRefusal("10.40.0", "10.40.0.0/24", null, VmIpRange.Default, "Lyon", none, null), Is.EqualTo(Messages.Relocation_Ip_Invalid));
                Assert.That(RelocationRules.IpRefusal("", "10.40.0.0/24", null, VmIpRange.Default, "Lyon", none, null), Is.EqualTo(Messages.Relocation_Ip_Required));
                Assert.That(RelocationRules.IpRefusal("10.40.0.9", "10.40.0.0/24", null, VmIpRange.Default, "Lyon", none, "app-03"), Does.Contain("app-03"));
                Assert.That(RelocationRules.IpRefusal("10.40.0.9", null, null, VmIpRange.Default, "Lyon", none, null), Is.EqualTo(Messages.Relocation_Ip_NoNetwork));
            });
        }

        void FreeIp_WhenProposedAddressIsTaken_ShouldTakeTheFirstFreeOne()
        {
            var taken = new HashSet<string> { "10.40.0.21", "10.40.0.2", "10.40.0.3" };
            Assert.Multiple(() =>
            {
                Assert.That(RelocationRules.FreeIp("10.40.0.21", "10.40.0.0/24", "10.40.0.1", VmIpRange.Default, taken), Is.EqualTo("10.40.0.4"));
                Assert.That(RelocationRules.FreeIp(null, "10.40.0.0/24", "10.40.0.1", VmIpRange.Default, taken), Is.EqualTo("10.40.0.4"), "rien de proposé");
                Assert.That(RelocationRules.FreeIp("10.40.0.1", "10.40.0.0/24", "10.40.0.1", VmIpRange.Default, taken), Is.EqualTo("10.40.0.4"), "passerelle");
                Assert.That(RelocationRules.FreeIp("10.30.0.9", "10.40.0.0/24", null, VmIpRange.Default, taken), Is.EqualTo("10.40.0.4"), "hors du réseau ; .1 sous la borne");
            });
        }

        void ReminderDue_WhenKeptAndDateReached_ShouldRemind()
        {
            var now = new DateTimeOffset(2026, 10, 28, 9, 0, 0, TimeSpan.Zero);
            Assert.Multiple(() =>
            {
                Assert.That(RelocationRules.ReminderDue(now, RelocationState.Done, now.AddMinutes(-1)), Is.True);
                Assert.That(RelocationRules.ReminderDue(now, RelocationState.Done, now.AddMinutes(1)), Is.False);
                Assert.That(RelocationRules.ReminderDue(now, RelocationState.Deleted, now.AddDays(-1)), Is.False);
                Assert.That(RelocationRules.ReminderDue(now, RelocationState.Returned, now.AddDays(-1)), Is.True);
            });
        }

        void FreeIp_WhenTheRangeIsNarrowed_ShouldStayInsideIt()
        {
            var full = Enumerable.Range(50, 100).Select(o => $"10.40.0.{o}").ToHashSet();
            Assert.Multiple(() =>
            {
                Assert.That(RelocationRules.FreeIp("10.40.0.21", "10.40.0.0/24", "10.40.0.1", new VmIpRange(50, 149), new HashSet<string> { "10.40.0.50" }),
                    Is.EqualTo("10.40.0.51"), "21 sous 50, 50 pris");
                Assert.That(RelocationRules.FreeIp("10.40.0.200", "10.40.0.0/24", "10.40.0.1", new VmIpRange(50, 149), new HashSet<string>()), Is.EqualTo("10.40.0.50"));
                Assert.That(RelocationRules.FreeIp(null, "10.40.0.0/24", "10.40.0.1", new VmIpRange(50, 149), full), Is.Null, "plage pleine : rien hors d'elle");
            });
        }

        void Choose_WhenNeitherDirectNorPbs_ShouldGiveTheShortReason()
        {
            var (mode, reason, detail) = RelocationRules.Choose(true, null, "jeton sans droit", false);

            Assert.Multiple(() =>
            {
                Assert.That(mode, Is.Null);
                Assert.That(reason, Is.EqualTo(Messages.Relocation_Reason_None));
                Assert.That(detail, Does.StartWith("jeton sans droit"));
            });
        }

        void MapNic_WhenVnetVlanExistsAtDestination_ShouldKeepTheVlanOnItsVnet()
        {
            var nic = RelocationRules.MapNic(new GuestNetwork { Key = "net0", Bridge = "vnet20" }, new RelocationNicAddress("10.20.0.12", 24, true), _ParisVnets, _Lyon);

            Assert.Multiple(() =>
            {
                Assert.That(nic.Present, Is.True);
                Assert.That(nic.Vlan, Is.EqualTo(20));
                Assert.That(nic.TargetNetwork, Is.EqualTo("vnet20-lyon"));
            });
        }

        void MapNic_WhenVlanMissingAtDestination_ShouldAskForANetwork()
        {
            var nic = RelocationRules.MapNic(new GuestNetwork { Key = "net0", Bridge = "vnet30" }, new RelocationNicAddress("10.30.0.21", 24, true), _ParisVnets, _Lyon);

            Assert.Multiple(() =>
            {
                Assert.That(nic.Present, Is.False);
                Assert.That(nic.Vlan, Is.EqualTo(30));
                Assert.That(nic.Ip, Is.EqualTo("10.30.0.21"));
            });
        }

        void BridgeMap_WhenBridgesChange_ShouldPairEachSource()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RelocationRules.BridgeMap([("vnet20", "vnet20-lyon"), ("vnet30", "vnet40-lyon"), ("vnet20", "other")]),
                    Is.EqualTo("vnet20:vnet20-lyon,vnet30:vnet40-lyon"));
                Assert.That(RelocationRules.BridgeMap([("vmbr0", "vmbr0")]), Is.EqualTo("1"));
                Assert.That(RelocationRules.BridgeMap([]), Is.EqualTo("1"));
            });
        }

        void Estimate_WhenDisksKnown_ShouldCountBackupRestoreAndStart()
        {
            var estimate = RelocationRules.Estimate(36_000_000_000, 100);

            Assert.Multiple(() =>
            {
                Assert.That(estimate, Is.EqualTo(new RelocationEstimateDto(6, 9, 1)));
                Assert.That(estimate.Total, Is.EqualTo(16));
                Assert.That(RelocationRules.Estimate(0, 100), Is.EqualTo(new RelocationEstimateDto(1, 1, 1)));
            });
        }

        void Endpoint_WhenFingerprintAndOtherPort_ShouldWriteTheRealFormat()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RelocationRules.Endpoint("172.22.0.12", 8006, "wilco@pve!wilco", "secret", null),
                    Is.EqualTo("apitoken=PVEAPIToken=wilco@pve!wilco=secret,host=172.22.0.12"));
                Assert.That(RelocationRules.Endpoint("172.22.0.12", 443, "a@pve!b", "s", " AA:BB "),
                    Is.EqualTo("apitoken=PVEAPIToken=a@pve!b=s,host=172.22.0.12,fingerprint=AA:BB,port=443"));
            });
        }

        void ProposeIp_WhenTheEndingIsOutsideTheRange_ShouldProposeNothing()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RelocationRules.ProposeIp("10.30.0.21", "10.40.0.0/24", "10.40.0.1", new VmIpRange(50, 149)), Is.Null, "21 sous 50");
                Assert.That(RelocationRules.ProposeIp("10.30.0.200", "10.40.0.0/24", "10.40.0.1", new VmIpRange(50, 149)), Is.Null, "200 au-delà de 149");
                Assert.That(RelocationRules.ProposeIp("10.30.0.61", "10.40.0.0/24", "10.40.0.1", new VmIpRange(50, 149)), Is.EqualTo("10.40.0.61"));
            });
        }

        void Fingerprint_WhenProxyCertificatePresent_ShouldPreferIt()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RelocationRules.Fingerprint([("pve-root-ca.pem", "CA"), ("pve-ssl.pem", "SSL"), ("pveproxy-ssl.pem", "PROXY")]), Is.EqualTo("PROXY"));
                Assert.That(RelocationRules.Fingerprint([("pve-root-ca.pem", "CA"), ("pve-ssl.pem", "SSL")]), Is.EqualTo("SSL"));
                Assert.That(RelocationRules.Fingerprint([]), Is.Null);
            });
        }

        void Parallelism_WhenAskedTooMuch_ShouldStayWithinTheCapAndTheCount()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RelocationRules.Parallelism(5, 3, 10), Is.EqualTo(3));
                Assert.That(RelocationRules.Parallelism(5, 3, 2), Is.EqualTo(2));
                Assert.That(RelocationRules.Parallelism(0, 3, 2), Is.EqualTo(1));
            });
        }

        void TargetVolume_WhenBackupOnTheSourceStorage_ShouldPointToTheTargetStorage()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RelocationRules.TargetVolume("pbs:backup/vm/120/2026-10-21T12:00:00Z", "pbs", "pbs-commun"),
                    Is.EqualTo("pbs-commun:backup/vm/120/2026-10-21T12:00:00Z"));
                Assert.That(RelocationRules.TargetVolume("pbs2:backup/vm/120/x", "pbs", "pbs-commun"), Is.Null);
            });
        }

        void ProposeIp_WhenNewNetwork_ShouldKeepTheHostPart()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RelocationRules.ProposeIp("10.30.0.21", "10.40.0.0/24", "10.40.0.1", VmIpRange.Default), Is.EqualTo("10.40.0.21"));
                Assert.That(RelocationRules.ProposeIp("10.30.0.21", "172.16.4.0/22", null, VmIpRange.Default), Is.EqualTo("172.16.4.21"));
            });
        }

        void FreeIp_WhenNetworkIsFullOrUnreadable_ShouldProposeNothing()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RelocationRules.FreeIp(null, "10.40.0.0/30", "10.40.0.1", VmIpRange.Default, new HashSet<string> { "10.40.0.2" }), Is.Null);
                Assert.That(RelocationRules.FreeIp("10.40.0.5", "pas un réseau", null, VmIpRange.Default, new HashSet<string>()), Is.Null);
            });
        }

        void IpConfig_WhenGatewayKnown_ShouldWriteBoth()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RelocationRules.IpConfig("10.40.0.21", 24, "10.40.0.1"), Is.EqualTo("ip=10.40.0.21/24,gw=10.40.0.1"));
                Assert.That(RelocationRules.IpConfig("10.40.0.21", 24, null), Is.EqualTo("ip=10.40.0.21/24"));
            });
        }

        void FirstFreeVmId_WhenLowNumbersTaken_ShouldStartFrom100() =>
            Assert.Multiple(() =>
            {
                Assert.That(RelocationRules.FirstFreeVmId(new HashSet<int>()), Is.EqualTo(100));
                Assert.That(RelocationRules.FirstFreeVmId(new HashSet<int> { 100, 101, 103 }), Is.EqualTo(102));
            });

        void CommonPbs_WhenSameServerDatastoreAndNamespace_ShouldPairTheStorages()
        {
            var pair = RelocationRules.CommonPbs(
                [new RelocationPbsStorage("pbs", "PBS.example.com", "backups", "commun"), new RelocationPbsStorage("pbs-local", "other", "backups", null)],
                [new RelocationPbsStorage("pbs-commun", "pbs.example.com ", "backups", "/commun/")]);

            Assert.That(pair, Is.EqualTo(("pbs", "pbs-commun")));
        }

        void DirectRefusal_WhenTokenLacksIncoming_ShouldNameTheMissingPrivilege()
        {
            var refusal = RelocationRules.DirectRefusal("Lyon", new HashSet<string> { "VM.Allocate" }, new HashSet<string> { "VM.Allocate" });

            Assert.That(refusal, Does.Contain("Sys.Incoming").And.Contain("Lyon"));
        }

        void MapNic_WhenTaggedBridgeAndVlanSeenAtDestination_ShouldKeepTheBridgeAndTag()
        {
            var nic = RelocationRules.MapNic(new GuestNetwork { Key = "net0", Bridge = "vmbr0", VlanTag = 50 }, new RelocationNicAddress(null, null, false), [], _Lyon);

            Assert.That((nic.Present, nic.TargetNetwork), Is.EqualTo((true, "vmbr0")));
        }

        void NicAddress_WhenCloudInitIpConfig_ShouldReadItsAddressAndPrefix()
        {
            var config = new Dictionary<string, string> { ["net0"] = "virtio=BC:24:11:00:00:01,bridge=vnet30", ["ipconfig0"] = "ip=10.30.0.21/24,gw=10.30.0.1" };

            Assert.That(RelocationRules.NicAddress(GuestType.Qemu, config, "net0", true, null), Is.EqualTo(new RelocationNicAddress("10.30.0.21", 24, true)));
        }

        void CommonPbs_WhenNamespacesDiffer_ShouldFindNothing() =>
            Assert.That(RelocationRules.CommonPbs([new RelocationPbsStorage("pbs", "pbs", "backups", "pve-paris")],
                [new RelocationPbsStorage("pbs", "pbs", "backups", "pve-lyon")]), Is.Null);

        void CommonPbs_WhenDisabled_ShouldIgnoreTheStorage() =>
            Assert.That(RelocationRules.CommonPbs([new RelocationPbsStorage("pbs", "pbs", "backups", null, Port: 8007)],
                [new RelocationPbsStorage("pbs", "pbs", "backups", null, Port: 8008)]), Is.Null, "another server behind the same name");
            Assert.That(RelocationRules.CommonPbs([new RelocationPbsStorage("pbs", "pbs", "backups", null, Port: 8007, Fingerprint: "AA:01")],
                [new RelocationPbsStorage("pbs", "pbs", "backups", null, Fingerprint: "aa:01")]), Is.Not.Null, "default port, same certificate");
            Assert.That(RelocationRules.CommonPbs([new RelocationPbsStorage("pbs", "pbs", "backups", null, Fingerprint: "AA:01")],
                [new RelocationPbsStorage("pbs", "pbs", "backups", null, Fingerprint: "AA:02")]), Is.Null, "another certificate");
            Assert.That(RelocationRules.CommonPbs([new RelocationPbsStorage("pbs", "pbs", "backups", null, EncryptionKey: "11:22")],
                [new RelocationPbsStorage("pbs", "pbs", "backups", null)]), Is.Null, "backups encrypted with a key that the arrival does not have");
            Assert.That(RelocationRules.CommonPbs([new RelocationPbsStorage("pbs", "pbs", "backups", null, Enabled: false)],
                [new RelocationPbsStorage("pbs", "pbs", "backups", null)]), Is.Null);

        void MapNic_WhenTaggedBridgeButVlanUnknown_ShouldAskForANetwork() =>
            Assert.That(RelocationRules.MapNic(new GuestNetwork { Key = "net0", Bridge = "vmbr0", VlanTag = 60 }, new RelocationNicAddress(null, null, false), [], _Lyon).Present,
                Is.False);

        void MapNic_WhenUntaggedBridgeExists_ShouldKeepIt() =>
            Assert.That(RelocationRules.MapNic(new GuestNetwork { Key = "net0", Bridge = "vmbr0" }, new RelocationNicAddress(null, null, false), [], _Lyon).TargetNetwork,
                Is.EqualTo("vmbr0"));

        void NicAddress_WhenNoCloudInit_ShouldTakeTheAgentAddressToChangeByHand() =>
            Assert.That(RelocationRules.NicAddress(GuestType.Qemu, new Dictionary<string, string> { ["net0"] = "virtio=BC:24:11:00:00:01,bridge=vnet30" }, "net0", false,
                "10.30.0.33"), Is.EqualTo(new RelocationNicAddress("10.30.0.33", null, false)));

        void NicAddress_WhenContainer_ShouldReadTheCardAddress() =>
            Assert.That(RelocationRules.NicAddress(GuestType.Lxc, new Dictionary<string, string> { ["net0"] = "name=eth0,bridge=vnet30,ip=10.30.0.40/24,gw=10.30.0.1" },
                "net0", false, null), Is.EqualTo(new RelocationNicAddress("10.30.0.40", 24, true)));

        void IpRefusal_WhenTaken_ShouldSayWhoHoldsIt() =>
            Assert.That(RelocationRules.IpRefusal("10.40.0.5", "10.40.0.0/24", "10.40.0.1", VmIpRange.Default, "Lyon", new Dictionary<string, string> { ["10.40.0.5"] = "dns-lyon" }, null),
                Does.Contain("dns-lyon").And.Contain("Lyon"));

        void NetValue_WhenVmMovesToAVnet_ShouldChangeTheBridgeDropTheTagAndKeepTheRest() =>
            Assert.That(RelocationRules.NetValue("virtio=BC:24:11:00:00:01,bridge=vmbr0,firewall=1,tag=30", "vnet40-lyon", null),
                Is.EqualTo("virtio=BC:24:11:00:00:01,bridge=vnet40-lyon,firewall=1"));

        void NetValue_WhenContainerGetsANewAddress_ShouldWriteTheAddressAndGateway() =>
            Assert.That(RelocationRules.NetValue("name=eth0,bridge=vnet30,hwaddr=BC:24:11:00:00:02,ip=10.30.0.40/24,gw=10.30.0.1,type=veth", "vnet40-lyon", null,
                "10.40.0.40/24", "10.40.0.1"), Is.EqualTo("name=eth0,bridge=vnet40-lyon,hwaddr=BC:24:11:00:00:02,ip=10.40.0.40/24,type=veth,gw=10.40.0.1"));

        void DirectRefusal_WhenTokenHasIncomingAndAllocate_ShouldAllowTheDirectLink() =>
            Assert.That(RelocationRules.DirectRefusal("Lyon", _Full, new HashSet<string>()), Is.Null);

        void DirectRefusal_WhenTokenLacksAllocateOnVms_ShouldRefuse() =>
            Assert.That(RelocationRules.DirectRefusal("Lyon", new HashSet<string> { "Sys.Incoming" }, new HashSet<string>()), Does.Contain("VM.Allocate"));

        void Choose_WhenDirectAllowed_ShouldPreferTheDirectLink() =>
            Assert.That(RelocationRules.Choose(true, null, null, true).Mode, Is.EqualTo(RelocationMode.Direct));

        void Choose_WhenNoDirectButCommonPbs_ShouldGoThroughThePbs() =>
            Assert.That(RelocationRules.Choose(true, null, "jeton sans droit", true).Mode, Is.EqualTo(RelocationMode.Pbs));

        void Choose_WhenNoRightToCreate_ShouldRefuseBeforeAnything() =>
            Assert.That(RelocationRules.Choose(false, null, null, true).Reason, Is.EqualTo(Messages.Relocation_Reason_NoRight));

        void OutOfSubnet_ShouldCompareOnlyReadableIpv4(string? ip, string? network, bool expected) =>
            Assert.That(RelocationRules.OutOfSubnet(ip, network), Is.EqualTo(expected));

        void NicAddress_WhenDhcp_ShouldHaveNoAddress() =>
            Assert.That(RelocationRules.NicAddress(GuestType.Qemu, new Dictionary<string, string> { ["ipconfig0"] = "ip=dhcp" }, "net0", true, null).Ip, Is.Null);

        void ProposeIp_WhenItLandsOnTheGateway_ShouldProposeNothing() =>
            Assert.That(RelocationRules.ProposeIp("10.30.0.1", "10.40.0.0/24", "10.40.0.1", VmIpRange.Default), Is.Null);

        void IpRefusal_WhenTheEndingIsOutsideTheRange_ShouldGiveTheRange(string ip, string? expected) =>
            Assert.That(RelocationRules.IpRefusal(ip, "10.40.0.0/24", "10.40.0.1", new VmIpRange(50, 149), "Lyon", new Dictionary<string, string>(), null), Is.EqualTo(expected));

        void FreeIp_WhenProposedAddressIsFree_ShouldKeepIt() =>
            Assert.That(RelocationRules.FreeIp("10.40.0.21", "10.40.0.0/24", "10.40.0.1", VmIpRange.Default, new HashSet<string> { "10.40.0.2" }), Is.EqualTo("10.40.0.21"));

        void IpRefusal_WhenFreeInTheNetwork_ShouldAccept() =>
            Assert.That(RelocationRules.IpRefusal("10.40.0.21", "10.40.0.0/24", "10.40.0.1", VmIpRange.Default, "Lyon", new Dictionary<string, string>(), null), Is.Null);

        void IpRefusal_WhenOutsideTheNetwork_ShouldNameTheNetwork() =>
            Assert.That(RelocationRules.IpRefusal("10.30.0.33", "10.40.0.0/24", null, VmIpRange.Default, "Lyon", new Dictionary<string, string>(), null), Does.Contain("10.40.0.0/24"));

        void NetValue_WhenTagKept_ShouldWriteIt() =>
            Assert.That(RelocationRules.NetValue("virtio=BC:24:11:00:00:01,bridge=vmbr1", "vmbr0", 50), Is.EqualTo("virtio=BC:24:11:00:00:01,bridge=vmbr0,tag=50"));

        // Never a node without KVM for a VM (pve2, the freest, has none); only nodes without KVM: none.
        void LeastLoaded_WhenNodesDiffer_ShouldTakeTheOnlineNodeWithTheMostFreeRam() =>
            Assert.Multiple(() =>
            {
                Assert.That(RelocationRules.LeastLoaded([("pve1", true, 40, 64), ("pve2", true, 10, 64), ("pve3", false, 0, 64)]), Is.EqualTo("pve2"));
                Assert.That(RelocationRules.LeastLoaded([("pve1", true, 40, 64), ("pve2", true, 10, 64)], new HashSet<string> { "pve2" }), Is.EqualTo("pve1"));
                Assert.That(RelocationRules.LeastLoaded([("pve2", true, 10, 64)], new HashSet<string> { "pve2" }), Is.Null);
            });

        void ProposeVmId_WhenIpOnAVnetOfTheDestination_ShouldTakeTheNumberFromTheIp() =>
            Assert.That(RelocationRules.ProposeVmId(101, "10.0.120.10", Vnet20, new HashSet<int> { 101 }), Is.EqualTo(((int?)120010, RelocationVmIdOrigin.Rule)));

        void ProposeVmId_WhenNoRuleAndOwnNumberFree_ShouldKeepIt() =>
            Assert.That(RelocationRules.ProposeVmId(101, "10.9.9.9", Vnet20, new HashSet<int> { 100 }), Is.EqualTo(((int?)101, RelocationVmIdOrigin.Same)));

        void ProposeVmId_WhenOwnNumberTakenAndNoRule_ShouldGiveTheFirstFreeOne() =>
            Assert.That(RelocationRules.ProposeVmId(101, null, null, new HashSet<int> { 100, 101, 102 }), Is.EqualTo(((int?)103, RelocationVmIdOrigin.FirstFree)));

        void ProposeVmId_WhenNumberFromTheIpIsTaken_ShouldFallBackToTheOwnNumber() =>
            Assert.That(RelocationRules.ProposeVmId(101, "10.0.120.10", Vnet20, new HashSet<int> { 120010 }), Is.EqualTo(((int?)101, RelocationVmIdOrigin.Same)));
    }

    // ------------------------------------------------------------------ number at the destination

    private static readonly RelocationNetworkDto Vnet20 = new() { Name = "vnet20", Tag = 20, Network = "10.0.120.0/24", Gateway = "10.0.120.1" };
}
