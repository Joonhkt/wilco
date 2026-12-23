extern alias WilcoWeb;

using Entities.Constants;
using Entities.Interfaces;
using Entities.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using WilcoWeb::Wilco.Services;
using WilcoWeb::Wilco.Shared.Components.Proxmox;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Arming banner of a datacenter rendered for real (HtmlRenderer): under "Production arming by passkey", the window says
///     to sign with your passkey instead of an arming without code that the API refuses; with no code required, one click still arms.
/// </summary>
[TestFixture]
public sealed class ArmingControlRenderTests
{
    private static readonly DatacenterDto _Production = new() { Id = "dc1", Name = "prod-a", ApiUrl = "https://pve.example.test:8006", TokenId = "wilco@pve!t", Protection = DatacenterProtection.Production };

    private IProxmoxApiClient _Api = null!;

    [SetUp]
    public void SetUp()
    {
        _Api = Substitute.For<IProxmoxApiClient>();
        _Api.GetMyAccessAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<EffectiveAccessDto>.Ok(new EffectiveAccessDto
        {
            PrincipalId = "user:7", Grants = [new AccessGrant(Capabilities.Arming, ScopeType.Datacenter, "dc1", null)]
        }));
        _Api.GetMyPasskeysAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<PasskeysDto>.Ok(new PasskeysDto
        {
            Items = [new PasskeyDto { Id = "k1", Name = "Clé du poste", AddedAt = DateTimeOffset.UnixEpoch }], Available = true
        }));
        _Api.ArmAsync(Arg.Any<string>(), Arg.Any<ArmRequest?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<ArmingStatusDto>.Ok(new ArmingStatusDto { IsArmed = true, ArmedUntil = DateTimeOffset.UtcNow.AddMinutes(30) }));
    }

    [Test]
    public async Task Toggle_WhenProductionArmsByPasskey_ShouldShowThePasskeyWindowWithoutArming()
    {
        _Api.GetArmingChallengeAsync("dc1", Arg.Any<CancellationToken>()).Returns(ApiResponse<ArmingChallengeDto>.Ok(new ArmingChallengeDto { Passkey = true }));
        await using var control = await RenderAsync();

        await control.InvokeAsync("ToggleAsync");

        await _Api.DidNotReceive().ArmAsync(Arg.Any<string>(), Arg.Any<ArmRequest?>(), Arg.Any<CancellationToken>());
        Assert.That(control.Html, Does.Contain("signez avec votre passkey"));
    }

    [Test]
    public async Task Toggle_WhenNoCodeIsAsked_ShouldArmInOneClick()
    {
        _Api.GetArmingChallengeAsync("dc1", Arg.Any<CancellationToken>()).Returns(ApiResponse<ArmingChallengeDto>.Ok(new ArmingChallengeDto { Required = false }));
        await using var control = await RenderAsync();

        await control.InvokeAsync("ToggleAsync");

        await _Api.Received(1).ArmAsync("dc1", null, Arg.Any<CancellationToken>());
    }

    private async Task<ComponentHarness<ArmingControl>> RenderAsync()
    {
        var access = new AccessState(_Api, new ViewAsState());
        await access.EnsureLoadedAsync();
        var services = new ServiceCollection()
            .AddSingleton(_Api).AddSingleton(access).AddSingleton(Substitute.For<IJSRuntime>()).AddSingleton<IToastService>(new ToastService())
            .AddSingleton(new HubService(new ConfigurationBuilder().Build(), null!, _Api, new PublicSettingsState(_Api), NullLogger<HubService>.Instance))
            .AddSingleton<Microsoft.AspNetCore.Components.NavigationManager>(new TestNavigation())
            .BuildServiceProvider();
        return await ComponentHarness<ArmingControl>.CreateAsync(services, new Dictionary<string, object> { ["Datacenter"] = _Production });
    }

    private sealed class TestNavigation : Microsoft.AspNetCore.Components.NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/");

        protected override void NavigateToCore(string uri, Microsoft.AspNetCore.Components.NavigationOptions options)
        {
        }
    }
}
