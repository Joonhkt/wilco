extern alias WilcoWeb;

using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Entities.Interfaces;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using WilcoWeb::Wilco.Pages.Certificats;
using WilcoWeb::Wilco.Pages.Integrations;
using WilcoWeb::Wilco.Pages.ReverseProxy;
using WilcoWeb::Wilco.Services;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Reverse proxy and Certificates screens rendered for real: window of a proxy, window of a site (refusal, installed account),
///     Reverse proxy page after a write, import and regeneration of a certificate.
/// </summary>
[TestFixture]
public sealed class ProxyCertificateScreensTests
{
    private sealed class Screen(IProxmoxApiClient api, ToastService toasts, WilcoCertificateStore? store = null)
    {
        public IProxmoxApiClient Api { get; } = api;

        public List<ToastMessage> Toasts { get; } = Collect(toasts);

        public IServiceProvider Services { get; } = Build(api, toasts, store);

        private static List<ToastMessage> Collect(ToastService toasts)
        {
            var shown = new List<ToastMessage>();
            toasts.OnShow += shown.Add;
            return shown;
        }

        private static ServiceProvider Build(IProxmoxApiClient api, ToastService toasts, WilcoCertificateStore? store)
        {
            api.GetMyAccessAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<EffectiveAccessDto>.Fail("UNAVAILABLE", "Droits illisibles."));
            api.GetPlaceAsync(default!, default).ReturnsForAnyArgs(ApiResponse<PlaceOfferDto>.Ok(new PlaceOfferDto()));
            var access = new AccessState(api, new ViewAsState());
            var hub = new HubService(new ConfigurationBuilder().Build(), null!, api, new PublicSettingsState(api), NullLogger<HubService>.Instance);
            var gate = new ArmingGate();
            var services = new ServiceCollection()
                .AddSingleton(api).AddSingleton(access).AddSingleton(Substitute.For<IJSRuntime>()).AddSingleton<IToastService>(toasts).AddSingleton(toasts).AddSingleton<IDialogService>(new DialogService()).AddSingleton(gate)
                .AddSingleton(hub).AddSingleton(new PublicSettingsState(api)).AddSingleton(new GuestActionRunner(new DialogService(), toasts, hub, access, gate))
                .AddSingleton<AuthenticationStateProvider>(new SignedIn()).AddSingleton<NavigationManager>(new TestNavigation());
            if (store is not null)
                services.AddSingleton(store);
            return services.BuildServiceProvider();
        }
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

    private static IProxmoxApiClient SiteApi()
    {
        var api = Substitute.For<IProxmoxApiClient>();
        api.GetServicesAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<DatacenterServicesDto>>.Ok([]));
        var datacenter = new DatacenterDto { Id = "dc1", Name = "Labo", ApiUrl = "https://pve.test:8006", TokenId = "wilco@pve!t", Protection = DatacenterProtection.Test,
            Arming = new ArmingStatusDto { IsArmed = true } };
        api.GetDatacentersAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<IReadOnlyList<DatacenterDto>>.Ok([datacenter]));
        api.GetDatacenterAsync("dc1", Arg.Any<CancellationToken>()).Returns(ApiResponse<DatacenterDto>.Ok(datacenter));
        api.PreviewReverseProxySiteAsync("p1", Arg.Any<ReverseProxySiteRequest>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<ReverseProxySitePreviewDto>.Ok(new ReverseProxySitePreviewDto { PreviewId = "aperçu" }));
        return api;
    }

    private static readonly ReverseProxyDto _Proxy = new() { Id = "p1", Name = "Traefik", Address = "https://traefik.example.com" };

    private static ReverseProxyLine Line() => new("p1", "Traefik", "status.example.com", ["172.21.0.60:3001"], null, "Status", ReverseProxyTls.LetsEncrypt, false,
        new ReverseProxySiteDto { Host = "status.example.com" }) { WilcoSite = "status_example_com" };

    // ------------------------------------------------------------------ window of a proxy

    [Test]
    public async Task Kind_WhenBackToTraefik_ShouldClearHaproxyDefaults()
    {
        var screen = new Screen(Substitute.For<IProxmoxApiClient>(), new ToastService());
        await using var dialog = await ComponentHarness<ReverseProxyDialog>.CreateAsync(screen.Services);

        await dialog.InvokeAsync("ShowAsync", (object?)null);
        await dialog.InvokeAsync("KindChanged", ReverseProxyKind.HaProxy);
        var onHaproxy = (dialog.Field<string>("_Username"), dialog.Field<string>("_ConfigPath"));
        await dialog.InvokeAsync("KindChanged", ReverseProxyKind.Traefik);

        Assert.Multiple(() =>
        {
            Assert.That(onHaproxy, Is.EqualTo((ReverseProxySites.DefaultUser, ReverseProxySites.DefaultConfigPath)));
            Assert.That(dialog.Field<string>("_Username"), Is.Empty, "un compte sans mot de passe ferait refuser l'enregistrement");
            Assert.That(dialog.Field<string>("_ConfigPath"), Is.Empty);
        });
    }

    [Test]
    public async Task Kind_WhenTheAccountWasTypedByTheUser_ShouldKeepItBackOnTraefik()
    {
        var screen = new Screen(Substitute.For<IProxmoxApiClient>(), new ToastService());
        await using var dialog = await ComponentHarness<ReverseProxyDialog>.CreateAsync(screen.Services);

        await dialog.InvokeAsync("ShowAsync", (object?)null);
        dialog.SetField("_Username", "alice");
        await dialog.InvokeAsync("KindChanged", ReverseProxyKind.HaProxy);
        await dialog.InvokeAsync("KindChanged", ReverseProxyKind.Traefik);

        Assert.That(dialog.Field<string>("_Username"), Is.EqualTo("alice"));
    }

    // ------------------------------------------------------------------ window of a site

    [Test]
    public async Task Apply_WhenNotApplied_ShouldNotToastSuccess()
    {
        var api = SiteApi();
        api.GetReverseProxySiteOptionsAsync("p1", "status_example_com", Arg.Any<CancellationToken>())
            .Returns(ApiResponse<ReverseProxyEditOptionsDto>.Ok(new ReverseProxyEditOptionsDto { Writable = true, EntryPoints = ["websecure"] }));
        api.ApplyReverseProxySiteAsync("p1", Arg.Any<ReverseProxySiteApplyRequest>(), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<ReverseProxySiteResultDto>.Ok(new ReverseProxySiteResultDto { Applied = false, RolledBack = true, Message = "Traefik refuse le site : l'ancien fichier est remis." }));
        var screen = new Screen(api, new ToastService());
        await using var dialog = await ComponentHarness<ReverseProxySiteDialog>.CreateAsync(screen.Services);

        await dialog.InvokeAsync("ShowAsync", _Proxy, ReverseProxySiteChange.Remove, Line());
        await dialog.InvokeAsync("ApplyAsync");

        Assert.Multiple(() =>
        {
            Assert.That(screen.Toasts.Where(t => t.Type == ToastType.Success), Is.Empty, "le proxy a refusé : pas de toast vert « fait »");
            Assert.That(dialog.Html, Does.Contain("Traefik refuse le site"), "la fenêtre dit le refus");
        });
    }

    [Test]
    public async Task Remove_AfterAccountInstalled_ShouldPreview()
    {
        var api = SiteApi();
        api.GetReverseProxySiteOptionsAsync("p1", "status_example_com", Arg.Any<CancellationToken>())
            .Returns(ApiResponse<ReverseProxyEditOptionsDto>.Ok(new ReverseProxyEditOptionsDto { Writable = false, WhyNot = "Compte refusé.", OfferAccountInstall = true }),
                ApiResponse<ReverseProxyEditOptionsDto>.Ok(new ReverseProxyEditOptionsDto { Writable = true, EntryPoints = ["websecure"] }));
        api.ProbeReverseProxyAccountAsync("p1", Arg.Any<CancellationToken>()).Returns(ApiResponse<ReverseProxyAccountProbeDto>.Fail("NOT_READY", "Pas d'agent."));
        var screen = new Screen(api, new ToastService());
        await using var dialog = await ComponentHarness<ReverseProxySiteDialog>.CreateAsync(screen.Services);

        await dialog.InvokeAsync("ShowAsync", _Proxy, ReverseProxySiteChange.Remove, Line());
        await api.DidNotReceive().PreviewReverseProxySiteAsync("p1", Arg.Any<ReverseProxySiteRequest>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await dialog.InvokeAsync("RetryAsync");

        await api.Received(1).PreviewReverseProxySiteAsync("p1", Arg.Is<ReverseProxySiteRequest>(r => r.Change == ReverseProxySiteChange.Remove), Arg.Any<string?>(),
            Arg.Any<CancellationToken>());
        Assert.That(dialog.Html, Does.Contain("Retirer le site"));
    }

    // ------------------------------------------------------------------ Reverse proxy page

    [Test]
    public async Task Write_WhenRightsManageOnly_ShouldReadBack()
    {
        var api = Substitute.For<IProxmoxApiClient>();
        static ReverseProxyReadingDto Reading(params string[] hosts) => new()
        {
            Proxy = _Proxy, State = ReverseProxyReadState.Read, Sites = [.. hosts.Select(h => new ReverseProxySiteDto { Host = h })], Domains = [.. hosts], ReadAt = DateTimeOffset.UtcNow
        };
        api.GetReverseProxiesAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(
            ApiResponse<ReverseProxyPageDto>.Ok(new ReverseProxyPageDto { Proxies = [Reading("old.example.com")] }),
            ApiResponse<ReverseProxyPageDto>.Ok(new ReverseProxyPageDto { Proxies = [Reading("old.example.com", "added.example.com")] }));
        // The account that writes ("manage rights") does not have "manage integrations": this re-read is refused to it.
        api.ReadReverseProxyAsync("p1", Arg.Any<CancellationToken>()).Returns(ApiResponse<ReverseProxyReadingDto>.Fail("FORBIDDEN", "Accès refusé."));
        var screen = new Screen(api, new ToastService());
        await using var page = await ComponentHarness<ReverseProxyPage>.CreateAsync(screen.Services);

        await page.InvokeAsync("LoadAsync", false);
        await page.InvokeAsync("ReloadProxyAsync", "p1");

        Assert.That(page.Html, Does.Contain("added.example.com"), "le site écrit apparaît après la relecture");
    }

    [Test]
    public async Task Write_WhenThePageIsReread_ShouldKeepTheWholeReceivedPage()
    {
        var api = Substitute.For<IProxmoxApiClient>();
        var second = new ReverseProxyDto { Id = "p2", Name = "Autre", Address = "https://autre.example.com" };
        ReverseProxyReadingDto Reading(ReverseProxyDto proxy, string host) => new()
        {
            Proxy = proxy, State = ReverseProxyReadState.Read, Sites = [new ReverseProxySiteDto { Host = host }], Domains = [host], ReadAt = DateTimeOffset.UtcNow
        };
        api.GetReverseProxiesAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(
            ApiResponse<ReverseProxyPageDto>.Ok(new ReverseProxyPageDto { Proxies = [Reading(_Proxy, "one.example.com"), Reading(second, "two.example.com")] }),
            ApiResponse<ReverseProxyPageDto>.Ok(new ReverseProxyPageDto { Proxies = [Reading(_Proxy, "one.example.com"), Reading(second, "fresh.example.com")] }));
        var screen = new Screen(api, new ToastService());
        await using var page = await ComponentHarness<ReverseProxyPage>.CreateAsync(screen.Services);

        await page.InvokeAsync("LoadAsync", false);
        await page.InvokeAsync("ReloadProxyAsync", "p1");

        Assert.That(page.Html, Does.Contain("fresh.example.com"), "les lectures fraîches des autres proxys ne sont pas jetées");
    }

    // ------------------------------------------------------------------ Certificats

    private static byte[] Pfx(string password)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=wilco.example.com", key, HashAlgorithmName.SHA256);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(60));
        return certificate.Export(X509ContentType.Pkcs12, password);
    }

    private static InputFileChangeEventArgs Upload(byte[]? content)
    {
        var file = Substitute.For<IBrowserFile>();
        file.OpenReadStream(Arg.Any<long>(), Arg.Any<CancellationToken>()).Returns<Stream>(_ => content is null ? throw new IOException("Fichier trop gros.") : new MemoryStream(content));
        return new InputFileChangeEventArgs([file]);
    }

    private static string TempDirectory() => Directory.CreateTempSubdirectory("wilco-cert-").FullName;

    [Test]
    public async Task FichierTropGros_VideLEmplacement_NImportePasLAncien()
    {
        var directory = TempDirectory();
        var screen = new Screen(Substitute.For<IProxmoxApiClient>(), new ToastService(), new WilcoCertificateStore(TlsMode.Auto, () => null, directory, null));
        await using var dialog = await ComponentHarness<CertificateImportDialog>.CreateAsync(screen.Services);
        await dialog.InvokeAsync("ShowWilcoAsync");
        dialog.SetField("_Password", "secret");

        await dialog.InvokeAsync("ReadAsync", Upload(Pfx("secret")), 0);
        var first = dialog.Field<CertificateCheck>("_Check");
        await dialog.InvokeAsync("ReadAsync", Upload(null), 0);
        var tooBig = dialog.Field<CertificateCheck>("_Check");
        await dialog.InvokeAsync("Check");

        Assert.Multiple(() =>
        {
            Assert.That(first?.Valid, Is.True);
            Assert.That(tooBig?.Error, Is.EqualTo(CertificateRules.ErrorTooBig));
            Assert.That(dialog.Field<byte[]>("_PfxBytes"), Is.Null, "l'ancien fichier n'est plus gardé");
            Assert.That(dialog.Field<CertificateCheck>("_Check")?.Error, Is.EqualTo(CertificateRules.ErrorTooBig),
                "retaper le mot de passe ne valide pas l'ancien fichier : le refus « trop gros » reste affiché");
        });
    }

    [Test]
    public async Task DoubleClick_ShouldImportOnce()
    {
        var directory = TempDirectory();
        var api = Substitute.For<IProxmoxApiClient>();
        var audit = new TaskCompletionSource<ApiResponse<bool>>();
        api.AuditWilcoCertificateAsync(Arg.Any<WilcoCertificateAuditRequest>(), Arg.Any<CancellationToken>()).Returns(_ => audit.Task);
        var screen = new Screen(api, new ToastService(), new WilcoCertificateStore(TlsMode.Auto, () => null, directory, null));
        await using var dialog = await ComponentHarness<CertificateImportDialog>.CreateAsync(screen.Services);
        await dialog.InvokeAsync("ShowWilcoAsync");
        dialog.SetField("_Password", "secret");
        await dialog.InvokeAsync("ReadAsync", Upload(Pfx("secret")), 0);

        var first = dialog.Start("ImportAsync");
        var second = dialog.Start("ImportAsync");
        audit.SetResult(ApiResponse<bool>.Ok(true));
        await Task.WhenAll(first, second);

        await api.Received(1).AuditWilcoCertificateAsync(Arg.Any<WilcoCertificateAuditRequest>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task ImportWilco_WhenTheAuditIsNotWritten_ShouldKeepTheCurrentCertificate()
    {
        var directory = TempDirectory();
        var api = Substitute.For<IProxmoxApiClient>();
        api.AuditWilcoCertificateAsync(Arg.Any<WilcoCertificateAuditRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<bool>.Fail("X", "injoignable"));
        var screen = new Screen(api, new ToastService(), new WilcoCertificateStore(TlsMode.Auto, () => null, directory, null));
        await using var dialog = await ComponentHarness<CertificateImportDialog>.CreateAsync(screen.Services);
        await dialog.InvokeAsync("ShowWilcoAsync");
        dialog.SetField("_Password", "secret");
        await dialog.InvokeAsync("ReadAsync", Upload(Pfx("secret")), 0);

        await dialog.InvokeAsync("ImportAsync");

        await api.Received(1).AuditWilcoCertificateAsync(Arg.Any<WilcoCertificateAuditRequest>(), Arg.Any<CancellationToken>());
        Assert.That(Directory.EnumerateFiles(directory), Is.Empty, "sans trace, rien n'est remplacé");
    }

    [Test]
    public async Task CertificateImport_WhenTheWindowCloses_ShouldForgetTheFileAndItsPassword()
    {
        var screen = new Screen(Substitute.For<IProxmoxApiClient>(), new ToastService(), new WilcoCertificateStore(TlsMode.Auto, () => null, TempDirectory(), null));
        await using var dialog = await ComponentHarness<CertificateImportDialog>.CreateAsync(screen.Services);
        await dialog.InvokeAsync("ShowWilcoAsync");
        dialog.SetField("_Password", "secret");
        await dialog.InvokeAsync("ReadAsync", Upload(Pfx("secret")), 0);
        Assert.That(dialog.Field<byte[]>("_PfxBytes"), Is.Not.Null, "montage du test");

        await dialog.InvokeOnAsync(dialog.Field<object>("_Dialog")!, "HandleCloseAsync");

        Assert.Multiple(() =>
        {
            Assert.That(dialog.Field<byte[]>("_PfxBytes"), Is.Null);
            Assert.That(dialog.Field<string>("_Password"), Is.Null);
        });
    }


    [Test]
    public async Task Regeneration_WhenVolumeReadOnly_ShouldShowRefusal()
    {
        var directory = TempDirectory();
        var api = Substitute.For<IProxmoxApiClient>();
        api.AuditWilcoCertificateAsync(Arg.Any<WilcoCertificateAuditRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<bool>.Ok(true));
        var current = TlsCertificateProvider.Create(["wilco.example.com"], DateTimeOffset.UtcNow);
        var store = new WilcoCertificateStore(TlsMode.Auto, () => current, directory, null, _ => throw new IOException("Read-only file system"));
        var screen = new Screen(api, new ToastService(), store);
        await using var page = await ComponentHarness<CertificatesPage>.CreateAsync(screen.Services);

        await page.InvokeAsync("RegenerateAsync");

        Assert.Multiple(() =>
        {
            Assert.That(screen.Toasts.Where(t => t.Type == ToastType.Success), Is.Empty);
            Assert.That(screen.Toasts.Where(t => t.Type == ToastType.Error), Is.Not.Empty, "refus clair, pas d'exception");
            Assert.That(store.Current, Is.SameAs(current), "le certificat servi reste le même");
        });
        await api.Received(1).AuditWilcoCertificateAsync(Arg.Is<WilcoCertificateAuditRequest>(r => !r.Success && r.Regenerated), Arg.Any<CancellationToken>());
    }

    // ------------------------------------------------------------------ balisage

    private static string Source(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), "Wilco.Web", .. path])).ReplaceLineEndings("\n");

    [Test]
    public void Intitule_NommeLeNoeudApresLeDatacenter()
    {
        var acme = Source("Pages", "Certificats", "AcmeActivateDialog.razor");
        var import = Source("Pages", "Certificats", "CertificateImportDialog.razor");

        Assert.Multiple(() =>
        {
            Assert.That(acme, Does.Contain("T(\"{0} · nœud {1}\", datacenter.Name, _Node!)"));
            Assert.That(import, Does.Contain("T(\"{0} · nœud {1}\", _Datacenter!.Name, node)"));
            Assert.That(acme + import, Does.Not.Contain("T(\"{0} · nœud {1}\", _Node!, datacenter.Name)").And.Not.Contain("T(\"{0} · nœud {1}\", node, _Datacenter!.Name)"));
        });
    }

    [Test]
    public void TexteDeDroit_SuitLeRoleReel()
    {
        var import = Source("Pages", "Certificats", "CertificateImportDialog.razor");
        var english = File.ReadAllText(Path.Combine(RepositoryRoot(), "Entities", "Resources", "Ui", "en", "certificats.json"));

        Assert.Multiple(() =>
        {
            Assert.That(import, Does.Not.Contain("admin infra"), "DevOps et tout profil avec la fonction Certificats ont ce droit");
            Assert.That(import, Does.Contain("Réservé à la fonction Certificats"));
            foreach (var text in System.Text.RegularExpressions.Regex.Matches(import, "T\\(\"([^\"]*Réservé à la fonction Certificats[^\"]*)\"").Select(m => m.Groups[1].Value))
                Assert.That(english, Does.Contain("\"" + text + "\":"), "traduit en anglais : " + text);
        });
    }
}
