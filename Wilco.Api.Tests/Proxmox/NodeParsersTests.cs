using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Node page: reads of real Proxmox VE 7, 8 and 9 answers (status, history, network, services, subscription, certificates, disks).</summary>
[TestFixture]
public sealed class NodeParsersTests
{
    private static readonly DateTimeOffset _Now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Network_ShouldReadBridgesBondsVlansAndCardsInThatOrder", Network_ShouldReadBridgesBondsVlansAndCardsInThatOrder),
            ("Status_WhenProxmox8_ShouldReadCpuLoadMemoryDisksKernelAndBoot", Status_WhenProxmox8_ShouldReadCpuLoadMemoryDisksKernelAndBoot),
            ("Certificates_ShouldPutTheServedOneFirstAndFlagExpiringOnes", Certificates_ShouldPutTheServedOneFirstAndFlagExpiringOnes),
            ("WithVnets_ShouldAddTagAndAliasOrZoneToSdnBridgesOnly", WithVnets_ShouldAddTagAndAliasOrZoneToSdnBridgesOnly),
            ("Ceph_ShouldKeepTheOsdsMonitorAndManagerRoleOfTheNode", Ceph_ShouldKeepTheOsdsMonitorAndManagerRoleOfTheNode),
            ("Disk_ShouldReadSizeUsageOsdAndTheThresholdsOfTheHealthPage", Disk_ShouldReadSizeUsageOsdAndTheThresholdsOfTheHealthPage),
            ("Services_ShouldPutProxmoxServicesFirstAndFlagStoppedOrFailedOnes", Services_ShouldPutProxmoxServicesFirstAndFlagStoppedOrFailedOnes),
            ("Overview_ShouldMergeInventoryUpdatesAndHa", Overview_ShouldMergeInventoryUpdatesAndHa),
            ("DiskAndThin_WhenThresholdsAreSetInTheSettings_ShouldRateLikeTheHealthPage", DiskAndThin_WhenThresholdsAreSetInTheSettings_ShouldRateLikeTheHealthPage),
            ("Disk_WhenProxmox9GivesOsdNumbersAsText_ShouldReadTheOsd", Disk_WhenProxmox9GivesOsdNumbersAsText_ShouldReadTheOsd),
            ("Status_WhenProxmox7WithoutBootInfoNorCurrentKernel_ShouldFallBackOnKversion", Status_WhenProxmox7WithoutBootInfoNorCurrentKernel_ShouldFallBackOnKversion),
            ("Rrd_ShouldSortPointsAndDropThoseWithoutMeasure", Rrd_ShouldSortPointsAndDropThoseWithoutMeasure),
            ("Subscription_WhenActive_ShouldReadLevelProductAndDueDateWithoutTheKey", Subscription_WhenActive_ShouldReadLevelProductAndDueDateWithoutTheKey),
            ("Overview_WhenOnlyPackagesAreUnreadable_ShouldKeepVersionAndKernels", Overview_WhenOnlyPackagesAreUnreadable_ShouldKeepVersionAndKernels),
            ("Thin_ShouldNameThePoolAndRateItsMetadata", Thin_ShouldNameThePoolAndRateItsMetadata),
            ("Zfs_ShouldReadOccupationFragmentationAndHealth", Zfs_ShouldReadOccupationFragmentationAndHealth),
            ("Overview_WhenUpdatesUnreadable_ShouldSayWhyWithoutVersion", Overview_WhenUpdatesUnreadable_ShouldSayWhyWithoutVersion),
            ("DiskHealthThresholds_WhenCriticalIsLessSevereThanWarning_ShouldClampIt", DiskHealthThresholds_WhenCriticalIsLessSevereThanWarning_ShouldClampIt),
            ("Overview_WhenNodeOffline_ShouldHaveNeitherFactsNorError", Overview_WhenNodeOffline_ShouldHaveNeitherFactsNorError),
            ("Subscription_ShouldLowerTheStatus (\"\"\"{\"status\":\"notfound\",\"message\":\"There is no subscription key\",\"serverid\":\"X\"}\"\"\", \"notfound\")", () => Subscription_ShouldLowerTheStatus("""{"status":"notfound","message":"There is no subscription key","serverid":"X"}""", "notfound")),
            ("Subscription_ShouldLowerTheStatus (\"\"\"{\"status\":\"NotFound\",\"message\":\"There is no subscription key\"}\"\"\", \"notfound\")", () => Subscription_ShouldLowerTheStatus("""{"status":"NotFound","message":"There is no subscription key"}""", "notfound")),
            ("Subscription_ShouldLowerTheStatus (\"\"\"{\"status\":\"expired\",\"level\":\"b\",\"nextduedate\":\"2025-01-01\"}\"\"\", \"expired\")", () => Subscription_ShouldLowerTheStatus("""{"status":"expired","level":"b","nextduedate":"2025-01-01"}""", "expired")),
            ("""Subscription_ShouldLowerTheStatus ("{}", "unknown")""", () => Subscription_ShouldLowerTheStatus("{}", "unknown")),
            ("CpuInfo_WhenProxmox9Status_ShouldReadModelAndFlags", CpuInfo_WhenProxmox9Status_ShouldReadModelAndFlags),
            ("CpuTypes_WhenCapabilities_ShouldListEveryNameWithCustomModels", CpuTypes_WhenCapabilities_ShouldListEveryNameWithCustomModels),
            ("Overview_WhenFactsNotRead_ShouldKeepTheReasonOfTheDatacenter", Overview_WhenFactsNotRead_ShouldKeepTheReasonOfTheDatacenter),
            ("Status_ShouldNameTheBootMode (\"\"\"{\"mode\":\"efi\",\"secureboot\":0}\"\"\", \"EFI\")", () => Status_ShouldNameTheBootMode("""{"mode":"efi","secureboot":0}""", "EFI")),
            ("Status_ShouldNameTheBootMode (\"\"\"{\"mode\":\"legacy-bios\"}\"\"\", \"BIOS\")", () => Status_ShouldNameTheBootMode("""{"mode":"legacy-bios"}""", "BIOS")),
            ("""ManagerVersion_ShouldKeepTheVersionPart ("pve-manager/9.0.10/deadbeef", "9.0.10")""", () => ManagerVersion_ShouldKeepTheVersionPart("pve-manager/9.0.10/deadbeef", "9.0.10")),
            ("""ManagerVersion_ShouldKeepTheVersionPart ("pve-manager/7.4-17/513c62be", "7.4-17")""", () => ManagerVersion_ShouldKeepTheVersionPart("pve-manager/7.4-17/513c62be", "7.4-17")),
            ("""ManagerVersion_ShouldKeepTheVersionPart ("9.0.3", "9.0.3")""", () => ManagerVersion_ShouldKeepTheVersionPart("9.0.3", "9.0.3")),
            ("ManagerVersion_ShouldKeepTheVersionPart (null, null)", () => ManagerVersion_ShouldKeepTheVersionPart(null, null)),
            ("""ManagerVersion_ShouldKeepTheVersionPart ("  ", null)""", () => ManagerVersion_ShouldKeepTheVersionPart("  ", null)),
            ("CpuInfo_WhenFlagsMissing_ShouldReturnNull", CpuInfo_WhenFlagsMissing_ShouldReturnNull),
            ("""ServiceSeverity_ShouldDependOnStateUnitAndRole ("pvedaemon", "stopped", "inactive", "enabled", true, HealthSeverity.Critical)""", () => ServiceSeverity_ShouldDependOnStateUnitAndRole("pvedaemon", "stopped", "inactive", "enabled", true, HealthSeverity.Critical)),
            ("""ServiceSeverity_ShouldDependOnStateUnitAndRole ("corosync", "stopped", "inactive", "enabled", false, null)""", () => ServiceSeverity_ShouldDependOnStateUnitAndRole("corosync", "stopped", "inactive", "enabled", false, null)),
            ("""ServiceSeverity_ShouldDependOnStateUnitAndRole ("corosync", "stopped", "inactive", "enabled", true, HealthSeverity.Critical)""", () => ServiceSeverity_ShouldDependOnStateUnitAndRole("corosync", "stopped", "inactive", "enabled", true, HealthSeverity.Critical)),
            ("""ServiceSeverity_ShouldDependOnStateUnitAndRole ("ksmtuned", "stopped", "failed", "disabled", true, HealthSeverity.Critical)""", () => ServiceSeverity_ShouldDependOnStateUnitAndRole("ksmtuned", "stopped", "failed", "disabled", true, HealthSeverity.Critical)),
            ("""ServiceSeverity_ShouldDependOnStateUnitAndRole ("spiceproxy", "stopped", null, null, true, null)""", () => ServiceSeverity_ShouldDependOnStateUnitAndRole("spiceproxy", "stopped", null, null, true, null)),
            ("""ServiceSeverity_ShouldDependOnStateUnitAndRole ("sshd", "running", "active", "enabled", true, null)""", () => ServiceSeverity_ShouldDependOnStateUnitAndRole("sshd", "running", "active", "enabled", true, null)),
            ("CertificateSeverity_ShouldUseTheThresholdsOfTheSettings (-1, HealthSeverity.Critical)", () => CertificateSeverity_ShouldUseTheThresholdsOfTheSettings(-1, HealthSeverity.Critical)),
            ("CertificateSeverity_ShouldUseTheThresholdsOfTheSettings (0, HealthSeverity.Critical)", () => CertificateSeverity_ShouldUseTheThresholdsOfTheSettings(0, HealthSeverity.Critical)),
            ("CertificateSeverity_ShouldUseTheThresholdsOfTheSettings (6, HealthSeverity.Critical)", () => CertificateSeverity_ShouldUseTheThresholdsOfTheSettings(6, HealthSeverity.Critical)),
            ("CertificateSeverity_ShouldUseTheThresholdsOfTheSettings (7, HealthSeverity.Warning)", () => CertificateSeverity_ShouldUseTheThresholdsOfTheSettings(7, HealthSeverity.Warning)),
            ("CertificateSeverity_ShouldUseTheThresholdsOfTheSettings (29, HealthSeverity.Warning)", () => CertificateSeverity_ShouldUseTheThresholdsOfTheSettings(29, HealthSeverity.Warning)),
            ("CertificateSeverity_ShouldUseTheThresholdsOfTheSettings (30, null)", () => CertificateSeverity_ShouldUseTheThresholdsOfTheSettings(30, null)),
            ("CertificateSeverity_ShouldUseTheThresholdsOfTheSettings (null, null)", () => CertificateSeverity_ShouldUseTheThresholdsOfTheSettings(null, null)),
            ("Network_WhenNotAList_ShouldBeEmpty", Network_WhenNotAList_ShouldBeEmpty));

        // ------------------------------------------------------------------ network
        void Network_ShouldReadBridgesBondsVlansAndCardsInThatOrder()
        {
            var interfaces = NodeParsers.Network(Json("""
                [{"iface":"eno1","type":"eth","method":"manual","method6":"manual","families":["inet"],"active":1,"exists":1,"priority":3},
                 {"iface":"eno2","type":"eth","method":"manual","families":["inet"],"priority":4},
                 {"iface":"bond0","type":"bond","method":"manual","families":["inet"],"active":1,"autostart":1,"slaves":"eno1 eno2","bond_mode":"802.3ad",
                  "bond_xmit_hash_policy":"layer2+3","priority":5},
                 {"iface":"vmbr0","type":"bridge","method":"static","families":["inet"],"active":1,"autostart":1,"address":"192.168.10.11","netmask":"24",
                  "cidr":"192.168.10.11/24","gateway":"192.168.10.1","bridge_ports":"bond0","bridge_stp":"off","bridge_fd":"0","bridge_vlan_aware":1,
                  "bridge_vids":"2-4094","comments":"LAN\n","priority":6},
                 {"iface":"vmbr0.30","type":"vlan","method":"static","families":["inet"],"active":1,"autostart":1,"address":"10.30.0.11","netmask":"255.255.255.0"},
                 {"iface":"vlan40","type":"vlan","method":"manual","vlan-id":"40","vlan-raw-device":"bond0","active":1,"autostart":1,"mtu":"9000"},
                 {"iface":"vmbr1","type":"OVSBridge","method":"manual","ovs_ports":"eno3","active":1,"autostart":1},
                 {"iface":"vmbr2","type":"bridge","method6":"static","cidr6":"fd00::11/64","gateway6":"fd00::1","bridge_ports":"none","active":1}]
                """));
            var byName = interfaces.ToDictionary(i => i.Name);

            Assert.Multiple(() =>
            {
                Assert.That(interfaces.Select(i => i.Name), Is.EqualTo(new[] { "vmbr0", "vmbr1", "vmbr2", "bond0", "vlan40", "vmbr0.30", "eno1", "eno2" }));
                var vmbr0 = byName["vmbr0"];
                Assert.That((vmbr0.Cidr, vmbr0.Gateway, vmbr0.Method), Is.EqualTo(("192.168.10.11/24", "192.168.10.1", "static")));
                Assert.That(vmbr0.BridgePorts, Is.EqualTo(new[] { "bond0" }));
                Assert.That((vmbr0.VlanAware, vmbr0.BridgeVids, vmbr0.Comments), Is.EqualTo((true, "2-4094", "LAN")));
                Assert.That((vmbr0.Active, vmbr0.Autostart, vmbr0.Exists), Is.EqualTo((true, true, (bool?)null)));
                Assert.That(byName["bond0"].Slaves, Is.EqualTo(new[] { "eno1", "eno2" }));
                Assert.That((byName["bond0"].BondMode, byName["bond0"].HashPolicy), Is.EqualTo(("802.3ad", "layer2+3")));
                Assert.That((byName["vmbr0.30"].VlanId, byName["vmbr0.30"].VlanRawDevice), Is.EqualTo(((int?)30, "vmbr0")), "VLAN implicite, tiré du nom");
                Assert.That(byName["vmbr0.30"].Cidr, Is.EqualTo("10.30.0.11/255.255.255.0"), "sans cidr : adresse et masque");
                Assert.That((byName["vlan40"].VlanId, byName["vlan40"].VlanRawDevice, byName["vlan40"].Mtu), Is.EqualTo(((int?)40, "bond0", (int?)9000)));
                Assert.That(byName["vmbr1"].BridgePorts, Is.EqualTo(new[] { "eno3" }), "pont OVS");
                Assert.That(byName["vmbr2"].BridgePorts, Is.Empty, "bridge_ports none");
                Assert.That((byName["vmbr2"].Cidr6, byName["vmbr2"].Gateway6), Is.EqualTo(("fd00::11/64", "fd00::1")));
                Assert.That((byName["eno1"].Active, byName["eno1"].Exists), Is.EqualTo((true, (bool?)true)));
                Assert.That((byName["eno2"].Active, byName["eno2"].Exists), Is.EqualTo((false, (bool?)false)), "carte déclarée mais absente du matériel");
            });
        }

        // ------------------------------------------------------------------ statut
        void Status_WhenProxmox8_ShouldReadCpuLoadMemoryDisksKernelAndBoot()
        {
            var status = NodeParsers.Status(Json("""
                {"boot-info":{"mode":"efi","secureboot":1},"cpu":0.0312546,
                 "cpuinfo":{"cores":16,"cpus":32,"flags":"fpu vme svm","hvm":"1","mhz":"2999.998","model":"AMD EPYC 7313P 16-Core Processor","sockets":2,"user_hz":100},
                 "current-kernel":{"machine":"x86_64","release":"6.8.12-4-pve","sysname":"Linux","version":"#1 SMP PREEMPT_DYNAMIC PMX 6.8.12-4"},
                 "idle":0,"ksm":{"shared":1073741824},"kversion":"Linux 6.8.12-4-pve #1 SMP PREEMPT_DYNAMIC PMX 6.8.12-4 (2024-11-06T15:04Z)",
                 "loadavg":["0.53","0.42","0.38"],"memory":{"free":40035405824,"total":67358429184,"used":27323023360},
                 "pveversion":"pve-manager/8.3.0/c1689ccb1065a83b","rootfs":{"avail":80530636800,"free":85699084288,"total":100861726720,"used":15162642432},
                 "swap":{"free":8589930496,"total":8589934592,"used":4096},"uptime":1234567,"wait":0.00123}
                """));

            Assert.Multiple(() =>
            {
                Assert.That(status.CpuModel, Is.EqualTo("AMD EPYC 7313P 16-Core Processor"));
                Assert.That((status.Sockets, status.Cores, status.Threads), Is.EqualTo((2, 16, 32)), "cores : cœurs de tous les sockets");
                Assert.That(status.Mhz, Is.EqualTo(2999.998).Within(0.001), "mhz en texte");
                Assert.That(status.LoadAverage, Is.EqualTo(new[] { 0.53, 0.42, 0.38 }), "loadavg en texte");
                Assert.That(status.CpuUsage, Is.EqualTo(0.0312546).Within(1e-9));
                Assert.That(status.IoWait, Is.EqualTo(0.00123).Within(1e-9));
                Assert.That((status.MemUsed, status.MemTotal), Is.EqualTo((27323023360L, 67358429184L)));
                Assert.That((status.SwapUsed, status.SwapTotal), Is.EqualTo((4096L, 8589934592L)));
                Assert.That((status.RootUsed, status.RootTotal, status.RootAvailable), Is.EqualTo((15162642432L, 100861726720L, 80530636800L)));
                Assert.That(status.KsmShared, Is.EqualTo(1073741824L));
                Assert.That(status.PveVersion, Is.EqualTo("8.3.0"));
                Assert.That(status.KernelRelease, Is.EqualTo("6.8.12-4-pve"));
                Assert.That(status.KernelVersion, Does.StartWith("Linux 6.8.12-4-pve #1"));
                Assert.That(status.BootMode, Is.EqualTo("EFI (Secure Boot)"));
                Assert.That(status.UptimeSeconds, Is.EqualTo(1234567));
            });
        }

        // ------------------------------------------------------------------ certificats
        void Certificates_ShouldPutTheServedOneFirstAndFlagExpiringOnes()
        {
            var day = (long)TimeSpan.FromDays(1).TotalSeconds;
            var now = _Now.ToUnixTimeSeconds();
            var certificates = NodeParsers.Certificates(Json($$"""
                [{"filename":"pve-root-ca.pem","subject":"/CN=Proxmox Virtual Environment/OU=abc/O=PVE Cluster Manager CA","issuer":"/CN=Proxmox Virtual Environment",
                  "notbefore":{{now - 400 * day}},"notafter":{{now + 3000 * day}},"fingerprint":"AA:AA","pem":"-----BEGIN CERTIFICATE-----"},
                 {"filename":"pve-ssl.pem","subject":"/OU=PVE Cluster Node/O=Proxmox Virtual Environment/CN=pve1.local","notafter":{{now + 3 * day}},
                  "fingerprint":"BB:BB","san":["127.0.0.1","localhost","pve1","pve1.local"]},
                 {"filename":"pveproxy-ssl.pem","subject":"/CN=pve1.example.com","issuer":"/C=US/O=Let's Encrypt/CN=R11","notafter":{{now + 20 * day + 3600}},
                  "fingerprint":"CC:CC","san":["pve1.example.com"]}]
                """), _Now, warningDays: 30, criticalDays: 7);
            var byName = certificates.ToDictionary(c => c.Filename);

            Assert.Multiple(() =>
            {
                Assert.That(certificates[0].Filename, Is.EqualTo("pveproxy-ssl.pem"), "certificat personnalisé (ACME) présenté par l'interface");
                Assert.That(certificates.Count(c => c.Served), Is.EqualTo(1));
                Assert.That((byName["pveproxy-ssl.pem"].DaysLeft, byName["pveproxy-ssl.pem"].Severity), Is.EqualTo(((int?)20, (HealthSeverity?)HealthSeverity.Warning)));
                Assert.That((byName["pve-ssl.pem"].DaysLeft, byName["pve-ssl.pem"].Severity), Is.EqualTo(((int?)3, (HealthSeverity?)HealthSeverity.Critical)));
                Assert.That(byName["pve-root-ca.pem"].Severity, Is.Null);
                Assert.That(byName["pve-root-ca.pem"].NotBefore, Is.EqualTo(DateTimeOffset.FromUnixTimeSeconds(now - 400 * day)));
                Assert.That(byName["pve-ssl.pem"].SubjectAltNames, Has.Count.EqualTo(4));
                Assert.That(byName["pveproxy-ssl.pem"].Issuer, Does.Contain("Let's Encrypt"));
            });
        }

        void WithVnets_ShouldAddTagAndAliasOrZoneToSdnBridgesOnly()
        {
            var interfaces = NodeParsers.Network(Json("""
                [{"iface":"vmbr0","type":"bridge","active":1,"autostart":1},
                 {"iface":"vnet10","type":"vnet","active":1},
                 {"iface":"vnet20","type":"vnet","active":1},
                 {"iface":"vnet30","type":"vnet","active":1}]
                """));
            var vnets = new[]
            {
                new SdnVnetDto { Name = "vnet10", Zone = "lab", Tag = 10, Alias = " Serveurs " },
                new SdnVnetDto { Name = "vnet20", Zone = "lab", Tag = null },
                new SdnVnetDto { Name = "vnet30", Zone = "lab", Tag = 30, Change = SdnChange.Deleted },
                new SdnVnetDto { Name = "vmbr0", Zone = "x", Tag = 99 }
            };

            var byName = NodeParsers.WithVnets(interfaces, vnets).ToDictionary(i => i.Name);

            Assert.Multiple(() =>
            {
                Assert.That(interfaces.Select(i => i.Name), Is.EqualTo(new[] { "vmbr0", "vnet10", "vnet20", "vnet30" }), "ponts d'abord, puis les VNet");
                Assert.That((byName["vnet10"].VlanId, byName["vnet10"].Comments), Is.EqualTo(((int?)10, "Serveurs")));
                Assert.That((byName["vnet20"].VlanId, byName["vnet20"].Comments), Is.EqualTo(((int?)null, string.Format(CultureInfo.CurrentCulture, Messages.Noeuds_Network_VnetZone, "lab"))));
                Assert.That((byName["vnet30"].VlanId, byName["vnet30"].Comments), Is.EqualTo(((int?)null, (string?)null)), "VNet supprimé : ligne inchangée");
                Assert.That(byName["vmbr0"].VlanId, Is.Null, "un pont classique n'est pas touché");
            });
        }

        void Ceph_ShouldKeepTheOsdsMonitorAndManagerRoleOfTheNode()
        {
            var overview = new CephOverviewDto
            {
                Datacenter = new DatacenterRef("dc", "DC", DatacenterProtection.Test),
                Installed = true,
                Hosts =
                [
                    new CephOsdHostDto { Name = "pve1", Osds = [new CephOsdDto { Id = 1, Name = "osd.1" }, new CephOsdDto { Id = 0, Name = "osd.0" }] },
                    new CephOsdHostDto { Name = "pve2", Osds = [new CephOsdDto { Id = 2, Name = "osd.2" }] }
                ],
                Monitors = [new CephMonDto { Name = "pve1", InQuorum = true }, new CephMonDto { Name = "pve2", InQuorum = false }],
                Managers = new CephManagersDto { Active = "pve2", Standbys = ["pve1"] }
            };

            var (osds, monitor, role) = NodeParsers.Ceph(overview, "pve1");
            var (otherOsds, _, otherRole) = NodeParsers.Ceph(overview, "pve2");
            var (_, noMonitor, noRole) = NodeParsers.Ceph(overview, "pve3");

            Assert.Multiple(() =>
            {
                Assert.That(osds.Select(o => o.Name), Is.EqualTo(new[] { "osd.0", "osd.1" }));
                Assert.That((monitor?.InQuorum, role), Is.EqualTo(((bool?)true, "en attente")));
                Assert.That((otherOsds.Count, otherRole), Is.EqualTo((1, "actif")));
                Assert.That((noMonitor, noRole), Is.EqualTo(((CephMonDto?)null, (string?)null)));
            });
        }

        // ------------------------------------------------------------------ disques
        void Disk_ShouldReadSizeUsageOsdAndTheThresholdsOfTheHealthPage()
        {
            var disks = JsonSerializer.Deserialize<List<PveDisk>>("""
                [{"devpath":"/dev/nvme0n1","model":"Samsung SSD 980 PRO 1TB","serial":"S5GXNX0T123456","type":"nvme","size":1000204886016,"health":"PASSED",
                  "wearout":97,"used":"LVM","osdid":-1,"osdid-list":null,"vendor":"unknown","wwn":"eui.0025","gpt":1,"rpm":0},
                 {"devpath":"/dev/sda","model":"ST4000NM0035-1V4107","serial":"ZC1ABCDE","type":"hdd","size":4000787030016,"health":"PASSED","wearout":"N/A",
                  "used":"ceph osd.3","osdid":3,"rpm":7200,"vendor":"ATA     ","gpt":0},
                 {"devpath":"/dev/sdb","model":"INTEL SSDSC2KB480G8","serial":"PHYF1234","type":"ssd","size":480103981056,"health":"FAILED!","wearout":8,
                  "used":"ZFS","osdid":-1,"rpm":"0"},
                 {"devpath":"/dev/sdc","type":"ssd","size":480103981056,"health":"PASSED","wearout":"15","osdid":-1,"rpm":"SSD"}]
                """, PveJson.Options)!.Select(d => NodeParsers.Disk(d)).ToDictionary(d => d.DevPath);

            Assert.Multiple(() =>
            {
                Assert.That((disks["/dev/nvme0n1"].Size, disks["/dev/nvme0n1"].Wearout, disks["/dev/nvme0n1"].Severity), Is.EqualTo((1000204886016L, (int?)97, (HealthSeverity?)null)));
                Assert.That(disks["/dev/nvme0n1"].OsdId, Is.Null, "osdid -1 : aucun OSD");
                Assert.That((disks["/dev/sda"].OsdId, disks["/dev/sda"].Rpm, disks["/dev/sda"].Vendor), Is.EqualTo(((int?)3, (int?)7200, "ATA")));
                Assert.That(disks["/dev/sda"].Wearout, Is.Null, "N/A");
                Assert.That(disks["/dev/sda"].Used, Is.EqualTo("ceph osd.3"));
                Assert.That((disks["/dev/sdb"].SmartSeverity, disks["/dev/sdb"].WearoutSeverity), Is.EqualTo((HealthSeverity.Critical, HealthSeverity.Critical)));
                Assert.That(disks["/dev/sdb"].Rpm, Is.Null, "0 tr/min : SSD");
                Assert.That((disks["/dev/sdc"].Wearout, disks["/dev/sdc"].WearoutSeverity, disks["/dev/sdc"].Severity),
                    Is.EqualTo(((int?)15, (HealthSeverity?)HealthSeverity.Warning, (HealthSeverity?)HealthSeverity.Warning)), "usure en texte, rpm illisible ignoré");
            });
        }

        // ------------------------------------------------------------------ services
        void Services_ShouldPutProxmoxServicesFirstAndFlagStoppedOrFailedOnes()
        {
            var services = NodeParsers.Services(Json("""
                [{"service":"chrony","name":"chrony","desc":"chrony, an NTP client/server","state":"stopped","active-state":"inactive","unit-state":"enabled"},
                 {"service":"corosync","name":"corosync","desc":"Corosync Cluster Engine","state":"running","active-state":"active","unit-state":"enabled"},
                 {"service":"pveproxy","name":"pveproxy","desc":"PVE API Proxy Server","state":"stopped","active-state":"failed","unit-state":"enabled"},
                 {"service":"pve-cluster","name":"pve-cluster","desc":"The Proxmox VE cluster filesystem","state":"running","active-state":"active","unit-state":"enabled"},
                 {"service":"syslog","name":"syslog","desc":"syslog","state":"unknown","active-state":"inactive","unit-state":"not-found"},
                 {"service":"postfix","name":"postfix","desc":"Postfix","state":"stopped","active-state":"inactive","unit-state":"disabled"}]
                """), clustered: true);
            var byName = services.ToDictionary(s => s.Name);

            Assert.Multiple(() =>
            {
                Assert.That(services.Select(s => s.Name), Is.EqualTo(new[] { "pve-cluster", "corosync", "pveproxy", "chrony", "postfix", "syslog" }));
                Assert.That(byName["pveproxy"].Severity, Is.EqualTo(HealthSeverity.Critical), "en échec");
                Assert.That(byName["chrony"].Severity, Is.EqualTo(HealthSeverity.Warning), "arrêté alors qu'activé");
                Assert.That(byName["syslog"].Severity, Is.Null, "non installé");
                Assert.That(byName["postfix"].Severity, Is.Null, "désactivé");
                Assert.That(byName["corosync"].Severity, Is.Null);
                Assert.That((byName["pveproxy"].Essential, byName["chrony"].Essential), Is.EqualTo((true, false)));
                Assert.That(byName["chrony"].Description, Is.EqualTo("chrony, an NTP client/server"));
            });
        }

        // ------------------------------------------------------------------ node row
        void Overview_ShouldMergeInventoryUpdatesAndHa()
        {
            var node = Node("pve1");
            var guests = new[] { Guest("pve1", 100), Guest("pve1", 9000, template: true), Guest("pve2", 101, template: true) };
            var updates = new NodeUpdatesDto
            {
                Node = "pve1", Online = true, PveVersion = "9.0.10", RunningKernel = "6.14.8-2-pve", InstalledKernel = "6.14.11-2-pve", RebootRequired = true,
                KernelUpdatePending = false, Packages = [new PackageUpdateDto { Package = "pve-manager" }, new PackageUpdateDto { Package = "libpve-common-perl" }]
            };
            var ha = new HaSummaryDto { MasterNode = "pve1", Lrm = new Dictionary<string, string> { ["pve1"] = "active" } };

            var overview = NodeParsers.Overview(node, guests, updates, ha);

            Assert.Multiple(() =>
            {
                Assert.That(overview.Templates, Is.EqualTo(1), "templates de ce nœud seulement");
                Assert.That((overview.PveVersion, overview.RunningKernel, overview.InstalledKernel), Is.EqualTo(("9.0.10", "6.14.8-2-pve", "6.14.11-2-pve")));
                Assert.That((overview.RebootRequired, overview.PendingUpdates), Is.EqualTo((true, (int?)2)));
                Assert.That((overview.LrmState, overview.HaMaster), Is.EqualTo(("active", true)));
                Assert.That(overview.FactsError, Is.Null);
            });
        }

        void DiskAndThin_WhenThresholdsAreSetInTheSettings_ShouldRateLikeTheHealthPage()
        {
            // Wear: warning at 40% remaining, critical at 15%; metadata: 60% / 80%.
            var thresholds = DiskHealthThresholds.From(setting => setting.Key switch
            {
                "sante.seuils.usure-ssd-avertissement" => 40,
                "sante.seuils.usure-ssd-critique" => 15,
                "sante.seuils.lvmthin-avertissement" => 60,
                _ => 80
            });

            var disk = NodeParsers.Disk(new PveDisk { DevPath = "/dev/sdc", Health = "PASSED", Wearout = JsonDocument.Parse("35").RootElement }, thresholds);
            var thin = NodeParsers.Thin(new PveLvmThinPool { Lv = "data", Vg = "pve", MetadataSize = 1000, MetadataUsed = 700 }, thresholds);
            var thinByDefault = NodeParsers.Thin(new PveLvmThinPool { Lv = "data", Vg = "pve", MetadataSize = 1000, MetadataUsed = 700 });

            Assert.Multiple(() =>
            {
                Assert.That(disk.WearoutSeverity, Is.EqualTo(HealthSeverity.Warning), "35 % restants : sous les 40 % réglés (défaut : 20 %)");
                Assert.That(thin.Severity, Is.EqualTo(HealthSeverity.Warning), "70 % : au-dessus des 60 % réglés");
                Assert.That(thinByDefault.Severity, Is.Null, "défaut : 75 %");
            });
        }

        void Disk_WhenProxmox9GivesOsdNumbersAsText_ShouldReadTheOsd()
        {
            // Proxmox VE 9.2 answer: OSD number as text, -1 as a number for a disk without an OSD.
            var disks = JsonSerializer.Deserialize<List<PveDisk>>("""
                [{"wearout":"N/A","osdid":-1,"health":"OK","by_id_link":"/dev/disk/by-id/scsi-0QEMU_QEMU_HARDDISK_drive-scsi0","osdid-list":null,"wwn":"unknown",
                  "gpt":1,"serial":"drive-scsi0","size":53687091200,"model":"QEMU_HARDDISK","devpath":"/dev/sda","vendor":"QEMU    ","rpm":0,"type":"ssd","used":"BIOS boot"},
                 {"by_id_link":"/dev/disk/by-id/scsi-0QEMU_QEMU_HARDDISK_drive-scsi1","gpt":0,"osdid-list":["4"],"wwn":"unknown","serial":"drive-scsi1",
                  "size":107374182400,"model":"QEMU_HARDDISK","osdid":"4","wearout":"N/A","health":"OK","osdencrypted":0,"used":"LVM","bluestore":1,"type":"ssd",
                  "devpath":"/dev/sdb","rpm":0,"vendor":"QEMU    "}]
                """, PveJson.Options)!;

            Assert.Multiple(() =>
            {
                Assert.That(NodeParsers.Disk(disks[0]).OsdId, Is.Null);
                Assert.That(NodeParsers.Disk(disks[1]).OsdId, Is.EqualTo(4));
                Assert.That(disks[1].OsdIds, Is.EqualTo(new[] { 4 }));
                Assert.That((NodeParsers.Disk(disks[1]).Wearout, NodeParsers.Disk(disks[1]).Vendor), Is.EqualTo(((int?)null, "QEMU")));
            });
        }

        void Status_WhenProxmox7WithoutBootInfoNorCurrentKernel_ShouldFallBackOnKversion()
        {
            var status = NodeParsers.Status(Json("""
                {"cpu":0.01,"cpuinfo":{"cores":4,"cpus":8,"mhz":"2400.000","model":"Intel(R) Xeon(R) E-2234 CPU @ 3.60GHz","sockets":1,"hvm":"1"},
                 "kversion":"Linux 5.15.131-2-pve #1 SMP PVE 5.15.131-3 (2023-12-01T13:42Z)","loadavg":["1.20","1.10","1.00"],
                 "memory":{"free":1,"total":3,"used":2},"pveversion":"pve-manager/7.4-17/513c62be","rootfs":{"free":5,"total":10,"used":5},
                 "swap":{"free":0,"total":0,"used":0},"uptime":100,"wait":0}
                """));

            Assert.Multiple(() =>
            {
                Assert.That(status.PveVersion, Is.EqualTo("7.4-17"));
                Assert.That(status.KernelRelease, Is.EqualTo("5.15.131-2-pve"));
                Assert.That(status.BootMode, Is.Null);
                Assert.That(status.RootAvailable, Is.EqualTo(5), "sans « avail », l'espace libre");
                Assert.That(status.KsmShared, Is.Zero);
            });
        }

        // ------------------------------------------------------------------ historique
        void Rrd_ShouldSortPointsAndDropThoseWithoutMeasure()
        {
            var samples = JsonSerializer.Deserialize<List<PveNodeRrdSample>>("""
                [{"time":1800000120,"cpu":0.2,"iowait":0.01,"loadavg":"1.5","memused":2147483648,"memtotal":4294967296,"netin":1000,"netout":500,
                  "rootused":10,"roottotal":100,"swapused":0,"swaptotal":8,"maxcpu":4},
                 {"time":1800000060},
                 {"time":1800000000,"cpu":0.1,"memused":1073741824,"memtotal":4294967296,"netin":800,"netout":400}]
                """, PveJson.Options)!;

            var points = NodeParsers.Rrd(samples);

            Assert.Multiple(() =>
            {
                Assert.That(points.Select(p => p.Time.ToUnixTimeSeconds()), Is.EqualTo(new[] { 1800000000L, 1800000120L }), "trou du nœud arrêté écarté");
                Assert.That(points[1].LoadAverage, Is.EqualTo(1.5), "loadavg en texte");
                Assert.That((points[1].IoWait, points[1].RootUsed, points[1].SwapTotal), Is.EqualTo((0.01, 10.0, 8.0)));
                Assert.That(points[0].IoWait, Is.Null);
            });
        }

        // ------------------------------------------------------------------ abonnement
        void Subscription_WhenActive_ShouldReadLevelProductAndDueDateWithoutTheKey()
        {
            var subscription = NodeParsers.Subscription(Json("""
                {"status":"active","level":"c","productname":"Proxmox VE Community Subscription 2 CPUs/year","key":"pve2c-0123456789",
                 "nextduedate":"2027-04-21","regdate":"2026-04-21 00:00:00","serverid":"ABCDEF","sockets":2,"message":"Your subscription is active.",
                 "signature":"c2ln"}
                """));

            Assert.Multiple(() =>
            {
                Assert.That(subscription.Active, Is.True);
                Assert.That(subscription.Level, Is.EqualTo("Community"));
                Assert.That(subscription.ProductName, Does.StartWith("Proxmox VE Community"));
                Assert.That(subscription.NextDueDate, Is.EqualTo(new DateOnly(2027, 4, 21)));
                Assert.That(JsonSerializer.Serialize(subscription), Does.Not.Contain("pve2c-0123456789"), "la clé ne sort jamais");
            });
        }

        void Overview_WhenOnlyPackagesAreUnreadable_ShouldKeepVersionAndKernels()
        {
            var updates = new NodeUpdatesDto
            {
                Node = "pve1", Online = true, Error = "Permission check failed (/nodes/pve1/apt/update, Sys.Audit)", PveVersion = "9.0.10",
                RunningKernel = "6.14.8-2-pve", InstalledKernel = "6.14.11-2-pve", RebootRequired = true
            };

            var overview = NodeParsers.Overview(Node("pve1"), [], updates, new HaSummaryDto());

            Assert.Multiple(() =>
            {
                Assert.That((overview.PveVersion, overview.RunningKernel, overview.InstalledKernel), Is.EqualTo(("9.0.10", "6.14.8-2-pve", "6.14.11-2-pve")));
                Assert.That(overview.RebootRequired, Is.True, "le noyau se lit sans la liste des paquets");
                Assert.That((overview.PendingUpdates, overview.KernelUpdatePending), Is.EqualTo(((int?)null, false)), "paquets inconnus");
                Assert.That(overview.FactsError, Does.Contain("apt/update"));
            });
        }

        void Thin_ShouldNameThePoolAndRateItsMetadata()
        {
            var pool = NodeParsers.Thin(new PveLvmThinPool
            {
                Lv = "data", Vg = "pve", LvSize = 900L << 30, Used = 310L << 30, MetadataSize = 1000, MetadataUsed = 920
            });

            Assert.Multiple(() =>
            {
                Assert.That(pool.Name, Is.EqualTo("pve/data"));
                Assert.That(pool.MetadataRatio, Is.EqualTo(0.92).Within(1e-9));
                Assert.That(pool.Severity, Is.EqualTo(HealthSeverity.Critical));
            });
        }

        void Zfs_ShouldReadOccupationFragmentationAndHealth()
        {
            var pool = NodeParsers.Zfs(JsonSerializer.Deserialize<PveZfsPool>("""
                {"name":"rpool","size":498216206336,"alloc":23622320128,"free":474593886208,"frag":3,"dedup":1.0,"health":"DEGRADED"}
                """, PveJson.Options)!);

            Assert.Multiple(() =>
            {
                Assert.That((pool.Size, pool.Allocated, pool.Free), Is.EqualTo((498216206336L, 23622320128L, 474593886208L)));
                Assert.That((pool.Fragmentation, pool.Dedup), Is.EqualTo(((int?)3, (double?)1.0)));
                Assert.That(pool.Severity, Is.EqualTo(HealthSeverity.Warning));
            });
        }

        void Overview_WhenUpdatesUnreadable_ShouldSayWhyWithoutVersion()
        {
            var updates = new NodeUpdatesDto { Node = "pve1", Online = true, Error = "Permission check failed (/nodes/pve1, Sys.Audit)" };

            var overview = NodeParsers.Overview(Node("pve1"), [], updates, new HaSummaryDto());

            Assert.Multiple(() =>
            {
                Assert.That((overview.PveVersion, overview.PendingUpdates, overview.RebootRequired), Is.EqualTo(((string?)null, (int?)null, false)));
                Assert.That(overview.FactsError, Does.Contain("Sys.Audit"));
                Assert.That((overview.LrmState, overview.HaMaster), Is.EqualTo(((string?)null, false)));
            });
        }

        void DiskHealthThresholds_WhenCriticalIsLessSevereThanWarning_ShouldClampIt()
        {
            var thresholds = DiskHealthThresholds.From(setting => setting.Key switch
            {
                "sante.seuils.usure-ssd-avertissement" => 20,
                "sante.seuils.usure-ssd-critique" => 30,
                "sante.seuils.lvmthin-avertissement" => 90,
                _ => 70
            });

            Assert.That((thresholds.WearoutCritical, thresholds.MetadataCritical), Is.EqualTo((20, 0.9)));
        }

        void Overview_WhenNodeOffline_ShouldHaveNeitherFactsNorError()
        {
            var overview = NodeParsers.Overview(Node("pve3") with { Status = "offline" }, [], new NodeUpdatesDto { Node = "pve3", Online = false }, new HaSummaryDto(),
                "Versions et mises à jour des nœuds illisibles : délai dépassé");

            Assert.Multiple(() =>
            {
                Assert.That((overview.PveVersion, overview.PendingUpdates), Is.EqualTo(((string?)null, (int?)null)));
                Assert.That(overview.FactsError, Is.Null, "hors ligne : rien à lire, pas d'erreur à afficher");
            });
        }

        void Subscription_ShouldLowerTheStatus(string json, string expected)
        {
            var subscription = NodeParsers.Subscription(Json(json));
            Assert.Multiple(() =>
            {
                Assert.That(subscription.Status, Is.EqualTo(expected));
                Assert.That(subscription.Active, Is.False);
            });
        }

        void CpuInfo_WhenProxmox9Status_ShouldReadModelAndFlags()
        {
            var (model, flags) = NodeParsers.CpuInfo(Json("""
                {"cpuinfo":{"cores":32,"cpus":64,"flags":"fpu vme de pse avx512f avx512_bf16 la57","hvm":"1","mhz":"3250.000",
                 "model":"AMD EPYC 9354P 32-Core Processor","sockets":1,"user_hz":100},"uptime":1}
                """));

            Assert.That((model, flags), Is.EqualTo(("AMD EPYC 9354P 32-Core Processor", "fpu vme de pse avx512f avx512_bf16 la57")));
        }

        void CpuTypes_WhenCapabilities_ShouldListEveryNameWithCustomModels()
        {
            var types = NodeParsers.CpuTypes(Json("""
                [{"custom":0,"name":"486","vendor":"GenuineIntel"},{"custom":0,"name":"EPYC-Milan","vendor":"AuthenticAMD"},
                 {"custom":0,"name":"x86-64-v3","vendor":"default"},{"custom":1,"name":"custom-legacy","vendor":"GenuineIntel"}]
                """));

            Assert.That(types, Is.EqualTo(new[] { "486", "EPYC-Milan", "x86-64-v3", "custom-legacy" }));
        }

        void Overview_WhenFactsNotRead_ShouldKeepTheReasonOfTheDatacenter()
        {
            var overview = NodeParsers.Overview(Node("pve1"), [], null, new HaSummaryDto(), "Versions et mises à jour des nœuds illisibles : délai dépassé");

            Assert.That(overview.FactsError, Does.EndWith("délai dépassé"));
        }

        void Status_ShouldNameTheBootMode(string bootInfo, string expected) =>
            Assert.That(NodeParsers.Status(Json($$"""{"boot-info":{{bootInfo}}}""")).BootMode, Is.EqualTo(expected));

        void ManagerVersion_ShouldKeepTheVersionPart(string? pveversion, string? expected) =>
            Assert.That(NodeParsers.ManagerVersion(pveversion), Is.EqualTo(expected));

        void CpuInfo_WhenFlagsMissing_ShouldReturnNull() =>
            Assert.That(NodeParsers.CpuInfo(Json("""{"cpuinfo":{"cpus":8,"model":"Intel(R) Xeon(R) E-2234 CPU @ 3.60GHz"}}""")).Flags, Is.Null);

        void ServiceSeverity_ShouldDependOnStateUnitAndRole(string name, string state, string? active, string? unit, bool clustered, HealthSeverity? expected) =>
            Assert.That(NodeParsers.ServiceSeverity(name, state, active, unit, clustered), Is.EqualTo(expected));

        void CertificateSeverity_ShouldUseTheThresholdsOfTheSettings(int? daysLeft, HealthSeverity? expected) =>
            Assert.That(NodeParsers.CertificateSeverity(daysLeft, 30, 7), Is.EqualTo(expected));

        void Network_WhenNotAList_ShouldBeEmpty() => Assert.That(NodeParsers.Network(Json("{}")), Is.Empty);
    }

    private static NodeSummary Node(string name) => new()
    {
        DatacenterId = "dc", DatacenterName = "DC", Name = name, Status = "online", GuestCount = 2, RunningGuestCount = 1
    };

    private static GuestSummary Guest(string node, int vmId, bool template = false) => new()
    {
        DatacenterId = "dc", DatacenterName = "DC", VmId = vmId, Node = node, Status = template ? "stopped" : "running", IsTemplate = template
    };

    private static JsonElement Json(string text)
    {
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }
}
