using System.Net;
using System.Text;
using Entities.Resources;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Call to the Claude API through the SDK: HTTP transport replaced, no real call.</summary>
[TestFixture]
public sealed class AnthropicAiClientTests
{
    private static AiCall Call(TimeSpan timeout) => new("sk-ant-test-0000000000000000", "claude-opus-5-5", 256, timeout, "Consigne", "Alerte");

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("CompleteAsync_WhenOnlyTheTimeoutChanges_ShouldKeepTheSameClient", CompleteAsync_WhenOnlyTheTimeoutChanges_ShouldKeepTheSameClient),
            ("CompleteAsync_WhenTheApiNeverAnswers_ShouldGiveUpAfterTheTimeoutRetriesIncluded", CompleteAsync_WhenTheApiNeverAnswers_ShouldGiveUpAfterTheTimeoutRetriesIncluded),
            ("""CompleteAsync_WhenTheApiAnswersAnError_ShouldExplainItShortly (HttpStatusCode.NotFound, "not_found_error", nameof(Messages.Ai_ModelUnknown))""", () => CompleteAsync_WhenTheApiAnswersAnError_ShouldExplainItShortly(HttpStatusCode.NotFound, "not_found_error", nameof(Messages.Ai_ModelUnknown))),
            ("""CompleteAsync_WhenTheApiAnswersAnError_ShouldExplainItShortly ((HttpStatusCode)529, "overloaded_error", nameof(Messages.Ai_Busy))""", () => CompleteAsync_WhenTheApiAnswersAnError_ShouldExplainItShortly((HttpStatusCode)529, "overloaded_error", nameof(Messages.Ai_Busy))),
            ("""CompleteAsync_WhenTheApiAnswersAnError_ShouldExplainItShortly (HttpStatusCode.Unauthorized, "authentication_error", nameof(Messages.Ai_KeyRejected))""", () => CompleteAsync_WhenTheApiAnswersAnError_ShouldExplainItShortly(HttpStatusCode.Unauthorized, "authentication_error", nameof(Messages.Ai_KeyRejected))),
            ("CompleteAsync_WhenTheCallerCancels_ShouldPropagateTheCancellation", () => { CompleteAsync_WhenTheCallerCancels_ShouldPropagateTheCancellation(); return Task.CompletedTask; }));

        async Task CompleteAsync_WhenOnlyTheTimeoutChanges_ShouldKeepTheSameClient()
        {
            var calls = 0;
            using var handler = new StubHandler(_ =>
            {
                calls++;
                var response = new HttpResponseMessage(HttpStatusCode.NotFound)
                {
                    Content = new StringContent("""{"type":"error","error":{"type":"not_found_error","message":"x"}}""", Encoding.UTF8, "application/json")
                };
                response.Headers.Add("x-should-retry", "false");
                return Task.FromResult(response);
            });
            using var client = new AnthropicAiClient(NullLogger<AnthropicAiClient>.Instance) { Handler = handler };

            await Assert.ThrowsAsync<ApiException>(() => client.CompleteAsync(Call(TimeSpan.FromSeconds(30)), CancellationToken.None));
            var first = ClientOf(client);
            foreach (var seconds in new[] { 60, 30, 60 })
                await Assert.ThrowsAsync<ApiException>(() => client.CompleteAsync(Call(TimeSpan.FromSeconds(seconds)), CancellationToken.None));

            Assert.Multiple(() =>
            {
                Assert.That(calls, Is.EqualTo(4));
                Assert.That(ClientOf(client), Is.SameAs(first), "un client par clé, quel que soit le délai");
            });
        }

        async Task CompleteAsync_WhenTheApiNeverAnswers_ShouldGiveUpAfterTheTimeoutRetriesIncluded()
        {
            // We count the attempts made against the transport rather than measure a wall-clock duration (unstable under load): a per-attempt
            // timeout (as with the SDK alone) would make three of them (two retries); the end-to-end timeout cuts everything at the first one.
            var attempts = 0;
            using var handler = new StubHandler(async ct =>
            {
                Interlocked.Increment(ref attempts);
                await Task.Delay(Timeout.Infinite, ct);
                return new HttpResponseMessage(HttpStatusCode.OK);
            });
            using var client = new AnthropicAiClient(NullLogger<AnthropicAiClient>.Instance) { Handler = handler };

            var ex = await Assert.ThrowsAsync<ApiException>(() => client.CompleteAsync(Call(TimeSpan.FromMilliseconds(300)), CancellationToken.None));

            Assert.Multiple(() =>
            {
                Assert.That(ex!.Message, Is.EqualTo(Messages.Ai_Unreachable));
                Assert.That(attempts, Is.LessThan(3), "le délai réglé vaut pour tout l'appel, relances du SDK comprises");
            });
        }

        async Task CompleteAsync_WhenTheApiAnswersAnError_ShouldExplainItShortly(HttpStatusCode status, string type, string message)
        {
            using var handler = new StubHandler(_ =>
            {
                var response = new HttpResponseMessage(status)
                {
                    Content = new StringContent($$$"""{"type":"error","error":{"type":"{{{type}}}","message":"x"}}""", Encoding.UTF8, "application/json")
                };
                response.Headers.Add("x-should-retry", "false");
                return Task.FromResult(response);
            });
            using var client = new AnthropicAiClient(NullLogger<AnthropicAiClient>.Instance) { Handler = handler };

            var ex = await Assert.ThrowsAsync<ApiException>(() => client.CompleteAsync(Call(TimeSpan.FromSeconds(30)), CancellationToken.None));

            Assert.That(ex!.Message, Is.EqualTo(Messages.ResourceManager.GetString(message, System.Globalization.CultureInfo.CurrentUICulture)));
        }

        void CompleteAsync_WhenTheCallerCancels_ShouldPropagateTheCancellation()
        {
            using var handler = new StubHandler(async ct =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return new HttpResponseMessage(HttpStatusCode.OK);
            });
            using var client = new AnthropicAiClient(NullLogger<AnthropicAiClient>.Instance) { Handler = handler };
            using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

            Assert.That(() => client.CompleteAsync(Call(TimeSpan.FromSeconds(30)), cancel.Token), Throws.InstanceOf<OperationCanceledException>());
        }
    }

    private static object? ClientOf(AnthropicAiClient client) =>
        typeof(AnthropicAiClient).GetField("_Client", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(client);

    private sealed class StubHandler(Func<CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => answer(cancellationToken);
    }
}
