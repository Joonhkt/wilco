using System.Globalization;
using Entities.Localization;

namespace Wilco.Api.Tests.Entities;

/// <summary>Mails and notifications in each recipient's language: language picked, split by language, render culture.</summary>
[TestFixture]
public sealed class RecipientLanguagesTests
{
    private static readonly Dictionary<string, string> _Chosen = new(StringComparer.Ordinal) { ["julie@example.com"] = "en", ["paul@example.com"] = "fr" };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Render_WhenLanguageGiven_ShouldUseItsCultureThenRestoreTheCallerOne", Render_WhenLanguageGiven_ShouldUseItsCultureThenRestoreTheCallerOne),
            ("Group_WhenRecipientsSpeakTwoLanguages_ShouldSendOneMailPerLanguageInOrder", Group_WhenRecipientsSpeakTwoLanguages_ShouldSendOneMailPerLanguageInOrder),
            ("LocalText_WhenRenderedInTwoLanguages_ShouldReadTheFormatAndValuesEachTime", LocalText_WhenRenderedInTwoLanguages_ShouldReadTheFormatAndValuesEachTime),
            ("LocalText_WhenAlreadyWritten_ShouldStayAsItIsAndCompareByText", LocalText_WhenAlreadyWritten_ShouldStayAsItIsAndCompareByText),
            ("Render_WhenTheRenderingThrows_ShouldStillRestoreTheCulture", Render_WhenTheRenderingThrows_ShouldStillRestoreTheCulture),
            ("Group_WhenAnAddressIsRepeatedOrEmpty_ShouldKeepItOnce", Group_WhenAnAddressIsRepeatedOrEmpty_ShouldKeepItOnce),
            ("""Of_WhenRecipientGiven_ShouldPreferTheChoiceThenTheDefault (" Julie@Example.com ", "fr", "en")""", () => Of_WhenRecipientGiven_ShouldPreferTheChoiceThenTheDefault(" Julie@Example.com ", "fr", "en")),
            ("""Of_WhenRecipientGiven_ShouldPreferTheChoiceThenTheDefault ("paul@example.com", "en", "fr")""", () => Of_WhenRecipientGiven_ShouldPreferTheChoiceThenTheDefault("paul@example.com", "en", "fr")),
            ("""Of_WhenRecipientGiven_ShouldPreferTheChoiceThenTheDefault ("inconnu@client.example", "en", "en")""", () => Of_WhenRecipientGiven_ShouldPreferTheChoiceThenTheDefault("inconnu@client.example", "en", "en")),
            ("""Of_WhenRecipientGiven_ShouldPreferTheChoiceThenTheDefault ("inconnu@client.example", null, "fr")""", () => Of_WhenRecipientGiven_ShouldPreferTheChoiceThenTheDefault("inconnu@client.example", null, "fr")),
            ("""Of_WhenRecipientGiven_ShouldPreferTheChoiceThenTheDefault (null, "en", "en")""", () => Of_WhenRecipientGiven_ShouldPreferTheChoiceThenTheDefault(null, "en", "en")),
            ("Group_WhenNoRecipient_ShouldReturnNoGroup", Group_WhenNoRecipient_ShouldReturnNoGroup));

        void Render_WhenLanguageGiven_ShouldUseItsCultureThenRestoreTheCallerOne()
        {
            using var _ = new LanguageScope(Languages.French);

            var rendered = LanguageScope.Render(Languages.English, () => $"{CultureInfo.CurrentUICulture.Name} {1.5.ToString(CultureInfo.CurrentCulture)}");

            Assert.Multiple(() =>
            {
                Assert.That(rendered, Is.EqualTo("en-GB 1.5"));
                Assert.That(CultureInfo.CurrentCulture.Name, Is.EqualTo("fr-FR"));
                Assert.That(CultureInfo.CurrentUICulture.Name, Is.EqualTo("fr-FR"));
            });
        }

        void Group_WhenRecipientsSpeakTwoLanguages_ShouldSendOneMailPerLanguageInOrder()
        {
            var groups = RecipientLanguages.Group(["it@example.com", "Julie@example.com", "paul@example.com", "bob@client.example"], _Chosen, "fr");

            Assert.Multiple(() =>
            {
                Assert.That(groups.Select(g => g.Language), Is.EqualTo(new[] { "fr", "en" }));
                Assert.That(groups[0].Recipients, Is.EqualTo(new[] { "it@example.com", "paul@example.com", "bob@client.example" }));
                Assert.That(groups[1].Recipients, Is.EqualTo(new[] { "Julie@example.com" }), "adresse gardée telle qu'écrite");
            });
        }

        void LocalText_WhenRenderedInTwoLanguages_ShouldReadTheFormatAndValuesEachTime()
        {
            var formats = new Dictionary<string, string>(StringComparer.Ordinal) { ["fr"] = "Stockage à {0:N1} %", ["en"] = "Storage at {0:N1}%" };
            var text = LocalText.Format(() => formats[CultureInfo.CurrentUICulture.TwoLetterISOLanguageName], 91.5);

            Assert.Multiple(() =>
            {
                Assert.That(LanguageScope.Render(Languages.French, text.ToString), Is.EqualTo("Stockage à 91,5 %"));
                Assert.That(LanguageScope.Render(Languages.English, text.ToString), Is.EqualTo("Storage at 91.5%"));
            });
        }

        void LocalText_WhenAlreadyWritten_ShouldStayAsItIsAndCompareByText()
        {
            LocalText written = "Nœud pve-01 hors ligne";

            Assert.Multiple(() =>
            {
                Assert.That(LanguageScope.Render(Languages.English, written.ToString), Is.EqualTo("Nœud pve-01 hors ligne"));
                Assert.That(written, Is.EqualTo((LocalText)"Nœud pve-01 hors ligne"));
            });
        }

        void Render_WhenTheRenderingThrows_ShouldStillRestoreTheCulture()
        {
            using var _ = new LanguageScope(Languages.French);

            Assert.Throws<InvalidOperationException>(() => LanguageScope.Render<string>(Languages.English, () => throw new InvalidOperationException()));
            Assert.That(CultureInfo.CurrentUICulture.Name, Is.EqualTo("fr-FR"));
        }

        void Group_WhenAnAddressIsRepeatedOrEmpty_ShouldKeepItOnce() =>
            Assert.That(RecipientLanguages.Group(["julie@example.com", " JULIE@example.com", "", "  "], _Chosen, "fr").Single().Recipients,
                Is.EqualTo(new[] { "julie@example.com" }));

        void Of_WhenRecipientGiven_ShouldPreferTheChoiceThenTheDefault(string? recipient, string? fallback, string expected) =>
            Assert.That(RecipientLanguages.Of(recipient, _Chosen, fallback), Is.EqualTo(expected));

        void Group_WhenNoRecipient_ShouldReturnNoGroup() => Assert.That(RecipientLanguages.Group([], _Chosen, "fr"), Is.Empty);
    }
}
