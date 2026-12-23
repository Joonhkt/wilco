using System.Diagnostics;
using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Past BlueStore slowness (no. 32·91): "Clean up the alerts" mutes it (non-sticky) only if no slowness
///     is ongoing; on the <c>ceph health detail -f json</c> JSON of a cluster of 9 OSDs (osd.0 to osd.8); "ceph-config-get" and
///     "ceph-mute" commands of the script and their allow list.
/// </summary>
[TestFixture]
public sealed class CephPastAlertRulesTests
{
    /// <summary>Health of a cluster: only BLUESTORE_SLOW_OP_ALERT, on the 9 OSDs, no ongoing slowness.</summary>
    private const string LaboHealth =
        """
        {"status": "HEALTH_WARN", "checks": {"BLUESTORE_SLOW_OP_ALERT": {"severity": "HEALTH_WARN", "summary": {"message": "9 OSD(s) experiencing slow operations in BlueStore", "count": 9},
         "detail": [{"message": "osd.0 observed slow operation indications in BlueStore"}, {"message": "osd.1 observed slow operation indications in BlueStore"},
         {"message": "osd.2 observed slow operation indications in BlueStore"}, {"message": "osd.3 observed slow operation indications in BlueStore"},
         {"message": "osd.4 observed slow operation indications in BlueStore"}, {"message": "osd.5 observed slow operation indications in BlueStore"},
         {"message": "osd.6 observed slow operation indications in BlueStore"}, {"message": "osd.7 observed slow operation indications in BlueStore"},
         {"message": "osd.8 observed slow operation indications in BlueStore"}], "muted": false}}, "mutes": []}
        """;

    private static IReadOnlyList<CephCheckDto> Checks(string health)
    {
        return CephStatusParser.Checks(JsonDocument.Parse($$"""{"health": {{health}}}""").RootElement);
    }

    private static CephCheckDto Check(string code, bool muted = false, string severity = "HEALTH_WARN") =>
        new() { Code = code, Severity = severity, Message = code, Muted = muted };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Commands_ShouldBeVersion32AndMuteWithoutStickyAfterControllingCodeAndDuration", Commands_ShouldBeVersion32AndMuteWithoutStickyAfterControllingCodeAndDuration),
            ("MuteSeconds_ShouldReadTheLifetimeAndFallBackTo24Hours", MuteSeconds_ShouldReadTheLifetimeAndFallBackTo24Hours),
            ("PastSlow_WhenASlownessAlertIsActive_ShouldNeverMuteAnything", PastSlow_WhenASlownessAlertIsActive_ShouldNeverMuteAnything),
            ("AnyToClean_ShouldCountCrashesAndPastSlownessButNotOtherAlerts", AnyToClean_ShouldCountCrashesAndPastSlownessButNotOtherAlerts),
            ("PastSlow_WhenOnlyTheBlueStoreAlertRemains_ShouldBePastWithItsNineOsds", PastSlow_WhenOnlyTheBlueStoreAlertRemains_ShouldBePastWithItsNineOsds),
            ("PastSlow_WhenTheSlownessAlertIsMutedOrTheBlueStoreAlertAlready_ShouldFollowTheMutes", PastSlow_WhenTheSlownessAlertIsMutedOrTheBlueStoreAlertAlready_ShouldFollowTheMutes),
            ("Osds_ShouldBeSortedByNumberWithoutDuplicates", Osds_ShouldBeSortedByNumberWithoutDuplicates));

        void Commands_ShouldBeVersion32AndMuteWithoutStickyAfterControllingCodeAndDuration()
        {
            var script = NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal);
            var text = script[script.IndexOf("ceph-config-get)", StringComparison.Ordinal)..];
            text = text[..text.IndexOf("ceph-upgrade)", StringComparison.Ordinal)];

            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(32));
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.CephConfigGet), Is.EqualTo(32));
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.CephMute), Is.EqualTo(32));
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.CephConfigGet), Is.False, "lecture : ni armement ni audit");
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.CephMute), Is.True, "armement et audit");
                Assert.That(NodeSshRules.Wire(NodeSshCommand.CephMute, "BLUESTORE_SLOW_OP_ALERT:86400"), Is.EqualTo("ceph-mute BLUESTORE_SLOW_OP_ALERT:86400"));
                Assert.That(NodeSshRules.RemoteNode(NodeSshCommand.CephMute, "BLUESTORE_SLOW_OP_ALERT:86400"), Is.Null, "le nœud lui-même");
                Assert.That(text, Does.Contain("ceph health mute \"$mute_code\" \"${mute_secs}s\""));
                Assert.That(text, Does.Contain("ceph config get osd \"$arg\""));
                Assert.That(text, Does.Not.Contain("sticky"), "non collante : Ceph la réaffiche d'elle-même si ça s'aggrave");
                Assert.That(text, Does.Not.Contain("eval").And.Not.Contain("sh -c").And.Not.Contain("@MUTE"));
                Assert.That(text.IndexOf("|| refuse", StringComparison.Ordinal), Is.LessThan(text.IndexOf("ceph health mute", StringComparison.Ordinal)), "contrôlé avant d'agir");
                Assert.That(text.AsSpan().IndexOfAnyExceptInRange((char)0, (char)127), Is.EqualTo(-1), "ASCII pur, commentaires compris");
            });
        }

        void MuteSeconds_ShouldReadTheLifetimeAndFallBackTo24Hours()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CephPastAlertRules.MuteSeconds("value=86400\n"), Is.EqualTo(86_400));
                Assert.That(CephPastAlertRules.MuteSeconds("value=7200"), Is.EqualTo(7_200));
                Assert.That(CephPastAlertRules.MuteSeconds("value=5"), Is.EqualTo(CephPastAlertRules.MinMuteSeconds), "borné en bas");
                Assert.That(CephPastAlertRules.MuteSeconds("value=99999999999"), Is.EqualTo(CephPastAlertRules.MaxMuteSeconds), "borné en haut");
                Assert.That(CephPastAlertRules.MuteSeconds("value=0"), Is.EqualTo(86_400));
                Assert.That(CephPastAlertRules.MuteSeconds("value=-3"), Is.EqualTo(86_400));
                Assert.That(CephPastAlertRules.MuteSeconds("value=abc"), Is.EqualTo(86_400));
                Assert.That(CephPastAlertRules.MuteSeconds(""), Is.EqualTo(86_400));
                Assert.That(CephPastAlertRules.MuteSeconds(null), Is.EqualTo(86_400));
                Assert.That(CephPastAlertRules.Duration(86_400), Is.EqualTo("1j"));
                Assert.That(CephPastAlertRules.Duration(5_400), Is.EqualTo("1h30"));
                Assert.That(CephPastAlertRules.Duration(600), Is.EqualTo("10 min"));
            });
        }

        void PastSlow_WhenASlownessAlertIsActive_ShouldNeverMuteAnything()
        {
            foreach (var active in new[] { "SLOW_OPS", "REQUEST_SLOW", "BLOCKED_OPS" })
            {
                var checks = new[] { Check("BLUESTORE_SLOW_OP_ALERT"), Check(active) };

                Assert.Multiple(() =>
                {
                    Assert.That(CephPastAlertRules.PastSlow(checks), Is.Empty, active);
                    Assert.That(CephPastAlertRules.AnyToClean(checks), Is.False, $"{active} : bouton grisé");
                    Assert.That(CephPastAlertRules.Remaining(checks).Select(c => c.Code), Is.EqualTo(new[] { "BLUESTORE_SLOW_OP_ALERT", active }), "les deux restent affichées");
                });
            }
        }

        void AnyToClean_ShouldCountCrashesAndPastSlownessButNotOtherAlerts()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CephPastAlertRules.AnyToClean([Check("RECENT_CRASH")]), Is.True);
                Assert.That(CephPastAlertRules.AnyToClean([Check("RECENT_CRASH", muted: true)]), Is.False);
                Assert.That(CephPastAlertRules.AnyToClean([Check("OSD_DOWN"), Check("POOL_TOO_FEW_PGS")]), Is.False);
                Assert.That(CephPastAlertRules.AnyToClean([]), Is.False);
                Assert.That(CephPastAlertRules.Remaining([Check("RECENT_CRASH"), Check("OSD_DOWN"), Check("BLUESTORE_SLOW_OP_ALERT")]).Select(c => c.Code), Is.EqualTo(new[] { "OSD_DOWN" }),
                    "plantage passé et lenteur passée sortent, l'alerte active reste");
            });
        }

        void PastSlow_WhenOnlyTheBlueStoreAlertRemains_ShouldBePastWithItsNineOsds()
        {
            var checks = Checks(LaboHealth);

            var past = CephPastAlertRules.PastSlow(checks);

            Assert.Multiple(() =>
            {
                Assert.That(past.Select(c => c.Code), Is.EqualTo(new[] { "BLUESTORE_SLOW_OP_ALERT" }));
                Assert.That(CephPastAlertRules.Osds(past[0]), Is.EqualTo(Enumerable.Range(0, 9).Select(i => $"osd.{i}")));
                Assert.That(CephPastAlertRules.AnyToClean(checks), Is.True, "le bouton est actif");
                Assert.That(CephPastAlertRules.Remaining(checks), Is.Empty, "rien ne reste affiché une fois masquée");
            });
        }

        void PastSlow_WhenTheSlownessAlertIsMutedOrTheBlueStoreAlertAlready_ShouldFollowTheMutes()
        {
            var mutedActive = new[] { Check("BLUESTORE_SLOW_OP_ALERT"), Check("SLOW_OPS", muted: true) };
            var alreadyMuted = new[] { Check("BLUESTORE_SLOW_OP_ALERT", muted: true) };

            Assert.Multiple(() =>
            {
                Assert.That(CephPastAlertRules.PastSlow(mutedActive), Has.Count.EqualTo(1), "une lenteur en sourdine n'est pas une lenteur en cours");
                Assert.That(CephPastAlertRules.PastSlow(alreadyMuted), Is.Empty, "déjà en sourdine : rien à refaire");
                Assert.That(CephPastAlertRules.AnyToClean(alreadyMuted), Is.False);
                Assert.That(CephPastAlertRules.Remaining(alreadyMuted).Select(c => c.Code), Is.EqualTo(new[] { "BLUESTORE_SLOW_OP_ALERT" }), "la sourdine reste visible");
            });
        }

        void Osds_ShouldBeSortedByNumberWithoutDuplicates()
        {
            var check = new CephCheckDto
            {
                Code = "BLUESTORE_SLOW_OP_ALERT", Message = "x",
                Details = ["osd.10 observed slow operation indications in BlueStore", "osd.9 observed slow operation indications in BlueStore", "osd.9 again", "not an osd", "osd.x"]
            };

            Assert.That(CephPastAlertRules.Osds(check), Is.EqualTo(new[] { "osd.9", "osd.10" }));
        }
    }

    /// <summary>The script's cases, run as is in a shell: refusal (code 2) outside the allow list or bounds; otherwise they reach the Ceph check (code 3, no Ceph here).</summary>
    private static readonly (string command, string argument, int exit)[] Script_ShouldRefuseAnythingOutsideTheWhitelistBeforeTouchingCephCases =
    [
        ("ceph-mute", "BLUESTORE_SLOW_OP_ALERT:86400", 3),
        ("ceph-mute", "BLUESTORE_SLOW_OP_ALERT:60", 3),
        ("ceph-mute", "BLUESTORE_SLOW_OP_ALERT:2592000", 3),
        ("ceph-mute", "BLUESTORE_SLOW_OP_ALERT:59", 2),
        ("ceph-mute", "BLUESTORE_SLOW_OP_ALERT:2592001", 2),
        ("ceph-mute", "BLUESTORE_SLOW_OP_ALERT:086400", 2),
        ("ceph-mute", "BLUESTORE_SLOW_OP_ALERT:-5", 2),
        ("ceph-mute", "BLUESTORE_SLOW_OP_ALERT:60:5", 2),
        ("ceph-mute", "BLUESTORE_SLOW_OP_ALERT", 2),
        ("ceph-mute", "BLUESTORE_SLOW_OP_ALERT:", 2),
        ("ceph-mute", "SLOW_OPS:86400", 2),
        ("ceph-mute", "OSD_DOWN:86400", 2),
        ("ceph-mute", "RECENT_CRASH:86400", 2),
        ("ceph-mute", "bluestore_slow_op_alert:86400", 2),
        ("ceph-mute", ":86400", 2),
        ("ceph-config-get", "bluestore_slow_ops_warn_lifetime", 3),
        ("ceph-config-get", "osd_max_backfills", 2),
        ("ceph-config-get", "bluestore_slow_ops_warn_lifetime2", 2),
        ("ceph-config-get", "", 2),
    ];

    [Test]
    public void Script_ShouldRefuseAnythingOutsideTheWhitelistBeforeTouchingCeph()
    {
        var fautes = new List<string>();
        foreach (var (command, argument, exit) in Script_ShouldRefuseAnythingOutsideTheWhitelistBeforeTouchingCephCases)
        {
            try { Check(command, argument, exit); }
            catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({command}, {argument}, {exit}) : {e.Message}"); }
        }
        Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

        void Check(string command, string argument, int exit)
        {
            if (!File.Exists("/bin/sh") || File.Exists("/etc/pve/ceph.conf"))
                Assert.Ignore("pas de /bin/sh, ou un vrai nœud Ceph");
            var script = NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal);
            var text = script[script.IndexOf("ceph-config-get)", StringComparison.Ordinal)..];
            text = text[..text.IndexOf("ceph-upgrade)", StringComparison.Ordinal)];
            var harness = "node=test\nrefuse() { echo refused >&2; exit 2; }\ncmd=\"$CMD\"\narg=\"$ARG\"\ncase \"$cmd\" in\n" + text + "\n*) refuse ;;\nesac\n";
            var info = new ProcessStartInfo("/bin/sh", ["-s"])
            {
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
                Environment = { ["CMD"] = command, ["ARG"] = argument, ["PATH"] = "/usr/bin:/bin" }
            };
            using var process = Process.Start(info)!;
            process.StandardInput.Write(harness);
            process.StandardInput.Close();
            var error = process.StandardError.ReadToEnd();
            process.StandardOutput.ReadToEnd();
            process.WaitForExit();

            Assert.That(process.ExitCode, Is.EqualTo(exit), error);
        }
    }
}
