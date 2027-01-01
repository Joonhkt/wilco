using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Removing a node from the cluster (pure core): steps depending on the node state (online, dead), the only refusals (quorum, Ceph too small,
///     SSH key), quorum line, cleanups (HA, storage.cfg, replications), hosting of a dead node's VMs, "guest-confs" output, node that runs
///     the commands, retyped name.
/// </summary>
[TestFixture]
[SetCulture("fr-FR")]
[SetUICulture("fr-FR")]
public sealed class NodeRemovalRulesTests
{
    /// <summary>pve3 online in a 3-node cluster, two VMs to move, two OSDs and one monitor, HA group "prod", no QDevice.</summary>
    private static NodeRemovalFacts Online() => new()
    {
        DatacenterId = "lab", Node = "pve3", Online = true, ClusterNodes = 3, OnlineOthers = 2, Quorate = true, QDevice = QDeviceState.Absent,
        Runner = "pve1",
        Guests =
        [
            new NodeRemovalGuest { VmId = 101, Name = "web-demo2", Running = true, Target = "pve1" },
            new NodeRemovalGuest { VmId = 102, Name = "app-demo1", Running = true, Target = "pve2" }
        ],
        Ha = [new NodeRemovalHaEntry("prod", false, "pve1:1,pve2:1,pve3:2")],
        Ceph = new NodeRemovalCeph
        {
            Installed = true, Osds = [5, 4], Monitor = true, Manager = true, HostsAfter = 3, OsdsAfter = 6, MaxPoolSize = 3, BiggestPool = "ceph-vm",
            Monitors = 4, MonitorsInQuorum = 4, MonitorInQuorum = true, ManagersAfter = 1
        }
    };

    /// <summary>The same node, dead: one VM on shared storage, one on local disk.</summary>
    private static NodeRemovalFacts Dead() => Online() with
    {
        Online = false,
        Guests =
        [
            new NodeRemovalGuest { VmId = 102, Name = "web1", Target = "pve1" },
            new NodeRemovalGuest { VmId = 111, Name = "db1", LocalStorages = ["local-lvm"] }
        ],
        Ceph = new NodeRemovalCeph()
    };

    private static IReadOnlyList<NodeRemovalStepKind> Kinds(NodeRemovalFacts facts) => NodeRemovalRules.Steps(facts).Select(s => s.Kind).ToList();

    [Test]
    public void Targets_WhenTheNodeIsOnline_ShouldNameEverythingTheJobChanges()
    {
        var facts = Online() with
        {
            Guests = [.. Online().Guests, new NodeRemovalGuest { VmId = 201, Type = GuestType.Lxc, Target = "pve1", HaManaged = true }],
            Ha = [new NodeRemovalHaEntry("prod", false, "pve1:1,pve3:2"), new NodeRemovalHaEntry("alone", false, "pve3"), new NodeRemovalHaEntry("near", true, "pve3,pve1")],
            HaResources = [new NodeRemovalHaResource("vm:101", "prod"), new NodeRemovalHaResource("vm:150", "alone"), new NodeRemovalHaResource("vm:151", "prod")],
            Storages = [new NodeRemovalStorage("fast", "pve3"), new NodeRemovalStorage("other", "pve1")],
            Replications = [new NodeRemovalReplication("150-0", "pve1", "pve3"), new NodeRemovalReplication("101-0", "pve3", "pve1")]
        };

        Assert.That(NodeRemovalRules.Plan(facts).Targets, Is.EqualTo(new[]
        {
            "nodes/pve3", "qemu/101", "qemu/102", "lxc/201", "resources/vm:101", "resources/ct:201", "resources/vm:150", "groups/prod", "groups/alone", "rules/near", "osd/4",
            "osd/5", "storage/fast", "replication/150-0"
        }));
    }

    [Test]
    public void Targets_WhenTheNodeIsDead_ShouldNameTheHaResourceOfALostVmOnly()
    {
        var facts = Dead() with { Ha = [], HaResources = [new NodeRemovalHaResource("vm:102", null), new NodeRemovalHaResource("vm:111", null)] };

        Assert.That(NodeRemovalRules.Targets(facts), Is.EqualTo(new[] { "nodes/pve3", "qemu/102", "qemu/111", "resources/vm:111" }));
    }

    [TestCase(true, true)]
    [TestCase(false, false)]
    public void Refusals_WhenMoreObjectsThanAPasskeyCanName_ShouldAskToMoveVmsFirst(bool passkey, bool refused)
    {
        var facts = Online() with
        {
            Passkey = passkey, Guests = [.. Enumerable.Range(100, PasskeyPlan.MaxTargets).Select(id => new NodeRemovalGuest { VmId = id, Target = "pve1" })]
        };

        Assert.That(NodeRemovalRules.Refusals(facts), refused ? Has.One.Contains(" 100 ") : Is.Empty);
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Steps_WhenTheNodeIsOnline_ShouldFollowTheMockupOrderWithHaFirst", Steps_WhenTheNodeIsOnline_ShouldFollowTheMockupOrderWithHaFirst),
            ("RunningConflict_WhenAClusterOperationRuns_ShouldBlockLikeTheOtherWayRound", RunningConflict_WhenAClusterOperationRuns_ShouldBlockLikeTheOtherWayRound),
            ("WithoutNode_ShouldDropOnlyThatNodeAndKeepPriorities", WithoutNode_ShouldDropOnlyThatNodeAndKeepPriorities),
            ("ChooseRunner_ShouldPreferAnOnlineJoinedNodeWhoseScriptKnowsTheRemovalCommands", ChooseRunner_ShouldPreferAnOnlineJoinedNodeWhoseScriptKnowsTheRemovalCommands),
            ("Steps_WhenTheNodeIsDead_ShouldRecoverSharedVmsNameTheLostOnesAndSkipTheShutdown", Steps_WhenTheNodeIsDead_ShouldRecoverSharedVmsNameTheLostOnesAndSkipTheShutdown),
            ("ConfigStep_WhenStorageCfgOrReplicationsUnreadable_ShouldWarnInsteadOfNothingToClean", ConfigStep_WhenStorageCfgOrReplicationsUnreadable_ShouldWarnInsteadOfNothingToClean),
            ("Steps_WhenGuestsAreAContainerAStoppedVmOrATemplate_ShouldSayLiveOnlyForARunningVm", Steps_WhenGuestsAreAContainerAStoppedVmOrATemplate_ShouldSayLiveOnlyForARunningVm),
            ("Refusals_WhenCephWouldHaveTooFewHostsOrOsds_ShouldRefuse", Refusals_WhenCephWouldHaveTooFewHostsOrOsds_ShouldRefuse),
            ("StorageChanges_ShouldRemoveAStorageOnlyOnThatNodeAndShortenTheOthers", StorageChanges_ShouldRemoveAStorageOnlyOnThatNodeAndShortenTheOthers),
            ("RecoverTargets_ShouldSpreadTheVmsOnTheNodeWithTheMostFreeMemory", RecoverTargets_ShouldSpreadTheVmsOnTheNodeWithTheMostFreeMemory),
            ("CephTooSmall_WhenTheNodeIsTheLastOfItsSiteOnASitesRule_ShouldRefuse", CephTooSmall_WhenTheNodeIsTheLastOfItsSiteOnASitesRule_ShouldRefuse),
            ("Refusals_WhenNoNodeCanRunTheCommandsOrADeadNodeIsUnreadable_ShouldSayWhy", Refusals_WhenNoNodeCanRunTheCommandsOrADeadNodeIsUnreadable_ShouldSayWhy),
            ("ParseGuestConfs_ShouldReadEachConfigurationAndIgnoreNoise", ParseGuestConfs_ShouldReadEachConfigurationAndIgnoreNoise),
            ("Steps_WhenADeadNodeCarriedAMonitor_ShouldLeaveItToTheTraces", Steps_WhenADeadNodeCarriedAMonitor_ShouldLeaveItToTheTraces),
            ("Refusals_WhenVmsHaAndCephRemain_ShouldBeEmpty", Refusals_WhenVmsHaAndCephRemain_ShouldBeEmpty),
            ("Refusals_WhenTheQuorumWouldBeLost_ShouldRefuse", Refusals_WhenTheQuorumWouldBeLost_ShouldRefuse),
            ("ReplicationsToDrop_ShouldTakeThoseToTheNodeAndForADeadNodeThoseFromIt", ReplicationsToDrop_ShouldTakeThoseToTheNodeAndForADeadNodeThoseFromIt),
            ("Refusals_WhenOnlyOneNodeIsLeftOrTheClusterHasNoQuorum_ShouldRefuse", Refusals_WhenOnlyOneNodeIsLeftOrTheClusterHasNoQuorum_ShouldRefuse),
            ("QuorumRefusal_WhenTheStopAloneWouldLoseTheQuorum_ShouldRefuseAnOnlineNodeOnly", QuorumRefusal_WhenTheStopAloneWouldLoseTheQuorum_ShouldRefuseAnOnlineNodeOnly),
            ("Refusals_WhenAConnectedQDeviceKeepsTheVote_ShouldAllowTheRemoval", Refusals_WhenAConnectedQDeviceKeepsTheVote_ShouldAllowTheRemoval),
            ("ConfigStep_ShouldListWhatIsCleaned", ConfigStep_ShouldListWhatIsCleaned),
            ("Steps_WhenAVmHasNowhereToGo_ShouldWarnOnTheMoveStep", Steps_WhenAVmHasNowhereToGo_ShouldWarnOnTheMoveStep),
            ("Steps_WhenNothingIsOnTheNode_ShouldKeepOnlyTheClusterSteps", Steps_WhenNothingIsOnTheNode_ShouldKeepOnlyTheClusterSteps),
            ("""IsConfirmed_ShouldNeedTheNameIgnoringCase ("pve3", true)""", () => IsConfirmed_ShouldNeedTheNameIgnoringCase("pve3", true)),
            ("""IsConfirmed_ShouldNeedTheNameIgnoringCase ("  pve3 ", true)""", () => IsConfirmed_ShouldNeedTheNameIgnoringCase("  pve3 ", true)),
            ("""IsConfirmed_ShouldNeedTheNameIgnoringCase ("PVE3", true)""", () => IsConfirmed_ShouldNeedTheNameIgnoringCase("PVE3", true)),
            ("""IsConfirmed_ShouldNeedTheNameIgnoringCase ("pve", false)""", () => IsConfirmed_ShouldNeedTheNameIgnoringCase("pve", false)),
            ("IsConfirmed_ShouldNeedTheNameIgnoringCase (null, false)", () => IsConfirmed_ShouldNeedTheNameIgnoringCase(null, false)));

        void Steps_WhenTheNodeIsOnline_ShouldFollowTheMockupOrderWithHaFirst()
        {
            var steps = NodeRemovalRules.Steps(Online());

            Assert.Multiple(() =>
            {
                Assert.That(steps.Select(s => s.Kind), Is.EqualTo(new[]
                {
                    NodeRemovalStepKind.Ha, NodeRemovalStepKind.MoveGuests, NodeRemovalStepKind.Ceph, NodeRemovalStepKind.Config, NodeRemovalStepKind.Shutdown,
                    NodeRemovalStepKind.Delnode, NodeRemovalStepKind.Traces
                }), "la HA d'abord : sinon un groupe qui préfère le nœud y ramènerait ses VM");
                Assert.That(steps[0].Detail, Does.Contain("« prod »"));
                Assert.That(steps[1].Detail, Does.Contain("web-demo2 → pve1 (à chaud)").And.Contain("app-demo1 → pve2 (à chaud)"));
                Assert.That(steps[1].Note, Is.EqualTo("2 VM"));
                Assert.That(steps[2].Detail, Does.Contain("osd.4\nosd.5"));
                Assert.That(steps[3].Detail, Is.EqualTo("Rien à nettoyer"));
                Assert.That(steps[4].Label, Is.EqualTo("Éteindre pve3"));
                Assert.That(steps[5].Label, Is.EqualTo("pvecm delnode pve3"));
                Assert.That(steps[5].Detail, Does.Contain("depuis pve1"));
                Assert.That(steps[6].Detail, Does.Contain("/etc/pve/nodes/pve3"));
                Assert.That(steps.All(s => s.Warning is null), Is.True);
            });
        }

        void RunningConflict_WhenAClusterOperationRuns_ShouldBlockLikeTheOtherWayRound()
        {
            string[] table =
            [
                ToolIds.NodeAdd,
                ToolIds.ClusterCertificates,
                ToolIds.ClusterNodeScripts,
                ToolIds.NodeRemove,
                ToolIds.Maintenance,
                ToolIds.CephOsd,
                ToolIds.Evacuate,
                ToolIds.ReturnGuests,
                ToolIds.Rebalance,
                ToolIds.Migration,
            ];
            var fautes = new List<string>();
            foreach (var tool in table)
                try { RunningConflict_WhenAClusterOperationRuns_ShouldBlockLikeTheOtherWayRoundCas(tool); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"{tool} : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void WithoutNode_ShouldDropOnlyThatNodeAndKeepPriorities()
        {
            (string? nodes, string? expected)[] table =
            [
                ("pve1:1,pve2:1,pve3:2", "pve1:1,pve2:1"),
                ("pve3", null),
                ("pve3:2", null),
                ("pve1,pve3", "pve1"),
                ("pve1, pve30", "pve1,pve30"),
                (null, null),
            ];
            var fautes = new List<string>();
            foreach (var (nodes, expected) in table)
                try { WithoutNode_ShouldDropOnlyThatNodeAndKeepPrioritiesCas(nodes, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({nodes}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void ChooseRunner_ShouldPreferAnOnlineJoinedNodeWhoseScriptKnowsTheRemovalCommands()
        {
            (string, bool)[] nodes = [("pve1", true), ("pve2", true), ("pve3", false)];

            Assert.Multiple(() =>
            {
                Assert.That(NodeRemovalRules.ChooseRunner("pve3", nodes, true, new Dictionary<string, int?> { ["pve1"] = 9, ["pve2"] = 10 }),
                    Is.EqualTo(("pve2", (string?)null)), "script à jour d'abord");
                Assert.That(NodeRemovalRules.ChooseRunner("pve3", nodes, true, new Dictionary<string, int?> { ["pve1"] = 9 }).Runner, Is.EqualTo("pve1"),
                    "mis à jour par la clé avant la commande");
                Assert.That(NodeRemovalRules.ChooseRunner("pve3", nodes, false, new Dictionary<string, int?>()).Problem, Does.Contain("Intégrations"));
                Assert.That(NodeRemovalRules.ChooseRunner("pve3", nodes, true, new Dictionary<string, int?> { ["pve3"] = 10 }).Runner, Is.Null,
                    "jamais le nœud retiré");
                Assert.That(NodeRemovalRules.ChooseRunner("pve3", nodes, true, new Dictionary<string, int?> { ["pve1"] = 1 }).Problem,
                    Does.Contain("réinstaller"));
            });
        }

        void Steps_WhenTheNodeIsDead_ShouldRecoverSharedVmsNameTheLostOnesAndSkipTheShutdown()
        {
            var steps = NodeRemovalRules.Steps(Dead());
            var lost = steps.Single(s => s.Kind == NodeRemovalStepKind.DropLost);

            Assert.Multiple(() =>
            {
                Assert.That(steps.Select(s => s.Kind), Is.EqualTo(new[]
                {
                    NodeRemovalStepKind.Ha, NodeRemovalStepKind.RecoverGuests, NodeRemovalStepKind.DropLost, NodeRemovalStepKind.Config, NodeRemovalStepKind.Delnode,
                    NodeRemovalStepKind.Traces
                }));
                Assert.That(steps[1].Detail, Does.Contain("web1 → pve1"));
                Assert.That(lost.Warning, Is.EqualTo("db1 (local-lvm)"), "nommée sur la page avant de lancer");
                Assert.That(lost.Note, Is.EqualTo("1 VM"));
            });
        }

        void ConfigStep_WhenStorageCfgOrReplicationsUnreadable_ShouldWarnInsteadOfNothingToClean()
        {
            var storagesUnread = NodeRemovalRules.Steps(Online() with { Storages = null }).Single(s => s.Kind == NodeRemovalStepKind.Config);
            var bothUnread = NodeRemovalRules.Steps(Online() with { Storages = null, Replications = null }).Single(s => s.Kind == NodeRemovalStepKind.Config);
            var replicationsUnread = NodeRemovalRules.Steps(Online() with { Storages = [new NodeRemovalStorage("zfs-nvme", "pve3")], Replications = null })
                .Single(s => s.Kind == NodeRemovalStepKind.Config);

            Assert.Multiple(() =>
            {
                Assert.That(storagesUnread.Warning, Is.EqualTo("storage.cfg illisible"));
                Assert.That(storagesUnread.Detail, Is.Null, "pas de « Rien à nettoyer » sur une lecture ratée");
                Assert.That(bothUnread.Warning, Does.Contain("storage.cfg illisible").And.Contain("réplications illisibles"));
                Assert.That(replicationsUnread.Detail, Is.EqualTo("stockage zfs-nvme retiré"));
                Assert.That(replicationsUnread.Warning, Is.EqualTo("réplications illisibles"));
            });
        }

        void Steps_WhenGuestsAreAContainerAStoppedVmOrATemplate_ShouldSayLiveOnlyForARunningVm()
        {
            var facts = Online() with
            {
                Guests =
                [
                    new NodeRemovalGuest { VmId = 101, Name = "vm", Type = GuestType.Qemu, Running = true, Target = "pve1" },
                    new NodeRemovalGuest { VmId = 102, Name = "ct", Type = GuestType.Lxc, Running = true, Target = "pve1" },
                    new NodeRemovalGuest { VmId = 103, Name = "off", Type = GuestType.Qemu, Target = "pve2" },
                    new NodeRemovalGuest { VmId = 104, Name = "tpl", Type = GuestType.Qemu, Template = true, Target = "pve2" }
                ]
            };

            var move = NodeRemovalRules.Steps(facts).Single(s => s.Kind == NodeRemovalStepKind.MoveGuests);

            Assert.That(move.Detail, Does.Contain("vm → pve1 (à chaud)").And.Contain("ct → pve1 (redémarrage)").And.Contain("tpl → pve2"));
        }

        void Refusals_WhenCephWouldHaveTooFewHostsOrOsds_ShouldRefuse()
        {
            var hosts = Online() with { Ceph = Online().Ceph with { HostsAfter = 2 } };
            var osds = Online() with { Ceph = Online().Ceph with { OsdsAfter = 2 } };
            var unreadable = Online() with { Ceph = new NodeRemovalCeph { Installed = true, Error = "timeout" } };

            Assert.Multiple(() =>
            {
                Assert.That(NodeRemovalRules.Refusals(hosts), Is.EqualTo(new[] { "Ceph trop petit sans pve3 : 3 copies (pool ceph-vm), nœuds avec OSD restants : 2" }));
                Assert.That(NodeRemovalRules.Refusals(osds), Is.EqualTo(new[] { "Ceph trop petit sans pve3 : 2 OSD pour 3 copies (pool ceph-vm)" }));
                Assert.That(NodeRemovalRules.Refusals(unreadable), Is.EqualTo(new[] { "Ceph illisible : timeout" }));
                Assert.That(NodeRemovalRules.CephTooSmall(Online().Ceph with { Osds = [] }, "pve3"), Is.Null, "aucun OSD sur le nœud : rien ne bouge");
            });
        }

        void StorageChanges_ShouldRemoveAStorageOnlyOnThatNodeAndShortenTheOthers()
        {
            var changes = NodeRemovalRules.StorageChanges(
            [
                new NodeRemovalStorage("zfs-nvme", "pve3"), new NodeRemovalStorage("local-zfs", "pve1,pve3"),
                new NodeRemovalStorage("zfs-fast", "pve1"), new NodeRemovalStorage("nfs", null)
            ], "pve3");

            Assert.That(changes, Is.EqualTo(new[]
            {
                new NodeRemovalStorageChange("local-zfs", false, "pve1"), new NodeRemovalStorageChange("zfs-nvme", true, null)
            }));
        }

        void RecoverTargets_ShouldSpreadTheVmsOnTheNodeWithTheMostFreeMemory()
        {
            var targets = NodeRemovalRules.RecoverTargets([(101, 8L << 30), (102, 4L << 30), (103, 4L << 30)], [("pve1", 10L << 30), ("pve2", 9L << 30)]);

            Assert.Multiple(() =>
            {
                Assert.That(targets[101], Is.EqualTo("pve1"), "la plus grosse d'abord, sur le plus libre");
                Assert.That(targets[102], Is.EqualTo("pve2"));
                Assert.That(targets[103], Is.EqualTo("pve2"));
                Assert.That(NodeRemovalRules.RecoverTargets([(101, 1)], []), Is.Empty, "aucun nœud en ligne");
            });
        }

        void CephTooSmall_WhenTheNodeIsTheLastOfItsSiteOnASitesRule_ShouldRefuse()
        {
            var last = Online().Ceph with { Site = "paris", SiteHostsAfter = 0, SitesRule = true };

            Assert.Multiple(() =>
            {
                Assert.That(NodeRemovalRules.CephTooSmall(last, "pve3"),
                    Does.Contain("« Sites »"));
                Assert.That(NodeRemovalRules.CephTooSmall(last with { SiteHostsAfter = 1 }, "pve3"), Is.Null, "un autre nœud du site garde sa copie");
                Assert.That(NodeRemovalRules.CephTooSmall(last with { SitesRule = false }, "pve3"), Is.Null, "aucun pool réparti entre les sites");
            });
        }

        void Refusals_WhenNoNodeCanRunTheCommandsOrADeadNodeIsUnreadable_ShouldSayWhy()
        {
            var noRunner = Online() with { Runner = null, RunnerProblem = "Clé SSH de maintenance à créer (Intégrations)" };
            var unreadable = Dead() with { Guests = [], GuestsError = "nœud injoignable" };

            Assert.Multiple(() =>
            {
                Assert.That(NodeRemovalRules.Refusals(noRunner), Is.EqualTo(new[] { "Clé SSH de maintenance à créer (Intégrations)" }));
                Assert.That(NodeRemovalRules.Steps(noRunner).Single(s => s.Kind == NodeRemovalStepKind.Delnode).Warning, Is.EqualTo(noRunner.RunnerProblem));
                Assert.That(NodeRemovalRules.Refusals(unreadable), Is.EqualTo(new[] { "VM de pve3 illisibles : nœud injoignable" }), "VM perdues à nommer avant de lancer");
            });
        }

        void ParseGuestConfs_ShouldReadEachConfigurationAndIgnoreNoise()
        {
            const string output = "conf=qemu 102\nname: web1\nscsi0: ceph-vm:vm-102-disk-0,size=32G\nconf-end\nbruit\nconf=lxc 201\r\nhostname: ct1\r\nrootfs: local-lvm:vm-201-disk-0\r\nconf-end\nconf=autre 1\nconf-end\n";

            var confs = NodeRemovalRules.ParseGuestConfs(output);

            Assert.Multiple(() =>
            {
                Assert.That(confs.Select(c => (c.VmId, c.Type)), Is.EqualTo(new[] { (102, GuestType.Qemu), (201, GuestType.Lxc) }));
                Assert.That(confs[0].Config["scsi0"], Is.EqualTo("ceph-vm:vm-102-disk-0,size=32G"));
                Assert.That(confs[1].Config["rootfs"], Is.EqualTo("local-lvm:vm-201-disk-0"));
            });
        }

        void Steps_WhenADeadNodeCarriedAMonitor_ShouldLeaveItToTheTraces()
        {
            var facts = Dead() with { Ceph = Online().Ceph with { Osds = [4] } };
            var steps = NodeRemovalRules.Steps(facts);

            Assert.Multiple(() =>
            {
                Assert.That(steps.Single(s => s.Kind == NodeRemovalStepKind.Ceph).Detail,
                    Does.Contain("OSD sorti, rééquilibrage attendu, puis purgé : osd.4"));
                Assert.That(steps.Single(s => s.Kind == NodeRemovalStepKind.Traces).Detail, Does.EndWith("bucket CRUSH, mon, mgr"));
            });
        }

        void Refusals_WhenVmsHaAndCephRemain_ShouldBeEmpty()
        {
            var plan = NodeRemovalRules.Plan(Online());

            Assert.Multiple(() =>
            {
                Assert.That(plan.Refusals, Is.Empty, "VM, HA et Ceph ne bloquent plus : le script s'en charge");
                Assert.That(plan.Ready, Is.True);
                Assert.That(plan.Quorum, Does.Contain("2 votes sur 2").And.Contain("gardé"));
            });
        }

        void Refusals_WhenTheQuorumWouldBeLost_ShouldRefuse()
        {
            var plan = NodeRemovalRules.Plan(Online() with { OnlineOthers = 1 });

            Assert.Multiple(() =>
            {
                Assert.That(plan.Refusals, Is.EqualTo(new[] { "Quorum perdu sans pve3 (1 vote sur 2) : rallumer un autre nœud d'abord" }));
                Assert.That(plan.Quorum, Does.Contain("1 vote sur 2").And.Contain("perdu"));
                Assert.That(plan.Ready, Is.False);
            });
        }

        void ReplicationsToDrop_ShouldTakeThoseToTheNodeAndForADeadNodeThoseFromIt()
        {
            NodeRemovalReplication[] jobs = [new("100-0", "pve1", "pve3"), new("105-0", "pve3", "pve2"), new("107-0", "pve1", "pve2")];

            Assert.Multiple(() =>
            {
                Assert.That(NodeRemovalRules.ReplicationsToDrop(jobs, "pve3", online: true).Select(j => j.Id), Is.EqualTo(new[] { "100-0" }),
                    "une migration fait suivre le job de la VM");
                Assert.That(NodeRemovalRules.ReplicationsToDrop(jobs, "pve3", online: false).Select(j => j.Id), Is.EqualTo(new[] { "100-0", "105-0" }));
            });
        }

        void Refusals_WhenOnlyOneNodeIsLeftOrTheClusterHasNoQuorum_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeRemovalRules.Refusals(Online() with { ClusterNodes = 1, OnlineOthers = 0 }), Is.EqualTo(new[] { "Dernier nœud du cluster" }));
                Assert.That(NodeRemovalRules.Refusals(Online() with { Quorate = false }), Is.EqualTo(new[] { "Cluster sans quorum : pvecm delnode le demande" }));
                Assert.That(NodeRemovalRules.Refusals(Online() with { QDevice = QDeviceState.Unknown }), Has.Count.EqualTo(1));
            });
        }

        void QuorumRefusal_WhenTheStopAloneWouldLoseTheQuorum_ShouldRefuseAnOnlineNodeOnly()
        {
            var four = Online() with { ClusterNodes = 4, OnlineOthers = 2 };
            var heavy = Online() with { Votes = new NodeRemovalVotes(2, 2, 2) };
            Assert.Multiple(() =>
            {
                Assert.That(NodeRemovalRules.QuorumRefusal(Online()), Is.Null);
                Assert.That(NodeRemovalRules.QuorumRefusal(Online() with { ClusterNodes = 2, OnlineOthers = 1 }), Does.Contain("pvecm expected 1"), "1 vote of 2");
                Assert.That(NodeRemovalRules.QuorumRefusal(four), Does.StartWith("Arrêter pve3"), "one already off: 2 votes of 4");
                Assert.That(NodeRemovalRules.QuorumRefusal(heavy), Does.StartWith("Arrêter pve3"), "2 votes of 4");
                Assert.That(NodeRemovalRules.QuorumRefusal(four with { Online = false }), Is.Null, "already off");
                Assert.That(NodeRemovalRules.QuorumRefusal(Online() with { Quorate = null }), Is.Not.Null, "unreadable");
            });
        }

        void Refusals_WhenAConnectedQDeviceKeepsTheVote_ShouldAllowTheRemoval()
        {
            var facts = Online() with { ClusterNodes = 2, OnlineOthers = 1, QDevice = QDeviceState.Connected };

            Assert.Multiple(() =>
            {
                Assert.That(NodeRemovalRules.VotesAfter(facts), Is.EqualTo((2, 2)));
                Assert.That(NodeRemovalRules.Refusals(facts), Is.Empty);
            });
        }

        void ConfigStep_ShouldListWhatIsCleaned()
        {
            var facts = Online() with
            {
                Storages = [new NodeRemovalStorage("zfs-nvme", "pve3")], Replications = [new NodeRemovalReplication("100-0", "pve1", "pve3")]
            };

            Assert.That(NodeRemovalRules.Steps(facts).Single(s => s.Kind == NodeRemovalStepKind.Config).Detail,
                Does.Contain("réplication 100-0"));
        }

        void Steps_WhenAVmHasNowhereToGo_ShouldWarnOnTheMoveStep()
        {
            var facts = Online() with { Guests = [new NodeRemovalGuest { VmId = 103, Name = "big", Running = true, Problem = "pas assez de RAM" }] };

            var move = NodeRemovalRules.Steps(facts).Single(s => s.Kind == NodeRemovalStepKind.MoveGuests);

            Assert.That(move.Warning, Does.Contain("Sans accueil : big"));
        }

        void Steps_WhenNothingIsOnTheNode_ShouldKeepOnlyTheClusterSteps()
        {
            var facts = Dead() with { Guests = [], Ha = [], Ceph = new NodeRemovalCeph() };

            Assert.That(Kinds(facts), Is.EqualTo(new[] { NodeRemovalStepKind.Config, NodeRemovalStepKind.Delnode, NodeRemovalStepKind.Traces }));
        }

        void IsConfirmed_ShouldNeedTheNameIgnoringCase(string? typed, bool expected) =>
            Assert.That(NodeRemovalRules.IsConfirmed(typed, "pve3"), Is.EqualTo(expected));
    }

    private static void WithoutNode_ShouldDropOnlyThatNodeAndKeepPrioritiesCas(string? nodes, string? expected) =>
        Assert.That(NodeRemovalRules.WithoutNode(nodes, "pve3"), Is.EqualTo(expected));

    private static void RunningConflict_WhenAClusterOperationRuns_ShouldBlockLikeTheOtherWayRoundCas(string tool)
    {
        var running = new JobDto
        {
            Id = "j1", Tool = tool, Title = "En cours", DatacenterId = "dc", DatacenterName = "Labo", RequestedBy = "demo", State = JobState.Running
        };

        Assert.Multiple(() =>
        {
            Assert.That(NodeRemovalRules.RunningConflict([running], "dc"), Is.Not.Null);
            Assert.That(NodeRemovalRules.RunningConflict([running with { State = JobState.Ok }], "dc"), Is.Null, "fini");
            Assert.That(NodeRemovalRules.RunningConflict([running], "autre"), Is.Null, "autre datacenter");
        });
    }

    // ------------------------------------------------------------------ qualification R2

    [Test]
    public void Refusals_WhenABackupJobIsPinnedToTheNode_ShouldNameIt()
    {
        var refusals = NodeRemovalRules.Refusals(Online() with { PinnedBackups = ["nightly-node"] });
        Assert.That(refusals, Has.Some.Contains("nightly-node"));
    }

    [Test]
    public void Refusals_WhenBackupJobsAreUnreadable_ShouldRefuse()
    {
        Assert.That(NodeRemovalRules.Refusals(Online() with { PinnedBackups = null }), Has.Some.EqualTo(Messages.NodeRemoval_BackupsUnreadable));
    }

    [Test]
    public void Lost_WhenTheLocalDiskHasAReplicaOnAnOnlineNode_ShouldBeFalse()
    {
        var replicated = new NodeRemovalGuest { VmId = 150, Name = "erp", Type = GuestType.Qemu, LocalStorages = ["local-zfs"], Copies = [new MoveReason(MoveCodes.CopyDoubtful, true, new Dictionary<string, string>())] };
        Assert.Multiple(() =>
        {
            Assert.That(replicated.Lost, Is.False);
            Assert.That((replicated with { Copies = [] }).Lost, Is.True);
        });
    }
}
