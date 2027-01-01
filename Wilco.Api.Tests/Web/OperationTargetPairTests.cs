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

/// <summary>Target card with two datacenters, rendered for real: one signature each under passkey, a single code otherwise.</summary>
[TestFixture]
public sealed class OperationTargetPairTests
{
    private static readonly DateTimeOffset _Until = DateTimeOffset.UtcNow.AddMinutes(30);

    private IProxmoxApiClient _Api = null!;
    private FakeBrowser _Js = null!;
    private List<bool> _Ready = null!;

    [SetUp]
    public void SetUp()
    {
        (_Api, _Js, _Ready) = (Substitute.For<IProxmoxApiClient>(), new FakeBrowser(), []);
        _Api.GetMyPasskeysAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<PasskeysDto>.Ok(new PasskeysDto { Items = [new PasskeyDto { Id = "k1", Name = "Key" }], Available = true }));
        _Api.PasskeyArmChallengeAsync(Arg.Any<string>(), Arg.Any<PasskeyScopeRequest>(), Arg.Any<CancellationToken>())
            .Returns(c => ApiResponse<PasskeyChallengeDto>.Ok(new PasskeyChallengeDto { ChallengeId = c.Arg<string>(), Options = "{}" }));
        _Api.PasskeyArmAsync(Arg.Any<string>(), Arg.Any<PasskeyResponseRequest>(), Arg.Any<CancellationToken>()).Returns(Armed(true));
        _Api.ArmAsync(Arg.Any<string>(), Arg.Any<ArmRequest?>(), Arg.Any<CancellationToken>()).Returns(Armed(false));
        _Api.ArmPbsAsync(Arg.Any<string>(), Arg.Any<ArmRequest?>(), Arg.Any<CancellationToken>()).Returns(Armed(false));
    }

    [TestCase(EndpointKind.Pve)]
    [TestCase(EndpointKind.Pbs)]
    public async Task Arm_WhenBothAreSignedByPasskey_ShouldSignEachScopeBeforeBeingReady(EndpointKind first)
    {
        Locked(passkey: true);
        await using var card = await RenderAsync(first);
        await card.InvokeAsync("StartArmingAsync");
        Assert.That(card.Html, Does.Contain("Votre passkey signe").And.Match(Signing("one")).And.Not.Contain("armé jusqu'à"));

        await SignAsync(card);

        await _Api.Received(1).PasskeyArmChallengeAsync("dc1", Arg.Is<PasskeyScopeRequest>(s => s.Gestures.Single() == "1120"), Arg.Any<CancellationToken>());
        await _Api.DidNotReceive().PasskeyArmAsync("dc2", Arg.Any<PasskeyResponseRequest>(), Arg.Any<CancellationToken>());
        Assert.That((card.Html.Contains("armé jusqu'à", StringComparison.Ordinal), _Ready.Contains(true)), Is.EqualTo((false, false)), "only one is signed");
        Assert.That(card.Html, Does.Match(Signing("two")));

        await SignAsync(card);

        await _Api.Received(1).PasskeyArmChallengeAsync("dc2", Arg.Is<PasskeyScopeRequest>(s => s.Gestures.Single() == "2255"), Arg.Any<CancellationToken>());
        await _Api.Received(1).PasskeyArmAsync("dc2", Arg.Any<PasskeyResponseRequest>(), Arg.Any<CancellationToken>());
        Assert.That((card.Html.Contains("armé jusqu'à", StringComparison.Ordinal), _Ready[^1]), Is.EqualTo((true, true)));
    }

    [Test]
    public async Task Arm_WhenTheSecondSignatureIsCancelled_ShouldStayLocked()
    {
        Locked(passkey: true);
        await using var card = await RenderAsync(EndpointKind.Pve);
        await card.InvokeAsync("StartArmingAsync");
        await SignAsync(card);
        _Js.Answer = """{"ok":false,"cancelled":true}""";

        await SignAsync(card);

        await _Api.DidNotReceive().PasskeyArmAsync("dc2", Arg.Any<PasskeyResponseRequest>(), Arg.Any<CancellationToken>());
        Assert.That((card.Html.Contains("armé jusqu'à", StringComparison.Ordinal), _Ready.Contains(true)), Is.EqualTo((false, false)));
    }

    /// <summary>"Confirm: action" arms what waits: never the action with a single signature.</summary>
    [Test]
    public async Task ArmPending_WhenOnlyTheFirstIsSigned_ShouldNotLetTheActionGo()
    {
        Locked(passkey: true);
        await using var card = await RenderAsync(EndpointKind.Pve);
        await card.InvokeAsync("StartArmingAsync");

        Assert.That((await card.ResultAsync<bool>("ArmAsync"), await card.ResultAsync<bool>("ArmAsync")), Is.EqualTo((false, true)));
    }

    [Test]
    public async Task Arm_WhenTheOptionIsOff_ShouldArmBothWithOneCode()
    {
        Locked(passkey: false);
        _Api.GetPairArmingChallengeAsync("dc1", "dc2", Arg.Any<CancellationToken>())
            .Returns(ApiResponse<ArmingChallengeDto>.Ok(new ArmingChallengeDto { Required = true, ChallengeId = "c", Code = "7460", ExpiresAt = _Until }));
        await using var card = await RenderAsync(EndpointKind.Pve);
        await card.InvokeAsync("StartArmingAsync");

        await card.InvokeOnAsync(card.Field<ArmingCodePrompt>("_Prompt")!, "OnInputAsync", "7460");

        await _Api.Received(1).ArmAsync("dc1", Arg.Is<ArmRequest?>(r => r!.Code == "7460"), Arg.Any<CancellationToken>());
        await _Api.Received(1).ArmPbsAsync("dc2", Arg.Is<ArmRequest?>(r => r!.Code == "7460"), Arg.Any<CancellationToken>());
        Assert.That((card.Html.Contains("armé jusqu'à", StringComparison.Ordinal), _Ready[^1]), Is.EqualTo((true, true)));
    }

    /// <summary>Two PBS: the API draws a code for one server, a single one never arms both.</summary>
    [Test]
    public async Task Arm_WhenTwoPbsAskACode_ShouldAskOneForEach()
    {
        Locked(passkey: false);
        foreach (var (id, code) in new[] { ("dc1", "1111"), ("dc2", "2222") })
            _Api.GetPbsArmingChallengeAsync(id, Arg.Any<CancellationToken>()).Returns(ApiResponse<ArmingChallengeDto>.Ok(new ArmingChallengeDto { Required = true, ChallengeId = id, Code = code, ExpiresAt = _Until }));
        await using var card = await RenderAsync(EndpointKind.Pbs);
        await card.InvokeAsync("StartArmingAsync");
        Assert.That(card.Html, Does.Match(Signing("one")).And.Contain("1111").And.Not.Contain("Un seul code"));

        await card.InvokeOnAsync(card.Field<ArmingCodePrompt>("_Prompt")!, "OnInputAsync", "1111");

        await _Api.DidNotReceive().ArmPbsAsync("dc2", Arg.Any<ArmRequest?>(), Arg.Any<CancellationToken>());
        Assert.That(card.Html, Does.Match(Signing("two")).And.Contain("2222").And.Not.Contain("armé jusqu'à"));
        Assert.That(_Ready[^1], Is.False);

        await card.InvokeOnAsync(card.Field<ArmingCodePrompt>("_Prompt")!, "OnInputAsync", "2222");

        await _Api.Received(1).ArmPbsAsync("dc2", Arg.Is<ArmRequest?>(r => r!.Code == "2222" && r.ChallengeId == "dc2"), Arg.Any<CancellationToken>());
        Assert.That((card.Html.Contains("armé jusqu'à", StringComparison.Ordinal), _Ready[^1]), Is.EqualTo((true, true)));
    }

    [Test]
    public async Task Arm_WhenTwoPbsAskNoCode_ShouldArmBothAtOnce()
    {
        Locked(passkey: false);
        await using var card = await RenderAsync(EndpointKind.Pbs);
        await card.InvokeAsync("StartArmingAsync");

        Assert.That((_Ready[^1], await card.ResultAsync<bool>("ArmAsync")), Is.EqualTo((true, true)));

        await _Api.Received(1).ArmPbsAsync("dc1", null, Arg.Any<CancellationToken>());
        await _Api.Received(1).ArmPbsAsync("dc2", null, Arg.Any<CancellationToken>());
    }

    /// <summary>One signature for all the runs of a schedule, naming its backup server, whatever the person has armed.</summary>
    [TestCase(true, false)]
    [TestCase(true, true)]
    [TestCase(false, true)]
    public async Task Arm_WhenAScheduleActsOnAPbs_ShouldSignOnceNamingIt(bool datacenterInProduction, bool armed)
    {
        Locked(passkey: true, armed);
        if (!datacenterInProduction)
            _Api.GetDatacenterAsync("dc1", Arg.Any<CancellationToken>()).Returns(Read("dc1", passkey: false, armed: true));
        _Api.PasskeyJobChallengeAsync(Arg.Any<string>(), Arg.Any<PasskeyJobChallengeRequest>(), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<PasskeyChallengeDto>.Ok(new PasskeyChallengeDto { ChallengeId = "job", Options = "{}" }));
        await using var card = await RenderAsync(EndpointKind.Pve, "plan");
        Assert.That(_Ready.Contains(true), Is.False, "never ready without its signature");
        await card.InvokeAsync("StartArmingAsync");
        Assert.That(card.Html, Does.Contain("Votre passkey signe").And.Not.Contain("au plus"));

        Assert.That(await card.ResultAsync<bool>("ArmAsync"), Is.True);

        await _Api.Received(1).PasskeyJobChallengeAsync("dc1", Arg.Is<PasskeyJobChallengeRequest>(r => r.Kind == "plan" && r.PbsId == "dc2"), Arg.Any<CancellationToken>());
        await _Api.DidNotReceive().PasskeyArmAsync(Arg.Any<string>(), Arg.Any<PasskeyResponseRequest>(), Arg.Any<CancellationToken>());
        Assert.That(((OperationTargetCard)card.Instance).SignedJob?.ChallengeId, Is.EqualTo("job"));
    }

    private static ApiResponse<ArmingStatusDto> Armed(bool passkey) => ApiResponse<ArmingStatusDto>.Ok(new ArmingStatusDto { IsArmed = true, ArmedUntil = _Until, Passkey = passkey });

    /// <summary>Both locked; the API answers a code for a pair, and says "passkey" for a single one.</summary>
    private void Locked(bool passkey, bool armed = false)
    {
        _Api.GetDatacenterAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(c => Read(c.Arg<string>(), passkey, armed));
        _Api.GetPbsServerAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(c => Read(c.Arg<string>(), passkey, armed));
        var single = ApiResponse<ArmingChallengeDto>.Ok(new ArmingChallengeDto { Passkey = passkey });
        _Api.GetArmingChallengeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(single);
        _Api.GetPbsArmingChallengeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(single);
        _Api.GetPairArmingChallengeAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<ArmingChallengeDto>.Ok(new ArmingChallengeDto { Required = true, ChallengeId = "c", Code = "1234", ExpiresAt = _Until }));
    }

    private static ApiResponse<DatacenterDto> Read(string id, bool passkey, bool armed) => ApiResponse<DatacenterDto>.Ok(new DatacenterDto
    {
        Id = id, Name = id, ApiUrl = "https://pve.example.test:8006", TokenId = "t@pve!x", Protection = DatacenterProtection.Production,
        Arming = new ArmingStatusDto { Passkey = passkey, IsArmed = armed, ArmedUntil = armed ? _Until : null }
    });

    /// <summary>The datacenter that the prompt names.</summary>
    private static string Signing(string name) => $@"otc-code""[^>]*>\s*<strong[^>]*>{name}</strong>";

    /// <summary>"Sign with my passkey", in the card.</summary>
    private static Task SignAsync(ComponentHarness<OperationTargetCard> card) => card.InvokeOnAsync(card.Field<ArmingCodePrompt>("_Prompt")!, "ArmClickAsync");

    private async Task<ComponentHarness<OperationTargetCard>> RenderAsync(EndpointKind first, string? job = null)
    {
        var services = new ServiceCollection()
            .AddSingleton(_Api).AddSingleton<IJSRuntime>(_Js).AddSingleton<IToastService>(new ToastService()).AddSingleton(new ArmingGate())
            .AddSingleton(new HubService(new ConfigurationBuilder().Build(), null!, _Api, new PublicSettingsState(_Api), NullLogger<HubService>.Instance))
            .AddSingleton<NavigationManager>(new TestNavigation()).BuildServiceProvider();
        return await ComponentHarness<OperationTargetCard>.CreateAsync(services, new Dictionary<string, object>
        {
            ["Target"] = new OperationTarget(new DatacenterRef("dc1", "one", DatacenterProtection.Production), "departure", first, Passkey: PasskeyPlan.ForTool(ToolIds.Relocation), PasskeyJob: job),
            ["Also"] = new OperationTarget(new DatacenterRef("dc2", "two", DatacenterProtection.Production), "arrival", EndpointKind.Pbs, Passkey: PasskeyPlan.ForTool(ToolIds.QDeviceAdd)),
            ["ReadyChanged"] = EventCallback.Factory.Create<bool>(this, (bool ready) => _Ready.Add(ready))
        });
    }

    private sealed class FakeBrowser : IJSRuntime
    {
        public string Answer { get; set; } = """{"ok":true,"response":"r"}""";

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => new((TValue)(object)Answer);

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
