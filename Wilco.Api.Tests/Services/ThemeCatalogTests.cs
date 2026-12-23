extern alias WilcoWeb;

using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Wilco.Api.Tests.Support;
using WilcoWeb::Wilco.Services;
using WilcoWeb::Wilco.Services.Auth;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Catalog of the site's themes: a theme imported from the API folder only appeared after a restart of the site, the
///     catalog being kept for life. It is reread after a short delay and the old one is kept if the API no longer answers.
/// </summary>
[TestFixture]
public sealed class ThemeCatalogTests
{
    private static ThemeCatalogEntry Entry(string id) =>
        new() { Id = id, Version = "1", Manifest = new ThemeManifest { Name = id } };

    private static ThemeCatalogDto Catalog(string @default, params string[] ids) =>
        new() { Default = @default, Themes = [.. ids.Select(Entry)] };

    private sealed class ScriptedHandler(Func<HttpResponseMessage> next) : HttpMessageHandler
    {
        public Func<HttpResponseMessage> Next { get; set; } = next;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(Next());
    }

    private static HttpResponseMessage Reply(ThemeCatalogDto catalog) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(new ApiResponse<ThemeCatalogDto> { Success = true, Data = catalog }) };

    private static ThemeCatalog Create(ScriptedHandler handler, ManualTimeProvider time)
    {
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(ThemeCatalog.HttpClientName).Returns(_ => new HttpClient(handler, disposeHandler: false));
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ApiBaseUrl"] = "http://api.test/api" }).Build();
        var options = Options.Create(new UiAuthenticationOptions { Mode = "Dev" });
        return new ThemeCatalog(factory, config, options, time, NullLogger<ThemeCatalog>.Instance);
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("GetAsync_WhenRefreshDelayPassed_ShouldReadTheNewCatalog", GetAsync_WhenRefreshDelayPassed_ShouldReadTheNewCatalog),
            ("GetAsync_WhenRefreshFails_ShouldKeepThePreviousCatalog", GetAsync_WhenRefreshFails_ShouldKeepThePreviousCatalog));

        async Task GetAsync_WhenRefreshDelayPassed_ShouldReadTheNewCatalog()
        {
            var time = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
            var handler = new ScriptedHandler(() => Reply(Catalog("base", "base")));
            using var catalog = Create(handler, time);

            var first = await catalog.StyleAsync(null);
            handler.Next = () => Reply(Catalog("wilco", "base", "wilco"));
            var tooSoon = await catalog.StyleAsync(null);
            time.Advance(TimeSpan.FromSeconds(31));
            var later = await catalog.StyleAsync(null);

            Assert.Multiple(() =>
            {
                Assert.That(first.Id, Is.EqualTo("base"));
                Assert.That(tooSoon.Id, Is.EqualTo("base"), "avant le délai : catalogue gardé");
                Assert.That(later.Id, Is.EqualTo("wilco"), "après le délai : catalogue relu");
            });
        }

        async Task GetAsync_WhenRefreshFails_ShouldKeepThePreviousCatalog()
        {
            var time = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
            var handler = new ScriptedHandler(() => Reply(Catalog("wilco", "base", "wilco")));
            using var catalog = Create(handler, time);

            await catalog.StyleAsync(null);
            handler.Next = () => new HttpResponseMessage(HttpStatusCode.InternalServerError);
            time.Advance(TimeSpan.FromSeconds(31));
            var kept = await catalog.GetAsync();
            var style = await catalog.StyleAsync(null);

            Assert.Multiple(() =>
            {
                Assert.That(kept, Is.Not.Null, "l'ancien catalogue est renvoyé, pas null");
                Assert.That(kept!.Default, Is.EqualTo("wilco"));
                Assert.That(style.Id, Is.EqualTo("wilco"));
            });
        }
    }
}
