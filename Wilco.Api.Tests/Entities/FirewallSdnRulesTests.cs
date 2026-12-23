using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Entities;

/// <summary>Firewall and SDN: node (locked rules), log, groups, IPAM of a VNet, options of a zone.</summary>
[TestFixture]
public sealed class FirewallSdnRulesTests
{
    private const string WilcoIp = "10.9.0.12";

    private static FirewallState Cluster(bool enabled, string policyIn, params FirewallRuleDto[] rules) =>
        new(enabled, policyIn, rules.Select((r, i) => r with { Pos = i }).ToList(), [], [], new Dictionary<string, IReadOnlyList<FirewallRuleDto>>());

    private static FirewallRuleDto Rule(string action, string? source, string? dport, int pos = 0, bool enabled = true) =>
        new() { Pos = pos, Type = "in", Action = action, Enabled = enabled, Source = source, Proto = dport is null ? null : "tcp", Dport = dport };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("LogParse_WhenProxmoxSaysNoContent_ShouldGiveNoLine", LogParse_WhenProxmoxSaysNoContent_ShouldGiveNoLine),
            ("ProtectedRules_WhenANodeRuleAloneLetsWilcoIn_ShouldLockItEvenFirewallOff", ProtectedRules_WhenANodeRuleAloneLetsWilcoIn_ShouldLockItEvenFirewallOff),
            ("ProtectedRules_WhenTheDatacenterAlreadyLetsWilcoIn_ShouldLockNothing", ProtectedRules_WhenTheDatacenterAlreadyLetsWilcoIn_ShouldLockNothing),
            ("NodeState_ShouldEvaluateNodeRulesBeforeDatacenterRules", NodeState_ShouldEvaluateNodeRulesBeforeDatacenterRules),
            ("Lockout_WhenANodeDropRuleOn8006IsAddedFirst_ShouldRefuseWithTheReason", Lockout_WhenANodeDropRuleOn8006IsAddedFirst_ShouldRefuseWithTheReason),
            ("GroupUsers_ShouldListOnlyRulesCitingTheGroup", GroupUsers_ShouldListOnlyRulesCitingTheGroup),
            ("LogParser_WhenALineIsAPolicyDrop_ShouldSplitTimeActionAndEndpoints", LogParser_WhenALineIsAPolicyDrop_ShouldSplitTimeActionAndEndpoints),
            ("LogParser_WhenALineIsUnreadable_ShouldKeepOnlyTheRawText", LogParser_WhenALineIsUnreadable_ShouldKeepOnlyTheRawText),
            ("FirstFree_ShouldSkipNetworkGatewayAndTakenAddresses", FirstFree_ShouldSkipNetworkGatewayAndTakenAddresses),
            ("ReserveError_WhenOutsideTheSubnetOrTakenOrBadMac_ShouldRefuse", ReserveError_WhenOutsideTheSubnetOrTakenOrBadMac_ShouldRefuse),
            ("ReleaseError_WhenAVmAddressOrAGateway_ShouldRefuse", ReleaseError_WhenAVmAddressOrAGateway_ShouldRefuse),
            ("IpamStatus_ShouldKeepTheVnetOnlyAndMarkGateways", IpamStatus_ShouldKeepTheVnetOnlyAndMarkGateways),
            ("IpamStatus_WhenAnEntryHasNoVnet_ShouldKeepItByItsSubnet", IpamStatus_WhenAnEntryHasNoVnet_ShouldKeepItByItsSubnet),
            ("ReleaseError_WhenTheZoneIsUnlisted_ShouldAllowATypedAddressButNeverTheGateway", ReleaseError_WhenTheZoneIsUnlisted_ShouldAllowATypedAddressButNeverTheGateway),
            ("ZoneOptionsError_WhenIpamOrDnsUnknownOrDnsZoneMissing_ShouldRefuse", ZoneOptionsError_WhenIpamOrDnsUnknownOrDnsZoneMissing_ShouldRefuse),
            ("ZoneForm_WhenEditingDns_ShouldWriteOrDeleteOnlyWhatWasGiven", ZoneForm_WhenEditingDns_ShouldWriteOrDeleteOnlyWhatWasGiven),
            ("Validators_WhenLogLevelGroupNameOrForwardPolicyAreWrong_ShouldRefuse", Validators_WhenLogLevelGroupNameOrForwardPolicyAreWrong_ShouldRefuse));

        // "no content" (empty Proxmox log) was shown raw, in English, in the page.
        void LogParse_WhenProxmoxSaysNoContent_ShouldGiveNoLine() =>
            Assert.That(FirewallLogParser.Parse([(1, "no content")]), Is.Empty);
    }

    private static void ProtectedRules_WhenANodeRuleAloneLetsWilcoIn_ShouldLockItEvenFirewallOff()
    {
        var cluster = Cluster(false, "DROP");
        IReadOnlyList<FirewallRuleDto> node = [Rule("ACCEPT", WilcoIp, "8006,22", 0), Rule("ACCEPT", "10.9.0.0/24", "5900", 1)];
        Assert.That(ClusterFirewallRules.ProtectedRules(cluster, node, WilcoIp), Is.EqualTo(new[] { 0 }));
    }

    private static void ProtectedRules_WhenTheDatacenterAlreadyLetsWilcoIn_ShouldLockNothing()
    {
        var cluster = Cluster(true, "DROP", Rule("ACCEPT", "10.9.0.0/24", "8006,22"));
        IReadOnlyList<FirewallRuleDto> node = [Rule("ACCEPT", WilcoIp, "8006,22", 0)];
        Assert.That(ClusterFirewallRules.ProtectedRules(cluster, node, WilcoIp), Is.Empty);
    }

    private static void NodeState_ShouldEvaluateNodeRulesBeforeDatacenterRules()
    {
        var cluster = Cluster(true, "ACCEPT", Rule("ACCEPT", null, "8006"));
        var state = ClusterFirewallRules.NodeState(cluster, true, [Rule("DROP", null, "8006")]);
        Assert.Multiple(() =>
        {
            Assert.That(ClusterFirewallRules.Access(state, WilcoIp).Gui, Is.False);
            Assert.That(ClusterFirewallRules.NodeState(cluster, false, []).Enabled, Is.False);
        });
    }

    private static void Lockout_WhenANodeDropRuleOn8006IsAddedFirst_ShouldRefuseWithTheReason()
    {
        var cluster = Cluster(true, "DROP", Rule("ACCEPT", WilcoIp, "8006,22"));
        var before = ClusterFirewallRules.NodeState(cluster, true, []);
        var after = ClusterFirewallRules.NodeState(cluster, true, [Rule("DROP", null, "8006")]);
        Assert.That(ClusterFirewallRules.Lockout(before, after, WilcoIp), Does.Contain(WilcoIp));
    }

    private static void GroupUsers_ShouldListOnlyRulesCitingTheGroup()
    {
        IReadOnlyList<FirewallRuleDto> rules =
        [
            new() { Pos = 0, Type = "group", Action = "web" }, Rule("ACCEPT", null, "22", 1), new() { Pos = 2, Type = "group", Action = "web-public" },
            new() { Pos = 3, Type = "group", Action = "web" }
        ];
        Assert.That(ClusterFirewallRules.GroupUsers(rules, "web"), Is.EqualTo(new[] { 0, 3 }));
    }

    private static void LogParser_WhenALineIsAPolicyDrop_ShouldSplitTimeActionAndEndpoints()
    {
        var line = FirewallLogParser.Line(3,
            "105 6 tap105i0-IN 11/Nov/2026:09:14:02 +0100 policy DROP: IN=fwbr105i0 OUT=fwbr105i0 SRC=198.51.100.7 DST=10.9.0.105 LEN=60 PROTO=TCP SPT=51320 DPT=3389 SYN");
        Assert.Multiple(() =>
        {
            Assert.That(line.Time, Is.EqualTo("11/11 09:14:02"));
            Assert.That(line.Action, Is.EqualTo("DROP"));
            Assert.That(line.From, Is.EqualTo("198.51.100.7:51320"));
            Assert.That(line.To, Is.EqualTo("10.9.0.105:3389"));
            Assert.That(line.Proto, Is.EqualTo("TCP"));
        });
        var ordered = FirewallLogParser.Parse([(1, "a"), (2, "b")]);
        Assert.That(ordered.Select(l => l.N), Is.EqualTo(new[] { 2, 1 }));
    }

    private static void LogParser_WhenALineIsUnreadable_ShouldKeepOnlyTheRawText()
    {
        var line = FirewallLogParser.Line(1, "0 5 - 11/Nov/2026:09:12:00 +0100 starting pvefw logger");
        Assert.Multiple(() =>
        {
            Assert.That(line.Action, Is.Null);
            Assert.That(line.Raw, Does.Contain("starting pvefw logger"));
        });
    }

    private static SdnSubnetDto Subnet(string cidr = "10.20.0.0/24", string? gateway = "10.20.0.1") => new() { Id = "z-10.20.0.0-24", Vnet = "vnet-lab", Cidr = cidr, Gateway = gateway };

    private static void FirstFree_ShouldSkipNetworkGatewayAndTakenAddresses()
    {
        Assert.Multiple(() =>
        {
            Assert.That(SdnIpamRules.FirstFree([Subnet()], [new SdnIpDto { Ip = "10.20.0.2" }]), Is.EqualTo("10.20.0.3"));
            Assert.That(SdnIpamRules.FirstFree([Subnet("10.20.0.0/30", "10.20.0.1")], [new SdnIpDto { Ip = "10.20.0.2" }]), Is.Null);
            Assert.That(SdnIpamRules.FirstFree([Subnet("fd00::/64", null)], []), Is.Null);
        });
    }

    private static void ReserveError_WhenOutsideTheSubnetOrTakenOrBadMac_ShouldRefuse()
    {
        IReadOnlyList<SdnIpDto> taken = [new() { Ip = "10.20.0.21", VmId = 101 }];
        Assert.Multiple(() =>
        {
            Assert.That(SdnIpamRules.ReserveError(new SdnIpRequest { Ip = "10.21.0.5" }, [Subnet()], taken), Is.EqualTo(Messages.Validation_SdnIp));
            Assert.That(SdnIpamRules.ReserveError(new SdnIpRequest { Ip = "10.20.0.255" }, [Subnet()], taken), Is.EqualTo(Messages.Validation_SdnIp));
            Assert.That(SdnIpamRules.ReserveError(new SdnIpRequest { Ip = "10.20.0.21" }, [Subnet()], taken), Does.Contain("10.20.0.21"));
            Assert.That(SdnIpamRules.ReserveError(new SdnIpRequest { Ip = "10.20.0.30", Mac = "zz" }, [Subnet()], taken), Is.EqualTo(Messages.Validation_SdnMac));
            Assert.That(SdnIpamRules.ReserveError(new SdnIpRequest { Ip = "10.20.0.30", Mac = "BC:24:11:3A:5C:01" }, [Subnet()], taken), Is.Null);
        });
    }

    private static void ReleaseError_WhenAVmAddressOrAGateway_ShouldRefuse()
    {
        IReadOnlyList<SdnIpDto> taken = [new() { Ip = "10.20.0.1", Gateway = true }, new() { Ip = "10.20.0.21", VmId = 101 }, new() { Ip = "10.20.0.30" }];
        Assert.Multiple(() =>
        {
            Assert.That(SdnIpamRules.ReleaseError("10.20.0.30", taken), Is.Null);
            Assert.That(SdnIpamRules.ReleaseError("10.20.0.1", taken), Does.Contain("10.20.0.1"));
            Assert.That(SdnIpamRules.ReleaseError("10.20.0.21", taken), Does.Contain("10.20.0.21"));
            Assert.That(SdnIpamRules.ReleaseError("10.20.0.99", taken), Does.Contain("10.20.0.99"));
        });
    }

    private static void IpamStatus_ShouldKeepTheVnetOnlyAndMarkGateways()
    {
        using var json = JsonDocument.Parse("""
            [{"vnet":"vnet-lab","ip":"10.20.0.21","mac":"BC:24:11:3A:5C:01","hostname":"app-demo1","vmid":101,"subnet":"10.20.0.0/24"},
             {"vnet":"vnet-lab","ip":"10.20.0.1","gateway":1,"subnet":"10.20.0.0/24"},
             {"vnet":"other","ip":"10.30.0.1","gateway":1}]
            """);
        var ips = SdnParsers.IpamStatus(json.RootElement, "vnet-lab");
        Assert.Multiple(() =>
        {
            Assert.That(ips.Select(i => i.Ip), Is.EqualTo(new[] { "10.20.0.1", "10.20.0.21" }));
            Assert.That(ips[0].Gateway && !ips[0].Releasable, Is.True);
            Assert.That(ips[1].VmId, Is.EqualTo(101));
        });
    }

    // Real shape of GET cluster/sdn/ipams/pve/status (PVE 8.1+, one entry per address, zones with DHCP only).
    private static void IpamStatus_WhenAnEntryHasNoVnet_ShouldKeepItByItsSubnet()
    {
        using var json = JsonDocument.Parse("""
            [{"zone":"zonevlan","vnet":"vnet140","subnet":"10.0.140.0/24","ip":"10.0.140.254","gateway":1},
             {"zone":"zonevlan","subnet":"10.0.140.0/24","ip":"10.0.140.1","mac":"BC:24:11:00:00:01"},
             {"zone":"zonevlan","subnet":"10.0.141.0/24","ip":"10.0.141.7","mac":"BC:24:11:00:00:02"}]
            """.ReplaceLineEndings("\n"));
        var ips = SdnParsers.IpamStatus(json.RootElement, "vnet140", ["10.0.140.0/24"]);
        Assert.Multiple(() =>
        {
            Assert.That(ips.Select(i => i.Ip), Is.EqualTo(new[] { "10.0.140.1", "10.0.140.254" }));
            Assert.That(ips[0] is { Mac: "BC:24:11:00:00:01", VmId: null, Releasable: true }, Is.True);
            Assert.That(SdnParsers.IpamStatus(json.RootElement, "vnet140").Select(i => i.Ip), Is.EqualTo(new[] { "10.0.140.254" }));
        });
    }

    private static void ReleaseError_WhenTheZoneIsUnlisted_ShouldAllowATypedAddressButNeverTheGateway()
    {
        IReadOnlyList<SdnSubnetDto> vnet140 = [new() { Vnet = "vnet140", Cidr = "10.0.140.0/24", Gateway = "10.0.140.254" }];
        Assert.Multiple(() =>
        {
            Assert.That(SdnIpamRules.ReleaseError(new SdnIpRequest { Ip = "10.0.140.1", Mac = "BC:24:11:00:00:01" }, vnet140, [], unlisted: true), Is.Null);
            Assert.That(SdnIpamRules.ReleaseError(new SdnIpRequest { Ip = "10.0.140.254" }, vnet140, [], unlisted: true), Does.Contain("10.0.140.254"));
            Assert.That(SdnIpamRules.ReleaseError(new SdnIpRequest { Ip = "10.0.141.1" }, vnet140, [], unlisted: true), Is.EqualTo(Messages.Validation_SdnIp));
            Assert.That(SdnIpamRules.ReleaseError(new SdnIpRequest { Ip = "10.0.140.1", Mac = "zz" }, vnet140, [], unlisted: true), Is.EqualTo(Messages.Validation_SdnMac));
            Assert.That(SdnIpamRules.ReleaseError(new SdnIpRequest { Ip = "10.0.140.1" }, vnet140, [], unlisted: false), Does.Contain("10.0.140.1"));
        });
    }

    private static void ZoneOptionsError_WhenIpamOrDnsUnknownOrDnsZoneMissing_ShouldRefuse()
    {
        var page = new SdnPageDto { Datacenter = new DatacenterRef("dc", "DC", DatacenterProtection.Test), Ipams = ["pve"], DnsServers = ["powerdns1"] };
        Assert.Multiple(() =>
        {
            Assert.That(SdnRules.ZoneOptionsError(page, new SdnZoneRequest { Ipam = "netbox" }), Does.Contain("netbox"));
            Assert.That(SdnRules.ZoneOptionsError(page, new SdnZoneRequest { Dns = "pdns9", DnsZone = "lab.local" }), Does.Contain("pdns9"));
            Assert.That(SdnRules.ZoneOptionsError(page, new SdnZoneRequest { Dns = "powerdns1" }), Is.EqualTo(Messages.Sdn_DnsZoneMissing));
            Assert.That(SdnRules.ZoneOptionsError(page, new SdnZoneRequest { Ipam = "pve", Dns = "powerdns1", DnsZone = "lab.local" }), Is.Null);
        });
    }

    private static void ZoneForm_WhenEditingDns_ShouldWriteOrDeleteOnlyWhatWasGiven()
    {
        var create = SdnParsers.ZoneForm(new SdnZoneRequest { Name = "z1", Type = "simple" }, true, "simple");
        var edit = SdnParsers.ZoneForm(new SdnZoneRequest { Name = "z1", Dns = "", DnsZone = "", Ipam = null }, false, "simple");
        Assert.Multiple(() =>
        {
            Assert.That(create.Single(kv => kv.Key == "ipam").Value, Is.EqualTo("pve"));
            Assert.That(edit.Any(kv => kv.Key == "ipam"), Is.False);
            Assert.That(edit.Single(kv => kv.Key == "delete").Value, Does.Contain("dns").And.Contain("dnszone").And.Not.Contain("reversedns"));
        });
    }

    private static void Validators_WhenLogLevelGroupNameOrForwardPolicyAreWrong_ShouldRefuse()
    {
        Assert.Multiple(() =>
        {
            Assert.That(FirewallValidator.NodeOptions(new NodeFirewallOptionsRequest { LogLevelIn = "loud" }), Is.EqualTo(Messages.Validation_FirewallLogLevel));
            Assert.That(FirewallValidator.Group(new FirewallGroupRequest { Name = "a-very-long-group-name-x" }), Is.EqualTo(Messages.Validation_FirewallGroupName));
            Assert.That(FirewallValidator.Group(new FirewallGroupRequest { Name = "web-public" }), Is.Null);
            Assert.That(FirewallValidator.VnetOptions(new VnetFirewallOptionsRequest { PolicyForward = "REJECT" }), Is.EqualTo(Messages.Validation_FirewallForwardPolicy));
            Assert.That(FirewallValidator.Rule(new FirewallRuleRequest { Type = "forward", Action = "DROP", Proto = "tcp", Dport = "3389" }), Is.Null);
        });
    }
}
