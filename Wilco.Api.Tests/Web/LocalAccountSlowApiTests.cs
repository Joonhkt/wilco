extern alias WilcoWeb;

using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using LocalAccountClient = WilcoWeb::Wilco.Services.Auth.LocalAccountClient;
using UiAuthenticationOptions = WilcoWeb::Wilco.Services.Auth.UiAuthenticationOptions;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Slow API (client timeout exceeded) or response that is not JSON while re-reading the rights of a session or
///     the public settings → null (the session remains), never an exception that makes every page answer 500.
/// </summary>
[TestFixture]
public sealed class LocalAccountSlowApiTests
{
    private sealed class Answer(Func<HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(answer());
    }

    private static LocalAccountClient Client(Func<HttpResponseMessage> answer)
    {
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(new Answer(answer)));
        var options = Options.Create(new UiAuthenticationOptions { LocalSigningKey = Convert.ToBase64String(new byte[64]) });
        return new LocalAccountClient(factory, options, new ConfigurationBuilder().Build(), TimeProvider.System, NullLogger<LocalAccountClient>.Instance);
    }

    private static HttpResponseMessage Html() => new(HttpStatusCode.OK) { Content = new StringContent("<html>proxy</html>", Encoding.UTF8, "application/json") };

    // HttpClient timeout exceeded: TaskCanceledException although the request is not cancelled.
    private static HttpResponseMessage Timeout() => throw new TaskCanceledException("délai dépassé", new TimeoutException());

    [Test]
    public async Task AccessAsync_WhenTheApiIsSlowOrAnswersHtml_ShouldGiveNullInsteadOfThrowing()
    {
        var slow = await Client(Timeout).AccessAsync("local:1", "jules", CancellationToken.None);
        var html = await Client(Html).AccessAsync("local:1", "jules", CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(slow, Is.Null);
            Assert.That(html, Is.Null);
        });
    }

    [Test]
    public async Task PublicSettingsAsync_WhenTheApiIsSlowOrAnswersHtml_ShouldGiveNullInsteadOfThrowing()
    {
        var slow = await Client(Timeout).PublicSettingsAsync("local:1", "jules", CancellationToken.None);
        var html = await Client(Html).PublicSettingsAsync("local:1", "jules", CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(slow, Is.Null);
            Assert.That(html, Is.Null);
        });
    }

    [Test]
    public async Task VerifyAsync_WhenResponseIsNotJson_ShouldReturnUnavailable()
    {
        var (check, account) = await Client(Html).VerifyAsync("jules", "mot-de-passe", CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(check, Is.EqualTo(global::Entities.Services.LocalLoginCheck.Unavailable));
            Assert.That(account, Is.Null);
        });
    }

    [Test]
    public void AccessAsync_WhenThePageIsLeft_ShouldStillStop()
    {
        using var left = new CancellationTokenSource();
        left.Cancel();

        Assert.That(async () => await Client(Timeout).AccessAsync("local:1", "jules", left.Token), Throws.InstanceOf<OperationCanceledException>());
    }
}
