using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>Hardware of a host through its management card: families, versions, catalog, table rows, address, power, tasks, entered card.</summary>
[TestFixture]
public sealed class NodeHardwareRulesTests
{
    private const string Catalog = "BIOS|2.21.0|http://depot.example.com/bios-2.21.0.exe; PERC|52.30.0|http://depot.example.com/perc-52.30.0.exe\n"
                                   + "Remote Access Controller|7.10.30|http://depot.example.com/idrac.exe;Broadcom|22.5.7;Disk|J004";

    private static readonly FirmwareItem[] _Dell =
    [
        new("/redfish/v1/UpdateService/FirmwareInventory/Installed-159-2.19.1", "BIOS", "2.19.1", true),
        new("/redfish/v1/UpdateService/FirmwareInventory/Previous-159-2.15.0", "BIOS", "2.15.0", true),
        new("/redfish/v1/UpdateService/FirmwareInventory/Installed-25227-7.10.30.00", "Integrated Dell Remote Access Controller", "7.10.30.00", true),
        new("/redfish/v1/UpdateService/FirmwareInventory/Installed-101548-52.26.0-5179", "PERC H755 Front", "52.26.0-5179", true),
        new("/redfish/v1/UpdateService/FirmwareInventory/Installed-108255-22.5.7", "Broadcom Adv. Dual 25Gb Ethernet", "22.5.7", true),
        new("/redfish/v1/UpdateService/FirmwareInventory/Installed-104390-J004__Disk.Bay.0", "Disk 0 in Backplane 1 of RAID Controller in Slot 1", "J004", true),
        new("/redfish/v1/UpdateService/FirmwareInventory/Installed-104390-J004__Disk.Bay.1", "Disk 1 in Backplane 1 of RAID Controller in Slot 1", "J004", true),
        new("/redfish/v1/UpdateService/FirmwareInventory/Installed-1-1.0", "Dell OS Driver Pack", "24.03.01", true)
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("CategoryOf_WhenNameRead_ShouldFindItsFamily", CategoryOf_WhenNameRead_ShouldFindItsFamily),
            ("Compare_WhenVersionsGiven_ShouldCompareTheirNumbers", Compare_WhenVersionsGiven_ShouldCompareTheirNumbers),
            ("TaskOutcome_WhenTaskRead_ShouldSayItsIssue", TaskOutcome_WhenTaskRead_ShouldSayItsIssue),
            ("RootOf_WhenAddressGiven_ShouldGiveTheRedfishRoot", RootOf_WhenAddressGiven_ShouldGiveTheRedfishRoot),
            ("CatalogError_WhenAnEntryCannotBeRead_ShouldNameIt", CatalogError_WhenAnEntryCannotBeRead_ShouldNameIt),
            ("IpmiEndpointOf_WhenAddressUnreadable_ShouldRefuseIt", IpmiEndpointOf_WhenAddressUnreadable_ShouldRefuseIt),
            ("Validate_WhenPasswordKeptButProtocolChanges_ShouldAskToTypeItAgain", Validate_WhenPasswordKeptButProtocolChanges_ShouldAskToTypeItAgain),
            ("Rows_WhenDellInventoryRead_ShouldGiveOneLinePerFamilyWithoutPreviousVersions", Rows_WhenDellInventoryRead_ShouldGiveOneLinePerFamilyWithoutPreviousVersions),
            ("Validate_WhenIpmiCard_ShouldCheckItsAddressAndProtocolLimits", Validate_WhenIpmiCard_ShouldCheckItsAddressAndProtocolLimits),
            ("AddressValid_WhenKindGiven_ShouldReadTheAddressOfThatProtocol", AddressValid_WhenKindGiven_ShouldReadTheAddressOfThatProtocol),
            ("PowerCycleRefusal_WhenTheNodeIsAbsentOrOnline_ShouldRefuseAForcedRestart", PowerCycleRefusal_WhenTheNodeIsAbsentOrOnline_ShouldRefuseAForcedRestart),
            ("CanPowerOff_WhenOnAndGracefulShutdownOffered_ShouldBeTrue", CanPowerOff_WhenOnAndGracefulShutdownOffered_ShouldBeTrue),
            ("Resolve_WhenLinkUnderTheRoot_ShouldKeepTheAddressPrefix", Resolve_WhenLinkUnderTheRoot_ShouldKeepTheAddressPrefix),
            ("CanPowerOn_WhenOffAndOnOffered_ShouldBeTrue", CanPowerOn_WhenOffAndOnOffered_ShouldBeTrue),
            ("ParseCatalog_WhenLinesOrSemicolons_ShouldReadEachEntryWithItsOptionalImage", ParseCatalog_WhenLinesOrSemicolons_ShouldReadEachEntryWithItsOptionalImage),
            ("Validate_WhenPasswordKeptForAnotherAddress_ShouldAskToTypeItAgain", Validate_WhenPasswordKeptForAnotherAddress_ShouldAskToTypeItAgain),
            ("RestartType_WhenGracefulNotOffered_ShouldForce", RestartType_WhenGracefulNotOffered_ShouldForce),
            ("Rows_WhenOutdatedWithoutImage_ShouldNotOfferTheUpdate", Rows_WhenOutdatedWithoutImage_ShouldNotOfferTheUpdate),
            ("ItemsOf_WhenRowKeyGiven_ShouldGiveAllItsComponents", ItemsOf_WhenRowKeyGiven_ShouldGiveAllItsComponents),
            ("Find_WhenSeveralEntriesMatch_ShouldTakeTheLongest", Find_WhenSeveralEntriesMatch_ShouldTakeTheLongest),
            ("Rows_WhenComponentNotUpdateable_ShouldNotOfferTheUpdate", Rows_WhenComponentNotUpdateable_ShouldNotOfferTheUpdate),
            ("Rows_WhenManyNamesOnALine_ShouldKeepTheFirstAndCountTheOthers", Rows_WhenManyNamesOnALine_ShouldKeepTheFirstAndCountTheOthers),
            ("Validate_WhenCardComplete_ShouldAccept", Validate_WhenCardComplete_ShouldAccept),
            ("StatusOf_WhenNoLatestVersion_ShouldBeUnknown", StatusOf_WhenNoLatestVersion_ShouldBeUnknown),
            ("SettingRules_WhenCatalogEntryCannotBeRead_ShouldRefuseTheSetting", SettingRules_WhenCatalogEntryCannotBeRead_ShouldRefuseTheSetting),
            ("""Resolve_WhenLinkLeavesTheCard_ShouldRefuseIt ("http://evil.example.com/redfish/v1/Systems")""", () => Resolve_WhenLinkLeavesTheCard_ShouldRefuseIt("http://evil.example.com/redfish/v1/Systems")),
            ("""Resolve_WhenLinkLeavesTheCard_ShouldRefuseIt ("/admin")""", () => Resolve_WhenLinkLeavesTheCard_ShouldRefuseIt("/admin")),
            ("""Resolve_WhenLinkLeavesTheCard_ShouldRefuseIt ("/redfish/v1/../../etc")""", () => Resolve_WhenLinkLeavesTheCard_ShouldRefuseIt("/redfish/v1/../../etc")),
            ("Resolve_WhenLinkLeavesTheCard_ShouldRefuseIt (null)", () => Resolve_WhenLinkLeavesTheCard_ShouldRefuseIt(null)),
            ("""PowerOf_WhenPowerStateRead_ShouldMapIt ("On", HostPowerState.On)""", () => PowerOf_WhenPowerStateRead_ShouldMapIt("On", HostPowerState.On)),
            ("""PowerOf_WhenPowerStateRead_ShouldMapIt ("off", HostPowerState.Off)""", () => PowerOf_WhenPowerStateRead_ShouldMapIt("off", HostPowerState.Off)),
            ("""PowerOf_WhenPowerStateRead_ShouldMapIt ("PoweringOn", HostPowerState.PoweringOn)""", () => PowerOf_WhenPowerStateRead_ShouldMapIt("PoweringOn", HostPowerState.PoweringOn)),
            ("""PowerOf_WhenPowerStateRead_ShouldMapIt ("Paused", HostPowerState.Unknown)""", () => PowerOf_WhenPowerStateRead_ShouldMapIt("Paused", HostPowerState.Unknown)),
            ("PowerOf_WhenPowerStateRead_ShouldMapIt (null, HostPowerState.Unknown)", () => PowerOf_WhenPowerStateRead_ShouldMapIt(null, HostPowerState.Unknown)),
            ("""Validate_WhenFieldMissingOrUnreadable_ShouldRefuse ("", "root", "pw")""", () => Validate_WhenFieldMissingOrUnreadable_ShouldRefuse("", "root", "pw")),
            ("""Validate_WhenFieldMissingOrUnreadable_ShouldRefuse ("ftp://bmc", "root", "pw")""", () => Validate_WhenFieldMissingOrUnreadable_ShouldRefuse("ftp://bmc", "root", "pw")),
            ("""Validate_WhenFieldMissingOrUnreadable_ShouldRefuse ("10.0.9.14", "", "pw")""", () => Validate_WhenFieldMissingOrUnreadable_ShouldRefuse("10.0.9.14", "", "pw")),
            ("""Validate_WhenFieldMissingOrUnreadable_ShouldRefuse ("10.0.9.14", "root", "")""", () => Validate_WhenFieldMissingOrUnreadable_ShouldRefuse("10.0.9.14", "root", "")),
            ("""IpmiEndpointOf_WhenAddressGiven_ShouldGiveHostAndUdpPort ("10.0.9.14", "10.0.9.14", 623)""", () => IpmiEndpointOf_WhenAddressGiven_ShouldGiveHostAndUdpPort("10.0.9.14", "10.0.9.14", 623)),
            ("""IpmiEndpointOf_WhenAddressGiven_ShouldGiveHostAndUdpPort (" bmc1.example.com ", "bmc1.example.com", 623)""", () => IpmiEndpointOf_WhenAddressGiven_ShouldGiveHostAndUdpPort(" bmc1.example.com ", "bmc1.example.com", 623)),
            ("""IpmiEndpointOf_WhenAddressGiven_ShouldGiveHostAndUdpPort ("10.0.9.14:6230", "10.0.9.14", 6230)""", () => IpmiEndpointOf_WhenAddressGiven_ShouldGiveHostAndUdpPort("10.0.9.14:6230", "10.0.9.14", 6230)),
            ("""IpmiEndpointOf_WhenAddressGiven_ShouldGiveHostAndUdpPort ("[fd00::14]:6230", "fd00::14", 6230)""", () => IpmiEndpointOf_WhenAddressGiven_ShouldGiveHostAndUdpPort("[fd00::14]:6230", "fd00::14", 6230)),
            ("""IpmiEndpointOf_WhenAddressGiven_ShouldGiveHostAndUdpPort ("fd00::14", "fd00::14", 623)""", () => IpmiEndpointOf_WhenAddressGiven_ShouldGiveHostAndUdpPort("fd00::14", "fd00::14", 623)),
            ("""ConsoleUrl_WhenAddressReadable_ShouldGiveTheWebConsoleOfTheCard (ManagementCardKind.Idrac, "10.0.9.14", "https://10.0.9.14")""", () => ConsoleUrl_WhenAddressReadable_ShouldGiveTheWebConsoleOfTheCard(ManagementCardKind.Idrac, "10.0.9.14", "https://10.0.9.14")),
            ("""ConsoleUrl_WhenAddressReadable_ShouldGiveTheWebConsoleOfTheCard (ManagementCardKind.Ilo, "https://ilo1.example.com:8443/prefix", "https://ilo1.example.com:8443")""", () => ConsoleUrl_WhenAddressReadable_ShouldGiveTheWebConsoleOfTheCard(ManagementCardKind.Ilo, "https://ilo1.example.com:8443/prefix", "https://ilo1.example.com:8443")),
            ("""ConsoleUrl_WhenAddressReadable_ShouldGiveTheWebConsoleOfTheCard (ManagementCardKind.Ipmi, "10.0.9.14:6230", "https://10.0.9.14")""", () => ConsoleUrl_WhenAddressReadable_ShouldGiveTheWebConsoleOfTheCard(ManagementCardKind.Ipmi, "10.0.9.14:6230", "https://10.0.9.14")),
            ("""ConsoleUrl_WhenAddressReadable_ShouldGiveTheWebConsoleOfTheCard (ManagementCardKind.Ipmi, "fd00::14", "https://[fd00::14]")""", () => ConsoleUrl_WhenAddressReadable_ShouldGiveTheWebConsoleOfTheCard(ManagementCardKind.Ipmi, "fd00::14", "https://[fd00::14]")),
            ("""ConsoleUrl_WhenAddressUnreadable_ShouldBeNull (ManagementCardKind.Redfish, "")""", () => ConsoleUrl_WhenAddressUnreadable_ShouldBeNull(ManagementCardKind.Redfish, "")),
            ("""ConsoleUrl_WhenAddressUnreadable_ShouldBeNull (ManagementCardKind.Ipmi, "https://10.0.9.14")""", () => ConsoleUrl_WhenAddressUnreadable_ShouldBeNull(ManagementCardKind.Ipmi, "https://10.0.9.14")),
            ("IpmiPowerOf_WhenChassisStatusRead_ShouldReadBitZero ((byte)0x01, HostPowerState.On)", () => IpmiPowerOf_WhenChassisStatusRead_ShouldReadBitZero((byte)0x01, HostPowerState.On)),
            ("IpmiPowerOf_WhenChassisStatusRead_ShouldReadBitZero ((byte)0x61, HostPowerState.On)", () => IpmiPowerOf_WhenChassisStatusRead_ShouldReadBitZero((byte)0x61, HostPowerState.On)),
            ("IpmiPowerOf_WhenChassisStatusRead_ShouldReadBitZero ((byte)0x00, HostPowerState.Off)", () => IpmiPowerOf_WhenChassisStatusRead_ShouldReadBitZero((byte)0x00, HostPowerState.Off)),
            ("IpmiPowerOf_WhenChassisStatusRead_ShouldReadBitZero ((byte)0x10, HostPowerState.Off)", () => IpmiPowerOf_WhenChassisStatusRead_ShouldReadBitZero((byte)0x10, HostPowerState.Off)),
            ("ToString_WhenPasswordGiven_ShouldNeverShowIt", ToString_WhenPasswordGiven_ShouldNeverShowIt),
            ("""ShortName_WhenNameGiven_ShouldKeepTheAcronymOrDropFirmware ("Server Platform Services (SPS) Firmware", "SPS")""", () => ShortName_WhenNameGiven_ShouldKeepTheAcronymOrDropFirmware("Server Platform Services (SPS) Firmware", "SPS")),
            ("""ShortName_WhenNameGiven_ShouldKeepTheAcronymOrDropFirmware ("Intel Management Engine Firmware", "Intel Management Engine")""", () => ShortName_WhenNameGiven_ShouldKeepTheAcronymOrDropFirmware("Intel Management Engine Firmware", "Intel Management Engine")),
            ("""ShortName_WhenNameGiven_ShouldKeepTheAcronymOrDropFirmware ("CPLD", "CPLD")""", () => ShortName_WhenNameGiven_ShouldKeepTheAcronymOrDropFirmware("CPLD", "CPLD")),
            ("""ShortName_WhenNameGiven_ShouldKeepTheAcronymOrDropFirmware ("Firmware", "Firmware")""", () => ShortName_WhenNameGiven_ShouldKeepTheAcronymOrDropFirmware("Firmware", "Firmware")),
            ("""ShortName_WhenNameGiven_ShouldKeepTheAcronymOrDropFirmware ("TPM, OS Collector (+1)", "TPM, OS Collector (+1)")""", () => ShortName_WhenNameGiven_ShouldKeepTheAcronymOrDropFirmware("TPM, OS Collector (+1)", "TPM, OS Collector (+1)")),
            ("""SameDestination_WhenTheAddressIsWrittenAnotherWay_ShouldKeepTheHost (ManagementCardKind.Redfish, "10.0.0.5", ManagementCardKind.Redfish, "https://10.0.0.5", true)""", () => SameDestination_WhenTheAddressIsWrittenAnotherWay_ShouldKeepTheHost(ManagementCardKind.Redfish, "10.0.0.5", ManagementCardKind.Redfish, "https://10.0.0.5", true)),
            ("""SameDestination_WhenTheAddressIsWrittenAnotherWay_ShouldKeepTheHost (ManagementCardKind.Redfish, "10.0.0.5", ManagementCardKind.Redfish, "10.0.0.5/", true)""", () => SameDestination_WhenTheAddressIsWrittenAnotherWay_ShouldKeepTheHost(ManagementCardKind.Redfish, "10.0.0.5", ManagementCardKind.Redfish, "10.0.0.5/", true)),
            ("""SameDestination_WhenTheAddressIsWrittenAnotherWay_ShouldKeepTheHost (ManagementCardKind.Redfish, "10.0.0.5", ManagementCardKind.Redfish, "10.0.0.6", false)""", () => SameDestination_WhenTheAddressIsWrittenAnotherWay_ShouldKeepTheHost(ManagementCardKind.Redfish, "10.0.0.5", ManagementCardKind.Redfish, "10.0.0.6", false)),
            ("""SameDestination_WhenTheAddressIsWrittenAnotherWay_ShouldKeepTheHost (ManagementCardKind.Redfish, "10.0.0.5", ManagementCardKind.Ipmi, "10.0.0.5", false)""", () => SameDestination_WhenTheAddressIsWrittenAnotherWay_ShouldKeepTheHost(ManagementCardKind.Redfish, "10.0.0.5", ManagementCardKind.Ipmi, "10.0.0.5", false)),
            ("""SameDestination_WhenTheAddressIsWrittenAnotherWay_ShouldKeepTheHost (ManagementCardKind.Redfish, "", ManagementCardKind.Redfish, "", false)""", () => SameDestination_WhenTheAddressIsWrittenAnotherWay_ShouldKeepTheHost(ManagementCardKind.Redfish, "", ManagementCardKind.Redfish, "", false)));

        void CategoryOf_WhenNameRead_ShouldFindItsFamily()
        {
            (string? name, FirmwareCategory expected)[] table =
            [
                ("BIOS", FirmwareCategory.Bios),
                ("System ROM", FirmwareCategory.Bios),
                ("Integrated Dell Remote Access Controller", FirmwareCategory.ManagementCard),
                ("iLO 5", FirmwareCategory.ManagementCard),
                ("PERC H755 Front", FirmwareCategory.Controller),
                ("HPE Smart Array P408i-a SR Gen10", FirmwareCategory.Controller),
                ("Disk 0 in Backplane 1 of RAID Controller in Slot 1", FirmwareCategory.Disk),
                ("800GB 12G SAS SSD", FirmwareCategory.Disk),
                ("Broadcom Adv. Dual 25Gb Ethernet", FirmwareCategory.Network),
                ("HPE Ethernet 10/25Gb 2-port 640SFP28 Adapter", FirmwareCategory.Network),
                ("Dell OS Driver Pack", FirmwareCategory.Other),
                ("Lifecycle Controller", FirmwareCategory.Other),
                (null, FirmwareCategory.Other),
            ];
            var fautes = new List<string>();
            foreach (var (name, expected) in table)
                try { CategoryOf_WhenNameRead_ShouldFindItsFamilyCas(name, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({name}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Compare_WhenVersionsGiven_ShouldCompareTheirNumbers()
        {
            (string installed, string latest, int expected)[] table =
            [
                ("2.19.1", "2.21.0", -1),
                ("2.21.0", "2.21.0", 0),
                ("7.10.30.00", "7.10.30", 0),
                ("52.26.0-5179", "52.30.0", -1),
                ("U46 v2.80 (10/27/2023)", "2.80", 0),
                ("2.78 Apr 28 2023", "2.81", -1),
                ("2.10", "2.9", 1),
                ("J004", "J004", 0),
                ("J004", "J005", -1),
            ];
            var fautes = new List<string>();
            foreach (var (installed, latest, expected) in table)
                try { Compare_WhenVersionsGiven_ShouldCompareTheirNumbersCas(installed, latest, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({installed}, {latest}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void TaskOutcome_WhenTaskRead_ShouldSayItsIssue()
        {
            (string? state, string? status, string? messageId, RedfishTaskOutcome expected)[] table =
            [
                ("Running", "OK", null, RedfishTaskOutcome.Running),
                ("Completed", "OK", null, RedfishTaskOutcome.Completed),
                ("Completed", "Critical", null, RedfishTaskOutcome.Failed),
                ("Exception", "Critical", null, RedfishTaskOutcome.Failed),
                ("Killed", null, null, RedfishTaskOutcome.Failed),
                ("Pending", "OK", null, RedfishTaskOutcome.ResetRequired),
                ("Running", "OK", "Base.1.12.ResetRequired", RedfishTaskOutcome.ResetRequired),
                (null, null, null, RedfishTaskOutcome.Running),
            ];
            var fautes = new List<string>();
            foreach (var (state, status, messageId, expected) in table)
                try { TaskOutcome_WhenTaskRead_ShouldSayItsIssueCas(state, status, messageId, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({state}, {status}, {messageId}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void RootOf_WhenAddressGiven_ShouldGiveTheRedfishRoot()
        {
            (string address, string? expected)[] table =
            [
                ("10.0.9.14", "https://10.0.9.14/redfish/v1"),
                ("idrac1.example.com:8443", "https://idrac1.example.com:8443/redfish/v1"),
                ("http://bmc.example.com:8090/pve-node-01/", "http://bmc.example.com:8090/pve-node-01/redfish/v1"),
                ("ftp://bmc", null),
                ("bmc example", null),
                ("https://user:pw@bmc", null),
                ("", null),
            ];
            var fautes = new List<string>();
            foreach (var (address, expected) in table)
                try { RootOf_WhenAddressGiven_ShouldGiveTheRedfishRootCas(address, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({address}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void CatalogError_WhenAnEntryCannotBeRead_ShouldNameIt()
        {
            (string text, bool refused)[] table =
            [
                ("BIOS", true),
                ("BIOS|2.21.0|ftp://depot/bios.exe", true),
                ("|2.21.0", true),
                ("BIOS|2.21.0|http://depot/a.exe|extra", true),
                ("BIOS|2.21.0|https://depot/a.exe ; PERC|52.30.0", false),
                ("", false),
            ];
            var fautes = new List<string>();
            foreach (var (text, refused) in table)
                try { CatalogError_WhenAnEntryCannotBeRead_ShouldNameItCas(text, refused); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({text}, {refused}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void IpmiEndpointOf_WhenAddressUnreadable_ShouldRefuseIt()
        {
            string[] table =
            [
                "",
                "https://10.0.9.14",
                "10.0.9.14/redfish",
                "root@10.0.9.14",
                "10.0.9 .14",
                "fd00::zz",
            ];
            var fautes = new List<string>();
            foreach (var address in table)
                try { IpmiEndpointOf_WhenAddressUnreadable_ShouldRefuseItCas(address); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"{address} : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Validate_WhenPasswordKeptButProtocolChanges_ShouldAskToTypeItAgain()
        {
            var saved = new ManagementCardDto { DatacenterId = "dc", Node = "n1", Kind = ManagementCardKind.Idrac, Address = "10.0.9.14", Username = "root", HasPassword = true };
            var ipmi = new ManagementCardDto { DatacenterId = "dc", Node = "n1", Kind = ManagementCardKind.Ipmi, Address = "10.0.9.14", Username = "root", HasPassword = true };

            Assert.Multiple(() =>
            {
                Assert.That(NodeHardwareValidator.Validate(new ManagementCardRequest { Kind = ManagementCardKind.Redfish, Address = "10.0.9.14", Username = "root" }, saved), Is.Null,
                    "iDRAC → Redfish : même adresse Redfish");
                Assert.That(NodeHardwareValidator.Validate(new ManagementCardRequest { Kind = ManagementCardKind.Ipmi, Address = "10.0.9.14", Username = "root" }, saved), Is.Not.Null,
                    "Redfish → IPMI : autre destination");
                Assert.That(NodeHardwareValidator.Validate(new ManagementCardRequest { Kind = ManagementCardKind.Ipmi, Address = "10.0.9.14:623", Username = "root" }, ipmi), Is.Null,
                    "port par défaut écrit : même destination");
            });
        }

        void Rows_WhenDellInventoryRead_ShouldGiveOneLinePerFamilyWithoutPreviousVersions()
        {
            var rows = NodeHardwareRules.Rows(_Dell, NodeHardwareRules.ParseCatalog(Catalog));

            Assert.That(rows.Select(r => (r.Category, r.Installed, r.Latest, r.Status, r.CanUpdate)), Is.EqualTo(new[]
            {
                (FirmwareCategory.Bios, "2.19.1", (string?)"2.21.0", FirmwareStatus.Outdated, true),
                (FirmwareCategory.ManagementCard, "7.10.30.00", "7.10.30", FirmwareStatus.UpToDate, false),
                (FirmwareCategory.Controller, "52.26.0-5179", "52.30.0", FirmwareStatus.Outdated, true),
                (FirmwareCategory.Disk, "J004", "J004", FirmwareStatus.UpToDate, false),
                (FirmwareCategory.Network, "22.5.7", "22.5.7", FirmwareStatus.UpToDate, false),
                (FirmwareCategory.Other, "24.03.01", null, FirmwareStatus.Unknown, false)
            }));
            Assert.That(rows.Single(r => r.Category == FirmwareCategory.Disk).Count, Is.EqualTo(2));
        }

        void Validate_WhenIpmiCard_ShouldCheckItsAddressAndProtocolLimits()
        {
            ManagementCardRequest Ipmi(string address, string username, string? password) =>
                new() { Kind = ManagementCardKind.Ipmi, Address = address, Username = username, Password = password };

            Assert.Multiple(() =>
            {
                Assert.That(NodeHardwareValidator.Validate(Ipmi("10.0.9.14:623", "ADMIN", "ADMIN"), null), Is.Null);
                Assert.That(NodeHardwareValidator.Validate(Ipmi("https://10.0.9.14", "ADMIN", "ADMIN"), null), Is.EqualTo(global::Entities.Resources.Messages.Validation_Hardware_IpmiAddress));
                Assert.That(NodeHardwareValidator.Validate(Ipmi("10.0.9.14", new string('a', 17), "ADMIN"), null), Is.EqualTo(global::Entities.Resources.Messages.Validation_Hardware_IpmiUsername));
                Assert.That(NodeHardwareValidator.Validate(Ipmi("10.0.9.14", "ADMIN", new string('a', 21)), null), Is.EqualTo(global::Entities.Resources.Messages.Validation_Hardware_IpmiPassword));
                Assert.That(NodeHardwareValidator.Validate(Ipmi("10.0.9.14", "ADMIN", null), null), Is.EqualTo(global::Entities.Resources.Messages.Validation_Hardware_IpmiPassword));
            });
        }

        void AddressValid_WhenKindGiven_ShouldReadTheAddressOfThatProtocol()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeHardwareRules.AddressValid(ManagementCardKind.Ipmi, "10.0.9.14:623"), Is.True);
                Assert.That(NodeHardwareRules.AddressValid(ManagementCardKind.Ipmi, "https://10.0.9.14"), Is.False, "pas d'URL en IPMI");
                Assert.That(NodeHardwareRules.AddressValid(ManagementCardKind.Idrac, "https://10.0.9.14"), Is.True);
                Assert.That(NodeHardwareRules.ReadsFirmwares(ManagementCardKind.Ipmi), Is.False);
                Assert.That(NodeHardwareRules.ReadsFirmwares(ManagementCardKind.Ilo), Is.True);
                Assert.That(NodeHardwareRules.KindName(ManagementCardKind.Ipmi), Is.EqualTo("IPMI"));
            });
        }

        void PowerCycleRefusal_WhenTheNodeIsAbsentOrOnline_ShouldRefuseAForcedRestart()
        {
            NodeSummary Node(string name, string status) => new() { DatacenterId = "dc", DatacenterName = "dc", Name = name, Status = status };
            var nodes = new[] { Node("pve1", "online"), Node("pve2", "offline"), Node("pve3", "unknown") };

            Assert.Multiple(() =>
            {
                Assert.That(NodeHardwareRules.PowerCycleRefusal(nodes, "pve2"), Is.Null);
                Assert.That(NodeHardwareRules.PowerCycleRefusal(nodes, "pve3"), Is.Null, "injoignable");
                Assert.That(NodeHardwareRules.PowerCycleRefusal(nodes, "pve1"), Is.Not.Null, "répond à Proxmox");
                Assert.That(NodeHardwareRules.PowerCycleRefusal(nodes, "pve1", frozenByLinks: true), Is.Null, "isolé et figé d'après les liens : redémarrage proposé");
                Assert.That(NodeHardwareRules.PowerCycleRefusal(nodes, "ghost", frozenByLinks: true), Is.Not.Null, "absent : toujours refusé");
                Assert.That(NodeHardwareRules.PowerCycleRefusal(nodes, "ghost"), Is.Not.Null, "absent de la liste : rien ne prouve qu'il est figé");
            });
        }

        void CanPowerOff_WhenOnAndGracefulShutdownOffered_ShouldBeTrue()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeHardwareRules.CanPowerOff(HostPowerState.On, ["On", "GracefulShutdown"]), Is.True);
                Assert.That(NodeHardwareRules.CanPowerOff(HostPowerState.On, []), Is.True, "liste absente : supposé proposé");
                Assert.That(NodeHardwareRules.CanPowerOff(HostPowerState.On, ["On", "ForceOff"]), Is.False, "jamais un arrêt forcé");
                Assert.That(NodeHardwareRules.CanPowerOff(HostPowerState.Off, ["GracefulShutdown"]), Is.False);
            });
        }

        void Resolve_WhenLinkUnderTheRoot_ShouldKeepTheAddressPrefix()
        {
            var root = NodeHardwareRules.RootOf("http://bmc.example.com:8090/pve-node-01")!;

            Assert.That(NodeHardwareRules.Resolve(root, "/redfish/v1/Systems/1")?.ToString(), Is.EqualTo("http://bmc.example.com:8090/pve-node-01/redfish/v1/Systems/1"));
            Assert.That(NodeHardwareRules.Resolve(root, "http://bmc.example.com:8090/redfish/v1/TaskService/Tasks/7")?.ToString(),
                Is.EqualTo("http://bmc.example.com:8090/pve-node-01/redfish/v1/TaskService/Tasks/7"));
            Assert.That(NodeHardwareRules.Resolve(root, "http://bmc.example.com:8090/pve-node-01/redfish/v1/TaskService/Tasks/7")?.ToString(),
                Is.EqualTo("http://bmc.example.com:8090/pve-node-01/redfish/v1/TaskService/Tasks/7"));
        }

        void CanPowerOn_WhenOffAndOnOffered_ShouldBeTrue()
        {
            Assert.That(NodeHardwareRules.CanPowerOn(HostPowerState.Off, ["On", "ForceOff"]), Is.True);
            Assert.That(NodeHardwareRules.CanPowerOn(HostPowerState.Off, []), Is.True);
            Assert.That(NodeHardwareRules.CanPowerOn(HostPowerState.Off, ["ForceOff"]), Is.False);
            Assert.That(NodeHardwareRules.CanPowerOn(HostPowerState.On, ["On"]), Is.False);
        }

        void ParseCatalog_WhenLinesOrSemicolons_ShouldReadEachEntryWithItsOptionalImage()
        {
            var catalog = NodeHardwareRules.ParseCatalog(Catalog);

            Assert.That(catalog.Select(e => e.Match), Is.EqualTo(new[] { "BIOS", "PERC", "Remote Access Controller", "Broadcom", "Disk" }));
            Assert.That(catalog[0].ImageUri, Is.EqualTo("http://depot.example.com/bios-2.21.0.exe"));
            Assert.That(catalog[3].ImageUri, Is.Null);
        }

        void Validate_WhenPasswordKeptForAnotherAddress_ShouldAskToTypeItAgain()
        {
            var saved = new ManagementCardDto { DatacenterId = "dc", Node = "n1", Address = "10.0.9.14", Username = "root", HasPassword = true };

            Assert.That(NodeHardwareValidator.Validate(new ManagementCardRequest { Address = "https://10.0.9.14/", Username = "root" }, saved), Is.Null);
            Assert.That(NodeHardwareValidator.Validate(new ManagementCardRequest { Address = "10.0.9.15", Username = "root" }, saved), Is.Not.Null);
            Assert.That(NodeHardwareValidator.Validate(new ManagementCardRequest { Address = "10.0.9.14", Username = "admin" }, saved), Is.Not.Null);
        }

        void RestartType_WhenGracefulNotOffered_ShouldForce()
        {
            Assert.That(NodeHardwareRules.RestartType(["On", "GracefulRestart", "ForceRestart"]), Is.EqualTo("GracefulRestart"));
            Assert.That(NodeHardwareRules.RestartType(["On", "ForceRestart"]), Is.EqualTo("ForceRestart"));
            Assert.That(NodeHardwareRules.RestartType([]), Is.EqualTo("GracefulRestart"));
        }

        void Rows_WhenOutdatedWithoutImage_ShouldNotOfferTheUpdate()
        {
            var rows = NodeHardwareRules.Rows(_Dell, NodeHardwareRules.ParseCatalog("BIOS|2.21.0"));

            Assert.That(rows.Single(r => r.Category == FirmwareCategory.Bios), Has.Property(nameof(FirmwareRowDto.Status)).EqualTo(FirmwareStatus.Outdated)
                .And.Property(nameof(FirmwareRowDto.CanUpdate)).False);
        }

        void ItemsOf_WhenRowKeyGiven_ShouldGiveAllItsComponents()
        {
            var catalog = NodeHardwareRules.ParseCatalog(Catalog);
            var disks = NodeHardwareRules.Rows(_Dell, catalog).Single(r => r.Category == FirmwareCategory.Disk);

            Assert.That(NodeHardwareRules.ItemsOf(disks.Key, _Dell, catalog), Has.Count.EqualTo(2));
        }

        void Find_WhenSeveralEntriesMatch_ShouldTakeTheLongest()
        {
            var catalog = NodeHardwareRules.ParseCatalog("PERC|52.30.0; PERC H755|52.31.0");

            Assert.That(NodeHardwareRules.Find(catalog, "PERC H755 Front")?.Version, Is.EqualTo("52.31.0"));
        }

        void Rows_WhenComponentNotUpdateable_ShouldNotOfferTheUpdate()
        {
            FirmwareItem[] items = [new("/redfish/v1/UpdateService/FirmwareInventory/2", "System ROM", "U46 v2.80 (10/27/2023)", false)];

            Assert.That(NodeHardwareRules.Rows(items, NodeHardwareRules.ParseCatalog("System ROM|2.90|http://depot/u46-2.90.fwpkg"))[0].CanUpdate, Is.False);
        }

        void Rows_WhenManyNamesOnALine_ShouldKeepTheFirstAndCountTheOthers()
        {
            var disks = Enumerable.Range(0, 4).Select(i => new FirmwareItem($"/redfish/v1/UpdateService/FirmwareInventory/d{i}", $"Disk {i}", "J004", true));

            Assert.That(NodeHardwareRules.Rows(disks, [])[0].Name, Is.EqualTo("Disk 0 (+3)"));
        }

        void Validate_WhenCardComplete_ShouldAccept() =>
            Assert.That(NodeHardwareValidator.Validate(new ManagementCardRequest { Kind = ManagementCardKind.Idrac, Address = "10.0.9.14", Username = "root", Password = "calvin" }, null),
                Is.Null);

        void StatusOf_WhenNoLatestVersion_ShouldBeUnknown() =>
            Assert.That(NodeHardwareRules.StatusOf("2.19.1", null), Is.EqualTo(FirmwareStatus.Unknown));

        void SettingRules_WhenCatalogEntryCannotBeRead_ShouldRefuseTheSetting() =>
            Assert.That(SettingRules.Validate(MaterielSettings.FirmwareCatalog, "BIOS|2.21.0|ftp://depot/bios.exe"), Does.Contain("ftp://depot/bios.exe"));

        void Resolve_WhenLinkLeavesTheCard_ShouldRefuseIt(string? path) =>
            Assert.That(NodeHardwareRules.Resolve(NodeHardwareRules.RootOf("10.0.9.14")!, path), Is.Null);

        void PowerOf_WhenPowerStateRead_ShouldMapIt(string? state, HostPowerState expected) =>
            Assert.That(NodeHardwareRules.PowerOf(state), Is.EqualTo(expected));

        void Validate_WhenFieldMissingOrUnreadable_ShouldRefuse(string address, string username, string password) =>
            Assert.That(NodeHardwareValidator.Validate(new ManagementCardRequest { Address = address, Username = username, Password = password }, null),
                Does.StartWith(address is "" or "ftp://bmc" ? "Adresse de la carte" : username == "" ? "Compte de la carte" : "Mot de passe de la carte"));

        void IpmiEndpointOf_WhenAddressGiven_ShouldGiveHostAndUdpPort(string address, string host, int port) =>
            Assert.That(NodeHardwareRules.IpmiEndpointOf(address), Is.EqualTo((host, port)));

        void ConsoleUrl_WhenAddressReadable_ShouldGiveTheWebConsoleOfTheCard(ManagementCardKind kind, string address, string expected) =>
            Assert.That(NodeHardwareRules.ConsoleUrl(kind, address), Is.EqualTo(expected));

        void ConsoleUrl_WhenAddressUnreadable_ShouldBeNull(ManagementCardKind kind, string address) =>
            Assert.That(NodeHardwareRules.ConsoleUrl(kind, address), Is.Null);

        void IpmiPowerOf_WhenChassisStatusRead_ShouldReadBitZero(byte state, HostPowerState expected) =>
            Assert.That(NodeHardwareRules.IpmiPowerOf(state), Is.EqualTo(expected));

        void ToString_WhenPasswordGiven_ShouldNeverShowIt() =>
            Assert.That(new ManagementCardRequest { Address = "10.0.9.14", Username = "root", Password = "calvin" }.ToString(), Does.Not.Contain("calvin"));

        void ShortName_WhenNameGiven_ShouldKeepTheAcronymOrDropFirmware(string name, string expected) =>
            Assert.That(NodeHardwareRules.ShortName(name), Is.EqualTo(expected));

        // The retained fingerprint follows the destination (type and normalized address), not the typed text.
        void SameDestination_WhenTheAddressIsWrittenAnotherWay_ShouldKeepTheHost(ManagementCardKind kind, string address, ManagementCardKind otherKind,
        string otherAddress, bool expected) =>
            Assert.That(NodeHardwareRules.SameDestination(kind, address, otherKind, otherAddress), Is.EqualTo(expected));
    }

    private static void CategoryOf_WhenNameRead_ShouldFindItsFamilyCas(string? name, FirmwareCategory expected) =>
        Assert.That(NodeHardwareRules.CategoryOf(name), Is.EqualTo(expected));

    private static void Compare_WhenVersionsGiven_ShouldCompareTheirNumbersCas(string installed, string latest, int expected) =>
        Assert.That(Math.Sign(NodeHardwareRules.Compare(installed, latest)), Is.EqualTo(expected));

    private static void CatalogError_WhenAnEntryCannotBeRead_ShouldNameItCas(string text, bool refused) =>
        Assert.That(NodeHardwareRules.CatalogError(text), refused ? Is.Not.Null : Is.Null);

    private static void RootOf_WhenAddressGiven_ShouldGiveTheRedfishRootCas(string address, string? expected) =>
        Assert.That(NodeHardwareRules.RootOf(address)?.ToString(), Is.EqualTo(expected));

    private static void TaskOutcome_WhenTaskRead_ShouldSayItsIssueCas(string? state, string? status, string? messageId, RedfishTaskOutcome expected) =>
        Assert.That(NodeHardwareRules.TaskOutcome(state, status, [messageId]), Is.EqualTo(expected));

    private static void IpmiEndpointOf_WhenAddressUnreadable_ShouldRefuseItCas(string address) =>
        Assert.That(NodeHardwareRules.IpmiEndpointOf(address), Is.Null);
}
