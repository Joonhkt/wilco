extern alias WilcoWeb;

using System.Text.Json.Nodes;
using Entities.Interfaces;
using Entities.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using Wilco.Api.Data;
using Wilco.Api.Tests.Web;
using WilcoWeb::Wilco.Pages.Modules;
using WilcoWeb::Wilco.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>The window that links a server by hand, on the real API: what one sends and shows is what the other reads and answers.</summary>
public sealed partial class ModuleServersIntegrationTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task Window_WhenTheModuleReadsTheSamePbs_ShouldLinkItAndEraseItsSecretOnlyIfTicked(bool forget)
    {
        var record = await DeclaredHereAsync("pbs");
        await using var window = await WindowAsync("PBS Paris");
        window.SetField("_Forget", forget);

        await window.InvokeAsync("LinkAsync");

        Assert.That(await Places.OfAsync("pbs", record, CancellationToken.None), Is.EqualTo(_New), window.Html);
        Assert.That(Kept(record).Length > 0, Is.EqualTo(!forget));
        Assert.That(window.Html, Does.Not.Contain("role=\"alert\"").And.Not.Contain("n'est pas effacé"));
    }

    [Test]
    public async Task Window_WhenNothingProvesTheServer_ShouldShowBothSidesThenLinkOnceConfirmed()
    {
        var record = await DeclaredHereAsync("traefik");
        await using var window = await WindowAsync("Edge");
        window.SetField("_Forget", true);

        await window.InvokeAsync("LinkAsync");

        Assert.That(window.Html, Does.Contain("comparez vous-même").And.Contain("Edge").And.Contain("https://192.0.2.30").And.Contain("Our module").And.Contain("adresse non donnée"));
        Assert.That(await Places.IsGivenAsync("traefik", record, CancellationToken.None), Is.False);
        window.SetField("_Same", true);
        await window.InvokeAsync("LinkAsync");
        Assert.That(await Places.OfAsync("traefik", record, CancellationToken.None), Is.EqualTo(_New), window.Html);
        Assert.That((await _Api.Services.GetRequiredService<IReverseProxyStore>().GetTargetsAsync(CancellationToken.None)).Single().Secret, Is.Null);
    }

    [Test]
    public async Task Window_WhenItIsAnotherServer_ShouldSayItAndAskWhichOneAgain()
    {
        var record = await DeclaredHereAsync("pbs");
        _Far.Giving["datastore.list"] = """{"datastores":[{"name":"elsewhere"}]}""";
        await using var window = await WindowAsync("PBS Paris");

        await window.InvokeAsync("LinkAsync");

        Assert.That(window.Html, Does.Contain("role=\"alert\"").And.Contain("Quel serveur est-ce").And.Not.Contain("sont le même serveur"));
        Assert.That((await Places.IsGivenAsync("pbs", record, CancellationToken.None), Kept(record).Length > 0), Is.EqualTo((false, true)));
    }

    // What the API wants armed is what the window offers: this server, or any production when only the place is one.
    [TestCase(DatacenterProtection.Production)]
    [TestCase(DatacenterProtection.Test)]
    public async Task Window_WhenNothingIsArmed_ShouldOfferTheProductionThatOpensTheWay(DatacenterProtection protection)
    {
        var record = await DeclaredHereAsync("pbs", protection: protection, armed: false);
        var isItself = protection == DatacenterProtection.Production;
        var site = (await SendAsync<DatacenterDto>(HttpMethod.Get, $"/api/datacenters/{_Datacenter}")).Data!.Name;
        await using var window = await WindowAsync("PBS Paris");

        await window.InvokeAsync("LinkAsync");

        Assert.That(() => window.Html, Does.Contain("otc-production").And.Contain($">{(isItself ? "PBS Paris" : site)}</strong>").And.Contain("Armer").And.Not.Contain("role=\"alert\"").After(5000, 20));
        if (isItself)
            await _Client.ArmPbsAsync(record);
        else
            await _Client.ArmAsync(_Datacenter);
        await window.InvokeAsync("LinkAsync");
        Assert.That(await Places.OfAsync("pbs", record, CancellationToken.None), Is.EqualTo(_New), window.Html);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Window_WhenThePasskeyIsAsked_ShouldHaveThisVeryLinkSignedThenSendItAgain(bool toConfirm)
    {
        var record = await DeclaredHereAsync("pbs");
        if (toConfirm)
            _Far.Failing["server.certificate"] = "no-right";
        await ProductionPasskeyTestSetup.SetAsync(_Api.Services, true);
        await using var window = await WindowAsync("PBS Paris");
        window.SetField("_Forget", true);

        await window.InvokeAsync("LinkAsync");
        if (toConfirm)
        {
            Assert.That(window.Html, Does.Contain("comparez vous-même").And.Contain("https://192.0.2.10:8007"));
            window.SetField("_Same", true);
            await window.InvokeAsync("LinkAsync");
        }

        Assert.That(await Places.OfAsync("pbs", record, CancellationToken.None), Is.EqualTo(_New), window.Html);
        Assert.That(Kept(record), Is.Empty);
    }

    /// <summary>Open on the unused place, this server chosen and compared: only the click is left.</summary>
    private async Task<ComponentHarness<ModuleLinkDialog>> WindowAsync(string server)
    {
        var api = new ProxmoxApiClient(_Client, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ApiBaseUrl"] = new Uri(_Client.BaseAddress!, "api").ToString() }).Build(), new ViewAsState());
        var settings = new PublicSettingsState(api);
        var module = (await api.GetLinkedModuleAsync(_Module)).Data!;
        var window = await ComponentHarness<ModuleLinkDialog>.CreateAsync(new ServiceCollection()
            .AddSingleton<IProxmoxApiClient>(api).AddSingleton<IJSRuntime>(new Passkey()).AddSingleton(settings).AddSingleton<IToastService>(new ToastService())
            .AddSingleton<IDialogService>(new DialogService()).AddSingleton(new ArmingGate()).AddSingleton(new UiState())
            .AddSingleton(new HubService(new ConfigurationBuilder().Build(), null!, api, settings, NullLogger<HubService>.Instance))
            .BuildServiceProvider(), new Dictionary<string, object> { ["Module"] = module });
        await window.InvokeAsync("OpenAsync", module.Places.Single(p => p.Unused));
        window.Call("Choose", window.Field<IReadOnlyList<ModuleFreeServerDto>>("_Servers")!.Single(s => s.Name == server));
        window.SetField("_Same", true);
        await window.RenderAsync();
        return window;
    }

    /// <summary>The browser of somebody whose passkey says yes.</summary>
    private sealed class Passkey : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            if (identifier != "passkeyHelper.get")
                return ValueTask.FromResult(default(TValue)!);
            var signed = new JsonObject { ["simule"] = true, ["id"] = _PasskeyId, ["challenge"] = JsonNode.Parse((string)args![0]!)!["challenge"]!.GetValue<string>() };
            return ValueTask.FromResult((TValue)(object)new JsonObject { ["ok"] = true, ["response"] = signed.ToJsonString() }.ToJsonString());
        }
    }
}
