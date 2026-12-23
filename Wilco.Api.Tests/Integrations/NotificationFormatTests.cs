using Wilco.Api.Integrations;

namespace Wilco.Api.Tests.Integrations;

[TestFixture]
public sealed class NotificationFormatTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("AbsoluteLink_ShouldResolveAppPathsOnThePublicAddressOnly", AbsoluteLink_ShouldResolveAppPathsOnThePublicAddressOnly),
            ("Html_ShouldEscapeTextKeepParagraphsAndLineBreaks", Html_ShouldEscapeTextKeepParagraphsAndLineBreaks),
            ("Text_ShouldAppendFactsLinkAndSignature", Text_ShouldAppendFactsLinkAndSignature),
            ("TicketHtml_ShouldListFactsAndLink", TicketHtml_ShouldListFactsAndLink),
            ("Html_ShouldKeepAccentedLettersAsUtf8", Html_ShouldKeepAccentedLettersAsUtf8),
            ("Html_WhenEnglishCulture_ShouldSetLangEn", Html_WhenEnglishCulture_ShouldSetLangEn),
            ("Html_WithoutLink_ShouldHaveNoButton", Html_WithoutLink_ShouldHaveNoButton),
            ("SingleLine_ShouldJoinLines", SingleLine_ShouldJoinLines));

        void AbsoluteLink_ShouldResolveAppPathsOnThePublicAddressOnly()
        {
            (string? publicUrl, string? link, string? expected)[] cases =
            [
                ("https://wilco.example.com", "/lab/environments/abc", "https://wilco.example.com/lab/environments/abc"),
                ("https://wilco.example.com/", "/lab", "https://wilco.example.com/lab"),
                (null, "https://odoo.example.com/web#id=4", "https://odoo.example.com/web#id=4"),
                (null, "/lab/environments/abc", null),
                ("https://wilco.example.com", "//pirate.example.com/x", null),
                ("https://wilco.example.com", "javascript:alert(1)", null),
                ("pas une url", "/lab", null),
                ("https://wilco.example.com", null, null),
            ];
            var fautes = new List<string>();
            foreach (var (publicUrl, link, expected) in cases)
            {
                var obtenu = NotificationFormat.AbsoluteLink(publicUrl, link);
                if (!Equals(obtenu, expected))
                    fautes.Add($"({publicUrl}, {link}) : attendu {expected}, obtenu {obtenu}");
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Html_ShouldEscapeTextKeepParagraphsAndLineBreaks()
        {
            var html = NotificationFormat.Html("Titre <b>", "Ligne 1\nLigne <2>\n\nParagraphe 2", [new NotificationFact("Clé", "a & b")], "https://t/x?a=1&b=2",
                "Ouvrir", "Pied");

            Assert.Multiple(() =>
            {
                Assert.That(html, Does.Contain("<title>Titre &lt;b&gt;</title>"));
                Assert.That(html, Does.Contain(">Ligne 1<br>Ligne &lt;2&gt;</p>"));
                Assert.That(html, Does.Contain(">Paragraphe 2</p>"));
                Assert.That(html, Does.Contain("a &amp; b"));
                Assert.That(html, Does.Contain("href=\"https://t/x?a=1&amp;b=2\""));
                Assert.That(html, Does.Not.Contain("<2>"));
            });
        }

        void Text_ShouldAppendFactsLinkAndSignature()
        {
            var text = NotificationFormat.Text("Bonjour,\n\nJulie a besoin de son environnement.", [new NotificationFact("Demandeur", "Julie Martin")],
                "https://wilco/labo", "Ouvrir", "Message automatique.");

            Assert.That(text, Is.EqualTo("Bonjour,\n\nJulie a besoin de son environnement.\n\nDemandeur : Julie Martin\n\nOuvrir : https://wilco/labo\n\n-- \nMessage automatique.\n"));
        }

        void TicketHtml_ShouldListFactsAndLink()
        {
            var html = NotificationFormat.TicketHtml("Demande", [new NotificationFact("Demandeur", "Julie <julie@example.com>")], "https://t/labo", "Ouvrir");

            Assert.That(html, Is.EqualTo("<p>Demande</p><ul><li><strong>Demandeur</strong> : Julie &lt;julie@example.com&gt;</li></ul><p><a href=\"https://t/labo\">Ouvrir</a></p>"));
        }

        void Html_ShouldKeepAccentedLettersAsUtf8() =>
            Assert.That(NotificationFormat.Html("Prolongation épuisée", "Julie a épuisé ses prolongations — « vm-build »", [], null, "Ouvrir", "Pied"),
                Does.Contain("Julie a épuisé ses prolongations — « vm-build »").And.Not.Contain("&#"));

        void Html_WhenEnglishCulture_ShouldSetLangEn()
        {
            string Page() => NotificationFormat.Html("Title", "Body", [], null, "Open", "Footer");

            using (new CultureScope("en-GB"))
                Assert.That(Page(), Does.Contain("<html lang=\"en\">"));
            Assert.That(Page(), Does.Contain("<html lang=\"fr\">"), "la langue française reste « fr »");
        }

        void Html_WithoutLink_ShouldHaveNoButton() =>
            Assert.That(NotificationFormat.Html("T", "Texte", [], null, "Ouvrir", "Pied"), Does.Not.Contain("<a "));

        void SingleLine_ShouldJoinLines() => Assert.That(NotificationFormat.SingleLine(" Sujet\r\n sur\ndeux "), Is.EqualTo("Sujet sur deux"));
    }
}
