using Entities.Models;
using Entities.Services;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Ceph actions on PGs and pools (no. 32·54 to 32·56): PGs read from the alerts, scrub refusals, script arguments, quota.</summary>
[TestFixture]
public sealed class CephPoolRulesTests
{
    private static CephCheckDto Check(string code, params string[] details) =>
        new() { Code = code, Message = code, Severity = "HEALTH_WARN", Details = details };

    private static CephPoolDto Pool(long? quota, long used, int size = 3, string type = "replicated") =>
        new() { Name = "ceph-vm", Type = type, Size = size, BytesUsed = used, QuotaBytes = quota };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Arguments_WhenInvalid_ShouldBeNullSoNothingIsSent", Arguments_WhenInvalid_ShouldBeNullSoNothingIsSent),
            ("CephPoolCommands_WhenWired_ShouldBeArmedAuditedAndNeedVersion52", CephPoolCommands_WhenWired_ShouldBeArmedAuditedAndNeedVersion52),
            ("DamagedPgs_WhenCephNamesThem_ShouldListEachOnceAndIgnoreMuted", DamagedPgs_WhenCephNamesThem_ShouldListEachOnceAndIgnoreMuted),
            ("CephFindings_WhenQuotaIsNearOrReached_ShouldWarnThenBeCritical", CephFindings_WhenQuotaIsNearOrReached_ShouldWarnThenBeCritical),
            ("QuotaLevel_WhenUsageReachesTheThreshold_ShouldTurnOrangeThenRed", QuotaLevel_WhenUsageReachesTheThreshold_ShouldTurnOrangeThenRed),
            ("ScrubBlockedBy_WhenAFlagForbidsIt_ShouldNameIt", ScrubBlockedBy_WhenAFlagForbidsIt_ShouldNameIt),
            ("QuotaFraction_WhenAnErasurePoolReportsItsRawRate_ShouldDivideByThatRate", QuotaFraction_WhenAnErasurePoolReportsItsRawRate_ShouldDivideByThatRate),
            ("NetUsed_WhenCephGivesRawBytes_ShouldShowUsedAndUsableNetOfReplication", NetUsed_WhenCephGivesRawBytes_ShouldShowUsedAndUsableNetOfReplication),
            ("ParseQuotas_WhenScriptAnswers_ShouldKeepPoolsWithAQuotaOnly", ParseQuotas_WhenScriptAnswers_ShouldKeepPoolsWithAQuotaOnly),
            ("CephPoolQuotas_WhenCephCannotListThePools_ShouldFailInsteadOfAnsweringNoQuota", CephPoolQuotas_WhenCephCannotListThePools_ShouldFailInsteadOfAnsweringNoQuota));

        void Arguments_WhenInvalid_ShouldBeNullSoNothingIsSent()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CephPoolRules.ScrubArgument("2.5", null), Is.EqualTo("pg:2.5"));
                Assert.That(CephPoolRules.ScrubArgument(null, "ceph-vm"), Is.EqualTo("pool:ceph-vm"));
                Assert.That(CephPoolRules.ScrubArgument("2.5", "ceph-vm"), Is.Null, "l'un ou l'autre");
                Assert.That(CephPoolRules.ScrubArgument("2.5; rm -rf /", null), Is.Null);
                Assert.That(CephPoolRules.ScrubArgument(null, "a b"), Is.Null);
                Assert.That(CephPoolRules.QuotaArgument("ceph-vm", 1L << 40), Is.EqualTo($"ceph-vm:{1L << 40}"));
                Assert.That(CephPoolRules.QuotaArgument("ceph-vm", 0), Is.EqualTo("ceph-vm:0"), "0 retire le quota");
                Assert.That(CephPoolRules.QuotaArgument("ceph-vm", -1), Is.Null);
                Assert.That(CephPoolRules.QuotaArgument("ceph-vm", NodeSshRules.CephPoolQuotaMaxBytes + 1), Is.Null);
                Assert.That(CephPoolRules.QuotaArgument("ceph;vm", 5), Is.Null);
                Assert.That(CephPoolRules.IsAutoscaleMode("warn"), Is.True);
                Assert.That(CephPoolRules.IsAutoscaleMode("auto"), Is.False);
            });
        }

        void CephPoolCommands_WhenWired_ShouldBeArmedAuditedAndNeedVersion52()
        {
            var script = NodeSshRules.NodeScript();
            var text = script[script.IndexOf("ceph-pg-repair)", StringComparison.Ordinal)..];

            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(52));
                foreach (var command in new[] { NodeSshCommand.CephPgRepair, NodeSshCommand.CephDeepScrub, NodeSshCommand.CephPoolQuota, NodeSshCommand.CephPoolQuotas })
                    Assert.That(NodeSshRules.MinVersion(command), Is.EqualTo(52), command.ToString());
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.CephPgRepair) && NodeSshRules.Modifies(NodeSshCommand.CephDeepScrub) && NodeSshRules.Modifies(NodeSshCommand.CephPoolQuota), Is.True);
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.CephPoolQuotas), Is.False, "lecture seule");
                Assert.That(NodeSshRules.Wire(NodeSshCommand.CephDeepScrub, "pg:2.5"), Is.EqualTo("ceph-deep-scrub pg:2.5"));
                Assert.That(text, Does.Contain("ceph-deep-scrub)").And.Contain("nodeep-scrub").And.Contain("ceph-pool-quota)").And.Contain("ceph-pool-quotas)"));
                Assert.That(text, Does.Contain("[0-9a-f]{1,8}$' || refuse"), "le script revalide l'identifiant du PG");
                Assert.That(text, Does.Not.Contain("@CEPHQUOTAMAX@"));
            });
        }

        void DamagedPgs_WhenCephNamesThem_ShouldListEachOnceAndIgnoreMuted()
        {
            var checks = new[]
            {
                Check("PG_DAMAGED", "pg 2.5 is active+clean+inconsistent, acting [1,2,3]", "pg 11.1f is active+clean+inconsistent, acting [4,5,6]", "pg 2.5 is active+clean+inconsistent"),
                Check("OSD_SCRUB_ERRORS"),
                Check("PG_NOT_DEEP_SCRUBBED", "pg 1.2 not deep-scrubbed since 2026-10-01T00:00:00.000000+0000")
            };

            Assert.Multiple(() =>
            {
                Assert.That(CephPoolRules.DamagedPgs(checks), Is.EqualTo(new[] { "2.5", "11.1f" }));
                Assert.That(CephPoolRules.LatePgs(checks), Is.EqualTo(new[] { "1.2" }));
                Assert.That(CephPoolRules.DamagedPgs([checks[0] with { Muted = true }]), Is.Empty, "une alerte en sourdine n'offre pas de geste");
            });
        }

        void CephFindings_WhenQuotaIsNearOrReached_ShouldWarnThenBeCritical()
        {
            const long tib = 1L << 40;
            var ceph = new CephOverviewDto
            {
                Datacenter = new DatacenterRef("dc1", "Labo", DatacenterProtection.Production), Installed = true, Health = "HEALTH_OK",
                Pools = [Pool(tib, 3 * tib * 9 / 10), Pool(tib, 3 * tib) with { Name = "ceph-bulk" }, Pool(tib, tib) with { Name = ".mgr", System = true }]
            };

            var findings = HealthService.CephFindings(ceph, "/ceph", null, null, null, 0.8).Where(f => f.Check == HealthCheckIds.CephPoolQuota).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(findings.Select(f => (f.Subject, f.Severity)), Is.EqualTo(new[] { ("ceph-vm", HealthSeverity.Warning), ("ceph-bulk", HealthSeverity.Critical) }));
                Assert.That(HealthService.CephFindings(ceph, "/ceph", null, null, null, 0.95).Count(f => f.Check == HealthCheckIds.CephPoolQuota), Is.EqualTo(1), "seuil réglable");
            });
        }

        void QuotaLevel_WhenUsageReachesTheThreshold_ShouldTurnOrangeThenRed()
        {
            const long tib = 1L << 40;
            Assert.Multiple(() =>
            {
                // Raw usage / 3 copies = data of the pool.
                Assert.That(CephPoolRules.QuotaLevel(Pool(tib, 3 * tib / 2), 0.8), Is.EqualTo(CephQuotaLevel.Ok), "50 %");
                Assert.That(CephPoolRules.QuotaLevel(Pool(tib, 3 * tib * 81 / 100), 0.8), Is.EqualTo(CephQuotaLevel.Warning), "80 %");
                Assert.That(CephPoolRules.QuotaLevel(Pool(tib, 3 * tib), 0.8), Is.EqualTo(CephQuotaLevel.Full), "100 %");
                Assert.That(CephPoolRules.QuotaLevel(Pool(null, 99 * tib), 0.8), Is.EqualTo(CephQuotaLevel.Ok), "sans quota");
                Assert.That(CephPoolRules.QuotaFraction(Pool(tib, tib / 2, type: "erasure")), Is.EqualTo(0.5), "erasure : occupation brute");
            });
        }

        void ScrubBlockedBy_WhenAFlagForbidsIt_ShouldNameIt()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CephPoolRules.ScrubBlockedBy(["noout", "noscrub"]), Is.EqualTo("noscrub"));
                Assert.That(CephPoolRules.ScrubBlockedBy(["nodeep-scrub", "noscrub"]), Is.EqualTo("nodeep-scrub"));
                Assert.That(CephPoolRules.ScrubBlockedBy(["noout"]), Is.Null);
            });
        }

        void QuotaFraction_WhenAnErasurePoolReportsItsRawRate_ShouldDivideByThatRate()
        {
            const long tib = 1L << 40;
            // 4+2: 1.5 TiB raw for 1 TiB of data = 1 TiB quota reached (and not 150%).
            var pool = Pool(tib, 3 * tib / 2, type: "erasure") with { RawUsedRate = 1.5 };

            Assert.That(CephPoolRules.QuotaFraction(pool), Is.EqualTo(1.0).Within(1e-9));
        }

        void NetUsed_WhenCephGivesRawBytes_ShouldShowUsedAndUsableNetOfReplication()
        {
            const long tb = 1_000_000_000_000L;
            var pool = Pool(null, 9 * tb) with { MaxAvailable = 2 * tb };
            var erasure = Pool(null, 3 * tb, type: "erasure") with { RawUsedRate = 1.5, MaxAvailable = tb };
            // "raw 33.7 of 45.4 TB" → "used 13.0 TB of 17.5 TB usable" (13.0 TB stored: × 2.6).
            var net = DatacenterSheetRules.CephNet(new CephCapacityDto { Used = 33_700_000_000_000L, Total = 45_400_000_000_000L, Stored = 13_000_000_000_000L });

            Assert.Multiple(() =>
            {
                Assert.That(CephPoolRules.NetUsed(pool), Is.EqualTo(3 * tb), "3 copies");
                Assert.That(CephPoolRules.NetTotal(pool), Is.EqualTo(5 * tb), "données plus MAX AVAIL");
                Assert.That(CephPoolRules.NetUsed(erasure), Is.EqualTo(2 * tb), "erasure 4+2");
                Assert.That(CephPoolRules.NetTotal(Pool(null, 9 * tb)), Is.Null, "MAX AVAIL inconnu");
                // Exact replication, no longer rounded before the division: the usable used space is the stored one.
                Assert.That(net?.Used, Is.EqualTo(13_000_000_000_000L).Within(1));
                Assert.That(net?.Total, Is.EqualTo(17_513_353_115_727L).Within(1));
            });
        }

        void ParseQuotas_WhenScriptAnswers_ShouldKeepPoolsWithAQuotaOnly()
        {
            var quotas = CephPoolRules.ParseQuotas("quotas-begin\nquota=ceph-vm:1099511627776\nquota=.mgr:0\nbruit\nquota=bad pool:5\nquotas-end\n");

            Assert.That(quotas, Is.EqualTo(new Dictionary<string, long> { ["ceph-vm"] = 1099511627776 }));
        }

        void CephPoolQuotas_WhenCephCannotListThePools_ShouldFailInsteadOfAnsweringNoQuota()
        {
            // Without this error exit, a silent "ceph osd pool ls detail" would read as "no quota" everywhere.
            Assert.That(NodeScriptParts.Between("ceph-pool-quotas) no_arg", ";;"), Does.Contain("cannot read pools"));
        }
    }

    [TestCase("50", 50L)]
    [TestCase("0", 0L)]
    [TestCase(" 1048576 ", 1048576L)]
    [TestCase("1048577", null)]
    [TestCase("99999999999", null)]
    [TestCase("99999999999999999999999", null)]
    [TestCase("-5", null)]
    [TestCase("1.5", null)]
    [TestCase("abc", null)]
    [TestCase("", null)]
    [TestCase(null, null)]
    public void QuotaGib_WhenTheTypedSizeIsOutOfBounds_ShouldBeNull(string? typed, long? expected)
    {
        // "99999999999" produced the command "max_bytes -3306282043331051520", without a message.
        Assert.That(CephPoolRules.QuotaGib(typed), Is.EqualTo(expected));
        if (expected is { } gib)
            Assert.That(CephPoolRules.QuotaArgument("ceph-vm", gib << 30), Is.Not.Null);
    }

    [Test]
    public void QuotaDuPoolDetailEtPourcentageConcordent()
    {
        // "stored" from ceph df (1.8 TiB) differs from raw usage / copies (1 TiB): the title and the detail must give the same basis.
        const long tib = 1L << 40;
        var ceph = new CephOverviewDto
        {
            Datacenter = new DatacenterRef("dc1", "Labo", DatacenterProtection.Production), Installed = true, Health = "HEALTH_OK",
            Pools = [Pool(2 * tib, 3 * tib) with { StoredBytes = 9 * tib / 5 }]
        };

        var finding = HealthService.CephFindings(ceph, "/ceph", null, null, null, 0.8).Single(f => f.Check == HealthCheckIds.CephPoolQuota);

        Assert.Multiple(() =>
        {
            Assert.That(finding.Title, Does.Contain(DisplayFormat.Percent(0.9)), "90 % du quota d'après les données du pool");
            Assert.That(finding.Detail, Does.Contain(DisplayFormat.Bytes(9 * tib / 5)), "le détail dit les mêmes données");
            Assert.That(finding.Detail, Does.Not.Contain(DisplayFormat.Bytes(tib) + " de données"));
        });
    }
}
