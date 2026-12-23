using System.Text;
using System.Text.RegularExpressions;
using Wilco.Api.Integrations;

namespace Wilco.Api.Tests.Integrations;

[TestFixture]
public sealed partial class MimeMessageBuilderTests
{
    private static readonly DateTimeOffset _Date = new(2026, 10, 3, 10, 12, 5, TimeSpan.FromHours(2));

    private static string Build(OutgoingMail mail, string? fromName = "wilco") =>
        MimeMessageBuilder.Build("wilco@example.com", fromName, mail, _Date, "abc@example.com", "=_wilco_test");

    private static OutgoingMail Mail(string subject = "Prolongation demandée", string text = "Bonjour,\nJulie a besoin de son environnement.",
        string html = "<p>Bonjour</p>", string? replyTo = null) =>
        new() { To = ["it@example.com", "infra@example.com"], Subject = subject, Text = text, Html = html, ReplyTo = replyTo };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Build_ShouldWriteRfc5322HeadersAndAMultipartAlternativeBody", Build_ShouldWriteRfc5322HeadersAndAMultipartAlternativeBody),
            ("EncodeText_WhenLong_ShouldFoldIntoWordsOf75CharactersWithoutSplittingACharacter", EncodeText_WhenLong_ShouldFoldIntoWordsOf75CharactersWithoutSplittingACharacter),
            ("Build_WhenInlineImages_ShouldWrapAlternativeInRelatedWithContentIds", Build_WhenInlineImages_ShouldWrapAlternativeInRelatedWithContentIds),
            ("Mailbox_WhenNameHasAccents_ShouldEncodeIt", Mailbox_WhenNameHasAccents_ShouldEncodeIt),
            ("Build_ShouldEncodeBodiesInBase64WithCanonicalLineBreaks", Build_ShouldEncodeBodiesInBase64WithCanonicalLineBreaks),
            ("Build_ShouldEncodeAccentedSubjectAsUtf8EncodedWords", Build_ShouldEncodeAccentedSubjectAsUtf8EncodedWords),
            ("Build_ShouldNeverLetAHeaderInjectAnother", Build_ShouldNeverLetAHeaderInjectAnother),
            ("EncodeText_WhenPlainAscii_ShouldKeepItAsIs", EncodeText_WhenPlainAscii_ShouldKeepItAsIs),
            ("Date_WhenNegativeOffset_ShouldWriteSignAndMinutes", Date_WhenNegativeOffset_ShouldWriteSignAndMinutes));

        void Build_ShouldWriteRfc5322HeadersAndAMultipartAlternativeBody()
        {
            var message = Build(Mail(replyTo: "julie@example.com"));

            Assert.Multiple(() =>
            {
                Assert.That(message, Does.Contain("Date: Sat, 03 Oct 2026 10:12:05 +0200\r\n"));
                Assert.That(message, Does.Contain("From: \"wilco\" <wilco@example.com>\r\n"));
                Assert.That(message, Does.Contain("To: it@example.com, infra@example.com\r\n"));
                Assert.That(message, Does.Contain("Reply-To: julie@example.com\r\n"));
                Assert.That(message, Does.Contain("Message-ID: <abc@example.com>\r\n"));
                Assert.That(message, Does.Contain("MIME-Version: 1.0\r\n"));
                Assert.That(message, Does.Contain("Auto-Submitted: auto-generated\r\n"));
                Assert.That(message, Does.Contain("Content-Type: multipart/alternative; boundary=\"=_wilco_test\"\r\n"));
                Assert.That(message, Does.Contain("--=_wilco_test\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Transfer-Encoding: base64\r\n"));
                Assert.That(message, Does.Contain("Content-Type: text/html; charset=utf-8"));
                Assert.That(message, Does.EndWith("--=_wilco_test--\r\n"));
                Assert.That(message.All(c => c < 128), Is.True, "tout le message est en ASCII");
            });
        }

        void EncodeText_WhenLong_ShouldFoldIntoWordsOf75CharactersWithoutSplittingACharacter()
        {
            var text = string.Concat(Enumerable.Repeat("Prolongation épuisée — ", 8));

            var encoded = MimeMessageBuilder.EncodeText(text);
            var words = encoded.Split("\r\n ");

            Assert.Multiple(() =>
            {
                Assert.That(words, Has.Length.GreaterThan(1));
                Assert.That(words.All(w => w.Length <= 75), Is.True);
                // Each word decodes on its own: no character is split between two words.
                Assert.That(string.Concat(words.Select(DecodeWords)), Is.EqualTo(text));
            });
        }

        void Build_WhenInlineImages_ShouldWrapAlternativeInRelatedWithContentIds()
        {
            var message = Build(Mail(html: "<img src=\"cid:anneau-1\">") with { Images = [new MailImage("anneau-1", [1, 2, 3])] });

            Assert.Multiple(() =>
            {
                Assert.That(message, Does.Contain("Content-Type: multipart/related; type=\"multipart/alternative\"; boundary=\"=_wilco_test_r\"\r\n"));
                Assert.That(message, Does.Contain("Content-Type: multipart/alternative; boundary=\"=_wilco_test\"\r\n"));
                Assert.That(message, Does.Contain("Content-ID: <anneau-1>\r\n"));
                Assert.That(message, Does.Contain("\r\n\r\nAQID\r\n--=_wilco_test_r--\r\n"));
                Assert.That(message.IndexOf("--=_wilco_test--", StringComparison.Ordinal), Is.LessThan(message.IndexOf("Content-ID", StringComparison.Ordinal)));
            });
        }

        void Mailbox_WhenNameHasAccents_ShouldEncodeIt()
        {
            var mailbox = MimeMessageBuilder.Mailbox("wilco@example.com", "Équipe infra");

            Assert.Multiple(() =>
            {
                Assert.That(mailbox, Does.StartWith("=?utf-8?B?"));
                Assert.That(mailbox, Does.EndWith(" <wilco@example.com>"));
                Assert.That(MimeMessageBuilder.Mailbox("wilco@example.com", null), Is.EqualTo("<wilco@example.com>"));
                Assert.That(MimeMessageBuilder.Mailbox("wilco@example.com", "Le \"wilco\""), Is.EqualTo("\"Le \\\"wilco\\\"\" <wilco@example.com>"));
            });
        }

        void Build_ShouldEncodeBodiesInBase64WithCanonicalLineBreaks()
        {
            var message = Build(Mail(text: "Ligne 1\nLigne 2 accentuée"));
            var text = PartRegex().Match(message).Groups[1].Value;

            Assert.Multiple(() =>
            {
                Assert.That(Encoding.UTF8.GetString(Convert.FromBase64String(text.Replace("\r\n", "", StringComparison.Ordinal))),
                    Is.EqualTo("Ligne 1\r\nLigne 2 accentuée"));
                Assert.That(text.Split("\r\n").All(line => line.Length <= 76), Is.True);
            });
        }

        void Build_ShouldEncodeAccentedSubjectAsUtf8EncodedWords()
        {
            var message = Build(Mail("Environnement « vm-build » : prolongation épuisée"));
            var subject = SubjectRegex().Match(message).Groups[1].Value;

            Assert.Multiple(() =>
            {
                Assert.That(subject, Does.StartWith("=?utf-8?B?"));
                Assert.That(DecodeWords(subject), Is.EqualTo("Environnement « vm-build » : prolongation épuisée"));
            });
        }

        void Build_ShouldNeverLetAHeaderInjectAnother()
        {
            var message = Build(Mail("Sujet\r\nBcc: pirate@example.com"));

            Assert.That(message, Does.Not.Contain("\r\nBcc:"));
        }

        void EncodeText_WhenPlainAscii_ShouldKeepItAsIs() =>
            Assert.That(MimeMessageBuilder.EncodeText("Test SMTP"), Is.EqualTo("Test SMTP"));

        void Date_WhenNegativeOffset_ShouldWriteSignAndMinutes() =>
            Assert.That(MimeMessageBuilder.Date(new DateTimeOffset(2026, 1, 5, 8, 0, 0, TimeSpan.FromMinutes(-150))), Is.EqualTo("Mon, 05 Jan 2026 08:00:00 -0230"));
    }

    private static string DecodeWords(string encoded) =>
        string.Concat(EncodedWordRegex().Matches(encoded).Select(m => Encoding.UTF8.GetString(Convert.FromBase64String(m.Groups[1].Value))));

    [GeneratedRegex(@"\r\nSubject: (.*?)\r\n(?! )", RegexOptions.Singleline)]
    private static partial Regex SubjectRegex();

    [GeneratedRegex(@"=\?utf-8\?B\?([^?]*)\?=")]
    private static partial Regex EncodedWordRegex();

    [GeneratedRegex(@"text/plain; charset=utf-8\r\nContent-Transfer-Encoding: base64\r\n\r\n(.*?)\r\n--", RegexOptions.Singleline)]
    private static partial Regex PartRegex();
}
