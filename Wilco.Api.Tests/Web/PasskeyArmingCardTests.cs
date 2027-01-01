extern alias WilcoWeb;

using Entities.Interfaces;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using WilcoWeb::Wilco.Services;
using WilcoWeb::Wilco.Shared.Components.Dialog;
using WilcoWeb::Wilco.Shared.Components.Proxmox;

namespace Wilco.Api.Tests.Web;

/// <summary>Target card of a production armed by passkey, rendered for real: what is signed, or why it cannot be. Setting off: the code, as before.</summary>
[TestFixture]
public sealed class PasskeyArmingCardTests
{
    private IProxmoxApiClient _Api = null!;

    [SetUp]
    public void SetUp()
    {
        _Api = Substitute.For<IProxmoxApiClient>();
        _Api.GetMyPasskeysAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<PasskeysDto>.Ok(new PasskeysDto { Items = [new PasskeyDto { Id = "k", Name = "clé" }] }));
        _Api.GetPbsServerAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call => ApiResponse<DatacenterDto>.Ok(new DatacenterDto
        {
            Id = call.Arg<string>(), Name = call.Arg<string>(), ApiUrl = "https://pbs.test:8007", TokenId = "wilco@pbs!t", Protection = DatacenterProtection.Production, Kind = EndpointKind.Pbs
        }));
        _Api.GetPbsArmingChallengeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<ArmingChallengeDto>.Ok(new ArmingChallengeDto { Passkey = true }));
        _Api.PasskeyArmChallengeAsync(Arg.Any<string>(), Arg.Any<PasskeyScopeRequest>(), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<PasskeyChallengeDto>.Ok(new PasskeyChallengeDto { ChallengeId = "c", Options = "{}" }));
        _Api.PasskeyArmAsync(Arg.Any<string>(), Arg.Any<PasskeyResponseRequest>(), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<ArmingStatusDto>.Ok(new ArmingStatusDto { IsArmed = true, Passkey = true, ArmedUntil = DateTimeOffset.UtcNow.AddMinutes(30) }));
    }

    [TestCase(100, true)]
    [TestCase(101, false)]
    public async Task Ready_WhenThePlanNamesTooManyObjects_ShouldSayItInsteadOfSigning(int guests, bool ready)
    {
        var plan = PasskeyPlan.ForPower(PowerAction.Shutdown, [.. Enumerable.Range(1000, guests).Select(id => (GuestType.Qemu, id))]);
        await using var card = await CardAsync(new() { ["Target"] = Target("pbs1", plan) });
        await card.InvokeAsync("StartArmingAsync");
        await card.RenderAsync();

        Assert.Multiple(() =>
        {
            Assert.That(card.Instance.GetType().GetProperty("Ready")!.GetValue(card.Instance), Is.EqualTo(ready));
            Assert.That(card.Html, ready ? Does.Contain("Signer avec ma passkey") : Does.Contain("Une passkey signe 100 objets au plus, ici 101."));
        });
    }

    // Production armed by code: the plan changes nothing, however long it is, and nothing is signed.
    [Test]
    public async Task ArmAsync_WhenThePasskeySettingIsOff_ShouldAskForTheCodeAsBefore()
    {
        _Api.GetPbsArmingChallengeAsync("pbs1", Arg.Any<CancellationToken>())
            .Returns(ApiResponse<ArmingChallengeDto>.Ok(new ArmingChallengeDto { Required = true, ChallengeId = "c1", Code = "7460", ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(2) }));
        _Api.ArmPbsAsync("pbs1", Arg.Any<ArmRequest?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<ArmingStatusDto>.Ok(new ArmingStatusDto { IsArmed = true, ArmedUntil = DateTimeOffset.UtcNow.AddMinutes(30) }));
        var plan = PasskeyPlan.ForPower(PowerAction.Shutdown, [.. Enumerable.Range(1000, 101).Select(id => (GuestType.Qemu, id))]);
        await using var card = await CardAsync(new() { ["Target"] = Target("pbs1", plan) });
        await card.InvokeAsync("StartArmingAsync");
        await card.RenderAsync();

        Assert.That(card.Html, Does.Contain("arming-inline-input").And.Not.Contain("passkey"));
        await card.InvokeOnAsync(card.Field<ArmingCodePrompt>("_Prompt")!, "OnInputAsync", "7460");

        await _Api.Received(1).ArmPbsAsync("pbs1", Arg.Is<ArmRequest?>(r => r != null && r.Code == "7460"), Arg.Any<CancellationToken>());
        await _Api.DidNotReceive().PasskeyArmChallengeAsync(Arg.Any<string>(), Arg.Any<PasskeyScopeRequest>(), Arg.Any<CancellationToken>());
    }

    private static OperationTarget Target(string id, PasskeyPlan plan) =>
        new(new DatacenterRef(id, id, DatacenterProtection.Production), "synchro", EndpointKind.Pbs, Passkey: plan);

    private Task<ComponentHarness<OperationTargetCard>> CardAsync(Dictionary<string, object> parameters) =>
        ComponentHarness<OperationTargetCard>.CreateAsync(new ServiceCollection()
            .AddSingleton(_Api).AddSingleton<IJSRuntime>(new SigningBrowser()).AddSingleton<IToastService>(new ToastService()).AddSingleton(new ArmingGate())
            .AddSingleton(new HubService(new ConfigurationBuilder().Build(), null!, _Api, new PublicSettingsState(_Api), NullLogger<HubService>.Instance))
            .AddSingleton<NavigationManager>(new TestNavigation()).BuildServiceProvider(), parameters);

    /// <summary>Browser whose passkey always signs.</summary>
    private sealed class SigningBrowser : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            ValueTask.FromResult(identifier == "passkeyHelper.get" ? (TValue)(object)"""{"ok":true,"response":"r"}""" : default!);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => InvokeAsync<TValue>(identifier, args);
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/");

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
        }
    }
}
