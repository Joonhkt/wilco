extern alias WilcoWeb;

using Entities.Interfaces;
using Entities.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using WilcoWeb::Wilco.Pages.Settings;
using WilcoWeb::Wilco.Services;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Observability cards rendered for real: a state that could not be read is said, with "Retry". Never "No token, create one": creating one
///     revokes the token that Prometheus uses.
/// </summary>
[TestFixture]
public sealed class ObservabiliteCardsRenderTests
{
    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("https://wilco.example.org/", "https://wilco.example.org/settings");
    }

    private static async Task<ComponentHarness<ObservabiliteCards>> RenderAsync(IProxmoxApiClient api)
    {
        api.GetMyAccessAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<EffectiveAccessDto>.Ok(new EffectiveAccessDto { PrincipalId = "user:7" }));
        var access = new AccessState(api, new ViewAsState());
        await access.EnsureLoadedAsync();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ApiBaseUrl"] = "http://api:8080/api" }).Build();
        var services = new ServiceCollection().AddSingleton(api).AddSingleton(access).AddSingleton(Substitute.For<IJSRuntime>())
            .AddSingleton<IToastService>(new ToastService()).AddSingleton<IConfiguration>(configuration).AddSingleton<NavigationManager>(new TestNavigation())
            .BuildServiceProvider();
        return await ComponentHarness<ObservabiliteCards>.CreateAsync(services);
    }

    private static IProxmoxApiClient Api()
    {
        var api = Substitute.For<IProxmoxApiClient>();
        api.GetLokiStatusAsync().ReturnsForAnyArgs(ApiResponse<LokiStatusDto>.Ok(new LokiStatusDto()));
        api.GetGrafanaAsync().ReturnsForAnyArgs(ApiResponse<GrafanaStatusDto>.Ok(new GrafanaStatusDto()));
        api.GetPrometheusCollectAsync().ReturnsForAnyArgs(ApiResponse<PrometheusCollectDto>.Ok(new PrometheusCollectDto { MetricsEnabled = true, HasToken = true }));
        return api;
    }

    [Test]
    public async Task Cards_WhenTheirStatesAreUnreadable_ShouldSayItAndNeverOfferToCreateAToken()
    {
        var api = Api();
        api.GetLokiStatusAsync().ReturnsForAnyArgs(ApiResponse<LokiStatusDto>.Fail("UNAVAILABLE", "Loki illisible."));
        api.GetGrafanaAsync().ReturnsForAnyArgs(ApiResponse<GrafanaStatusDto>.Fail("UNAVAILABLE", "Grafana illisible."));
        api.GetPrometheusCollectAsync().ReturnsForAnyArgs(ApiResponse<PrometheusCollectDto>.Fail("UNAVAILABLE", "Prometheus illisible."));
        await using var cards = await RenderAsync(api);
        var failed = cards.Html;

        api.GetPrometheusCollectAsync().ReturnsForAnyArgs(ApiResponse<PrometheusCollectDto>.Ok(new PrometheusCollectDto { MetricsEnabled = true, HasToken = true }));
        await cards.InvokeAsync("LoadStatesAsync");
        var read = cards.Html;

        Assert.Multiple(() =>
        {
            Assert.That(failed, Does.Contain("Loki illisible.").And.Contain("Grafana illisible.").And.Contain("Prometheus illisible."));
            Assert.That(failed, Does.Contain("Réessayer"));
            Assert.That(failed, Does.Not.Contain("Activer et créer un jeton"), "créer un jeton révoque celui en service");
            Assert.That(failed, Does.Not.Contain("Aucun jeton au coffre"), "Grafana illisible : on ne sait pas s'il y a un jeton");
            Assert.That(read, Does.Contain("Régénérer").And.Not.Contain("Prometheus illisible."), "relue : la carte revient");
        });
    }

    [Test]
    public async Task Prometheus_WhenShown_ShouldGiveTheAddressWhereTheApiAnswersNotTheOneOfTheInterface()
    {
        await using var cards = await RenderAsync(Api());

        Assert.That(cards.Html, Does.Contain("http://api:8080/metrics").And.Not.Contain("https://wilco.example.org/metrics"), "l'interface ne sert pas /metrics");
    }
}
