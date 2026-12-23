extern alias WilcoWeb;

using System.Reflection;
using Entities.Interfaces;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using WilcoWeb::Wilco.Pages.ReverseProxy;
using WilcoWeb::Wilco.Services;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     "Remove" window of a reverse proxy site rendered for real (HtmlRenderer): the refused write (file changed, SSH cut,
///     preview expired) consumed the preview; "Remove" has no field to adjust, a new preview prepares itself, the error is still said and the
///     button runs again with the new preview (otherwise only "Close" was left).
/// </summary>
[TestFixture]
public sealed class ReverseProxySiteDialogRenderTests
{
    [Test]
    public async Task ApplyAsync_WhenRemovingFailsOnceThePreviewIsTaken_ShouldPrepareANewPreviewKeepTheErrorAndRetryWithIt()
    {
        var api = Substitute.For<IProxmoxApiClient>();
        var proxy = new ReverseProxyDto { Id = "p1", Name = "Traefik", Address = "https://traefik.example.com" };
        api.GetReverseProxySiteOptionsAsync("p1", "status_example_com", Arg.Any<CancellationToken>())
            .Returns(ApiResponse<ReverseProxyEditOptionsDto>.Ok(new ReverseProxyEditOptionsDto { Writable = true, EntryPoints = ["websecure"] }));
        api.GetServicesAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<DatacenterServicesDto>>.Ok([]));
        var datacenter = new DatacenterDto { Id = "dc1", Name = "Labo", ApiUrl = "https://pve.test:8006", TokenId = "wilco@pve!t", Protection = DatacenterProtection.Test,
            Arming = new ArmingStatusDto { IsArmed = true } };
        api.GetDatacentersAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<DatacenterDto>>.Ok([datacenter]));
        api.GetDatacenterAsync("dc1", Arg.Any<CancellationToken>()).Returns(ApiResponse<DatacenterDto>.Ok(datacenter));
        api.PreviewReverseProxySiteAsync("p1", Arg.Any<ReverseProxySiteRequest>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<ReverseProxySitePreviewDto>.Ok(new ReverseProxySitePreviewDto { PreviewId = "aperçu-1" }),
                ApiResponse<ReverseProxySitePreviewDto>.Ok(new ReverseProxySitePreviewDto { PreviewId = "aperçu-2" }));
        api.ApplyReverseProxySiteAsync("p1", Arg.Any<ReverseProxySiteApplyRequest>(), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<ReverseProxySiteResultDto>.Fail("CONFLICT", "Le fichier a changé depuis l'aperçu."),
                ApiResponse<ReverseProxySiteResultDto>.Ok(new ReverseProxySiteResultDto { Applied = true, Message = "Traefik : site status.example.com retiré." }));
        var line = new ReverseProxyLine("p1", "Traefik", "status.example.com", ["172.21.0.60:3001"], null, "Status", ReverseProxyTls.LetsEncrypt, false,
            new ReverseProxySiteDto { Host = "status.example.com" }) { WilcoSite = "status_example_com" };
        await using var hub = new HubService(new ConfigurationBuilder().Build(), null!, api, new PublicSettingsState(api), NullLogger<HubService>.Instance);
        var dialog = await RenderAsync(api, hub);

        await dialog.InvokeAsync("ShowAsync", proxy, ReverseProxySiteChange.Remove, line);
        await dialog.InvokeAsync("ApplyAsync");
        var afterFailure = dialog.Html;
        await dialog.InvokeAsync("ApplyAsync");

        Assert.Multiple(() =>
        {
            Assert.That(afterFailure, Does.Contain("Le fichier a changé depuis l'aperçu."), "l'erreur reste dite");
            Assert.That(afterFailure, Does.Contain("Retirer le site"), "le bouton reste : pas seulement « Fermer »");
            Assert.That(dialog.Html, Does.Contain("site status.example.com retiré"));
        });
        await api.Received(2).PreviewReverseProxySiteAsync("p1", Arg.Is<ReverseProxySiteRequest>(r => r.Change == ReverseProxySiteChange.Remove && r.Site == "status_example_com"),
            Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await api.Received(1).ApplyReverseProxySiteAsync("p1", Arg.Is<ReverseProxySiteApplyRequest>(r => r.PreviewId == "aperçu-2"), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task ApplyAsync_WhenABatchFailsHalfway_ShouldRereadThePageAndKeepTheWriteError()
    {
        var api = Substitute.For<IProxmoxApiClient>();
        var proxy = new ReverseProxyDto { Id = "p1", Name = "Traefik", Address = "https://traefik.example.com" };
        api.GetReverseProxySiteOptionsAsync("p1", Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<ReverseProxyEditOptionsDto>.Ok(new ReverseProxyEditOptionsDto { Writable = true, EntryPoints = ["websecure"] }));
        api.GetServicesAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<DatacenterServicesDto>>.Ok([]));
        var datacenter = new DatacenterDto { Id = "dc1", Name = "Labo", ApiUrl = "https://pve.test:8006", TokenId = "wilco@pve!t", Protection = DatacenterProtection.Test,
            Arming = new ArmingStatusDto { IsArmed = true } };
        api.GetDatacentersAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<DatacenterDto>>.Ok([datacenter]));
        api.GetDatacenterAsync("dc1", Arg.Any<CancellationToken>()).Returns(ApiResponse<DatacenterDto>.Ok(datacenter));
        // The first site is removed, SSH cut at the second: the new preview of the batch is refused (the first one is no longer there).
        api.PreviewReverseProxySitesAsync("p1", Arg.Any<ReverseProxySiteBatchRequest>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<ReverseProxySitePreviewDto>.Ok(new ReverseProxySitePreviewDto { PreviewId = "aperçu-1" }),
                ApiResponse<ReverseProxySitePreviewDto>.Fail("FORBIDDEN", "Site pas écrit par wilco."));
        api.ApplyReverseProxySiteAsync("p1", Arg.Any<ReverseProxySiteApplyRequest>(), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<ReverseProxySiteResultDto>.Fail("BAD_REQUEST", "Traefik : écriture impossible (SSH coupé)."));
        var lines = new[] { "a", "b" }.Select(n => new ReverseProxyLine("p1", "Traefik", $"{n}.example.com", ["172.21.0.60:3001"], null, n, ReverseProxyTls.LetsEncrypt, false,
            new ReverseProxySiteDto { Host = $"{n}.example.com" }) { WilcoSite = $"{n}_example_com" }).ToList();
        await using var hub = new HubService(new ConfigurationBuilder().Build(), null!, api, new PublicSettingsState(api), NullLogger<HubService>.Instance);
        var reread = new List<string>();
        var dialog = await RenderAsync(api, hub, reread.Add);

        await dialog.InvokeAsync("ShowBatchAsync", proxy, ReverseProxySiteChange.Remove, lines);
        await dialog.InvokeAsync("ApplyAsync");

        Assert.Multiple(() =>
        {
            Assert.That(reread, Is.EqualTo(new[] { "p1" }), "page relue : le site déjà retiré n'y reste pas");
            Assert.That(dialog.Html, Does.Contain("écriture impossible (SSH coupé)"), "la raison de l'échec reste dite");
        });
    }

    private static async Task<Rendered> RenderAsync(IProxmoxApiClient api, HubService hub, Action<string>? reread = null)
    {
        var access = new AccessState(api, new ViewAsState());
        var dialogs = new DialogService();
        var toasts = new ToastService();
        var gate = new ArmingGate();
        var services = new ServiceCollection()
            .AddSingleton(api).AddSingleton(access).AddSingleton(Substitute.For<IJSRuntime>()).AddSingleton<IToastService>(toasts).AddSingleton(gate).AddSingleton(hub)
            .AddSingleton(new GuestActionRunner(dialogs, toasts, hub, access, gate))
            .AddSingleton<NavigationManager>(new TestNavigation()).BuildServiceProvider();
        var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        object? instance = null;
        var host = new Dictionary<string, object?> { ["Captured"] = (Action<object>)(c => instance = c), ["Reread"] = reread ?? (_ => { }) };
        var root = await renderer.Dispatcher.InvokeAsync(() => renderer.RenderComponentAsync<Host>(ParameterView.FromDictionary(host)));
        return new Rendered(renderer, root, () => instance!);
    }

    private sealed record Rendered(HtmlRenderer Renderer, HtmlRootComponent Root, Func<object> Instance)
    {
        public string Html => Renderer.Dispatcher.InvokeAsync(() => System.Net.WebUtility.HtmlDecode(Root.ToHtmlString())).GetAwaiter().GetResult();

        public Task InvokeAsync(string method, params object?[] args) => Renderer.Dispatcher.InvokeAsync(async () =>
        {
            var target = Instance();
            var found = target.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .First(m => m.Name == method && m.GetParameters().Length == args.Length);
            await (Task)found.Invoke(target, args)!;
            // As after a click (EventCallback): the window is rendered again once the action is finished.
            target.GetType().GetMethod("StateHasChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, []);
        });
    }

    /// <summary>Renders the window and returns its instance (actions called like a click).</summary>
    private sealed class Host : ComponentBase
    {
        [Parameter] public Action<object> Captured { get; set; } = null!;

        [Parameter] public Action<string> Reread { get; set; } = null!;

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<ReverseProxySiteDialog>(0);
            builder.AddAttribute(1, nameof(ReverseProxySiteDialog.OnChanged), EventCallback.Factory.Create<string>(this, Reread));
            builder.AddComponentReferenceCapture(2, Captured);
            builder.CloseComponent();
        }
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/");

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
        }
    }
}
