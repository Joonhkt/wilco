using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Page of a datacenter: summed specifications, VM ring, last night's backups, updates, nearest certificate,
///     HA resources, alerts of a node, place of a host in Ceph, 24 h curves, busiest VMs.
/// </summary>
[TestFixture]
public sealed class DatacenterSheetRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 15, 8, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Specs_WhenStatusesAreRead_ShouldAddCoresThreadsAndMemory", Specs_WhenStatusesAreRead_ShouldAddCoresThreadsAndMemory),
            ("Backups_ShouldCountLastNightSuccessesAndFailuresOnly", Backups_ShouldCountLastNightSuccessesAndFailuresOnly),
            ("NodeAlerts_ShouldKeepThisNodeInThisDatacenterCriticalFirst", NodeAlerts_ShouldKeepThisNodeInThisDatacenterCriticalFirst),
            ("HaResources_ShouldNameSortAndDefaultTriesToOne", HaResources_ShouldNameSortAndDefaultTriesToOne),
            ("Updates_ShouldListNodesPackagesKernelsAndReboots", Updates_ShouldListNodesPackagesKernelsAndReboots),
            ("Pie_ShouldCountRunningStoppedVmsAndContainersWithoutTemplates", Pie_ShouldCountRunningStoppedVmsAndContainersWithoutTemplates),
            ("MassStart_WhenAStoppedVmIsBusy_ShouldStartItAfterItsTaskButLeaveAMigrationOut", MassStart_WhenAStoppedVmIsBusy_ShouldStartItAfterItsTaskButLeaveAMigrationOut),
            ("HaTone_ShouldFollowRequestedAndCrmStates", HaTone_ShouldFollowRequestedAndCrmStates),
            ("MassPower_WhenAVmIsHibernated_ShouldStartItButLeaveBusyVmsAndTemplatesOut", MassPower_WhenAVmIsHibernated_ShouldStartItButLeaveBusyVmsAndTemplatesOut),
            ("Specs_WhenStatusIsNotReadYet_ShouldFallBackOnInventoryThreadsAndVersions", Specs_WhenStatusIsNotReadYet_ShouldFallBackOnInventoryThreadsAndVersions),
            ("Place_ShouldGiveSiteZoneOsdsAndRoles", Place_ShouldGiveSiteZoneOsdsAndRoles),
            ("InventoryParts_WhenTemplatesAndDocker_ShouldSplitTheObjectsThatTheCardCountsApart", InventoryParts_WhenTemplatesAndDocker_ShouldSplitTheObjectsThatTheCardCountsApart),
            ("TopCpu_WhenGuestsComeFromSeveralNodes_ShouldRankTheWholeDatacenter", TopCpu_WhenGuestsComeFromSeveralNodes_ShouldRankTheWholeDatacenter),
            ("Infos_WhenWarningsAndInfos_ShouldCountInfosThatAreNotPointsToCheck", Infos_WhenWarningsAndInfos_ShouldCountInfosThatAreNotPointsToCheck),
            ("Specs_WhenVersionsCrossTen_ShouldSortThemNaturally", Specs_WhenVersionsCrossTen_ShouldSortThemNaturally),
            ("""Arc_ShouldGiveTheFilledLengthAndTheCircumference (0.5, 16, "50.27 100.53")""", () => Arc_ShouldGiveTheFilledLengthAndTheCircumference(0.5, 16, "50.27 100.53")),
            ("""Arc_ShouldGiveTheFilledLengthAndTheCircumference (0, 16, "0 100.53")""", () => Arc_ShouldGiveTheFilledLengthAndTheCircumference(0, 16, "0 100.53")),
            ("""Arc_ShouldGiveTheFilledLengthAndTheCircumference (1.4, 10, "62.83 62.83")""", () => Arc_ShouldGiveTheFilledLengthAndTheCircumference(1.4, 10, "62.83 62.83")),
            ("CephSites_ShouldCountHostsBySiteMostPopulatedFirst", CephSites_ShouldCountHostsBySiteMostPopulatedFirst),
            ("Pie_WhenNoGuest_ShouldHaveAnEmptyRing", Pie_WhenNoGuest_ShouldHaveAnEmptyRing),
            ("NodeAlerts_WhenTheCardHasTheLiveUpdateCount_ShouldDropTheReportUpdateFinding", NodeAlerts_WhenTheCardHasTheLiveUpdateCount_ShouldDropTheReportUpdateFinding),
            ("NodeAlerts_WhenNoReport_ShouldBeEmpty", NodeAlerts_WhenNoReport_ShouldBeEmpty));

        void Specs_WhenStatusesAreRead_ShouldAddCoresThreadsAndMemory()
        {
            var specs = DatacenterSheetRules.Specs(
            [
                new NodeSpecs("pve1", 16L << 30, new NodeStatusDto { Cores = 4, Threads = 8, PveVersion = "9.0.10", KernelRelease = "6.14.8-2-pve" },
                    new NodeSubscriptionDto { Status = "notfound" }, [new NodeDiskDto { DevPath = "/dev/sda", Type = "ssd", Size = 100L << 30 }]),
                new NodeSpecs("pve2", 32L << 30, new NodeStatusDto { Cores = 8, Threads = 16, PveVersion = "9.0.11", KernelRelease = "6.14.8-2-pve" },
                    new NodeSubscriptionDto { Status = "notfound" }, null)
            ]);

            Assert.Multiple(() =>
            {
                Assert.That(specs.Nodes, Is.EqualTo(2));
                Assert.That(specs.Cores, Is.EqualTo(12));
                Assert.That(specs.Threads, Is.EqualTo(24));
                Assert.That(specs.MemTotal, Is.EqualTo(48L << 30));
                Assert.That(specs.PveVersions, Is.EqualTo(new[] { "9.0.11", "9.0.10" }), "la plus récente d'abord");
                Assert.That(specs.Kernels, Is.EqualTo(new[] { "6.14.8-2-pve" }));
                Assert.That(specs.SubscriptionsRead, Is.EqualTo(2));
                Assert.That(specs.Subscribed, Is.Zero);
                Assert.That(specs.Disks, Has.Count.EqualTo(1));
                Assert.That(specs.DisksRead, Is.EqualTo(1));
                Assert.That(specs.StatusRead, Is.EqualTo(2));
            });
        }

        void Backups_ShouldCountLastNightSuccessesAndFailuresOnly()
        {
            var guests = new[] { Guest(100, "running"), Guest(101, "running"), Guest(102, "running"), Guest(103, "running"), Guest(900, "stopped", template: true) };
            var statuses = new[]
            {
                new GuestBackupStatusDto { VmId = 100, LastBackup = _Now.AddHours(-6) },
                new GuestBackupStatusDto { VmId = 101, LastBackup = _Now.AddDays(-3), LastFailure = _Now.AddHours(-5) },
                new GuestBackupStatusDto { VmId = 102, LastBackup = _Now.AddHours(-4), LastFailure = _Now.AddHours(-6) },
                new GuestBackupStatusDto { VmId = 103, LastBackup = _Now.AddDays(-5) },
                new GuestBackupStatusDto { VmId = 900, LastBackup = _Now.AddHours(-2) },
                new GuestBackupStatusDto { VmId = 555, LastBackup = _Now.AddHours(-2) }
            };

            var night = DatacenterSheetRules.Backups(guests, statuses, _Now, TimeSpan.FromHours(24));

            Assert.Multiple(() =>
            {
                Assert.That(night.Done, Is.EqualTo(2), "100, et 102 dont l'échec précède la réussite");
                Assert.That(night.FailedIds, Is.EqualTo(new[] { 101 }));
                Assert.That(night.Expected, Is.EqualTo(3), "103 hors fenêtre, modèle et VM d'ailleurs exclus");
            });
        }

        void NodeAlerts_ShouldKeepThisNodeInThisDatacenterCriticalFirst()
        {
            var report = new HealthReportDto
            {
                Sections =
                [
                    new HealthSectionDto
                    {
                        Kind = HealthSectionKind.Datacenter, Id = "dc1", Name = "Labo",
                        Findings =
                        [
                            Finding(HealthSeverity.Warning, "RAM attribuée", "pve2"), Finding(HealthSeverity.Critical, "Disque plein", "pve2"),
                            Finding(HealthSeverity.Info, "Info", "pve2"), Finding(HealthSeverity.Warning, "Autre nœud", "pve1")
                        ]
                    },
                    new HealthSectionDto { Kind = HealthSectionKind.Datacenter, Id = "dc2", Name = "Prod", Findings = [Finding(HealthSeverity.Critical, "Ailleurs", "pve2")] }
                ]
            };

            Assert.That(DatacenterSheetRules.NodeAlerts(report, "dc1", "pve2").Select(f => f.Title), Is.EqualTo(new[] { "Disque plein", "RAM attribuée" }));
        }

        void HaResources_ShouldNameSortAndDefaultTriesToOne()
        {
            var views = DatacenterSheetRules.HaResources(
                [new HaResourceDto { Sid = "vm:105", VmId = 105, State = "started", MaxRestart = 3 }, new HaResourceDto { Sid = "ct:101", VmId = 101, State = "stopped" }],
                new Dictionary<int, string> { [105] = "lab-ha1" });

            Assert.Multiple(() =>
            {
                Assert.That(views.Select(v => v.Resource.VmId), Is.EqualTo(new[] { 101, 105 }));
                Assert.That(views[1].Name, Is.EqualTo("lab-ha1"));
                Assert.That(views[0].Name, Is.Null);
                Assert.That((views[1].MaxRestart, views[1].MaxRelocate), Is.EqualTo((3, DatacenterSheetRules.HaDefaultTries)));
                Assert.That(views[0].Tone, Is.EqualTo(OverviewTone.Neutral));
            });
        }

        void Updates_ShouldListNodesPackagesKernelsAndReboots()
        {
            var updates = DatacenterSheetRules.Updates(
            [
                Facts("pve10", pending: 3, kernel: true), Facts("pve2", pending: 0, reboot: true), Facts("pve1", pending: 5), Facts("pve3", pending: null)
            ]);

            Assert.Multiple(() =>
            {
                Assert.That(updates.Nodes, Is.EqualTo(new[] { "pve1", "pve10" }), "ordre naturel");
                Assert.That(updates.Packages, Is.EqualTo(8));
                Assert.That(updates.KernelNodes, Is.EqualTo(new[] { "pve10" }));
                Assert.That(updates.RebootNodes, Is.EqualTo(new[] { "pve2" }));
            });
        }

        void Pie_ShouldCountRunningStoppedVmsAndContainersWithoutTemplates()
        {
            var pie = DatacenterSheetRules.Pie(
            [
                Guest(100, "running"), Guest(101, "running"), Guest(102, "stopped"), Guest(200, "running", GuestType.Lxc),
                Guest(900, "stopped", template: true)
            ]);

            Assert.Multiple(() =>
            {
                Assert.That(pie, Is.EqualTo(new GuestPie(3, 1, 3, 1) { Templates = 1 }));
                Assert.That(pie.Total, Is.EqualTo(4));
                Assert.That(pie.Fraction, Is.EqualTo(0.75));
            });
        }

        void MassStart_WhenAStoppedVmIsBusy_ShouldStartItAfterItsTaskButLeaveAMigrationOut()
        {
            var plan = DatacenterSheetRules.MassStart(
            [
                Guest(100, "stopped"), Guest(101, "stopped") with { Lock = "backup" }, Guest(102, "stopped") with { Lock = "migrate" },
                Guest(103, "running"), Guest(900, "stopped", template: true)
            ]);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Guests.Select(g => g.VmId), Is.EqualTo(new[] { 100, 101 }), "la VM occupée est comprise");
                Assert.That(plan.Waiting.Select(g => g.VmId), Is.EqualTo(new[] { 101 }), "elle attend la fin de sa sauvegarde");
                Assert.That(plan.LeftOut.Select(g => g.VmId), Is.EqualTo(new[] { 102 }), "en migration : laissée de côté");
            });
        }

        void HaTone_ShouldFollowRequestedAndCrmStates()
        {
            var fautes = new List<string>();
            foreach (var (state, crm, expected) in HaTone_ShouldFollowRequestedAndCrmStatesCases)
            {
                try { Check(state, crm, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({state}, {crm}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string state, string? crm, OverviewTone expected)
            {
                Assert.That(DatacenterSheetRules.HaTone(new HaResourceDto { Sid = "vm:1", State = state, CrmState = crm }), Is.EqualTo(expected));
            }
        }

        void MassPower_WhenAVmIsHibernated_ShouldStartItButLeaveBusyVmsAndTemplatesOut()
        {
            var (stopped, running) = DatacenterSheetRules.MassPower(
            [
                Guest(100, "stopped"), Guest(101, "stopped") with { Lock = "suspended" }, Guest(102, "stopped") with { Lock = "backup" },
                Guest(103, "running"), Guest(104, "running") with { Lock = "migrate" }, Guest(900, "stopped", template: true)
            ]);

            Assert.Multiple(() =>
            {
                Assert.That(stopped.Select(g => g.VmId), Is.EqualTo(new[] { 100, 101 }), "VM hibernée : reprise par un démarrage");
                Assert.That(running.Select(g => g.VmId), Is.EqualTo(new[] { 103 }));
            });
        }

        void Specs_WhenStatusIsNotReadYet_ShouldFallBackOnInventoryThreadsAndVersions()
        {
            var specs = DatacenterSheetRules.Specs([new NodeSpecs("pve1", 8L << 30, null, null, null, "9.0.10", "6.14.8-2-pve", 6)]);

            Assert.Multiple(() =>
            {
                Assert.That(specs.Cores, Is.Zero);
                Assert.That(specs.Threads, Is.EqualTo(6));
                Assert.That(specs.PveVersions, Is.EqualTo(new[] { "9.0.10" }));
                Assert.That(specs.SubscriptionsRead, Is.Zero);
                Assert.That(specs.StatusRead, Is.Zero);
            });
        }

        void Place_ShouldGiveSiteZoneOsdsAndRoles()
        {
            var ceph = Ceph();

            Assert.Multiple(() =>
            {
                Assert.That(DatacenterSheetRules.Place(ceph, "pve1"), Is.EqualTo(new CephPlace("paris", "salle A", 2, true, true)));
                Assert.That(DatacenterSheetRules.Place(ceph, "pve3"), Is.EqualTo(new CephPlace("lyon", null, 1, false, true)));
                Assert.That(DatacenterSheetRules.Place(ceph, "pve9"), Is.Null);
                Assert.That(DatacenterSheetRules.Place(null, "pve1"), Is.Null);
            });
        }

        void InventoryParts_WhenTemplatesAndDocker_ShouldSplitTheObjectsThatTheCardCountsApart()
        {
            // The datacenter card says "2 VM / 3" (VM and CT, excluding templates); the "N objects" link adds templates and Docker: the detail says so.
            GuestSummary[] guests = [Guest(1, "running"), Guest(2, "stopped"), Guest(3, "running", GuestType.Lxc), Guest(4, "stopped", template: true)];
            var docker = new Dictionary<(string DatacenterId, int VmId), int> { [("dc1", 1)] = 4 };

            var parts = DatacenterSheetRules.InventoryParts(guests, docker);

            Assert.That((parts.Vms, parts.Lxc, parts.Templates, parts.Docker), Is.EqualTo((2, 1, 1, 4)));
            Assert.That(parts.Total, Is.EqualTo(DatacenterSheetRules.InventoryCount(guests, docker)).And.EqualTo(8));
            Assert.That(DatacenterSheetRules.GuestCounts(guests), Is.EqualTo((2, 1)), "la carte ne compte ni modèles ni Docker");
        }

        void TopCpu_WhenGuestsComeFromSeveralNodes_ShouldRankTheWholeDatacenter()
        {
            var guests = new[]
            {
                Guest(100, "running", node: "pve1") with { CpuCores = 2, CpuPeak = 0.9 },
                Guest(200, "running", node: "pve2") with { CpuCores = 4, CpuUsage = 0.1 },
                Guest(300, "running", node: "pve3") with { CpuCores = 8, CpuPeak = 0.5 }
            };

            Assert.That(NodePlanRules.TopCpu(guests, 2).Select(t => t.Guest.VmId), Is.EqualTo(new[] { 300, 100 }));
        }

        void Infos_WhenWarningsAndInfos_ShouldCountInfosThatAreNotPointsToCheck()
        {
            // Health: "2 warnings, 3 information items"; the page says "2 points to look at" and, next to it, the 3 information items that are not.
            var findings = new[] { Finding(HealthSeverity.Warning, "t", "n"), Finding(HealthSeverity.Warning, "t", "n"), Finding(HealthSeverity.Info, "t", "n"), Finding(HealthSeverity.Info, "t", "n"), Finding(HealthSeverity.Info, "t", "n") };

            Assert.That(DatacenterSheetRules.Points("dc1", findings, new Dictionary<string, double>()), Has.Count.EqualTo(2));
            Assert.That(DatacenterSheetRules.Infos(findings), Is.EqualTo(3));
        }

        void Specs_WhenVersionsCrossTen_ShouldSortThemNaturally() =>
            Assert.That(DatacenterSheetRules.Specs(
                    [new NodeSpecs("a", 0, null, null, null, "9.2.3"), new NodeSpecs("b", 0, null, null, null, "9.10.1")]).PveVersions,
                Is.EqualTo(new[] { "9.10.1", "9.2.3" }));

        void Arc_ShouldGiveTheFilledLengthAndTheCircumference(double fraction, double radius, string expected) =>
            Assert.That(DatacenterSheetRules.Arc(fraction, radius), Is.EqualTo(expected));

        void CephSites_ShouldCountHostsBySiteMostPopulatedFirst() =>
            Assert.That(DatacenterSheetRules.CephSites(Ceph()), Is.EqualTo(new[] { new SpecCount("paris", 2), new SpecCount("lyon", 1) }));

        void Pie_WhenNoGuest_ShouldHaveAnEmptyRing() => Assert.That(DatacenterSheetRules.Pie([]).Fraction, Is.Zero);

        void NodeAlerts_WhenTheCardHasTheLiveUpdateCount_ShouldDropTheReportUpdateFinding()
        {
            var report = new HealthReportDto
            {
                Sections =
                [
                    new HealthSectionDto
                    {
                        Kind = HealthSectionKind.Datacenter, Id = "dc1", Name = "Labo",
                        Findings = [Finding(HealthSeverity.Warning, "32 paquets", "pve2") with { Check = "node-updates" }, Finding(HealthSeverity.Warning, "RAM attribuée", "pve2") with { Check = "node-ram-assigned" }]
                    }
                ]
            };

            Assert.Multiple(() =>
            {
                Assert.That(DatacenterSheetRules.NodeAlerts(report, "dc1", "pve2", livePending: true).Select(f => f.Title), Is.EqualTo(new[] { "RAM attribuée" }));
                Assert.That(DatacenterSheetRules.NodeAlerts(report, "dc1", "pve2").Select(f => f.Title), Is.EqualTo(new[] { "32 paquets", "RAM attribuée" }), "sans compte en direct : gardée");
            });
        }

        void NodeAlerts_WhenNoReport_ShouldBeEmpty() => Assert.That(DatacenterSheetRules.NodeAlerts(null, "dc1", "pve1"), Is.Empty);
    }

    private static readonly (string state, string? crm, OverviewTone expected)[] HaTone_ShouldFollowRequestedAndCrmStatesCases =
    [
        ("started", "started", OverviewTone.Ok),
        ("started", null, OverviewTone.Ok),
        ("started", "migrate", OverviewTone.Warning),
        ("started", "error", OverviewTone.Alert),
        ("stopped", "fence", OverviewTone.Alert),
        ("disabled", "stopped", OverviewTone.Neutral),
    ];

    private static GuestSummary Guest(int id, string status, GuestType type = GuestType.Qemu, bool template = false, string node = "pve1") =>
        new() { DatacenterId = "dc1", DatacenterName = "Labo", VmId = id, Status = status, Type = type, IsTemplate = template, Node = node, Name = $"vm{id}" };

    private static NodeOverviewDto Facts(string name, int? pending, bool kernel = false, bool reboot = false) =>
        new()
        {
            Summary = new NodeSummary { DatacenterId = "dc1", DatacenterName = "Labo", Name = name, Status = "online" }, PendingUpdates = pending,
            KernelUpdatePending = kernel, RebootRequired = reboot
        };

    private static HealthFindingDto Finding(HealthSeverity severity, string title, string subject) =>
        new() { Severity = severity, Category = "Nœud", Title = title, Subject = subject };

    private static CephOverviewDto Ceph() => new()
    {
        Datacenter = new DatacenterRef("dc1", "Labo", DatacenterProtection.Test),
        Hosts =
        [
            new CephOsdHostDto { Name = "pve1", Site = "paris", Zone = "salle A", Osds = [Osd(0), Osd(1)] },
            new CephOsdHostDto { Name = "pve2", Site = "paris", Osds = [Osd(2)] },
            new CephOsdHostDto { Name = "pve3", Site = "lyon", Osds = [Osd(3)] }
        ],
        Monitors = [new CephMonDto { Name = "pve1", InQuorum = true }],
        Managers = new CephManagersDto { Active = "pve1", Standbys = ["pve3"] }
    };

    private static CephOsdDto Osd(int id) => new() { Id = id, Name = $"osd.{id}" };

    [Test]
    [SetUICulture("fr-FR")]
    public void PveVersions_ShouldGiveTheNodesVersionOrTheirRange()
    {
        Assert.Multiple(() =>
        {
            Assert.That(DatacenterSheetRules.PveVersions(["9.0.11", "9.0.10", "9.0.11", null], "9.0.10"), Is.EqualTo("9.0.10 à 9.0.11"));
            Assert.That(DatacenterSheetRules.PveVersions(["9.0.11", "9.0.11"], "9.0.10"), Is.EqualTo("9.0.11"), "les nœuds plutôt que le nœud d'entrée");
            Assert.That(DatacenterSheetRules.PveVersions(["9.0.9", "9.0.10"], null), Is.EqualTo("9.0.9 à 9.0.10"), "ordre des versions, pas du texte");
            Assert.That(DatacenterSheetRules.PveVersions([], "9.0.10"), Is.EqualTo("9.0.10"));
        });
    }
}
