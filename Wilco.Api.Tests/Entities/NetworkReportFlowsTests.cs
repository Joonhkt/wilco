using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Network report: ports of the rules (PVE macros, expanded security groups) and guessed network of a zone for a VM with two cards.</summary>
[TestFixture]
public sealed class NetworkReportFlowsTests
{
    private static NetworkHostFacts Node(string name, string cidr, string gateway) => new()
    {
        Name = name, Kind = NetworkHostKind.Node, ManagementIp = cidr.Split('/')[0],
        Interfaces = [new NodeInterfaceDto { Name = "vmbr0", Type = "bridge", Active = true, Cidr = cidr, Gateway = gateway }]
    };

    private static NetworkFirewallRule Rule(string? dport = null, string? macro = null, string action = "ACCEPT", string type = "in", int pos = 0, string? comment = null) => new()
    {
        Type = type, Action = action, Enabled = true, Dport = dport, Proto = dport is null ? null : "tcp", Macro = macro, Pos = pos, Comment = comment
    };

    private static NetworkReportDto Report(NetworkDatacenterFacts dc, params int[] sensitive) =>
        NetworkReport.Build(new NetworkReportInput { Datacenters = [dc], SensitivePorts = sensitive });

    private static NetworkDatacenterFacts Dc(IReadOnlyList<NetworkFirewallRule>? cluster = null, IReadOnlyList<NetworkGuestFacts>? guests = null,
        IReadOnlyDictionary<string, IReadOnlyList<NetworkFirewallRule>>? groups = null) => new()
    {
        Id = "dc", Name = "Site", FirewallEnabled = true, Nodes = [Node("pve-01", "10.0.0.11/24", "10.0.0.1")],
        ClusterRules = cluster ?? [], Guests = guests ?? [], FirewallGroups = groups ?? new Dictionary<string, IReadOnlyList<NetworkFirewallRule>>()
    };

    private static NetworkGuestFacts Guest(int vmId, string name, int? tag, string ip, params NetworkFirewallRule[] rules) => new()
    {
        DatacenterId = "dc", VmId = vmId, Name = name, Node = "pve-01", Running = true, Ips = [ip], FirewallEnabled = true, Rules = rules,
        Nics = [new GuestNetwork { Key = "net0", Bridge = "vmbr0", VlanTag = tag, Firewall = true }]
    };

    [Test]
    public void Ports_WhenMacroNotInLocalTable_ShouldUsePveMacroPorts()
    {
        var report = Report(Dc([Rule(macro: "Ceph", pos: 0), Rule(macro: "Mail", pos: 1), Rule(macro: "Ping", pos: 2)]));
        var ports = report.Flows.Where(f => f.Origin.Contains("Site", StringComparison.Ordinal) && !f.Port.Contains("udp", StringComparison.Ordinal)).Select(f => f.Port).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(ports, Has.Some.Contain("6789").And.Contain("tcp"), "Ceph : ses ports TCP");
            Assert.That(ports, Has.Some.Contain("587"), "Mail : 25, 465, 587");
            Assert.That(ports, Has.Some.EqualTo("Ping"), "macro sans port TCP : son nom");
            Assert.That(ports, Has.None.EqualTo("tous").And.None.EqualTo("all"), "jamais « tous » pour une macro connue");
        });
    }

    [Test]
    public void Flows_WhenRuleIsSecurityGroup_ShouldExpandGroupRules()
    {
        var groups = new Dictionary<string, IReadOnlyList<NetworkFirewallRule>> { ["web"] = [Rule("80", pos: 0), Rule("443", pos: 1)] };
        var group = Rule(action: "web", type: "group", pos: 0);
        var report = Report(Dc(guests: [Guest(101, "front", null, "10.0.0.50", group)], groups: groups), 80);

        var zone = report.Vlans.Single();
        Assert.Multiple(() =>
        {
            Assert.That(report.Flows.Where(f => f.ToVmId == 101).Select(f => f.Port), Is.EqualTo(new[] { "80/tcp" }), "port sensible ouvert à tous par un groupe : signalé");
            Assert.That(report.Flows.Single(f => f.ToVmId == 101).ToCheck, Is.True);
            Assert.That(zone.Firewall, Does.Contain("80").And.Contain("443"), "synthèse de la zone : les ports du groupe");
        });
    }

    [Test]
    public void Flows_WhenGroupRuleIsDisabledOrUnknown_ShouldNotExpand()
    {
        var groups = new Dictionary<string, IReadOnlyList<NetworkFirewallRule>> { ["web"] = [Rule("80")] };
        var off = Rule(action: "web", type: "group") with { Enabled = false };
        var unknown = Rule(action: "absent", type: "group", pos: 1);
        var report = Report(Dc(guests: [Guest(101, "front", null, "10.0.0.50", off, unknown)], groups: groups), 80);

        Assert.That(report.Flows.Where(f => f.ToVmId == 101), Is.Empty);
    }

    [Test]
    public void ZoneNetwork_WhenGuestsAreDualHomed_ShouldUseNicOfZone()
    {
        var lxc = new NetworkGuestFacts
        {
            DatacenterId = "dc", VmId = 201, Name = "ct", Node = "pve-01", Running = true, Ips = ["10.0.10.5", "10.0.20.5"], FirewallEnabled = false,
            Nics =
            [
                new GuestNetwork { Key = "net0", Bridge = "vmbr0", VlanTag = 10, Ip = "10.0.10.5/24" },
                new GuestNetwork { Key = "net1", Bridge = "vmbr0", VlanTag = 20, Ip = "10.0.20.5/24" }
            ]
        };
        var report = Report(Dc(guests: [lxc]));

        Assert.That(report.Vlans.Single(v => v.Tag == 20).Network, Is.EqualTo("10.0.20.0/24"), "la zone 20 prend l'adresse de la carte de la zone");
        Assert.That(report.Vlans.Single(v => v.Tag == 10).Network, Is.EqualTo("10.0.10.0/24"));
    }

    [Test]
    public void ZoneNetwork_WhenDualHomedGuestHasNoAddressPerNic_ShouldNotGuessFromTheOtherCard()
    {
        var vm = new NetworkGuestFacts
        {
            DatacenterId = "dc", VmId = 202, Name = "vm", Node = "pve-01", Running = true, Ips = ["10.0.10.5", "10.0.20.5"], FirewallEnabled = false,
            Nics =
            [
                new GuestNetwork { Key = "net0", Bridge = "vmbr0", VlanTag = 10 },
                new GuestNetwork { Key = "net1", Bridge = "vmbr0", VlanTag = 20 }
            ]
        };
        var report = Report(Dc(guests: [vm]));

        Assert.That(report.Vlans.Single(v => v.Tag == 20).Network, Is.Null, "deux cartes sans adresse par carte : rien de deviné plutôt que le réseau de l'autre carte");
    }
}
