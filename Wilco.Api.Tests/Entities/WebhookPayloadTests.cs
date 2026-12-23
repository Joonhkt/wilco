using System.Net;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class WebhookPayloadTests
{
    private static readonly WebhookMessage _Message = new("backup-failed", "Sauvegarde en échec : cob-db1", "Sauvegarde en échec : cob-db1 (Cobalt)",
        "Cobalt", "cob-db1", new DateTimeOffset(2026, 10, 20, 3, 14, 0, TimeSpan.FromHours(2)), "https://wilco.test/backups?a=1&b=<2>");

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Validate_WhenRequestIsIncomplete_ShouldRefuseInPlainWords", Validate_WhenRequestIsIncomplete_ShouldRefuseInPlainWords),
            ("Build_WhenJsonFormat_ShouldCarryEventTitleTextObjectTimeAndLink", Build_WhenJsonFormat_ShouldCarryEventTitleTextObjectTimeAndLink),
            ("ShouldRetry_WhenNoAnswerOrServerError_ShouldRetryButNeverARefusal", ShouldRetry_WhenNoAnswerOrServerError_ShouldRetryButNeverARefusal),
            ("Build_WhenGitLabTrigger_ShouldPassWilcoVariablesOnly", Build_WhenGitLabTrigger_ShouldPassWilcoVariablesOnly),
            ("Build_WhenSlackFormat_ShouldSendOneEscapedMrkdwnTextWithTheLink", Build_WhenSlackFormat_ShouldSendOneEscapedMrkdwnTextWithTheLink),
            ("Validate_WhenSecretOrAddressIsTooLong_ShouldGiveItsOwnLimit", Validate_WhenSecretOrAddressIsTooLong_ShouldGiveItsOwnLimit),
            ("Signature_WhenSecretGiven_ShouldBeTheHexHmacSha256OfTheBody", Signature_WhenSecretGiven_ShouldBeTheHexHmacSha256OfTheBody),
            ("DeliveryAndTimestamp_WhenSending_ShouldGiveAGuidAndUnixSeconds", DeliveryAndTimestamp_WhenSending_ShouldGiveAGuidAndUnixSeconds),
            ("SignatureV1_WhenSecretGiven_ShouldSignTheTimestampAndTheBody", SignatureV1_WhenSecretGiven_ShouldSignTheTimestampAndTheBody),
            ("TestMessage_WhenPreviewedAndSent_ShouldBuildTheSameBody", TestMessage_WhenPreviewedAndSent_ShouldBuildTheSameBody),
            ("Build_WhenTextRepeatsTheTitleAndNoLink_ShouldSendTheTitleAlone", Build_WhenTextRepeatsTheTitleAndNoLink_ShouldSendTheTitleAlone),
            ("Host_WhenAddressCarriesAToken_ShouldShowTheHostOnly", Host_WhenAddressCarriesAToken_ShouldShowTheHostOnly),
            ("Build_WhenMattermostFormat_ShouldSendMarkdownWithTheLink", Build_WhenMattermostFormat_ShouldSendMarkdownWithTheLink),
            ("WebhookClientTimeout_WhenTheLongestDelayIsSet_ShouldStillLeaveItToTheDelay", WebhookClientTimeout_WhenTheLongestDelayIsSet_ShouldStillLeaveItToTheDelay),
            ("ToString_WhenRequestHoldsAddressAndSecret_ShouldMaskBoth", ToString_WhenRequestHoldsAddressAndSecret_ShouldMaskBoth));

        void Validate_WhenRequestIsIncomplete_ShouldRefuseInPlainWords()
        {
            var saved = new WebhookDto { Id = "1", Name = "Slack", Format = WebhookFormat.Slack, Host = "hooks.slack.com" };
            WebhookRequest Valid(WebhookFormat format = WebhookFormat.Json, string? url = "https://hooks.test/x") => new() { Name = "CI", Format = format, Url = url };

            Assert.Multiple(() =>
            {
                Assert.That(WebhookValidator.Validate(Valid(), null), Is.Null);
                Assert.That(WebhookValidator.Validate(Valid() with { Name = " " }, null), Is.EqualTo(Messages.Validation_Webhook_Name));
                Assert.That(WebhookValidator.Validate(Valid(url: null), null), Is.EqualTo(Messages.Validation_Webhook_Url), "adresse obligatoire à la création");
                Assert.That(WebhookValidator.Validate(Valid(url: null), saved), Is.Null, "vide ensuite : celle enregistrée");
                Assert.That(WebhookValidator.Validate(Valid(url: "ftp://hooks.test/x"), null), Is.EqualTo(Messages.Validation_Webhook_Url));
                Assert.That(WebhookValidator.Validate(Valid() with { Format = (WebhookFormat)42 }, null), Is.EqualTo(Messages.Validation_Webhook_Format));
                Assert.That(WebhookValidator.Validate(Valid(WebhookFormat.GitLabTrigger, "https://gitlab.test/api/v4/projects/42/trigger/pipeline?token=abc"), null),
                    Is.EqualTo(Messages.Validation_Webhook_GitLab), "branche manquante");
                Assert.That(WebhookValidator.Validate(Valid(WebhookFormat.GitLabTrigger, "https://gitlab.test/api/v4/projects/42/trigger/pipeline?token=abc&ref=main"), null),
                    Is.Null);
                Assert.That(WebhookValidator.Validate(Valid(WebhookFormat.GitLabTrigger, null), saved), Is.EqualTo(Messages.Validation_Webhook_GitLab),
                    "passer à GitLab demande de retaper l'adresse");
            });
        }

        void Build_WhenJsonFormat_ShouldCarryEventTitleTextObjectTimeAndLink()
        {
            using var json = JsonDocument.Parse(WebhookPayload.Build(WebhookFormat.Json, _Message));
            var root = json.RootElement;

            Assert.Multiple(() =>
            {
                Assert.That(root.GetProperty("event").GetString(), Is.EqualTo("backup-failed"));
                Assert.That(root.GetProperty("title").GetString(), Is.EqualTo("Sauvegarde en échec : cob-db1"));
                Assert.That(root.GetProperty("text").GetString(), Is.EqualTo("Sauvegarde en échec : cob-db1 (Cobalt)"));
                Assert.That(root.GetProperty("datacenter").GetString(), Is.EqualTo("Cobalt"));
                Assert.That(root.GetProperty("object").GetString(), Is.EqualTo("cob-db1"));
                Assert.That(root.GetProperty("at").GetString(), Is.EqualTo("2026-10-20T03:14:00.0000000+02:00"));
                Assert.That(root.GetProperty("link").GetString(), Is.EqualTo(_Message.Link));
            });
        }

        void ShouldRetry_WhenNoAnswerOrServerError_ShouldRetryButNeverARefusal()
        {
            Assert.Multiple(() =>
            {
                Assert.That(WebhookPayload.ShouldRetry(null), Is.True, "injoignable ou délai dépassé");
                Assert.That(WebhookPayload.ShouldRetry(HttpStatusCode.InternalServerError), Is.True);
                Assert.That(WebhookPayload.ShouldRetry(HttpStatusCode.BadGateway), Is.True);
                Assert.That(WebhookPayload.ShouldRetry(HttpStatusCode.TooManyRequests), Is.True);
                Assert.That(WebhookPayload.ShouldRetry(HttpStatusCode.BadRequest), Is.False);
                Assert.That(WebhookPayload.ShouldRetry(HttpStatusCode.NotFound), Is.False);
                Assert.That(WebhookPayload.ShouldRetry(HttpStatusCode.Unauthorized), Is.False);
            });
        }

        void Build_WhenGitLabTrigger_ShouldPassWilcoVariablesOnly()
        {
            using var json = JsonDocument.Parse(WebhookPayload.Build(WebhookFormat.GitLabTrigger, _Message with { Subject = null }));
            var variables = json.RootElement.GetProperty("variables");

            Assert.Multiple(() =>
            {
                Assert.That(json.RootElement.EnumerateObject().Select(p => p.Name), Is.EqualTo(new[] { "variables" }), "jeton et branche restent dans l'adresse");
                Assert.That(variables.GetProperty("WILCO_EVENT").GetString(), Is.EqualTo("backup-failed"));
                Assert.That(variables.GetProperty("WILCO_DATACENTER").GetString(), Is.EqualTo("Cobalt"));
                Assert.That(variables.GetProperty("WILCO_OBJECT").GetString(), Is.Empty, "toujours une chaîne : GitLab refuse null");
                Assert.That(variables.EnumerateObject().All(v => v.Value.ValueKind == JsonValueKind.String), Is.True);
            });
        }

        void Build_WhenSlackFormat_ShouldSendOneEscapedMrkdwnTextWithTheLink()
        {
            var message = _Message with { Title = "A & B <C>", Text = "détail" };
            using var json = JsonDocument.Parse(WebhookPayload.Build(WebhookFormat.Slack, message));
            var text = json.RootElement.GetProperty("text").GetString();

            Assert.Multiple(() =>
            {
                Assert.That(json.RootElement.EnumerateObject().Select(p => p.Name), Is.EqualTo(new[] { "text" }));
                Assert.That(text, Does.StartWith("*A &amp; B &lt;C&gt;*\ndétail\n"));
                Assert.That(text, Does.EndWith($"<{_Message.Link}|{Messages.Integration_Message_Open}>"));
            });
        }

        void Validate_WhenSecretOrAddressIsTooLong_ShouldGiveItsOwnLimit()
        {
            var request = new WebhookRequest { Name = "CI", Format = WebhookFormat.Json, Url = "https://hooks.test/x" };

            Assert.Multiple(() =>
            {
                Assert.That(WebhookValidator.Validate(request with { Secret = new string('s', WebhookValidator.SecretMax + 1) }, null),
                    Does.StartWith(WebhookValidator.SecretMax.ToString(System.Globalization.CultureInfo.CurrentCulture) + " "));
                Assert.That(WebhookValidator.Validate(request with { Url = "https://hooks.test/" + new string('x', WebhookValidator.UrlMax) }, null),
                    Does.StartWith(WebhookValidator.UrlMax.ToString(System.Globalization.CultureInfo.CurrentCulture) + " "));
                Assert.That(WebhookValidator.Validate(request with { Secret = new string('s', WebhookValidator.SecretMax) }, null), Is.Null);
            });
        }

        void Signature_WhenSecretGiven_ShouldBeTheHexHmacSha256OfTheBody()
        {
            Assert.Multiple(() =>
            {
                // Vecteur connu : HMAC-SHA256("key", "The quick brown fox jumps over the lazy dog").
                Assert.That(WebhookPayload.Signature("key", "The quick brown fox jumps over the lazy dog"),
                    Is.EqualTo("sha256=f7bc83f430538424b13298e6aa6fb143ef4d59a14946175997479dbc2d1a3cd8"));
                Assert.That(WebhookPayload.Signature(null, "{}"), Is.Null, "pas de secret, pas de signature");
                Assert.That(WebhookPayload.Signature("", "{}"), Is.Null);
            });
        }

        void SignatureV1_WhenSecretGiven_ShouldSignTheTimestampAndTheBody()
        {
            var expected = "v1=" + Convert.ToHexStringLower(System.Security.Cryptography.HMACSHA256.HashData("key"u8.ToArray(), "1700000000.{}"u8.ToArray()));
            Assert.Multiple(() =>
            {
                Assert.That(WebhookPayload.SignatureV1("key", "1700000000", "{}"), Is.EqualTo(expected));
                Assert.That(WebhookPayload.SignatureV1("key", "1700000001", "{}"), Is.Not.EqualTo(expected), "une autre heure change la signature");
                Assert.That(WebhookPayload.SignatureV1(null, "1700000000", "{}"), Is.Null);
            });
        }

        void DeliveryAndTimestamp_WhenSending_ShouldGiveAGuidAndUnixSeconds()
        {
            var first = WebhookPayload.NewDeliveryId();

            Assert.Multiple(() =>
            {
                Assert.That(Guid.TryParse(first, out _), Is.True, "identifiant de livraison = GUID");
                Assert.That(WebhookPayload.NewDeliveryId(), Is.Not.EqualTo(first), "un nouvel identifiant par envoi");
                Assert.That(WebhookPayload.Timestamp(new DateTimeOffset(2026, 11, 6, 10, 0, 0, TimeSpan.FromHours(1))), Is.EqualTo("1793955600"),
                    "secondes Unix en UTC, quel que soit le fuseau");
                Assert.That((WebhookPayload.DeliveryHeader, WebhookPayload.TimestampHeader), Is.EqualTo(("X-Wilco-Delivery", "X-Wilco-Timestamp")));
            });
        }

        void TestMessage_WhenPreviewedAndSent_ShouldBuildTheSameBody()
        {
            var at = new DateTimeOffset(2026, 11, 6, 10, 0, 0, TimeSpan.Zero);
            const string link = "https://wilco.test/integrations";
            // "What is sent": local time of the window; the sending: UTC time of the API, link set at sending.
            var preview = WebhookPayload.TestMessage(" CI ", at.ToOffset(TimeSpan.FromHours(1)), link);
            var sent = WebhookPayload.TestMessage("CI", at, null) with { Link = link };

            Assert.Multiple(() =>
            {
                foreach (var format in Enum.GetValues<WebhookFormat>())
                    Assert.That(WebhookPayload.Build(format, preview), Is.EqualTo(WebhookPayload.Build(format, sent)), format.ToString());
                Assert.That(preview.Event, Is.EqualTo(WebhookPayload.TestEvent));
                Assert.That((preview.Datacenter, preview.Subject, preview.At.Offset), Is.EqualTo(("", (string?)null, TimeSpan.Zero)));
            });
        }

        void Build_WhenTextRepeatsTheTitleAndNoLink_ShouldSendTheTitleAlone()
        {
            var bare = _Message with { Text = _Message.Title, Link = null };

            Assert.Multiple(() =>
            {
                Assert.That(WebhookPayload.SlackText(bare), Is.EqualTo("*Sauvegarde en échec : cob-db1*"));
                Assert.That(WebhookPayload.MattermostText(bare), Is.EqualTo("**Sauvegarde en échec : cob-db1**"));
            });
        }

        void Host_WhenAddressCarriesAToken_ShouldShowTheHostOnly()
        {
            Assert.Multiple(() =>
            {
                Assert.That(WebhookPayload.Host("https://hooks.slack.com/services/T0/B0/secret"), Is.EqualTo("hooks.slack.com"));
                Assert.That(WebhookPayload.Host("pas une adresse"), Is.EqualTo("?"));
            });
        }

        void Build_WhenMattermostFormat_ShouldSendMarkdownWithTheLink()
        {
            using var json = JsonDocument.Parse(WebhookPayload.Build(WebhookFormat.Mattermost, _Message with { Link = "https://wilco.test/x" }));

            Assert.That(json.RootElement.GetProperty("text").GetString(),
                Is.EqualTo($"**Sauvegarde en échec : cob-db1**\nSauvegarde en échec : cob-db1 (Cobalt)\n[{Messages.Integration_Message_Open}](https://wilco.test/x)"));
        }

        void WebhookClientTimeout_WhenTheLongestDelayIsSet_ShouldStillLeaveItToTheDelay()
        {
            var longest = TimeSpan.FromSeconds(global::Entities.Settings.NotificationsSettings.WebhookTimeoutSeconds.Max!.Value);

            Assert.That(Wilco.Api.Extensions.IntegrationServiceCollectionExtensions.WebhookClientTimeout, Is.GreaterThan(longest));
        }

        void ToString_WhenRequestHoldsAddressAndSecret_ShouldMaskBoth()
        {
            var text = new WebhookRequest { Name = "CI", Url = "https://gitlab.test/x?token=jeton-secret", Secret = "cle-hmac" }.ToString();

            Assert.That(text, Does.Not.Contain("jeton-secret").And.Not.Contain("cle-hmac"));
        }
    }
}
