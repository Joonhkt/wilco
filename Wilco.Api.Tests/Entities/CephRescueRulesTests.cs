using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>First-level Ceph troubleshooting: reading of "ceph-diag", classification of the cause on typical logs.</summary>
[TestFixture]
public sealed class CephRescueRulesTests
{
    /// <summary>Typical log: osd.4 of pve-demo1 started before quorum, then blocked by systemd.</summary>
    private const string LabOsd4 =
        """
        unit=ceph-osd@4.service
        ActiveState=failed
        SubState=failed
        Result=start-limit-hit
        journal-begin
        Oct 24 15:02:11 pve-demo1 systemd[1]: Starting ceph-osd@4.service - Ceph object storage daemon osd.4...
        Oct 24 15:02:11 pve-demo1 systemd[1]: Started ceph-osd@4.service - Ceph object storage daemon osd.4.
        Oct 24 15:02:41 pve-demo1 ceph-osd[1511]: 2026-10-24T15:02:41.120+0200 7f1c8a3b2a40 -1 monclient: get_monmap_and_config failed
        Oct 24 15:02:41 pve-demo1 ceph-osd[1511]: failed to fetch mon config (--no-mon-config to skip)
        Oct 24 15:02:41 pve-demo1 systemd[1]: ceph-osd@4.service: Main process exited, code=exited, status=1/FAILURE
        Oct 24 15:02:41 pve-demo1 systemd[1]: ceph-osd@4.service: Failed with result 'exit-code'.
        Oct 24 15:02:51 pve-demo1 systemd[1]: ceph-osd@4.service: Scheduled restart job, restart counter is at 3.
        Oct 24 15:02:51 pve-demo1 systemd[1]: ceph-osd@4.service: Start request repeated too quickly.
        Oct 24 15:02:51 pve-demo1 systemd[1]: ceph-osd@4.service: Failed with result 'start-limit-hit'.
        Oct 24 15:02:51 pve-demo1 systemd[1]: Failed to start ceph-osd@4.service - Ceph object storage daemon osd.4.
        journal-end
        """;

    private const string QuorumOnly =
        """
        ActiveState=failed
        SubState=failed
        Result=exit-code
        journal-begin
        Oct 24 15:02:41 pve-demo1 ceph-osd[1511]: failed to fetch mon config (--no-mon-config to skip)
        Oct 24 15:02:41 pve-demo1 systemd[1]: ceph-osd@6.service: Main process exited, code=exited, status=1/FAILURE
        journal-end
        """;

    private const string DiskGone =
        """
        ActiveState=failed
        SubState=failed
        Result=start-limit-hit
        journal-begin
        Oct 24 09:12:03 pve-demo2 ceph-osd[2210]: 2026-10-24T09:12:03.311+0200 7f1c8a3b2a40 -1 bluestore(/var/lib/ceph/osd/ceph-8/block) _open_bdev open got: (2) No such file or directory
        Oct 24 09:12:03 pve-demo2 ceph-osd[2210]: 2026-10-24T09:12:03.311+0200 7f1c8a3b2a40 -1  ** ERROR: unable to open OSD superblock on /var/lib/ceph/osd/ceph-8: (2) No such file or directory
        Oct 24 09:12:03 pve-demo2 systemd[1]: ceph-osd@8.service: Start request repeated too quickly.
        journal-end
        """;

    private const string KeyGone =
        """
        ActiveState=failed
        SubState=failed
        Result=exit-code
        journal-begin
        Oct 24 09:12:03 pve-demo2 ceph-osd[2210]: 2026-10-24T09:12:03.311+0200 7f1c8a3b2a40 -1 monclient(hunting): handle_auth_bad_method server allowed_methods [2] but i only support [2]
        Oct 24 09:12:03 pve-demo2 ceph-osd[2210]: failed to fetch mon config (--no-mon-config to skip)
        journal-end
        """;

    private const string MonitorProbing =
        """
        ActiveState=active
        SubState=running
        Result=success
        journal-begin
        Oct 24 15:02:30 pve-demo3 ceph-mon[1203]: 2026-10-24T15:02:30.511+0200 7f9b2a1c4640  1 mon.pve-demo3@0(probing) e3 _ms_dispatch not ready for session
        journal-end
        """;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Rebuild_ShouldReadDegradedPercentAndStopAtHealthOk", Rebuild_ShouldReadDegradedPercentAndStopAtHealthOk),
            ("IsService_ShouldAcceptOnlyWhatTheScriptAccepts", IsService_ShouldAcceptOnlyWhatTheScriptAccepts),
            ("Parse_WhenLabOutput_ShouldReadStatesAndJournal", Parse_WhenLabOutput_ShouldReadStatesAndJournal),
            ("Classify_WhenMonitorIsProbing_ShouldBeOtherAndSayOutOfQuorum", Classify_WhenMonitorIsProbing_ShouldBeOtherAndSayOutOfQuorum),
            ("HasQuorum_ShouldNeedAStrictMajorityOfMonitors", HasQuorum_ShouldNeedAStrictMajorityOfMonitors),
            ("Classify_WhenLabCase_ShouldBeBlockedBySystemdAfterTheQuorumFailure", Classify_WhenLabCase_ShouldBeBlockedBySystemdAfterTheQuorumFailure),
            ("HealthChecks_ShouldBeTheOnesOfTheHealthPage", HealthChecks_ShouldBeTheOnesOfTheHealthPage),
            ("Classify_WhenDiskIsGone_ShouldNotBeUnblockableEvenIfSystemdBlocked", Classify_WhenDiskIsGone_ShouldNotBeUnblockableEvenIfSystemdBlocked),
            ("Failing_ShouldListDownOsdsAndMonitorsOutOfQuorumOnly", Failing_ShouldListDownOsdsAndMonitorsOutOfQuorumOnly),
            ("Classify_WhenKeyIsRefused_ShouldBeKeyRefusedBeforeTheQuorumMessage", Classify_WhenKeyIsRefused_ShouldBeKeyRefusedBeforeTheQuorumMessage),
            ("SplitByMaintenance_WhenTheNodeIsInMaintenance_ShouldKeepItsDownServicesOutOfTheDiagnosis", SplitByMaintenance_WhenTheNodeIsInMaintenance_ShouldKeepItsDownServicesOutOfTheDiagnosis),
            ("Unit_ShouldNameTheSystemdUnit", Unit_ShouldNameTheSystemdUnit),
            ("""NothingToUnblock_WhenTheServiceRuns_ShouldSkipTheReset ("active", "success", true)""", () => NothingToUnblock_WhenTheServiceRuns_ShouldSkipTheReset("active", "success", true)),
            ("""NothingToUnblock_WhenTheServiceRuns_ShouldSkipTheReset ("active", null, true)""", () => NothingToUnblock_WhenTheServiceRuns_ShouldSkipTheReset("active", null, true)),
            ("""NothingToUnblock_WhenTheServiceRuns_ShouldSkipTheReset ("failed", "start-limit-hit", false)""", () => NothingToUnblock_WhenTheServiceRuns_ShouldSkipTheReset("failed", "start-limit-hit", false)),
            ("""NothingToUnblock_WhenTheServiceRuns_ShouldSkipTheReset ("inactive", "success", false)""", () => NothingToUnblock_WhenTheServiceRuns_ShouldSkipTheReset("inactive", "success", false)),
            ("""NothingToUnblock_WhenTheServiceRuns_ShouldSkipTheReset ("active", "exit-code", false)""", () => NothingToUnblock_WhenTheServiceRuns_ShouldSkipTheReset("active", "exit-code", false)),
            ("Classify_WhenOnlyTheMonConfigFailed_ShouldBeQuorumMissing", Classify_WhenOnlyTheMonConfigFailed_ShouldBeQuorumMissing),
            ("Classify_WhenNothingIsKnown_ShouldBeOther", Classify_WhenNothingIsKnown_ShouldBeOther),
            ("NothingToUnblock_WhenTheStateIsUnreadable_ShouldNotSkip", NothingToUnblock_WhenTheStateIsUnreadable_ShouldNotSkip));

        void Rebuild_ShouldReadDegradedPercentAndStopAtHealthOk()
        {
            var rebuilding = Overview([], []) with { Health = "HEALTH_WARN",
                Pgs = new CephPgSummaryDto
                {
                    Total = 10, States = [new CephPgStateDto { State = "active+clean", Count = 8 }, new CephPgStateDto { State = "active+undersized+degraded", Count = 2 }],
                    DegradedObjects = 36, DegradedTotal = 300, MisplacedObjects = 3, MisplacedTotal = 300
                }
            };
            var healthy = rebuilding with { Health = "HEALTH_OK", Pgs = new CephPgSummaryDto() };

            Assert.Multiple(() =>
            {
                Assert.That(CephRescueRules.DegradedPercent(rebuilding.Pgs), Is.EqualTo(12.0).Within(0.001));
                Assert.That(CephRescueRules.MisplacedPercent(rebuilding.Pgs), Is.EqualTo(1.0).Within(0.001));
                Assert.That(CephRescueRules.DegradedPercent(new CephPgSummaryDto()), Is.Zero);
                Assert.That(CephRescueRules.RebuildText(rebuilding), Does.Contain("12").And.Contain("dégradé"));
                Assert.That(CephRescueRules.IsRecovered(rebuilding), Is.False);
                Assert.That(CephRescueRules.IsRecovered(healthy), Is.True);
                Assert.That(CephRescueRules.NothingToRebuild(rebuilding), Is.False);
                Assert.That(CephRescueRules.NothingToRebuild(rebuilding with { Pgs = new CephPgSummaryDto() }), Is.True);
            });
        }

        void IsService_ShouldAcceptOnlyWhatTheScriptAccepts()
        {
            var fautes = new List<string>();
            foreach (var (service, expected) in IsService_ShouldAcceptOnlyWhatTheScriptAcceptsCases)
            {
                try { Check(service, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({service}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? service, bool expected)
            {
                Assert.That(CephRescueRules.IsService(service), Is.EqualTo(expected));
            }
        }

        void Parse_WhenLabOutput_ShouldReadStatesAndJournal()
        {
            var state = CephRescueRules.Parse("osd.4", LabOsd4);

            Assert.Multiple(() =>
            {
                Assert.That(state.ActiveState, Is.EqualTo("failed"));
                Assert.That(state.SubState, Is.EqualTo("failed"));
                Assert.That(state.Result, Is.EqualTo("start-limit-hit"));
                Assert.That(state.Journal, Has.Count.EqualTo(10));
                Assert.That(state.Journal[^1], Does.Contain("Failed to start ceph-osd@4.service"));
            });
        }

        void Classify_WhenMonitorIsProbing_ShouldBeOtherAndSayOutOfQuorum()
        {
            var failure = CephRescueRules.Classify(CephRescueRules.Parse("mon.pve-demo3", MonitorProbing));

            Assert.Multiple(() =>
            {
                Assert.That(failure, Is.EqualTo(new CephFailure(CephFailureCause.Other, false)));
                Assert.That(CephRescueRules.CanUnblock(failure.Cause), Is.True, "relancer le moniteur");
                Assert.That(CephRescueRules.CauseText("mon", failure), Does.Contain("hors quorum"));
                Assert.That(CephRescueRules.ButtonText("mon"), Is.EqualTo("Relancer le moniteur"));
                Assert.That(CephRescueRules.ButtonText("osd"), Is.EqualTo("Débloquer et relancer"));
            });
        }

        void HasQuorum_ShouldNeedAStrictMajorityOfMonitors()
        {
            CephOverviewDto Mons(params bool[] inQuorum) =>
                Overview([], [.. inQuorum.Select((q, i) => new CephMonDto { Name = $"m{i}", InQuorum = q })]);

            Assert.Multiple(() =>
            {
                Assert.That(CephRescueRules.HasQuorum(Mons(true, true, false)), Is.True);
                Assert.That(CephRescueRules.HasQuorum(Mons(true, false, false)), Is.False);
                Assert.That(CephRescueRules.HasQuorum(Mons()), Is.False);
                Assert.That(CephRescueRules.MonitorsOut(Mons(true, false, false)), Is.EqualTo(new[] { "mon.m1", "mon.m2" }));
            });
        }

        void Classify_WhenLabCase_ShouldBeBlockedBySystemdAfterTheQuorumFailure()
        {
            var failure = CephRescueRules.Classify(CephRescueRules.Parse("osd.4", LabOsd4));

            Assert.Multiple(() =>
            {
                Assert.That(failure.Cause, Is.EqualTo(CephFailureCause.SystemdBlocked));
                Assert.That(failure.BeforeQuorum, Is.True, "démarré avant le quorum");
                Assert.That(CephRescueRules.CanUnblock(failure.Cause), Is.True);
                Assert.That(CephRescueRules.CauseText("osd", failure), Does.Contain("systemd").And.Contain("quorum"));
            });
        }

        void HealthChecks_ShouldBeTheOnesOfTheHealthPage() =>
            Assert.Multiple(() =>
            {
                Assert.That(Wilco.Api.Services.HealthCheckIds.CephOsd, Is.EqualTo(CephRescueRules.OsdHealthCheck));
                Assert.That(Wilco.Api.Services.HealthCheckIds.CephCheck("MON_DOWN"), Is.EqualTo(CephRescueRules.MonitorHealthCheck));
                Assert.That(CephRescueRules.IsRescueCheck("ceph-osd"), Is.True);
                Assert.That(CephRescueRules.IsRescueCheck("ceph-noout"), Is.False);
                Assert.That(CephRescueRules.IsRescueCheck(null), Is.False);
            });

        void Classify_WhenDiskIsGone_ShouldNotBeUnblockableEvenIfSystemdBlocked()
        {
            var failure = CephRescueRules.Classify(CephRescueRules.Parse("osd.8", DiskGone));

            Assert.Multiple(() =>
            {
                Assert.That(failure.Cause, Is.EqualTo(CephFailureCause.DiskMissing));
                Assert.That(CephRescueRules.CanUnblock(failure.Cause), Is.False, "un déblocage n'y changerait rien");
                Assert.That(CephRescueRules.AdviceText(failure.Cause), Is.Not.Null);
            });
        }

        void Failing_ShouldListDownOsdsAndMonitorsOutOfQuorumOnly()
        {
            var overview = Overview(
                [new CephOsdDto { Id = 4, Name = "osd.4", Status = "down" }, new CephOsdDto { Id = 5, Name = "osd.5", Status = "up" },
                 new CephOsdDto { Id = 6, Name = "osd.6", Status = "destroyed" }],
                [new CephMonDto { Name = "pve-demo1", InQuorum = true }, new CephMonDto { Name = "pve-demo3", InQuorum = false }]);

            var failing = CephRescueRules.Failing(overview);

            Assert.That(failing, Is.EqualTo(new[] { new CephFailingService("osd.4", "osd", "pve-demo1"), new CephFailingService("mon.pve-demo3", "mon", "pve-demo3") }));
            Assert.That(CephRescueRules.Failing(new CephOverviewDto { Datacenter = overview.Datacenter }), Is.Empty, "Ceph illisible : rien");
        }

        void Classify_WhenKeyIsRefused_ShouldBeKeyRefusedBeforeTheQuorumMessage()
        {
            var failure = CephRescueRules.Classify(CephRescueRules.Parse("osd.2", KeyGone));

            Assert.Multiple(() =>
            {
                Assert.That(failure.Cause, Is.EqualTo(CephFailureCause.KeyRefused));
                Assert.That(CephRescueRules.CanUnblock(failure.Cause), Is.False);
            });
        }

        void SplitByMaintenance_WhenTheNodeIsInMaintenance_ShouldKeepItsDownServicesOutOfTheDiagnosis()
        {
            CephFailingService[] failing = [new("osd.0", "osd", "pve-demo3"), new("osd.1", "osd", "pve-demo3"), new("osd.4", "osd", "pve-demo1"), new("mon.pve-demo3", "mon", "pve-demo3")];

            var (expected, others) = CephRescueRules.SplitByMaintenance(failing, ["pve-demo3"]);
            var (none, all) = CephRescueRules.SplitByMaintenance(failing, []);

            Assert.Multiple(() =>
            {
                Assert.That(expected.Select(f => f.Service), Is.EqualTo(new[] { "osd.0", "osd.1", "mon.pve-demo3" }), "nœud en maintenance : arrêt attendu");
                Assert.That(others.Select(f => f.Service), Is.EqualTo(new[] { "osd.4" }), "un autre nœud : une vraie panne");
                Assert.That(none, Is.Empty, "aucune maintenance : tout est diagnostiqué");
                Assert.That(all, Has.Count.EqualTo(4));
            });
        }

        void Unit_ShouldNameTheSystemdUnit() =>
            Assert.Multiple(() =>
            {
                Assert.That(CephRescueRules.Unit("osd.4"), Is.EqualTo("ceph-osd@4.service"));
                Assert.That(CephRescueRules.Unit("mon.pve-demo3"), Is.EqualTo("ceph-mon@pve-demo3.service"));
                Assert.That(CephRescueRules.Unit("rm -rf"), Is.Null);
            });

        void NothingToUnblock_WhenTheServiceRuns_ShouldSkipTheReset(string active, string? result, bool expected) =>
            Assert.That(CephRescueRules.NothingToUnblock(new CephServiceState("osd.0", active, "running", result, [])), Is.EqualTo(expected));

        void Classify_WhenOnlyTheMonConfigFailed_ShouldBeQuorumMissing() =>
            Assert.That(CephRescueRules.Classify(CephRescueRules.Parse("osd.6", QuorumOnly)), Is.EqualTo(new CephFailure(CephFailureCause.QuorumMissing, true)));

        void Classify_WhenNothingIsKnown_ShouldBeOther() =>
            Assert.That(CephRescueRules.Classify(CephRescueRules.Parse("mgr.pve1", "")).Cause, Is.EqualTo(CephFailureCause.Other));

        void NothingToUnblock_WhenTheStateIsUnreadable_ShouldNotSkip() => Assert.That(CephRescueRules.NothingToUnblock(null), Is.False);
    }

    private static readonly (string? service, bool expected)[] IsService_ShouldAcceptOnlyWhatTheScriptAcceptsCases =
    [
        ("osd.0", true),
        ("osd.12", true),
        ("osd.01", false),
        ("osd.", false),
        ("osd.x", false),
        ("mon.pve-demo3", true),
        ("mgr.pve1", true),
        ("mds.fs-a", true),
        ("mon.", false),
        ("mon.a b", false),
        ("mon.a;reboot", false),
        ("mon.$(id)", false),
        ("crash.pve1", false),
        ("osd.4\nosd.5", false),
        (null, false),
    ];

    private static CephOverviewDto Overview(IReadOnlyList<CephOsdDto> osds, IReadOnlyList<CephMonDto> mons) => new()
    {
        Datacenter = new DatacenterRef("dc1", "Labo", DatacenterProtection.Test), Installed = true,
        Hosts = osds.Count == 0 ? [] : [new CephOsdHostDto { Name = "pve-demo1", Osds = osds }],
        Monitors = mons
    };
}
