using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ClusterNodeOpsRulesTests
{
    /// <summary>Renewal threshold: in 30 days.</summary>
    private static readonly DateTimeOffset _Soon = DateTimeOffset.UtcNow.AddDays(30);

    private static NodeCertificateDto Served(string file = "pve-ssl.pem", string fingerprint = "AB:CD:EF", int days = 20) =>
        new() { Filename = file, Served = true, Fingerprint = fingerprint, NotAfter = DateTimeOffset.UtcNow.AddDays(days) };

    private static CertificateNodeFacts Facts(bool acme = false, NodeCertificateDto? served = null, bool online = true, string? error = null) =>
        new("pve1", online, acme, error is null ? served ?? Served() : null, error);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Script_WhenOnlyOneFeatureIsChosen_ShouldDoOnlyThatOne", Script_WhenOnlyOneFeatureIsChosen_ShouldDoOnlyThatOne),
            ("Script_WhenTheNodeIsJoined_ShouldUpdateTheScriptThenRemoveTheBanner", Script_WhenTheNodeIsJoined_ShouldUpdateTheScriptThenRemoveTheBanner),
            ("Certificate_WhenValidBeyondTheThreshold_ShouldSkipWithItsExpiry", Certificate_WhenValidBeyondTheThreshold_ShouldSkipWithItsExpiry),
            ("Certificate_WhenImportedOfflineOrUnreadable_ShouldSkipWithTheReason", Certificate_WhenImportedOfflineOrUnreadable_ShouldSkipWithTheReason),
            ("Script_WhenOfflineNotJoinedOrTooOld_ShouldSkipWithTheReason", Script_WhenOfflineNotJoinedOrTooOld_ShouldSkipWithTheReason),
            ("SameFingerprint_WhenWrittenDifferently_ShouldCompareTheHexDigits", SameFingerprint_WhenWrittenDifferently_ShouldCompareTheHexDigits),
            ("Conflicts_WhenAClusterOperationRuns_ShouldBlockTheOtherOnes", Conflicts_WhenAClusterOperationRuns_ShouldBlockTheOtherOnes),
            ("Certificate_WhenSelfSigned_ShouldUseTheSshKeyOnlyOnAJoinedNode", Certificate_WhenSelfSigned_ShouldUseTheSshKeyOnlyOnAJoinedNode),
            ("Script_WhenScriptAndBannerAreUpToDate_ShouldHaveNothingToDo", Script_WhenScriptAndBannerAreUpToDate_ShouldHaveNothingToDo),
            ("Certificate_WhenAcmeIsConfigured_ShouldOrderThroughTheApi", Certificate_WhenAcmeIsConfigured_ShouldOrderThroughTheApi),
            ("Certificate_WhenAcmeHasNoCertificateYet_ShouldOrderTheFirstOneWhateverTheExpiry", Certificate_WhenAcmeHasNoCertificateYet_ShouldOrderTheFirstOneWhateverTheExpiry),
            ("Certificate_WhenTheWilcoPinsItsFingerprint_ShouldSkipTheNode", Certificate_WhenTheWilcoPinsItsFingerprint_ShouldSkipTheNode),
            ("Origin_ForPbs_ShouldPointToPbsPage", Origin_ForPbs_ShouldPointToPbsPage));

        // Job of the key script on a PBS: "Back to the origin" leads to its page, never to a datacenter page that does not exist.
        void Origin_ForPbs_ShouldPointToPbsPage()
        {
            Assert.That(ClusterNodeOpsRules.Origin("pbs-a", EndpointKind.Pbs), Does.StartWith("/pbs/"));
            Assert.That(ClusterNodeOpsRules.Origin("dc-a", EndpointKind.Pve), Does.StartWith("/datacenters/"));
        }

        void Script_WhenOnlyOneFeatureIsChosen_ShouldDoOnlyThatOne()
        {
            var late = NodeSshRules.ScriptVersion - 1;

            Assert.Multiple(() =>
            {
                Assert.That(ClusterNodeOpsRules.Script(true, true, late, SubscriptionNagState.Unknown, removeNag: false),
                    Is.EqualTo((true, string.Format(CultureInfo.CurrentCulture, Messages.ClusterOps_Plan_ScriptOnly, NodeScriptVersion.Text(late), NodeSshRules.ScriptVersionText))));
                Assert.That(ClusterNodeOpsRules.Script(true, true, NodeSshRules.ScriptVersion, SubscriptionNagState.Unknown, removeNag: false),
                    Is.EqualTo((false, Messages.ClusterOps_Skip_ScriptUpToDate)));
                Assert.That(ClusterNodeOpsRules.Script(true, true, late, SubscriptionNagState.Present, updateScript: false),
                    Is.EqualTo((true, Messages.ClusterOps_Plan_NagOnly)));
                Assert.That(ClusterNodeOpsRules.Script(true, true, null, SubscriptionNagState.Unknown, removeNag: false),
                    Is.EqualTo((true, Messages.ClusterOps_Plan_ScriptCheckOnly)));
                Assert.That(ClusterNodeOpsRules.Script(true, true, late, SubscriptionNagState.Unknown, false, false).Run, Is.False, "rien de coché");
            });
        }

        void Script_WhenTheNodeIsJoined_ShouldUpdateTheScriptThenRemoveTheBanner()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClusterNodeOpsRules.Script(true, true, NodeSshRules.ScriptVersion - 1, SubscriptionNagState.Removed).Run, Is.True);
                Assert.That(ClusterNodeOpsRules.Script(true, true, NodeSshRules.ScriptVersion, SubscriptionNagState.Present),
                    Is.EqualTo((true, Messages.ClusterOps_Plan_NagOnly)));
                Assert.That(ClusterNodeOpsRules.Script(true, true, NodeSshRules.ScriptVersion, SubscriptionNagState.Unknown).Run, Is.True, "bandeau illisible");
                Assert.That(ClusterNodeOpsRules.Script(true, true, null, SubscriptionNagState.Unknown), Is.EqualTo((true, Messages.ClusterOps_Plan_ScriptCheck)));
            });
        }

        void Certificate_WhenValidBeyondTheThreshold_ShouldSkipWithItsExpiry()
        {
            var selfSigned = ClusterNodeOpsRules.Certificate(Facts(served: Served(days: 600)), null, sshJoined: true, _Soon);
            var acme = ClusterNodeOpsRules.Certificate(Facts(acme: true, served: Served("pveproxy-ssl.pem", days: 45)), null, sshJoined: true, _Soon);

            Assert.Multiple(() =>
            {
                Assert.That(selfSigned.Renewal, Is.EqualTo(CertificateRenewal.Valid));
                Assert.That(selfSigned.Text, Does.StartWith("Valable jusqu'au ").And.EndWith(": sauté."));
                Assert.That(acme.Renewal, Is.EqualTo(CertificateRenewal.Valid), "pas de « force » ACME pour un certificat encore valable");
            });
        }

        void Certificate_WhenImportedOfflineOrUnreadable_ShouldSkipWithTheReason()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClusterNodeOpsRules.Certificate(Facts(served: Served("pveproxy-ssl.pem")), null, true, _Soon),
                    Is.EqualTo((CertificateRenewal.None, Messages.ClusterOps_Skip_Custom)));
                Assert.That(ClusterNodeOpsRules.Certificate(Facts(online: false), null, true, _Soon), Is.EqualTo((CertificateRenewal.None, Messages.ClusterOps_Skip_Offline)));
                Assert.That(ClusterNodeOpsRules.Certificate(Facts(error: "403"), null, true, _Soon).Text, Does.Contain("403"));
            });
        }

        void Script_WhenOfflineNotJoinedOrTooOld_ShouldSkipWithTheReason()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClusterNodeOpsRules.Script(false, true, 12, SubscriptionNagState.Unknown), Is.EqualTo((false, Messages.ClusterOps_Skip_Offline)));
                Assert.That(ClusterNodeOpsRules.Script(true, false, null, SubscriptionNagState.Unknown), Is.EqualTo((false, Messages.ClusterOps_Skip_NotJoined)));
                Assert.That(ClusterNodeOpsRules.Script(true, true, 1, SubscriptionNagState.Unknown).Run, Is.False, "version 1 : à recoller");
            });
        }

        void SameFingerprint_WhenWrittenDifferently_ShouldCompareTheHexDigits()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClusterNodeOpsRules.SameFingerprint("AB:cd:01", "abcd01"), Is.True);
                Assert.That(ClusterNodeOpsRules.SameFingerprint("AB:CD:01", "AB:CD:02"), Is.False);
                Assert.That(ClusterNodeOpsRules.SameFingerprint(null, null), Is.False);
            });
        }

        void Conflicts_WhenAClusterOperationRuns_ShouldBlockTheOtherOnes()
        {
            string[] blocking =
            [
                ToolIds.ClusterPower, ToolIds.Maintenance, ToolIds.NodeAdd, ToolIds.NodeRemove, ToolIds.ClusterCertificates, ToolIds.ClusterNodeScripts, ToolIds.QDeviceAdd,
                ToolIds.FirmwareUpdate
            ];

            Assert.Multiple(() =>
            {
                Assert.That(blocking.Select(ClusterNodeOpsRules.Conflicts), Is.All.True);
                Assert.That(ClusterNodeOpsRules.Conflicts(ToolIds.Onboot), Is.False);
            });
        }

        void Certificate_WhenSelfSigned_ShouldUseTheSshKeyOnlyOnAJoinedNode()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClusterNodeOpsRules.Certificate(Facts(), null, sshJoined: true, _Soon).Renewal, Is.EqualTo(CertificateRenewal.SelfSigned));
                Assert.That(ClusterNodeOpsRules.Certificate(Facts(), null, sshJoined: false, _Soon), Is.EqualTo((CertificateRenewal.None, Messages.ClusterOps_Skip_NoSsh)));
            });
        }

        void Script_WhenScriptAndBannerAreUpToDate_ShouldHaveNothingToDo()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClusterNodeOpsRules.Script(true, true, NodeSshRules.ScriptVersion, SubscriptionNagState.Removed),
                    Is.EqualTo((false, Messages.ClusterOps_Skip_UpToDate)));
            });
        }

        void Certificate_WhenAcmeIsConfigured_ShouldOrderThroughTheApi()
        {
            Assert.That(ClusterNodeOpsRules.Certificate(Facts(acme: true, served: Served("pveproxy-ssl.pem")), null, sshJoined: false, _Soon),
                Is.EqualTo((CertificateRenewal.Acme, Messages.ClusterOps_Plan_Acme)));
        }

        void Certificate_WhenAcmeHasNoCertificateYet_ShouldOrderTheFirstOneWhateverTheExpiry()
        {
            Assert.That(ClusterNodeOpsRules.Certificate(Facts(acme: true, served: Served(days: 600)), null, sshJoined: true, _Soon),
                Is.EqualTo((CertificateRenewal.Acme, Messages.ClusterOps_Plan_AcmeFirst)));
        }

        void Certificate_WhenTheWilcoPinsItsFingerprint_ShouldSkipTheNode()
        {
            var plan = ClusterNodeOpsRules.Certificate(Facts(acme: true), "abcdef", sshJoined: true, _Soon);

            Assert.That(plan, Is.EqualTo((CertificateRenewal.None, Messages.ClusterOps_Skip_Pinned)), "le renouveler couperait wilco");
        }
    }
}
