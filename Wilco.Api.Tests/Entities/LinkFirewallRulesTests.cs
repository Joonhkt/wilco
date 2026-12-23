using Entities.Models;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Verdict of the Proxmox firewall on a link: PVE::Firewall order (datacenter off, network card without firewall, VM off,
///     rules in order then policy), macros, lists and aliases (VM then datacenter), groups, output of the source, Internet.
/// </summary>
[TestFixture]
public sealed class LinkFirewallRulesTests
{
    private const string Traefik = "172.21.0.41";
    private const string Forgejo = "172.21.0.54";
    private const string Nextcloud = "172.21.0.55";
    private const string Redis = "172.21.0.61";

    private static NetworkFirewallRule In(int pos, string? source = null, string? macro = null, string? dport = null, string action = "ACCEPT",
        bool enabled = true, string? dest = null, string type = "in", string? sport = null, string? iface = null) =>
        new()
        {
            Pos = pos, Type = type, Action = action, Enabled = enabled, Source = source, Dest = dest, Macro = macro, Dport = dport,
            Proto = dport is null ? null : "tcp", Sport = sport, Iface = iface
        };

    private static NetworkDatacenterFacts Dc(bool? enabled = true, Dictionary<string, IReadOnlyList<NetworkFirewallRule>>? groups = null,
        IReadOnlyList<FirewallAliasDto>? aliases = null) =>
        new()
        {
            Id = "paris", Name = "Paris", FirewallEnabled = enabled,
            FirewallIpSets =
            [
                new FirewallIpSetDto { Name = "proxy", Entries = [new FirewallIpSetEntryDto { Cidr = Traefik }] },
                new FirewallIpSetDto
                {
                    Name = "apps",
                    Entries = [new FirewallIpSetEntryDto { Cidr = "172.21.0.0/24" }, new FirewallIpSetEntryDto { Cidr = Traefik, NoMatch = true }]
                }
            ],
            FirewallAliases = aliases ?? [new FirewallAliasDto { Name = "nextcloud", Cidr = Nextcloud }],
            FirewallGroups = groups ?? new Dictionary<string, IReadOnlyList<NetworkFirewallRule>>()
        };

    private static NetworkGuestFacts Vm(string name, IReadOnlyList<NetworkFirewallRule> rules, bool? enabled = true, bool nicFirewall = true,
        string? policyIn = null, string? policyOut = null, IReadOnlyList<FirewallIpSetDto>? ipsets = null) =>
        new()
        {
            DatacenterId = "paris", VmId = 100, Name = name, FirewallEnabled = enabled, PolicyIn = policyIn, PolicyOut = policyOut, Rules = rules,
            Nics = [new GuestNetwork { Key = "net0", Firewall = nicFirewall }], FirewallIpSets = ipsets ?? []
        };

    private static LinkFirewallDto Judge(NetworkGuestFacts target, string? from, int port, NetworkDatacenterFacts? dc = null) =>
        LinkFirewallRules.Evaluate(null, new LinkSide(dc ?? Dc(), target), from, Forgejo, port)!;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Evaluate_WhenSecondRuleOpensPortToProxySet_ShouldAllowByThatRuleAndListFirstAsOtherPort", Evaluate_WhenSecondRuleOpensPortToProxySet_ShouldAllowByThatRuleAndListFirstAsOtherPort),
            ("Evaluate_WhenNoRuleMatchesSource_ShouldBlockByInputPolicy", Evaluate_WhenNoRuleMatchesSource_ShouldBlockByInputPolicy),
            ("Evaluate_WhenGuestIpSetHasSameName_ShouldPreferItUnlessDcScope", Evaluate_WhenGuestIpSetHasSameName_ShouldPreferItUnlessDcScope),
            ("Evaluate_WhenSecurityGroup_ShouldExpandItAtItsPosition", Evaluate_WhenSecurityGroup_ShouldExpandItAtItsPosition),
            ("Evaluate_WhenSourceOutputBlocks_ShouldBlockBySourceEvenIfTargetAllows", Evaluate_WhenSourceOutputBlocks_ShouldBlockBySourceEvenIfTargetAllows),
            ("Evaluate_WhenRuleDisabledOrLimitedToSourcePort_ShouldSkipIt", Evaluate_WhenRuleDisabledOrLimitedToSourcePort_ShouldSkipIt),
            ("Evaluate_WhenIpSetExcludesAddress_ShouldNotCoverIt", Evaluate_WhenIpSetExcludesAddress_ShouldNotCoverIt),
            ("PortCovers_WhenUdpOrUnknownMacro_ShouldNotCoverOrBeUnreadable", PortCovers_WhenUdpOrUnknownMacro_ShouldNotCoverOrBeUnreadable),
            ("Evaluate_WhenDatacenterOrGuestFirewallUnread_ShouldBeUnknown", Evaluate_WhenDatacenterOrGuestFirewallUnread_ShouldBeUnknown),
            ("Evaluate_WhenFirewallNotApplied_ShouldSayNoRuleAndWhy (false, true, true, LinkVerdictReason.DatacenterOff)", () => Evaluate_WhenFirewallNotApplied_ShouldSayNoRuleAndWhy(false, true, true, LinkVerdictReason.DatacenterOff)),
            ("Evaluate_WhenFirewallNotApplied_ShouldSayNoRuleAndWhy (true, false, true, LinkVerdictReason.NicOff)", () => Evaluate_WhenFirewallNotApplied_ShouldSayNoRuleAndWhy(true, false, true, LinkVerdictReason.NicOff)),
            ("Evaluate_WhenFirewallNotApplied_ShouldSayNoRuleAndWhy (true, true, false, LinkVerdictReason.GuestOff)", () => Evaluate_WhenFirewallNotApplied_ShouldSayNoRuleAndWhy(true, true, false, LinkVerdictReason.GuestOff)),
            ("Evaluate_WhenSourceOutputAllowsAndTargetIsVm_ShouldJudgeTargetInput", Evaluate_WhenSourceOutputAllowsAndTargetIsVm_ShouldJudgeTargetInput),
            ("Evaluate_WhenEarlierDropMatches_ShouldBlockEvenIfLaterRuleAccepts", Evaluate_WhenEarlierDropMatches_ShouldBlockEvenIfLaterRuleAccepts),
            ("Evaluate_WhenSourceSetUnknown_ShouldStopAsUnknown", Evaluate_WhenSourceSetUnknown_ShouldStopAsUnknown),
            ("Evaluate_WhenFromInternet_ShouldOnlyMatchRulesWithoutSource", Evaluate_WhenFromInternet_ShouldOnlyMatchRulesWithoutSource),
            ("Evaluate_WhenTargetOutsideProxmox_ShouldJudgeSourceOutputOnly", Evaluate_WhenTargetOutsideProxmox_ShouldJudgeSourceOutputOnly),
            ("Evaluate_WhenAliasAsSource_ShouldResolveIt", Evaluate_WhenAliasAsSource_ShouldResolveIt),
            ("Evaluate_WhenRuleLimitedToOtherCard_ShouldSkipIt", Evaluate_WhenRuleLimitedToOtherCard_ShouldSkipIt),
            ("""PortCovers_WhenMacro_ShouldUseProxmoxTable ("Web", 443, true)""", () => PortCovers_WhenMacro_ShouldUseProxmoxTable("Web", 443, true)),
            ("""PortCovers_WhenMacro_ShouldUseProxmoxTable ("Web", 80, true)""", () => PortCovers_WhenMacro_ShouldUseProxmoxTable("Web", 80, true)),
            ("""PortCovers_WhenMacro_ShouldUseProxmoxTable ("HTTPS", 80, false)""", () => PortCovers_WhenMacro_ShouldUseProxmoxTable("HTTPS", 80, false)),
            ("""PortCovers_WhenMacro_ShouldUseProxmoxTable ("Ceph", 6850, true)""", () => PortCovers_WhenMacro_ShouldUseProxmoxTable("Ceph", 6850, true)),
            ("""PortCovers_WhenMacro_ShouldUseProxmoxTable ("Ping", 443, false)""", () => PortCovers_WhenMacro_ShouldUseProxmoxTable("Ping", 443, false)),
            ("""PortCovers_WhenMacro_ShouldUseProxmoxTable ("Mail", 587, true)""", () => PortCovers_WhenMacro_ShouldUseProxmoxTable("Mail", 587, true)),
            ("""PortCovers_WhenDport_ShouldReadListsRangesAndServiceNames ("80,443", 443, true)""", () => PortCovers_WhenDport_ShouldReadListsRangesAndServiceNames("80,443", 443, true)),
            ("""PortCovers_WhenDport_ShouldReadListsRangesAndServiceNames ("8000:8100", 8080, true)""", () => PortCovers_WhenDport_ShouldReadListsRangesAndServiceNames("8000:8100", 8080, true)),
            ("""PortCovers_WhenDport_ShouldReadListsRangesAndServiceNames ("ssh", 22, true)""", () => PortCovers_WhenDport_ShouldReadListsRangesAndServiceNames("ssh", 22, true)),
            ("""PortCovers_WhenDport_ShouldReadListsRangesAndServiceNames ("3000", 3001, false)""", () => PortCovers_WhenDport_ShouldReadListsRangesAndServiceNames("3000", 3001, false)),
            ("""PortCovers_WhenDport_ShouldReadListsRangesAndServiceNames ("nimporte", 80, null)""", () => PortCovers_WhenDport_ShouldReadListsRangesAndServiceNames("nimporte", 80, null)),
            ("Evaluate_WhenNeitherEndIsVm_ShouldReturnNull", Evaluate_WhenNeitherEndIsVm_ShouldReturnNull));

        void Evaluate_WhenSecondRuleOpensPortToProxySet_ShouldAllowByThatRuleAndListFirstAsOtherPort()
        {
            var forgejo = Vm("forgejo-01", [In(0, source: "+admin", macro: "SSH"), In(1, source: "+proxy", dport: "3000")]);

            var verdict = LinkFirewallRules.Evaluate(null, new LinkSide(Dc(), forgejo), Traefik, Forgejo, 3000, ip => ip == Traefik ? "traefik-01" : null)!;

            Assert.Multiple(() =>
            {
                Assert.That(verdict.Verdict, Is.EqualTo(LinkVerdict.Allowed));
                Assert.That(verdict.Reason, Is.EqualTo(LinkVerdictReason.Rule));
                Assert.That(verdict.RulePos, Is.EqualTo(1));
                Assert.That(verdict.Rules.Select(r => r.Match), Is.EqualTo(new[] { LinkRuleMatch.OtherPort, LinkRuleMatch.Applies }));
                Assert.That(verdict.Rules[1].PeerDetail, Is.EqualTo("172.21.0.41 (traefik-01)"));
                Assert.That(verdict.Rules[1].What, Is.EqualTo("tcp 3000"));
            });
        }

        void Evaluate_WhenNoRuleMatchesSource_ShouldBlockByInputPolicy()
        {
            var redis = Vm("redis-01", [In(0, source: "+admin", macro: "SSH"), In(1, source: Nextcloud, dport: "6379")]);

            var verdict = Judge(redis, Forgejo, 6379);

            Assert.Multiple(() =>
            {
                Assert.That(verdict.Verdict, Is.EqualTo(LinkVerdict.Blocked));
                Assert.That(verdict.Reason, Is.EqualTo(LinkVerdictReason.Policy));
                Assert.That(verdict.PolicyIn, Is.EqualTo("DROP"));
                Assert.That(verdict.Rules.Select(r => r.Match), Is.EqualTo(new[] { LinkRuleMatch.OtherPort, LinkRuleMatch.OtherSource }));
            });
        }

        void Evaluate_WhenGuestIpSetHasSameName_ShouldPreferItUnlessDcScope()
        {
            var own = new FirewallIpSetDto { Name = "proxy", Entries = [new FirewallIpSetEntryDto { Cidr = "10.99.0.1" }] };
            var guestScope = Vm("a", [In(0, source: "+proxy", dport: "3000")], ipsets: [own]);
            var dcScope = Vm("a", [In(0, source: "+dc/proxy", dport: "3000")], ipsets: [own]);

            Assert.Multiple(() =>
            {
                Assert.That(Judge(guestScope, Traefik, 3000).Verdict, Is.EqualTo(LinkVerdict.Blocked));
                Assert.That(Judge(dcScope, Traefik, 3000).Verdict, Is.EqualTo(LinkVerdict.Allowed));
            });
        }

        void Evaluate_WhenSecurityGroup_ShouldExpandItAtItsPosition()
        {
            var groups = new Dictionary<string, IReadOnlyList<NetworkFirewallRule>> { ["web"] = [In(0, macro: "Web"), In(1, macro: "SSH", type: "out")] };
            var vm = new NetworkFirewallRule { Pos = 0, Type = "group", Action = "web", Enabled = true };

            var verdict = Judge(Vm("traefik-01", [vm]), null, 443, Dc(groups: groups));

            Assert.Multiple(() =>
            {
                Assert.That((verdict.Verdict, verdict.RulePos, verdict.Group), Is.EqualTo((LinkVerdict.Allowed, 0, "web")));
                Assert.That(verdict.Rules, Has.Count.EqualTo(1));
            });
        }

        void Evaluate_WhenSourceOutputBlocks_ShouldBlockBySourceEvenIfTargetAllows()
        {
            var source = Vm("forgejo-01", [In(0, dest: Redis, dport: "6379", action: "REJECT", type: "out")]);
            var target = Vm("redis-01", [In(0, dport: "6379")]);

            var verdict = LinkFirewallRules.Evaluate(new LinkSide(Dc(), source), new LinkSide(Dc(), target), Forgejo, Redis, 6379)!;

            Assert.Multiple(() =>
            {
                Assert.That((verdict.Verdict, verdict.Outgoing, verdict.VmName), Is.EqualTo((LinkVerdict.Blocked, true, "forgejo-01")));
                Assert.That(verdict.Rules[0].Peer, Is.EqualTo(Redis));
            });
        }

        void Evaluate_WhenRuleDisabledOrLimitedToSourcePort_ShouldSkipIt()
        {
            var vm = Vm("db-01", [In(0, macro: "PostgreSQL", action: "DROP", enabled: false), In(1, dport: "5432", sport: "1024"), In(2, macro: "PostgreSQL")]);

            var verdict = Judge(vm, Traefik, 5432);

            Assert.Multiple(() =>
            {
                Assert.That(verdict.RulePos, Is.EqualTo(2));
                Assert.That(verdict.Rules.Select(r => r.Match), Is.EqualTo(new[] { LinkRuleMatch.Disabled, LinkRuleMatch.OtherPort, LinkRuleMatch.Applies }));
            });
        }

        void Evaluate_WhenIpSetExcludesAddress_ShouldNotCoverIt()
        {
            // "apps": all of 172.21.0.0/24 except the proxy (nomatch).
            var vm = Vm("db-01", [In(0, source: "+apps", macro: "PostgreSQL")]);

            Assert.Multiple(() =>
            {
                Assert.That(Judge(vm, Nextcloud, 5432).Verdict, Is.EqualTo(LinkVerdict.Allowed));
                Assert.That(Judge(vm, Traefik, 5432).Verdict, Is.EqualTo(LinkVerdict.Blocked));
            });
        }

        void PortCovers_WhenUdpOrUnknownMacro_ShouldNotCoverOrBeUnreadable()
        {
            Assert.Multiple(() =>
            {
                Assert.That(LinkFirewallRules.PortCovers(new NetworkFirewallRule { Proto = "udp", Dport = "53" }, 53), Is.False);
                Assert.That(LinkFirewallRules.PortCovers(new NetworkFirewallRule { Macro = "MaMacro" }, 53), Is.Null);
                Assert.That(FirewallMacros.TcpPorts.Keys.All(k => FirewallMacros.All.Contains(k)), Is.True);
            });
        }

        void Evaluate_WhenDatacenterOrGuestFirewallUnread_ShouldBeUnknown()
        {
            Assert.Multiple(() =>
            {
                Assert.That(Judge(Vm("a", []), Traefik, 80, Dc(enabled: null)).Verdict, Is.EqualTo(LinkVerdict.Unknown));
                Assert.That(Judge(Vm("a", [], enabled: null), Traefik, 80).Verdict, Is.EqualTo(LinkVerdict.Unknown));
            });
        }

        void Evaluate_WhenFirewallNotApplied_ShouldSayNoRuleAndWhy(bool datacenter, bool nic, bool guest, LinkVerdictReason reason)
        {
            // Rules that would block everything: no effect as long as the firewall is not applied.
            var vm = Vm("terrakube-01", [In(0, action: "DROP")], enabled: guest, nicFirewall: nic);

            var verdict = Judge(vm, Traefik, 3000, Dc(datacenter));

            Assert.That((verdict.Verdict, verdict.Reason), Is.EqualTo((LinkVerdict.NoRule, reason)));
        }

        void Evaluate_WhenSourceOutputAllowsAndTargetIsVm_ShouldJudgeTargetInput()
        {
            var source = Vm("forgejo-01", [], policyOut: "ACCEPT");
            var target = Vm("redis-01", [], policyIn: "REJECT");

            var verdict = LinkFirewallRules.Evaluate(new LinkSide(Dc(), source), new LinkSide(Dc(), target), Forgejo, Redis, 6379)!;

            Assert.That((verdict.Verdict, verdict.Outgoing, verdict.PolicyIn), Is.EqualTo((LinkVerdict.Blocked, false, "REJECT")));
        }

        void Evaluate_WhenEarlierDropMatches_ShouldBlockEvenIfLaterRuleAccepts()
        {
            var vm = Vm("db-01", [In(0, source: Traefik, macro: "PostgreSQL", action: "DROP"), In(1, macro: "PostgreSQL")]);

            var verdict = Judge(vm, Traefik, 5432);

            Assert.That((verdict.Verdict, verdict.RulePos, verdict.Rules.Count), Is.EqualTo((LinkVerdict.Blocked, 0, 1)));
        }

        void Evaluate_WhenSourceSetUnknown_ShouldStopAsUnknown()
        {
            var vm = Vm("a", [In(0, source: "+inconnue", dport: "3000"), In(1, dport: "3000")]);

            var verdict = Judge(vm, Traefik, 3000);

            Assert.That((verdict.Verdict, verdict.Reason, verdict.Rules.Count), Is.EqualTo((LinkVerdict.Unknown, LinkVerdictReason.Unread, 1)));
        }

        void Evaluate_WhenFromInternet_ShouldOnlyMatchRulesWithoutSource()
        {
            var vm = Vm("traefik-01", [In(0, source: "10.0.0.0/8", macro: "HTTPS", action: "DROP"), In(1, macro: "HTTPS")]);

            var verdict = Judge(vm, null, 443);

            Assert.That((verdict.Verdict, verdict.RulePos), Is.EqualTo((LinkVerdict.Allowed, 1)));
        }

        void Evaluate_WhenTargetOutsideProxmox_ShouldJudgeSourceOutputOnly()
        {
            var source = Vm("forgejo-01", [], policyOut: "DROP");

            var verdict = LinkFirewallRules.Evaluate(new LinkSide(Dc(), source), null, Forgejo, null, 443)!;

            Assert.That((verdict.Verdict, verdict.Reason, verdict.Outgoing), Is.EqualTo((LinkVerdict.Blocked, LinkVerdictReason.Policy, true)));
        }

        void Evaluate_WhenAliasAsSource_ShouldResolveIt()
        {
            var vm = Vm("redis-01", [In(0, source: "dc/nextcloud", dport: "6379")]);

            Assert.That(Judge(vm, Nextcloud, 6379).Verdict, Is.EqualTo(LinkVerdict.Allowed));
        }

        void Evaluate_WhenRuleLimitedToOtherCard_ShouldSkipIt()
        {
            var vm = Vm("a", [In(0, dport: "80", action: "DROP", iface: "net1"), In(1, dport: "80")]);

            Assert.That(Judge(vm, Traefik, 80).RulePos, Is.EqualTo(1));
        }

        void PortCovers_WhenMacro_ShouldUseProxmoxTable(string macro, int port, bool expected)
        {
            Assert.That(LinkFirewallRules.PortCovers(new NetworkFirewallRule { Macro = macro }, port), Is.EqualTo(expected));
        }

        void PortCovers_WhenDport_ShouldReadListsRangesAndServiceNames(string dport, int port, bool? expected)
        {
            Assert.That(LinkFirewallRules.PortCovers(new NetworkFirewallRule { Proto = "tcp", Dport = dport }, port), Is.EqualTo(expected));
        }

        void Evaluate_WhenNeitherEndIsVm_ShouldReturnNull()
        {
            Assert.That(LinkFirewallRules.Evaluate(null, null, "1.2.3.4", "5.6.7.8", 80), Is.Null);
        }
    }
}
