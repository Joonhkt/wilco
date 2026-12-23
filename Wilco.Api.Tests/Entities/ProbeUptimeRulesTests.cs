using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ProbeUptimeRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("FromGatus_WhenEndpointsOfTwoClients_ShouldKeepOnlyTheClientGroupWithItsState", FromGatus_WhenEndpointsOfTwoClients_ShouldKeepOnlyTheClientGroupWithItsState),
            ("Summarize_WhenProbesAreMeasured_ShouldAverageAndNameTheLowest", Summarize_WhenProbesAreMeasured_ShouldAverageAndNameTheLowest),
            ("Summarize_WhenNothingIsMeasured_ShouldGiveNull", Summarize_WhenNothingIsMeasured_ShouldGiveNull),
            ("""Choose_WhenChoiceAndConnectors_ShouldGiveOneSource ("", true, true, ProbeSource.Gatus)""", () => Choose_WhenChoiceAndConnectors_ShouldGiveOneSource("", true, true, ProbeSource.Gatus)),
            ("""Choose_WhenChoiceAndConnectors_ShouldGiveOneSource ("", false, true, ProbeSource.UptimeKuma)""", () => Choose_WhenChoiceAndConnectors_ShouldGiveOneSource("", false, true, ProbeSource.UptimeKuma)),
            ("""Choose_WhenChoiceAndConnectors_ShouldGiveOneSource ("", false, false, ProbeSource.None)""", () => Choose_WhenChoiceAndConnectors_ShouldGiveOneSource("", false, false, ProbeSource.None)),
            ("""Choose_WhenChoiceAndConnectors_ShouldGiveOneSource ("uptime-kuma", true, true, ProbeSource.UptimeKuma)""", () => Choose_WhenChoiceAndConnectors_ShouldGiveOneSource("uptime-kuma", true, true, ProbeSource.UptimeKuma)),
            ("""Choose_WhenChoiceAndConnectors_ShouldGiveOneSource ("gatus", true, true, ProbeSource.Gatus)""", () => Choose_WhenChoiceAndConnectors_ShouldGiveOneSource("gatus", true, true, ProbeSource.Gatus)),
            ("""Choose_WhenChoiceAndConnectors_ShouldGiveOneSource ("gatus", false, true, ProbeSource.None)""", () => Choose_WhenChoiceAndConnectors_ShouldGiveOneSource("gatus", false, true, ProbeSource.None)),
            ("""NoProbeMessage_WhenClientHasNoProbe_ShouldNameTheSourceRead (ProbeSource.Gatus, "Aucune sonde Gatus pour ce client (groupe = code du client).")""", () => NoProbeMessage_WhenClientHasNoProbe_ShouldNameTheSourceRead(ProbeSource.Gatus, "Aucune sonde Gatus pour ce client (groupe = code du client).")),
            ("""NoProbeMessage_WhenClientHasNoProbe_ShouldNameTheSourceRead (ProbeSource.UptimeKuma, "Aucune sonde Uptime Kuma pour ce client (filtre ou étiquette à préciser dans sa fiche du registre).")""", () => NoProbeMessage_WhenClientHasNoProbe_ShouldNameTheSourceRead(ProbeSource.UptimeKuma, "Aucune sonde Uptime Kuma pour ce client (filtre ou étiquette à préciser dans sa fiche du registre).")),
            ("""NoProbeMessage_WhenClientHasNoProbe_ShouldNameTheSourceRead (ProbeSource.None, "Connecteur des sondes non réglé.")""", () => NoProbeMessage_WhenClientHasNoProbe_ShouldNameTheSourceRead(ProbeSource.None, "Connecteur des sondes non réglé.")),
            ("""NoCertificateMessage_WhenExpiryUnknown_ShouldFollowTheSourceRead (ProbeSource.Gatus, "[CERTIFICATE_EXPIRATION]", "Uptime Kuma")""", () => NoCertificateMessage_WhenExpiryUnknown_ShouldFollowTheSourceRead(ProbeSource.Gatus, "[CERTIFICATE_EXPIRATION]", "Uptime Kuma")),
            ("""NoCertificateMessage_WhenExpiryUnknown_ShouldFollowTheSourceRead (ProbeSource.UptimeKuma, "Uptime Kuma", "Gatus")""", () => NoCertificateMessage_WhenExpiryUnknown_ShouldFollowTheSourceRead(ProbeSource.UptimeKuma, "Uptime Kuma", "Gatus")),
            ("""NoCertificateMessage_WhenExpiryUnknown_ShouldFollowTheSourceRead (ProbeSource.None, "connecteur des sondes non réglé", "Uptime Kuma")""", () => NoCertificateMessage_WhenExpiryUnknown_ShouldFollowTheSourceRead(ProbeSource.None, "connecteur des sondes non réglé", "Uptime Kuma")));

        void FromGatus_WhenEndpointsOfTwoClients_ShouldKeepOnlyTheClientGroupWithItsState()
        {
            GatusEndpointDto[] endpoints =
            [
                new() { Key = "acme-sa_site-web", Name = "Site web", Group = "acme_sa", Healthy = true },
                new() { Key = "acme-sa_vpn", Name = "VPN", Group = "acme_sa", Healthy = false, FailedCondition = "[CONNECTED] == true" },
                new() { Key = "acme_site", Name = "Site", Group = "acme", Healthy = true }
            ];
            var mine = ProbeSourceRules.OfClient(ProbeSourceRules.FromGatus(endpoints), "acme_sa");
            Assert.Multiple(() =>
            {
                Assert.That(mine.Select(m => m.Name), Is.EqualTo(new[] { "Site web", "VPN" }));
                Assert.That(mine.Select(m => m.Status), Is.EqualTo(new[] { UptimeStatus.Up, UptimeStatus.Down }));
                Assert.That(ProbeSourceRules.OfClient(ProbeSourceRules.FromGatus(endpoints), "acme"), Has.Count.EqualTo(1));
            });
        }

        void Summarize_WhenProbesAreMeasured_ShouldAverageAndNameTheLowest()
        {
            var summary = ProbeUptimeRules.Summarize([("web", 1.0), ("api", 0.9984), ("vpn", null)]);
            Assert.Multiple(() =>
            {
                Assert.That(summary!.Average, Is.EqualTo(0.9992).Within(1e-9));
                Assert.That(summary.LowestName, Is.EqualTo("api"));
                Assert.That(summary.Lowest, Is.EqualTo(0.9984));
                Assert.That(summary.Count, Is.EqualTo(2));
            });
        }

        void Summarize_WhenNothingIsMeasured_ShouldGiveNull() =>
            Assert.That(ProbeUptimeRules.Summarize([("web", null)]), Is.Null);

        void Choose_WhenChoiceAndConnectors_ShouldGiveOneSource(string choice, bool gatusReady, bool kumaReady, ProbeSource expected) =>
            Assert.That(ProbeSourceRules.Choose(choice, gatusReady, kumaReady), Is.EqualTo(expected));

        void NoProbeMessage_WhenClientHasNoProbe_ShouldNameTheSourceRead(ProbeSource source, string expected) =>
            Assert.That(ProbeSourceRules.NoProbeMessage(source), Is.EqualTo(expected));

        void NoCertificateMessage_WhenExpiryUnknown_ShouldFollowTheSourceRead(ProbeSource source, string included, string excluded) =>
            Assert.That(ProbeSourceRules.NoCertificateMessage(source), Does.Contain(included).And.Not.Contain(excluded));
    }
}
