extern alias WilcoWeb;

using System.Security.Claims;
using Entities.Interfaces;
using Entities.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using WilcoWeb::Wilco.Pages.Tools;
using WilcoWeb::Wilco.Services;

namespace Wilco.Api.Tests.Web;

/// <summary>"Change the CPU" rendered for real: the preview read again after a change of choice is never the previous one.</summary>
[TestFixture]
public sealed class CpuBulkDialogRenderTests
{
    private static IServiceProvider Services(IProxmoxApiClient api)
    {
        api.GetMyAccessAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<EffectiveAccessDto>.Fail("UNAVAILABLE", "Droits illisibles."));
        var toasts = new ToastService();
        var access = new AccessState(api, new ViewAsState());
        var hub = new HubService(new ConfigurationBuilder().Build(), null!, api, new PublicSettingsState(api), NullLogger<HubService>.Instance);
        var gate = new ArmingGate();
        return new ServiceCollection()
            .AddSingleton(api).AddSingleton(access).AddSingleton(Substitute.For<IJSRuntime>()).AddSingleton<IToastService>(toasts).AddSingleton(toasts).AddSingleton(gate)
            .AddSingleton(hub).AddSingleton(new PublicSettingsState(api)).AddSingleton(new GuestActionRunner(new DialogService(), toasts, hub, access, gate))
            .AddSingleton<AuthenticationStateProvider>(new SignedIn()).AddSingleton<NavigationManager>(new TestNavigation()).BuildServiceProvider();
    }

    private static CpuBulkPreviewDto Preview(int cores) => new([new CpuBulkItemDto(101, "web", "pve1", "running", false, new CpuShape("x86-64-v2-AES", 1, 2), new CpuShape("x86-64-v2-AES", 1, cores),
        CpuBulkOutcome.AtRestart, "au prochain redémarrage")]);

    [Test]
    public async Task Apply_is_blocked_while_the_new_preview_is_loading()
    {
        var api = Substitute.For<IProxmoxApiClient>();
        var pending = new TaskCompletionSource<ApiResponse<CpuBulkPreviewDto>>();
        api.PreviewCpuBulkAsync("dc1", Arg.Any<CpuBulkRequest>(), Arg.Any<CancellationToken>()).Returns(pending.Task);
        var datacenter = new DatacenterDto { Id = "dc1", Name = "Labo", ApiUrl = "https://pve.test:8006", TokenId = "wilco@pve!t", Protection = DatacenterProtection.Test };
        await using var dialog = await ComponentHarness<CpuBulkDialog>.CreateAsync(Services(api), new Dictionary<string, object> { ["Datacenters"] = (IReadOnlyList<DatacenterDto>)[datacenter] });
        dialog.SetField("_DcId", "dc1");
        dialog.Field<HashSet<int>>("_Chosen")!.Add(101);
        dialog.SetField("_Cores", 4);
        dialog.SetField("_Preview", Preview(2));

        var refreshing = dialog.Start("RefreshPreviewAsync");

        Assert.That(dialog.Field<CpuBulkPreviewDto>("_Preview"), Is.Null, "pendant la relecture, l'ancien aperçu ne reste pas à l'écran : le bouton dit « Aperçu en cours »");
        pending.SetResult(ApiResponse<CpuBulkPreviewDto>.Ok(Preview(4)));
        await refreshing;
        Assert.That(dialog.Field<CpuBulkPreviewDto>("_Preview")!.Items[0].After.Cores, Is.EqualTo(4), "le nouvel aperçu prend la place");
    }

    private sealed class SignedIn : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "admin")], "test"))));
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/");

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
        }
    }
}
