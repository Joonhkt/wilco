extern alias WilcoWeb;

using System.Reflection;
using Entities.Constants;
using Entities.Interfaces;
using Entities.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using WilcoWeb::Wilco.Pages.Datacenters;
using WilcoWeb::Wilco.Services;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Hardware step ("IPMI" window of a node) rendered for real: once the card is saved, the window says what is configured and only offers
///     an "OK" (closes and re-reads the page), without "Cancel" or "Save"; a failure keeps the form, its error and its buttons;
///     in the "Add a node" wizard (no return requested), no "OK" (its Next/Back buttons remain its own).
/// </summary>
[TestFixture]
public sealed class NodeHardwareConfiguredRenderTests
{
    [Test]
    public async Task SaveAsync_WhenTheCardIsSaved_ShouldSayWhatIsConfiguredAndOfferOnlyOk()
    {
        var api = Api(save: ApiResponse<NodeHardwareDto>.Ok(new NodeHardwareDto { Card = Card() }));
        var closed = 0;
        var saved = new List<bool>();
        var step = await RenderAsync(api, () => closed++, saved.Add);

        await step.InvokeAsync("SaveAsync");
        var html = step.Html;

        Assert.Multiple(() =>
        {
            Assert.That(html, Does.Contain("IPMI configuré").And.Contain("iDRAC").And.Contain("10.0.9.14"), "ce qui est configuré, en court");
            Assert.That(html, Does.Contain("OK</button>").And.Contain("btn-primary"), "un seul bouton principal « OK »");
            Assert.That(html, Does.Not.Contain("Annuler").And.Not.Contain("Enregistrer").And.Not.Contain("Tester"), "plus de bouton du formulaire");
            Assert.That(saved, Is.EqualTo(new[] { true }), "la fenêtre est prévenue : son « Fermer » du pied s'efface");
        });

        await step.InvokeAsync("ConfirmAsync");

        Assert.That(closed, Is.EqualTo(1), "« OK » ferme la fenêtre");
    }

    [Test]
    public async Task SaveAsync_WhenTheSaveFails_ShouldKeepTheFormTheErrorAndItsButtons()
    {
        var api = Api(save: ApiResponse<NodeHardwareDto>.Fail("BAD_REQUEST", "Compte refusé par la carte."));
        var step = await RenderAsync(api, () => { }, _ => { });

        await step.InvokeAsync("SaveAsync");
        var html = step.Html;

        Assert.Multiple(() =>
        {
            Assert.That(html, Does.Contain("Compte refusé par la carte."));
            Assert.That(html, Does.Contain("Enregistrer").And.Contain("Annuler"));
            Assert.That(html, Does.Not.Contain("OK</button>").And.Not.Contain("IPMI configuré"));
        });
    }

    [Test]
    public async Task SaveAsync_WhenTheStepIsInTheAddNodeWizard_ShouldNotOfferOk()
    {
        var api = Api(save: ApiResponse<NodeHardwareDto>.Ok(new NodeHardwareDto { Card = Card() }));
        var step = await RenderAsync(api, null, null);

        await step.InvokeAsync("SaveAsync");

        Assert.That(step.Html, Does.Not.Contain("OK</button>").And.Not.Contain("IPMI configuré"), "l'assistant garde ses propres boutons");
    }

    private static ManagementCardDto Card() => new() { DatacenterId = "dc1", Node = "pve1", Kind = ManagementCardKind.Idrac, Address = "10.0.9.14", Username = "root", HasPassword = true };

    private static IProxmoxApiClient Api(ApiResponse<NodeHardwareDto> save)
    {
        var api = Substitute.For<IProxmoxApiClient>();
        api.GetMyAccessAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<EffectiveAccessDto>.Ok(new EffectiveAccessDto
        {
            PrincipalId = "user:7", Grants = [new AccessGrant(Capabilities.NodesMaintenance, ScopeType.Datacenter, "dc1", null)]
        }));
        api.GetNodeHardwareAsync("dc1", "pve1", Arg.Any<CancellationToken>()).Returns(ApiResponse<NodeHardwareDto>.Ok(new NodeHardwareDto()));
        api.SaveManagementCardAsync("dc1", "pve1", Arg.Any<ManagementCardRequest>(), Arg.Any<CancellationToken>()).Returns(save);
        return api;
    }

    private static async Task<Rendered> RenderAsync(IProxmoxApiClient api, Action? ok, Action<bool>? savedChanged)
    {
        var access = new AccessState(api, new ViewAsState());
        var dialogs = new DialogService();
        var toasts = new ToastService();
        var gate = new ArmingGate();
        await using var hub = new HubService(new ConfigurationBuilder().Build(), null!, api, new PublicSettingsState(api), NullLogger<HubService>.Instance);
        var services = new ServiceCollection()
            .AddSingleton(api).AddSingleton(access).AddSingleton(Substitute.For<IJSRuntime>()).AddSingleton<IToastService>(toasts).AddSingleton(gate).AddSingleton(hub)
            .AddSingleton(new GuestActionRunner(dialogs, toasts, hub, access, gate)).BuildServiceProvider();
        var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        object? instance = null;
        var host = new Dictionary<string, object?> { ["Captured"] = (Action<object>)(c => instance = c), ["Ok"] = ok, ["SavedChanged"] = savedChanged };
        var root = await renderer.Dispatcher.InvokeAsync(() => renderer.RenderComponentAsync<Host>(ParameterView.FromDictionary(host)));
        var rendered = new Rendered(renderer, root, () => instance!);
        // The card does not exist yet: the entry form opens by default; we fill it like a user.
        await rendered.SetAsync("_Address", "10.0.9.14");
        await rendered.SetAsync("_Username", "root");
        await rendered.SetAsync("_Password", "secret");
        return rendered;
    }

    private sealed record Rendered(HtmlRenderer Renderer, HtmlRootComponent Root, Func<object> Instance)
    {
        public string Html => Renderer.Dispatcher.InvokeAsync(() => System.Net.WebUtility.HtmlDecode(Root.ToHtmlString())).GetAwaiter().GetResult();

        public Task SetAsync(string field, string value) => Renderer.Dispatcher.InvokeAsync(() =>
            Instance().GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(Instance(), value));

        public Task InvokeAsync(string method) => Renderer.Dispatcher.InvokeAsync(async () =>
        {
            var target = Instance();
            await (Task)target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.Invoke(target, [])!;
            target.GetType().GetMethod("StateHasChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, []);
        });
    }

    private sealed class Host : ComponentBase
    {
        [Parameter] public Action<object> Captured { get; set; } = null!;

        [Parameter] public Action? Ok { get; set; }

        [Parameter] public Action<bool>? SavedChanged { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<NodeHardwareStep>(0);
            builder.AddAttribute(1, nameof(NodeHardwareStep.Datacenter), new DatacenterRef("dc1", "Labo", DatacenterProtection.Test));
            builder.AddAttribute(2, nameof(NodeHardwareStep.Node), "pve1");
            builder.AddAttribute(3, nameof(NodeHardwareStep.Ready), true);
            if (Ok is not null)
                builder.AddAttribute(4, "OnOk", EventCallback.Factory.Create(this, Ok));
            if (SavedChanged is not null)
                builder.AddAttribute(5, "SavedChanged", EventCallback.Factory.Create<bool>(this, SavedChanged));
            builder.AddComponentReferenceCapture(6, Captured);
            builder.CloseComponent();
        }
    }
}
