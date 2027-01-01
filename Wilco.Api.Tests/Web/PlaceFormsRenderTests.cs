extern alias WilcoWeb;

using System.Security.Claims;
using Entities.Interfaces;
using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using WilcoWeb::Wilco.Pages.Docker;
using WilcoWeb::Wilco.Pages.Infrastructure;
using WilcoWeb::Wilco.Pages.Integrations;
using WilcoWeb::Wilco.Services;
using WilcoWeb::Wilco.Shared.Components.Dialog;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     The forms of a PBS, a Docker host and an HAProxy that a module keeps, rendered for real (HtmlRenderer): the fingerprint is compared before anything is
///     saved, the line of the key comes after, a removal says first what stays in the module.
/// </summary>
[TestFixture]
[SetCulture("fr-FR")]
[SetUICulture("fr-FR")]
public sealed class PlaceFormsRenderTests
{
    private const string Print = "SHA256:hostkeyhostkeyhostkey";
    private const string Certificate = "AB:AB:AB:AB:AB:AB:AB:AB:AB:AB:AB:AB:AB:AB:AB:AB:AB:AB:AB:AB:AB:AB:AB:AB:AB:AB:AB:AB:AB:AB:AB:AB";
    private const string Line = "restrict ssh-ed25519 AAAA wilco-module";

    private static readonly PlaceModuleDto _One = new("m1", "Module 1");
    private static readonly PlaceModuleDto _Two = new("m2", "Module 2");
    private static readonly PlaceKeyDto _Key = new() { Lines = [new PlaceLineDto("wilco", Line)] };

    private IProxmoxApiClient _Api = null!;
    private DialogService _Dialogs = null!;
    private ConfirmDialogRequest? _Asked;

    [SetUp]
    public void SetUp()
    {
        _Api = MigrationDialogsRenderTests.Api();
        _Dialogs = new DialogService();
        _Asked = null;
        _Dialogs.OnConfirmRequested += request =>
        {
            _Asked = request;
            _Dialogs.SetConfirmResult(true);
        };
        _Api.GetPbsServersAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<DatacenterDto>>.Ok([]));
        _Api.GetDatacentersAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<DatacenterDto>>.Ok([]));
        _Api.EnsureDockerKeyAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<DockerOverviewDto>.Ok(new DockerOverviewDto { PublicKey = "ssh-ed25519 CORE" }));
        _Api.ProbeDockerAgentAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<DockerAgentProbeDto>.Ok(new DockerAgentProbeDto { Reason = "no agent" }));
        Offers(new PlaceOfferDto());
        Shows(new PlacePrintDto { HostKey = Print });
        Keys(_Key);
    }

    // --- Removal ---

    [Test]
    public async Task PbsRemoval_WhenItsModuleForgetsIt_ShouldSayWhatEndsBeforeTheConfirmation()
    {
        Offers(Served(new PlaceServedDto { Module = _One, IsAdded = true }));
        _Api.DeletePbsServerAsync("pbs1", Arg.Any<CancellationToken>()).Returns(ApiResponse<bool>.Ok(true));
        await using var page = await RenderAsync<Infrastructure>();

        await page.InvokeAsync("DeleteAsync", Pbs());

        Assert.That(await NoticeAsync(), Does.Contain("oublie ce serveur et efface son jeton.").And.Contain("Supprimez aussi le jeton dans Proxmox Backup Server."));
        await _Api.Received(1).DeletePbsServerAsync("pbs1", Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task PbsRemoval_WhenItStaysInTheModule_ShouldSayItBeforeTheConfirmation()
    {
        Offers(Served(new PlaceServedDto { Module = _One, Stays = "Le module le garde." }));
        _Api.DeletePbsServerAsync("pbs1", Arg.Any<CancellationToken>()).Returns(ApiResponse<bool>.Ok(true));
        await using var page = await RenderAsync<Infrastructure>();

        await page.InvokeAsync("DeleteAsync", Pbs());

        Assert.That(await NoticeAsync(), Does.Contain("Le module le garde.").And.Not.Contain("efface son jeton"));
    }

    [TestCase(false, null)]
    [TestCase(true, null)]
    [TestCase(true, "Le module le garde.")]
    public async Task DockerRemoval_WhoeverKeepsTheHost_ShouldSayWhatIsLeftBeforeTheConfirmation(bool given, string? stays)
    {
        if (given)
            Offers(Served(new PlaceServedDto { Module = _One, IsAdded = stays is null, Stays = stays, HasKey = true }));
        _Api.ForgetDockerHostAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(ApiResponse<DockerHostDto>.Ok(Host()));
        await using var page = await RenderAsync<DockerHostPage>(new Dictionary<string, object> { ["DatacenterId"] = "dc1", ["VmId"] = 101 });
        page.SetField("_Host", Host());

        await page.InvokeAsync("ForgetAsync");

        var said = _Asked!.Message;
        Assert.That(said, !given ? Does.Contain("Sa clé reste dans authorized_keys") : stays is null ? Does.Contain("efface sa clé") : Does.EndWith("ne lit plus Docker sur cette VM."));
        if (!given)
            Assert.That(_Asked.Notice, Is.Null);
        else
            Assert.That(await NoticeAsync(), stays is null
                ? Does.Contain("Retirez aussi cette ligne sur <strong>vm-a</strong>, dans <code>~wilco/.ssh/authorized_keys</code>").And.Contain(Line)
                : Does.Contain(stays).And.Not.Contain(Line));
        await _Api.Received(1).ForgetDockerHostAsync("dc1", 101, Arg.Any<CancellationToken>());
    }

    [TestCase(null)]
    [TestCase("Le module le garde.")]
    public async Task ProxyRemoval_WhenAModuleKeepsIt_ShouldSayWhatIsLeftOnTheFirstClick(string? stays)
    {
        Offers(Served(new PlaceServedDto { Module = _One, IsAdded = stays is null, Stays = stays, HasKey = true }));
        await using var window = await RenderAsync<ReverseProxyDialog>();
        await window.InvokeAsync("ShowAsync", Proxy());

        await window.InvokeAsync("DeleteAsync");

        Assert.That(window.Html, stays is null
            ? Does.Contain("Retirez aussi cette ligne sur <strong>192.0.2.7</strong>").And.Contain(Line)
            : Does.Contain(stays).And.Not.Contain(Line));
        await _Api.DidNotReceiveWithAnyArgs().DeleteReverseProxyAsync(default!, default);
    }

    // --- PBS ---

    [Test]
    public async Task Pbs_WhenAModuleKeepsNewServers_ShouldCompareItsCertificateBeforeTheEnd()
    {
        Offers(new PlaceOfferDto { Modules = [_One, _Two], MustChoose = true });
        Shows(new PlacePrintDto { Certificate = Certificate, Issuer = "Some Authority", NotAfter = new DateTimeOffset(2030, 5, 6, 12, 0, 0, TimeSpan.Zero) });
        _Api.CreatePbsServerAsync(Arg.Any<DatacenterUpsertRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<DatacenterDto>.Ok(Pbs()));
        await using var window = await PbsFormAsync(null);
        Assert.That(window.Html, Does.Contain("Module").And.Not.Contain("URL de secours"), "its module knows one address");
        (string, object)[] typed = [("_Name", "PBS"), ("_ApiUrl", "https://pbs.example:8007"), ("_TokenId", "wilco@pbs!wilco"), ("_TokenSecret", "11111111-2222-3333-4444-555555555555")];
        foreach (var (field, value) in typed)
            window.SetField(field, value);

        await window.InvokeAsync("NextAsync");
        await window.InvokeAsync("NextAsync");
        Assert.That(window.Html, Does.Contain(Messages.Module_Place_Choose), "a secret never goes to one that nobody chose");
        await _Api.DidNotReceiveWithAnyArgs().ProbePlaceAsync(default!, default!, default);

        window.Field<PlaceSession>("_Place")!.Choose("m2");
        await window.InvokeAsync("NextAsync");
        Assert.That(window.Html, Does.Contain("présente un certificat interne").And.Contain(Certificate).And.Contain("Some Authority").And.Contain("06/05/2030")
            .And.Contain("openssl s_client -connect localhost:8007 -servername pbs.example").And.Contain("C'est la bonne"));

        await window.InvokeAsync("AgreedAsync", window.Field<PlaceSession>("_Place")!.Print);
        Assert.That(window.Html, Does.Contain("Protection").And.Contain("Enregistrer"));
        await window.InvokeAsync("SaveAsync");

        await _Api.Received(1).CreatePbsServerAsync(Arg.Is<DatacenterUpsertRequest>(r => r.Module == "m2" && r.TlsFingerprint == Certificate && r.VerifyTls), Arg.Any<CancellationToken>());
        await _Api.DidNotReceiveWithAnyArgs().TestPbsConnectionAsync(default!, default);
    }

    [Test]
    public async Task Pbs_WhenItsCertificateIsRecognised_ShouldAskNothing()
    {
        Offers(new PlaceOfferDto { Modules = [_One] });
        Shows(new PlacePrintDto { Certificate = Certificate, Trusted = true });
        await using var window = await PbsFormAsync(null);
        (string, object)[] typed = [("_Name", "PBS"), ("_ApiUrl", "https://pbs.example:8007"), ("_TokenId", "wilco@pbs!wilco"), ("_TokenSecret", "11111111-2222-3333-4444-555555555555"), ("_Step", 1)];
        foreach (var (field, value) in typed)
            window.SetField(field, value);

        await window.InvokeAsync("NextAsync");

        Assert.That(window.Field<int>("_Step"), Is.EqualTo(3));
        var request = (DatacenterUpsertRequest)window.Call("Request")!;
        Assert.That((request.VerifyTls, request.TlsFingerprint), Is.EqualTo((true, (string?)null)));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Pbs_WhenItsAddressChanges_ShouldCompareAgainBeforeTheSave(bool moved)
    {
        Offers(Served(new PlaceServedDto { Module = _One, IsAdded = true }));
        Shows(new PlacePrintDto { Certificate = Certificate });
        _Api.UpdatePbsServerAsync("pbs1", Arg.Any<DatacenterUpsertRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<DatacenterDto>.Ok(Pbs()));
        await using var window = await PbsFormAsync(Pbs());
        window.SetField("_Name", "Another name");
        if (moved)
            window.SetField("_ApiUrl", "https://pbs2.example:8007");

        await window.InvokeAsync("SaveAsync");

        await _Api.Received(moved ? 0 : 1).UpdatePbsServerAsync("pbs1", Arg.Any<DatacenterUpsertRequest>(), Arg.Any<CancellationToken>());
        if (moved)
            Assert.That(window.Html, Does.Contain(Certificate).And.Contain("C'est la bonne"));
    }

    // --- Docker ---

    [Test]
    public async Task Docker_WhenAModuleKeepsNewHosts_ShouldCompareTheFingerprintThenGiveTheCommand()
    {
        Offers(new PlaceOfferDto { Modules = [_One] });
        SavesHost(ApiResponse<DockerHostDto>.Ok(Host() with { State = DockerHostState.Failed, Error = "refused" }));
        await using var window = await DockerFormAsync(null);
        Assert.That(window.Html, Does.Not.Contain("Déposer la clé").And.Not.Contain("ssh-ed25519 CORE"), "the key of the core is not for this host");

        await window.InvokeAsync("SaveKeptAsync");
        Assert.That(window.Html, Does.Contain("<strong>vm-a</strong> présente cette empreinte").And.Contain(Print).And.Contain("ssh-keygen -lf"));
        await _Api.Received(1).ProbePlaceAsync(new PlaceForm(PlaceFormKind.Docker, "dc1", 101), Arg.Is<PlaceProbeRequest>(r => r.Address == "192.0.2.10:22"), Arg.Any<CancellationToken>());
        await _Api.DidNotReceiveWithAnyArgs().SaveDockerHostAsync(default!, default, default!, default);

        Offers(Served(new PlaceServedDto { Module = _One, IsAdded = true, HasKey = true, Trouble = "refused" }));
        Keys(_Key with { Command = "sudo install the access" });
        await window.InvokeAsync("AgreedAsync", window.Field<PlaceSession>("_Place")!.Print);

        await _Api.Received(1).SaveDockerHostAsync("dc1", 101, Arg.Is<DockerHostRequest>(r => r.HostKey == Print && r.HostKeyConfirmed), Arg.Any<CancellationToken>());
        Assert.That(window.Html, Does.Contain("À coller sur <strong>vm-a</strong>, en root").And.Contain("sudo install the access").And.Contain("En attente de la clé.")
            .And.Contain("Revérifier").And.Not.Contain("refused"));
    }

    [Test]
    public async Task Docker_WhenTheSaveIsRefused_ShouldComeBackToTheFields()
    {
        Offers(new PlaceOfferDto { Modules = [_One] });
        SavesHost(ApiResponse<DockerHostDto>.Fail(ApiErrorCodes.ValidationError, "bad folder"));
        await using var window = await DockerFormAsync(null);
        await window.InvokeAsync("SaveKeptAsync");

        await window.InvokeAsync("AgreedAsync", window.Field<PlaceSession>("_Place")!.Print);

        Assert.That(window.Html, Does.Contain("bad folder").And.Contain("Dossier des piles"));
    }

    [Test]
    public async Task Docker_WhenProductionIsNotArmed_ShouldOfferToArmItThenSendAgain()
    {
        Offers(new PlaceOfferDto { Modules = [_One] });
        _Api.GetDatacentersAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<DatacenterDto>>.Ok([Pbs() with { Id = "prod", Name = "Main site" }]));
        SavesHost(ApiResponse<DockerHostDto>.Fail(ApiErrorCodes.DatacenterLocked, "locked"), ApiResponse<DockerHostDto>.Ok(Host()));
        await using var window = await DockerFormAsync(null);
        await window.InvokeAsync("SaveKeptAsync");

        await window.InvokeAsync("AgreedAsync", window.Field<PlaceSession>("_Place")!.Print);

        Assert.That(_Asked!.Target!.Datacenter.Name, Is.EqualTo("Main site"));
        await _Api.ReceivedWithAnyArgs(2).SaveDockerHostAsync(default!, default, default!, default);
        Assert.That(window.Html, Does.Not.Contain("locked"));
    }

    // Nothing was read of Docker: a number of stacks would be invented.
    [Test]
    public async Task Docker_WhenItsConnectionIsKeptByAModule_ShouldNotInventWhatItRead()
    {
        Offers(Served(new PlaceServedDto { Module = _One, Stays = "kept" }));
        _Api.TryDockerHostAsync("dc1", 101, Arg.Any<DockerHostRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<DockerTryDto>.Ok(new DockerTryDto { HostKey = Print }));
        await using var window = await DockerFormAsync(Host());

        await window.InvokeAsync("TryAsync");

        Assert.That(window.Html, Does.Contain("Connexion réussie").And.Contain("Le module « Module 1 » garde cette connexion").And.Not.Contain("0 pile").And.Not.Contain("Docker  ·")
            .And.Not.Contain("Déposer la clé"));
    }

    [Test]
    public async Task Key_WhenANewOneIsMade_ShouldServeOnlyOnceItsLineIsThereThenShowTheOldOne()
    {
        Offers(Served(new PlaceServedDto { Module = _One, IsAdded = true, HasKey = true }));
        await using var window = await DockerFormAsync(Host());
        Assert.That(window.Html, Does.Contain("La clé marche.").And.Contain("Nouvelle clé"));
        var place = window.Field<PlaceSession>("_Place")!;

        Keys(_Key with { Next = [new PlaceLineDto("wilco", "ssh-ed25519 NEXT")] });
        await window.InvokeOnAsync(place, "NewKeyAsync");
        await window.RenderAsync();
        Assert.That(window.Html, Does.Contain("L'ancienne clé marche encore.").And.Contain("ssh-ed25519 NEXT").And.Contain("Utiliser la nouvelle"));

        Keys(new PlaceKeyDto { Lines = [new PlaceLineDto("wilco", "ssh-ed25519 NEXT")], Removable = _Key.Lines });
        await window.InvokeOnAsync(place, "UseKeyAsync");
        await window.RenderAsync();
        Assert.That(window.Html, Does.Contain("La nouvelle clé marche.").And.Contain("Retirez l'ancienne ligne sur <strong>vm-a</strong>").And.Contain(Line).And.Contain("Terminer"));
    }

    [Test]
    public async Task Key_WhenItIsStillRefused_ShouldSayForWhom()
    {
        Offers(Served(new PlaceServedDto { Module = _One, IsAdded = true, HasKey = true }));
        await using var window = await DockerFormAsync(Host());
        Keys(_Key with { Works = false, Refusal = "no line" });

        await window.InvokeOnAsync(window.Field<PlaceSession>("_Place")!, "CheckAgainAsync");
        await window.RenderAsync();

        Assert.That(window.Html, Does.Contain("Refusée pour <strong>wilco</strong> : no line").And.Contain("À coller sur"));
    }

    [Test]
    public async Task Key_WhenTheOldOneWasRefused_ShouldNotSayItStillWorks()
    {
        Offers(Served(new PlaceServedDto { Module = _One, IsAdded = true, HasKey = true, Trouble = "no line" }));
        await using var window = await DockerFormAsync(Host());

        Keys(_Key with { Next = [new PlaceLineDto("wilco", "ssh-ed25519 NEXT")] });
        await window.InvokeOnAsync(window.Field<PlaceSession>("_Place")!, "NewKeyAsync");
        await window.RenderAsync();

        Assert.That(window.Html, Does.Contain("ssh-ed25519 NEXT").And.Not.Contain("L'ancienne clé marche encore."));
    }

    // The window was opened on another host meanwhile.
    [Test]
    public async Task Look_WhenTheWindowIsClosedMeanwhile_ShouldDropTheAnswer()
    {
        Offers(new PlaceOfferDto { Modules = [_One] });
        var answer = new TaskCompletionSource<ApiResponse<PlacePrintDto>>();
        _Api.ProbePlaceAsync(Arg.Any<PlaceForm>(), Arg.Any<PlaceProbeRequest>(), Arg.Any<CancellationToken>()).Returns(answer.Task);
        await using var window = await DockerFormAsync(null);

        var asked = window.Start("SaveKeptAsync");
        await window.InvokeAsync("Closed");
        answer.SetResult(ApiResponse<PlacePrintDto>.Ok(new PlacePrintDto { HostKey = Print }));
        await asked;

        Assert.That(window.Field<PlaceSession>("_Place")!.Step, Is.EqualTo(PlaceStep.Form));
        Assert.That(window.Html, Does.Not.Contain(Print));
    }

    // --- HAProxy ---

    [Test]
    public async Task Proxy_WhenAModuleKeepsNewOnes_ShouldCompareTheFingerprintThenGiveTheLine()
    {
        Offers(new PlaceOfferDto { Modules = [_One] });
        _Api.SaveReverseProxyAsync(null, Arg.Any<ReverseProxyRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<ReverseProxyDto>.Ok(Proxy()));
        await using var window = await RenderAsync<ReverseProxyDialog>();
        await window.InvokeAsync("ShowAsync", (object?)null);
        await window.InvokeAsync("KindChanged", ReverseProxyKind.HaProxy);
        window.SetField("_Name", "Edge");
        window.SetField("_Address", "192.0.2.7");

        await window.InvokeAsync("SaveAsync");
        Assert.That(window.Html, Does.Contain("<strong>192.0.2.7</strong> présente cette empreinte").And.Contain(Print));
        await _Api.DidNotReceiveWithAnyArgs().SaveReverseProxyAsync(default, default!, default);

        Offers(Served(new PlaceServedDto { Module = _One, IsAdded = true, HasKey = true }));
        await window.InvokeAsync("AgreedAsync", window.Field<PlaceSession>("_Place")!.Print);

        await _Api.Received(1).SaveReverseProxyAsync(null, Arg.Is<ReverseProxyRequest>(r => r.HostKey == Print && r.HostKeyConfirmed), Arg.Any<CancellationToken>());
        Assert.That(window.Html, Does.Contain("À coller sur <strong>192.0.2.7</strong>, dans <code>~wilco/.ssh/authorized_keys</code>").And.Contain(Line));
        await _Api.DidNotReceiveWithAnyArgs().ReadReverseProxyAsync(default!, default);
    }

    [Test]
    public async Task Proxy_WhenNoModuleKeepsThem_ShouldSaveAsBefore()
    {
        _Api.SaveReverseProxyAsync("p1", Arg.Any<ReverseProxyRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<ReverseProxyDto>.Ok(Proxy()));
        _Api.ReadReverseProxyAsync("p1", Arg.Any<CancellationToken>()).Returns(ApiResponse<ReverseProxyReadingDto>.Fail("X", "silent"));
        await using var window = await RenderAsync<ReverseProxyDialog>();
        await window.InvokeAsync("ShowAsync", Proxy());

        await window.InvokeAsync("SaveAsync");

        await _Api.Received(1).SaveReverseProxyAsync("p1", Arg.Is<ReverseProxyRequest>(r => r.HostKey == null && r.Module == null), Arg.Any<CancellationToken>());
        await _Api.Received(1).ReadReverseProxyAsync("p1", Arg.Any<CancellationToken>());
    }

    // --- Pieces ---

    private void Offers(PlaceOfferDto offer) =>
        _Api.GetPlaceAsync(Arg.Any<PlaceForm>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<PlaceOfferDto>.Ok(offer));

    private void Shows(PlacePrintDto print) =>
        _Api.ProbePlaceAsync(Arg.Any<PlaceForm>(), Arg.Any<PlaceProbeRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<PlacePrintDto>.Ok(print));

    private void Keys(PlaceKeyDto key) =>
        _Api.AskPlaceKeyAsync(Arg.Any<PlaceForm>(), Arg.Any<PlaceKeyRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<PlaceKeyDto>.Ok(key));

    private void SavesHost(ApiResponse<DockerHostDto> first, params ApiResponse<DockerHostDto>[] next) =>
        _Api.SaveDockerHostAsync("dc1", 101, Arg.Any<DockerHostRequest>(), Arg.Any<CancellationToken>()).Returns(first, next);

    private static PlaceOfferDto Served(PlaceServedDto served) => new() { Served = served };

    private static DatacenterDto Pbs() => new()
    {
        Id = "pbs1", Name = "PBS", Kind = EndpointKind.Pbs, ApiUrl = "https://pbs.example:8007", TokenId = "wilco@pbs!wilco", VerifyTls = true, TlsFingerprint = "12:12:12:12:12:12:12:12:12:12:12:12:12:12:12:12:12:12:12:12:12:12:12:12:12:12:12:12:12:12:12:12",
        Protection = DatacenterProtection.Production
    };

    private static DockerHostDto Host() => new()
    {
        DatacenterId = "dc1", DatacenterName = "dc1", VmId = 101, VmName = "vm-a", Address = "192.0.2.10", User = "wilco", StacksDir = "/opt/stacks",
        State = DockerHostState.Connected, Access = DockerAccessLevel.ReadWrite, HostKey = Print
    };

    private static ReverseProxyDto Proxy() => new()
    {
        Id = "p1", Name = "Edge", Kind = ReverseProxyKind.HaProxy, Address = "192.0.2.7", Username = "wilco", ConfigPath = "/etc/haproxy/haproxy.cfg", HostKey = Print
    };

    private async Task<ComponentHarness<DatacenterFormDialog>> PbsFormAsync(DatacenterDto? existing)
    {
        var window = await RenderAsync<DatacenterFormDialog>(new Dictionary<string, object> { ["Kind"] = EndpointKind.Pbs });
        await window.InvokeAsync("OpenAsync", existing, null, false);
        return window;
    }

    private async Task<ComponentHarness<DockerConnectDialog>> DockerFormAsync(DockerHostDto? existing)
    {
        var window = await RenderAsync<DockerConnectDialog>(new Dictionary<string, object> { ["PublicKey"] = "" });
        await window.InvokeAsync("OpenAsync", existing, "dc1", "dc1", DatacenterProtection.Test, 101, "vm-a", "192.0.2.10", "/opt/stacks", null, null);
        return window;
    }

    /// <summary>The box of the confirmation that was asked for.</summary>
    private async Task<string> NoticeAsync()
    {
        Assert.That(_Asked?.Notice, Is.Not.Null);
        await using var window = await RenderAsync<ConfirmDialog>(new Dictionary<string, object> { ["Request"] = _Asked! });
        return window.Html;
    }

    private Task<ComponentHarness<T>> RenderAsync<T>(Dictionary<string, object>? parameters = null) where T : class, IComponent
    {
        var access = new AccessState(_Api, new ViewAsState());
        var gate = new ArmingGate();
        var settings = new PublicSettingsState(_Api);
        var toasts = new ToastService();
        var hub = new HubService(new ConfigurationBuilder().Build(), null!, _Api, settings, NullLogger<HubService>.Instance);
        var runner = new GuestActionRunner(_Dialogs, toasts, hub, access, gate);
        return ComponentHarness<T>.CreateAsync(new ServiceCollection().AddLogging().AddAuthorizationCore().AddCascadingAuthenticationState()
            .AddSingleton<AuthenticationStateProvider>(new SignedIn()).AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
            .AddSingleton(_Api).AddSingleton(access).AddSingleton(Substitute.For<IJSRuntime>()).AddSingleton<IToastService>(toasts).AddSingleton(gate)
            .AddSingleton(hub).AddSingleton(settings).AddSingleton<IDialogService>(_Dialogs).AddSingleton(runner).AddSingleton(new DockerActionRunner(runner, _Api, toasts, _Dialogs))
            .AddSingleton(new DockerReturnState()).AddSingleton(new ContextMenuService()).AddSingleton<NavigationManager>(new Navigation()).AddSingleton<UiState>()
            .AddSingleton<ViewAsState>().AddSingleton<RouteResolver>().BuildServiceProvider(), parameters);
    }

    private sealed class Navigation : NavigationManager
    {
        public Navigation() => Initialize("http://localhost/", "http://localhost/");

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
        }
    }

    private sealed class SignedIn : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "admin")], "test"))));
    }
}
