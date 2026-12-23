using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Checks of a client read once, kept for everyone, rendered in the viewer's language.</summary>
[TestFixture]
public sealed class ClientCheckTextsTests
{
    private static (ClientChecksDto Checks, ClientCheckTexts Texts) Read(string server)
    {
        var texts = new ClientCheckTexts();
        var checks = LanguageScope.Render(server, () => new ClientChecksDto
        {
            Code = "acme",
            Vpn = new ClientVpnDto { Message = texts.Say(LocalText.Format(() => Messages.ClientChecks_NeverChecked, "vpn-check")) },
            Firewall = new ClientFirewallDto { Message = texts.Say(new LocalText(() => Messages.ClientChecks_SemaphoreNotConfigured)) },
            Certificate = new ClientCertificateDto { DnsMessage = texts.Say(new LocalText(() => Messages.ClientChecks_DnsNothingToCompare)) },
            Services = new ClientServicesDto { Message = "Uptime Kuma: timeout" }
        });
        return (checks, texts);
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("InLanguage_WhenEnglish_ShouldGiveEachMessageInEnglish (Languages.French)", () => InLanguage_WhenEnglish_ShouldGiveEachMessageInEnglish(Languages.French)),
            ("InLanguage_WhenEnglish_ShouldGiveEachMessageInEnglish (Languages.English)", () => InLanguage_WhenEnglish_ShouldGiveEachMessageInEnglish(Languages.English)),
            ("Say_WhenReadInAnyLanguage_ShouldKeepTheFrenchText (Languages.French)", () => Say_WhenReadInAnyLanguage_ShouldKeepTheFrenchText(Languages.French)),
            ("Say_WhenReadInAnyLanguage_ShouldKeepTheFrenchText (Languages.English)", () => Say_WhenReadInAnyLanguage_ShouldKeepTheFrenchText(Languages.English)),
            ("InLanguage_WhenTheNetworkWasReadInEnglish_ShouldSayRemoteNetworkInTheViewersLanguage", InLanguage_WhenTheNetworkWasReadInEnglish_ShouldSayRemoteNetworkInTheViewersLanguage),
            ("InLanguage_WhenFrench_ShouldGiveTheFrenchReadEvenIfReadInEnglish", InLanguage_WhenFrench_ShouldGiveTheFrenchReadEvenIfReadInEnglish),
            ("InLanguage_WhenMessageComesFromOutside_ShouldKeepIt", InLanguage_WhenMessageComesFromOutside_ShouldKeepIt));

        void InLanguage_WhenEnglish_ShouldGiveEachMessageInEnglish(string server)
        {
            var (checks, texts) = Read(server);

            var english = texts.InLanguage(checks, Languages.English);

            Assert.Multiple(() =>
            {
                Assert.That(english.Vpn.Message, Is.EqualTo("Never checked: no task of template \"vpn-check\" for this client."));
                Assert.That(english.Firewall.Message, Does.StartWith("Semaphore is not set up"));
                Assert.That(english.Certificate.DnsMessage, Does.StartWith("No public IP"));
            });
        }

        void Say_WhenReadInAnyLanguage_ShouldKeepTheFrenchText(string server)
        {
            var (checks, _) = Read(server);

            Assert.Multiple(() =>
            {
                Assert.That(checks.Vpn.Message, Is.EqualTo("Jamais vérifié : aucune tâche du template « vpn-check » pour ce client."));
                Assert.That(checks.Firewall.Message, Does.StartWith("Semaphore n'est pas réglé"));
            });
        }

        void InLanguage_WhenTheNetworkWasReadInEnglish_ShouldSayRemoteNetworkInTheViewersLanguage()
        {
            var checks = new ClientChecksDto
            {
                Code = "delta", Network = new ClientNetworkDto { VpnPeers = [new ClientNetworkEntryDto("10.44.0.0/24", "remote network"), new ClientNetworkEntryDto("1.2.3.4", "pare-feu")] }
            };

            var french = new ClientCheckTexts().InLanguage(checks, global::Entities.Localization.Languages.French);

            Assert.That(french.Network.VpnPeers.Select(e => e.Label), Is.EqualTo(new[] { "réseau distant", "pare-feu" }));
        }

        void InLanguage_WhenFrench_ShouldGiveTheFrenchReadEvenIfReadInEnglish()
        {
            var (checks, texts) = Read(Languages.English);

            Assert.That(texts.InLanguage(checks, Languages.French).Firewall.Message, Does.StartWith("Semaphore n'est pas réglé"));
        }

        void InLanguage_WhenMessageComesFromOutside_ShouldKeepIt()
        {
            var (checks, texts) = Read(Languages.French);

            Assert.That(texts.InLanguage(checks, Languages.English).Services.Message, Is.EqualTo("Uptime Kuma: timeout"));
        }
    }
}
