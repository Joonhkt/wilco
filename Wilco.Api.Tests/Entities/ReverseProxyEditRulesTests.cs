using Entities.Models;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Writing the sites of a reverse proxy: closed input, file of a wilco site only (Traefik), marked blocks only
///     (HAProxy), catalog commands quoted, content never in clear in a command.
/// </summary>
[TestFixture]
public sealed class ReverseProxyEditRulesTests
{
    private static ReverseProxySiteRequest Site(params string[] hosts) => new()
    {
        Change = ReverseProxySiteChange.Add, Hosts = hosts, Target = "172.21.0.42:3001", EntryPoint = "websecure", Tls = ReverseProxySiteTls.Resolver,
        CertResolver = "letsencrypt", Middlewares = ["secure-headers@file"]
    };

    [TestCase("status.example.com", "172.21.0.42:3001", "websecure", true)]
    [TestCase("status.example.com;rm -rf /", "172.21.0.42:3001", "websecure", false)]
    [TestCase("status.example.com`", "172.21.0.42:3001", "websecure", false)]
    [TestCase("status.example.com", "127.0.0.1:80", "websecure", false)]
    [TestCase("status.example.com", "172.21.0.300:80", "websecure", false)]
    [TestCase("status.example.com", "172.21.0.42:70000", "websecure", false)]
    [TestCase("status.example.com", "172.21.0.42:3001", "web secure", false)]
    [TestCase("status.example.com", "172.21.0.42:3001", "a'b", false)]
    [TestCase("status.example.com", "\u0661\u0660.10.0.42:3001", "websecure", false)]
    public void Validate_WhenAValueLeavesTheClosedAlphabet_ShouldRefuseIt(string host, string target, string entry, bool valid)
    {
        var error = ReverseProxySiteValidator.Validate(Site(host) with { Target = target, EntryPoint = entry }, ReverseProxyKind.Traefik);

        Assert.That(error is null, Is.EqualTo(valid), error);
    }

    [Test]
    public void Validate_WhenAListIsNull_ShouldRefuseItInsteadOfFailing()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ReverseProxySiteValidator.Validate(Site("status.example.com") with { Middlewares = null! }, ReverseProxyKind.Traefik), Is.Not.Null);
            Assert.That(ReverseProxySiteValidator.ValidateBatch(new ReverseProxySiteBatchRequest { Change = ReverseProxySiteChange.Remove, Sites = null! }), Is.Not.Null);
        });
    }

    [Test]
    public void TraefikDirectory_WhenReadFromTheStaticConfig_ShouldOnlyGiveTheFileProviderFolder()
    {
        const string withFolder = "entryPoints:\n  websecure:\n    address: \":443\"\nproviders:\n  docker: {}\n  file:\n    directory: \"/etc/traefik/dynamic/\"  # sites\n    watch: true\n";
        const string singleFile = "providers:\n  file:\n    filename: /etc/traefik/dynamic.yml\n";

        Assert.Multiple(() =>
        {
            Assert.That(ReverseProxyEditRules.TraefikDirectory(withFolder), Is.EqualTo("/etc/traefik/dynamic"));
            Assert.That(ReverseProxyEditRules.TraefikDirectory(singleFile), Is.Null, "un seul fichier : wilco n'écrit pas dedans");
            Assert.That(ReverseProxyEditRules.TraefikDirectory("providers:\n  file:\n    directory: ../x\n"), Is.Null);
        });
    }

    [Test]
    public void TraefikContent_WhenParsedBack_ShouldGiveTheSameSiteAndNameItsRouterForWilco()
    {
        var request = Site("status.example.com", "www.status.example.com");
        var content = ReverseProxyEditRules.TraefikContent("status_example_com", request);
        var back = ReverseProxyEditRules.ParseTraefik("status_example_com", content)!;

        Assert.Multiple(() =>
        {
            Assert.That(content, Does.Contain("rule: \"Host(`status.example.com`) || Host(`www.status.example.com`)\""));
            Assert.That(content, Does.Contain("    wilco-site-status_example_com:"));
            Assert.That(back.Hosts, Is.EqualTo(request.Hosts));
            Assert.That((back.Target, back.EntryPoint, back.CertResolver, back.Tls), Is.EqualTo((request.Target, request.EntryPoint, request.CertResolver, request.Tls)));
            Assert.That(back.Middlewares, Is.EqualTo(request.Middlewares));
            Assert.That(ReverseProxyEditRules.ParseTraefik("x", "http:\n  routers: {}\n"), Is.Null, "fichier écrit à la main : pas de wilco");
            Assert.That(ReverseProxyEditRules.SiteOfService("wilco-site-status_example_com@file"), Is.EqualTo("status_example_com"));
            Assert.That(ReverseProxyEditRules.SiteOfService("forgejo@file"), Is.Null);
            Assert.That(ReverseProxyEditRules.SiteOfService("site-a@file"), Is.Null, "routeur « site-a » écrit à la main");
        });
    }

    [Test]
    public void HaproxyWith_WhenTheSiteIsAddedThenRemoved_ShouldOnlyTouchItsMarkedBlocks()
    {
        const string config = "global\n    daemon\n\nfrontend https_in\n    bind *:443 ssl crt /etc/haproxy/x.pem\n    acl host_a hdr(host) -i a.example.com\n" +
                              "    use_backend bk_a if host_a\n    default_backend bk_refus\n\nbackend bk_a\n    server a1 10.0.100.61:3000 check\n\nbackend bk_refus\n" +
                              "    http-request deny deny_status 503\n";
        var request = Site("status.example.com") with { EntryPoint = "https_in", Tls = ReverseProxySiteTls.ProxyCertificate, CertResolver = null, Middlewares = [] };

        var added = ReverseProxyEditRules.HaproxyWith(config, "status_example_com", request)!;
        var lines = added.Split('\n');
        var acl = Array.FindIndex(lines, l => l.Contains("acl wilco_site_status_example_com", StringComparison.Ordinal));
        var parsed = ReverseProxyEditRules.ParseHaproxy(added, "status_example_com")!;

        Assert.Multiple(() =>
        {
            Assert.That(lines[acl + 2], Does.Contain("# wilco end status_example_com"));
            Assert.That(lines[acl + 3].Trim(), Is.EqualTo("default_backend bk_refus"), "avant le default_backend du frontend choisi");
            Assert.That(added, Does.Contain("backend wilco_site_status_example_com\n    server s1 172.21.0.42:3001 check"));
            Assert.That(ReverseProxyEditRules.HaproxyWithout(added, "status_example_com").TrimEnd(), Is.EqualTo(config.TrimEnd()), "le reste à l'identique");
            Assert.That((parsed.EntryPoint, parsed.Target, parsed.Hosts[0]), Is.EqualTo(("https_in", "172.21.0.42:3001", "status.example.com")));
            Assert.That(ReverseProxyEditRules.HaproxyWith(config, "x", request with { EntryPoint = "absent" }), Is.Null);
            Assert.That(ReverseProxyEditRules.HaproxyFrontends(config), Is.EqualTo(new[] { ("https_in", true) }));
            Assert.That(ReverseProxyEditRules.HaproxyIntact(added, "status_example_com"), Is.True);
            Assert.That(ReverseProxyEditRules.HaproxyIntact(added.Replace("    # wilco end status_example_com\n", "", StringComparison.Ordinal), "status_example_com"),
                Is.False, "un « begin » sans « end » (fichier retouché à la main) : le retirer emporterait tout le reste du fichier");
        });
    }

    [Test]
    public void HaproxyWith_WhenTheFrontendHasNoDefaultBackendAndComesLast_ShouldKeepEachSiteInItsOwnBlocks()
    {
        const string config = "global\n    daemon\ndefaults\n    mode http\nbackend bk_a\n    server a1 10.0.100.61:3000 check\nfrontend https_in\n" +
                              "    bind :443 ssl crt /etc/ssl/x.pem\n    use_backend bk_a if { hdr(host) -i a.example.com }\n";
        var one = ReverseProxyEditRules.HaproxyWith(config, "one_example_com",
            Site("one.example.com") with { Target = "10.0.100.71:8080", EntryPoint = "https_in", Tls = ReverseProxySiteTls.ProxyCertificate, CertResolver = null, Middlewares = [] })!;
        var two = ReverseProxyEditRules.HaproxyWith(one, "two_example_com",
            Site("two.example.com") with { Target = "10.0.100.72:8080", EntryPoint = "https_in", Tls = ReverseProxySiteTls.ProxyCertificate, CertResolver = null, Middlewares = [] })!;
        // File written by an earlier version: the acl of the 2nd site filed between "begin" and "backend" of the 1st.
        const string nested = "frontend https_in\n    bind :443\n    # wilco begin one_example_com\n    acl wilco_site_one_example_com hdr(host) -i one.example.com\n" +
                              "    use_backend wilco_site_one_example_com if wilco_site_one_example_com\n    # wilco end one_example_com\n\n# wilco begin one_example_com\n" +
                              "    # wilco begin two_example_com\n    acl wilco_site_two_example_com hdr(host) -i two.example.com\n" +
                              "    use_backend wilco_site_two_example_com if wilco_site_two_example_com\n    # wilco end two_example_com\nbackend wilco_site_one_example_com\n" +
                              "    server s1 10.0.100.71:8080 check\n# wilco end one_example_com\n";

        Assert.Multiple(() =>
        {
            Assert.That(ReverseProxyEditRules.ParseHaproxy(two, "one_example_com")?.Target, Is.EqualTo("10.0.100.71:8080"), "« Modifier » du 1er site reste possible");
            Assert.That(ReverseProxyEditRules.ParseHaproxy(two, "two_example_com")?.Target, Is.EqualTo("10.0.100.72:8080"));
            Assert.That(ReverseProxyEditRules.HaproxyWithout(two, "one_example_com"), Does.Contain("acl wilco_site_two_example_com"), "retirer le 1er garde le 2e");
            Assert.That(ReverseProxyEditRules.HaproxyWithout(ReverseProxyEditRules.HaproxyWithout(two, "one_example_com"), "two_example_com").TrimEnd(), Is.EqualTo(config.TrimEnd()));
            Assert.That(ReverseProxyEditRules.HaproxyIntact(nested, "one_example_com"), Is.False, "bloc d'un autre site dans le sien : refusé avant d'emporter l'autre");
            Assert.That(ReverseProxyEditRules.HaproxyIntact(nested, "two_example_com"), Is.True);
        });
    }

    [Test]
    public void Preview_WhenSecretsSitNextToTheChange_ShouldMaskThemEverywhere()
    {
        const string config = "global\n    daemon\n\nuserlist admins\n    user bob password $6$SENTINEL-hash\n    user eve insecure-password SENTINEL-clear\n\n" +
                              "frontend https_in\n    bind *:443 ssl crt /etc/haproxy/x.pem\n    stats auth admin:SENTINEL-stats\n" +
                              "    http-request set-header Authorization \"Basic SENTINEL-b64\"\n    default_backend bk_refus\n\nbackend bk_refus\n" +
                              "    option httpchk GET / HTTP/1.0\\r\\nAuthorization:\\ Basic\\ SENTINEL-chk\n    stats auth ops:SENTINEL-end\n";
        var request = Site("authorization.example.com") with { EntryPoint = "https_in", Tls = ReverseProxySiteTls.ProxyCertificate, CertResolver = null, Middlewares = [] };
        const string traefik = "http:\n  middlewares:\n    auth:\n      basicAuth:\n        users:\n          - \"bob:$apr1$SENTINEL-apr\"\n" +
                               "          - \"eve:SENTINEL-eve\"\n    digest:\n      digestAuth:\n        users: [\"x:SENTINEL-flow\"]\n" +
                               "  services:\n    s:\n      loadBalancer:\n        servers:\n          - url: \"http://u:SENTINEL-url@10.0.0.1:80\"\n" +
                               "tls:\n  certificates:\n    - certFile: /etc/c.pem\n      keyFile: SENTINEL-inline\n" +
                               "-----BEGIN PRIVATE KEY-----\nSENTINEL-pem\n-----END PRIVATE KEY-----\n";

        var lines = ReverseProxyEditRules.Preview(config, ReverseProxyEditRules.HaproxyWith(config, "authorization_example_com", request)!, context: 100)
            .Select(l => l.Text).Concat(ReverseProxyEditRules.MaskSecrets(traefik.Split('\n'))).ToList();
        var reason = Wilco.Api.Services.ReverseProxyWriter.FirstLines("[ALERT] parsing : stats auth admin:SENTINEL-alert");

        Assert.Multiple(() =>
        {
            Assert.That(lines.Where(l => l.Contains("SENTINEL", StringComparison.Ordinal)), Is.Empty, "ni aperçu, ni journal, ni audit, ni MCP");
            Assert.That(reason, Does.Not.Contain("SENTINEL").And.Contain(ReverseProxyEditRules.Masked));
            Assert.That(lines, Does.Contain("    stats auth ••••").And.Contain("    user bob password ••••").And.Contain("          - ••••"));
            Assert.That(lines, Does.Contain("    acl wilco_site_authorization_example_com req.hdr(host),field(1,:) -i authorization.example.com"), "le nom du site reste lisible");
            Assert.That(lines, Does.Contain("          - url: \"http://••••@10.0.0.1:80\"").And.Contain("  services:"), "la liste « users: » s'arrête à sa fin");
        });
    }

    [TestCase("    user bob groups admins insecure-password SENTINEL-a", "    user bob groups admins insecure-password ••••")]
    [TestCase("    user bob groups admins password $6$SENTINEL-b", "    user bob groups admins password ••••")]
    [TestCase("    user bob password $6$SENTINEL-c groups admins", "    user bob password ••••")]
    [TestCase("    http-request deny unless { req.hdr(Authorization) -m str \"Basic SENTINEL-d\" }", "    http-request deny unless { req.hdr(Authorization) ••••")]
    public void MaskSecrets_masks_groups_before_password(string line, string expected)
    {
        var masked = ReverseProxyEditRules.MaskSecrets([line]);

        Assert.That(masked, Is.EqualTo(new[] { expected }));
    }

    [TestCase("    http-request set-header X-Api-Key SENTINEL-a", "    http-request set-header X-Api-Key ••••")]
    [TestCase("    http-request add-header \"X-Auth-Token\" SENTINEL-b", "    http-request add-header \"X-Auth-Token\" ••••")]
    [TestCase("    http-request deny unless { hdr(x-api-key) -m str SENTINEL-c }", "    http-request deny unless { hdr(x-api-key) ••••")]
    [TestCase("    option httpchk GET /\\r\\nX-Api-Key:\\ SENTINEL-d", "    option httpchk GET /\\r\\nX-Api-Key ••••")]
    [TestCase("          X-Api-Key: \"SENTINEL-e\"", "          X-Api-Key: ••••")]
    [TestCase("          X-Client-Secret: SENTINEL-f", "          X-Client-Secret: ••••")]
    public void MaskSecrets_masks_custom_api_key_header(string line, string expected)
    {
        var masked = ReverseProxyEditRules.MaskSecrets([line]);

        Assert.That(masked, Is.EqualTo(new[] { expected }));
    }

    [Test]
    public void MaskSecrets_WhenAWordOnlyLooksLikeASecret_ShouldKeepTheLine()
    {
        string[] lines = ["    use_backend bk_api_key if acl_x", "    balance hash-key id", "    stick on req.hdr(x-session-id)"];

        Assert.That(ReverseProxyEditRules.MaskSecrets(lines), Is.EqualTo(lines));
    }

    [Test]
    public void MaskSecrets_WhenAHeaderIsNotSecret_ShouldKeepTheLine()
    {
        string[] lines = ["    http-request set-header X-Forwarded-Proto https", "    acl a req.hdr(host),field(1,:) -i a.example.com", "    user bob groups admins"];

        Assert.That(ReverseProxyEditRules.MaskSecrets(lines), Is.EqualTo(lines));
    }

    [Test]
    public void Acl_WhenHostHasPort_ShouldMatch()
    {
        const string config = "frontend https_in\n    bind *:443\n    default_backend bk_default\n";
        var request = Site("status.example.com") with { EntryPoint = "https_in", Tls = ReverseProxySiteTls.ProxyCertificate, CertResolver = null, Middlewares = [] };
        const string old = "frontend https_in\n    bind *:443\n    # wilco begin status_example_com\n    acl wilco_site_status_example_com hdr(host) -i status.example.com\n" +
                           "    use_backend wilco_site_status_example_com if wilco_site_status_example_com\n    # wilco end status_example_com\n    default_backend bk_default\n\n" +
                           "# wilco begin status_example_com\nbackend wilco_site_status_example_com\n    server s1 172.21.0.42:3001 check\n# wilco end status_example_com\n";

        var written = ReverseProxyEditRules.HaproxyWith(config, "status_example_com", request)!;
        var again = ReverseProxyEditRules.ParseHaproxy(written, "status_example_com");
        var legacy = ReverseProxyEditRules.ParseHaproxy(old, "status_example_com");

        Assert.Multiple(() =>
        {
            Assert.That(written, Does.Contain("acl wilco_site_status_example_com req.hdr(host),field(1,:) -i status.example.com"), "le port de l'en-tête Host est ignoré");
            Assert.That(again?.Hosts, Is.EqualTo(new[] { "status.example.com" }), "relu tel qu'écrit");
            Assert.That(again?.EntryPoint, Is.EqualTo("https_in"));
            Assert.That(legacy?.Hosts, Is.EqualTo(new[] { "status.example.com" }), "l'ancienne forme reste relue");
        });
    }

    [Test]
    public void HaproxyWith_WhenSectionsAreTabSeparated_ShouldWriteInsideTheFrontendAndReadItBack()
    {
        // Words separated by tabs (common alignment of haproxy.cfg): reading the proxy sees them, writing must see them too.
        const string config = "frontend\thttps_in\n\tbind\t*:443 ssl crt /etc/haproxy/site.pem\nbackend\tbk_app\n\tserver\tapp 10.0.0.5:80 check\n";
        var request = Site("status.example.com") with { EntryPoint = "https_in", Tls = ReverseProxySiteTls.ProxyCertificate, CertResolver = null, Middlewares = [] };

        var frontends = ReverseProxyEditRules.HaproxyFrontends(config);
        var written = ReverseProxyEditRules.HaproxyWith(config, "status_example_com", request);
        var lines = written?.Split('\n').ToList() ?? [];
        var again = ReverseProxyEditRules.ParseHaproxy(written, "status_example_com");

        Assert.Multiple(() =>
        {
            Assert.That(frontends, Is.EqualTo(new[] { ("https_in", true) }), "frontend proposé, avec son certificat");
            Assert.That(written, Is.Not.Null, "frontend trouvé");
            Assert.That(lines.FindIndex(l => l.Contains("use_backend wilco_site_status_example_com", StringComparison.Ordinal)),
                Is.LessThan(lines.IndexOf("backend\tbk_app")), "règle dans le frontend, jamais dans le backend qui suit");
            Assert.That(again?.EntryPoint, Is.EqualTo("https_in"), "« Modifier » retrouve le frontend");
            Assert.That(again?.Tls, Is.EqualTo(ReverseProxySiteTls.ProxyCertificate));
        });
    }

    [Test]
    public void TraefikRouter_WhenTheOldRouterStillAnswers_ShouldWaitForTheWrittenOne()
    {
        var written = Site("status.example.com") with { Change = ReverseProxySiteChange.Edit, Site = "status_example_com", Middlewares = ["auth@file"] };
        static string Router(string middleware, string status) =>
            "[{\"name\":\"wilco-site-status_example_com@file\",\"rule\":\"Host(`status.example.com`)\",\"entryPoints\":[\"websecure\"]," +
            $"\"middlewares\":[\"{middleware}\"],\"tls\":{{\"certResolver\":\"letsencrypt\"}},\"status\":\"{status}\"" +
            (status == "enabled" ? "}]" : ",\"error\":[\"middleware \\\"auth@file\\\" does not exist\"]}]");

        Assert.Multiple(() =>
        {
            Assert.That(ReverseProxyEditRules.TraefikRouter(Router("secure-headers@file", "enabled"), "status_example_com", written), Is.EqualTo((false, (string?)null)),
                "l'ancien routeur répond encore : pas pris");
            Assert.That(ReverseProxyEditRules.TraefikRouter(Router("auth", "disabled"), "status_example_com", written).Error, Does.Contain("does not exist"));
            Assert.That(ReverseProxyEditRules.TraefikRouter(Router("auth@file", "enabled"), "status_example_com", written), Is.EqualTo((true, (string?)null)));
            Assert.That(ReverseProxyEditRules.TraefikRouter("[{\"name\":\"wilco-site-sta", "status_example_com", written), Is.EqualTo((false, (string?)null)),
                "réponse coupée : pas encore pris, jamais une exception en plein sondage");
            // Only the target (or the certificate) changes: the previous router is identical, only the service (or tls) tells whether Traefik reread it.
            Assert.That(ReverseProxyEditRules.TraefikRouter(Router("auth@file", "enabled"), "status_example_com", written, Service("http://172.21.0.9:80")),
                Is.EqualTo((false, (string?)null)), "ancienne cible encore servie : pas pris");
            Assert.That(ReverseProxyEditRules.TraefikRouter(Router("auth@file", "enabled"), "status_example_com", written, Service("http://172.21.0.42:3001")),
                Is.EqualTo((true, (string?)null)));
            Assert.That(ReverseProxyEditRules.TraefikRouter(Router("auth@file", "enabled").Replace("{\"certResolver\":\"letsencrypt\"}", "{}", StringComparison.Ordinal),
                    "status_example_com", written with { Tls = ReverseProxySiteTls.None, CertResolver = null }),
                Is.EqualTo((false, (string?)null)), "« tls: {} » encore là, retiré par le nouveau fichier : pas pris");
        });

        static string Service(string url) =>
            $"[{{\"name\":\"wilco-site-status_example_com@file\",\"loadBalancer\":{{\"servers\":[{{\"url\":\"{url}\"}}]}},\"status\":\"enabled\"}}]";
    }

    [Test]
    public void SameSite_WhenOneNameOfAMultiNameSiteIsChecked_ShouldBringItsOtherNames()
    {
        static ReverseProxyLine Line(string proxy, string host, string? site) =>
            new(proxy, proxy, host, ["10.0.0.1:80"], null, host, ReverseProxyTls.None, false, new ReverseProxySiteDto()) { WilcoSite = site };
        IReadOnlyList<ReverseProxyLine> all =
        [
            Line("p1", "example.com", "example_com"), Line("p1", "www.example.com", "example_com"), Line("p1", "other.example.com", "other_example_com"),
            Line("p2", "example.com", "example_com"), Line("p1", "hand.example.com", null)
        ];

        Assert.Multiple(() =>
        {
            Assert.That(ReverseProxyView.SameSite(all, all[1]).Select(l => l.Host), Is.EqualTo(new[] { "example.com", "www.example.com" }),
                "retirer ou changer la cible d'un site touche tous ses noms : ils sont cochés ensemble");
            Assert.That(ReverseProxyView.SameSite(all, all[4]).Select(l => l.Host), Is.EqualTo(new[] { "hand.example.com" }));
        });
    }

    [Test]
    public void Commands_WhenBuilt_ShouldQuoteThePathsAndCarryTheContentInBase64Only()
    {
        var write = ReverseProxyEditRules.TraefikPut("wilco-rp", "0123456789ab", "a", "x'; reboot; echo '`id`");
        var haproxy = ReverseProxyEditRules.HaproxyPut("wilco-rp", "0123456789ab", "x'; reboot; echo '`id`", "old\n", 7);

        Assert.Multiple(() =>
        {
            Assert.That(write.Text, Does.Not.Contain("reboot"), "le contenu ne passe jamais en clair");
            Assert.That(haproxy.Text, Does.Not.Contain("reboot"), "le contenu ne passe jamais en clair");
            Assert.That(write.Text, Does.Match("^printf '%s' '[A-Za-z0-9+/=]+' \\| base64 -d \\| sudo -n /usr/local/lib/wilco/proxy-0123456789ab put a$"));
            Assert.That(haproxy.Text, Does.Match("^printf '%s' '[A-Za-z0-9+/=]+' \\| base64 -d \\| sudo -n /usr/local/lib/wilco/proxy-0123456789ab put [0-9a-f]{64} 7$"));
            Assert.That(haproxy.Text, Does.EndWith($" put {TextRules.Sha256Hex("old\n")} 7"), "empreinte du fichier lu");
            Assert.That(() => ReverseProxyEditRules.HaproxyPut("wilco-rp", "0123456789ab", "x", "", 100), Throws.InstanceOf<ArgumentOutOfRangeException>());
            Assert.That(ReverseProxyEditRules.HaproxyRead("root", "0123456789ab").Text, Is.EqualTo("/usr/local/lib/wilco/proxy-0123456789ab read"));
            Assert.That(() => ReverseProxyEditRules.HaproxyRead("wilco-rp", "x';reboot;'"), Throws.ArgumentException);
            Assert.That(ReverseProxyEditRules.IsTraefikWritable("/etc/traefik/dynamic", "/etc/traefik/dynamic/wilco-site-a.yml"), Is.True);
            Assert.That(ReverseProxyEditRules.IsTraefikWritable("/etc/traefik/dynamic", "/etc/traefik/dynamic/sites.yml"), Is.False, "fichier écrit à la main");
            Assert.That(ReverseProxyEditRules.IsTraefikWritable("/etc/traefik/dynamic", "/etc/traefik/dynamic/sub/wilco-site-a.yml"), Is.False);
            Assert.That(ReverseProxyEditRules.ServesWilco(["Wilco.example.com."], "wilco.example.com"), Is.True);
        });
    }

    /// <summary>
    ///     Traefik like HAProxy: the sudo rule of the help is the instance's only root script (without wildcard or argument), and each command
    ///     sent by wilco only runs that one under sudo; the old HAProxy rule (cat, cp -p, tee… on haproxy.cfg) left the help.
    /// </summary>
    [TestCase("reverse-proxy.md")]
    [TestCase("en/reverse-proxy.md")]
    public void SudoRules_WhenCopiedFromTheHelp_ShouldAllowTheCatalogueCommandsAndNothingElse(string page)
    {
        const string user = "wilco", tag = "0123456789ab", cfg = "/etc/haproxy/haproxy.cfg";
        var help = File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", page)).ReplaceLineEndings("\n");
        var shown = page.StartsWith("en/", StringComparison.Ordinal) ? "<tag>" : "<étiquette>";
        var helper = ReverseProxyAgentRules.HelperPath(tag);
        ReverseProxyCommand[] sent =
        [
            ReverseProxyEditRules.TraefikRead(user, tag, "/etc/traefik/traefik.yml"), ReverseProxyEditRules.TraefikRead(user, tag, "/etc/traefik/dynamic/wilco-site-a.yml"),
            ReverseProxyEditRules.TraefikPut(user, tag, "a", "x"), ReverseProxyEditRules.TraefikRemove(user, tag, "a"),
            ReverseProxyEditRules.HaproxyRead(user, tag), ReverseProxyEditRules.HaproxyPut(user, tag, "x", "", 7)
        ];

        Assert.Multiple(() =>
        {
            foreach (var kind in new[] { ReverseProxyKind.Traefik, ReverseProxyKind.HaProxy })
            {
                var rule = ReverseProxyAgentRules.Sudoers(user, kind, cfg, tag)!;
                Assert.That(rule, Is.EqualTo($"wilco ALL=(root) NOPASSWD: {helper}"), kind.ToString());
                Assert.That(help, Does.Contain(rule.Replace(tag, shown, StringComparison.Ordinal)), "règle exacte dans l'aide");
            }

            Assert.That(help, Does.Not.Contain("/usr/bin/tee").And.Not.Contain("/usr/bin/cp -p").And.Not.Contain("<<'FIN'"), "ancienne règle HAProxy");
            Assert.That(sent.Select(c => c.Text[(c.Text.LastIndexOf("sudo -n ", StringComparison.Ordinal) + 8)..].Split(' ')[0]).Distinct(), Is.EqualTo(new[] { helper }),
                "sous sudo, seulement le script root");
        });
    }
}
