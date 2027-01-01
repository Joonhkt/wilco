extern alias WilcoWeb;

using System.Security.Claims;
using Entities.Constants;
using Entities.Interfaces;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using WilcoWeb::Wilco.Services;
using WilcoWeb::Wilco.Shared.Components.Proxmox;

namespace Wilco.Api.Tests.Web;

/// <summary>"Update packages" of a host rendered for real: the maintenance is recommended when a package needs a restart, the update stays possible.</summary>
[TestFixture]
public sealed class HostPackagesDialogRenderTests
{
    private const string Maintenance = "Passer par la maintenance", Anyway = "Mettre à jour quand même", Everything = "Tout mettre à jour";

    private static readonly GuestRefDto _Host = new() { DatacenterId = "dc1", DatacenterName = "Labo", Node = "pve1", Name = "pve1", VmId = HostSoftwareRules.NodeKey("pve1") };

    [Test]
    public async Task Show_WhenAPackageNeedsARestart_ShouldRecommendTheMaintenanceAndKeepTheUpdate()
    {
        await using var dialog = await OpenAsync(Preview("proxmox-kernel-6.14", "openssl"), new PackageFocus("proxmox-kernel-6.14", null, ["proxmox-kernel-6.14"], 2));

        Assert.Multiple(() =>
        {
            Assert.That(dialog.Html, Does.Contain("proxmox-kernel-6.14 demande un redémarrage de pve1").And.Contain(Maintenance));
            Assert.That(dialog.DisabledButtons(Anyway), Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task Show_WhenNoChosenPackageNeedsARestart_ShouldOnlyWarnForEverything()
    {
        await using var dialog = await OpenAsync(Preview("proxmox-kernel-6.14", "openssl"), new PackageFocus("openssl", null, ["openssl", "libssl3t64"], 2));
        var alone = (dialog.Html.Contains(Maintenance, StringComparison.Ordinal), dialog.DisabledButtons("Mettre à jour openssl").Count);

        dialog.SetField("_All", true);
        await dialog.RenderAsync();

        Assert.Multiple(() =>
        {
            Assert.That(alone, Is.EqualTo((false, 1)), "openssl alone: no warning, the update is the main button");
            Assert.That(dialog.Html, Does.Contain(Maintenance), "everything brings the kernel");
        });
    }

    [Test]
    public async Task Show_WhenTheScriptIsOld_ShouldGreyOutThePackageWithTheReasonAndChooseNothing()
    {
        await using var dialog = await OpenAsync(Preview("openssl") with { PackagesBlocked = "Script en version 1.0.0-beta.5" }, new PackageFocus("openssl", null, ["openssl"], 2));

        // The button and its reason are only in the page once the datacenter is armed: the rule is read.
        var opened = (dialog.Html, Chosen: dialog.Field<bool>("_All"), Blocker: dialog.Call("get_Blocker"));
        dialog.SetField("_All", true);
        await dialog.RenderAsync();

        Assert.Multiple(() =>
        {
            Assert.That(opened.Html, Does.Contain("Script en version 1.0.0-beta.5").And.Contain("Mettre à jour openssl sur pve1"));
            Assert.That(opened.Blocker, Is.EqualTo("Choisissez quoi mettre à jour"));
            Assert.That(opened.Html, Does.Not.Contain("pick-square-on"));
            Assert.That(opened.Chosen, Is.False, "one package was asked: everything is never chosen for the person");
            Assert.That(dialog.Html, Does.Contain("Mettre à jour les paquets de pve1"));
            Assert.That(dialog.Call("get_Blocker"), Is.Not.EqualTo(opened.Blocker));
            Assert.That(dialog.DisabledButtons(Everything), Is.Not.Empty);
        });
    }

    [TestCase(JobState.Running, "Mise à jour de pve1 en cours")]
    [TestCase(JobState.Error, "La mise à jour de pve1 n'a pas abouti")]
    [TestCase(JobState.Ok, null)]
    public async Task Next_WhenAnotherHostWasStarted_ShouldWaitForItsSuccess(JobState state, string? reason)
    {
        await using var dialog = await OpenAsync(Preview("openssl"), new PackageFocus("openssl", null, ["openssl"], 2), state);
        dialog.Field<Dictionary<GuestRefDto, string>>("_Jobs")![_Host] = "j1";
        dialog.SetField("_Last", _Host);

        await dialog.InvokeAsync("ReadAsync", _Host with { DatacenterId = "dc2", Node = "pve2", Name = "pve2" });

        NUnit.Framework.Constraints.Constraint expected = reason is null ? Is.Null : Does.StartWith(reason);
        Assert.That(dialog.Field<string>("_Waiting"), expected);
    }

    private static MaintenancePreviewDto Preview(params string[] packages) => new()
    {
        Datacenter = new DatacenterRef("dc1", "Labo", DatacenterProtection.Test), Node = "pve1", PackagesPending = packages.Length,
        Packages = [.. packages.Select(p => new PackageUpdateDto { Package = p })]
    };

    private static async Task<ComponentHarness<HostPackagesDialog>> OpenAsync(MaintenancePreviewDto preview, PackageFocus focus, JobState started = JobState.Ok)
    {
        var api = Substitute.For<IProxmoxApiClient>();
        api.GetMyAccessAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<EffectiveAccessDto>.Ok(new EffectiveAccessDto
        {
            PrincipalId = "user:7", Grants = [new AccessGrant(Capabilities.NodesMaintenance, ScopeType.All, null, null)]
        }));
        api.GetJobAsync("j1", Arg.Any<CancellationToken>()).Returns(ApiResponse<JobDto>.Ok(new JobDto { Id = "j1", Tool = ToolIds.Maintenance, Title = "pve1", DatacenterId = "dc1", DatacenterName = "Labo", RequestedBy = "admin", State = started }));
        api.PreviewMaintenanceAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<MaintenanceRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<MaintenancePreviewDto>.Ok(preview));
        api.GetDatacenterAsync("dc1", Arg.Any<CancellationToken>()).Returns(ApiResponse<DatacenterDto>.Fail("UNAVAILABLE", "Datacenter illisible."));
        var toasts = new ToastService();
        var access = new AccessState(api, new ViewAsState());
        await access.EnsureLoadedAsync();
        var hub = new HubService(new ConfigurationBuilder().Build(), null!, api, new PublicSettingsState(api), NullLogger<HubService>.Instance);
        var gate = new ArmingGate();
        var services = new ServiceCollection()
            .AddSingleton(api).AddSingleton(access).AddSingleton(Substitute.For<IJSRuntime>()).AddSingleton<IToastService>(toasts).AddSingleton(toasts).AddSingleton(gate)
            .AddSingleton(hub).AddSingleton(new PublicSettingsState(api)).AddSingleton(new GuestActionRunner(new DialogService(), toasts, hub, access, gate))
            .AddSingleton<AuthenticationStateProvider>(new SignedIn()).AddSingleton<NavigationManager>(new TestNavigation()).BuildServiceProvider();
        var dialog = await ComponentHarness<HostPackagesDialog>.CreateAsync(services);
        await dialog.InvokeAsync("ShowAsync", (IReadOnlyList<GuestRefDto>)[_Host], focus);
        return dialog;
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
