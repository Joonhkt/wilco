using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Clear past events" of Ceph (no. 32·92): closed allow list, command shown, script argument.</summary>
[TestFixture]
public sealed class CephEventRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("CephEventsClear_WhenWired_ShouldBeArmedAuditedAndNeedAtLeastVersion35", CephEventsClear_WhenWired_ShouldBeArmedAuditedAndNeedAtLeastVersion35),
            ("Argument_WhenCodesOrHoursAreInvalid_ShouldReturnNull", Argument_WhenCodesOrHoursAreInvalid_ShouldReturnNull),
            ("PastSlow_WhenTransientAlertsAndNoOngoingSlowness_ShouldListThemAll", PastSlow_WhenTransientAlertsAndNoOngoingSlowness_ShouldListThemAll),
            ("IsClearable_WhenTransientOrDataAlert_ShouldAcceptOnlyTheClosedAllowList", IsClearable_WhenTransientOrDataAlert_ShouldAcceptOnlyTheClosedAllowList),
            ("MuteCommand_WhenBuilt_ShouldNeverBeSticky", MuteCommand_WhenBuilt_ShouldNeverBeSticky));

        void CephEventsClear_WhenWired_ShouldBeArmedAuditedAndNeedAtLeastVersion35()
        {
            var script = NodeSshRules.NodeScript();
            var text = script[script.IndexOf("ceph-events-clear)", StringComparison.Ordinal)..];

            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(35));
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.CephEventsClear), Is.GreaterThanOrEqualTo(35));
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.CephEventsClear), Is.True, "armement et audit");
                Assert.That(NodeSshRules.Wire(NodeSshCommand.CephEventsClear, "24:BLUESTORE_SLOW_OP_ALERT"), Is.EqualTo("ceph-events-clear 24:BLUESTORE_SLOW_OP_ALERT"));
                Assert.That(NodeSshRules.RemoteNode(NodeSshCommand.CephEventsClear, "24:BLUESTORE_SLOW_OP_ALERT"), Is.Null, "le nœud lui-même");
                Assert.That(text, Does.Contain("BLUESTORE_SLOW_OP_ALERT|BLUESTORE_SPURIOUS_READ_ERRORS|OSD_SLOW_PING_TIME_BACK|OSD_SLOW_PING_TIME_FRONT) ;; *) refuse"));
                Assert.That(text, Does.Not.Contain("sticky"));
            });
        }

        void Argument_WhenCodesOrHoursAreInvalid_ShouldReturnNull()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CephEventRules.Argument(["BLUESTORE_SLOW_OP_ALERT", "OSD_SLOW_PING_TIME_FRONT", "BLUESTORE_SLOW_OP_ALERT"], 24),
                    Is.EqualTo("24:BLUESTORE_SLOW_OP_ALERT,OSD_SLOW_PING_TIME_FRONT"));
                Assert.That(CephEventRules.Argument([], 24), Is.Null, "rien à effacer");
                Assert.That(CephEventRules.Argument(["BLUESTORE_SLOW_OP_ALERT", "OSD_DOWN"], 24), Is.Null, "une alerte de données refuse tout");
                Assert.That(CephEventRules.Argument(["BLUESTORE_SLOW_OP_ALERT; reboot"], 24), Is.Null, "pas d'injection");
                Assert.That(CephEventRules.Argument([null], 24), Is.Null);
                Assert.That(CephEventRules.Argument(["BLUESTORE_SLOW_OP_ALERT"], 0), Is.Null);
                Assert.That(CephEventRules.Argument(["BLUESTORE_SLOW_OP_ALERT"], 169), Is.Null);
            });
        }

        void PastSlow_WhenTransientAlertsAndNoOngoingSlowness_ShouldListThemAll()
        {
            CephCheckDto Check(string code, bool muted = false) => new() { Code = code, Severity = "HEALTH_WARN", Message = code, Muted = muted };
            var checks = new[] { Check("OSD_SLOW_PING_TIME_BACK"), Check("BLUESTORE_SPURIOUS_READ_ERRORS"), Check("OSD_DOWN"), Check("OSD_SLOW_PING_TIME_FRONT", true) };

            Assert.Multiple(() =>
            {
                Assert.That(CephPastAlertRules.PastSlow(checks).Select(c => c.Code), Is.EqualTo(new[] { "OSD_SLOW_PING_TIME_BACK", "BLUESTORE_SPURIOUS_READ_ERRORS" }));
                Assert.That(CephPastAlertRules.Remaining(checks).Select(c => c.Code), Is.EqualTo(new[] { "OSD_DOWN", "OSD_SLOW_PING_TIME_FRONT" }), "données et sourdine restent");
                Assert.That(CephPastAlertRules.PastSlow([.. checks, Check("SLOW_OPS")]), Is.Empty, "une lenteur en cours : rien n'est masqué");
            });
        }

        void IsClearable_WhenTransientOrDataAlert_ShouldAcceptOnlyTheClosedAllowList()
        {
            Assert.Multiple(() =>
            {
                foreach (var code in new[] { "BLUESTORE_SLOW_OP_ALERT", "BLUESTORE_SPURIOUS_READ_ERRORS", "OSD_SLOW_PING_TIME_BACK", "OSD_SLOW_PING_TIME_FRONT" })
                    Assert.That(CephEventRules.IsClearable(code), Is.True, code);
                foreach (var code in new[] { "SLOW_OPS", "OSD_DOWN", "OSD_OUT", "PG_DEGRADED", "PG_AVAILABILITY", "PG_INCOMPLETE", "OSD_FULL", "OSD_NEARFULL",
                             "POOL_FULL", "MON_DOWN", "RECENT_CRASH", "bluestore_slow_op_alert", "", null })
                    Assert.That(CephEventRules.IsClearable(code), Is.False, code ?? "null");
            });
        }

        void MuteCommand_WhenBuilt_ShouldNeverBeSticky()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CephEventRules.MuteCommand("OSD_SLOW_PING_TIME_BACK", 24), Is.EqualTo("ceph health mute OSD_SLOW_PING_TIME_BACK 24h"));
                Assert.That(CephEventRules.MuteCommand("BLUESTORE_SLOW_OP_ALERT", 0), Is.EqualTo("ceph health mute BLUESTORE_SLOW_OP_ALERT 1h"), "borné");
                Assert.That(CephEventRules.MuteCommand("BLUESTORE_SLOW_OP_ALERT", 900), Does.Not.Contain("sticky").And.EndWith(" 168h"));
                Assert.That(CephEventRules.CrashCommand("2026-10-25_10:00:00.000000Z_abc"), Is.EqualTo("ceph crash archive 2026-10-25_10:00:00.000000Z_abc"));
            });
        }
    }
}
