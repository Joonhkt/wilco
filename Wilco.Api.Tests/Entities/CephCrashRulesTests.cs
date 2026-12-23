using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Clean up the alerts" of Ceph (no. 32·91): reading of <c>ceph crash ls-new</c>, choice of what is archived, alerts that remain.</summary>
[TestFixture]
public sealed class CephCrashRulesTests
{
    private const string First = "2026-10-24T10:15:02.123456Z_6a5ed0e5-2c45-4b43-8e3d-2c34e5b0dc0e";
    private const string Second = "2026-10-25T01:02:03.000001Z_0b2c1f6e-9d3a-4a7b-8c1d-1e2f3a4b5c6d";

    private static string Output(string json) => $"crash-begin\n{json}\ncrash-end\n";

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Commands_ShouldBeVersion31ReadOnlyForTheListAndControlTheIdsOfTheArchive", Commands_ShouldBeVersion31ReadOnlyForTheListAndControlTheIdsOfTheArchive),
            ("Remaining_ShouldNeverHideAnActiveAlert", Remaining_ShouldNeverHideAnActiveAlert),
            ("CrashArchiveArgument_ShouldRefuseAnEmptyTooLongOrForgedList", CrashArchiveArgument_ShouldRefuseAnEmptyTooLongOrForgedList),
            ("Parse_ShouldGiveDaemonNodeAndDateOfEachCrashMostRecentFirst", Parse_ShouldGiveDaemonNodeAndDateOfEachCrashMostRecentFirst),
            ("Parse_WhenTheOutputIsEmptyIllegibleOrCarriesAForgedId_ShouldGiveNothingForThoseEntries", Parse_WhenTheOutputIsEmptyIllegibleOrCarriesAForgedId_ShouldGiveNothingForThoseEntries),
            ("ToArchive_ShouldKeepOnlyWhatWasShownAndIsStillListed", ToArchive_ShouldKeepOnlyWhatWasShownAndIsStillListed));

        void Commands_ShouldBeVersion31ReadOnlyForTheListAndControlTheIdsOfTheArchive()
        {
            var script = NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal);
            var text = script[script.IndexOf("ceph-crash-list)", StringComparison.Ordinal)..];
            text = text[..text.IndexOf("ceph-upgrade)", StringComparison.Ordinal)];

            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.CephCrashList), Is.EqualTo(31));
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.CephCrashArchive), Is.EqualTo(31));
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.CephCrashList), Is.False, "lecture : ni armement ni audit");
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.CephCrashArchive), Is.True, "armement et audit");
                Assert.That(NodeSshRules.Wire(NodeSshCommand.CephCrashArchive, First), Is.EqualTo("ceph-crash-archive " + First));
                Assert.That(NodeSshRules.RemoteNode(NodeSshCommand.CephCrashArchive, First), Is.Null, "le nœud lui-même");
                Assert.That(text, Does.StartWith("ceph-crash-list) no_arg"));
                Assert.That(text, Does.Contain("ceph crash ls-new -f json").And.Contain("ceph crash archive \"$crash_id\""));
                Assert.That(text, Does.Contain("grep -Eq '^[0-9]{4}-[0-9]{2}-[0-9]{2}T").And.Contain("|| refuse"), "chaque identifiant est contrôlé avant tout");
                Assert.That(text.IndexOf("|| refuse", StringComparison.Ordinal), Is.LessThan(text.IndexOf("ceph crash archive", StringComparison.Ordinal)));
                Assert.That(text, Does.Not.Contain("archive-all").And.Not.Contain("eval").And.Not.Contain("sh -c"), "un par un, rien d'interprété");
                Assert.That(text, Does.Not.Contain("@CRASH"));
                Assert.That(text.AsSpan().IndexOfAnyExceptInRange((char)0, (char)127), Is.EqualTo(-1), "ASCII pur, commentaires compris");
            });
        }

        void Remaining_ShouldNeverHideAnActiveAlert()
        {
            var checks = new[]
            {
                new CephCheckDto { Code = "OSD_DOWN", Message = "1 osds down" },
                new CephCheckDto { Code = "RECENT_CRASH", Message = "2 daemons have recently crashed" },
                new CephCheckDto { Code = "RECENT_MGR_MODULE_CRASH", Message = "1 mgr modules have recently crashed" },
                new CephCheckDto { Code = "PG_DEGRADED", Severity = "HEALTH_ERR", Message = "Degraded data redundancy" },
                new CephCheckDto { Code = "POOL_TOO_FEW_PGS", Message = "1 pools have too few placement groups", Muted = true }
            };

            var remaining = CephCrashRules.Remaining(checks);

            Assert.Multiple(() =>
            {
                Assert.That(remaining.Select(c => c.Code), Is.EqualTo(new[] { "OSD_DOWN", "PG_DEGRADED", "POOL_TOO_FEW_PGS" }), "seules les alertes de plantages passés se nettoient");
                Assert.That(remaining.All(c => !CephCrashRules.IsPastCheck(c.Code)), Is.True);
                Assert.That(CephCrashRules.IsPastCheck("OSD_DOWN"), Is.False);
                Assert.That(CephCrashRules.IsPastCheck(null), Is.False);
            });
        }

        void CrashArchiveArgument_ShouldRefuseAnEmptyTooLongOrForgedList()
        {
            var many = Enumerable.Range(0, NodeSshRules.CrashArchiveMax + 1).Select(i => $"2026-10-24T10:15:02.123456Z_6a5ed0e5-2c45-4b43-8e3d-{i:x12}").ToList();

            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.CrashArchiveArgument([First, Second]), Is.EqualTo($"{First},{Second}"));
                Assert.That(NodeSshRules.CrashArchiveArgument([]), Is.Null);
                Assert.That(NodeSshRules.CrashArchiveArgument(many), Is.Null);
                Assert.That(NodeSshRules.CrashArchiveArgument(many.Take(NodeSshRules.CrashArchiveMax).ToList()), Is.Not.Null);
                Assert.That(NodeSshRules.CrashArchiveArgument([First, "x y"]), Is.Null);
                Assert.That(NodeSshRules.CrashArchiveArgument([First + "\n"]), Is.Null);
                Assert.That(NodeSshRules.IsCrashId(First) && !NodeSshRules.IsCrashId("../../etc"), Is.True);
            });
        }

        void Parse_ShouldGiveDaemonNodeAndDateOfEachCrashMostRecentFirst()
        {
            var crashes = CephCrashRules.Parse(Output(
                $$"""
                [{"crash_id": "{{First}}", "timestamp": "2026-10-24T10:15:02.123456Z", "process_name": "ceph-osd", "entity_name": "osd.3", "ceph_version": "19.2.3", "utsname_hostname": "pve-node-02"},
                 {"crash_id": "{{Second}}", "timestamp": "2026-10-25T01:02:03.000001Z", "process_name": "ceph-mgr", "entity_name": "mgr.pve-node-01", "utsname_hostname": "pve-node-01"}]
                """));

            Assert.Multiple(() =>
            {
                Assert.That(crashes.Select(c => c.Id), Is.EqualTo(new[] { Second, First }));
                Assert.That(crashes.Select(c => (c.Daemon, c.Node)), Is.EqualTo(new[] { ("mgr.pve-node-01", "pve-node-01"), ("osd.3", "pve-node-02") }));
                Assert.That(crashes[1].At, Is.EqualTo(new DateTimeOffset(2026, 10, 24, 10, 15, 2, TimeSpan.Zero).AddTicks(1234560)));
            });
        }

        void Parse_WhenTheOutputIsEmptyIllegibleOrCarriesAForgedId_ShouldGiveNothingForThoseEntries()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CephCrashRules.Parse(null), Is.Empty);
                Assert.That(CephCrashRules.Parse(Output("[]")), Is.Empty, "Ceph ne signale rien");
                Assert.That(CephCrashRules.Parse("no markers"), Is.Empty);
                Assert.That(CephCrashRules.Parse(Output("not json")), Is.Empty);
                Assert.That(CephCrashRules.Parse(Output("{\"a\": 1}")), Is.Empty);
                Assert.That(CephCrashRules.Parse(Output("[{\"crash_id\": \"x; rm -rf /\", \"entity_name\": \"osd.1\"}, {\"entity_name\": \"osd.2\"}]")), Is.Empty,
                    "un identifiant qui n'a pas la forme de Ceph n'est jamais gardé, donc jamais envoyé au script");
            });
        }

        void ToArchive_ShouldKeepOnlyWhatWasShownAndIsStillListed()
        {
            var listed = CephCrashRules.Parse(Output(
                $$"""[{"crash_id": "{{First}}", "entity_name": "osd.3"}, {"crash_id": "{{Second}}", "entity_name": "osd.4"}]"""));
            var gone = "2026-01-01T00:00:00.000000Z_00000000-0000-0000-0000-000000000000";

            Assert.Multiple(() =>
            {
                Assert.That(CephCrashRules.ToArchive([First], listed).Select(c => c.Id), Is.EqualTo(new[] { First }), "un plantage arrivé depuis n'est pas archivé sans avoir été vu");
                Assert.That(CephCrashRules.ToArchive([First, Second, gone], listed).Select(c => c.Id), Is.EquivalentTo(new[] { First, Second }));
                Assert.That(CephCrashRules.ToArchive([gone], listed), Is.Empty);
                Assert.That(CephCrashRules.ToArchive([], listed), Is.Empty, "rien de demandé, rien d'archivé");
            });
        }
    }

    [Test]
    public void Parse_WhenOutputCutWithoutNewline_ShouldFindEndMarker()
    {
        var cut = $"crash-begin\n[{{\"crash_id\": \"{First}\", \"timestamp\": \"2026-10-24T10:15:02.123456Z\", \"entity_name\": \"osd.3\", \"utsname_hostname\": \"pve-node-02\"}}]crash-end\n";

        Assert.That(CephCrashRules.Parse(cut).Select(c => c.Id), Is.EqualTo(new[] { First }), "la sortie coupée par head -c n'a pas de saut de ligne avant le repère");
    }
}
