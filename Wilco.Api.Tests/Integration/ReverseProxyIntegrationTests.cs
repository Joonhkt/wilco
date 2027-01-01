using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Wilco.FakePve;
using static Entities.Localization.Text;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Reverse proxy page, end to end against the fake services: Traefik read through its API (open: flagged), HAProxy read over played SSH
///     (Wilco key, read-only account, host key retained), HAProxy that refuses the key (unreadable, web ports seen). Password
///     encrypted, never returned; read-only.
/// </summary>
[TestFixture]
public sealed class ReverseProxyIntegrationTests
{
    private const string ServicesUrl = "http://fake-services.test";

    private WebApplication _Services = null!;
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUpAsync()
    {
        _Services = FakeServicesApp.Build(new FakeServicesOptions { SmtpPort = -1 }, configure: builder => builder.WebHost.UseTestServer());
        await _Services.StartAsync();
        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:DemoReverseProxy:ShellUrl"] = ServicesUrl + "/haproxy" })
        {
            FakeServices = () => _Services.GetTestServer()
        };
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        using var key = await _Client.PostAsync("/api/node-ssh/key", null);
        Assert.That(key.IsSuccessStatusCode, Is.True, await key.Content.ReadAsStringAsync());
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDownAsync()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
        await _Services.DisposeAsync();
    }

    [Test]
    public async Task Traefik_WhenItsApiIsOpen_ShouldShowItsSitesAndSayTheApiIsOpenWithoutEverReturningThePassword()
    {
        var saved = await SendAsync<ReverseProxyDto>(HttpMethod.Post, "/api/reverse-proxies", new ReverseProxyRequest
        {
            Name = "Traefik test", Kind = ReverseProxyKind.Traefik, Address = ServicesUrl + "/traefik", Username = "admin", Secret = "mot-de-passe-traefik", Note = "public"
        });
        var read = await SendAsync<ReverseProxyReadingDto>(HttpMethod.Post, $"/api/reverse-proxies/{saved.Id}/read", null);
        using var raw = await _Client.GetAsync("/api/reverse-proxies");
        var body = await raw.Content.ReadAsStringAsync();
        using var config = await _Client.GetAsync("/api/reverse-proxies/config");
        var configBody = await config.Content.ReadAsStringAsync();
        using var moved = await _Client.PutAsJsonAsync($"/api/reverse-proxies/{saved.Id}",
            new ReverseProxyRequest { Name = "Traefik test", Kind = ReverseProxyKind.Traefik, Address = "http://ailleurs.example:8080", Username = "admin" });
        using var deleted = await _Client.DeleteAsync($"/api/reverse-proxies/{saved.Id}");

        var terrakube = read.Sites.Single(s => s.Host == "terrakube.example.com");
        Assert.Multiple(() =>
        {
            Assert.That(saved.HasSecret, Is.True);
            Assert.That(read.State, Is.EqualTo(ReverseProxyReadState.Read), read.Error);
            Assert.That(read.ApiOpen, Is.True, "l'API répond sans compte : à signaler");
            Assert.That(read.LetsEncrypt, Is.True);
            Assert.That(read.Sites.Select(s => s.Host),
                Is.EqualTo(new[] { "forgejo.example.com", "nextcloud.example.com", "terrakube.example.com", "uptime.example.net" }));
            Assert.That(read.Sites[0].Targets, Is.EqualTo(new[] { "172.21.0.54:3000" }));
            Assert.That(terrakube is { Application: "Terrakube", Others: ["api", "dex", "registry"] }, Is.True, string.Join(", ", terrakube.Others));
            Assert.That(read.Domains, Is.EqualTo(new[] { "*.example.com", "*.example.net" }));
            Assert.That(body, Does.Not.Contain("mot-de-passe-traefik"), "le mot de passe ne sort jamais de l'API");
            Assert.That(configBody, Does.Not.Contain("mot-de-passe-traefik"));
            Assert.That(moved.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "nouvelle adresse sans le mot de passe");
            Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task HaProxy_WhenTheReadOnlyAccountHasTheKey_ShouldReadHaproxyCfgOverSshAndPinTheHostKey()
    {
        var saved = await SendAsync<ReverseProxyDto>(HttpMethod.Post, "/api/reverse-proxies", new ReverseProxyRequest
        {
            Name = "HAProxy test", Kind = ReverseProxyKind.HaProxy, Address = "haproxy.demo.local", Username = FakeReverseProxies.HaProxyUser,
            ConfigPath = FakeReverseProxies.HaProxyConfigPath
        });
        var read = await SendAsync<ReverseProxyReadingDto>(HttpMethod.Post, $"/api/reverse-proxies/{saved.Id}/read", null);
        var pinned = (await SendAsync<IReadOnlyList<ReverseProxyDto>>(HttpMethod.Get, "/api/reverse-proxies/config", null)).Single(p => p.Id == saved.Id);
        var page = await SendAsync<ReverseProxyPageDto>(HttpMethod.Get, "/api/reverse-proxies", null);
        await _Client.DeleteAsync($"/api/reverse-proxies/{saved.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(read.State, Is.EqualTo(ReverseProxyReadState.Read), read.Error);
            Assert.That(read.Sites.Select(s => s.Host),
                Is.EqualTo(new[] { "docs.example.com", "grafana.example.com", "pbs.example.com", "semaphore.example.com", "vault.example.com" }));
            Assert.That(read.Sites.Single(s => s.Host == "pbs.example.com").Targets, Is.EqualTo(new[] { "10.0.100.20:8007" }));
            Assert.That(read.Sites[0] is { Application: "Bookstack", Others: ["wiki"] }, Is.True);
            Assert.That(read.Domains, Is.EqualTo(new[] { "*.example.com" }));
            Assert.That(pinned.HostKey, Is.EqualTo(FakeReverseProxies.HaProxyHostKey), "clé d'hôte retenue à la première lecture");
            Assert.That(page.PublicKey, Does.StartWith("ecdsa-sha2-nistp256 "), "clé publique de wilco, à poser sur le compte");
            Assert.That(page.Proxies.Single(p => p.Proxy.Id == saved.Id).State, Is.EqualTo(ReverseProxyReadState.Read), "lecture gardée pour la page");
        });
    }

    [Test]
    public async Task HaProxy_WhenTheKeyIsRefused_ShouldSayUnreadableAndShowTheOpenWebPorts()
    {
        var saved = await SendAsync<ReverseProxyDto>(HttpMethod.Post, "/api/reverse-proxies", new ReverseProxyRequest
        {
            Name = "HAProxy recette", Kind = ReverseProxyKind.HaProxy, Address = "haproxy-recette.demo.local", Username = "wilco-ro",
            ConfigPath = "/etc/haproxy/haproxy.cfg"
        });
        var read = await SendAsync<ReverseProxyReadingDto>(HttpMethod.Post, $"/api/reverse-proxies/{saved.Id}/read", null);
        var wrongFile = await SendAsync<ReverseProxyDto>(HttpMethod.Put, $"/api/reverse-proxies/{saved.Id}", new ReverseProxyRequest
        {
            Name = "HAProxy recette", Kind = ReverseProxyKind.HaProxy, Address = "haproxy.demo.local", Username = "wilco-ro", ConfigPath = "/etc/haproxy/autre.cfg"
        });
        var denied = await SendAsync<ReverseProxyReadingDto>(HttpMethod.Post, $"/api/reverse-proxies/{wrongFile.Id}/read", null);
        await _Client.DeleteAsync($"/api/reverse-proxies/{saved.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(read.State, Is.EqualTo(ReverseProxyReadState.NoAccess));
            Assert.That(read.Error, Does.Contain("wilco-ro"));
            Assert.That(read.OpenPorts, Is.EqualTo(new[] { 80, 443 }));
            Assert.That(read.Sites, Is.Empty);
            Assert.That(denied.State, Is.EqualTo(ReverseProxyReadState.NoAccess), "fichier illisible par le compte");
            Assert.That(denied.Error, Does.Contain("/etc/haproxy/autre.cfg"));
        });
    }

    [Test]
    public async Task Save_WhenTheRequestIsInvalid_ShouldRefuseIt()
    {
        using var response = await _Client.PostAsJsonAsync("/api/reverse-proxies",
            new ReverseProxyRequest { Name = "HAProxy", Kind = ReverseProxyKind.HaProxy, Address = "172.21.0.201", Username = "wilco-ro", ConfigPath = "/etc/x; id" },
            ApiFactory.Json);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task Sites_WhenAddedThenRemovedOnTraefik_ShouldWriteOnlyWilcosFileArmedAndRefuseAHandWrittenSite()
    {
        var proxy = await SendAsync<ReverseProxyDto>(HttpMethod.Post, "/api/reverse-proxies", new ReverseProxyRequest
        {
            Name = "Traefik écrit", Kind = ReverseProxyKind.Traefik, Address = ServicesUrl + "/traefik"
        });
        var sites = $"/api/reverse-proxies/{proxy.Id}/sites";
        var options = await SendAsync<ReverseProxyEditOptionsDto>(HttpMethod.Get, sites + "/options", null);
        var add = new ReverseProxySiteRequest
        {
            Change = ReverseProxySiteChange.Add, Hosts = ["status.example.com"], Target = "172.21.0.60:3001", EntryPoint = "websecure",
            Tls = ReverseProxySiteTls.Resolver, CertResolver = "letsencrypt", Middlewares = ["secure-headers@file"]
        };
        var preview = await SendAsync<ReverseProxySitePreviewDto>(HttpMethod.Post, sites + "/preview", add);
        // Preview made before status.example.com is served (another tab, MCP): applied afterwards, it would make two routers for one name.
        var twin = await SendAsync<ReverseProxySitePreviewDto>(HttpMethod.Post, sites + "/preview", add with { Hosts = ["status-twin.example.com", "status.example.com"] });
        using var unarmed = await _Client.PostAsJsonAsync(sites + "/apply", new ReverseProxySiteApplyRequest { PreviewId = preview.PreviewId }, ApiFactory.Json);
        var production = (await ApiFactory.CreateDatacenterAsync(_Client)).Id;
        await _Client.ArmAsync(production);
        var applied = await SendAsync<ReverseProxySiteResultDto>(HttpMethod.Post, sites + "/apply", new ReverseProxySiteApplyRequest { PreviewId = preview.PreviewId });
        using var twinApplied = await _Client.PostAsJsonAsync(sites + "/apply", new ReverseProxySiteApplyRequest { PreviewId = twin.PreviewId }, ApiFactory.Json);
        var read = await SendAsync<ReverseProxyReadingDto>(HttpMethod.Post, $"/api/reverse-proxies/{proxy.Id}/read", null);
        using var hand = await _Client.PostAsJsonAsync(sites + "/preview",
            new ReverseProxySiteRequest { Change = ReverseProxySiteChange.Remove, Site = "forgejo" }, ApiFactory.Json);
        var remove = await SendAsync<ReverseProxySitePreviewDto>(HttpMethod.Post, sites + "/preview",
            new ReverseProxySiteRequest { Change = ReverseProxySiteChange.Remove, Site = "status_example_com" });
        var removed = await SendAsync<ReverseProxySiteResultDto>(HttpMethod.Post, sites + "/apply", new ReverseProxySiteApplyRequest { PreviewId = remove.PreviewId });
        await SendAsync<bool>(HttpMethod.Delete, $"/api/reverse-proxies/{proxy.Id}", null);
        using var disarmed = await _Client.DeleteAsync(ArmingHttp.DatacenterArming(production));

        Assert.Multiple(() =>
        {
            Assert.That(options is { Writable: true, EntryPoints: ["websecure", ..], Resolvers: ["letsencrypt"] }, Is.True, options.WhyNot);
            Assert.That(preview.Files is [{ NewFile: true, File: "/etc/traefik/dynamic/wilco-site-status_example_com.yml" }], Is.True, preview.Files[0].File);
            Assert.That(preview.Files[0].Lines.All(l => l.Kind == DiffKind.Added), Is.True);
            Assert.That(unarmed.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "geste armé");
            Assert.That(applied.Applied, Is.True, applied.Message);
            Assert.That(twinApplied.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "nom servi depuis l'aperçu : refusé à l'application");
            Assert.That(ReverseProxyView.Rows(read).Any(r => r.Host == "status-twin.example.com"), Is.False, "rien d'écrit");
            Assert.That(read.Sites.Single(s => s.Host == "status.example.com").WilcoSite, Is.EqualTo("status_example_com"));
            Assert.That(read.Sites.Single(s => s.Host == "forgejo.example.com").WilcoSite, Is.Null);
            Assert.That(hand.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "site écrit à la main : jamais touché");
            Assert.That(remove.Files[0].RemovedFile, Is.True);
            Assert.That(removed.Applied, Is.True, removed.Message);
        });
    }

    /// <summary>Armed when asked, disarmed while it waited for another write on the same proxy: the site is not written.</summary>
    [Test]
    public async Task Sites_WhenDisarmedDuringTheWaitForAnotherWrite_ShouldWriteNothing()
    {
        var proxy = await SendAsync<ReverseProxyDto>(HttpMethod.Post, "/api/reverse-proxies", new ReverseProxyRequest
        {
            Name = "Traefik busy", Kind = ReverseProxyKind.Traefik, Address = ServicesUrl + "/traefik"
        });
        var sites = $"/api/reverse-proxies/{proxy.Id}/sites";
        const string key = "/api/settings/interface.reverse-proxy.attente-ecriture";
        using var set = await _Client.PutAsJsonAsync(key, new SettingUpdateRequest { Value = "5" }, ApiFactory.Json);
        var production = (await ApiFactory.CreateDatacenterAsync(_Client)).Id;
        await _Client.ArmAsync(production);
        async Task<HttpResponseMessage> ApplyAsync(ReverseProxySiteRequest request)
        {
            var preview = await SendAsync<ReverseProxySitePreviewDto>(HttpMethod.Post, sites + "/preview", request);
            return await _Client.PostAsJsonAsync(sites + "/apply", new ReverseProxySiteApplyRequest { PreviewId = preview.PreviewId }, ApiFactory.Json);
        }

        static ReverseProxySiteRequest Add(string host) => new()
        {
            Change = ReverseProxySiteChange.Add, Hosts = [host], Target = "172.21.0.63:80", EntryPoint = "websecure", Tls = ReverseProxySiteTls.ProxyCertificate
        };
        var remove = new ReverseProxySiteRequest { Change = ReverseProxySiteChange.Remove, Site = "busy-app_example_com" };
        using var added = await ApplyAsync(Add("busy-app.example.com"));
        HttpResponseMessage waited;
        try
        {
            // Traefik goes on serving it: this write lasts as long as the setting, and holds the proxy.
            FakeReverseProxies.FrozenSite = remove.Site;
            var holding = ApplyAsync(remove);
            await Task.Delay(1000);
            var waiting = ApplyAsync(Add("late-app.example.com"));
            await Task.Delay(1500);
            Assert.That((holding.IsCompleted, waiting.IsCompleted), Is.EqualTo((false, false)));
            using var disarmed = await _Client.DeleteAsync(ArmingHttp.DatacenterArming(production));
            (await holding).Dispose();
            waited = await waiting;
        }
        finally
        {
            FakeReverseProxies.FrozenSite = null;
        }

        var read = await SendAsync<ReverseProxyReadingDto>(HttpMethod.Post, $"/api/reverse-proxies/{proxy.Id}/read", null);
        await _Client.ArmAsync(production);
        using var removed = await ApplyAsync(remove);
        using var reset = await _Client.DeleteAsync(key);
        await SendAsync<bool>(HttpMethod.Delete, $"/api/reverse-proxies/{proxy.Id}", null);
        using var disarmedAgain = await _Client.DeleteAsync(ArmingHttp.DatacenterArming(production));

        using (waited)
            Assert.Multiple(() =>
            {
                Assert.That(added.IsSuccessStatusCode && removed.IsSuccessStatusCode, Is.True);
                Assert.That(waited.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That(read.Sites.Any(s => s.Host == "late-app.example.com"), Is.False);
            });
    }

    /// <summary>Removed file but Traefik still serves the site (directory not watched): the file is put back, and the message says why.</summary>
    [Test]
    public async Task Sites_WhenTraefikStillServesARemovedSite_ShouldPutTheFileBackAndSaySo()
    {
        var proxy = await SendAsync<ReverseProxyDto>(HttpMethod.Post, "/api/reverse-proxies", new ReverseProxyRequest
        {
            Name = "Traefik figé", Kind = ReverseProxyKind.Traefik, Address = ServicesUrl + "/traefik"
        });
        var sites = $"/api/reverse-proxies/{proxy.Id}/sites";
        const string key = "/api/settings/interface.reverse-proxy.attente-ecriture";
        using var set = await _Client.PutAsJsonAsync(key, new SettingUpdateRequest { Value = "5" }, ApiFactory.Json);
        var production = (await ApiFactory.CreateDatacenterAsync(_Client)).Id;
        await _Client.ArmAsync(production);
        async Task<ReverseProxySiteResultDto> ApplyAsync(ReverseProxySiteRequest request) => await SendAsync<ReverseProxySiteResultDto>(HttpMethod.Post, sites + "/apply",
            new ReverseProxySiteApplyRequest { PreviewId = (await SendAsync<ReverseProxySitePreviewDto>(HttpMethod.Post, sites + "/preview", request)).PreviewId });
        await ApplyAsync(new ReverseProxySiteRequest
        {
            Change = ReverseProxySiteChange.Add, Hosts = ["frozen-app.example.com"], Target = "172.21.0.62:80", EntryPoint = "websecure", Tls = ReverseProxySiteTls.ProxyCertificate
        });
        var remove = new ReverseProxySiteRequest { Change = ReverseProxySiteChange.Remove, Site = "frozen-app_example_com" };
        FakeReverseProxies.FrozenSite = "frozen-app_example_com";
        ReverseProxySiteResultDto kept;
        try
        {
            kept = await ApplyAsync(remove);
        }
        finally
        {
            FakeReverseProxies.FrozenSite = null;
        }

        var removed = await ApplyAsync(remove);
        using var reset = await _Client.DeleteAsync(key);
        await SendAsync<bool>(HttpMethod.Delete, $"/api/reverse-proxies/{proxy.Id}", null);
        using var disarmed = await _Client.DeleteAsync(ArmingHttp.DatacenterArming(production));

        Assert.Multiple(() =>
        {
            Assert.That(kept is { Applied: false, RolledBack: true }, Is.True, kept.Message);
            Assert.That(kept.Message, Does.Contain("routeur encore servi après 5 s"));
            Assert.That(removed.Applied, Is.True, removed.Message);
        });
    }

    /// <summary>
    ///     HAProxy connected by an earlier version (script without <c>status</c>), or stopped: the page still reads its sites; a change is refused
    ///     from the preview, before anything is touched, with what to do. Stopped, the dialog stays open to a removal of the write access.
    /// </summary>
    [TestCase("haproxy-ancien.demo.local", false, "refaites « Connecter »")]
    [TestCase("haproxy-arret.demo.local", true, "HAProxy est arrêté sur le proxy")]
    public async Task Haproxy_WhenItsScriptIsOldOrItIsStopped_ShouldStillBeReadAndSayWhatToDoBeforeAWrite(string address, bool writable, string message)
    {
        var proxy = await SendAsync<ReverseProxyDto>(HttpMethod.Post, "/api/reverse-proxies", new ReverseProxyRequest
        {
            Name = address, Kind = ReverseProxyKind.HaProxy, Address = address, Username = FakeReverseProxies.HaProxyUser, ConfigPath = FakeReverseProxies.HaProxyConfigPath
        });
        var read = await SendAsync<ReverseProxyReadingDto>(HttpMethod.Post, $"/api/reverse-proxies/{proxy.Id}/read", null);
        var sites = $"/api/reverse-proxies/{proxy.Id}/sites";
        var options = await SendAsync<ReverseProxyEditOptionsDto>(HttpMethod.Get, sites + "/options", null);
        using var preview = await _Client.PostAsJsonAsync(sites + "/preview", new ReverseProxySiteRequest
        {
            Change = ReverseProxySiteChange.Add, Hosts = ["ancien-app.example.com"], Target = "10.0.100.70:80", EntryPoint = "https_in", Tls = ReverseProxySiteTls.ProxyCertificate
        }, ApiFactory.Json);
        var body = await preview.Content.ReadFromJsonAsync<ApiResponse<ReverseProxySitePreviewDto>>(ApiFactory.Json);
        await SendAsync<bool>(HttpMethod.Delete, $"/api/reverse-proxies/{proxy.Id}", null);

        Assert.Multiple(() =>
        {
            Assert.That((read.State, read.Sites.Count > 0), Is.EqualTo((ReverseProxyReadState.Read, true)), "la lecture continue");
            Assert.That((options.Writable, options.OfferAccountInstall), Is.EqualTo((writable, !writable)), options.WhyNot);
            if (!writable)
                Assert.That(options.WhyNot, Does.Contain(message));
            Assert.That(preview.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body?.Error?.Message, Does.Contain(message));
        });
    }

    [Test]
    public async Task Sites_WhenTheProxyRefusesTheWriteAccount_ShouldSaySoInsteadOfAnInternalError()
    {
        var proxy = await SendAsync<ReverseProxyDto>(HttpMethod.Post, "/api/reverse-proxies", new ReverseProxyRequest
        {
            Name = "Traefik fermé", Kind = ReverseProxyKind.Traefik, Address = ServicesUrl + "/traefik"
        });
        var sites = $"/api/reverse-proxies/{proxy.Id}/sites";
        const string key = "/api/settings/interface.reverse-proxy.compte-ecriture";
        using var set = await _Client.PutAsJsonAsync(key, new SettingUpdateRequest { Value = "inconnu-rp" }, ApiFactory.Json);
        using var options = await _Client.GetAsync(sites + "/options");
        using var preview = await _Client.PostAsJsonAsync(sites + "/preview", new ReverseProxySiteRequest
        {
            Change = ReverseProxySiteChange.Add, Hosts = ["ferme.example.com"], Target = "172.21.0.60:3001", EntryPoint = "websecure",
            Tls = ReverseProxySiteTls.None
        }, ApiFactory.Json);
        var optionsBody = await options.Content.ReadFromJsonAsync<ApiResponse<ReverseProxyEditOptionsDto>>(ApiFactory.Json);
        var previewBody = await preview.Content.ReadFromJsonAsync<ApiResponse<ReverseProxySitePreviewDto>>(ApiFactory.Json);
        using var reset = await _Client.DeleteAsync(key);
        await SendAsync<bool>(HttpMethod.Delete, $"/api/reverse-proxies/{proxy.Id}", null);

        Assert.Multiple(() =>
        {
            Assert.That(set.IsSuccessStatusCode, Is.True);
            Assert.That(optionsBody?.Data?.WhyNot, Does.Contain("inconnu-rp"), "la fenêtre dit pourquoi, pas « erreur interne »");
            Assert.That(optionsBody?.Data?.WhyNot, Does.Contain("authorized_keys").And.Contain("Préparer le serveur du proxy"), "le message dit quoi faire");
            Assert.That(preview.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(previewBody?.Error?.Message, Does.Contain("inconnu-rp"));
        });
    }

    [Test]
    public async Task Batch_WhenOneSiteIsRefusedByTraefik_ShouldKeepTheOthersAndPutTheRefusedOneBack()
    {
        var proxy = await SendAsync<ReverseProxyDto>(HttpMethod.Post, "/api/reverse-proxies", new ReverseProxyRequest
        {
            Name = "Traefik groupé", Kind = ReverseProxyKind.Traefik, Address = ServicesUrl + "/traefik"
        });
        var sites = $"/api/reverse-proxies/{proxy.Id}/sites";
        var production = (await ApiFactory.CreateDatacenterAsync(_Client)).Id;
        await _Client.ArmAsync(production);
        foreach (var host in new[] { "ok-batch.example.com", "broken-batch.example.com" })
        {
            var add = await SendAsync<ReverseProxySitePreviewDto>(HttpMethod.Post, sites + "/preview", new ReverseProxySiteRequest
            {
                Change = ReverseProxySiteChange.Add, Hosts = [host], Target = "172.21.0.61:80", EntryPoint = "websecure", Tls = ReverseProxySiteTls.ProxyCertificate
            });
            await SendAsync<ReverseProxySiteResultDto>(HttpMethod.Post, sites + "/apply", new ReverseProxySiteApplyRequest { PreviewId = add.PreviewId });
        }

        string[] keys = ["ok-batch_example_com", "broken-batch_example_com"];
        var retarget = await SendAsync<ReverseProxySitePreviewDto>(HttpMethod.Post, sites + "/batch-preview",
            new ReverseProxySiteBatchRequest { Change = ReverseProxySiteChange.Edit, Sites = keys, Target = "203.0.113.5:8080" });
        var partial = await SendAsync<ReverseProxySiteResultDto>(HttpMethod.Post, sites + "/apply", new ReverseProxySiteApplyRequest { PreviewId = retarget.PreviewId });
        var read = await SendAsync<ReverseProxyReadingDto>(HttpMethod.Post, $"/api/reverse-proxies/{proxy.Id}/read", null);
        var rows = ReverseProxyView.Rows(read);
        var remove = await SendAsync<ReverseProxySitePreviewDto>(HttpMethod.Post, sites + "/batch-preview",
            new ReverseProxySiteBatchRequest { Change = ReverseProxySiteChange.Remove, Sites = keys });
        var removed = await SendAsync<ReverseProxySiteResultDto>(HttpMethod.Post, sites + "/apply", new ReverseProxySiteApplyRequest { PreviewId = remove.PreviewId });
        await SendAsync<bool>(HttpMethod.Delete, $"/api/reverse-proxies/{proxy.Id}", null);
        // Disarmed: the other tests of the class start without arming (the "not armed" refusal depends on it).
        using var disarmed = await _Client.DeleteAsync(ArmingHttp.DatacenterArming(production));

        Assert.Multiple(() =>
        {
            Assert.That(retarget.Files, Has.Count.EqualTo(2), "un fichier par site");
            Assert.That(partial is { Applied: false, RolledBack: true }, Is.True, partial.Message);
            Assert.That(partial.Details, Has.Count.EqualTo(2));
            Assert.That(rows.Single(r => r.Host == "ok-batch.example.com").Target, Is.EqualTo("203.0.113.5:8080"), "pris : gardé");
            Assert.That(rows.Single(r => r.Host == "broken-batch.example.com").Target, Is.EqualTo("172.21.0.61:80"), "refusé : remis tel quel");
            Assert.That(removed.Applied, Is.True, removed.Message);
        });
    }

    [Test]
    public async Task Apply_WhenTwoChangesOfTheSameHaproxyArriveAtOnce_ShouldApplyOneAndRefuseTheOther()
    {
        var proxy = await SendAsync<ReverseProxyDto>(HttpMethod.Post, "/api/reverse-proxies", new ReverseProxyRequest
        {
            Name = "HAProxy à deux", Kind = ReverseProxyKind.HaProxy, Address = "haproxy.demo.local", Username = FakeReverseProxies.HaProxyUser,
            ConfigPath = FakeReverseProxies.HaProxyConfigPath
        });
        var sites = $"/api/reverse-proxies/{proxy.Id}/sites";
        var production = (await ApiFactory.CreateDatacenterAsync(_Client)).Id;
        await _Client.ArmAsync(production);
        var previews = new List<ReverseProxySitePreviewDto>();
        foreach (var host in new[] { "one-at-once.example.com", "two-at-once.example.com" })
        {
            previews.Add(await SendAsync<ReverseProxySitePreviewDto>(HttpMethod.Post, sites + "/preview", new ReverseProxySiteRequest
            {
                Change = ReverseProxySiteChange.Add, Hosts = [host], Target = "10.0.100.70:80", EntryPoint = "https_in", Tls = ReverseProxySiteTls.ProxyCertificate
            }));
        }

        // Two windows (two people) apply their preview of the same haproxy.cfg at the same time: one goes through, the other has to be redone.
        var answers = await Task.WhenAll(previews.Select(p => _Client.PostAsJsonAsync(sites + "/apply", new ReverseProxySiteApplyRequest { PreviewId = p.PreviewId }, ApiFactory.Json)));
        var read = await SendAsync<ReverseProxyReadingDto>(HttpMethod.Post, $"/api/reverse-proxies/{proxy.Id}/read", null);
        var written = ReverseProxyView.Rows(read).Select(r => r.WilcoSite).OfType<string>().Distinct().ToList();
        if (written.Count > 0)
        {
            var remove = await SendAsync<ReverseProxySitePreviewDto>(HttpMethod.Post, sites + "/batch-preview",
                new ReverseProxySiteBatchRequest { Change = ReverseProxySiteChange.Remove, Sites = written });
            await SendAsync<ReverseProxySiteResultDto>(HttpMethod.Post, sites + "/apply", new ReverseProxySiteApplyRequest { PreviewId = remove.PreviewId });
        }

        await SendAsync<bool>(HttpMethod.Delete, $"/api/reverse-proxies/{proxy.Id}", null);
        using var disarmed = await _Client.DeleteAsync(ArmingHttp.DatacenterArming(production));
        var codes = answers.Select(a => a.StatusCode).Order().ToList();
        foreach (var answer in answers)
            answer.Dispose();

        Assert.Multiple(() =>
        {
            Assert.That(codes, Is.EqualTo(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }));
            Assert.That(written, Has.Count.EqualTo(1), "le changement appliqué est celui qui est dans le fichier");
        });
    }

    [Test]
    public async Task Guards_WhenWilcosAddressComesFromTheRequestOrAPreviewOfAnotherTool_ShouldAskTheTypedNameOrRefuse()
    {
        var proxy = await SendAsync<ReverseProxyDto>(HttpMethod.Post, "/api/reverse-proxies", new ReverseProxyRequest
        {
            Name = "Traefik gardé", Kind = ReverseProxyKind.Traefik, Address = ServicesUrl + "/traefik"
        });
        var sites = $"/api/reverse-proxies/{proxy.Id}/sites";
        var production = (await ApiFactory.CreateDatacenterAsync(_Client)).Id;
        await _Client.ArmAsync(production);
        var edit = new ReverseProxySiteRequest
        {
            Change = ReverseProxySiteChange.Add, Hosts = ["self-guard.example.com"], Target = "172.21.0.62:80", EntryPoint = "websecure", Tls = ReverseProxySiteTls.ProxyCertificate
        };
        var add = await SendAsync<ReverseProxySitePreviewDto>(HttpMethod.Post, sites + "/preview", edit);
        await SendAsync<ReverseProxySiteResultDto>(HttpMethod.Post, sites + "/apply", new ReverseProxySiteApplyRequest { PreviewId = add.PreviewId });
        using var disarmed = await _Client.DeleteAsync(ArmingHttp.DatacenterArming(production));

        // wilco opened under this name (Host header of the request, without pageHost or configured public address): the name has to be typed.
        using var request = new HttpRequestMessage(HttpMethod.Post, sites + "/preview")
        {
            Content = JsonContent.Create(edit with { Change = ReverseProxySiteChange.Edit, Site = "self-guard_example_com", Target = "172.21.0.63:80" }, options: ApiFactory.Json)
        };
        request.Headers.Host = "self-guard.example.com";
        using var answer = await _Client.SendAsync(request);
        var own = (await answer.Content.ReadFromJsonAsync<ApiResponse<ReverseProxySitePreviewDto>>(ApiFactory.Json))?.Data;

        // MCP: the "remove" preview returned by remove_proxy_site, applied by add_proxy_site (without a typed name), is refused.
        using var created = await _Client.PostAsJsonAsync("/api/me/tokens", new ApiTokenCreateRequest { Name = "proxy-mcp", Scope = ApiTokenScopes.WriteAll }, ApiFactory.Json);
        var token = (await created.Content.ReadFromJsonAsync<ApiResponse<ApiTokenCreatedDto>>(ApiFactory.Json))!.Data!.Token;
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(_Client.BaseAddress!, "/mcp"), TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token }
        }, _Factory.CreateClient(), NullLoggerFactory.Instance, ownsHttpClient: true));
        var removal = await mcp.CallToolAsync("remove_proxy_site",
            new Dictionary<string, object?> { ["id"] = proxy.Id, ["site"] = "self-guard_example_com", ["confirmName"] = "self-guard.example.com" });
        var previewId = Regex.Match(string.Concat(removal.Content.OfType<TextContentBlock>().Select(c => c.Text)), "previewId=([0-9a-f]+)").Groups[1].Value;
        var crossed = await mcp.CallToolAsync("add_proxy_site", new Dictionary<string, object?>
        {
            ["id"] = proxy.Id, ["hosts"] = new[] { "other-guard.example.com" }, ["target"] = "172.21.0.62:80", ["entryPoint"] = "websecure", ["tls"] = "None",
            ["previewId"] = previewId
        });
        var read = await SendAsync<ReverseProxyReadingDto>(HttpMethod.Post, $"/api/reverse-proxies/{proxy.Id}/read", null);

        // Name changed by "Edit" (the first name is no longer that of the key): remove_proxy_site accepts the displayed name.
        await _Client.ArmAsync(production);
        var rename = await SendAsync<ReverseProxySitePreviewDto>(HttpMethod.Post, sites + "/preview",
            edit with { Change = ReverseProxySiteChange.Edit, Site = "self-guard_example_com", Hosts = ["renamed-guard.example.com"] });
        await SendAsync<ReverseProxySiteResultDto>(HttpMethod.Post, sites + "/apply", new ReverseProxySiteApplyRequest { PreviewId = rename.PreviewId });
        var removeArgs = new Dictionary<string, object?> { ["id"] = proxy.Id, ["site"] = "self-guard_example_com", ["confirmName"] = "renamed-guard.example.com" };
        var removePreview = await mcp.CallToolAsync("remove_proxy_site", removeArgs);
        removeArgs["previewId"] = Regex.Match(string.Concat(removePreview.Content.OfType<TextContentBlock>().Select(c => c.Text)), "previewId=([0-9a-f]+)").Groups[1].Value;
        var removed = string.Concat((await mcp.CallToolAsync("remove_proxy_site", removeArgs)).Content.OfType<TextContentBlock>().Select(c => c.Text));
        var remove = await SendAsync<ReverseProxySitePreviewDto>(HttpMethod.Post, sites + "/preview",
            new ReverseProxySiteRequest { Change = ReverseProxySiteChange.Remove, Site = "self-guard_example_com" });
        await SendAsync<ReverseProxySiteResultDto>(HttpMethod.Post, sites + "/apply", new ReverseProxySiteApplyRequest { PreviewId = remove.PreviewId });
        await SendAsync<bool>(HttpMethod.Delete, $"/api/reverse-proxies/{proxy.Id}", null);
        using var disarmedAgain = await _Client.DeleteAsync(ArmingHttp.DatacenterArming(production));

        Assert.Multiple(() =>
        {
            Assert.That(own?.ConfirmName, Is.EqualTo("self-guard.example.com"), "adresse de la requête : nom à taper");
            Assert.That(previewId, Is.Not.Empty);
            Assert.That(crossed.IsError, Is.True, "aperçu d'un autre outil : refusé");
            Assert.That(ReverseProxyView.Rows(read).Any(r => r.Host == "self-guard.example.com"), Is.True, "rien n'est retiré");
            Assert.That(removed, Does.StartWith("Rien n'est fait : ce geste demande l'armement"), "nom affiché accepté (la suite est l'accord d'armement de la clé)");
        });
    }

    /// <summary>
    ///     "Install the write account" through the guest agent: refused outside a VM, then the command read is run
    ///     as is in the VM (current key, account and group, sudo rules of the help), SSH trial successful; sudo missing: refusal stated.
    /// </summary>
    [Test]
    public async Task WriteAccount_WhenTheProxyIsAManagedVm_ShouldInstallItArmedAuditedAndRefuseOtherwise()
    {
        // Separate host: a single datacenter (a VM address is only carried there once) and the node SSH key played (guest-run).
        await using var factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Wilco:DemoReverseProxy:ShellUrl"] = ServicesUrl + "/haproxy", ["Wilco:SimulatedNodeShell"] = "true"
        }) { FakeServices = () => _Services.GetTestServer() };
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        await WriteAccountCasesAsync(factory, client);
    }

    private static async Task WriteAccountCasesAsync(ApiFactory factory, HttpClient client)
    {
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Production);
        await client.PostAsync("/api/node-ssh/key", null);
        foreach (var pveNode in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            await client.PostAsync($"/api/node-ssh/test/{dc.Id}/{pveNode}", null);
        await factory.Services.GetRequiredService<Wilco.Api.Services.INetworkService>().RefreshAllAsync(CancellationToken.None);
        await factory.Services.GetRequiredService<Wilco.Api.Services.IGuestServicesService>().RefreshAllAsync(onlyNew: false, CancellationToken.None);
        var elsewhere = await SendAsync<ReverseProxyDto>(client, HttpMethod.Post, "/api/reverse-proxies", new ReverseProxyRequest
        {
            Name = "HAProxy ailleurs", Kind = ReverseProxyKind.HaProxy, Address = "198.51.100.77", Username = FakeReverseProxies.HaProxyUser, ConfigPath = FakeReverseProxies.HaProxyConfigPath
        });
        var noVm = await SendAsync<ReverseProxyAccountProbeDto>(client, HttpMethod.Get, $"/api/reverse-proxies/{elsewhere.Id}/write-account", null);
        var guests = (await factory.Services.GetRequiredService<Wilco.Api.Services.IGuestServicesService>().GetAllAsync(CancellationToken.None))
            .SelectMany(d => d.Guests.Select(g => (d.DatacenterId, g))).Where(x => x.g.Address.Length > 0).ToList();
        // The fake Proxmox blocks guest-exec on VMs no. % 9 = 4 (launch refused, code 125): excluded from the "ready" VMs.
        var unique = guests.GroupBy(x => x.g.Address).Where(g => g.Count() == 1).Select(g => g.Single()).Where(x => x.g.VmId % 9 != 4).ToList();
        ReverseProxyDto? proxy = null;
        ReverseProxyAccountProbeDto? ready = null;
        var second = (Proxy: (ReverseProxyDto?)null, Probe: (ReverseProxyAccountProbeDto?)null);
        foreach (var (_, guest) in unique.Take(30))
        {
            var candidate = await SendAsync<ReverseProxyDto>(client, HttpMethod.Post, "/api/reverse-proxies", new ReverseProxyRequest
            {
                Name = $"HAProxy {guest.VmId}", Kind = ReverseProxyKind.HaProxy, Address = guest.Address, Username = FakeReverseProxies.HaProxyUser, ConfigPath = FakeReverseProxies.HaProxyConfigPath
            });
            var probe = await SendAsync<ReverseProxyAccountProbeDto>(client, HttpMethod.Get, $"/api/reverse-proxies/{candidate.Id}/write-account", null);
            if (probe.Ready && proxy is null)
                (proxy, ready) = (candidate, probe);
            else if (probe.Ready && second.Proxy is null)
                second = (candidate, probe);
            else
                await SendAsync<bool>(client, HttpMethod.Delete, $"/api/reverse-proxies/{candidate.Id}", null);
            if (second.Proxy is not null)
                break;
        }

        Assert.That(second.Proxy, Is.Not.Null, "deux VM prêtes dans le faux Proxmox");
        var url = $"/api/reverse-proxies/{proxy!.Id}/write-account";
        // Refusal before launch, on the ready VM modified then restored: agent off, Windows, stopped.
        var node = (await factory.Services.GetRequiredService<Wilco.Api.Services.IInventoryService>()
            .FindFreshGuestAsync(ready!.DatacenterId!, ready.VmId, CancellationToken.None)).Guest.Node;
        var fake = factory.FakePveState.Guest(node, "qemu", ready.VmId);
        async Task<ReverseProxyAccountProbeDto> RefusedAsync(Action change, Action undo, string? at = null)
        {
            change();
            try
            {
                return await SendAsync<ReverseProxyAccountProbeDto>(client, HttpMethod.Get, at ?? url, null);
            }
            finally
            {
                undo();
            }
        }

        var agent = fake.Config["agent"];
        var silent = await RefusedAsync(() => fake.Config["agent"] = "0", () => fake.Config["agent"] = agent);
        var hadOs = fake.Config.TryGetValue("ostype", out var os);
        var windows = await RefusedAsync(() => fake.Config["ostype"] = "win11", () =>
        {
            if (hadOs)
                fake.Config["ostype"] = os!;
            else
                fake.Config.Remove("ostype");
        });
        var status = fake.Status;
        // The inventory is read again on both sides: it knows the VM stopped, then started, whatever the time the steps take.
        var inventory = factory.Services.GetRequiredService<Wilco.Api.Services.IInventoryService>();
        void SetStatus(string value)
        {
            fake.Status = value;
            inventory.Invalidate(ready.DatacenterId!);
        }

        var stopped = await RefusedAsync(() => SetStatus("stopped"), () => SetStatus(status));
        string? Refusal(ReverseProxyAgentRefusal refusal) => ReverseProxyAgentRules.Reason(refusal, proxy.Name, ready.VmName, "wilco");
        await client.ArmAsync(ready.DatacenterId!);
        using var changed = await client.PostAsJsonAsync(url, Run(ready, ready.Command + " ; id"), ApiFactory.Json);
        var runsBefore = factory.FakePveState.ProxyAccountRuns.Count;
        var installed = await SendAsync<ReverseProxyAccountResultDto>(client, HttpMethod.Post, url, Run(ready));
        var script = ReverseProxyAgentRules.JoinParts(factory.FakePveState.ProxyAccountRuns.Skip(runsBefore).Where(r => r.VmId == ready.VmId).Select(r => r.Script));
        var connect = await ConnectCasesAsync(factory, client, proxy, ready, (change, undo, at) => RefusedAsync(change, undo, at), () => fake.Config["agent"] = "0",
            () => fake.Config["agent"] = agent);
        factory.FakePveState.NoSudoVms[second.Probe!.VmId] = true;
        if (second.Probe.DatacenterId != ready.DatacenterId)
            await client.ArmAsync(second.Probe.DatacenterId!);
        var noSudo = await SendAsync<ReverseProxyAccountResultDto>(client, HttpMethod.Post, $"/api/reverse-proxies/{second.Proxy!.Id}/write-account",
            Run(second.Probe));
        // Address carried by two VMs (the second takes the address of the first through cloud-init): "ambiguous address", nothing started, the VMs
        // seen are named, the command to paste remains.
        var refresh = factory.Services.GetRequiredService<Wilco.Api.Services.IGuestServicesService>();
        var other = factory.FakePveState.Guest((await factory.Services.GetRequiredService<Wilco.Api.Services.IInventoryService>()
            .FindFreshGuestAsync(second.Probe.DatacenterId!, second.Probe.VmId, CancellationToken.None)).Guest.Node, "qemu", second.Probe.VmId);
        var hadIp = other.Config.TryGetValue("ipconfig0", out var ip);
        other.Config["ipconfig0"] = $"ip={ReverseProxySites.Host(proxy.Address)}/24";
        await factory.Services.GetRequiredService<Wilco.Api.Services.INetworkService>().RefreshAllAsync(CancellationToken.None);
        await refresh.RefreshAllAsync(onlyNew: false, CancellationToken.None);
        var ambiguous = await SendAsync<ReverseProxyAccountProbeDto>(client, HttpMethod.Get, $"/api/reverse-proxies/{proxy.Id}/read-account", null);
        if (hadIp)
            other.Config["ipconfig0"] = ip!;
        else
            other.Config.Remove("ipconfig0");
        await factory.Services.GetRequiredService<Wilco.Api.Services.INetworkService>().RefreshAllAsync(CancellationToken.None);
        await refresh.RefreshAllAsync(onlyNew: false, CancellationToken.None);
        var audit = await SendAsync<AuditPage>(client, HttpMethod.Get, $"/api/audit?action={AuditActions.ReverseProxyWriteAccount}", null);
        var key = await SendAsync<ReverseProxyPageDto>(client, HttpMethod.Get, "/api/reverse-proxies", null);
        foreach (var id in new[] { elsewhere.Id, proxy.Id, second.Proxy.Id })
            await SendAsync<bool>(client, HttpMethod.Delete, $"/api/reverse-proxies/{id}", null);

        Assert.Multiple(() =>
        {
            Assert.That((silent.Reason, windows.Reason, stopped.Reason), Is.EqualTo((Refusal(ReverseProxyAgentRefusal.AgentSilent), Refusal(ReverseProxyAgentRefusal.Windows),
                Refusal(ReverseProxyAgentRefusal.Stopped))), "agent coupé, Windows, arrêtée");
            // To paste: the agent's script (same key, same account, same sudo rules), copied as is into the wrapper; not on Windows; also offered when
            // the agent can.
            var pasted = ReverseProxyAgentRules.Manual(ready.Command!)!;
            // Other proxy: same command, with its own label (key, sudo file specific to the instance on this proxy).
            var elsewherePasted = pasted.Replace(ReverseProxyAgentRules.InstanceTag(proxy.Id)!, ReverseProxyAgentRules.InstanceTag(elsewhere.Id)!, StringComparison.Ordinal);
            Assert.That((silent.ManualCommand, stopped.ManualCommand, noVm.ManualCommand), Is.EqualTo((pasted, pasted, elsewherePasted)), "agent muet, VM arrêtée, pas une VM gérée");
            Assert.That(windows.ManualCommand, Is.Null, "Windows : commande sh");
            Assert.That((silent.AgentMissing, stopped.AgentMissing, noVm.AgentMissing, windows.AgentMissing, ready.AgentMissing), Is.EqualTo((true, false, false, false, false)),
                "le conseil d'installer l'agent : agent muet seulement");
            Assert.That((ready.Reason, ready.ManualCommand), Is.EqualTo(((string?)null, pasted)), "l'agent peut : « À la main » reste offert, même script");
            Assert.That(pasted, Does.Contain("\n" + ready.Command + "\n"), "le script collé contient, octet pour octet, celui que l'agent lance");
            Assert.That((noVm.Ready, noVm.Reason), Is.EqualTo((false, ReverseProxyAgentRules.Reason(ReverseProxyAgentRefusal.NoVm, "HAProxy ailleurs", "", "wilco"))));
            Assert.That(ready.User, Is.EqualTo("wilco"), "compte par défaut");
            Assert.That(ready.Command, Does.Contain(key.PublicKey!.Split(' ')[1]).And.Contain("groupadd wilco").And.Contain(ReverseProxyAgentRules.SudoersFile(ReverseProxyAgentRules.InstanceTag(proxy.Id)!)).And.Contain(ReverseProxyAgentRules.InstanceComment(ReverseProxyAgentRules.InstanceTag(proxy.Id)!)), "ancienne clé de cette instance retirée par son commentaire propre");
            Assert.That(changed.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "commande autre que celle lue : rien n'est lancé");
            Assert.That(installed.Error, Is.Null, installed.Error);
            Assert.That(installed.Message, Does.Contain("wilco"));
            Assert.That(script, Is.EqualTo(ready.Command), "la commande lue, telle quelle (en deux temps)");
            Assert.That(noSudo.Error, Does.Contain("sudo"));
            Assert.That((ambiguous.Ready, ambiguous.Command, ambiguous.ManualCommand is not null), Is.EqualTo((false, (string?)null, true)), "adresse ambiguë : rien de lancé");
            Assert.That(ambiguous.Reason, Does.StartWith(F(Messages.ProxyAgent_Ambiguous, proxy.Name, ReverseProxySites.Host(proxy.Address), "\u0001").Split('\u0001')[0])
                .And.Contain(ready.VmName).And.Contain(second.Probe.VmName), ambiguous.Reason);
            Assert.That(audit.Items.Select(e => e.Success), Is.EquivalentTo(new[] { false, true, false }), "commande changée, posé, sudo absent");
            connect();
        });
    }

    /// <summary>
    ///     "Connect" on the ready VM: read-only (read account and restricted key installed by the agent, then SSH reading), read and
    ///     write, removal of write; without an agent, the command to paste of the same level; Traefik read-only: nothing installed. Returns the
    ///     checks.
    /// </summary>
    private static async Task<Action> ConnectCasesAsync(ApiFactory factory, HttpClient client, ReverseProxyDto proxy, ReverseProxyAccountProbeDto ready,
        Func<Action, Action, string, Task<ReverseProxyAccountProbeDto>> refused, Action agentOff, Action agentOn)
    {
        var scripts = factory.FakePveState.ProxyAccountScripts;
        var key = (await SendAsync<ReverseProxyPageDto>(client, HttpMethod.Get, "/api/reverse-proxies", null)).PublicKey!;
        var readUrl = $"/api/reverse-proxies/{proxy.Id}/read-account";
        var readProbe = await SendAsync<ReverseProxyAccountProbeDto>(client, HttpMethod.Get, readUrl, null);
        var readSilent = await refused(agentOff, agentOn, readUrl);
        // The VM shown must be sent back and remain the same machine: without identity, or under another number, nothing is started.
        var scriptBefore = scripts.GetValueOrDefault(ready.VmId);
        using var noIdentity = await client.PostAsJsonAsync(readUrl, Run(readProbe) with { Identity = null }, ApiFactory.Json);
        using var otherVm = await client.PostAsJsonAsync(readUrl, Run(readProbe) with { VmId = readProbe.VmId + 1, Identity = readProbe.Identity! with { VmId = readProbe.VmId + 1 } },
            ApiFactory.Json);
        var scriptAfter = scripts.GetValueOrDefault(ready.VmId);
        // RPCA P3 breakage: read account = write account: "Read-only" refused (the cat key would replace the write key).
        var same = await SendAsync<ReverseProxyDto>(client, HttpMethod.Post, "/api/reverse-proxies", new ReverseProxyRequest
        {
            Name = "HAProxy même compte", Kind = ReverseProxyKind.HaProxy, Address = proxy.Address, Username = "wilco", ConfigPath = FakeReverseProxies.HaProxyConfigPath
        });
        var sameProbe = await SendAsync<ReverseProxyAccountProbeDto>(client, HttpMethod.Get, $"/api/reverse-proxies/{same.Id}/read-account", null);
        await SendAsync<bool>(client, HttpMethod.Delete, $"/api/reverse-proxies/{same.Id}", null);
        var read = await SendAsync<ReverseProxyAccountResultDto>(client, HttpMethod.Post, readUrl, Run(readProbe));
        var readScript = scripts.GetValueOrDefault(ready.VmId);
        var bothUrl = $"/api/reverse-proxies/{proxy.Id}/write-account/with-read";
        var bothProbe = await SendAsync<ReverseProxyAccountProbeDto>(client, HttpMethod.Get, bothUrl, null);
        var both = await SendAsync<ReverseProxyAccountResultDto>(client, HttpMethod.Post, bothUrl, Run(bothProbe));
        var bothScript = scripts.GetValueOrDefault(ready.VmId);
        // Another line with the same key left in authorized_keys: the account obeys any order; installed, but said, for each account.
        var free = new List<string?>();
        foreach (var (account, url, probe) in new[] { ("wilco", bothUrl, bothProbe), (FakeReverseProxies.HaProxyUser, bothUrl, bothProbe), (FakeReverseProxies.HaProxyUser, readUrl, readProbe) })
        {
            var who = (ReverseProxySites.Host(proxy.Address), account);
            FakeReverseProxies.FreeKeys[who] = true;
            free.Add((await SendAsync<ReverseProxyAccountResultDto>(client, HttpMethod.Post, url, Run(probe))).Error);
            FakeReverseProxies.FreeKeys.TryRemove(who, out _);
        }

        var removeUrl = $"/api/reverse-proxies/{proxy.Id}/write-account/remove";
        var removeProbe = await SendAsync<ReverseProxyAccountProbeDto>(client, HttpMethod.Get, removeUrl, null);
        var removed = await SendAsync<ReverseProxyAccountResultDto>(client, HttpMethod.Post, removeUrl, Run(removeProbe));
        var removeScript = scripts.GetValueOrDefault(ready.VmId);
        // Traefik on the same VM: read through its API, nothing is installed (no command received by the agent).
        var traefik = await SendAsync<ReverseProxyDto>(client, HttpMethod.Post, "/api/reverse-proxies", new ReverseProxyRequest
        {
            Name = "Traefik connecté", Kind = ReverseProxyKind.Traefik, Address = $"http://{ReverseProxySites.Host(proxy.Address)}:8080"
        });
        var before = scripts.GetValueOrDefault(ready.VmId);
        var traefikProbe = await SendAsync<ReverseProxyAccountProbeDto>(client, HttpMethod.Get, $"/api/reverse-proxies/{traefik.Id}/read-account", null);
        using var traefikRun = await client.PostAsJsonAsync($"/api/reverse-proxies/{traefik.Id}/read-account", new ReverseProxyAccountRequest { Command = "id" }, ApiFactory.Json);
        var traefikScript = scripts.GetValueOrDefault(ready.VmId);
        await SendAsync<bool>(client, HttpMethod.Delete, $"/api/reverse-proxies/{traefik.Id}", null);
        var audits = new List<bool>();
        foreach (var action in new[] { AuditActions.ReverseProxyReadAccount, AuditActions.ReverseProxyReadWriteAccount, AuditActions.ReverseProxyWriteRemove })
            audits.AddRange((await SendAsync<AuditPage>(client, HttpMethod.Get, $"/api/audit?action={action}", null)).Items.Select(e => e.Success));

        return () =>
        {
            var cfg = FakeReverseProxies.HaProxyConfigPath;
            Assert.That(readProbe.Command, Is.EqualTo(ReverseProxyAgentRules.ReadCommand(FakeReverseProxies.HaProxyUser, cfg, key, ReverseProxyAgentRules.InstanceTag(proxy.Id))), "lecture : compte, clé limitée, droit de lire");
            Assert.That(readProbe.Command, Does.Contain($"command=\"cat {cfg}\",restrict {ReverseProxyAgentRules.InstanceKeyLine(key, ReverseProxyAgentRules.InstanceTag(proxy.Id))}"), "même ligne que la clé à coller");
            Assert.That(readProbe.Identity, Is.Not.Null.And.Property(nameof(GuestIdentity.VmId)).EqualTo(ready.VmId), "VM confirmée à la lecture");
            Assert.That((noIdentity.StatusCode, otherVm.StatusCode, scriptAfter), Is.EqualTo((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, scriptBefore)),
                "sans identité ou autre VM : rien de lancé");
            Assert.That((sameProbe.Ready, sameProbe.Reason), Is.EqualTo((false, F(Messages.ProxyAgent_SameUserRead, "HAProxy même compte", "wilco"))), "même compte");
            Assert.That((readSilent.Reason is not null, readSilent.ManualCommand), Is.EqualTo((true, ReverseProxyAgentRules.Manual(readProbe.Command))), "sans agent : la commande du niveau");
            Assert.That((read.Error, read.Message, readScript), Is.EqualTo(((string?)null, F(Messages.ProxyAgent_ReadDone, proxy.Name, FakeReverseProxies.HaProxyUser), readProbe.Command)),
                "posée par l'agent, puis lue par SSH");
            Assert.That(bothProbe.Command, Is.EqualTo(ReverseProxyAgentRules.ReadWriteCommand(FakeReverseProxies.HaProxyUser, cfg, "wilco", key, ReverseProxyAgentRules.InstanceTag(proxy.Id))));
            // Shown as one command, run in two (read then write, each under the length of a command in the VM): the last one received is the write one.
            Assert.That((both.Error, bothProbe.Command!.EndsWith("\n" + bothScript, StringComparison.Ordinal), bothScript!.Split('\n')[1].StartsWith("wp=", StringComparison.Ordinal)),
                Is.EqualTo(((string?)null, true, false)), "lecture puis écriture, essayées");
            Assert.That(free, Has.Count.EqualTo(3).And.All.Contains("la clé de wilco y ouvre plus que ses ordres"), "un ordre refusé essayé sur chaque compte");
            Assert.That(removeProbe.Command, Is.EqualTo(ReverseProxyAgentRules.RemoveWriteCommand("wilco", key, ReverseProxyAgentRules.InstanceTag(proxy.Id))));
            Assert.That((removed.Error, removeScript), Is.EqualTo(((string?)null, removeProbe.Command)), "écriture retirée");
            Assert.That((traefikProbe.ApiRead, traefikProbe.Ready, traefikProbe.Command, traefikProbe.VmId), Is.EqualTo((true, false, (string?)null, 0)), "Traefik : son API");
            Assert.That((traefikRun.StatusCode, traefikScript), Is.EqualTo((HttpStatusCode.BadRequest, before)), "Traefik : rien de lancé");
            Assert.That(audits, Is.EquivalentTo(new[] { false, false, true, true, true, false, false, false, false }),
                "4455 (sans identité, autre VM : refus audités), 4456, 4457 audités ; Traefik en lecture : refus audité, rien lancé");
        };
    }

    /// <summary>Launch of the window: the command read and the VM shown (datacenter, number, identity confirmed at read time).</summary>
    private static ReverseProxyAccountRequest Run(ReverseProxyAccountProbeDto probe, string? command = null) =>
        new() { Command = command ?? probe.Command!, DatacenterId = probe.DatacenterId, VmId = probe.VmId, Identity = probe.Identity };

    private Task<T> SendAsync<T>(HttpMethod method, string url, object? body) => SendAsync<T>(_Client, method, url, body);

    private static async Task<T> SendAsync<T>(HttpClient client, HttpMethod method, string url, object? body)
    {
        using var request = new HttpRequestMessage(method, url) { Content = body is null ? null : JsonContent.Create(body, options: ApiFactory.Json) };
        using var response = await client.SendAsync(request);
        var result = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(result?.Success, Is.True, $"{method} {url} : {result?.Error?.Message}");
        return result!.Data!;
    }
}
