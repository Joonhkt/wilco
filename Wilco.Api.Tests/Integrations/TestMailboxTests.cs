using System.Net;
using System.Text;
using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Data;
using Wilco.Api.Integrations;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integrations;

/// <summary>Test mailbox (Mailpit): pure rule, simulated HTTP probe, tile badge.</summary>
[TestFixture]
public sealed class TestMailboxTests
{
    // Sample answer of http://10.0.42.230:8025/api/v1/info (Mailpit v1.33.0).
    private const string MailpitInfo = """
        {"Version":"v1.33.0","LatestVersion":"v1.33.0","Database":"/tmp/mailpit-1793866296514067644.db","DatabaseSize":94208,"Messages":0,"Unread":0,"Tags":{},"RuntimeStats":{"Uptime":38,"Memory":11544856,"MessagesDeleted":0,"SMTPAccepted":0,"SMTPAcceptedSize":0,"SMTPRejected":0,"SMTPIgnored":0}}
        """;

    private const string MailHogMessages = """{"total":0,"count":0,"start":0,"items":[]}""";

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("IsPrivateHost_ShouldAcceptOnlyPrivateAddressesAndInternalNames", IsPrivateHost_ShouldAcceptOnlyPrivateAddressesAndInternalNames),
            ("Recognize_ShouldKnowMailpitAndMailHogFromTheirAnswer", Recognize_ShouldKnowMailpitAndMailHogFromTheirAnswer),
            ("WebUrl_ShouldPointToTheWebPortAndBracketIpv6", WebUrl_ShouldPointToTheWebPortAndBracketIpv6),
            ("Detect_WhenMailpitAnswers_ShouldReturnItsNameAndUrl", () => Detect_WhenMailpitAnswers_ShouldReturnItsNameAndUrl().GetAwaiter().GetResult()),
            ("Detect_WhenOnlyMailHogAnswers_ShouldReturnMailHog", () => Detect_WhenOnlyMailHogAnswers_ShouldReturnMailHog().GetAwaiter().GetResult()),
            ("Detect_WhenPublicHost_ShouldNeverCallTheNetwork", () => Detect_WhenPublicHost_ShouldNeverCallTheNetwork().GetAwaiter().GetResult()),
            ("Detect_WhenNoAnswerOrOtherService_ShouldReturnNull", () => Detect_WhenNoAnswerOrOtherService_ShouldReturnNull().GetAwaiter().GetResult()),
            ("Detect_ShouldKeepTheAnswerPerServerAndPort", () => Detect_ShouldKeepTheAnswerPerServerAndPort().GetAwaiter().GetResult()),
            ("ForConfiguredMail_WhenDisabled_ShouldReturnNull", () => ForConfiguredMail_WhenDisabled_ShouldReturnNull().GetAwaiter().GetResult()),
            ("Tile_ShouldShowThePillAndOpenTheMailboxInANewTab", Tile_ShouldShowThePillAndOpenTheMailboxInANewTab));
    }

    private static void IsPrivateHost_ShouldAcceptOnlyPrivateAddressesAndInternalNames()
    {
        Assert.Multiple(() =>
        {
            foreach (var host in new[] { "10.0.42.230", "172.16.0.1", "172.31.255.254", "192.168.1.10", "127.0.0.1", "localhost", "[::1]", "mailpit", "mail.lab.local" })
                Assert.That(TestMailbox.IsPrivateHost(host), Is.True, host);
            foreach (var host in new[] { "smtp.office365.com", "8.8.8.8", "172.32.0.1", "172.15.0.1", "192.169.0.1", "169.254.169.254", "11.0.0.1", "2001:db8::1", "", "  ", null })
                Assert.That(TestMailbox.IsPrivateHost(host), Is.False, host ?? "null");
        });
    }

    private static void Recognize_ShouldKnowMailpitAndMailHogFromTheirAnswer()
    {
        Assert.Multiple(() =>
        {
            Assert.That(TestMailbox.Recognize(TestMailbox.MailpitPath, MailpitInfo), Is.EqualTo(TestMailboxKind.Mailpit));
            Assert.That(TestMailbox.Recognize(TestMailbox.MailHogPath, MailHogMessages), Is.EqualTo(TestMailboxKind.MailHog));
            Assert.That(TestMailbox.Recognize(TestMailbox.MailpitPath, MailHogMessages), Is.Null, "mauvais chemin pour cette forme");
            Assert.That(TestMailbox.Recognize(TestMailbox.MailpitPath, """{"Version":"1.0"}"""), Is.Null, "une version seule ne suffit pas");
            Assert.That(TestMailbox.Recognize(TestMailbox.MailpitPath, "<html>Bad Gateway</html>"), Is.Null);
            Assert.That(TestMailbox.Recognize(TestMailbox.MailpitPath, "[1, 2]"), Is.Null);
            Assert.That(TestMailbox.Recognize(TestMailbox.MailHogPath, ""), Is.Null);
            Assert.That(TestMailbox.Recognize(TestMailbox.MailHogPath, null), Is.Null);
        });
    }

    private static void WebUrl_ShouldPointToTheWebPortAndBracketIpv6() =>
        Assert.Multiple(() =>
        {
            Assert.That(TestMailbox.WebUrl("10.0.42.230", 8025), Is.EqualTo("http://10.0.42.230:8025/"));
            Assert.That(TestMailbox.WebUrl("::1", 8025), Is.EqualTo("http://[::1]:8025/"));
        });

    private static async Task Detect_WhenMailpitAnswers_ShouldReturnItsNameAndUrl()
    {
        var handler = new RouteHandler { [TestMailbox.MailpitPath] = (HttpStatusCode.OK, MailpitInfo) };

        var box = await Probe(handler).DetectAsync("10.0.42.230", CancellationToken.None);

        Assert.That(box, Is.EqualTo(new TestMailboxInfo(TestMailboxKind.Mailpit, "Mailpit", "http://10.0.42.230:8025/")));
        Assert.That(handler.Requests, Is.EqualTo(["http://10.0.42.230:8025/api/v1/info"]), "GET de lecture seulement");
    }

    private static async Task Detect_WhenOnlyMailHogAnswers_ShouldReturnMailHog()
    {
        var handler = new RouteHandler { [TestMailbox.MailHogPath] = (HttpStatusCode.OK, MailHogMessages) };

        var box = await Probe(handler).DetectAsync("mailhog", CancellationToken.None);

        Assert.That(box?.Name, Is.EqualTo("MailHog"));
    }

    private static async Task Detect_WhenPublicHost_ShouldNeverCallTheNetwork()
    {
        var handler = new RouteHandler { [TestMailbox.MailpitPath] = (HttpStatusCode.OK, MailpitInfo) };

        Assert.That(await Probe(handler).DetectAsync("smtp.office365.com", CancellationToken.None), Is.Null);
        Assert.That(handler.Requests, Is.Empty, "aucun sondage vers un hôte public");
    }

    private static async Task Detect_WhenNoAnswerOrOtherService_ShouldReturnNull()
    {
        var other = new RouteHandler { [TestMailbox.MailpitPath] = (HttpStatusCode.OK, "<html>Welcome</html>"), [TestMailbox.MailHogPath] = (HttpStatusCode.NotFound, "") };
        var down = new RouteHandler { Failure = new HttpRequestException("Connection refused") };

        Assert.Multiple(async () =>
        {
            Assert.That(await Probe(other).DetectAsync("10.0.0.5", CancellationToken.None), Is.Null);
            Assert.That(await Probe(down).DetectAsync("10.0.0.5", CancellationToken.None), Is.Null, "pas de réponse : jamais une erreur");
        });
    }

    private static async Task Detect_ShouldKeepTheAnswerPerServerAndPort()
    {
        var handler = new RouteHandler { [TestMailbox.MailpitPath] = (HttpStatusCode.OK, MailpitInfo) };
        var settings = Settings();
        var probe = Probe(handler, settings);

        await probe.DetectAsync("10.0.42.230", CancellationToken.None);
        await probe.DetectAsync("10.0.42.230", CancellationToken.None);
        var afterTwo = handler.Requests.Count;
        settings.GetInteger(NotificationsSettings.TestMailboxPort).Returns(8026);
        await probe.DetectAsync("10.0.42.230", CancellationToken.None);

        Assert.That(afterTwo, Is.EqualTo(1), "deuxième appel servi par la mémoire");
        Assert.That(handler.Requests, Has.Count.EqualTo(2).And.Contain("http://10.0.42.230:8026/api/v1/info"), "un autre port refait la recherche");
    }

    private static async Task ForConfiguredMail_WhenDisabled_ShouldReturnNull()
    {
        var handler = new RouteHandler { [TestMailbox.MailpitPath] = (HttpStatusCode.OK, MailpitInfo) };
        var store = Substitute.For<IIntegrationStore>();
        store.GetAsync(IntegrationType.Smtp, Arg.Any<CancellationToken>()).Returns(IntegrationSettings.Default(IntegrationType.Smtp) with { Url = "10.0.42.230", Enabled = false });

        Assert.That(await Probe(handler, store: store).ForConfiguredMailAsync(CancellationToken.None), Is.Null);
        Assert.That(handler.Requests, Is.Empty);
    }

    // Badge: the tile says "nothing is sent", offers "Open the mailbox" in a new tab, and the text has its English key.
    private static void Tile_ShouldShowThePillAndOpenTheMailboxInANewTab()
    {
        var tile = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Integrations", "IntegrationTile.razor"));
        var english = JsonDocument.Parse(ReadSource(Path.Combine(RepositoryRoot(), "Entities", "Resources", "Ui", "en", "integrations.json"))).RootElement;
        const string Pill = "Boîte d'essai ({0}) : les mails restent ici, rien ne part";

        Assert.Multiple(() =>
        {
            Assert.That(tile, Does.Contain("""TestMailbox: { } mailbox, TestMailboxUrl: { } mailboxLink"""), "seulement quand le serveur est une boîte d'essai");
            Assert.That(tile, Does.Contain($"""T("{Pill}", mailbox)"""));
            Assert.That(tile, Does.Contain("href=\"@mailboxLink\" target=\"_blank\" rel=\"noopener\""));
            Assert.That(tile, Does.Contain("""@T("Ouvrir la boîte")"""));
            Assert.That(tile, Does.Contain("new ToastLink(mailboxUrl").And.Contain("NewTab: true"), "le toast du test porte aussi le lien");
            Assert.That(english.TryGetProperty(Pill, out _), Is.True, "texte anglais de la pastille");
            Assert.That(english.TryGetProperty("Ouvrir la boîte", out _), Is.True);
            Assert.That(english.TryGetProperty("Voir le message", out _), Is.True);
        });
    }

    private static ISettingsService Settings()
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(NotificationsSettings.TestMailboxPort).Returns(8025);
        settings.GetInteger(NotificationsSettings.TestMailboxTimeoutSeconds).Returns(2);
        settings.GetInteger(NotificationsSettings.TestMailboxCacheMinutes).Returns(10);
        return settings;
    }

    private static TestMailboxProbe Probe(RouteHandler handler, ISettingsService? settings = null, IIntegrationStore? store = null)
    {
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(TestMailboxProbe.HttpClientName).Returns(_ => new HttpClient(handler, false));
        return new TestMailboxProbe(factory, settings ?? Settings(), store ?? Substitute.For<IIntegrationStore>(), new MemoryCache(new MemoryCacheOptions()),
            NullLogger<TestMailboxProbe>.Instance);
    }

    /// <summary>Answers by path (404 otherwise); keeps the addresses called.</summary>
    private sealed class RouteHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, (HttpStatusCode Status, string Body)> _Routes = new(StringComparer.Ordinal);

        public Exception? Failure { get; init; }
        public List<string> Requests { get; } = [];

        public (HttpStatusCode Status, string Body) this[string path]
        {
            set => _Routes[path] = value;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.ToString());
            if (Failure is not null)
                throw Failure;
            var (status, body) = _Routes.GetValueOrDefault(request.RequestUri.AbsolutePath, (HttpStatusCode.NotFound, ""));
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }
}
