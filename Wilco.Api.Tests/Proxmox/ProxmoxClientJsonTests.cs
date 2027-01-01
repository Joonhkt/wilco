using Wilco.Connecteur.Proxmox;
using System.Net;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>
///     200 response from Proxmox whose "data" field does not have the expected shape: a proper Proxmox error (502, PROXMOX_ERROR, path in the
///     details), which the "partial" reads catch like any API error, never a 500 error of the application.
/// </summary>
[TestFixture]
public sealed class ProxmoxClientJsonTests
{
    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("GetAsync_WhenDataIsAnObjectInsteadOfAList_ShouldFailAsProxmoxError", GetAsync_WhenDataIsAnObjectInsteadOfAList_ShouldFailAsProxmoxError),
            ("GetAsync_WhenProxmoxRefusesTheToken_ShouldKeepAMessageThatTheHealthRewritesInEnglish", GetAsync_WhenProxmoxRefusesTheToken_ShouldKeepAMessageThatTheHealthRewritesInEnglish),
            ("PostDataAsync_WhenDataHasTheWrongShape_ShouldFailAsProxmoxError", PostDataAsync_WhenDataHasTheWrongShape_ShouldFailAsProxmoxError),
            ("""GetAsync_WhenBodyIsNotAnObject_ShouldFailAsProxmoxError ("[]")""", () => GetAsync_WhenBodyIsNotAnObject_ShouldFailAsProxmoxError("[]")),
            ("""GetAsync_WhenBodyIsNotAnObject_ShouldFailAsProxmoxError ("null")""", () => GetAsync_WhenBodyIsNotAnObject_ShouldFailAsProxmoxError("null")),
            ("""GetAsync_WhenBodyIsNotAnObject_ShouldFailAsProxmoxError ("\"texte\"")""", () => GetAsync_WhenBodyIsNotAnObject_ShouldFailAsProxmoxError("\"texte\"")),
            ("GetAsync_WithOwnTimeout_WhenDataHasTheWrongShape_ShouldFailAsProxmoxError", GetAsync_WithOwnTimeout_WhenDataHasTheWrongShape_ShouldFailAsProxmoxError),
            ("ProbeEntryPointsAsync_WhenBodyIsNotAnObject_ShouldReportABadAnswer", ProbeEntryPointsAsync_WhenBodyIsNotAnObject_ShouldReportABadAnswer),
            ("GetAsync_WhenDataIsAsExpected_ShouldStillBeRead", GetAsync_WhenDataIsAsExpected_ShouldStillBeRead),
            ("GetAsync_WhenAnAccountHasNoToken_ShouldReadAnEmptyList", GetAsync_WhenAnAccountHasNoToken_ShouldReadAnEmptyList),
            ("GetAsync_WhenAListOfElementsIsAnotherShape_ShouldFailAsProxmoxErrorNeverReadAnEmptyList", GetAsync_WhenAListOfElementsIsAnotherShape_ShouldFailAsProxmoxErrorNeverReadAnEmptyList));

        async Task GetAsync_WhenAListOfElementsIsAnotherShape_ShouldFailAsProxmoxErrorNeverReadAnEmptyList()
        {
            // An empty list would say that a machine is gone: the restore test would then note its cleanup as done.
            foreach (var data in new[] { "{}", "{\"vmid\":101}", "\"text\"", "null" })
            {
                using var http = Http($$"""{"data":{{data}}}""");
                var client = Client(http);

                var error = await Assert.ThrowsAsync<ProxmoxApiException>(async () => await client.GetAsync<List<JsonElement>>("cluster/resources"));

                Assert.That(error!.Code, Is.EqualTo(ApiErrorCodes.ProxmoxError), data);
            }
        }

        async Task GetAsync_WhenAnAccountHasNoToken_ShouldReadAnEmptyList()
        {
            // Answer of a Proxmox 9.3.1: "tokens" is null for root@pam of a new installation.
            using var http = Http("""{"data":[{"userid":"root@pam","enable":1,"tokens":null},{"userid":"ops@pve","comment":null,"tokens":[{"tokenid":"wilco"}]}]}""");

            var users = await Client(http).GetAsync<List<PveUser>>("access/users");

            Assert.Multiple(() =>
            {
                Assert.That(users[0].Tokens, Is.Empty);
                Assert.That(users[1].Comment, Is.Null, "a property that may be null stays so");
                Assert.That(OtherWilcoRules.Watched(users, "root@pam!new", ["wilco"]), Is.EquivalentTo(new[] { "ops@pve!wilco", "root@pam!new" }));
            });
        }

        async Task GetAsync_WhenDataIsAnObjectInsteadOfAList_ShouldFailAsProxmoxError()
        {
            using var http = Http("""{"data":{"x":1,"value":"secret-valeur"}}""");
            var client = Client(http);

            var error = await Assert.ThrowsAsync<ProxmoxApiException>(async () =>
                await client.GetAsync<List<PveStorageContent>>("nodes/pve1/storage/pbs/content"));

            Assert.Multiple(() =>
            {
                Assert.That(error!.StatusCode, Is.EqualTo(502));
                Assert.That(error.Code, Is.EqualTo(ApiErrorCodes.ProxmoxError));
                Assert.That(error.Message, Does.Contain("Réponse illisible de Proxmox").And.Contain("dc-test"));
                Assert.That(error.TechnicalDetails, Does.StartWith("nodes/pve1/storage/pbs/content").And.Contain("{\"x\":number,\"value\":string}"));
                Assert.That(error.TechnicalDetails, Does.Not.Contain("secret-valeur"), "la forme de la réponse, jamais ses valeurs (jeton créé, ticket)");
                Assert.That(error.TechnicalDetails, Does.Not.Contain("secret-jeton"), "jamais le secret du jeton");
                Assert.That(error, Is.InstanceOf<ApiException>(), "attrapée par les lectures qui attrapent les erreurs de l'API");
            });
        }

        async Task GetAsync_WhenProxmoxRefusesTheToken_ShouldKeepAMessageThatTheHealthRewritesInEnglish()
        {
            // Health runs in French, in the background: the reason of its "Not done" must be rewritable in the reader's language.
            using var http = new HttpClient(new RefusingHandler()) { BaseAddress = new Uri("http://pve.test:8006/api2/json/"), Timeout = Timeout.InfiniteTimeSpan };
            var client = Client(http);

            ProxmoxApiException? error;
            using (new LanguageScope(Languages.French))
                error = await Assert.ThrowsAsync<ProxmoxApiException>(async () => await client.GetAsync<List<PveNodeStorage>>("nodes/pve1/storage"));

            Assert.Multiple(() =>
            {
                Assert.That(error!.Message, Does.StartWith("Droits insuffisants"), "message de l'erreur : la langue de l'appel");
                Assert.That(LanguageScope.Render(Languages.English, () => HealthService.Reason(error).ToString()),
                    Does.StartWith("The API token lacks permissions on \"dc-test\"").And.Contain("Sys.Audit"));
            });
        }

        async Task PostDataAsync_WhenDataHasTheWrongShape_ShouldFailAsProxmoxError()
        {
            using var http = Http("""{"data":[1,2,3]}""");
            var client = Client(http);

            var error = await Assert.ThrowsAsync<ProxmoxApiException>(async () => await client.PostDataAsync<PveGuestStatus>("nodes/pve1/qemu/100/vncproxy"));

            Assert.Multiple(() =>
            {
                Assert.That(error!.StatusCode, Is.EqualTo(502));
                Assert.That(error.Code, Is.EqualTo(ApiErrorCodes.ProxmoxError));
            });
        }

        async Task GetAsync_WhenBodyIsNotAnObject_ShouldFailAsProxmoxError(string body)
        {
            using var http = Http(body);
            var client = Client(http);

            var error = await Assert.ThrowsAsync<ProxmoxApiException>(async () => await client.GetAsync<List<PveNodeStorage>>("nodes/pve1/storage"));

            Assert.Multiple(() =>
            {
                Assert.That(error!.StatusCode, Is.EqualTo(502));
                Assert.That(error.Code, Is.EqualTo(ApiErrorCodes.ProxmoxError));
            });
        }

        async Task GetAsync_WithOwnTimeout_WhenDataHasTheWrongShape_ShouldFailAsProxmoxError()
        {
            using var http = Http("""{"data":"texte"}""");
            var client = Client(http);

            var error = await Assert.ThrowsAsync<ProxmoxApiException>(async () =>
                await client.GetAsync<List<PveNodeStorage>>("nodes/pve1/storage", null, TimeSpan.FromSeconds(5), CancellationToken.None));

            Assert.That(error!.Code, Is.EqualTo(ApiErrorCodes.ProxmoxError));
        }

        async Task ProbeEntryPointsAsync_WhenBodyIsNotAnObject_ShouldReportABadAnswer()
        {
            using var http = Http("[]");
            var client = Client(http);

            var probe = (await client.ProbeEntryPointsAsync(TimeSpan.FromSeconds(5), CancellationToken.None)).Single();

            Assert.That(probe.Failure, Is.EqualTo(ProbeFailure.BadAnswer));
        }

        async Task GetAsync_WhenDataIsAsExpected_ShouldStillBeRead()
        {
            using var http = Http("""{"data":[{"storage":"pbs","type":"pbs","active":1,"shared":1}]}""");
            var client = Client(http);

            var storages = await client.GetAsync<List<PveNodeStorage>>("nodes/pve1/storage");

            Assert.That(storages.Single().Storage, Is.EqualTo("pbs"));
        }
    }

    private sealed class RefusingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden) { ReasonPhrase = "Permission check failed (/nodes/pve1, Sys.Audit)" });
    }

    private static ProxmoxClient Client(HttpClient http) =>
        DirectProxmox.Client(new ProxmoxConnection
        {
            DatacenterId = "dc", DatacenterName = "dc-test", ApiUrl = "http://pve.test:8006", TokenId = "a@pve!b", TokenSecret = "secret-jeton", VerifyTls = true
        }, http, new EntryFailover(["http://pve.test:8006"], TimeProvider.System), (_, _) => Task.CompletedTask, NullLogger.Instance, TimeSpan.FromSeconds(5));

    private static HttpClient Http(string body) =>
        new(new FixedHandler(body)) { BaseAddress = new Uri("http://pve.test:8006/api2/json/"), Timeout = Timeout.InfiniteTimeSpan };

    private sealed class FixedHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
    }
}
