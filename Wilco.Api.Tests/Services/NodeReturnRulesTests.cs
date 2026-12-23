using System.ComponentModel;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using Entities.Models;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class NodeReturnRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 25, 22, 41, 5, TimeSpan.Zero);

    private static readonly byte[] _Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("IcmpUnavailable_WhenTheContainerHasNoRightOrNoPingTool_ShouldFallBackToTcp", IcmpUnavailable_WhenTheContainerHasNoRightOrNoPingTool_ShouldFallBackToTcp),
            ("IcmpUnavailable_WhenTheNodeIsSimplyUnreachable_ShouldKeepPinging", IcmpUnavailable_WhenTheNodeIsSimplyUnreachable_ShouldKeepPinging),
            ("Screenshot_WhenTheAnswerHasNoImage_ShouldGiveNull", Screenshot_WhenTheAnswerHasNoImage_ShouldGiveNull),
            ("ImageType_WhenTheSignatureIsKnown_ShouldGiveItsMimeType", ImageType_WhenTheSignatureIsKnown_ShouldGiveItsMimeType),
            ("Screenshot_WhenTheFieldIsNamedOtherwise_ShouldTakeTheFirstBase64Image", Screenshot_WhenTheFieldIsNamedOtherwise_ShouldTakeTheFirstBase64Image),
            ("Deadline_WhenTheFirstWaitAlreadySetIt_ShouldKeepItForTheNextWaits", Deadline_WhenTheFirstWaitAlreadySetIt_ShouldKeepItForTheNextWaits),
            ("Screenshot_WhenDellAnswersServerScreenShotFile_ShouldDecodeThePng", Screenshot_WhenDellAnswersServerScreenShotFile_ShouldDecodeThePng),
            ("Deadline_WhenNoneIsSet_ShouldCountTheLimitFromNow", Deadline_WhenNoneIsSet_ShouldCountTheLimitFromNow),
            ("Deadline_WhenItIsPast_ShouldStartAgainForARetriedWait", Deadline_WhenItIsPast_ShouldStartAgainForARetriedWait),
            ("InventoryStale_WhenTheNodeIsProbedAgainAndAgain_ShouldInvalidateOnlyOnChange", InventoryStale_WhenTheNodeIsProbedAgainAndAgain_ShouldInvalidateOnlyOnChange),
            ("IsBack_WhenTheClusterSeesTheNode_ShouldNeedOnlineAndAFreshUptime (true, 30, 1000, true)", () => IsBack_WhenTheClusterSeesTheNode_ShouldNeedOnlineAndAFreshUptime(true, 30, 1000, true)),
            ("IsBack_WhenTheClusterSeesTheNode_ShouldNeedOnlineAndAFreshUptime (true, 2000, 1000, false)", () => IsBack_WhenTheClusterSeesTheNode_ShouldNeedOnlineAndAFreshUptime(true, 2000, 1000, false)),
            ("IsBack_WhenTheClusterSeesTheNode_ShouldNeedOnlineAndAFreshUptime (false, 30, 1000, false)", () => IsBack_WhenTheClusterSeesTheNode_ShouldNeedOnlineAndAFreshUptime(false, 30, 1000, false)),
            ("ShowsScreen_WhenTheCardIsKnown_ShouldOnlyCaptureAnIdrac (ManagementCardKind.Idrac, true)", () => ShowsScreen_WhenTheCardIsKnown_ShouldOnlyCaptureAnIdrac(ManagementCardKind.Idrac, true)),
            ("ShowsScreen_WhenTheCardIsKnown_ShouldOnlyCaptureAnIdrac (ManagementCardKind.Ilo, false)", () => ShowsScreen_WhenTheCardIsKnown_ShouldOnlyCaptureAnIdrac(ManagementCardKind.Ilo, false)),
            ("ShowsScreen_WhenTheCardIsKnown_ShouldOnlyCaptureAnIdrac (ManagementCardKind.Redfish, false)", () => ShowsScreen_WhenTheCardIsKnown_ShouldOnlyCaptureAnIdrac(ManagementCardKind.Redfish, false)),
            ("ShowsScreen_WhenTheCardIsKnown_ShouldOnlyCaptureAnIdrac (ManagementCardKind.Ipmi, false)", () => ShowsScreen_WhenTheCardIsKnown_ShouldOnlyCaptureAnIdrac(ManagementCardKind.Ipmi, false)),
            ("ShowsScreen_WhenTheCardIsKnown_ShouldOnlyCaptureAnIdrac (null, false)", () => ShowsScreen_WhenTheCardIsKnown_ShouldOnlyCaptureAnIdrac(null, false)),
            ("Hint_WhenNoPingPastItsDelay_ShouldAdvisePowerAndCables", Hint_WhenNoPingPastItsDelay_ShouldAdvisePowerAndCables),
            ("Hint_WhenPingButNoSshPastItsDelay_ShouldOfferTheIpmi", Hint_WhenPingButNoSshPastItsDelay_ShouldOfferTheIpmi),
            ("Hint_WhenSshButNoProxmoxPastItsDelay_ShouldOfferTheShell", Hint_WhenSshButNoProxmoxPastItsDelay_ShouldOfferTheShell),
            ("Hint_WhenBeforeTheDelayOrAllBack_ShouldGiveNone", Hint_WhenBeforeTheDelayOrAllBack_ShouldGiveNone),
            ("SshBack_WhenTheMaintenanceKeyIsUsable_ShouldNeedTheKeyNotOnlyTheBanner", SshBack_WhenTheMaintenanceKeyIsUsable_ShouldNeedTheKeyNotOnlyTheBanner),
            ("ProxmoxBack_WhenQuorumIsLostOrAbsent_ShouldWaitOnlyForALostQuorum", ProxmoxBack_WhenQuorumIsLostOrAbsent_ShouldWaitOnlyForALostQuorum),
            ("AnswersTcp_WhenTheHostRefusesThePort_ShouldCountAsAPingReply", AnswersTcp_WhenTheHostRefusesThePort_ShouldCountAsAPingReply),
            ("IsSshBanner_WhenTheFirstLineIsRead_ShouldOnlyAcceptSsh", IsSshBanner_WhenTheFirstLineIsRead_ShouldOnlyAcceptSsh),
            ("Mark_WhenACheckPassesAgain_ShouldKeepItsFirstTime", Mark_WhenACheckPassesAgain_ShouldKeepItsFirstTime));

        void Hint_WhenNoPingPastItsDelay_ShouldAdvisePowerAndCables() =>
            Assert.That(NodeReturnRules.Hint(NodeReturnRules.Stuck(false, false, false), TimeSpan.FromMinutes(8), TimeSpan.FromMinutes(8)), Is.EqualTo(NodeReturnHint.PowerAndCables));

        void Hint_WhenPingButNoSshPastItsDelay_ShouldOfferTheIpmi() =>
            Assert.That(NodeReturnRules.Hint(NodeReturnRules.Stuck(true, false, false), TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(3)), Is.EqualTo(NodeReturnHint.Ipmi));

        void Hint_WhenSshButNoProxmoxPastItsDelay_ShouldOfferTheShell() =>
            Assert.That(NodeReturnRules.Hint(NodeReturnRules.Stuck(true, true, false), TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(3)), Is.EqualTo(NodeReturnHint.Shell));

        void Hint_WhenBeforeTheDelayOrAllBack_ShouldGiveNone()
        {
            Assert.That(NodeReturnRules.Hint(NodeReturnStage.Ping, TimeSpan.FromMinutes(7), TimeSpan.FromMinutes(8)), Is.EqualTo(NodeReturnHint.None));
            Assert.That(NodeReturnRules.Hint(NodeReturnRules.Stuck(true, true, true), TimeSpan.FromHours(1), TimeSpan.FromMinutes(1)), Is.EqualTo(NodeReturnHint.None));
        }

        void SshBack_WhenTheMaintenanceKeyIsUsable_ShouldNeedTheKeyNotOnlyTheBanner()
        {
            Assert.That(NodeReturnRules.SshBack(banner: true, keyUsable: true, keyAccepted: false), Is.False);
            Assert.That(NodeReturnRules.SshBack(banner: true, keyUsable: true, keyAccepted: true), Is.True);
            Assert.That(NodeReturnRules.SshBack(banner: true, keyUsable: false, keyAccepted: false), Is.True);
            Assert.That(NodeReturnRules.SshBack(banner: false, keyUsable: false, keyAccepted: false), Is.False);
        }

        void ProxmoxBack_WhenQuorumIsLostOrAbsent_ShouldWaitOnlyForALostQuorum()
        {
            Assert.That(NodeReturnRules.ProxmoxBack(api: true, back: true, quorate: false), Is.False);
            Assert.That(NodeReturnRules.ProxmoxBack(api: true, back: true, quorate: null), Is.True);
            Assert.That(NodeReturnRules.ProxmoxBack(api: false, back: true, quorate: true), Is.False);
            Assert.That(NodeReturnRules.ProxmoxBack(api: true, back: false, quorate: true), Is.False);
        }

        void AnswersTcp_WhenTheHostRefusesThePort_ShouldCountAsAPingReply()
        {
            Assert.That(NodeReturnRules.AnswersTcp(reached: false, refused: true), Is.True);
            Assert.That(NodeReturnRules.AnswersTcp(reached: false, refused: false), Is.False);
        }

        void IsSshBanner_WhenTheFirstLineIsRead_ShouldOnlyAcceptSsh()
        {
            Assert.That(NodeReturnRules.IsSshBanner("SSH-2.0-OpenSSH_9.2p1 Debian-2+deb12u3\r\n"), Is.True);
            Assert.That(NodeReturnRules.IsSshBanner("HTTP/1.1 400 Bad Request"), Is.False);
            Assert.That(NodeReturnRules.IsSshBanner(""), Is.False);
        }

        void Mark_WhenACheckPassesAgain_ShouldKeepItsFirstTime()
        {
            IReadOnlyList<NodeReturnCheckDto> checks = [new(NodeReturnCheck.ProxmoxApi, null), new(NodeReturnCheck.ClusterOnline, null)];
            var first = NodeReturnRules.Mark(checks, new HashSet<NodeReturnCheck> { NodeReturnCheck.ProxmoxApi }, _Now);
            var second = NodeReturnRules.Mark(first, new HashSet<NodeReturnCheck> { NodeReturnCheck.ProxmoxApi, NodeReturnCheck.ClusterOnline }, _Now.AddSeconds(5));
            Assert.That(second, Is.EqualTo(new[] { new NodeReturnCheckDto(NodeReturnCheck.ProxmoxApi, _Now), new NodeReturnCheckDto(NodeReturnCheck.ClusterOnline, _Now.AddSeconds(5)) }));
        }

        void IcmpUnavailable_WhenTheContainerHasNoRightOrNoPingTool_ShouldFallBackToTcp()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeReturnRules.IcmpUnavailable(new PingException("ping", new SocketException((int)SocketError.AccessDenied))), Is.True);
                Assert.That(NodeReturnRules.IcmpUnavailable(new PingException("ping", new Win32Exception(2))), Is.True, "utilitaire ping absent");
                Assert.That(NodeReturnRules.IcmpUnavailable(new UnauthorizedAccessException()), Is.True);
                Assert.That(NodeReturnRules.IcmpUnavailable(new PlatformNotSupportedException()), Is.True);
            });
        }

        void IcmpUnavailable_WhenTheNodeIsSimplyUnreachable_ShouldKeepPinging()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeReturnRules.IcmpUnavailable(new PingException("ping", new SocketException((int)SocketError.HostUnreachable))), Is.False);
                Assert.That(NodeReturnRules.IcmpUnavailable(new PingException("ping", new SocketException((int)SocketError.HostNotFound))), Is.False);
                Assert.That(NodeReturnRules.IcmpUnavailable(new PingException("ping")), Is.False);
                Assert.That(NodeReturnRules.IcmpUnavailable(new TimeoutException()), Is.False);
            });
        }

        void Screenshot_WhenTheAnswerHasNoImage_ShouldGiveNull()
        {
            var text = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["ServerScreenShotFile"] = Convert.ToBase64String("pas une image ici"u8.ToArray()) });
            Assert.Multiple(() =>
            {
                Assert.That(NodeReturnRules.Screenshot(text), Is.Null, "base64 qui n'est pas une image");
                Assert.That(NodeReturnRules.Screenshot(null), Is.Null, "réponse vide (204)");
                Assert.That(NodeReturnRules.Screenshot(JsonSerializer.SerializeToElement(new { ServerScreenShotFile = "%%%%%%%%%%%%%%%%%%%%" })), Is.Null, "pas du base64");
            });
        }

        void ImageType_WhenTheSignatureIsKnown_ShouldGiveItsMimeType()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeReturnRules.ImageType(_Png), Is.EqualTo("image/png"));
                Assert.That(NodeReturnRules.ImageType([0xFF, 0xD8, 0xFF, 0xE0]), Is.EqualTo("image/jpeg"));
                Assert.That(NodeReturnRules.ImageType("GIF89a"u8), Is.Null);
            });
        }

        void Screenshot_WhenTheFieldIsNamedOtherwise_ShouldTakeTheFirstBase64Image()
        {
            var body = JsonSerializer.SerializeToElement(new Dictionary<string, string>
            {
                ["@Message.ExtendedInfo"] = "Successfully completed the operation.", ["ScreenShotFile"] = Convert.ToBase64String(_Png)
            });
            Assert.That(NodeReturnRules.Screenshot(body), Is.EqualTo(_Png));
        }

        void Deadline_WhenTheFirstWaitAlreadySetIt_ShouldKeepItForTheNextWaits()
        {
            // Ping answered in 3 min: the Proxmox interface and the cluster only have 17 min left, not 20 more each.
            var shared = _Now.AddMinutes(17);
            Assert.That(NodeReturnRules.Deadline(shared, _Now, TimeSpan.FromMinutes(20)), Is.EqualTo(shared));
        }

        void Screenshot_WhenDellAnswersServerScreenShotFile_ShouldDecodeThePng()
        {
            var body = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["ServerScreenShotFile"] = Convert.ToBase64String(_Png) });
            Assert.That(NodeReturnRules.Screenshot(body), Is.EqualTo(_Png));
        }

        void Deadline_WhenNoneIsSet_ShouldCountTheLimitFromNow() =>
            Assert.That(NodeReturnRules.Deadline(null, _Now, TimeSpan.FromMinutes(20)), Is.EqualTo(_Now.AddMinutes(20)));

        void Deadline_WhenItIsPast_ShouldStartAgainForARetriedWait() =>
            Assert.That(NodeReturnRules.Deadline(_Now.AddSeconds(-1), _Now, TimeSpan.FromMinutes(20)), Is.EqualTo(_Now.AddMinutes(20)));

        void IsBack_WhenTheClusterSeesTheNode_ShouldNeedOnlineAndAFreshUptime(bool online, long uptime, long before, bool expected) =>
            Assert.That(NodeReturnRules.IsBack(online, uptime, before), Is.EqualTo(expected));

        void ShowsScreen_WhenTheCardIsKnown_ShouldOnlyCaptureAnIdrac(ManagementCardKind? kind, bool expected) =>
            Assert.That(NodeReturnRules.ShowsScreen(kind), Is.EqualTo(expected));
    }

    private static void InventoryStale_WhenTheNodeIsProbedAgainAndAgain_ShouldInvalidateOnlyOnChange()
    {
        bool?[] probes = [true, true, false, false, null, false, true, true];
        bool? before = null;
        var invalidations = 0;
        foreach (var now in probes)
        {
            if (NodeReturnRules.InventoryStale(before, now))
                invalidations++;
            before = now ?? before;
        }

        Assert.That(invalidations, Is.EqualTo(3), "première lecture, passage hors ligne, retour en ligne ; jamais à chaque essai");
    }
}
