using Entities.Models;
using Entities.Services;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Summary of a datacenter's page: points to look at, pill of the worst state, node labels and rings (IO delay), tiles,
///     HA of the specifications, correct core count, Backups tab.
/// </summary>
[TestFixture]
public sealed class DatacenterSheetSummaryTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 15, 8, 0, 0, TimeSpan.Zero);
    private static readonly Dictionary<string, double> _NoPromise = new(StringComparer.Ordinal);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Points_WhenHealthHasKnownChecks_ShouldKeepOnePointPerFindingAndRewordThem", Points_WhenHealthHasKnownChecks_ShouldKeepOnePointPerFindingAndRewordThem),
            ("PointCount_WhenHealthHasFindings_ShouldMatchTheSheetPoints", PointCount_WhenHealthHasFindings_ShouldMatchTheSheetPoints),
            ("InventoryCount_WhenAVmHostsDockerContainers_ShouldCountThemLikeTheInventory", InventoryCount_WhenAVmHostsDockerContainers_ShouldCountThemLikeTheInventory),
            ("WithoutBackup_WhenSomeVmsHaveNone_ShouldCountThoseTheInventoryLinkChecks", WithoutBackup_WhenSomeVmsHaveNone_ShouldCountThoseTheInventoryLinkChecks),
            ("GuestCounts_WhenANodeIsGiven_ShouldCountItsVmAndLxcWithoutTemplatesNorDocker", GuestCounts_WhenANodeIsGiven_ShouldCountItsVmAndLxcWithoutTemplatesNorDocker),
            ("InventoryCount_WhenANodeIsGiven_ShouldCountItsVmLxcAndTemplates", InventoryCount_WhenANodeIsGiven_ShouldCountItsVmLxcAndTemplates),
            ("Promised_WhenHealthMeasuredTheRatio_ShouldGiveItsNumberNotARecount", Promised_WhenHealthMeasuredTheRatio_ShouldGiveItsNumberNotARecount),
            ("GuestCounts_WhenTheDatacenterHasVmsLxcAndTemplates_ShouldCountVmAndLxcWithoutTemplates", GuestCounts_WhenTheDatacenterHasVmsLxcAndTemplates_ShouldCountVmAndLxcWithoutTemplates),
            ("VlanFigures_ShouldCountTheTaggedVlansAndSdnVnetsOfTheDatacenterOnly", VlanFigures_ShouldCountTheTaggedVlansAndSdnVnetsOfTheDatacenterOnly),
            ("BackupRows_WhenStatesDiffer_ShouldSortFailedNoneOldOk", BackupRows_WhenStatesDiffer_ShouldSortFailedNoneOldOk),
            ("IoRing_WhenIoWaitIsRead_ShouldScaleOnAHundredPercentAndWriteTenths", IoRing_WhenIoWaitIsRead_ShouldScaleOnAHundredPercentAndWriteTenths),
            ("Anchor_WhenTheSameKeyComesBack_ShouldGiveTheSameSafeId", Anchor_WhenTheSameKeyComesBack_ShouldGiveTheSameSafeId),
            ("Worst_WhenPointsExist_ShouldTakeTheHighestSeverity", Worst_WhenPointsExist_ShouldTakeTheHighestSeverity),
            ("RunningLabel_WhenOneOrSeveralAreStopped_ShouldNameOrCountThem", RunningLabel_WhenOneOrSeveralAreStopped_ShouldNameOrCountThem),
            ("Pie_WhenTemplatesAndStoppedGuests_ShouldMatchTheInventoryCount", Pie_WhenTemplatesAndStoppedGuests_ShouldMatchTheInventoryCount),
            ("CephNet_WhenReplicatedThreeTimes_ShouldDivideRawByThreeAndKeepTheShare", CephNet_WhenReplicatedThreeTimes_ShouldDivideRawByThreeAndKeepTheShare),
            ("Points_WhenTheSshScriptIsOld_ShouldCountTheNodesKeepTheBlockedFeaturesAndTheCheck", Points_WhenTheSshScriptIsOld_ShouldCountTheNodesKeepTheBlockedFeaturesAndTheCheck),
            ("HaText_WhenPve9HasRules_ShouldCountRulesAndResources", HaText_WhenPve9HasRules_ShouldCountRulesAndResources),
            ("LocalDisks_WhenLocalStorageHoldsOnlyIsoBackupsAndTemplates_ShouldNotCountIt", LocalDisks_WhenLocalStorageHoldsOnlyIsoBackupsAndTemplates_ShouldNotCountIt),
            ("Specs_WhenSocketsAreSeveral_ShouldCountTheCoresOnce", Specs_WhenSocketsAreSeveral_ShouldCountTheCoresOnce),
            ("Specs_WhenOneStatusIsMissing_ShouldNotGiveAPartialCoreCount", Specs_WhenOneStatusIsMissing_ShouldNotGiveAPartialCoreCount),
            ("LocalDisks_WhenSharedAndLocalStoragesMix_ShouldAddLocalOnesOnce", LocalDisks_WhenSharedAndLocalStoragesMix_ShouldAddLocalOnesOnce),
            ("NodeTags_WhenMasterPromisedAndRebootRequired_ShouldGiveThreeTagsAndWarn", NodeTags_WhenMasterPromisedAndRebootRequired_ShouldGiveThreeTagsAndWarn),
            ("Points_WhenAFindingIsCritical_ShouldComeFirst", Points_WhenAFindingIsCritical_ShouldComeFirst),
            ("Ring_WhenPeakIsKnown_ShouldWriteWholePercentAndMax", Ring_WhenPeakIsKnown_ShouldWriteWholePercentAndMax),
            ("Points_WhenCephHasAnErrorAndAWarning_ShouldKeepBoth", Points_WhenCephHasAnErrorAndAWarning_ShouldKeepBoth),
            ("Pie_ShouldCountContainersWithTheVmsButNeverTemplates", Pie_ShouldCountContainersWithTheVmsButNeverTemplates),
            ("IoRing_WhenAboveScaleOrUnknown_ShouldClampAndDash", IoRing_WhenAboveScaleOrUnknown_ShouldClampAndDash),
            ("NodeTone_WhenNodeIsOffline_ShouldAlert", NodeTone_WhenNodeIsOffline_ShouldAlert),
            ("Ring_WhenPeakIsBelowCurrent_ShouldKeepTheCurrent", Ring_WhenPeakIsBelowCurrent_ShouldKeepTheCurrent),
            ("CephNet_WhenRawOverStoredIsNotRound_ShouldKeepOneDecimalAndOneAtLeast (9_300L, 3_000L, 3.1)", () => CephNet_WhenRawOverStoredIsNotRound_ShouldKeepOneDecimalAndOneAtLeast(9_300L, 3_000L, 3.1)),
            ("CephNet_WhenRawOverStoredIsNotRound_ShouldKeepOneDecimalAndOneAtLeast (4_500L, 3_000L, 1.5)", () => CephNet_WhenRawOverStoredIsNotRound_ShouldKeepOneDecimalAndOneAtLeast(4_500L, 3_000L, 1.5)),
            ("CephNet_WhenRawOverStoredIsNotRound_ShouldKeepOneDecimalAndOneAtLeast (2_000L, 3_000L, 1.0)", () => CephNet_WhenRawOverStoredIsNotRound_ShouldKeepOneDecimalAndOneAtLeast(2_000L, 3_000L, 1.0)),
            ("CephNet_WhenAFigureIsMissing_ShouldGiveNothing (0L, 9L, 3L)", () => CephNet_WhenAFigureIsMissing_ShouldGiveNothing(0L, 9L, 3L)),
            ("CephNet_WhenAFigureIsMissing_ShouldGiveNothing (30L, 0L, 3L)", () => CephNet_WhenAFigureIsMissing_ShouldGiveNothing(30L, 0L, 3L)),
            ("CephNet_WhenAFigureIsMissing_ShouldGiveNothing (30L, 9L, 0L)", () => CephNet_WhenAFigureIsMissing_ShouldGiveNothing(30L, 9L, 0L)));

        void Points_WhenHealthHasKnownChecks_ShouldKeepOnePointPerFindingAndRewordThem()
        {
            // The Health count, one point per alert or warning (two nodes to reboot = two points), information items left out.
            var findings = new[]
            {
                Finding(HealthSeverity.Warning, "node-ram-assigned", "pve2 : 52 Go de RAM attribuée pour 46 Go (112 %)", "pve2"),
                Finding(HealthSeverity.Warning, "corosync-single-link", "Corosync : un seul lien", null),
                Finding(HealthSeverity.Warning, "ceph.osd_slow_ping_time", "disque lent : osd.5", null),
                Finding(HealthSeverity.Warning, "ceph-flags", "Flags posés : noout", null),
                Finding(HealthSeverity.Warning, "node-reboot", "pve3 : redémarrage requis", "pve3"),
                Finding(HealthSeverity.Warning, "node-reboot", "pve1 : redémarrage requis", "pve1"),
                Finding(HealthSeverity.Info, "ceph-noout", "noout", null)
            };

            var points = DatacenterSheetRules.Points("dc1", findings, new Dictionary<string, double> { ["pve2"] = 1.12 });

            Assert.That(points.Select(p => p.Title), Is.EqualTo(new[]
            {
                "RAM promise 112 %", "Corosync : un seul lien", "Ceph à surveiller", "Ceph à surveiller", "Noyau à redémarrer", "Noyau à redémarrer"
            }));
            Assert.Multiple(() =>
            {
                Assert.That(points[0].Note, Is.EqualTo("pve2 : plus de RAM donnée aux VM qu'il n'en a"));
                Assert.That(points[2].Note, Is.EqualTo("disque lent : osd.5"));
                Assert.That(points[2].Href, Is.EqualTo("/datacenters/dc1?tab=ceph"));
                Assert.That(points[4].Note, Is.EqualTo("pve3"));
                Assert.That(points[5].Note, Is.EqualTo("pve1"));
            });
        }

        void PointCount_WhenHealthHasFindings_ShouldMatchTheSheetPoints()
        {
            // Datacenter card, page and Health: same count (alerts and warnings of the block, information items left out).
            HealthFindingDto[] findings =
            [
                Finding(HealthSeverity.Critical, "storage-full", "plein", "local"), Finding(HealthSeverity.Warning, "node-reboot", "a", "pve1"),
                Finding(HealthSeverity.Warning, "node-reboot", "b", "pve2"), Finding(HealthSeverity.Info, "governor", "c", "pve1")
            ];
            HealthSectionDto[] sections =
            [
                new() { Kind = HealthSectionKind.Datacenter, Id = "dc1", Name = "Labo", Findings = findings },
                new() { Kind = HealthSectionKind.Pbs, Id = "pbs1", Name = "PBS", Findings = [Finding(HealthSeverity.Critical, "pbs-gc", "x", null)] }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(HealthOverview.PointCount(sections, "dc1"), Is.EqualTo(3));
                Assert.That(DatacenterSheetRules.Points("dc1", findings, _NoPromise), Has.Count.EqualTo(3));
            });
        }

        void InventoryCount_WhenAVmHostsDockerContainers_ShouldCountThemLikeTheInventory()
        {
            // "See the 19 objects" was shown for "23 in all · 16 VM · 2 templates · 1 LXC · 4 Docker" on arrival.
            var guests = new[] { Guest(1, "running") with { Node = "pve-01" }, Guest(2, "running") with { Node = "pve-02" } };
            DockerHostReadDto[] reads =
            [
                new() { DatacenterId = "dc1", VmId = 1, Containers = [Container("web"), Container("db") with { State = "exited" }] },
                new() { DatacenterId = "dc1", VmId = 2, Error = "SSH refusé", Containers = [Container("old")] },
                new() { DatacenterId = "dc2", VmId = 1, Containers = [Container("ailleurs")] }
            ];
            var docker = InventoryDockerRules.CountByVm(reads);

            Assert.Multiple(() =>
            {
                Assert.That(DatacenterSheetRules.InventoryCount(guests, docker), Is.EqualTo(4), "2 VM et 2 conteneurs, arrêtés compris ; hôte illisible : aucun");
                Assert.That(DatacenterSheetRules.InventoryCount(guests, docker, "pve-01"), Is.EqualTo(3));
                Assert.That(DatacenterSheetRules.InventoryCount(guests, docker, "pve-02"), Is.EqualTo(1));
            });
        }

        void WithoutBackup_WhenSomeVmsHaveNone_ShouldCountThoseTheInventoryLinkChecks()
        {
            var guests = new[]
            {
                Guest(100, "running"), Guest(101, "stopped"), Guest(102, "stopped", template: true), Guest(103, "running"), Guest(104, "running"),
                Guest(105, "running") with { Tags = ["nobackup"] }
            };
            GuestBackupStatusDto[] statuses =
            [
                new() { VmId = 100, LastBackup = _Now }, new() { VmId = 104, LastBackup = _Now.AddDays(-8) }
            ];

            var count = DatacenterSheetRules.WithoutBackup(guests, new DatacenterBackupsDto { Guests = statuses }, _Now, maxAgeDays: 7);

            Assert.Multiple(() =>
            {
                Assert.That(count, Is.EqualTo(2), "103 jamais sauvegardée, 104 depuis 8 jours ; ni arrêtée, ni modèle, ni nobackup");
                Assert.That(count, Is.EqualTo(InventoryPresetRules.Missing(guests, new DatacenterBackupsDto { Guests = statuses }, _Now, 7).Count));
            });
        }

        void GuestCounts_WhenANodeIsGiven_ShouldCountItsVmAndLxcWithoutTemplatesNorDocker()
        {
            // Nodes tab: the pill of each card says "N VM · Y LXC"; templates left out, Docker absent (not an object of the node).
            var guests = new[]
            {
                Guest(1, "running") with { Node = "pve-01" }, Guest(2, "stopped") with { Node = "pve-01" }, Guest(3, "running") with { Node = "pve-02" },
                Guest(4, "stopped", template: true) with { Node = "pve-01" }, Guest(5, "running") with { Node = "pve-01", Type = GuestType.Lxc },
                Guest(6, "stopped", template: true) with { Node = "pve-01", Type = GuestType.Lxc }
            };

            Assert.Multiple(() =>
            {
                Assert.That(DatacenterSheetRules.GuestCounts(guests, "pve-01"), Is.EqualTo((2, 1)));
                Assert.That(DatacenterSheetRules.GuestCounts(guests, "pve-02"), Is.EqualTo((1, 0)));
                Assert.That(DatacenterSheetRules.GuestCounts(guests, "pve-03"), Is.EqualTo((0, 0)));
                Assert.That(DatacenterSheetRules.InventoryCount(guests, node: "pve-01"), Is.EqualTo(5), "le lien vers l'Inventaire garde son compte");
            });
        }

        void InventoryCount_WhenANodeIsGiven_ShouldCountItsVmLxcAndTemplates()
        {
            var guests = new[]
            {
                Guest(1, "running") with { Node = "pve-01" }, Guest(2, "stopped") with { Node = "pve-02" },
                Guest(3, "stopped", template: true) with { Node = "pve-01" }, Guest(4, "running") with { Node = "pve-01", Type = GuestType.Lxc }
            };

            Assert.Multiple(() =>
            {
                Assert.That(DatacenterSheetRules.InventoryCount(guests), Is.EqualTo(4), "les modèles comptent");
                Assert.That(DatacenterSheetRules.InventoryCount(guests, node: "pve-01"), Is.EqualTo(3));
                Assert.That(DatacenterSheetRules.InventoryCount(guests, node: "pve-03"), Is.Zero);
                Assert.That(AppLinks.NodeInventory("dc 1", "pve-01"), Is.EqualTo("/inventory?dc=dc%201&node=pve-01"));
            });
        }

        void Promised_WhenHealthMeasuredTheRatio_ShouldGiveItsNumberNotARecount()
        {
            // Health: "pve2: promised RAM 113%"; the page said 126% (recomputed at that moment) under the same alert.
            var findings = new[]
            {
                Finding(HealthSeverity.Warning, "node-ram-assigned", "pve2 : RAM promise 113 %", "pve2") with { Value = 1.13 },
                Finding(HealthSeverity.Warning, "node-reboot", "pve3 : redémarrage requis", "pve3") with { Value = 2 }
            };

            var promised = DatacenterSheetRules.Promised(findings);

            Assert.Multiple(() =>
            {
                Assert.That(promised, Is.EqualTo(new Dictionary<string, double> { ["pve2"] = 1.13 }));
                Assert.That(DatacenterSheetRules.Points("dc1", findings, promised)[0].Title, Is.EqualTo("RAM promise 113 %"), "le chiffre de la Santé");
            });
        }

        void GuestCounts_WhenTheDatacenterHasVmsLxcAndTemplates_ShouldCountVmAndLxcWithoutTemplates()
        {
            var guests = new[]
            {
                Guest(1, "running"), Guest(2, "stopped"), Guest(3, "stopped", template: true),
                Guest(4, "running") with { Type = GuestType.Lxc }, Guest(5, "stopped", template: true) with { Type = GuestType.Lxc }
            };

            Assert.Multiple(() =>
            {
                Assert.That(DatacenterSheetRules.GuestCounts(guests), Is.EqualTo((2, 1)));
                Assert.That(AppLinks.Inventory("dc 1", InventoryType.Vm), Is.EqualTo("/inventory?dc=dc%201&type=vm"));
                Assert.That(AppLinks.Inventory("dc1", InventoryType.Lxc), Is.EqualTo("/inventory?dc=dc1&type=lxc"));
            });
        }

        void VlanFigures_ShouldCountTheTaggedVlansAndSdnVnetsOfTheDatacenterOnly()
        {
            var vlans = new[]
            {
                Vlan("dc1", 82, vnet: "vdmz"), Vlan("dc1", 100), Vlan("dc1", 1000, vnet: "v1000"), Vlan("dc1", null, bridge: "vmbr0"), Vlan("dc1", null, vnet: "vlab"),
                Vlan("dc2", 82, vnet: "vdmz"), Vlan("dc2", 5)
            };

            Assert.Multiple(() =>
            {
                Assert.That(DatacenterSheetRules.VlanFigures(vlans, "dc1"), Is.EqualTo((3, 2)), "sans VLAN et VNet sans tag : pas comptés");
                Assert.That(DatacenterSheetRules.VlanFigures(vlans, "dc2"), Is.EqualTo((2, 1)));
                Assert.That(DatacenterSheetRules.VlanFigures(vlans, "dc3"), Is.EqualTo((0, 0)));
            });
        }

        void BackupRows_WhenStatesDiffer_ShouldSortFailedNoneOldOk()
        {
            var guests = new[] { Guest(1, "running"), Guest(2, "running"), Guest(3, "running"), Guest(4, "running") };
            var statuses = new[]
            {
                new GuestBackupStatusDto { VmId = 1, LastBackup = _Now.AddHours(-2) },
                new GuestBackupStatusDto { VmId = 2, LastBackup = _Now.AddDays(-3), LastFailure = _Now.AddHours(-5) },
                new GuestBackupStatusDto { VmId = 3, LastBackup = _Now.AddDays(-3) }
            };

            var rows = DatacenterSheetRules.BackupRows(guests, statuses, _Now, TimeSpan.FromHours(24));

            Assert.That(rows.Select(r => (r.Guest.VmId, r.State)),
                Is.EqualTo(new[] { (2, GuestBackupState.Failed), (4, GuestBackupState.None), (3, GuestBackupState.Old), (1, GuestBackupState.Ok) }));
        }

        void IoRing_WhenIoWaitIsRead_ShouldScaleOnAHundredPercentAndWriteTenths()
        {
            var ring = DatacenterSheetRules.IoRing(0.004, 0.021);

            Assert.Multiple(() =>
            {
                Assert.That(ring.Fraction, Is.EqualTo(0.004).Within(1e-9));
                Assert.That(ring.Peak, Is.EqualTo(0.021).Within(1e-9));
                Assert.That(ring.Value, Is.EqualTo("0,4"));
                Assert.That(ring.PeakText, Is.EqualTo("max 2,1"));
            });
        }

        void Anchor_WhenTheSameKeyComesBack_ShouldGiveTheSameSafeId()
        {
            var first = HealthOverview.Anchor("dc-a/storage-full/cob-pbs1");
            Assert.Multiple(() =>
            {
                Assert.That(first, Is.EqualTo(HealthOverview.Anchor("dc-a/storage-full/cob-pbs1")), "stable d'une exécution à l'autre");
                Assert.That(first, Does.Match("^pt-[0-9a-f]{8}$"), "sûr dans un id HTML");
                Assert.That(first, Is.Not.EqualTo(HealthOverview.Anchor("dc-a/storage-full/cob-pbs")));
                Assert.That(HealthOverview.Anchor(null), Is.Null);
            });
        }

        void Worst_WhenPointsExist_ShouldTakeTheHighestSeverity()
        {
            var warning = new SheetPoint("bi-clock", HealthSeverity.Warning, "a", null, null);
            var critical = warning with { Severity = HealthSeverity.Critical };

            Assert.Multiple(() =>
            {
                Assert.That(DatacenterSheetRules.Worst([]), Is.EqualTo(new SheetWorst(null, "tout va bien")));
                Assert.That(DatacenterSheetRules.Worst([warning]), Is.EqualTo(new SheetWorst(HealthSeverity.Warning, "1 point à voir")));
                Assert.That(DatacenterSheetRules.Worst([warning, critical]), Is.EqualTo(new SheetWorst(HealthSeverity.Critical, "2 points à voir")));
            });
        }

        void RunningLabel_WhenOneOrSeveralAreStopped_ShouldNameOrCountThem()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DatacenterSheetRules.RunningLabel([Guest(1, "running")]), Is.EqualTo("VM et LXC en marche"));
                Assert.That(DatacenterSheetRules.RunningLabel([Guest(1, "running"), Guest(2, "stopped") with { Name = "old-demo1" }]),
                    Is.EqualTo("VM et LXC en marche · éteinte : old-demo1"));
                Assert.That(DatacenterSheetRules.RunningLabel([Guest(2, "stopped"), Guest(3, "stopped"), Guest(4, "stopped", template: true)]),
                    Is.EqualTo("VM et LXC en marche · 2 éteintes · 1 modèle"));
            });
        }

        void Pie_WhenTemplatesAndStoppedGuests_ShouldMatchTheInventoryCount()
        {
            // The figures diverged (Datacenter 13 / 25 against Inventory 17 + 12 out of 31); running + stopped + templates = VMs and LXC of the Inventory.
            GuestSummary[] guests = [Guest(1, "running"), Guest(2, "stopped"), Guest(3, "paused"), Guest(4, "stopped", template: true)];
            var pie = DatacenterSheetRules.Pie(guests);
            var counts = InventoryFigures.Count(guests, _ => null);
            Assert.Multiple(() =>
            {
                Assert.That((pie.Running, pie.Stopped, pie.Templates), Is.EqualTo((1, 2, 1)));
                Assert.That(pie.Total + pie.Templates, Is.EqualTo(counts.Total));
                Assert.That(pie.Running, Is.EqualTo(counts.Running));
            });
        }

        void CephNet_WhenReplicatedThreeTimes_ShouldDivideRawByThreeAndKeepTheShare()
        {
            var net = DatacenterSheetRules.CephNet(new CephCapacityDto { Total = 30 * _Tio, Used = 9 * _Tio, Stored = 3 * _Tio })!;

            Assert.Multiple(() =>
            {
                Assert.That(net.Replication, Is.EqualTo(3));
                Assert.That((net.Used, net.Total), Is.EqualTo((3 * _Tio, 10 * _Tio)));
                Assert.That((double)net.Used / net.Total, Is.EqualTo(0.3).Within(1e-9), "même part utilisée que le brut");
            });
        }

        void Points_WhenTheSshScriptIsOld_ShouldCountTheNodesKeepTheBlockedFeaturesAndTheCheck()
        {
            // "Old SSH script on 3 nodes", what is blocked under it, "Update" on the point.
            var finding = Finding(HealthSeverity.Warning, NodeSshScriptRules.HealthCheck, "titre", null) with
            {
                Detail = "Bloqué : x", Items = [new() { Label = "pve1" }, new() { Label = "pve2" }, new() { Label = "pve3" }]
            };

            var point = DatacenterSheetRules.Points("dc1", [finding], _NoPromise).Single();

            Assert.That((point.Title, point.Note, point.Icon, point.Check), Is.EqualTo((NodeSshScriptRules.PointTitle(3), "Bloqué : x", "bi-key", NodeSshScriptRules.HealthCheck)));
        }

        void HaText_WhenPve9HasRules_ShouldCountRulesAndResources()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DatacenterSheetRules.HaText([new HaPlacementDto { Name = "r1", Kind = "node-affinity" }], 1), Is.EqualTo("1 règle · 1 ressource"));
                Assert.That(DatacenterSheetRules.HaText([], 0), Is.EqualTo("0 règle · 0 ressource"));
                Assert.That(DatacenterSheetRules.HaText([new HaPlacementDto { Name = "g1" }], 3), Is.EqualTo("1 groupe · 3 ressources"));
            });
        }

        void LocalDisks_WhenLocalStorageHoldsOnlyIsoBackupsAndTemplates_ShouldNotCountIt()
        {
            var storages = new[]
            {
                Storage("local", "pve1", 28, 100, content: "iso,backup,vztmpl"), Storage("local-lvm", "pve1", 4, 40, content: "images,rootdir"),
                Storage("dirvm", "pve1", 2, 20, content: "vztmpl, images")
            };

            Assert.That(DatacenterSheetRules.LocalDisks(storages), Is.EqualTo((6L, 60L)), "seuls les stockages de disques de VM/CT comptent");
        }

        void Specs_WhenSocketsAreSeveral_ShouldCountTheCoresOnce()
        {
            var specs = DatacenterSheetRules.Specs(
            [
                new NodeSpecs("pve1", 0, new NodeStatusDto { Sockets = 2, Cores = 16, Threads = 32 }, null, null),
                new NodeSpecs("pve2", 0, new NodeStatusDto { Sockets = 6, Cores = 6, Threads = 6 }, null, null)
            ]);

            Assert.That((specs.Cores, specs.Threads), Is.EqualTo((22, 38)));
            Assert.That(LoadCapacityRules.PhysicalCores(new NodeHardwareSpecs { Cpu = new NodeCpuSpecs { Sockets = 6, Cores = 6, Threads = 6 } }), Is.EqualTo(6), "capacity report");
        }

        void Specs_WhenOneStatusIsMissing_ShouldNotGiveAPartialCoreCount()
        {
            var specs = DatacenterSheetRules.Specs(
            [
                new NodeSpecs("pve1", 0, new NodeStatusDto { Sockets = 1, Cores = 4, Threads = 4 }, null, null),
                new NodeSpecs("pve2", 0, null, null, null, Threads: 8)
            ]);

            Assert.That((specs.Cores, specs.Threads), Is.EqualTo((0, 12)));
        }

        void LocalDisks_WhenSharedAndLocalStoragesMix_ShouldAddLocalOnesOnce()
        {
            var storages = new[]
            {
                Storage("local", "pve1", 1, 10), Storage("local", "pve2", 2, 20), Storage("local", "pve2", 2, 20), Storage("ceph", "pve1", 50, 100, shared: true)
            };

            Assert.That(DatacenterSheetRules.LocalDisks(storages), Is.EqualTo((3L, 30L)));
        }

        void NodeTags_WhenMasterPromisedAndRebootRequired_ShouldGiveThreeTagsAndWarn()
        {
            var node = Node("pve2") with { HaMaster = true, RebootRequired = true };

            var tags = DatacenterSheetRules.NodeTags(node, 1.12);

            Assert.That(tags.Select(t => t.Text), Is.EqualTo(new[] { "maître HA", "promise 112 %", "noyau à redémarrer" }));
            Assert.That(DatacenterSheetRules.NodeTone(node, tags), Is.EqualTo(OverviewTone.Warning));
        }

        void Points_WhenAFindingIsCritical_ShouldComeFirst()
        {
            var points = DatacenterSheetRules.Points("dc1",
                [Finding(HealthSeverity.Warning, "node-reboot", "x", "pve1"), Finding(HealthSeverity.Critical, "storage-full", "local-lvm plein", "local-lvm")],
                _NoPromise);

            Assert.That(points.Select(p => p.Title), Is.EqualTo(new[] { "local-lvm plein", "Noyau à redémarrer" }));
        }

        void Ring_WhenPeakIsKnown_ShouldWriteWholePercentAndMax()
        {
            var ring = DatacenterSheetRules.Ring(0.61, 0.66);

            Assert.That(ring, Is.EqualTo(new SheetRing(0.61, 0.66, "61", "max 66")));
            Assert.That(DatacenterSheetRules.Ring(0.5, null).PeakText, Is.Null);
        }

        void Points_WhenCephHasAnErrorAndAWarning_ShouldKeepBoth()
        {
            var points = DatacenterSheetRules.Points("dc1",
                [Finding(HealthSeverity.Warning, "ceph-flags", "flags", null), Finding(HealthSeverity.Critical, "ceph-osd", "2 OSD down", null)], _NoPromise);

            Assert.That(points.Select(p => (p.Title, p.Note)), Is.EqualTo(new[] { ("Ceph en erreur", "2 OSD down"), ("Ceph à surveiller", "flags") }));
        }

        void Pie_ShouldCountContainersWithTheVmsButNeverTemplates()
        {
            var pie = DatacenterSheetRules.Pie([Guest(1, "running"), Guest(2, "running") with { Type = GuestType.Lxc }, Guest(3, "stopped") with { Type = GuestType.Lxc },
                Guest(4, "running", template: true)]);

            Assert.That(pie, Is.EqualTo(new GuestPie(2, 1, 1, 2) { Templates = 1 }), "tuile « En marche » : VM et conteneurs, 2 / 3");
        }

        void IoRing_WhenAboveScaleOrUnknown_ShouldClampAndDash()
        {
            Assert.That(DatacenterSheetRules.IoRing(1.5, null).Fraction, Is.EqualTo(1));
            Assert.That(DatacenterSheetRules.IoRing(null, null).Value, Is.EqualTo("—"));
        }

        void NodeTone_WhenNodeIsOffline_ShouldAlert() =>
            Assert.That(DatacenterSheetRules.NodeTone(Node("pve1") with { Summary = Node("pve1").Summary with { Status = "offline" } }, []),
                Is.EqualTo(OverviewTone.Alert));

        void Ring_WhenPeakIsBelowCurrent_ShouldKeepTheCurrent() =>
            Assert.That(DatacenterSheetRules.Ring(0.4, 0.3).Peak, Is.EqualTo(0.4));

        void CephNet_WhenRawOverStoredIsNotRound_ShouldKeepOneDecimalAndOneAtLeast(long used, long stored, double expected) =>
            Assert.That(DatacenterSheetRules.CephNet(new CephCapacityDto { Total = 30_000, Used = used, Stored = stored })!.Replication, Is.EqualTo(expected));

        void CephNet_WhenAFigureIsMissing_ShouldGiveNothing(long total, long used, long stored) =>
            Assert.That(DatacenterSheetRules.CephNet(new CephCapacityDto { Total = total, Used = used, Stored = stored }), Is.Null);
    }

    private static DockerContainerDto Container(string name) => new() { Id = name, Name = name, Image = "nginx", State = "running", Status = "Up 2 hours" };

    private static NetworkVlanDto Vlan(string dc, int? tag, string? vnet = null, string? bridge = null) =>
        new() { DatacenterId = dc, Tag = tag, Vnet = vnet, Bridge = bridge, Name = tag is null ? "sans VLAN" : $"VLAN {tag}", Color = "#fff", Firewall = "" };

    private const long _Tio = 1L << 40;

    private static HealthFindingDto Finding(HealthSeverity severity, string check, string title, string? subject) =>
        new() { Severity = severity, Category = "Nœud", Title = title, Check = check, Subject = subject, Link = $"/link/{check}" };

    private static GuestSummary Guest(int id, string status, bool template = false) =>
        new() { DatacenterId = "dc1", DatacenterName = "Labo", VmId = id, Status = status, IsTemplate = template, Node = "pve1", Name = $"vm{id}" };

    private static NodeOverviewDto Node(string name) =>
        new() { Summary = new NodeSummary { DatacenterId = "dc1", DatacenterName = "Labo", Name = name, Status = "online" } };

    private static StorageSummary Storage(string name, string node, long used, long total, bool shared = false, string content = "images,rootdir") =>
        new() { DatacenterId = "dc1", Storage = name, Node = node, Used = used, Total = total, Shared = shared, Active = true, Content = content };
}
