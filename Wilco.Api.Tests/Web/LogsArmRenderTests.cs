extern alias WilcoWeb;

using System.Reflection;
using Entities.Constants;
using Entities.Interfaces;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using WilcoWeb::Wilco.Pages.Logs;
using WilcoWeb::Wilco.Services;
using WilcoWeb::Wilco.Shared.Components.Proxmox;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Logs, "Arm the N datacenters" rendered for real (HtmlRenderer): button hidden without the right to arm any of them, code entry kept
///     when the 1st datacenter is refused for another reason, datacenter under passkey says "passkey required" with its page, without a code.
/// </summary>
[TestFixture]
public sealed class LogsArmRenderTests
{
    private IProxmoxApiClient _Api = null!;

    [SetUp]
    public void SetUp()
    {
        _Api = Substitute.For<IProxmoxApiClient>();
        _Api.GetMyAccessAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<EffectiveAccessDto>.Ok(new EffectiveAccessDto
        {
            PrincipalId = "user:7", Grants = [new AccessGrant(Capabilities.Arming, ScopeType.Datacenter, "dc2", null), new AccessGrant(Capabilities.Arming, ScopeType.Datacenter, "dc3", null)]
        }));
        _Api.GetGroupArmingChallengeAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<ArmingChallengeDto>.Ok(new ArmingChallengeDto { Required = true, ChallengeId = "c1", Code = "1234", ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(1) }));
    }

    [Test]
    public async Task ArmButton_WhenTheUserMayArmNoneOfTheReadOnlyDatacenters_ShouldNotShow()
    {
        var none = await RenderAsync<LogsArmButton>(new() { ["Errors"] = Errors("dc1"), ["NameOf"] = (Func<string, string>)(id => id) });
        var some = await RenderAsync<LogsArmButton>(new() { ["Errors"] = Errors("dc1", "dc2"), ["NameOf"] = (Func<string, string>)(id => id) });

        Assert.Multiple(() =>
        {
            Assert.That(none.Html, Does.Not.Contain("<button"), "aucun armable : pas de bouton qui ouvrirait une fenêtre de « pas le droit »");
            Assert.That(some.Html, Does.Contain("Armer les 2 datacenters"));
        });
    }

    [Test]
    public async Task ArmEachAsync_WhenTheFirstIsRefusedForAnotherReasonThenTheCodeIsWrong_ShouldKeepTheCodeEntry()
    {
        _Api.ArmAsync("dc1", Arg.Any<ArmRequest?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<ArmingStatusDto>.Fail(ApiErrorCodes.Forbidden, "passkey requise"));
        _Api.ArmAsync("dc2", Arg.Any<ArmRequest?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<ArmingStatusDto>.Fail(ApiErrorCodes.ArmingCodeWrong, "code faux"),
                ApiResponse<ArmingStatusDto>.Ok(new ArmingStatusDto { IsArmed = true }));
        IReadOnlyList<ArmingCodePrompt.ArmOutcome>? outcomes = null;
        var each = EventCallback.Factory.Create<IReadOnlyList<ArmingCodePrompt.ArmOutcome>>(new object(), o => outcomes = o);
        var prompt = await RenderAsync<ArmingCodePrompt>(new()
        {
            ["Id"] = "dc1", ["AlsoIds"] = (IReadOnlyList<string>)["dc2"], ["Name"] = "les 2 datacenters", ["OnArmedEach"] = each
        });

        await prompt.InvokeAsync("OnInputAsync", "1235");
        var afterWrong = prompt.Html;
        var outcomesAfterWrong = outcomes;
        await prompt.InvokeAsync("OnInputAsync", "1234");

        Assert.Multiple(() =>
        {
            Assert.That(outcomesAfterWrong, Is.Null, "code faux : rien n'est rendu comme armé ou refusé");
            Assert.That(afterWrong, Does.Contain("code faux").And.Contain("inputmode=\"numeric\""), "la saisie reste, avec la raison");
            Assert.That(outcomes!.Select(o => (o.Id, o.Status?.IsArmed == true)), Is.EqualTo(new[] { ("dc1", false), ("dc2", true) }));
        });
    }

    [Test]
    public async Task OpenAsync_WhenADatacenterIsArmedByPasskey_ShouldSayItWithItsPageAndAskNoCodeForIt()
    {
        _Api.GetDatacentersAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<DatacenterDto>>.Ok(
        [
            Datacenter("dc1", passkey: false), Datacenter("dc2", passkey: true), Datacenter("dc3", passkey: false)
        ]));
        _Api.GetArmingChallengeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<ArmingChallengeDto>.Ok(new ArmingChallengeDto { Required = true, ChallengeId = "c3", Code = "5678" }));
        var dialog = await RenderAsync<LogsArmDialog>(new()
        {
            ["Datacenters"] = (IReadOnlyList<LogReadOnlyDatacenter>)[new("dc1", 1), new("dc2", 2), new("dc3", 1)], ["NameOf"] = (Func<string, string>)(id => id)
        });

        await dialog.InvokeAsync("OpenAsync");
        var html = dialog.Html;

        Assert.Multiple(() =>
        {
            Assert.That(html, Does.Contain("2 sources : passkey requise, à armer depuis sa page").And.Contain("href=\"/datacenters/dc2\""));
            Assert.That(html, Does.Contain("1 source : pas le droit"), "dc1 : pas le droit d'armer");
        });
        // Code requested for dc3 only: never for the datacenter under passkey.
        await _Api.DidNotReceive().GetGroupArmingChallengeAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>());
        await _Api.Received(1).GetArmingChallengeAsync("dc3", Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task OnArmedEach_WhenNoDatacenterIsArmed_ShouldNotSayArmedNorReadAgain()
    {
        _Api.GetDatacentersAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<DatacenterDto>>.Ok([Datacenter("dc2", passkey: false), Datacenter("dc3", passkey: false)]));
        var rearmed = 0;
        var dialog = await RenderAsync<LogsArmDialog>(new()
        {
            ["Datacenters"] = (IReadOnlyList<LogReadOnlyDatacenter>)[new("dc2", 1), new("dc3", 1)], ["NameOf"] = (Func<string, string>)(id => id),
            ["OnArmed"] = EventCallback.Factory.Create(new object(), () => rearmed++)
        });

        await dialog.InvokeAsync("OpenAsync");
        await dialog.InvokeAsync("OnArmedEachAsync", (IReadOnlyList<ArmingCodePrompt.ArmOutcome>)[new("dc2", null, "refus un"), new("dc3", null, "refus deux")]);
        var html = dialog.Html;

        Assert.Multiple(() =>
        {
            Assert.That(html, Does.Not.Contain("Armés : la lecture est relancée."), "rien n'a été armé");
            Assert.That(html, Does.Contain("Aucun datacenter armé").And.Contain("refus un").And.Contain("refus deux"));
            Assert.That(rearmed, Is.Zero, "rien d'armé : pas de relecture");
        });
    }

    [Test]
    public async Task Open_WhenNothingToArm_ShouldNotifyOnArmed()
    {
        _Api.GetDatacentersAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<DatacenterDto>>.Ok(
            [Datacenter("dc2", passkey: false) with { Arming = new ArmingStatusDto { IsArmed = true } }, Datacenter("dc3", passkey: false) with { Arming = new ArmingStatusDto { IsArmed = true } }]));
        var rearmed = 0;
        var dialog = await RenderAsync<LogsArmDialog>(new()
        {
            ["Datacenters"] = (IReadOnlyList<LogReadOnlyDatacenter>)[new("dc2", 1), new("dc3", 1)], ["NameOf"] = (Func<string, string>)(id => id),
            ["OnArmed"] = EventCallback.Factory.Create(new object(), () => rearmed++)
        });

        await dialog.InvokeAsync("OpenAsync");

        Assert.That(rearmed, Is.EqualTo(1), "armés ailleurs entre-temps : la page relit sans attendre « Actualiser »");
    }

    [Test]
    public async Task Open_WhenNoRowIsArmedNorToArm_ShouldNotReadAgain()
    {
        _Api.GetDatacentersAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<DatacenterDto>>.Ok([Datacenter("dc2", passkey: true)]));
        var rearmed = 0;
        var dialog = await RenderAsync<LogsArmDialog>(new()
        {
            ["Datacenters"] = (IReadOnlyList<LogReadOnlyDatacenter>)[new("dc1", 1), new("dc2", 1)], ["NameOf"] = (Func<string, string>)(id => id),
            ["OnArmed"] = EventCallback.Factory.Create(new object(), () => rearmed++)
        });

        await dialog.InvokeAsync("OpenAsync");

        Assert.That(rearmed, Is.Zero, "rien d'armé : la lecture ne changerait rien");
    }

    [Test]
    public async Task Open_WhenDatacentersReadFails_ShouldShowError()
    {
        _Api.GetDatacentersAsync(Arg.Any<CancellationToken>())
            .Returns(ApiResponse<IReadOnlyList<DatacenterDto>>.Fail(ApiErrorCodes.InternalError, "base de données muette"));
        var dialog = await RenderAsync<LogsArmDialog>(new()
        {
            ["Datacenters"] = (IReadOnlyList<LogReadOnlyDatacenter>)[new("dc2", 1), new("dc3", 1)], ["NameOf"] = (Func<string, string>)(id => id)
        });

        await dialog.InvokeAsync("OpenAsync");
        var html = dialog.Html;

        Assert.Multiple(() =>
        {
            Assert.That(html, Does.Contain("base de données muette").And.Contain("Réessayer"), "l'erreur de lecture, avec Réessayer");
            Assert.That(html, Does.Not.Contain("pas le droit"), "jamais « pas le droit » pour une lecture qui a échoué");
        });
    }

    [Test]
    public async Task WhenThePasskeyListIsLoadedAndEmpty_ShouldShowTheNoPasskeyMessage()
    {
        // Response that arrives after the first render, as in the browser.
        _Api.GetMyPasskeysAsync(Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            await Task.Delay(30);
            return ApiResponse<PasskeysDto>.Ok(new PasskeysDto());
        });
        var prompt = await RenderAsync<ArmingCodePrompt>(new()
        {
            ["Id"] = "dc1", ["Name"] = "prod", ["Challenge"] = new ArmingChallengeDto { Passkey = true }
        });

        await Task.Delay(300);
        var html = prompt.Html;

        Assert.That(html, Does.Contain("Vous n'avez pas encore de passkey.").And.Contain("Ouvrir Mon compte"));
    }

    [Test]
    public async Task WhenThePasskeyListCannotBeRead_ShouldShowTheErrorAndRetryInsteadOfNoPasskey()
    {
        var calls = 0;
        _Api.GetMyPasskeysAsync(Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            await Task.Delay(30);
            return ++calls == 1
                ? ApiResponse<PasskeysDto>.Fail(ApiErrorCodes.InternalError, "base de données muette")
                : ApiResponse<PasskeysDto>.Ok(new PasskeysDto());
        });
        var prompt = await RenderAsync<ArmingCodePrompt>(new()
        {
            ["Id"] = "dc1", ["Name"] = "prod", ["Challenge"] = new ArmingChallengeDto { Passkey = true }
        });

        await Task.Delay(300);
        var failed = prompt.Html;
        await prompt.InvokeAsync("LoadPasskeysAsync");
        await Task.Delay(300);
        var retried = prompt.Html;

        Assert.Multiple(() =>
        {
            Assert.That(failed, Does.Contain("base de données muette").And.Contain("Réessayer"), "l'erreur de lecture, avec Réessayer");
            Assert.That(failed, Does.Not.Contain("Vous n'avez pas encore de passkey."), "une lecture échouée n'est pas « aucune passkey »");
            Assert.That(retried, Does.Contain("Vous n'avez pas encore de passkey.").And.Not.Contain("base de données muette"), "Réessayer relit et efface l'erreur");
        });
    }

    [Test]
    public async Task PairArming_WhenTheSecondFails_ShouldStillReportTheFirstAsArmed()
    {
        var until = DateTimeOffset.UtcNow.AddMinutes(30);
        _Api.ArmAsync("dc1", Arg.Any<ArmRequest?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<ArmingStatusDto>.Ok(new ArmingStatusDto { IsArmed = true, ArmedUntil = until }));
        _Api.ArmAsync("dc2", Arg.Any<ArmRequest?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<ArmingStatusDto>.Fail(ApiErrorCodes.Forbidden, "pas le droit d'armer l'arrivée"));
        ArmingStatusDto? first = null;
        ArmingStatusDto? both = null;
        var prompt = await RenderAsync<ArmingCodePrompt>(new()
        {
            ["Id"] = "dc1", ["AlsoId"] = "dc2", ["Name"] = "départ", ["Challenge"] = new ArmingChallengeDto { Required = false },
            ["OnFirstArmed"] = EventCallback.Factory.Create<ArmingStatusDto>(new object(), s => first = s),
            ["OnArmed"] = EventCallback.Factory.Create<ArmingStatusDto>(new object(), s => both = s)
        });

        await prompt.InvokeAsync("ArmAsync");
        var html = prompt.Html;

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.Not.Null, "l'hôte apprend que le départ est armé");
            Assert.That(first?.ArmedUntil, Is.EqualTo(until));
            Assert.That(both, Is.Null, "la paire n'est pas armée");
            Assert.That(html, Does.Contain("pas le droit d'armer l'arrivée"), "le refus du second reste affiché");
        });
    }

    private static IReadOnlyList<LogSourceErrorDto> Errors(params string[] datacenters) =>
        [.. datacenters.Select(dc => new LogSourceErrorDto { SourceId = LogRules.SourceId(LogSourceKind.Vm, dc, "web", 101), Reason = "lecture seule", ReadOnly = true })];

    private static DatacenterDto Datacenter(string id, bool passkey) => new()
    {
        Id = id, Name = id, ApiUrl = "https://pve.test:8006", TokenId = "wilco@pve!t", Protection = DatacenterProtection.Production, Arming = new ArmingStatusDto { Passkey = passkey }
    };

    private async Task<Rendered> RenderAsync<T>(Dictionary<string, object?> parameters) where T : IComponent
    {
        var access = new AccessState(_Api, new ViewAsState());
        await access.EnsureLoadedAsync();
        var services = new ServiceCollection()
            .AddSingleton(_Api).AddSingleton(access).AddSingleton(Substitute.For<IJSRuntime>()).AddSingleton<IToastService>(new ToastService())
            .AddSingleton<NavigationManager>(new TestNavigation()).BuildServiceProvider();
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
            await (Task)target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.Invoke(target, args)!;
        });
    }

    /// <summary>Renders the <see cref="Type" /> component and returns its instance (actions called like a click or a keystroke).</summary>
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
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/");

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
        }
    }
}
