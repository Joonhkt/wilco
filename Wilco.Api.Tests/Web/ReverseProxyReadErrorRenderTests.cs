extern alias WilcoWeb;

using Entities.Interfaces;
using Entities.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using WilcoWeb::Wilco.Pages.Integrations;
using WilcoWeb::Wilco.Pages.ReverseProxy;
using WilcoWeb::Wilco.Services;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     A proxy can be read and still have something to say (its module could not put an old file back): the graph, the list and the window of
///     Integrations tell it, and it counts among the proxies to fix. A proxy with nothing to say shows none of it.
/// </summary>
[TestFixture]
public sealed class ReverseProxyReadErrorRenderTests
{
    private const string Error = "Proxy A : ancien fichier non remis.";

    [Test]
    public async Task Flow_WhenAReadProxyHasAnError_ShouldTellItAndKeepItRead()
    {
        await using var told = await ComponentHarness<ReverseProxyFlow>.CreateAsync(Services(), new Dictionary<string, object> { ["Reading"] = Reading(Error) });
        await using var quiet = await ComponentHarness<ReverseProxyFlow>.CreateAsync(Services(), new Dictionary<string, object> { ["Reading"] = Reading(null) });

        Assert.Multiple(() =>
        {
            Assert.That(told.Html, Does.Contain(Error).And.Contain("rpf-alert-bad").And.Contain("À vérifier"));
            Assert.That(told.Html, Does.Not.Contain("configuration illisible").And.Contain("app.example.com"));
            Assert.That(quiet.Html, Does.Not.Contain("rpf-alert").And.Contain("app.example.com"));
        });
    }

    [Test]
    public async Task List_WhenAReadProxyHasAnError_ShouldTellItAndCountItToFix()
    {
        await using var told = await ComponentHarness<ReverseProxyList>.CreateAsync(Services(), new Dictionary<string, object> { ["Page"] = Page(Error) });
        await using var quiet = await ComponentHarness<ReverseProxyList>.CreateAsync(Services(), new Dictionary<string, object> { ["Page"] = Page(null) });

        Assert.Multiple(() =>
        {
            Assert.That(told.Html, Does.Contain($">{Error}</td>").And.Contain("À vérifier").And.Contain("à corriger"));
            Assert.That(told.Html, Does.Not.Contain("À configurer").And.Contain("app.example.com"));
            Assert.That(quiet.Html, Does.Not.Contain("À vérifier").And.Not.Contain("à corriger").And.Contain("app.example.com"));
        });
    }

    [Test]
    public async Task Dialog_WhenTheSavedProxyIsReadWithAnError_ShouldTellBoth()
    {
        await using var dialog = await ComponentHarness<ReverseProxyDialog>.CreateAsync(Services());

        await dialog.InvokeAsync("ShowAsync", Reading(null).Proxy);
        dialog.SetField("_Result", Reading(Error));
        await dialog.RenderAsync();
        var told = dialog.Html;
        dialog.SetField("_Result", Reading(null));
        await dialog.RenderAsync();

        Assert.Multiple(() =>
        {
            Assert.That(told, Does.Contain("Proxy A lu : 1 site.").And.Contain(Error).And.Contain("net-access-ko"));
            Assert.That(dialog.Html, Does.Contain("Proxy A lu : 1 site.").And.Contain("net-access-ok"));
        });
    }

    private static ReverseProxyPageDto Page(string? error) => new() { Proxies = [Reading(error)] };

    private static ReverseProxyReadingDto Reading(string? error) => new()
    {
        Proxy = new ReverseProxyDto { Id = "p1", Name = "Proxy A", Kind = ReverseProxyKind.HaProxy, Address = "192.0.2.10" }, State = ReverseProxyReadState.Read,
        Error = error, Sites = [new ReverseProxySiteDto { Host = "app.example.com" }]
    };

    private static ServiceProvider Services()
    {
        var api = Substitute.For<IProxmoxApiClient>();
        api.GetPlaceAsync(default!, default).ReturnsForAnyArgs(ApiResponse<PlaceOfferDto>.Ok(new PlaceOfferDto()));
        return new ServiceCollection().AddSingleton(api).AddSingleton(new PublicSettingsState(api)).AddSingleton(Substitute.For<IJSRuntime>())
            .AddSingleton<IToastService>(new ToastService()).AddSingleton<IDialogService>(new DialogService())
            .AddSingleton(new AccessState(api, new ViewAsState())).BuildServiceProvider();
    }
}
