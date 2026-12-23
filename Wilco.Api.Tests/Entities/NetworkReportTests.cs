using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Network report, on a typical set: Paris (3 nodes, pbs-paris, out through the fw-paris firewall declared by hand),
///     Lyon (2 nodes, out through the pfsense-lyon VM) and Metz (unknown gateway, pbs-metz on another network, backed up by Paris and Metz).
/// </summary>
[TestFixture]
public sealed class NetworkReportTests
{
    private static NodeInterfaceDto Bridge(string name, string cidr, string? gateway = null) =>
        new() { Name = name, Type = "bridge", Active = true, Cidr = cidr, Gateway = gateway };

    private static NetworkHostFacts Node(string name, string cidr, string? gateway, string iface = "vmbr0") =>
        new() { Name = name, Kind = NetworkHostKind.Node, Version = "9.0.3", Cores = 32, MemTotal = 256L << 30, ManagementIp = cidr.Split('/')[0], Interfaces = [Bridge(iface, cidr, gateway)] };

    private static NetworkPbsFacts Pbs(string id, string name, string cidr, string? gateway, string iface = "eno1") => new()
    {
        Host = new NetworkHostFacts
        {
            Name = name, Kind = NetworkHostKind.Pbs, ServerId = id, ManagementIp = cidr.Split('/')[0], Version = "4.0",
            Interfaces = [new NodeInterfaceDto { Name = iface, Type = "eth", Active = true, Cidr = cidr, Gateway = gateway }]
        }
    };

    private static NetworkGuestFacts Guest(string dc, int vmid, string name, string node, string ip, int? tag = null, bool firewall = true,
        params NetworkFirewallRule[] rules) => new()
    {
        DatacenterId = dc, VmId = vmid, Name = name, Node = node, Running = true, Ips = [ip],
        Nics = [new GuestNetwork { Key = "net0", Bridge = "vmbr0", VlanTag = tag, Firewall = firewall }],
        FirewallEnabled = firewall, Rules = rules
    };

    private static NetworkFirewallRule Accept(string? dport, string? source = null, string? macro = null, string? comment = null, int pos = 0) =>
        new() { Type = "in", Action = "ACCEPT", Enabled = true, Dport = dport, Proto = dport is null ? null : "tcp", Source = source, Macro = macro, Comment = comment, Pos = pos };

    private static NetworkDatacenterFacts Paris(params NetworkGuestFacts[] guests) => new()
    {
        Id = "paris", Name = "Paris DC1", FirewallEnabled = true,
        Nodes = [Node("pve-01", "172.21.3.11/24", "172.21.3.1"), Node("pve-02", "172.21.3.12/24", "172.21.3.1"), Node("pve-03", "172.21.3.13/24", "172.21.3.1")],
        Guests = guests,
        PbsStorages = [new NetworkPbsStorage("pbs-paris", "172.21.3.20", null, "backups"), new NetworkPbsStorage("pbs-offsite", "10.40.9.10", 8007, "offsite")],
        Vnets = [new NetworkVnet("vdmz", "dmz", 82, "vlanzone")]
    };

    private static NetworkDatacenterFacts Lyon(params NetworkFirewallRule[] clusterRules) => new()
    {
        Id = "lyon", Name = "Lyon Lab", FirewallEnabled = true,
        Nodes = [Node("pve-lyon-01", "10.30.0.11/24", "10.30.0.1"), Node("pve-lyon-02", "10.30.0.12/24", "10.30.0.1")],
        Guests = [Guest("lyon", 101, "pfsense-lyon", "pve-lyon-02", "10.30.0.1")],
        ClusterRules = clusterRules
    };

    private static NetworkDatacenterFacts Metz() => new()
    {
        Id = "metz", Name = "Metz", FirewallEnabled = true,
        Nodes = [Node("metzh4", "10.40.8.14/24", "10.40.8.254"), Node("metzh5", "10.40.8.15/24", "10.40.8.254")],
        PbsStorages = [new NetworkPbsStorage("pbs-metz", "pbs-metz", null, "store")]
    };

    private static readonly NetworkDeviceDto _FwParis = new()
    {
        Id = "dev-1", Name = "fw-paris", Ip = "172.21.3.1", Role = NetworkDeviceRole.Firewall, Description = "FortiGate 60F"
    };

    private static NetworkReportDto Report(IReadOnlyList<NetworkDatacenterFacts>? datacenters = null, IReadOnlyList<NetworkDeviceDto>? devices = null,
        IReadOnlyList<NetworkTunnelRecordDto>? tunnels = null, IReadOnlyList<NetworkVlanSettingDto>? vlans = null) =>
        NetworkReport.Build(new NetworkReportInput
        {
            Datacenters = datacenters ?? [Paris(), Lyon(), Metz()],
            PbsServers = [Pbs("pbs1", "pbs-paris", "172.21.3.20/24", "172.21.3.1"), Pbs("pbs2", "pbs-metz", "10.40.9.10/24", "10.40.9.1", "bond0")],
            Devices = devices ?? [_FwParis],
            Tunnels = tunnels ?? [],
            VlanSettings = vlans ?? [],
            SensitivePorts = [22, 3389, 8006]
        });

    [Test]
    public void Sensitive_WhenTheRuleHasNoPortOrAnAnyNetworkOrANamedPort_ShouldFlagOnlyWhatOpensAPort()
    {
        int[] sensitive = [22, 3389];
        NetworkFirewallRule Rule(string? proto = null, string? dport = null, string? source = null) =>
            new() { Type = "in", Action = "ACCEPT", Enabled = true, Proto = proto, Dport = dport, Source = source };
        bool Check(NetworkFirewallRule rule) => NetworkReport.Sensitive(rule, NetworkReport.Ports(rule), sensitive);

        Assert.Multiple(() =>
        {
            Assert.That(Check(Rule("icmp")), Is.False, "ICMP n'a pas de port");
            Assert.That(Check(Rule("tcp")), Is.True, "tous les ports TCP");
            Assert.That(Check(Rule("tcp", "22", "0.0.0.0/0")), Is.True, "0.0.0.0/0 = toutes les sources");
            Assert.That(Check(Rule("tcp", "22", "::/0")), Is.True);
            Assert.That(Check(Rule("tcp", "22", "10.0.0.0/8")), Is.False);
            Assert.That(Check(Rule("tcp", "ssh")), Is.True, "nom de service : son port");
            Assert.That(Check(Rule("tcp", "https")), Is.False);
        });
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Build_ShouldSortTheVmsByVlanWithTheirNameColorAndFirewall", Build_ShouldSortTheVmsByVlanWithTheirNameColorAndFirewall),
            ("Build_WhenVmsAreOnSdnVnets_ShouldTakeTheVlanOfTheVnet", Build_WhenVmsAreOnSdnVnets_ShouldTakeTheVlanOfTheVnet),
            ("Build_ShouldGiveEachVlanItsGatewayAndTheBridgeItLeavesBy", Build_ShouldGiveEachVlanItsGatewayAndTheBridgeItLeavesBy),
            ("VnetNetworks_WhenTheFirstSubnetIsIpv6_ShouldKeepTheIpv4OneElseTheNetworkOfItsVms", VnetNetworks_WhenTheFirstSubnetIsIpv6_ShouldKeepTheIpv4OneElseTheNetworkOfItsVms),
            ("Build_ShouldAttachEachPbsToItsDatacenterAndShowAnOffSiteNetwork", Build_ShouldAttachEachPbsToItsDatacenterAndShowAnOffSiteNetwork),
            ("Build_ShouldDeduceTheBackupFlowsAndLinkTheDatacenters", Build_ShouldDeduceTheBackupFlowsAndLinkTheDatacenters),
            ("Build_WhenTheGatewayIsAKnownVm_ShouldSayWhichVmAndWarnThatItsNodeCarriesTheExit", Build_WhenTheGatewayIsAKnownVm_ShouldSayWhichVmAndWarnThatItsNodeCarriesTheExit),
            ("VnetNetworks_ShouldTakeTheSubnetElseTheNetworkOfTheVmsOnItsVlan", VnetNetworks_ShouldTakeTheSubnetElseTheNetworkOfTheVmsOnItsVlan),
            ("Build_ShouldReadTheClusterFirewallRulesAndFlagSensitivePortsOpenToAll", Build_ShouldReadTheClusterFirewallRulesAndFlagSensitivePortsOpenToAll),
            ("Build_ShouldPlaceDeclaredTunnelsBetweenDatacentersAndNameTheirEndpoints", Build_ShouldPlaceDeclaredTunnelsBetweenDatacentersAndNameTheirEndpoints),
            ("Build_WhenAVnetHasNoVm_ShouldStillListItsVlanAsEmpty", Build_WhenAVnetHasNoVm_ShouldStillListItsVlanAsEmpty),
            ("Build_WhenNodesLeaveByDifferentGatewaysOrNone_ShouldSaySo", Build_WhenNodesLeaveByDifferentGatewaysOrNone_ShouldSaySo),
            ("Build_WhenTheGatewayIsADeclaredDevice_ShouldNameItWithItsRole", Build_WhenTheGatewayIsADeclaredDevice_ShouldNameItWithItsRole),
            ("Build_WhenAPbsIsFarFromEveryDatacenter_ShouldPutItApart", Build_WhenAPbsIsFarFromEveryDatacenter_ShouldPutItApart),
            ("Build_WhenADatacenterOrAHostIsUnreadable_ShouldSayItWithoutFailing", Build_WhenADatacenterOrAHostIsUnreadable_ShouldSayItWithoutFailing),
            ("Build_OnTheClientsDatacenter_ShouldNameEachVlanAfterItsClient", Build_OnTheClientsDatacenter_ShouldNameEachVlanAfterItsClient),
            ("Build_WhenGatewaysAreUnknown_ShouldListThemAndProposeToAddTheFirst", Build_WhenGatewaysAreUnknown_ShouldListThemAndProposeToAddTheFirst),
            ("Build_WhenTheDatacenterFirewallIsOff_ShouldCountNoVmAsProtected", Build_WhenTheDatacenterFirewallIsOff_ShouldCountNoVmAsProtected),
            ("""ClientOf_ShouldNameTheZoneAfterTheClientOfTheFirstLetters (new[] { "acme-app-01", "acme-db-01" }, "ACME Industrie")""", () => ClientOf_ShouldNameTheZoneAfterTheClientOfTheFirstLetters(new[] { "acme-app-01", "acme-db-01" }, "ACME Industrie")),
            ("""ClientOf_ShouldNameTheZoneAfterTheClientOfTheFirstLetters (new[] { "ACM-SQL01", "acm-web" }, "ACME Industrie")""", () => ClientOf_ShouldNameTheZoneAfterTheClientOfTheFirstLetters(new[] { "ACM-SQL01", "acm-web" }, "ACME Industrie")),
            ("""ClientOf_ShouldNameTheZoneAfterTheClientOfTheFirstLetters (new[] { "bor-app-01" }, "Boréal")""", () => ClientOf_ShouldNameTheZoneAfterTheClientOfTheFirstLetters(new[] { "bor-app-01" }, "Boréal")),
            ("""ClientOf_ShouldNameTheZoneAfterTheClientOfTheFirstLetters (new[] { "xyz-01", "xyz-02" }, "XYZ")""", () => ClientOf_ShouldNameTheZoneAfterTheClientOfTheFirstLetters(new[] { "xyz-01", "xyz-02" }, "XYZ")),
            ("""ClientOf_ShouldNameTheZoneAfterTheClientOfTheFirstLetters (new[] { "acme-app-01", "bor-db-01" }, null)""", () => ClientOf_ShouldNameTheZoneAfterTheClientOfTheFirstLetters(new[] { "acme-app-01", "bor-db-01" }, null)),
            ("""ClientOf_ShouldNameTheZoneAfterTheClientOfTheFirstLetters (new[] { "ac" }, null)""", () => ClientOf_ShouldNameTheZoneAfterTheClientOfTheFirstLetters(new[] { "ac" }, null)),
            ("Build_WhenAGatewayIsANode_ShouldSayItIsTheNode", Build_WhenAGatewayIsANode_ShouldSayItIsTheNode),
            ("Build_WhenAVmOpensASensitivePortToAll_ShouldListItToCheck", Build_WhenAVmOpensASensitivePortToAll_ShouldListItToCheck),
            ("Build_WhenAnAddressIsBothAVmAndADevice_ShouldSayItIsTheVm", Build_WhenAnAddressIsBothAVmAndADevice_ShouldSayItIsTheVm),
            ("""Ports_ShouldReadTheDportOrTheMacro ("80,443", null, "80, 443/tcp")""", () => Ports_ShouldReadTheDportOrTheMacro("80,443", null, "80, 443/tcp")),
            ("""Ports_ShouldReadTheDportOrTheMacro ("5900:5999", null, "5900–5999/tcp")""", () => Ports_ShouldReadTheDportOrTheMacro("5900:5999", null, "5900–5999/tcp")),
            ("""Ports_ShouldReadTheDportOrTheMacro (null, "SSH", "22/tcp")""", () => Ports_ShouldReadTheDportOrTheMacro(null, "SSH", "22/tcp")),
            ("""Ports_ShouldReadTheDportOrTheMacro (null, "Web", "80, 443/tcp")""", () => Ports_ShouldReadTheDportOrTheMacro(null, "Web", "80, 443/tcp")),
            ("Ports_WhenTheRuleNamesNoPort_ShouldMeanAllPorts", Ports_WhenTheRuleNamesNoPort_ShouldMeanAllPorts));

        void Build_ShouldSortTheVmsByVlanWithTheirNameColorAndFirewall()
        {
            var paris = Paris(
                Guest("paris", 110, "rp-paris", "pve-01", "172.21.82.10", 82, true, Accept("80"), Accept("443")),
                Guest("paris", 111, "waf-02", "pve-02", "172.21.82.11", 82, false),
                Guest("paris", 120, "mariadb-01", "pve-02", "172.21.84.30", 84, true, Accept("3306", "172.21.83.0/24")),
                Guest("paris", 121, "srv-app-01", "pve-03", "172.21.83.20", 83, true),
                Guest("paris", 130, "outil", "pve-01", "172.21.3.50"));

            var report = Report([paris], vlans: [new NetworkVlanSettingDto("paris", 83, "back", "#123456")]);

            var vlans = report.Vlans.Where(v => v.DatacenterId == "paris").ToList();
            var dmz = vlans.Single(v => v.Tag == 82);
            Assert.Multiple(() =>
            {
                Assert.That(vlans.Select(v => v.Tag), Is.EqualTo(new int?[] { 82, 83, 84, null }), "VLAN par numéro, sans VLAN en dernier");
                Assert.That(dmz is { Name: "dmz", NameSource: "sdn", Network: "172.21.82.0/24", NetworkGuessed: true }, Is.True);
                Assert.That(dmz.Color, Is.EqualTo(NetworkReport.VlanPalette[0]));
                Assert.That(dmz.Firewall, Is.EqualTo("80, 443 entrants ; 1 VM sans pare-feu"));
                Assert.That(dmz.Guests.Select(g => (g.Name, g.Firewall)), Is.EqualTo(new[] { ("rp-paris", true), ("waf-02", false) }));
                Assert.That(vlans.Single(v => v.Tag == 83) is { Name: "back", NameSource: "manual", Color: "#123456", CustomColor: true }, Is.True);
                Assert.That(vlans.Single(v => v.Tag == 84) is { Name: "VLAN 84", Firewall: "3306 depuis back" }, Is.True);
                Assert.That(vlans.Single(v => v.Tag == 83).Firewall, Is.EqualTo("aucune entrée autorisée"));
                Assert.That(vlans.Single(v => v.Tag is null) is { Name: "vmbr0, sans VLAN", Color: NetworkReport.NoVlanColor }, Is.True);
                Assert.That(report.Security is { Guests: 5, GuestsWithFirewall: 4, Vlans: 3 }, Is.True);
            });
        }

        void Build_WhenVmsAreOnSdnVnets_ShouldTakeTheVlanOfTheVnet()
        {
            var onVnet = Guest("paris", 150, "rp-sdn", "pve-01", "172.21.82.20") with
            {
                Nics = [new GuestNetwork { Key = "net0", Bridge = "vdmz", Firewall = true }]
            };
            var onSimple = Guest("paris", 151, "lab-01", "pve-02", "10.99.0.5") with
            {
                Nics = [new GuestNetwork { Key = "net0", Bridge = "vlab", Firewall = true }]
            };
            var paris = Paris(onVnet, onSimple, Guest("paris", 110, "rp-paris", "pve-01", "172.21.82.10", 82)) with
            {
                Vnets = [new NetworkVnet("vdmz", "dmz", 82, "vlanzone"), new NetworkVnet("vlab", "labo isolé", null, "simple")]
            };

            var vlans = Report([paris]).Vlans;

            Assert.Multiple(() =>
            {
                Assert.That(vlans.Single(v => v.Tag == 82) is { Name: "dmz", NameSource: "sdn" }, Is.True);
                Assert.That(vlans.Single(v => v.Tag == 82).Guests.Select(g => g.Name), Is.EqualTo(new[] { "rp-paris", "rp-sdn" }), "carte sur le VNet ou avec le tag : même VLAN");
                Assert.That(vlans.Single(v => v.Tag is null) is { Name: "labo isolé", NameSource: "sdn", Bridge: "vlab" }, Is.True, "VNet sans VLAN : son alias, pas « sans VLAN »");
                Assert.That(vlans.Single(v => v.Tag == 82).Vnet, Is.EqualTo("vdmz"), "le VNet de la zone, pour la tuile VLAN de la fiche du datacenter");
                Assert.That(DatacenterSheetRules.VlanFigures(vlans, "paris"), Is.EqualTo((1, 1)), "82 sur un VNet et 82 d'une carte : un seul VLAN ; le VNet sans tag n'est pas compté");
            });
        }

        void Build_ShouldGiveEachVlanItsGatewayAndTheBridgeItLeavesBy()
        {
            var sdn = Guest("paris", 160, "web-01", "pve-01", "172.21.82.30") with { Nics = [new GuestNetwork { Key = "net0", Bridge = "vdmz", Firewall = true }] };
            var declared = Guest("paris", 161, "db-01", "pve-02", "172.21.84.30", 84) with { Gateways = ["172.21.84.254"] };
            var declared2 = Guest("paris", 162, "db-02", "pve-02", "172.21.84.31", 84) with { Gateways = ["172.21.84.254", "192.168.1.1"] };
            var paris = Paris(sdn, declared, declared2) with
            {
                Subnets = [new NetworkVnetSubnet("vdmz", "172.21.82.0/24", "172.21.3.1")],
                Zones = [new NetworkSdnZone("vlanzone", "vlan", "vmbr0")]
            };

            var vlans = Report([paris]).Vlans;

            var dmz = vlans.Single(v => v.Tag == 82);
            var data = vlans.Single(v => v.Tag == 84);
            Assert.Multiple(() =>
            {
                Assert.That(dmz is { Network: "172.21.82.0/24", NetworkGuessed: false, Gateway: "172.21.3.1", GatewayName: "fw-paris" }, Is.True, "sous-réseau SDN");
                Assert.That(dmz.Bridges, Is.EqualTo(new[] { "vdmz → vmbr0" }), "VNet, puis le pont de sa zone");
                Assert.That(data is { Gateway: "172.21.84.254", GatewayName: null, NetworkGuessed: true }, Is.True, "la plus déclarée par les VM, dans le réseau de la zone");
                Assert.That(data.Bridges, Is.EqualTo(new[] { "vmbr0" }));
            });
        }

        void VnetNetworks_WhenTheFirstSubnetIsIpv6_ShouldKeepTheIpv4OneElseTheNetworkOfItsVms()
        {
            var onV6Only = Guest("paris", 172, "web-01", "pve-01", "172.23.210.10", 110);
            var paris = Paris(onV6Only) with
            {
                Vnets = [new NetworkVnet("vdual", "dual", 120, "vlanzone"), new NetworkVnet("v6", "v6", 110, "vlanzone")],
                Subnets =
                [
                    new NetworkVnetSubnet("vdual", "2001:db8::/64", "2001:db8::1"), new NetworkVnetSubnet("vdual", "172.21.120.0/24", "172.21.120.1"),
                    new NetworkVnetSubnet("v6", "fd00:25:3::/64", null)
                ]
            };

            var networks = NetworkReport.VnetNetworks(paris).ToDictionary(n => n.Vnet.Name);

            Assert.Multiple(() =>
            {
                Assert.That(networks["vdual"] is { Network: "172.21.120.0/24", Guessed: false, Gateway: "172.21.120.1" }, Is.True, "le sous-réseau IPv4, même listé après");
                Assert.That(networks["v6"] is { Network: "172.23.210.0/24", Guessed: true }, Is.True, "IPv6 seul : le /24 de ses VM");
            });
        }

        void Build_ShouldAttachEachPbsToItsDatacenterAndShowAnOffSiteNetwork()
        {
            var report = Report();

            var metz = report.Sites.Single(s => s.Id == "metz");
            var paris = report.Sites.Single(s => s.Id == "paris");
            Assert.Multiple(() =>
            {
                Assert.That(report.Hosts.Single(h => h.Name == "pbs-paris").DatacenterId, Is.EqualTo("paris"), "même réseau que les nœuds");
                Assert.That(report.Hosts.Single(h => h.Name == "pbs-metz").DatacenterId, Is.EqualTo("metz"), "parmi ceux qui y sauvegardent, le plus proche");
                Assert.That(paris.Segments, Has.Count.EqualTo(1));
                Assert.That(paris.Segments[0] is { Main: true, Title: "Paris DC1", Network: "172.21.3.0/24", Interface: "eno1, vmbr0" }, Is.True);
                Assert.That(paris.Segments[0].Hosts, Is.EqualTo(new[] { "pve-01", "pve-02", "pve-03", "pbs-paris" }), "nœuds puis PBS");
                Assert.That(paris.MainGateway, Is.EqualTo("172.21.3.1"));
                Assert.That(metz.Segments.Select(s => s.Title), Is.EqualTo(new[] { "Metz", "Hors site" }));
                Assert.That(metz.Segments[1] is { Network: "10.40.9.0/24", Gateway: "10.40.9.1", GatewayKind: NetworkGatewayKind.Unknown }, Is.True);
                Assert.That(report.Sites.Select(s => s.Name), Is.EqualTo(new[] { "Lyon Lab", "Metz", "Paris DC1" }));
            });
        }

        void Build_ShouldDeduceTheBackupFlowsAndLinkTheDatacenters()
        {
            var report = Report();

            var toMetz = report.Flows.Single(f => f.Origin.Contains("pbs-offsite", StringComparison.Ordinal));
            var link = report.Links.Single(l => new[] { l.FromId, l.ToId }.Order().SequenceEqual(new[] { "metz", "paris" }));
            Assert.Multiple(() =>
            {
                Assert.That(toMetz.From, Is.EqualTo("pve-01, pve-02, pve-03"));
                Assert.That(toMetz.To, Is.EqualTo("pbs-metz 10.40.9.10"));
                Assert.That(toMetz.Port, Is.EqualTo("8007/tcp"));
                Assert.That(toMetz is { FromDatacenterId: "paris", ToDatacenterId: "metz", ToCheck: false }, Is.True);
                Assert.That(link.Ports, Is.EqualTo(new[] { "8007/tcp" }));
                Assert.That(link.Tunnels, Is.Empty);
                Assert.That(report.Gateways.Single(g => g.Ip == "172.21.3.1").Badges, Is.EqualTo(new[] { "→ Metz 8007" }));
                Assert.That(report.Gateways.Single(g => g.Ip == "10.40.8.254").Badges, Is.EqualTo(new[] { "← Paris DC1 8007" }));
                Assert.That(report.Flows.Where(f => f.Purpose == "Corosync (cluster)").Select(f => f.FromDatacenterId), Is.EquivalentTo(new[] { "lyon", "metz", "paris" }));
            });
        }

        void Build_WhenTheGatewayIsAKnownVm_ShouldSayWhichVmAndWarnThatItsNodeCarriesTheExit()
        {
            var report = Report();

            var host = report.Hosts.Single(h => h.Name == "pve-lyon-01");
            var gateway = report.Gateways.Single(g => g.Ip == "10.30.0.1");
            var warning = report.Attention.Single(a => a.VmId == 101);
            Assert.Multiple(() =>
            {
                Assert.That(host.Gateway, Is.EqualTo("10.30.0.1"));
                Assert.That(host.GatewayKind, Is.EqualTo(NetworkGatewayKind.Vm));
                Assert.That(gateway.Name, Is.EqualTo("pfsense-lyon"));
                Assert.That(gateway.Detail, Is.EqualTo("VM 101 · sur pve-lyon-02"));
                Assert.That(report.Hosts.Single(h => h.Name == "pve-lyon-02").CarriesGateway, Is.True);
                Assert.That(host.CarriesGateway, Is.False);
                Assert.That(warning.Level, Is.EqualTo(NetworkAttentionLevel.Warning));
                Assert.That(warning.Text, Does.Contain("pfsense-lyon").And.Contain("pve-lyon-02"));
            });
        }

        void VnetNetworks_ShouldTakeTheSubnetElseTheNetworkOfTheVmsOnItsVlan()
        {
            var onTag = Guest("paris", 170, "acme-app-01", "pve-01", "172.23.200.10", 200) with { Gateways = ["172.23.200.254"] };
            var onBridge = Guest("paris", 171, "acme-db-01", "pve-02", "172.23.200.11") with { Nics = [new GuestNetwork { Key = "net0", Bridge = "v200" }] };
            var paris = Paris(onTag, onBridge) with
            {
                Vnets = [new NetworkVnet("vdmz", "dmz", 82, "vlanzone"), new NetworkVnet("v200", "acme", 200, "vlanzone"), new NetworkVnet("v1300", null, 1300, "vlanzone")],
                Subnets = [new NetworkVnetSubnet("vdmz", "172.21.82.0/24", "172.21.82.1")]
            };

            var networks = NetworkReport.VnetNetworks(paris).ToDictionary(n => n.Vnet.Name);

            Assert.Multiple(() =>
            {
                Assert.That(networks["vdmz"] is { Network: "172.21.82.0/24", Guessed: false, Gateway: "172.21.82.1", Guests: 0 }, Is.True, "sous-réseau SDN");
                Assert.That(networks["v200"] is { Network: "172.23.200.0/24", Guessed: true, Gateway: "172.23.200.254", Guests: 2 }, Is.True,
                    "sans sous-réseau : le /24 de ses VM, par le tag ou par le pont");
                Assert.That(networks["v1300"] is { Network: null, Guests: 0 }, Is.True, "ni sous-réseau ni VM : réseau inconnu");
            });
        }

        void Build_ShouldReadTheClusterFirewallRulesAndFlagSensitivePortsOpenToAll()
        {
            var report = Report([Paris(), Lyon(Accept("8006", "172.21.3.0/24", comment: "admin-paris", pos: 0), Accept(null, macro: "SSH", pos: 1),
                Accept("443", pos: 2))]);

            var api = report.Flows.Single(f => f.Origin.Contains("admin-paris", StringComparison.Ordinal));
            var ssh = report.Flows.Single(f => f.Origin.Contains("n° 1", StringComparison.Ordinal));
            var web = report.Flows.Single(f => f.Origin.Contains("n° 2", StringComparison.Ordinal));
            Assert.Multiple(() =>
            {
                Assert.That(api is { From: "Paris DC1", FromDatacenterId: "paris", ToDatacenterId: "lyon", Port: "8006/tcp", ToCheck: false }, Is.True);
                Assert.That(api.Purpose, Is.EqualTo("Interface et API Proxmox"));
                Assert.That(api.To, Is.EqualTo("pve-lyon-01, pve-lyon-02"));
                Assert.That(ssh is { From: "toutes", Port: "22/tcp", Purpose: "SSH", ToCheck: true }, Is.True);
                Assert.That(web.ToCheck, Is.False, "443 n'est pas un port sensible");
                Assert.That(report.Links.Any(l => l.Ports.Contains("8006/tcp")), Is.True, "lien Paris ⇄ Lyon déduit de la règle");
            });
        }

        void Build_ShouldPlaceDeclaredTunnelsBetweenDatacentersAndNameTheirEndpoints()
        {
            var tunnel = new NetworkTunnelRecordDto
            {
                Id = "t1", Name = "Paris ⇄ Lyon", EndpointA = "172.21.3.1", EndpointB = "pfsense-lyon", NetworksA = ["172.21.3.0/24"], NetworksB = ["10.30.0.0/24"]
            };

            var report = Report(tunnels: [tunnel]);

            var dto = report.Tunnels.Single();
            Assert.Multiple(() =>
            {
                Assert.That(dto is { DatacenterA: "paris", DatacenterB: "lyon" }, Is.True);
                Assert.That(dto.EndpointALabel, Is.EqualTo("fw-paris (172.21.3.1)"));
                Assert.That(dto.EndpointBLabel, Is.EqualTo("pfsense-lyon (VM 101)"));
                Assert.That(report.Links.Single(l => l.Tunnels.Count > 0).Tunnels, Is.EqualTo(new[] { "Paris ⇄ Lyon" }));
                Assert.That(report.Security.Tunnels, Is.EqualTo(1));
            });
        }

        void Build_WhenAVnetHasNoVm_ShouldStillListItsVlanAsEmpty()
        {
            var paris = Paris(Guest("paris", 110, "rp-paris", "pve-01", "172.21.82.10", 82)) with
            {
                Vnets = [new NetworkVnet("vdmz", "dmz", 82, "vlanzone"), new NetworkVnet("v1000", "client-001", 1000, "vlanzone")],
                Subnets = [new NetworkVnetSubnet("v1000", "10.30.0.0/24", "10.30.0.1")]
            };

            var vlans = Report([paris]).Vlans;

            Assert.Multiple(() =>
            {
                Assert.That(vlans.Count(v => v.Tag == 82), Is.EqualTo(1), "VNet avec des VM : un seul VLAN");
                Assert.That(vlans.Single(v => v.Tag == 1000) is { Name: "client-001", NameSource: "sdn", Guests.Count: 0, Network: "10.30.0.0/24", Gateway: "10.30.0.1" },
                    Is.True);
                Assert.That(vlans.Single(v => v.Tag == 1000).Color, Is.Not.EqualTo(vlans.Single(v => v.Tag == 82).Color), "deux VLAN, deux couleurs");
            });
        }

        void Build_WhenNodesLeaveByDifferentGatewaysOrNone_ShouldSaySo()
        {
            var lyon = Lyon() with
            {
                Nodes = [Node("pve-lyon-01", "10.30.0.11/24", "10.30.0.1"), Node("pve-lyon-02", "10.30.0.12/24", "10.30.0.2"), Node("pve-lyon-03", "10.30.0.13/24", null)]
            };

            var report = Report([lyon]);

            Assert.Multiple(() =>
            {
                Assert.That(report.Attention.Any(a => a.Text.Contains("10.30.0.1 et 10.30.0.2", StringComparison.Ordinal)), Is.True);
                Assert.That(report.Attention.Any(a => a.Text == "pve-lyon-03 n'a pas de passerelle par défaut."), Is.True);
                Assert.That(report.Hosts.Single(h => h.Name == "pve-lyon-03") is { Ip: "10.30.0.13", Network: "10.30.0.0/24", Gateway: null }, Is.True);
            });
        }

        void Build_WhenTheGatewayIsADeclaredDevice_ShouldNameItWithItsRole()
        {
            var report = Report();

            var gateway = report.Gateways.Single(g => g.Ip == "172.21.3.1");
            Assert.Multiple(() =>
            {
                Assert.That(gateway.Kind, Is.EqualTo(NetworkGatewayKind.Device));
                Assert.That(gateway.Name, Is.EqualTo("fw-paris"));
                Assert.That(gateway.Detail, Is.EqualTo("FortiGate 60F · pare-feu"));
                Assert.That(gateway.Hosts, Is.EquivalentTo(new[] { "pve-01", "pve-02", "pve-03", "pbs-paris" }));
                Assert.That(report.Hosts.Single(h => h.Name == "pbs-paris").GatewayKind, Is.EqualTo(NetworkGatewayKind.Device));
            });
        }

        void Build_WhenAPbsIsFarFromEveryDatacenter_ShouldPutItApart()
        {
            var report = NetworkReport.Build(new NetworkReportInput
            {
                Datacenters = [Lyon()],
                PbsServers = [Pbs("pbs9", "pbs-cloud", "192.168.50.4/24", "192.168.50.1")]
            });

            Assert.Multiple(() =>
            {
                Assert.That(report.Hosts.Single(h => h.Name == "pbs-cloud").DatacenterId, Is.Null);
                Assert.That(report.Sites[^1] is { Id: "", Name: "PBS sans datacenter" }, Is.True);
            });
        }

        void Build_WhenADatacenterOrAHostIsUnreadable_ShouldSayItWithoutFailing()
        {
            var metz = Metz() with { Nodes = [Metz().Nodes[0] with { Interfaces = [], Error = "403 Permission check failed" }] };
            var down = new NetworkDatacenterFacts { Id = "down", Name = "Bordeaux", Reachable = false, Error = "délai dépassé" };

            var report = Report([metz, down]);

            Assert.Multiple(() =>
            {
                Assert.That(report.Hosts.Single(h => h.Name == "metzh4") is { Ip: "10.40.8.14", Network: null, Error: "403 Permission check failed" }, Is.True);
                Assert.That(report.Attention.Any(a => a.Text.Contains("403", StringComparison.Ordinal)), Is.True);
                Assert.That(report.Attention.Single(a => a.DatacenterId == "down").Text, Is.EqualTo("Injoignable : délai dépassé"));
            });
        }

        void Build_OnTheClientsDatacenter_ShouldNameEachVlanAfterItsClient()
        {
            var metz = Metz() with
            {
                Guests = [Guest("metz", 5000, "acme-app-01", "metzh4", "10.40.201.10", 201), Guest("metz", 5001, "acme-db-01", "metzh5", "10.40.201.11", 201)]
            };

            var report = NetworkReport.Build(new NetworkReportInput
            {
                Datacenters = [metz], Clients = [new NetworkClientRef("metz", "acme", "ACME Industrie")], ClientPrefixLength = 3
            });

            Assert.That(report.Vlans.Single() is { Name: "ACME Industrie", NameSource: "client", Tag: 201 }, Is.True);
        }

        void Build_WhenGatewaysAreUnknown_ShouldListThemAndProposeToAddTheFirst()
        {
            var report = Report();

            var attention = report.Attention.Single(a => a.DatacenterId == "metz" && a.AddDeviceIp is not null);
            Assert.Multiple(() =>
            {
                Assert.That(attention.AddDeviceIp, Is.EqualTo("10.40.8.254"));
                Assert.That(attention.Text, Does.Contain("10.40.8.254 et 10.40.9.1"));
                Assert.That(report.Gateways.Where(g => g.Kind == NetworkGatewayKind.Unknown).Select(g => g.Ip), Is.EquivalentTo(new[] { "10.40.8.254", "10.40.9.1" }));
            });
        }

        void Build_WhenTheDatacenterFirewallIsOff_ShouldCountNoVmAsProtected()
        {
            var paris = Paris(Guest("paris", 110, "rp-paris", "pve-01", "172.21.82.10", 82, true, Accept("80"))) with { FirewallEnabled = false };

            var report = Report([paris]);

            Assert.Multiple(() =>
            {
                Assert.That(report.Vlans.Single(v => v.Tag == 82).Firewall, Is.EqualTo("pare-feu PVE inactif"));
                Assert.That(report.Security.GuestsWithFirewall, Is.Zero);
                Assert.That(report.Security.FirewallOff, Is.EqualTo(new[] { "Paris DC1" }));
            });
        }

        void ClientOf_ShouldNameTheZoneAfterTheClientOfTheFirstLetters(string[] names, string? expected)
        {
            NetworkClientRef[] clients = [new("metz", "acme", "ACME Industrie"), new("metz", "b-02", "Boréal")];

            Assert.Multiple(() =>
            {
                Assert.That(NetworkReport.ClientOf(names, clients, 3), Is.EqualTo(expected));
                Assert.That(NetworkReport.ClientOf(names, clients, 0), Is.Null, "0 : désactivé");
                Assert.That(NetworkReport.ClientOf(names, [], 3), Is.Null, "pas de client sur ce datacenter");
            });
        }

        void Build_WhenAGatewayIsANode_ShouldSayItIsTheNode()
        {
            var lyon = Lyon() with { Nodes = [Node("pve-lyon-01", "10.30.0.11/24", "10.30.0.12"), Node("pve-lyon-02", "10.30.0.12/24", "10.30.0.1")] };

            var report = Report([lyon]);

            Assert.That(report.Gateways.Single(g => g.Ip == "10.30.0.12") is { Kind: NetworkGatewayKind.Node, Name: "pve-lyon-02" }, Is.True);
        }

        void Build_WhenAVmOpensASensitivePortToAll_ShouldListItToCheck()
        {
            var report = Report([Paris(Guest("paris", 140, "bastion", "pve-01", "172.21.64.5", 640, true, Accept("22"), Accept("3306")))]);

            var flow = report.Flows.Single(f => f.Origin.Contains("VM 140", StringComparison.Ordinal));
            Assert.That(flow is { From: "toutes", To: "bastion 172.21.64.5", Port: "22/tcp", ToCheck: true }, Is.True, "3306 n'est pas sensible : pas de ligne");
        }

        void Build_WhenAnAddressIsBothAVmAndADevice_ShouldSayItIsTheVm()
        {
            var report = Report(devices: [_FwParis, _FwParis with { Id = "dev-2", Name = "pfsense", Ip = "10.30.0.1" }]);

            Assert.That(report.Gateways.Single(g => g.Ip == "10.30.0.1").Kind, Is.EqualTo(NetworkGatewayKind.Vm), "ordre : VM, nœud, PBS, appareil");
        }

        void Ports_ShouldReadTheDportOrTheMacro(string? dport, string? macro, string expected)
        {
            var ports = NetworkReport.Ports(new NetworkFirewallRule { Dport = dport, Proto = dport is null ? null : "tcp", Macro = macro });

            Assert.That($"{ports!.Text}/{ports.Proto}", Is.EqualTo(expected));
        }

        void Ports_WhenTheRuleNamesNoPort_ShouldMeanAllPorts() =>
            Assert.That(NetworkReport.Ports(new NetworkFirewallRule { Macro = "Ping" }), Is.Null);
    }
}
