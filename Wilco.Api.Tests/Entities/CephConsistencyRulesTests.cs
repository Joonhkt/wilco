using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Ceph consistency check before any action: monmap against ceph.conf, folders and services, on a typical case.</summary>
[TestFixture]
public sealed class CephConsistencyRulesTests
{
    /// <summary>Real ceph.conf: pve-demo3 is no longer in the monmap, but its section and address remained.</summary>
    private const string LabConf =
        "[global]\n\tauth_client_required = cephx\n\tauth_cluster_required = cephx\n\tauth_service_required = cephx\n\tcluster_network = 192.0.2.0/24\n\tfsid = 6f5e2c1a-7d0b-4a52-9c1e-2f4a1d9b8c33\n\tmon_allow_pool_delete = true\n\tmon_host = 192.0.2.11 192.0.2.12 192.0.2.13\n\tms_bind_ipv4 = true\n\tms_bind_ipv6 = false\n\tosd_pool_default_min_size = 2\n\tosd_pool_default_size = 3\n\tpublic_network = 192.0.2.0/24\n\n[client]\n\tkeyring = /etc/pve/priv/$cluster.$name.keyring\n\n[mon.pve-demo1]\n\tpublic_addr = 192.0.2.11\n\n[mon.pve-demo2]\n\tpublic_addr = 192.0.2.12\n\n[mon.pve-demo3]\n\tpublic_addr = 192.0.2.13\n";

    private static CephMonmapEntry Mon(string name, string host, bool quorum = true) => new(name, host, quorum);

    private static readonly CephMonmapEntry[] _Two = [Mon("pve-demo1", "192.0.2.11"), Mon("pve-demo2", "192.0.2.12")];

    private static CephNodeLayout Layout(string node, string[] dirs, params string[] active) => new(node, true, dirs, active.ToHashSet(StringComparer.Ordinal));

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Check_ShouldFindMonitorAndManagerDirectoriesLeftOnANodeButNotRunningServices", Check_ShouldFindMonitorAndManagerDirectoriesLeftOnANodeButNotRunningServices),
            ("Check_ShouldOfferToRecreateAMonitorThatIsInTheMonmapButNoLongerRuns", Check_ShouldOfferToRecreateAMonitorThatIsInTheMonmapButNoLongerRuns),
            ("Blocking_ShouldTellWhichGesturesWaitForTheFix", Blocking_ShouldTellWhichGesturesWaitForTheFix),
            ("WithoutMonitors_ShouldDropTheSectionAndTheAddressAndKeepTheRest", WithoutMonitors_ShouldDropTheSectionAndTheAddressAndKeepTheRest),
            ("Check_ShouldFindTheStaleSectionAndAddressOfTheLaboCase", Check_ShouldFindTheStaleSectionAndAddressOfTheLaboCase),
            ("ParseLayout_ShouldReadDirectoriesAndRunningServicesAndNeedTheEndMark", ParseLayout_ShouldReadDirectoriesAndRunningServicesAndNeedTheEndMark),
            ("CanRemoveMonitor_ShouldKeepTheQuorumAndAtLeastTwoMonitors", CanRemoveMonitor_ShouldKeepTheQuorumAndAtLeastTwoMonitors),
            ("Hosts_ShouldReadIpv4FromEveryFormOfCephAddress", Hosts_ShouldReadIpv4FromEveryFormOfCephAddress),
            ("Check_ShouldRefuseToRemoveWhenTheQuorumWouldNotHold", Check_ShouldRefuseToRemoveWhenTheQuorumWouldNotHold),
            ("Check_ShouldBeSilentOnAConsistentClusterAndWhenTheMonmapIsNotRead", Check_ShouldBeSilentOnAConsistentClusterAndWhenTheMonmapIsNotRead),
            ("StaleInConf_ShouldGiveWhatTheRepairRemoves", StaleInConf_ShouldGiveWhatTheRepairRemoves),
            ("WithoutMonitors_ShouldKeepCrLfAndUnrelatedLinesUntouchedWhenNothingMatches", WithoutMonitors_ShouldKeepCrLfAndUnrelatedLinesUntouchedWhenNothingMatches),
            ("WithoutMonitors_ShouldHandleBracketedAddressesWithPorts", WithoutMonitors_ShouldHandleBracketedAddressesWithPorts),
            ("Check_ShouldCallARunningManagerDoneEvenWhenItsDirectoryExists", Check_ShouldCallARunningManagerDoneEvenWhenItsDirectoryExists),
            ("Check_ShouldNotJudgeANodeWhoseLayoutWasNotRead", Check_ShouldNotJudgeANodeWhoseLayoutWasNotRead));

        void Check_ShouldFindMonitorAndManagerDirectoriesLeftOnANodeButNotRunningServices()
        {
            var input = new CephConsistencyInput
            {
                Monmap = _Two, Managers = ["pve-demo2"], Osds = new HashSet<int> { 0, 1 },
                Layouts =
                [
                    Layout("pve-demo1", ["mgr.pve-demo1", "mon.pve-demo1", "osd.0"], "mon.pve-demo1", "osd.0"),
                    Layout("pve-demo3", ["mon.pve-demo3", "osd.9"])
                ]
            };

            var issues = CephConsistencyRules.Check(input);

            Assert.Multiple(() =>
            {
                Assert.That(issues.Select(i => i.Id), Is.EqualTo(new[] { "mgr-dir:pve-demo1", "mon-dir:pve-demo3", "osd-dir:pve-demo3:9" }));
                Assert.That(issues[0].Repair, Is.EqualTo(CephRepairKind.RestartService), "le manager ne tourne pas : on propose de le relancer");
                Assert.That(issues[1].Repair, Is.EqualTo(CephRepairKind.CleanDir));
                Assert.That(issues[2].Repair, Is.EqualTo(CephRepairKind.None), "un OSD se règle sur son disque : dit seulement");
                Assert.That(issues[2].Blocks, Is.Empty);
                Assert.That(issues[0].Blocks, Is.EqualTo(new[] { CephGesture.Setup }));
            });
        }

        void Check_ShouldOfferToRecreateAMonitorThatIsInTheMonmapButNoLongerRuns()
        {
            var monmap = new[] { Mon("pve-demo1", "192.0.2.11"), Mon("pve-demo2", "192.0.2.12"), Mon("pve-demo3", "192.0.2.13", quorum: false) };
            var input = new CephConsistencyInput
            {
                Monmap = monmap, Conf = LabConf, Layouts = [Layout("pve-demo3", ["mon.pve-demo3", "mgr.pve-demo3"], "mgr.pve-demo3")], Managers = ["pve-demo3"]
            };

            var issues = CephConsistencyRules.Check(input);

            Assert.Multiple(() =>
            {
                Assert.That(issues, Has.Count.EqualTo(1));
                Assert.That(issues[0].Kind, Is.EqualTo(CephIssueKind.MonStopped));
                Assert.That(issues[0].Id, Is.EqualTo("mon-stopped:pve-demo3"));
                Assert.That(issues[0].Repair, Is.EqualTo(CephRepairKind.RecreateMonitor), "2 sur 3 restent : on peut le retirer puis le recréer");
                Assert.That(issues[0].Node, Is.EqualTo("pve-demo3"));
                Assert.That(CephConsistencyRules.Check(input with { Layouts = [Layout("pve-demo3", ["mon.pve-demo3"], "mon.pve-demo3")] }), Is.Empty, "il tourne : rien à dire");
            });
        }

        void Blocking_ShouldTellWhichGesturesWaitForTheFix()
        {
            var input = new CephConsistencyInput
            {
                Monmap = _Two, Conf = LabConf, Managers = [], Osds = new HashSet<int>(),
                Layouts = [Layout("pve-demo1", ["mgr.pve-demo1", "osd.4"])]
            };
            var issues = CephConsistencyRules.Check(input);

            Assert.Multiple(() =>
            {
                Assert.That(CephConsistencyRules.Blocking(issues, CephGesture.Setup).Select(i => i.Id), Is.EqualTo(new[] { "conf", "mgr-dir:pve-demo1" }));
                Assert.That(CephConsistencyRules.Blocking(issues, CephGesture.Osd).Select(i => i.Id), Is.EqualTo(new[] { "conf" }));
                Assert.That(CephConsistencyRules.Blocking(issues, CephGesture.Unblock).Select(i => i.Id), Is.EqualTo(new[] { "conf" }));
                Assert.That(CephConsistencyRules.RefusalText(CephConsistencyRules.Blocking(issues, CephGesture.Osd)), Does.Contain("ceph.conf"));
            });
        }

        void WithoutMonitors_ShouldDropTheSectionAndTheAddressAndKeepTheRest()
        {
            var fixedConf = CephConsistencyRules.WithoutMonitors(LabConf, ["pve-demo3"], ["192.0.2.13"]);

            Assert.Multiple(() =>
            {
                Assert.That(fixedConf, Does.Not.Contain("[mon.pve-demo3]").And.Not.Contain("192.0.2.13"));
                Assert.That(fixedConf, Does.Contain("\tmon_host = 192.0.2.11 192.0.2.12\n"));
                Assert.That(fixedConf, Does.Contain("[mon.pve-demo1]\n\tpublic_addr = 192.0.2.11").And.Contain("[mon.pve-demo2]\n\tpublic_addr = 192.0.2.12"));
                Assert.That(fixedConf, Does.Contain("fsid = 6f5e2c1a-7d0b-4a52-9c1e-2f4a1d9b8c33").And.Contain("[client]\n\tkeyring = /etc/pve/priv/$cluster.$name.keyring"));
                Assert.That(fixedConf, Does.Not.Contain("\n\n\n"), "pas de ligne vide en trop");
                Assert.That(fixedConf, Does.EndWith("public_addr = 192.0.2.12\n"));
                Assert.That(CephConsistencyRules.Check(new CephConsistencyInput { Monmap = _Two, Conf = fixedConf }), Is.Empty, "réparé : plus d'écart");
            });
        }

        void Check_ShouldFindTheStaleSectionAndAddressOfTheLaboCase()
        {
            var issues = CephConsistencyRules.Check(new CephConsistencyInput { Monmap = _Two, Conf = LabConf });

            Assert.Multiple(() =>
            {
                Assert.That(issues, Has.Count.EqualTo(1));
                Assert.That(issues[0].Id, Is.EqualTo("conf"));
                Assert.That(issues[0].Kind, Is.EqualTo(CephIssueKind.ConfStale));
                Assert.That(issues[0].Repair, Is.EqualTo(CephRepairKind.ConfWrite));
                Assert.That(issues[0].Detail, Does.Contain("[mon.pve-demo3]").And.Contain("192.0.2.13"));
                Assert.That(issues[0].Blocks, Is.EquivalentTo(new[] { CephGesture.Setup, CephGesture.Osd, CephGesture.Unblock }), "tout geste Ceph attend une configuration cohérente");
            });
        }

        void ParseLayout_ShouldReadDirectoriesAndRunningServicesAndNeedTheEndMark()
        {
            const string output = "dir=mgr.pve-demo1\ndir=mon.pve-demo1\nactive=mon.pve-demo1\ndir=osd.4\nlayout-end\n";

            var layout = CephConsistencyRules.ParseLayout("pve-demo1", output);

            Assert.Multiple(() =>
            {
                Assert.That(layout.Read, Is.True);
                Assert.That(layout.Dirs, Is.EqualTo(new[] { "mgr.pve-demo1", "mon.pve-demo1", "osd.4" }));
                Assert.That(layout.Active, Is.EquivalentTo(new[] { "mon.pve-demo1" }));
                Assert.That(CephConsistencyRules.ParseLayout("pve-demo1", "dir=mon.pve-demo1\n").Read, Is.False, "lecture coupée : pas jugée");
                Assert.That(CephConsistencyRules.ParseLayout("pve-demo1", null).Read, Is.False);
            });
        }

        void CanRemoveMonitor_ShouldKeepTheQuorumAndAtLeastTwoMonitors()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CephConsistencyRules.CanRemoveMonitor(3, 2), Is.True, "2 sur 3 restent");
                Assert.That(CephConsistencyRules.CanRemoveMonitor(5, 4), Is.True);
                Assert.That(CephConsistencyRules.CanRemoveMonitor(3, 1), Is.False, "Ceph ne répond plus avec 1 sur 3");
                Assert.That(CephConsistencyRules.CanRemoveMonitor(2, 1), Is.False);
                Assert.That(CephConsistencyRules.CanRemoveMonitor(1, 1), Is.False, "le dernier moniteur ne se retire pas");
            });
        }

        void Hosts_ShouldReadIpv4FromEveryFormOfCephAddress()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CephConsistencyRules.HostOf("[v2:192.0.2.13:3300/0,v1:192.0.2.13:6789/0]"), Is.EqualTo("192.0.2.13"));
                Assert.That(CephConsistencyRules.HostOf("192.0.2.13:6789/0"), Is.EqualTo("192.0.2.13"));
                Assert.That(CephConsistencyRules.HostOf("v2:192.0.2.13:3300"), Is.EqualTo("192.0.2.13"));
                Assert.That(CephConsistencyRules.HostOf(null), Is.Null);
                Assert.That(CephConsistencyRules.Hosts("version 1.2.3.4.5"), Is.Empty, "pas une adresse");
            });
        }

        void Check_ShouldRefuseToRemoveWhenTheQuorumWouldNotHold()
        {
            var monmap = new[] { Mon("pve-demo1", "192.0.2.11", quorum: false), Mon("pve-demo2", "192.0.2.12", quorum: false), Mon("pve-demo3", "192.0.2.13") };
            var issues = CephConsistencyRules.Check(new CephConsistencyInput { Monmap = monmap, Layouts = [Layout("pve-demo1", [])] });

            Assert.Multiple(() =>
            {
                Assert.That(issues, Has.Count.EqualTo(1));
                Assert.That(issues[0].Repair, Is.EqualTo(CephRepairKind.None));
                Assert.That(issues[0].Detail, Does.Contain("pve-demo1"));
            });
        }

        void Check_ShouldBeSilentOnAConsistentClusterAndWhenTheMonmapIsNotRead()
        {
            var three = new[] { Mon("pve-demo1", "192.0.2.11"), Mon("pve-demo2", "192.0.2.12"), Mon("pve-demo3", "192.0.2.13") };

            Assert.Multiple(() =>
            {
                Assert.That(CephConsistencyRules.Check(new CephConsistencyInput { Monmap = three, Conf = LabConf }), Is.Empty);
                Assert.That(CephConsistencyRules.Check(new CephConsistencyInput { Monmap = [], Conf = LabConf }), Is.Empty, "monmap illisible : rien n'est affirmé");
                Assert.That(CephConsistencyRules.Check(new CephConsistencyInput { Monmap = _Two, Conf = null }), Is.Empty, "ceph.conf illisible");
            });
        }

        void StaleInConf_ShouldGiveWhatTheRepairRemoves()
        {
            var (sections, addresses) = CephConsistencyRules.StaleInConf(LabConf, _Two);

            Assert.Multiple(() =>
            {
                Assert.That(sections, Is.EqualTo(new[] { "pve-demo3" }));
                Assert.That(addresses, Is.EqualTo(new[] { "192.0.2.13" }));
                Assert.That(CephConsistencyRules.StaleInConf(LabConf, []), Is.EqualTo((Array.Empty<string>(), Array.Empty<string>())));
            });
        }

        void WithoutMonitors_ShouldKeepCrLfAndUnrelatedLinesUntouchedWhenNothingMatches()
        {
            var crlf = LabConf.Replace("\n", "\r\n", StringComparison.Ordinal);

            Assert.Multiple(() =>
            {
                Assert.That(CephConsistencyRules.WithoutMonitors(crlf, ["pve-demo3"], ["192.0.2.13"]), Does.Not.Contain("\n\n").And.Not.Contain("[mon.pve-demo3]").And.Contain("\r\n\tmon_host = 192.0.2.11 192.0.2.12\r\n"));
                Assert.That(CephConsistencyRules.WithoutMonitors(LabConf, ["autre"], ["10.0.0.1"]), Is.EqualTo(LabConf));
            });
        }

        void WithoutMonitors_ShouldHandleBracketedAddressesWithPorts()
        {
            const string conf = "[global]\n\tmon_host = [v2:192.0.2.11:3300,v1:192.0.2.11:6789] [v2:192.0.2.13:3300,v1:192.0.2.13:6789]\n";

            Assert.Multiple(() =>
            {
                Assert.That(CephConsistencyRules.ConfHosts(conf), Is.EqualTo(new[] { "192.0.2.11", "192.0.2.13" }));
                Assert.That(CephConsistencyRules.WithoutMonitors(conf, [], ["192.0.2.13"]), Is.EqualTo("[global]\n\tmon_host = [v2:192.0.2.11:3300,v1:192.0.2.11:6789]\n"));
            });
        }

        void Check_ShouldCallARunningManagerDoneEvenWhenItsDirectoryExists()
        {
            var input = new CephConsistencyInput { Monmap = _Two, Managers = [], Layouts = [Layout("pve-demo1", ["mgr.pve-demo1"], "mgr.pve-demo1")] };

            Assert.That(CephConsistencyRules.Check(input), Is.Empty, "il tourne : pas un écart");
        }

        void Check_ShouldNotJudgeANodeWhoseLayoutWasNotRead()
        {
            var input = new CephConsistencyInput { Monmap = _Two, Layouts = [new CephNodeLayout("pve-demo3", false, ["mon.pve-demo3"], new HashSet<string>())] };

            Assert.That(CephConsistencyRules.Check(input), Is.Empty);
        }
    }
}
