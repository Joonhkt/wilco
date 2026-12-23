using System.Net;
using System.Net.Sockets;
using Entities.Models;
using Entities.Settings;
using Wilco.Api.Connectors;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Connectors;

/// <summary>
///     HTTP calls common to the connectors: statuses translated into readable errors, unusable settings, timeout and unreachable
///     service, never with a secret in the message or the details.
/// </summary>
[TestFixture]
public sealed class ConnectorHttpTests
{
    private const string Token = "jeton-tres-secret-4f2a";

    private static readonly IntegrationSettings _Semaphore = new()
    {
        Type = IntegrationType.Semaphore, Enabled = true, Url = "https://semaphore.test/outils", Secret = Token, UpdatedAt = DateTimeOffset.UtcNow
    };

    private static ConnectorReply Reply(HttpStatusCode status, string body = "") => new(status, body);

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("ReachAsync_WhenTheAddressServesAnHtmlPage_ShouldSayItDoesNotLeadToTheService", ReachAsync_WhenTheAddressServesAnHtmlPage_ShouldSayItDoesNotLeadToTheService),
            ("SendAsync_WhenTheServiceAnswersAnError_ShouldReturnItAndMarkTheCertificateOption", SendAsync_WhenTheServiceAnswersAnError_ShouldReturnItAndMarkTheCertificateOption),
            ("Ready_WhenNeverSavedDisabledOrIncomplete_ShouldExplainWhatToDo", () => { Ready_WhenNeverSavedDisabledOrIncomplete_ShouldExplainWhatToDo(); return Task.CompletedTask; }),
            ("Failure_WhenAuthenticationIsRefused_ShouldBeUnavailableAndKeepTheBodyOnlyWhenAllowed", () => { Failure_WhenAuthenticationIsRefused_ShouldBeUnavailableAndKeepTheBodyOnlyWhenAllowed(); return Task.CompletedTask; }),
            ("Failure_When404_ShouldPointToTheUrlForABaseCallAndToTheObjectOtherwise", () => { Failure_When404_ShouldPointToTheUrlForABaseCallAndToTheObjectOtherwise(); return Task.CompletedTask; }),
            ("SendAsync_WhenTheConnectionIsRefused_ShouldCiteTheConfiguredUrlOnly", SendAsync_WhenTheConnectionIsRefused_ShouldCiteTheConfiguredUrlOnly),
            ("SendAsync_WhenTheAddressIsLoopbackOrMetadata_ShouldRefuseWithoutCallingUnlessAllowed", SendAsync_WhenTheAddressIsLoopbackOrMetadata_ShouldRefuseWithoutCallingUnlessAllowed),
            ("SendAsync_WhenTheServiceDoesNotAnswer_ShouldFailAfterTheTimeoutWithoutTheToken", SendAsync_WhenTheServiceDoesNotAnswer_ShouldFailAfterTheTimeoutWithoutTheToken),
            ("SendAsync_WhenTheCertificateIsVerified_ShouldKeepTheConnectionForReuse", SendAsync_WhenTheCertificateIsVerified_ShouldKeepTheConnectionForReuse),
            ("Failure_WhenForbiddenOrServerError_ShouldSayWhatToCheck", () => { Failure_WhenForbiddenOrServerError_ShouldSayWhatToCheck(); return Task.CompletedTask; }),
            ("Failure_WhenTheRequestIsRejected_ShouldBeABadRequestWithTheServiceReason (HttpStatusCode.BadRequest)", () => { Failure_WhenTheRequestIsRejected_ShouldBeABadRequestWithTheServiceReason(HttpStatusCode.BadRequest); return Task.CompletedTask; }),
            ("Failure_WhenTheRequestIsRejected_ShouldBeABadRequestWithTheServiceReason (HttpStatusCode.Conflict)", () => { Failure_WhenTheRequestIsRejected_ShouldBeABadRequestWithTheServiceReason(HttpStatusCode.Conflict); return Task.CompletedTask; }),
            ("Failure_WhenTheRequestIsRejected_ShouldBeABadRequestWithTheServiceReason (HttpStatusCode.UnprocessableEntity)", () => { Failure_WhenTheRequestIsRejected_ShouldBeABadRequestWithTheServiceReason(HttpStatusCode.UnprocessableEntity); return Task.CompletedTask; }),
            ("SendAsync_WhenTheCallerCancels_ShouldNotDisguiseItAsATimeout", SendAsync_WhenTheCallerCancels_ShouldNotDisguiseItAsATimeout),
            ("Endpoint_ShouldKeepTheBasePathAndAddTheApiPath", () => { Endpoint_ShouldKeepTheBasePathAndAddTheApiPath(); return Task.CompletedTask; }),
            ("""IsJsonObject_WhenBodyIsHtmlOrAnotherShape_ShouldRefuseIt ("{\"fr\":\"Français\"}", null, true)""", () => { IsJsonObject_WhenBodyIsHtmlOrAnotherShape_ShouldRefuseIt("{\"fr\":\"Français\"}", null, true); return Task.CompletedTask; }),
            ("""IsJsonObject_WhenBodyIsHtmlOrAnotherShape_ShouldRefuseIt ("[1,2]", null, false)""", () => { IsJsonObject_WhenBodyIsHtmlOrAnotherShape_ShouldRefuseIt("[1,2]", null, false); return Task.CompletedTask; }),
            ("""IsJsonObject_WhenBodyIsHtmlOrAnotherShape_ShouldRefuseIt ("<html></html>", null, false)""", () => { IsJsonObject_WhenBodyIsHtmlOrAnotherShape_ShouldRefuseIt("<html></html>", null, false); return Task.CompletedTask; }),
            ("""IsJsonObject_WhenBodyIsHtmlOrAnotherShape_ShouldRefuseIt ("{\"entryPage\":\"dashboard\"}", "type", false)""", () => { IsJsonObject_WhenBodyIsHtmlOrAnotherShape_ShouldRefuseIt("{\"entryPage\":\"dashboard\"}", "type", false); return Task.CompletedTask; }),
            ("""IsPong_WhenBodyIsRead_ShouldAcceptOnlySemaphoreAnswer ("pong", true)""", () => { IsPong_WhenBodyIsRead_ShouldAcceptOnlySemaphoreAnswer("pong", true); return Task.CompletedTask; }),
            ("""IsPong_WhenBodyIsRead_ShouldAcceptOnlySemaphoreAnswer (" pong\n", true)""", () => { IsPong_WhenBodyIsRead_ShouldAcceptOnlySemaphoreAnswer(" pong\n", true); return Task.CompletedTask; }),
            ("""IsPong_WhenBodyIsRead_ShouldAcceptOnlySemaphoreAnswer ("<html>pong</html>", false)""", () => { IsPong_WhenBodyIsRead_ShouldAcceptOnlySemaphoreAnswer("<html>pong</html>", false); return Task.CompletedTask; }),
            ("""IsPong_WhenBodyIsRead_ShouldAcceptOnlySemaphoreAnswer ("", false)""", () => { IsPong_WhenBodyIsRead_ShouldAcceptOnlySemaphoreAnswer("", false); return Task.CompletedTask; }));

        async Task ReachAsync_WhenTheAddressServesAnHtmlPage_ShouldSayItDoesNotLeadToTheService()
        {
            var html = Http(new AnsweringHandler(HttpStatusCode.OK, "<!DOCTYPE html><html>Uptime Kuma</html>"), timeoutSeconds: 10);
            var api = Http(new AnsweringHandler(HttpStatusCode.OK, "{\"type\":\"entryPage\",\"entryPage\":\"dashboard\"}"), timeoutSeconds: 10);

            var failure = await Assert.ThrowsAsync<ApiException>(() =>
                html.ReachAsync(ConnectorHttp.UptimeKumaClient, "Uptime Kuma", _Semaphore, "/api/entry-page", body => ConnectorHttp.IsJsonObject(body, "type"),
                    CancellationToken.None));
            var reached = await api.ReachAsync(ConnectorHttp.UptimeKumaClient, "Uptime Kuma", _Semaphore, "/api/entry-page",
                body => ConnectorHttp.IsJsonObject(body, "type"), CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(failure!.Code, Is.EqualTo(ApiErrorCodes.ConnectorUnavailable));
                Assert.That(failure.Message, Does.Contain("Uptime Kuma").And.Contain("vérifiez l'URL"));
                Assert.That(reached.Success, Is.True);
            });
        }

        async Task SendAsync_WhenTheServiceAnswersAnError_ShouldReturnItAndMarkTheCertificateOption()
        {
            var handler = new AnsweringHandler(HttpStatusCode.Forbidden, "{\"error\":\"forbidden\"}");
            var http = Http(handler, timeoutSeconds: 10);
            using var request = Request();

            var reply = await http.SendAsync(ConnectorHttp.SemaphoreClient, "Semaphore", _Semaphore with
            {
                Options = new IntegrationOptions { SkipTlsVerification = true }
            }, request, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(reply is { Status: HttpStatusCode.Forbidden, IsSuccess: false, Body: "{\"error\":\"forbidden\"}" }, Is.True);
                Assert.That(handler.SkipTls, Is.True, "option « Ne pas vérifier le certificat » transmise à la validation du certificat");
                Assert.That(handler.ConnectionClose, Is.True, "connexion non vérifiée jamais remise en réserve");
            });
        }

        void Ready_WhenNeverSavedDisabledOrIncomplete_ShouldExplainWhatToDo()
        {
            var never = Assert.Throws<ApiException>(() => ConnectorHttp.Ready(IntegrationSettings.Default(IntegrationType.Semaphore), "Semaphore"));
            var disabled = Assert.Throws<ApiException>(() => ConnectorHttp.Ready(_Semaphore with { Enabled = false }, "Semaphore"));
            var incomplete = Assert.Throws<ApiException>(() => ConnectorHttp.Ready(_Semaphore with { Secret = null }, "Semaphore"));

            Assert.Multiple(() =>
            {
                Assert.That(new[] { never!.Code, disabled!.Code, incomplete!.Code }, Is.All.EqualTo(ApiErrorCodes.ConnectorNotConfigured));
                Assert.That(never.StatusCode, Is.EqualTo(409));
                Assert.That(never.Message, Is.EqualTo("Semaphore n'est pas réglé : Administration › Intégrations."));
                Assert.That(disabled.Message, Is.EqualTo("Semaphore est désactivé : Administration › Intégrations."));
                Assert.That(incomplete.Message, Does.Contain("incomplets"));
                Assert.That(ConnectorHttp.Ready(_Semaphore, "Semaphore"), Is.SameAs(_Semaphore));
            });
        }

        void Failure_WhenAuthenticationIsRefused_ShouldBeUnavailableAndKeepTheBodyOnlyWhenAllowed()
        {
            var withBody = ConnectorHttp.Failure("Semaphore", Reply(HttpStatusCode.Unauthorized, "{\"error\":\"bad token\"}"), null, null, withBody: true);
            var byDefault = ConnectorHttp.Failure("Semaphore", Reply(HttpStatusCode.Unauthorized, "{\"error\":\"bad token\"}"), null, null);
            var withoutBody = ConnectorHttp.Failure("Guacamole", Reply(HttpStatusCode.Unauthorized, "{\"authToken\":\"" + Token + "\"}"), null, null, withBody: false);

            Assert.Multiple(() =>
            {
                Assert.That(withBody.Code, Is.EqualTo(ApiErrorCodes.ConnectorUnavailable));
                Assert.That(withBody.StatusCode, Is.EqualTo(502));
                Assert.That(withBody.Message, Does.Contain("Semaphore a refusé l'authentification (HTTP 401)"));
                Assert.That(withBody.TechnicalDetails, Does.Contain("bad token"));
                Assert.That(withoutBody.TechnicalDetails, Is.Null, "corps d'une réponse qui pourrait porter un jeton : jamais joint");
                Assert.That(byDefault.TechnicalDetails, Is.Null, "par défaut, le corps de la réponse n'est pas renvoyé");
            });
        }

        void Failure_When404_ShouldPointToTheUrlForABaseCallAndToTheObjectOtherwise()
        {
            var baseCall = ConnectorHttp.Failure("Semaphore", Reply(HttpStatusCode.NotFound, "<html>404</html>"), null, null);
            var objectCall = ConnectorHttp.Failure("Semaphore", Reply(HttpStatusCode.NotFound, "{\"error\":\"Task not found\"}"), "tâche n° 7", "Task not found");

            Assert.Multiple(() =>
            {
                Assert.That(baseCall.Code, Is.EqualTo(ApiErrorCodes.ConnectorUnavailable));
                Assert.That(baseCall.Message, Does.Contain("vérifiez l'URL"));
                Assert.That(objectCall.Code, Is.EqualTo(ApiErrorCodes.NotFound));
                Assert.That(objectCall.StatusCode, Is.EqualTo(404));
                Assert.That(objectCall.Message, Is.EqualTo("Semaphore : tâche n° 7 introuvable."));
            });
        }

        async Task SendAsync_WhenTheConnectionIsRefused_ShouldCiteTheConfiguredUrlOnly()
        {
            var http = Http(new RefusingHandler(), timeoutSeconds: 10);
            using var request = Request();

            var failure = await Assert.ThrowsAsync<ApiException>(() => http.SendAsync(ConnectorHttp.SemaphoreClient, "Semaphore", _Semaphore, request, CancellationToken.None));

            Assert.Multiple(() =>
            {
                Assert.That(failure!.Code, Is.EqualTo(ApiErrorCodes.ConnectorUnavailable));
                Assert.That(failure.Message, Does.StartWith("Semaphore injoignable (https://semaphore.test/outils)"));
                Assert.That(failure.TechnicalDetails, Does.Contain("SocketException"));
                Assert.That(failure.Message + failure.TechnicalDetails, Does.Not.Contain(Token));
            });
        }

        // An integration address "http://127.0.0.1:8080" made the API call itself.
        async Task SendAsync_WhenTheAddressIsLoopbackOrMetadata_ShouldRefuseWithoutCallingUnlessAllowed()
        {
            var handler = new AnsweringHandler(HttpStatusCode.OK, "pong");
            var http = Http(handler, timeoutSeconds: 10);
            using var loop = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:8080/api/ping");

            var failure = await Assert.ThrowsAsync<ApiException>(() => http.SendAsync(ConnectorHttp.SemaphoreClient, "Semaphore", _Semaphore, loop, CancellationToken.None));

            Assert.Multiple(() =>
            {
                Assert.That(failure!.Message, Does.Contain("127.0.0.1 refusée"));
                Assert.That(handler.SkipTls, Is.Null, "aucun appel");
                Assert.That(ConnectorHttp.IsForbiddenTarget("localhost", ""), Is.True);
                Assert.That(ConnectorHttp.IsForbiddenTarget("169.254.169.254", ""), Is.True);
                Assert.That(ConnectorHttp.IsForbiddenTarget("localhost", "fake-services, localhost"), Is.False, "hôte permis (Paramètres › Failles)");
                Assert.That(ConnectorHttp.IsForbiddenTarget("10.0.102.3", ""), Is.False, "réseau interne permis");
            });
        }

        async Task SendAsync_WhenTheServiceDoesNotAnswer_ShouldFailAfterTheTimeoutWithoutTheToken()
        {
            var http = Http(new SilentHandler(), timeoutSeconds: 2);
            using var request = Request();

            var failure = await Assert.ThrowsAsync<ApiException>(() => http.SendAsync(ConnectorHttp.SemaphoreClient, "Semaphore", _Semaphore, request, CancellationToken.None));

            Assert.Multiple(() =>
            {
                Assert.That(failure!.Code, Is.EqualTo(ApiErrorCodes.ConnectorUnavailable));
                Assert.That(failure.Message, Is.EqualTo("Semaphore n'a pas répondu en 2 s."));
                Assert.That(failure.Message + failure.TechnicalDetails, Does.Not.Contain(Token));
            });
        }

        async Task SendAsync_WhenTheCertificateIsVerified_ShouldKeepTheConnectionForReuse()
        {
            var handler = new AnsweringHandler(HttpStatusCode.OK, "[]");
            var http = Http(handler, timeoutSeconds: 10);
            using var request = Request();

            await http.SendAsync(ConnectorHttp.SemaphoreClient, "Semaphore", _Semaphore, request, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(handler.SkipTls, Is.False);
                Assert.That(handler.ConnectionClose, Is.Not.True, "connexion vérifiée réutilisable");
            });
        }

        void Failure_WhenForbiddenOrServerError_ShouldSayWhatToCheck()
        {
            var forbidden = ConnectorHttp.Failure("Guacamole", Reply(HttpStatusCode.Forbidden), "source de données « mysql »", null);
            var server = ConnectorHttp.Failure("Uptime Kuma", Reply(HttpStatusCode.InternalServerError, new string('x', 5000)), null, null, withBody: true);

            Assert.Multiple(() =>
            {
                Assert.That(forbidden.Message, Does.Contain("droits nécessaires sur source de données « mysql »"));
                Assert.That(server.Message, Is.EqualTo("Uptime Kuma a répondu HTTP 500 : InternalServerError"));
                Assert.That(server.TechnicalDetails!.Length, Is.LessThan(2100), "détails tronqués");
            });
        }

        void Failure_WhenTheRequestIsRejected_ShouldBeABadRequestWithTheServiceReason(HttpStatusCode status)
        {
            var failure = ConnectorHttp.Failure("Semaphore", Reply(status, "{\"error\":\"Task is not running\"}"), "tâche n° 7", "Task is not running");

            Assert.Multiple(() =>
            {
                Assert.That(failure.Code, Is.EqualTo(ApiErrorCodes.BadRequest));
                Assert.That(failure.Message, Is.EqualTo("Semaphore a refusé la demande : Task is not running"));
            });
        }

        async Task SendAsync_WhenTheCallerCancels_ShouldNotDisguiseItAsATimeout()
        {
            var http = Http(new SilentHandler(), timeoutSeconds: 60);
            using var request = Request();
            using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

            await Assert.CatchAsync<OperationCanceledException>(() => http.SendAsync(ConnectorHttp.SemaphoreClient, "Semaphore", _Semaphore, request, cancel.Token));
        }

        void Endpoint_ShouldKeepTheBasePathAndAddTheApiPath() =>
            Assert.That(ConnectorHttp.Endpoint(_Semaphore with { Url = " https://semaphore.test/outils/ " }, "/api/projects").ToString(),
                Is.EqualTo("https://semaphore.test/outils/api/projects"));

        void IsJsonObject_WhenBodyIsHtmlOrAnotherShape_ShouldRefuseIt(string body, string? property, bool expected) =>
            Assert.That(ConnectorHttp.IsJsonObject(body, property), Is.EqualTo(expected));

        void IsPong_WhenBodyIsRead_ShouldAcceptOnlySemaphoreAnswer(string body, bool expected) => Assert.That(ConnectorHttp.IsPong(body), Is.EqualTo(expected));
    }

    private static HttpRequestMessage Request()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "https://semaphore.test/outils/api/projects");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Token);
        return request;
    }

    private static ConnectorHttp Http(HttpMessageHandler handler, long timeoutSeconds)
    {
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(handler, disposeHandler: false));
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(ConnectorsSettings.TimeoutSeconds).Returns(timeoutSeconds);
        return new ConnectorHttp(factory, settings, TimeProvider.System);
    }

    // Never answers: only cancellation (timeout or caller) ends the call.
    private sealed class SilentHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private sealed class RefusingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException(HttpRequestError.ConnectionError, "Connexion refusée (semaphore.test:443)",
                new SocketException((int)SocketError.ConnectionRefused));
    }

    private sealed class AnsweringHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public bool? SkipTls { get; private set; }
        public bool? ConnectionClose { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            SkipTls = request.Options.TryGetValue(ConnectorHttp.SkipTlsVerification, out var skip) && skip;
            ConnectionClose = request.Headers.ConnectionClose;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }
}
