using System.Text;
using Wilco.Api.Integrations;

namespace Wilco.Api.Tests.Integrations;

[TestFixture]
public sealed class SmtpProtocolTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Parse_WhenMultiLineEhlo_ShouldReadCodeAndExtensions", Parse_WhenMultiLineEhlo_ShouldReadCodeAndExtensions),
            ("Parse_WhenErrorReply_ShouldKeepItsText", Parse_WhenErrorReply_ShouldKeepItsText),
            ("Extensions_WhenOldAuthSyntax_ShouldMergeMechanisms", Extensions_WhenOldAuthSyntax_ShouldMergeMechanisms),
            ("AuthPlain_ShouldEncodeNulSeparatedCredentials", AuthPlain_ShouldEncodeNulSeparatedCredentials),
            ("DataBlock_ShouldDoubleLeadingDotsAndEndWithALoneDot", DataBlock_ShouldDoubleLeadingDotsAndEndWithALoneDot),
            ("""IsLastLine_ShouldTellContinuationFromFinalLine ("250-SIZE 10240000", false)""", () => IsLastLine_ShouldTellContinuationFromFinalLine("250-SIZE 10240000", false)),
            ("""IsLastLine_ShouldTellContinuationFromFinalLine ("250 OK", true)""", () => IsLastLine_ShouldTellContinuationFromFinalLine("250 OK", true)),
            ("""IsLastLine_ShouldTellContinuationFromFinalLine ("250", true)""", () => IsLastLine_ShouldTellContinuationFromFinalLine("250", true)),
            ("""Parse_WhenNotAnSmtpReply_ShouldThrow ("HTTP/1.1 400 Bad Request")""", () => Parse_WhenNotAnSmtpReply_ShouldThrow("HTTP/1.1 400 Bad Request")),
            ("""Parse_WhenNotAnSmtpReply_ShouldThrow ("abc")""", () => Parse_WhenNotAnSmtpReply_ShouldThrow("abc")),
            ("""Parse_WhenNotAnSmtpReply_ShouldThrow ("99 trop court")""", () => Parse_WhenNotAnSmtpReply_ShouldThrow("99 trop court")),
            ("Parse_WhenCodesDiffer_ShouldThrow", Parse_WhenCodesDiffer_ShouldThrow));

        void Parse_WhenMultiLineEhlo_ShouldReadCodeAndExtensions()
        {
            var reply = SmtpProtocol.Parse(["250-smtp.office365.com Hello", "250-SIZE 157286400", "250-STARTTLS", "250-AUTH LOGIN XOAUTH2", "250 8BITMIME"]);
            var extensions = SmtpProtocol.Extensions(reply);

            Assert.Multiple(() =>
            {
                Assert.That(reply.Code, Is.EqualTo(250));
                Assert.That(extensions.Keys, Is.EquivalentTo(new[] { "SIZE", "STARTTLS", "AUTH", "8BITMIME" }));
                Assert.That(SmtpProtocol.AuthMechanisms(extensions), Is.EquivalentTo(new[] { "LOGIN", "XOAUTH2" }));
            });
        }

        void Parse_WhenErrorReply_ShouldKeepItsText()
        {
            var reply = SmtpProtocol.Parse(["535 5.7.3 Authentication unsuccessful"]);

            Assert.Multiple(() =>
            {
                Assert.That(reply.Code, Is.EqualTo(535));
                Assert.That(reply.ToString(), Is.EqualTo("535 5.7.3 Authentication unsuccessful"));
            });
        }

        void Extensions_WhenOldAuthSyntax_ShouldMergeMechanisms()
        {
            var reply = SmtpProtocol.Parse(["250-relais.local", "250-AUTH PLAIN", "250 AUTH=LOGIN"]);

            Assert.That(SmtpProtocol.AuthMechanisms(SmtpProtocol.Extensions(reply)), Is.EquivalentTo(new[] { "PLAIN", "LOGIN" }));
        }

        void AuthPlain_ShouldEncodeNulSeparatedCredentials()
        {
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(SmtpProtocol.AuthPlain("wilco@example.com", "mot de passe")));

            Assert.That(decoded, Is.EqualTo("\0wilco@example.com\0mot de passe"));
        }

        void DataBlock_ShouldDoubleLeadingDotsAndEndWithALoneDot()
        {
            var block = SmtpProtocol.DataBlock("Subject: x\r\n\r\n.ligne qui commence par un point\nfin\r\n");

            Assert.That(block, Is.EqualTo("Subject: x\r\n\r\n..ligne qui commence par un point\r\nfin\r\n.\r\n"));
        }

        void IsLastLine_ShouldTellContinuationFromFinalLine(string line, bool last) => Assert.That(SmtpProtocol.IsLastLine(line), Is.EqualTo(last));

        void Parse_WhenNotAnSmtpReply_ShouldThrow(string line) => Assert.That(() => SmtpProtocol.Parse([line]), Throws.InstanceOf<FormatException>());

        void Parse_WhenCodesDiffer_ShouldThrow() => Assert.That(() => SmtpProtocol.Parse(["250-a", "220 b"]), Throws.InstanceOf<FormatException>());
    }
}
