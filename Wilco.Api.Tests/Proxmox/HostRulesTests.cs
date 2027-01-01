using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Host consistency (pure core HostRules, CorosyncRules.MissingLinks): rules of docs/sante.md, "Hosts" section.</summary>
[TestFixture]
public sealed class HostRulesTests
{
    [TestCase("""{"cidr":"10.0.0.1/24"}""", false, true, "mtu=9000")]
    [TestCase("""{"cidr":"10.0.0.1/24","cidr6":"fd00::1/64"}""", true, true, "mtu=9000 cidr=10.0.0.1/24 cidr6=fd00::1/64")]
    [TestCase("""{"cidr6":"fd00::1/64"}""", true, true, "mtu=9000 cidr6=fd00::1/64")]
    [TestCase("""{"cidr":"10.0.0.1/24","cidr6":"fd00::1/64"}""", false, false, "mtu=9000")]
    [TestCase("""{"method6":"auto"}""", true, false, "mtu=9000")]
    public void KeptAddresses_WhenAnUpdateIsSent_ShouldKeepTheIpv6OrSayItWouldBeLost(string item, bool accepted, bool kept, string sent)
    {
        List<KeyValuePair<string, string>> values = [new("mtu", "9000")];

        var done = KeptAddresses.Of(JsonDocument.Parse(item).RootElement).Complete(values, new HashSet<string>(accepted ? ["cidr", "cidr6"] : ["cidr"]));

        Assert.That((done, string.Join(' ', values.Select(v => $"{v.Key}={v.Value}"))), Is.EqualTo((kept, sent)));
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("RepositoryTarget_WhenEachNodeHasItsOwnSubscription_ShouldDecideNodeByNodeNeverByMajority", RepositoryTarget_WhenEachNodeHasItsOwnSubscription_ShouldDecideNodeByNodeNeverByMajority),
            ("Interfaces_WhenProxmoxListsThem_ShouldReadMtuPortsAndSkipVnets", Interfaces_WhenProxmoxListsThem_ShouldReadMtuPortsAndSkipVnets),
            ("InterfaceGaps_WhenANodeLacksABridgeOrUsesOtherPorts_ShouldSayWhatDiffers", InterfaceGaps_WhenANodeLacksABridgeOrUsesOtherPorts_ShouldSayWhatDiffers),
            ("InactiveSharedStorages_WhenASharedStorageIsInactiveOnAnOnlineNode_ShouldListItOnce", InactiveSharedStorages_WhenASharedStorageIsInactiveOnAnOnlineNode_ShouldListItOnce),
            ("UsersWithoutTwoFactor_WhenAccountsVary_ShouldKeepOnlyActiveAccountsWithoutASecondFactor", UsersWithoutTwoFactor_WhenAccountsVary_ShouldKeepOnlyActiveAccountsWithoutASecondFactor),
            ("InactivePbsStorages_WhenAPbsStorageIsInactiveOnAnOnlineNode_ShouldListItOnce", InactivePbsStorages_WhenAPbsStorageIsInactiveOnAnOnlineNode_ShouldListItOnce),
            ("SubscriptionDueCounts_WhenExpiredAndEnterpriseRepositoryLeft_ShouldBeIgnored", SubscriptionDueCounts_WhenExpiredAndEnterpriseRepositoryLeft_ShouldBeIgnored),
            ("BridgeMtuMismatches_WhenABridgeHasAnotherMtuOnOneNode_ShouldGroupNodesByMtu", BridgeMtuMismatches_WhenABridgeHasAnotherMtuOnOneNode_ShouldGroupNodesByMtu),
            ("VersionGaps_WhenANodeIsBehind_ShouldListItsOlderPackagesOnly", VersionGaps_WhenANodeIsBehind_ShouldListItsOlderPackagesOnly),
            ("MissingLinks_WhenANodeHasNoRing1_ShouldNameItAndTheLink", MissingLinks_WhenANodeHasNoRing1_ShouldNameItAndTheLink),
            ("RepositoriesDiffer_WhenNodesFollowOtherRepos_ShouldBeTrueAndFalseWhenSame", RepositoriesDiffer_WhenNodesFollowOtherRepos_ShouldBeTrueAndFalseWhenSame),
            ("HasRecoveryCodes_WhenTheUserHasARecoveryEntry_ShouldBeTrueOnlyForThatUser", HasRecoveryCodes_WhenTheUserHasARecoveryEntry_ShouldBeTrueOnlyForThatUser),
            ("ClockOffset_WhenTheNodeTimeIsInsideTheRequest_ShouldBeZero", ClockOffset_WhenTheNodeTimeIsInsideTheRequest_ShouldBeZero),
            ("ClockOffset_WhenTheNodeIsAheadOrBehind_ShouldGiveTheDistanceToTheRequest", ClockOffset_WhenTheNodeIsAheadOrBehind_ShouldGiveTheDistanceToTheRequest),
            ("VersionGaps_WhenAPackageIsRemovedWithItsConfigKept_ShouldIgnoreIt", VersionGaps_WhenAPackageIsRemovedWithItsConfigKept_ShouldIgnoreIt),
            ("VersionGaps_WhenVersionsCompareNumerically_ShouldTake10AboveThe9", VersionGaps_WhenVersionsCompareNumerically_ShouldTake10AboveThe9),
            ("VersionGaps_WhenAPackageIsOnlyOnSomeNodes_ShouldNotCountItAsBehind", VersionGaps_WhenAPackageIsOnlyOnSomeNodes_ShouldNotCountItAsBehind),
            ("DnsDiffer_WhenSearchDomainDiffers_ShouldBeTrue", DnsDiffer_WhenSearchDomainDiffers_ShouldBeTrue),
            ("EnabledRepositories_WhenStandardReposAreGiven_ShouldKeepThoseWithStatus1", EnabledRepositories_WhenStandardReposAreGiven_ShouldKeepThoseWithStatus1),
            ("PortMtuGaps_WhenTheBridgeIsJumboAndItsPortIsNot_ShouldListThePort", PortMtuGaps_WhenTheBridgeIsJumboAndItsPortIsNot_ShouldListThePort),
            ("InterfaceGaps_WhenEveryNodeHasTheSameNetwork_ShouldBeEmpty", InterfaceGaps_WhenEveryNodeHasTheSameNetwork_ShouldBeEmpty),
            ("DnsServers_WhenSomeAreEmpty_ShouldKeepTheOthersInOrder", DnsServers_WhenSomeAreEmpty_ShouldKeepTheOthersInOrder),
            ("EnabledRepositories_WhenTheAnswerHasNoStandardRepos_ShouldBeUnknown", EnabledRepositories_WhenTheAnswerHasNoStandardRepos_ShouldBeUnknown),
            ("""RepositoryProblems_WhenReposAndSubscriptionVary_ShouldNameEachProblem (new string[0], true, new[] { "NoProxmoxRepository" })""", () => RepositoryProblems_WhenReposAndSubscriptionVary_ShouldNameEachProblem(Array.Empty<string>(), true, new[] { "NoProxmoxRepository" })),
            ("""RepositoryProblems_WhenReposAndSubscriptionVary_ShouldNameEachProblem (new[] { "no-subscription" }, false, new string[0])""", () => RepositoryProblems_WhenReposAndSubscriptionVary_ShouldNameEachProblem(new[] { "no-subscription" }, false, Array.Empty<string>())),
            ("""RepositoryProblems_WhenReposAndSubscriptionVary_ShouldNameEachProblem (new[] { "enterprise" }, true, new string[0])""", () => RepositoryProblems_WhenReposAndSubscriptionVary_ShouldNameEachProblem(new[] { "enterprise" }, true, Array.Empty<string>())),
            ("""RepositoryProblems_WhenReposAndSubscriptionVary_ShouldNameEachProblem (new[] { "enterprise" }, false, new[] { "EnterpriseWithoutSubscription" })""", () => RepositoryProblems_WhenReposAndSubscriptionVary_ShouldNameEachProblem(new[] { "enterprise" }, false, new[] { "EnterpriseWithoutSubscription" })),
            ("""RepositoryProblems_WhenReposAndSubscriptionVary_ShouldNameEachProblem (new[] { "no-subscription", "ceph-squid-enterprise" }, false, new[] { "EnterpriseWithoutSubscription" })""", () => RepositoryProblems_WhenReposAndSubscriptionVary_ShouldNameEachProblem(new[] { "no-subscription", "ceph-squid-enterprise" }, false, new[] { "EnterpriseWithoutSubscription" })),
            ("""RepositoryProblems_WhenReposAndSubscriptionVary_ShouldNameEachProblem (new[] { "test" }, true, new[] { "TestRepository" })""", () => RepositoryProblems_WhenReposAndSubscriptionVary_ShouldNameEachProblem(new[] { "test" }, true, new[] { "TestRepository" })),
            ("""RepositoryProblems_WhenReposAndSubscriptionVary_ShouldNameEachProblem (new[] { "ceph-squid-test" }, true, new[] { "NoProxmoxRepository", "TestRepository" })""", () => RepositoryProblems_WhenReposAndSubscriptionVary_ShouldNameEachProblem(new[] { "ceph-squid-test" }, true, new[] { "NoProxmoxRepository", "TestRepository" })),
            ("ClockDrifts_WhenOverTheThreshold_ShouldWarn (5, 5, false)", () => ClockDrifts_WhenOverTheThreshold_ShouldWarn(5, 5, false)),
            ("ClockDrifts_WhenOverTheThreshold_ShouldWarn (6, 5, true)", () => ClockDrifts_WhenOverTheThreshold_ShouldWarn(6, 5, true)),
            ("ClockDrifts_WhenOverTheThreshold_ShouldWarn (-6, 5, true)", () => ClockDrifts_WhenOverTheThreshold_ShouldWarn(-6, 5, true)),
            ("TimezonesDiffer_WhenOneNodeHasAnotherZone_ShouldBeTrue", TimezonesDiffer_WhenOneNodeHasAnotherZone_ShouldBeTrue),
            ("MissingLinks_WhenTheClusterHasOneLinkOnly_ShouldLeaveItToSingleLink", MissingLinks_WhenTheClusterHasOneLinkOnly_ShouldLeaveItToSingleLink),
            ("""TokenUser_WhenATokenIdIsGiven_ShouldBeItsAccount ("wilco@pve!lecture", "wilco@pve")""", () => TokenUser_WhenATokenIdIsGiven_ShouldBeItsAccount("wilco@pve!lecture", "wilco@pve")),
            ("""TokenUser_WhenATokenIdIsGiven_ShouldBeItsAccount ("root@pam", "root@pam")""", () => TokenUser_WhenATokenIdIsGiven_ShouldBeItsAccount("root@pam", "root@pam")),
            ("""TokenUser_WhenATokenIdIsGiven_ShouldBeItsAccount ("", null)""", () => TokenUser_WhenATokenIdIsGiven_ShouldBeItsAccount("", null)));

        // ------------------------------------------------------------------ network
        void Interfaces_WhenProxmoxListsThem_ShouldReadMtuPortsAndSkipVnets()
        {
            var interfaces = HostRules.Interfaces(Json("""
                [{"iface":"eno1","type":"eth"},{"iface":"bond0","type":"bond","slaves":"eno1 eno2","mtu":"9000"},
                 {"iface":"vmbr0","type":"bridge","bridge_ports":"bond0"},{"iface":"vmbr0.20","type":"vlan"},
                 {"iface":"vmbr1","type":"OVSBridge","ovs_ports":"eno3"},{"iface":"vnet1","type":"vnet"},{"iface":"vmbr9","type":"bridge","bridge_ports":"none"}]
                """)).ToDictionary(i => i.Name);

            Assert.Multiple(() =>
            {
                Assert.That(interfaces.Keys, Is.EquivalentTo(new[] { "eno1", "bond0", "vmbr0", "vmbr0.20", "vmbr1", "vmbr9" }));
                Assert.That(interfaces["bond0"].Mtu, Is.EqualTo(9000));
                Assert.That(interfaces["vmbr0"].Mtu, Is.EqualTo(HostRules.DefaultMtu));
                Assert.That(interfaces["bond0"].Ports, Is.EqualTo(new[] { "eno1", "eno2" }));
                Assert.That(interfaces["vmbr0.20"].Ports, Is.EqualTo(new[] { "vmbr0" }), "VLAN : carte lue dans son nom");
                Assert.That(interfaces["vmbr1"].Ports, Is.EqualTo(new[] { "eno3" }), "pont OVS");
                Assert.That(interfaces["vmbr9"].Ports, Is.Empty, "« none » : pont sans port");
            });
        }

        void InterfaceGaps_WhenANodeLacksABridgeOrUsesOtherPorts_ShouldSayWhatDiffers()
        {
            IReadOnlyList<HostInterface> Usual() => [Bridge("vmbr0", 1500, "bond0"), new("bond0", "bond", 1500, ["eno1", "eno2"]), Eth("eno1"), Eth("eno2"), Bridge("vmbr1", 9000, "eno3"), Eth("eno3")];
            var gaps = HostRules.InterfaceGaps(new Dictionary<string, IReadOnlyList<HostInterface>>
            {
                ["pve1"] = Usual(),
                ["pve2"] = Usual(),
                ["pve3"] = [Bridge("vmbr0", 1500, "bond0"), new("bond0", "bond", 1500, ["enp1s0", "enp2s0"]), Eth("enp1s0"), Eth("enp2s0"), Eth("eno4")]
            });

            Assert.Multiple(() =>
            {
                Assert.That(gaps.Select(g => g.Node), Is.EqualTo(new[] { "pve1", "pve2", "pve3" }), "les cartes de pve3 manquent aux autres, et inversement");
                Assert.That(gaps[2].Missing, Is.EqualTo(new[] { "eno1", "eno2", "eno3", "vmbr1" }));
                Assert.That(gaps[2].Ports, Is.EqualTo(new[] { new PortDifference("bond0", ["enp1s0", "enp2s0"], ["eno1", "eno2"]) }).Using<PortDifference>(SamePortDifference));
                Assert.That(gaps[0].Missing, Is.EqualTo(new[] { "enp1s0", "enp2s0" }), "eno4, carte libre de pve3, n'est pas comparée");
            });
        }

        void InactiveSharedStorages_WhenASharedStorageIsInactiveOnAnOnlineNode_ShouldListItOnce()
        {
            var nodes = new[] { Node("pve1", "online"), Node("pve2", "online"), Node("pve3", "offline") };
            var storages = new[]
            {
                Storage("nas", "pve1", "cifs", active: false, shared: true), Storage("nas", "pve2", "cifs", active: false, shared: true),
                Storage("nas", "pve3", "cifs", active: false, shared: true), Storage("ancien", "pve1", "nfs", active: false, shared: true),
                Storage("local", "pve1", "dir", active: false), Storage("nfs2", "pve1", "nfs", active: true, shared: true),
                Storage("backup", "pve1", "pbs", active: false, shared: true)
            };

            var inactive = HostRules.InactiveSharedStorages(storages, nodes, new HashSet<string>(["ancien"], StringComparer.Ordinal));

            Assert.Multiple(() =>
            {
                Assert.That(inactive.Select(s => s.Storage), Is.EqualTo(new[] { "nas" }), "désactivé, local, actif ou PBS : laissés de côté");
                Assert.That(inactive[0].Nodes, Is.EqualTo(new[] { "pve1", "pve2" }), "hôte hors ligne : déjà signalé");
            });
        }

        void UsersWithoutTwoFactor_WhenAccountsVary_ShouldKeepOnlyActiveAccountsWithoutASecondFactor()
        {
            var now = DateTimeOffset.FromUnixTimeSeconds(2_000_000_000);
            var users = Json("""
                [{"userid":"root@pam","enable":1},{"userid":"admin@pve","enable":1},{"userid":"secours@pve"},{"userid":"ancien@pve","enable":0},
                 {"userid":"expire@pve","expire":1000},{"userid":"futur@pve","expire":2100000000},{"userid":"wilco@pve"},{"userid":"jean@sso"},
                 {"userid":"marie@ad"}]
                """);
            var tfa = Json("""
                [{"userid":"admin@pve","entries":[{"type":"totp","id":"t1"}]},{"userid":"secours@pve","entries":[{"type":"recovery","id":"recovery"}]},
                 {"userid":"futur@pve","entries":[{"type":"webauthn","id":"w1","enable":0}]}]
                """);
            var domains = Json("""[{"realm":"pam","type":"pam"},{"realm":"pve","type":"pve"},{"realm":"sso","type":"openid"},{"realm":"ad","type":"ad","tfa":"type=oath"}]""");

            var missing = HostRules.UsersWithoutTwoFactor(users, tfa, domains, HostRules.TokenUser("wilco@pve!lecture"), now);

            Assert.That(missing, Is.EqualTo(new[] { "futur@pve", "root@pam", "secours@pve" }),
                "codes de secours seuls ou facteur désactivé : pas de 2FA ; désactivé, expiré, OpenID, 2FA du domaine, compte du jeton : écartés");
        }

        // ------------------------------------------------------------------ stockages PBS
        void InactivePbsStorages_WhenAPbsStorageIsInactiveOnAnOnlineNode_ShouldListItOnce()
        {
            var nodes = new[] { Node("pve1", "online"), Node("pve2", "online"), Node("pve3", "offline") };
            var storages = new[]
            {
                Storage("backup", "pve1", "pbs", active: false), Storage("backup", "pve2", "pbs", active: false), Storage("backup", "pve3", "pbs", active: false),
                Storage("ancien", "pve1", "pbs", active: false), Storage("local", "pve1", "dir", active: false), Storage("pbs2", "pve1", "pbs", active: true)
            };

            var inactive = HostRules.InactivePbsStorages(storages, nodes, new HashSet<string>(["ancien"], StringComparer.Ordinal));

            Assert.Multiple(() =>
            {
                Assert.That(inactive.Select(s => s.Storage), Is.EqualTo(new[] { "backup" }), "désactivé, autre type ou actif : laissés de côté");
                Assert.That(inactive[0].Nodes, Is.EqualTo(new[] { "pve1", "pve2" }), "hôte hors ligne : déjà signalé");
            });
        }

        // ------------------------------------------------------------------ 2FA
        void SubscriptionDueCounts_WhenExpiredAndEnterpriseRepositoryLeft_ShouldBeIgnored()
        {
            var today = new DateOnly(2026, 11, 1);
            var past = new DateOnly(2026, 10, 1);
            Assert.Multiple(() =>
            {
                Assert.That(HostRules.SubscriptionDueCounts(past, today, new HashSet<string> { "no-subscription" }), Is.False, "échu, dépôt entreprise quitté");
                Assert.That(HostRules.SubscriptionDueCounts(past, today, new HashSet<string> { "enterprise" }), Is.True, "échu, dépôt entreprise encore actif");
                Assert.That(HostRules.SubscriptionDueCounts(past, today, new HashSet<string> { "ceph-squid-enterprise" }), Is.True);
                Assert.That(HostRules.SubscriptionDueCounts(past, today, null), Is.True, "dépôts illisibles");
                Assert.That(HostRules.SubscriptionDueCounts(new DateOnly(2026, 11, 20), today, new HashSet<string> { "no-subscription" }), Is.True, "pas encore échu");
            });
        }

        void BridgeMtuMismatches_WhenABridgeHasAnotherMtuOnOneNode_ShouldGroupNodesByMtu()
        {
            var mismatches = HostRules.BridgeMtuMismatches(new Dictionary<string, IReadOnlyList<HostInterface>>
            {
                ["pve1"] = [Bridge("vmbr1", 9000)], ["pve2"] = [Bridge("vmbr1", 9000)], ["pve3"] = [Bridge("vmbr1", 1500), Bridge("vmbr5", 1500)]
            });

            Assert.Multiple(() =>
            {
                Assert.That(mismatches.Select(m => m.Bridge), Is.EqualTo(new[] { "vmbr1" }), "vmbr5 n'existe qu'une fois : rien à comparer");
                Assert.That(mismatches[0].NodesByMtu[9000], Is.EqualTo(new[] { "pve1", "pve2" }));
                Assert.That(mismatches[0].NodesByMtu[1500], Is.EqualTo(new[] { "pve3" }));
            });
        }

        // ------------------------------------------------------------------ versions
        void VersionGaps_WhenANodeIsBehind_ShouldListItsOlderPackagesOnly()
        {
            var gaps = HostRules.VersionGaps(new Dictionary<string, IReadOnlyList<PveAptVersion>>
            {
                ["pve1"] = [Package("pve-manager", "9.0.10"), Package("qemu-server", "9.0.4"), Package("proxmox-kernel-6.14", "6.14.8-2")],
                ["pve2"] = [Package("pve-manager", "9.0.11"), Package("qemu-server", "9.0.4"), Package("proxmox-kernel-6.14", "6.14.11-2")]
            });

            Assert.Multiple(() =>
            {
                Assert.That(gaps.Select(g => g.Node), Is.EqualTo(new[] { "pve1" }));
                Assert.That(gaps[0].Packages, Is.EqualTo(new[] { new PackageGap("pve-manager", "9.0.10", "9.0.11") }), "noyaux laissés à « Redémarrage requis »");
            });

            // Same candidate everywhere ("Version"), different installed versions ("OldVersion").
            PveAptVersion Real(string name, string installed, string candidate) => new() { Package = name, Version = candidate, OldVersion = installed, CurrentState = "Installed" };
            var real = HostRules.VersionGaps(new Dictionary<string, IReadOnlyList<PveAptVersion>>
            {
                ["pve-demo1"] = [Real("pve-manager", "9.2.25", "9.2.26"), Real("ceph", "20.2.4-pve1", "20.2.5-pve1")],
                ["pve-demo2"] = [Real("pve-manager", "9.2.26", "9.2.26"), Real("ceph", "20.2.5-pve1", "20.2.5-pve1")]
            });
            Assert.That(real.SelectMany(g => g.Packages.Select(p => (g.Node, p.Package, p.Version, p.Latest))),
                Is.EqualTo(new[] { ("pve-demo1", "ceph", "20.2.4-pve1", "20.2.5-pve1"), ("pve-demo1", "pve-manager", "9.2.25", "9.2.26") }));
        }

        // ------------------------------------------------------------------ corosync
        void MissingLinks_WhenANodeHasNoRing1_ShouldNameItAndTheLink()
        {
            var missing = CorosyncRules.MissingLinks(Json("""
                [{"name":"pve1","ring0_addr":"10.0.0.1","ring1_addr":"10.0.100.1"},{"name":"pve2","ring0_addr":"10.0.0.2","ring1_addr":"10.0.100.2"},
                 {"name":"pve3","ring0_addr":"10.0.0.3"}]
                """));

            Assert.Multiple(() =>
            {
                Assert.That(missing.Select(m => m.Node), Is.EqualTo(new[] { "pve3" }));
                Assert.That(missing[0].Links, Is.EqualTo(new[] { 1 }));
            });
        }

        void RepositoriesDiffer_WhenNodesFollowOtherRepos_ShouldBeTrueAndFalseWhenSame()
        {
            IReadOnlySet<string> Set(params string[] h) => h.ToHashSet(StringComparer.Ordinal);

            Assert.Multiple(() =>
            {
                Assert.That(HostRules.RepositoriesDiffer(new Dictionary<string, IReadOnlySet<string>> { ["a"] = Set("enterprise"), ["b"] = Set("no-subscription") }), Is.True);
                Assert.That(HostRules.RepositoriesDiffer(new Dictionary<string, IReadOnlySet<string>> { ["a"] = Set("enterprise", "x"), ["b"] = Set("x", "enterprise") }), Is.False);
                Assert.That(HostRules.RepositoriesDiffer(new Dictionary<string, IReadOnlySet<string>> { ["a"] = Set("enterprise") }), Is.False);
            });
        }

        void HasRecoveryCodes_WhenTheUserHasARecoveryEntry_ShouldBeTrueOnlyForThatUser()
        {
            var tfa = Json("""[{"userid":"root@pam","entries":[{"type":"totp","id":"t1"},{"type":"recovery","id":"recovery"}]},{"userid":"a@pve","entries":[{"type":"totp","id":"t2"}]}]""");
            Assert.Multiple(() =>
            {
                Assert.That(HostRules.HasRecoveryCodes(tfa, "root@pam"), Is.True);
                Assert.That(HostRules.HasRecoveryCodes(tfa, "a@pve"), Is.False);
                Assert.That(HostRules.HasRecoveryCodes(tfa, "absent@pve"), Is.False);
            });
        }

        // ------------------------------------------------------------------ horloge
        void ClockOffset_WhenTheNodeTimeIsInsideTheRequest_ShouldBeZero()
        {
            var before = DateTimeOffset.FromUnixTimeSeconds(1_000);
            var after = before.AddMilliseconds(1_800);

            Assert.Multiple(() =>
            {
                Assert.That(HostRules.ClockOffset(1_000, before, after), Is.Zero);
                Assert.That(HostRules.ClockOffset(1_001, before, after), Is.Zero);
            });
        }

        void ClockOffset_WhenTheNodeIsAheadOrBehind_ShouldGiveTheDistanceToTheRequest()
        {
            var before = DateTimeOffset.FromUnixTimeSeconds(1_000);
            var after = before.AddSeconds(2);

            Assert.Multiple(() =>
            {
                Assert.That(HostRules.ClockOffset(1_044, before, after), Is.EqualTo(42));
                Assert.That(HostRules.ClockOffset(990, before, after), Is.EqualTo(-10));
            });
        }

        void VersionGaps_WhenAPackageIsRemovedWithItsConfigKept_ShouldIgnoreIt()
        {
            var gaps = HostRules.VersionGaps(new Dictionary<string, IReadOnlyList<PveAptVersion>>
            {
                ["pve1"] = [Package("pve-manager", "9.0.1", "ConfigFiles")],
                ["pve2"] = [Package("pve-manager", "9.0.11")],
                ["pve3"] = [Package("pve-manager", "9.0.11")]
            });

            Assert.That(gaps, Is.Empty);
        }

        void VersionGaps_WhenVersionsCompareNumerically_ShouldTake10AboveThe9()
        {
            var gaps = HostRules.VersionGaps(new Dictionary<string, IReadOnlyList<PveAptVersion>>
            {
                ["pve1"] = [Package("pve-manager", "9.0.9")],
                ["pve2"] = [Package("pve-manager", "9.0.10")]
            });

            Assert.That(gaps.Single().Node, Is.EqualTo("pve1"));
        }

        void VersionGaps_WhenAPackageIsOnlyOnSomeNodes_ShouldNotCountItAsBehind()
        {
            var gaps = HostRules.VersionGaps(new Dictionary<string, IReadOnlyList<PveAptVersion>>
            {
                ["pve1"] = [Package("pve-manager", "9.0.11"), Package("ceph-common", "19.2.1")],
                ["pve2"] = [Package("pve-manager", "9.0.11")]
            });

            Assert.That(gaps, Is.Empty);
        }

        void DnsDiffer_WhenSearchDomainDiffers_ShouldBeTrue()
        {
            var keys = new Dictionary<string, string>
            {
                ["a"] = HostRules.DnsKey(Json("""{"search":"demo.lan","dns1":"10.0.0.1"}""")),
                ["b"] = HostRules.DnsKey(Json("""{"search":"autre.lan","dns1":"10.0.0.1"}"""))
            };

            Assert.That(HostRules.DnsDiffer(keys), Is.True);
        }

        // ------------------------------------------------------------------ repositories
        void EnabledRepositories_WhenStandardReposAreGiven_ShouldKeepThoseWithStatus1()
        {
            var enabled = HostRules.EnabledRepositories(Json("""
                {"files":[],"standard-repos":[{"handle":"enterprise","status":0},{"handle":"no-subscription","status":1},{"handle":"test"},
                 {"handle":"ceph-squid-no-subscription","status":"1"}]}
                """));

            Assert.That(enabled, Is.EquivalentTo(new[] { "no-subscription", "ceph-squid-no-subscription" }));
        }

        void PortMtuGaps_WhenTheBridgeIsJumboAndItsPortIsNot_ShouldListThePort()
        {
            var gaps = HostRules.PortMtuGaps([Bridge("vmbr1", 9000, "eno3"), Eth("eno3", 1500), Bridge("vmbr0", 1500, "bond0"), new("bond0", "bond", 9000, ["eno1"])]);

            Assert.That(gaps, Is.EqualTo(new[] { new PortMtuGap("vmbr1", 9000, "eno3", 1500) }));
        }

        void InterfaceGaps_WhenEveryNodeHasTheSameNetwork_ShouldBeEmpty()
        {
            IReadOnlyList<HostInterface> Same() => [Bridge("vmbr0", 1500, "eno1"), Eth("eno1")];

            Assert.That(HostRules.InterfaceGaps(new Dictionary<string, IReadOnlyList<HostInterface>> { ["a"] = Same(), ["b"] = [.. Same(), Eth("eno9")] }), Is.Empty);
        }

        // ------------------------------------------------------------------ DNS
        void DnsServers_WhenSomeAreEmpty_ShouldKeepTheOthersInOrder() =>
            Assert.That(HostRules.DnsServers(Json("""{"search":"demo.lan","dns1":"10.0.0.1","dns2":"","dns3":"1.1.1.1"}""")),
                Is.EqualTo(new[] { "10.0.0.1", "1.1.1.1" }));

        void EnabledRepositories_WhenTheAnswerHasNoStandardRepos_ShouldBeUnknown() =>
            Assert.That(HostRules.EnabledRepositories(Json("""{"files":[]}""")), Is.Null);

        void RepositoryProblems_WhenReposAndSubscriptionVary_ShouldNameEachProblem(string[] enabled, bool subscription, string[] expected) =>
            Assert.That(HostRules.RepositoryProblems(enabled.ToHashSet(StringComparer.Ordinal), subscription).Select(p => p.ToString()), Is.EqualTo(expected));

        void ClockDrifts_WhenOverTheThreshold_ShouldWarn(long offset, int threshold, bool expected) =>
            Assert.That(HostRules.ClockDrifts(offset, threshold), Is.EqualTo(expected));

        void TimezonesDiffer_WhenOneNodeHasAnotherZone_ShouldBeTrue() =>
            Assert.That(HostRules.TimezonesDiffer(new Dictionary<string, string> { ["a"] = "Europe/Paris", ["b"] = "UTC" }), Is.True);

        void MissingLinks_WhenTheClusterHasOneLinkOnly_ShouldLeaveItToSingleLink() =>
            Assert.That(CorosyncRules.MissingLinks(Json("""[{"name":"pve1","ring0_addr":"10.0.0.1"},{"name":"pve2","ring0_addr":"10.0.0.2"}]""")), Is.Empty);

        void TokenUser_WhenATokenIdIsGiven_ShouldBeItsAccount(string tokenId, string? expected) =>
            Assert.That(HostRules.TokenUser(tokenId), Is.EqualTo(expected));
    }

    private static bool SamePortDifference(PortDifference a, PortDifference b) =>
        a.Interface == b.Interface && a.Ports.SequenceEqual(b.Ports) && a.Usual.SequenceEqual(b.Usual);

    private static PveAptVersion Package(string name, string version, string state = "Installed") =>
        new() { Package = name, Version = version, OldVersion = version, CurrentState = state };

    private static HostInterface Bridge(string name, int mtu, params string[] ports) => new(name, "bridge", mtu, ports);

    private static HostInterface Eth(string name, int mtu = HostRules.DefaultMtu) => new(name, "eth", mtu, []);

    private static NodeSummary Node(string name, string status) => new() { DatacenterId = "dc", DatacenterName = "Paris", Name = name, Status = status };

    private static StorageSummary Storage(string storage, string node, string type, bool active, bool shared = false) =>
        new() { DatacenterId = "dc", Storage = storage, Node = node, Type = type, Active = active, Shared = shared };

    private static JsonElement Json(string text)
    {
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    /// <summary>Target per node according to its subscription; unreadable: unchanged; a single node treated like the others.</summary>
    private static void RepositoryTarget_WhenEachNodeHasItsOwnSubscription_ShouldDecideNodeByNodeNeverByMajority()
    {
        static IReadOnlySet<string> Set(params string[] handles) => handles.ToHashSet(StringComparer.Ordinal);
        Assert.Multiple(() =>
        {
            Assert.That(RepositoryTargetRules.Target(Set("enterprise", "ceph-squid-enterprise"), false),
                Is.EquivalentTo(new[] { "no-subscription", "ceph-squid-no-subscription" }));
            Assert.That(RepositoryTargetRules.Target(Set("enterprise"), true), Is.EquivalentTo(new[] { "enterprise" }));
            Assert.That(RepositoryTargetRules.Target(Set("test"), true), Is.EquivalentTo(new[] { "enterprise" }));
            Assert.That(RepositoryTargetRules.Target(Set("no-subscription"), true), Is.EquivalentTo(new[] { "no-subscription" }), "jamais forcé vers l'entreprise");
            Assert.That(RepositoryTargetRules.Target(Set(), false), Is.EquivalentTo(new[] { "no-subscription" }), "aucun dépôt Proxmox : ajouté");
            Assert.That(RepositoryTargetRules.Target(Set("enterprise"), null), Is.Null, "abonnement illisible : inchangé");
            Assert.That(RepositoryTargetRules.Changes(Set("no-subscription"), Set("no-subscription")), Is.False);
            Assert.That(RepositoryTargetRules.Diff(Set("enterprise"), Set("no-subscription")), Is.EqualTo(new[] { "- enterprise", "+ no-subscription" }));
        });
    }
}
