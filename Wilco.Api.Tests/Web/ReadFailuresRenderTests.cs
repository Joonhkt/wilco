extern alias WilcoWeb;

using System.Reflection;
using Entities.Interfaces;
using Entities.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using WilcoWeb::Wilco.Pages;
using WilcoWeb::Wilco.Pages.Rights;
using WilcoWeb::Wilco.Services;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Failed readings rendered for real (HtmlRenderer): Permissions › Objects ("Given to") and readable address say the error, no more
///     endless spinner or "not found" screen; the namesakes of the readable address are named, without "Retry".
/// </summary>
[TestFixture]
public sealed class ReadFailuresRenderTests
{
    private IProxmoxApiClient _Api = null!;

    [SetUp]
    public void SetUp()
    {
        _Api = Substitute.For<IProxmoxApiClient>();
        _Api.GetMyAccessAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<EffectiveAccessDto>.Ok(new EffectiveAccessDto { PrincipalId = "user:7" }));
        _Api.GetPublicSettingsAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<Dictionary<string, string>>.Ok([]));
    }

    [Test]
    public async Task Load_WhenGivenReadFails_ShouldShowErrorNotSpinner()
    {
        _Api.GetObjectGroupsAsync(Arg.Any<CancellationToken>())
            .Returns(ApiResponse<IReadOnlyList<ObjectGroupDto>>.Ok([new ObjectGroupDto { Id = "g1", Name = "web" }]));
        _Api.GetObjectGroupsGivenAsync(Arg.Any<CancellationToken>())
            .Returns(ApiResponse<IReadOnlyDictionary<string, IReadOnlyList<ObjectHolderDto>>>.Fail(ApiErrorCodes.InternalError, "droits illisibles"));
        var tab = await RenderAsync<ObjectsTab>(new(), "http://localhost/rights");

        await tab.InvokeAsync("LoadAsync");
        var html = tab.Html;
        var given = System.Text.RegularExpressions.Regex.Match(html, "<td class=\"obj-given\"[^>]*>(.*?)</td>", System.Text.RegularExpressions.RegexOptions.Singleline);

        Assert.Multiple(() =>
        {
            Assert.That(html, Does.Contain("droits illisibles").And.Contain("web"));
            Assert.That(given.Success, Is.True, "colonne « Donné à » rendue");
            Assert.That(given.Groups[1].Value, Does.Not.Contain("app-spinner").And.Contain("—"), "plus de roue sans fin dans « Donné à »");
        });
    }

    [Test]
    public async Task Resolve_WhenApiFails_ShouldShowApiError()
    {
        _Api.GetDatacentersAsync(Arg.Any<CancellationToken>())
            .Returns(ApiResponse<IReadOnlyList<DatacenterDto>>.Fail(ApiErrorCodes.InternalError, "base muette"));
        var page = await RenderAsync<ReadableRoute>(new() { ["Dc"] = "paris", ["Name"] = "web" }, "http://localhost/paris/vm/web");

        await page.InvokeAsync("ResolveAsync");
        var html = page.Html;

        Assert.Multiple(() =>
        {
            Assert.That(html, Does.Contain("base muette").And.Contain("Réessayer"));
            Assert.That(html, Does.Not.Contain("Page introuvable"), "une lecture en échec n'est pas un objet introuvable");
        });
    }

    [Test]
    public async Task Resolve_WhenTwoVmsShareTheName_ShouldNameThemWithoutRetry()
    {
        _Api.GetDatacentersAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<DatacenterDto>>.Ok(
            [new DatacenterDto { Id = "dc1", Name = "paris", ApiUrl = "https://203.0.113.10:8006", TokenId = "wilco@pve!t" }]));
        _Api.GetDashboardAsync("dc1", Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<DashboardDto>.Ok(new DashboardDto
        {
            Guests =
            [
                new GuestSummary { DatacenterId = "dc1", DatacenterName = "paris", VmId = 101, Name = "web" },
                new GuestSummary { DatacenterId = "dc1", DatacenterName = "paris", VmId = 102, Name = "web" }
            ]
        }));
        var page = await RenderAsync<ReadableRoute>(new() { ["Dc"] = "paris", ["Name"] = "web" }, "http://localhost/paris/vm/web");

        await page.InvokeAsync("ResolveAsync");
        var html = page.Html;

        Assert.Multiple(() =>
        {
            Assert.That(html, Does.Contain("Plusieurs VM « web »").And.Contain("101").And.Contain("102"));
            Assert.That(html, Does.Not.Contain("Page introuvable"));
            Assert.That(html, Does.Not.Contain("Réessayer"), "relire ne changerait rien");
        });
    }

    private async Task<Rendered> RenderAsync<T>(Dictionary<string, object?> parameters, string uri) where T : IComponent
    {
        var access = new AccessState(_Api, new ViewAsState());
        await access.EnsureLoadedAsync();
        var services = new ServiceCollection()
            .AddSingleton(_Api).AddSingleton(access).AddSingleton(Substitute.For<IJSRuntime>()).AddSingleton<IToastService>(new ToastService())
            .AddSingleton<NavigationManager>(new TestNavigation(uri)).AddSingleton(new PublicSettingsState(_Api)).AddSingleton<IDialogService>(new DialogService())
            .BuildServiceProvider();
        var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        object? instance = null;
        var host = new Dictionary<string, object?> { ["Type"] = typeof(T), ["Values"] = parameters, ["Captured"] = (Action<object>)(c => instance = c) };
        var root = await renderer.Dispatcher.InvokeAsync(() => renderer.RenderComponentAsync<Host>(ParameterView.FromDictionary(host)));
        return new Rendered(renderer, root, () => instance!);
    }

    private sealed record Rendered(HtmlRenderer Renderer, HtmlRootComponent Root, Func<object> Instance)
    {
        public string Html => Renderer.Dispatcher.InvokeAsync(() => System.Net.WebUtility.HtmlDecode(Root.ToHtmlString())).GetAwaiter().GetResult();

        public Task InvokeAsync(string method, params object[] args) => Renderer.Dispatcher.InvokeAsync(async () =>
        {
            var target = Instance();
            await (Task)target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, [.. args.Select(a => a.GetType())])!
                .Invoke(target, args)!;
            // The action changed the state outside an event: the page is redrawn as after a click.
            target.GetType().GetMethod("StateHasChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, null);
        });
    }

    /// <summary>Renders the <see cref="Type" /> component and returns its instance (actions called like a click).</summary>
    private sealed class Host : ComponentBase
    {
        [Parameter] public Type Type { get; set; } = null!;
        [Parameter] public Dictionary<string, object?> Values { get; set; } = [];
        [Parameter] public Action<object> Captured { get; set; } = null!;

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent(0, Type);
            foreach (var (name, value) in Values)
                builder.AddComponentParameter(1, name, value);
            builder.AddComponentReferenceCapture(2, Captured);
            builder.CloseComponent();
        }
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation(string uri) => Initialize("http://localhost/", uri);

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
        }
    }
}
