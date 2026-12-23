using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Reverse proxy page: reading haproxy.cfg and the Traefik API, sites grouped by application, lines to paste.</summary>
[TestFixture]
public sealed class ReverseProxyParsingTests
{
    private const string HaProxy = """
                                   global
                                       daemon
                                   defaults
                                       mode http
                                   frontend http_in
                                       bind *:80
                                       http-request redirect scheme https code 301
                                   frontend https_in
                                       bind *:443 ssl crt /etc/haproxy/certs/site.pem   # certificat *.example.com
                                       acl host_grafana hdr(host) -i grafana.example.com
                                       acl host_wiki hdr(host) -i wiki.example.com docs.example.com
                                       acl host_apps hdr_end(host) -i .apps.example.com
                                       acl path_api path_beg /api
                                       acl blocked src 10.9.9.9
                                       use_backend bk_grafana if host_grafana
                                       use_backend bk_wiki if host_wiki || { hdr(host) -m str Encyclo.example.com }
                                       use_backend bk_apps if host_apps path_api
                                       use_backend bk_api if path_api
                                       use_backend bk_secret unless host_grafana
                                       use_backend bk_blocked if !host_grafana blocked
                                       default_backend bk_default
                                   backend bk_grafana
                                       server g1 10.0.100.61:3000 check
                                   backend bk_wiki
                                       server w1 ipv4@10.0.100.62:80 check
                                       server w2 10.0.100.65:80 check backup
                                   backend bk_apps
                                       server a1 10.0.100.70:8080
                                   backend bk_default
                                       server d1 10.0.100.60:80
                                   listen stats
                                       bind *:8404
                                       stats enable
                                   listen mqtt
                                       bind *:1883
                                       mode tcp
                                       server m1 10.0.100.80:1883
                                   """;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Group_WhenSitesShareAServerAndAName_ShouldMergeThemUnderTheApplication", Group_WhenSitesShareAServerAndAName_ShouldMergeThemUnderTheApplication),
            ("WithVms_WhenTheFirstTargetIsAVmAddress_ShouldLinkItUnlessTheAddressIsShared", WithVms_WhenTheFirstTargetIsAVmAddress_ShouldLinkItUnlessTheAddressIsShared),
            ("ForScope_WhenThePersonHasSomeVms_ShouldShowOnlyTheSitesThatLeadToThem", ForScope_WhenThePersonHasSomeVms_ShouldShowOnlyTheSitesThatLeadToThem),
            ("TraefikParse_WhenRoutersAndServices_ShouldGiveHostsWithTheirServerAddresses", TraefikParse_WhenRoutersAndServices_ShouldGiveHostsWithTheirServerAddresses),
            ("HaproxyParse_WhenFrontendsUseHostAcls_ShouldGiveEachNameItsBackendServers", HaproxyParse_WhenFrontendsUseHostAcls_ShouldGiveEachNameItsBackendServers),
            ("HaproxyParse_WhenTheHostFetchTakesAnOccurrenceOrAConverter_ShouldStillReadTheHost", HaproxyParse_WhenTheHostFetchTakesAnOccurrenceOrAConverter_ShouldStillReadTheHost),
            ("Group_WhenTwoNamesServeTheSameBackend_ShouldShowOneSite", Group_WhenTwoNamesServeTheSameBackend_ShouldShowOneSite),
            ("KeyPreview_WhenKeyIsLong_ShouldKeepStartAndEndWithoutEllipsis", KeyPreview_WhenKeyIsLong_ShouldKeepStartAndEndWithoutEllipsis),
            ("HaproxyParse_WhenEmptyOrNull_ShouldGiveNoRoute", HaproxyParse_WhenEmptyOrNull_ShouldGiveNoRoute),
            ("""HostAndApiPort_ShouldReadTheAddress ("http://192.0.2.10:8080", "192.0.2.10", 8080)""", () => HostAndApiPort_ShouldReadTheAddress("http://192.0.2.10:8080", "192.0.2.10", 8080)),
            ("""HostAndApiPort_ShouldReadTheAddress ("https://traefik.example.com", "traefik.example.com", 443)""", () => HostAndApiPort_ShouldReadTheAddress("https://traefik.example.com", "traefik.example.com", 443)),
            ("""HostAndApiPort_ShouldReadTheAddress ("172.21.0.201", "172.21.0.201", null)""", () => HostAndApiPort_ShouldReadTheAddress("172.21.0.201", "172.21.0.201", null)),
            ("Domains_ShouldGiveTheMostServedFirst", Domains_ShouldGiveTheMostServedFirst),
            ("HaproxyTokens_WhenQuotesAndComment_ShouldKeepQuotedWordsAndDropTheComment", HaproxyTokens_WhenQuotesAndComment_ShouldKeepQuotedWordsAndDropTheComment),
            ("""SiteUrl_WhenTheHostIsAPlainName_ShouldOpenItInHttps ("forgejo.example.com", "https://forgejo.example.com/")""", () => SiteUrl_WhenTheHostIsAPlainName_ShouldOpenItInHttps("forgejo.example.com", "https://forgejo.example.com/")),
            ("""SiteUrl_WhenTheHostIsAPlainName_ShouldOpenItInHttps ("", null)""", () => SiteUrl_WhenTheHostIsAPlainName_ShouldOpenItInHttps("", null)),
            ("""SiteUrl_WhenTheHostIsAPlainName_ShouldOpenItInHttps ("*.example.com", null)""", () => SiteUrl_WhenTheHostIsAPlainName_ShouldOpenItInHttps("*.example.com", null)),
            ("""SiteUrl_WhenTheHostIsAPlainName_ShouldOpenItInHttps ("Host(`a`)", null)""", () => SiteUrl_WhenTheHostIsAPlainName_ShouldOpenItInHttps("Host(`a`)", null)),
            ("""TargetHost_WhenTheTargetCarriesAPort_ShouldKeepTheAddress ("172.21.0.54:3000", "172.21.0.54")""", () => TargetHost_WhenTheTargetCarriesAPort_ShouldKeepTheAddress("172.21.0.54:3000", "172.21.0.54")),
            ("""TargetHost_WhenTheTargetCarriesAPort_ShouldKeepTheAddress ("http://10.0.0.2:80", "10.0.0.2")""", () => TargetHost_WhenTheTargetCarriesAPort_ShouldKeepTheAddress("http://10.0.0.2:80", "10.0.0.2")),
            ("""TargetHost_WhenTheTargetCarriesAPort_ShouldKeepTheAddress ("[fe80::1]:443", "fe80::1")""", () => TargetHost_WhenTheTargetCarriesAPort_ShouldKeepTheAddress("[fe80::1]:443", "fe80::1")),
            ("""TargetHost_WhenTheTargetCarriesAPort_ShouldKeepTheAddress ("172.21.0.54", "172.21.0.54")""", () => TargetHost_WhenTheTargetCarriesAPort_ShouldKeepTheAddress("172.21.0.54", "172.21.0.54")),
            ("""Application_ShouldCleanTheServiceName ("forgejo@file", "Forgejo")""", () => Application_ShouldCleanTheServiceName("forgejo@file", "Forgejo")),
            ("""Application_ShouldCleanTheServiceName ("bk_uptime-kuma", "Uptime Kuma")""", () => Application_ShouldCleanTheServiceName("bk_uptime-kuma", "Uptime Kuma")),
            ("""Application_ShouldCleanTheServiceName ("nextcloud_backend", "Nextcloud")""", () => Application_ShouldCleanTheServiceName("nextcloud_backend", "Nextcloud")),
            ("""Application_ShouldCleanTheServiceName ("terrakube-ui", "Terrakube")""", () => Application_ShouldCleanTheServiceName("terrakube-ui", "Terrakube")),
            ("""Application_ShouldCleanTheServiceName ("be_", "Be")""", () => Application_ShouldCleanTheServiceName("be_", "Be")),
            ("SiteUrl_WhenTheRouterHasNoTls_ShouldOpenItInHttp", SiteUrl_WhenTheRouterHasNoTls_ShouldOpenItInHttp),
            ("ReverseProxyRequest_ToString_ShouldNeverShowThePassword", ReverseProxyRequest_ToString_ShouldNeverShowThePassword),
            ("TraefikParse_WhenEmpty_ShouldGiveNoRoute", TraefikParse_WhenEmpty_ShouldGiveNoRoute),
            ("""TraefikTarget_ShouldGiveHostAndPort ("http://172.21.0.54:3000", "172.21.0.54:3000")""", () => TraefikTarget_ShouldGiveHostAndPort("http://172.21.0.54:3000", "172.21.0.54:3000")),
            ("""TraefikTarget_ShouldGiveHostAndPort ("http://172.21.0.55", "172.21.0.55:80")""", () => TraefikTarget_ShouldGiveHostAndPort("http://172.21.0.55", "172.21.0.55:80")),
            ("""TraefikTarget_ShouldGiveHostAndPort ("https://cloud.example.com/", "cloud.example.com:443")""", () => TraefikTarget_ShouldGiveHostAndPort("https://cloud.example.com/", "cloud.example.com:443")),
            ("""TraefikTarget_ShouldGiveHostAndPort ("pas une url", "pas une url")""", () => TraefikTarget_ShouldGiveHostAndPort("pas une url", "pas une url")),
            ("ViewRows_WhenSitesAreGrouped_ShouldGiveOneRowPerNameWithItsOwnServer", ViewRows_WhenSitesAreGrouped_ShouldGiveOneRowPerNameWithItsOwnServer),
            ("ViewSort_WhenSortedByTarget_ShouldOrderAddressesAsNumbers", ViewSort_WhenSortedByTarget_ShouldOrderAddressesAsNumbers),
            ("ViewMatches_WhenSearching_ShouldLookInNameServerVmAndApplication", ViewMatches_WhenSearching_ShouldLookInNameServerVmAndApplication),
            ("ViewIsPublic_WhenNoteOrNames_ShouldPickTheEntry", ViewIsPublic_WhenNoteOrNames_ShouldPickTheEntry),
            ("ViewIsLarge_WhenAboveTheThreshold_ShouldCollapse", ViewIsLarge_WhenAboveTheThreshold_ShouldCollapse),
            ("ViewRows_WhenTwoRoutesShareHostAndTarget_ShouldGiveUniqueKeys", ViewRows_WhenTwoRoutesShareHostAndTarget_ShouldGiveUniqueKeys),
            ("ViewGroups_WhenAProxyNeedsSetup_ShouldListItLikeTheGraphicView", ViewGroups_WhenAProxyNeedsSetup_ShouldListItLikeTheGraphicView));

        ReverseProxyReadingDto Reading(string note, bool letsEncrypt, params ReverseProxySiteDto[] sites) => new()
        {
            Proxy = new ReverseProxyDto { Id = "p1", Name = "reverse-proxy", Address = "http://192.0.2.10:8080", Note = note }, State = ReverseProxyReadState.Read,
            Sites = sites, LetsEncrypt = letsEncrypt, ApiOpen = true
        };

        void ViewRows_WhenSitesAreGrouped_ShouldGiveOneRowPerNameWithItsOwnServer()
        {
            var sites = ReverseProxySites.Group([
                new ProxyRoute("terrakube.example.com", "terrakube-ui", ["10.0.110.41:3000"]),
                new ProxyRoute("api-terrakube.example.com", "terrakube-api", ["10.0.110.41:8080"]),
                new ProxyRoute("uptime.example.com", "uptime-kuma", ["172.21.0.42:3001"], Tls: false)
            ]);
            var vm = new ReverseProxyTargetVmDto { DatacenterId = "dc1", VmId = 101, Name = "terrakube-01" };
            var reading = Reading("public", true, [.. sites.Select(s => s.Host.StartsWith("terrakube", StringComparison.Ordinal) ? s with { TargetVm = vm } : s)]);

            var rows = ReverseProxyView.Rows(reading);
            var unread = ReverseProxyView.Rows(reading with { State = ReverseProxyReadState.NoAccess });

            Assert.Multiple(() =>
            {
                Assert.That(rows.Select(r => (r.Host, r.Target)), Is.EqualTo(new[]
                {
                    ("terrakube.example.com", "10.0.110.41:3000"), ("api-terrakube.example.com", "10.0.110.41:8080"), ("uptime.example.com", "172.21.0.42:3001")
                }), "le nom réuni garde son propre port");
                Assert.That(rows[1].Vm, Is.EqualTo(vm), "même IP : même VM");
                Assert.That(rows.Select(r => r.Tls), Is.EqualTo(new[] { ReverseProxyTls.LetsEncrypt, ReverseProxyTls.LetsEncrypt, ReverseProxyTls.None }));
                Assert.That(ReverseProxyView.TlsOf(true, false), Is.EqualTo(ReverseProxyTls.Https));
                Assert.That(rows.All(r => r.ApiOpen && r.ProxyName == "reverse-proxy"), Is.True, "État = celui du proxy");
                Assert.That(unread, Is.Empty, "proxy illisible : aucune ligne");
                Assert.That(ReverseProxyView.SiteCount(reading), Is.EqualTo(3));
                Assert.That(ReverseProxyView.ApplicationCount(rows), Is.EqualTo(2));
            });
        }

        // The List view shows the same proxies as the graphical view, including those to configure.
        void ViewGroups_WhenAProxyNeedsSetup_ShouldListItLikeTheGraphicView()
        {
            var site = ReverseProxySites.Group([new ProxyRoute("a.example.com", "app", ["10.0.100.1:80"])])[0];
            var read = Reading("", false, site);
            var noAccess = new ReverseProxyReadingDto
            {
                Proxy = new ReverseProxyDto { Id = "p2", Name = "ha-dmz", Address = "192.0.2.11", Kind = ReverseProxyKind.HaProxy },
                State = ReverseProxyReadState.NoAccess, Error = "Permission denied"
            };
            var page = new ReverseProxyPageDto { Proxies = [read, noAccess] };
            var rows = ReverseProxyView.Rows(page);

            var all = ReverseProxyView.Groups(page, rows);
            var searched = ReverseProxyView.Groups(page, rows.Where(r => r.Host == "a.example.com").ToList(), rowFilter: true);
            var onlyHa = ReverseProxyView.Groups(page, rows, new HashSet<string> { "p2" });

            Assert.Multiple(() =>
            {
                Assert.That(all.Select(g => g.Reading.Proxy.Id), Is.EqualTo(page.Proxies.Select(p => p.Proxy.Id)), "même ensemble que la vue graphique");
                Assert.That(all[1].Rows, Is.Empty, "proxy à configurer : en-tête sans ligne");
                Assert.That(ReverseProxyView.NeedsSetup(all[1].Reading), Is.True);
                Assert.That(ReverseProxyView.NeedsSetup(all[0].Reading), Is.False);
                Assert.That(searched.Select(g => g.Reading.Proxy.Id), Is.EqualTo(new[] { "p1" }), "filtre de lignes actif : sans ligne, sans en-tête");
                Assert.That(onlyHa.Select(g => g.Reading.Proxy.Id), Is.EqualTo(new[] { "p2" }), "filtre Proxy");
            });
        }

        void ViewRows_WhenTwoRoutesShareHostAndTarget_ShouldGiveUniqueKeys()
        {
            // HAProxy: bk_app in http and bk_app_ssl in https, same name, same server; two identical @key broke the page.
            var sites = ReverseProxySites.Group([
                new ProxyRoute("app.example.com", "bk_app", ["10.0.0.5:80"], Tls: false),
                new ProxyRoute("app.example.com", "bk_app_ssl", ["10.0.0.5:80"])
            ]);
            var rows = ReverseProxyView.Rows(Reading("", false, [.. sites]));

            Assert.Multiple(() =>
            {
                Assert.That(rows, Has.Count.EqualTo(2));
                Assert.That(rows.Select(r => r.Key).Distinct().Count(), Is.EqualTo(2), "une clé par ligne");
                Assert.That(ReverseProxyView.Rows(Reading("", false, [.. sites])).Select(r => r.Key), Is.EqualTo(rows.Select(r => r.Key)), "clé stable d'une lecture à l'autre");
            });
        }

        void ViewSort_WhenSortedByTarget_ShouldOrderAddressesAsNumbers()
        {
            var site = new ReverseProxySiteDto();
            ReverseProxyLine Row(string host, string target, string? vm = null) =>
                new("p1", "dmz", host, [target], vm is null ? null : new ReverseProxyTargetVmDto { DatacenterId = "dc1", Name = vm }, "App", ReverseProxyTls.Https, false, site);
            var rows = new[] { Row("b.test", "10.0.0.10:80", "vm-b"), Row("a.test", "10.0.0.9:443"), Row("", "10.0.0.2:80", "vm-c"), Row("c.test", "10.0.0.9:80", "vm-a") };

            Assert.Multiple(() =>
            {
                Assert.That(ReverseProxyView.Sort(rows, ReverseProxySort.Target, false).Select(r => r.Target),
                    Is.EqualTo(new[] { "10.0.0.2:80", "10.0.0.9:80", "10.0.0.9:443", "10.0.0.10:80" }));
                Assert.That(ReverseProxyView.Sort(rows, ReverseProxySort.Site, false).Select(r => r.Host), Is.EqualTo(new[] { "a.test", "b.test", "c.test", "" }),
                    "le serveur par défaut en dernier");
                Assert.That(ReverseProxyView.Sort(rows, ReverseProxySort.Site, true)[0].Host, Is.EqualTo(""));
                Assert.That(ReverseProxyView.Sort(rows, ReverseProxySort.Vm, false).Select(r => r.Vm?.Name), Is.EqualTo(new[] { "vm-a", "vm-b", "vm-c", null }),
                    "sans VM en dernier");
            });
        }

        void ViewMatches_WhenSearching_ShouldLookInNameServerVmAndApplication()
        {
            var row = new ReverseProxyLine("p1", "reverse-proxy", "git.example.org", ["172.21.1.21:3000"],
                new ReverseProxyTargetVmDto { DatacenterId = "dc1", Name = "forgejo-01" }, "Forgejo", ReverseProxyTls.LetsEncrypt, true, new ReverseProxySiteDto());
            Assert.Multiple(() =>
            {
                Assert.That(ReverseProxyView.Matches(row, null), Is.True);
                Assert.That(ReverseProxyView.Matches(row, "FORGEJO-01"), Is.True, "VM, sans casse");
                Assert.That(ReverseProxyView.Matches(row, "172.21.1.21"), Is.True, "IP");
                Assert.That(ReverseProxyView.Matches(row, "reverse forgejo"), Is.True, "tous les mots");
                Assert.That(ReverseProxyView.Matches(row, "nextcloud"), Is.False);
            });
        }

        void ViewIsPublic_WhenNoteOrNames_ShouldPickTheEntry()
        {
            var publicSites = new ReverseProxySiteDto { Host = "git.example.org" };
            var localSites = new ReverseProxySiteDto { Host = "wiki.wilco.local" };
            Assert.Multiple(() =>
            {
                Assert.That(ReverseProxyView.IsPublic(Reading("public", false, localSites)), Is.True, "le mot noté l'emporte");
                Assert.That(ReverseProxyView.IsPublic(Reading("interne", false, publicSites)), Is.False);
                Assert.That(ReverseProxyView.IsPublic(Reading("", false, publicSites)), Is.True, "nom public");
                Assert.That(ReverseProxyView.IsPublic(Reading("", false, localSites)), Is.False, "nom en .local");
            });
        }

        void ViewIsLarge_WhenAboveTheThreshold_ShouldCollapse()
        {
            var site = new ReverseProxySiteDto { Host = "terrakube.test", Members = [new ReverseProxyRouteDto { Host = "api.terrakube.test" }] };
            var reading = Reading("", false, [.. Enumerable.Repeat(site, 6)]);
            Assert.Multiple(() =>
            {
                Assert.That(ReverseProxyView.IsLarge(reading, 12), Is.False, "12 sites : groupes ouverts");
                Assert.That(ReverseProxyView.IsLarge(reading, 11), Is.True);
            });
        }


        void Group_WhenSitesShareAServerAndAName_ShouldMergeThemUnderTheApplication()
        {
            var sites = ReverseProxySites.Group([
                new ProxyRoute("uptime.example.net", "uptime-kuma", ["172.21.0.42:3001"]),
                new ProxyRoute("api-terrakube.example.com", "terrakube-api", ["10.0.110.41:8080"]),
                new ProxyRoute("terrakube.example.com", "terrakube-ui", ["10.0.110.41:3000"]),
                new ProxyRoute("registry-terrakube.example.com", "terrakube-registry", ["10.0.110.41:8075"]),
                new ProxyRoute("dex-terrakube.example.com", "terrakube-dex", ["10.0.110.41:5556"]),
                new ProxyRoute("forgejo.example.com", "forgejo", ["172.21.0.54:3000"]),
                new ProxyRoute("grafana.example.com", "grafana", ["10.0.110.41:3001"]),
                new ProxyRoute("", "bk_default", ["10.0.100.60:80"]),
                new ProxyRoute("", "bk_refus", []),
                new ProxyRoute("wilco.example.com", "site-a", ["198.51.100.2:8443"]),
                new ProxyRoute("labo-wilco.example.com", "site-b", ["198.51.100.2:8082"])
            ]);

            var terrakube = sites.Single(s => s.Host == "terrakube.example.com");
            Assert.That(sites.Where(s => s.Host.Contains("wilco", StringComparison.Ordinal)).Select(s => (s.Host, s.Application, s.Members.Count)),
                Is.EqualTo(new[] { ("labo-wilco.example.com", "Site B", 0), ("wilco.example.com", "Site A", 0) }), "même serveur, autre application : sa case");
            sites = [.. sites.Where(s => !s.Host.Contains("wilco", StringComparison.Ordinal))];
            Assert.Multiple(() =>
            {
                Assert.That(sites.Select(s => s.Host), Is.EqualTo(new[] { "forgejo.example.com", "grafana.example.com", "terrakube.example.com", "uptime.example.net", "" }),
                    "même serveur mais autre nom (grafana) : sa case ; par défaut en dernier ; refus omis");
                Assert.That(terrakube.Application, Is.EqualTo("Terrakube"));
                Assert.That(terrakube.Targets, Is.EqualTo(new[] { "10.0.110.41:3000" }));
                Assert.That(terrakube.Others, Is.EqualTo(new[] { "api", "dex", "registry" }));
                Assert.That(terrakube.OtherHosts, Is.EqualTo(new[] { "api-terrakube.example.com", "dex-terrakube.example.com", "registry-terrakube.example.com" }));
                Assert.That(sites.Single(s => s.Host.StartsWith("uptime", StringComparison.Ordinal)).Application, Is.EqualTo("Uptime Kuma"));
            });
        }

        void WithVms_WhenTheFirstTargetIsAVmAddress_ShouldLinkItUnlessTheAddressIsShared()
        {
            var sites = new[]
            {
                new ReverseProxySiteDto { Host = "a.test", Targets = ["172.21.0.54:3000", "172.21.0.99:3000"] },
                new ReverseProxySiteDto { Host = "b.test", Targets = ["172.21.0.7:80"] },
                new ReverseProxySiteDto { Host = "c.test", Targets = ["172.21.0.8:80"] }
            };
            var guests = new[]
            {
                ("dc1", new GuestServicesDto { VmId = 101, Name = "forgejo", Address = "172.21.0.54" }),
                ("dc1", new GuestServicesDto { VmId = 102, Name = "x", Address = "172.21.0.7" }),
                ("dc2", new GuestServicesDto { VmId = 202, Name = "y", Address = "172.21.0.7" })
            };

            var linked = ReverseProxySites.WithVms(sites, guests);

            Assert.Multiple(() =>
            {
                Assert.That(linked[0].TargetVm, Is.EqualTo(new ReverseProxyTargetVmDto { DatacenterId = "dc1", VmId = 101, Name = "forgejo" }));
                Assert.That(linked[1].TargetVm, Is.Null, "adresse portée par deux VM : personne");
                Assert.That(linked[2].TargetVm, Is.Null, "aucune VM");
            });
        }

        // A limited account only sees the sites of its VMs, nothing of the proxy or of the other sites.
        void ForScope_WhenThePersonHasSomeVms_ShouldShowOnlyTheSitesThatLeadToThem()
        {
            static ReverseProxyTargetVmDto Vm(int id) => new() { DatacenterId = "dc1", VmId = id };
            var mine = new ReverseProxySiteDto
            {
                Host = "app.test", Targets = ["10.0.0.1:80", "10.0.0.7:80"], TargetVm = Vm(101), Others = ["api", "admin"], OtherHosts = ["api.app.test", "admin.app.test"],
                Members = [new() { Host = "api.app.test", Targets = ["10.0.0.1:81", "10.0.0.8:81"] }, new() { Host = "admin.app.test", Targets = ["10.0.0.9:80"] }]
            };
            ReverseProxyReadingDto Reading(string id, params ReverseProxySiteDto[] sites) => new()
            {
                Proxy = new ReverseProxyDto { Id = id, Name = id, Address = "192.0.2.10", Username = "wilco", Note = "dmz" },
                Sites = sites, Domains = ["test", "other.example"], OpenPorts = [80, 443], ApiOpen = true, Error = "x"
            };

            var seen = ReverseProxySites.ForScope(
                [Reading("p1", mine, new ReverseProxySiteDto { Host = "secret.test", TargetVm = Vm(102) }, new ReverseProxySiteDto { Host = "nas.test" }), Reading("p2", new ReverseProxySiteDto { Host = "x.test", TargetVm = Vm(102) })],
                (dc, vm) => dc == "dc1" && vm == 101);

            Assert.Multiple(() =>
            {
                Assert.That(seen.Select(r => r.Proxy.Id), Is.EqualTo(new[] { "p1" }), "proxy sans site à lui : caché");
                Assert.That(seen[0].Sites.Select(s => s.Host), Is.EqualTo(new[] { "app.test" }));
                Assert.That(seen[0].Sites[0].Members.Select(m => m.Host), Is.EqualTo(new[] { "api.app.test" }), "membre servi par un autre serveur : retiré");
                Assert.That(seen[0].Sites[0].Others, Is.EqualTo(new[] { "api" }));
                // A 2nd destination server (load balancing) is another VM, never shown.
                Assert.That(seen[0].Sites[0].Targets, Is.EqualTo(new[] { "10.0.0.1:80" }), "serveur d'ailleurs du site : retiré");
                Assert.That(seen[0].Sites[0].Members[0].Targets, Is.EqualTo(new[] { "10.0.0.1:81" }), "serveur d'ailleurs d'un membre : retiré");
                Assert.That((seen[0].Proxy.Address, seen[0].Proxy.Username, seen[0].Proxy.Note), Is.EqualTo(("", (string?)null, (string?)null)));
                Assert.That((seen[0].Domains.Count, seen[0].OpenPorts.Count, seen[0].ApiOpen, seen[0].Error), Is.EqualTo((0, 0, false, (string?)null)));
            });
        }

        void TraefikParse_WhenRoutersAndServices_ShouldGiveHostsWithTheirServerAddresses()
        {
            var reading = TraefikConfig.Parse(Routers, Services);

            Assert.Multiple(() =>
            {
                Assert.That(reading.LetsEncrypt, Is.True);
                Assert.That(reading.Routes.Count(r => r.Host == "forgejo.example.com"), Is.EqualTo(1), "entrées 80 et 443 : un site");
                Assert.That(reading.Routes.Single(r => r.Host == "forgejo.example.com"), Is.EqualTo(reading.Routes[0]));
                Assert.That(reading.Routes[0].Targets, Is.EqualTo(new[] { "172.21.0.54:3000" }));
                Assert.That(reading.Routes[0].Service, Is.EqualTo("forgejo"), "fournisseur retiré");
                Assert.That(reading.Routes.Where(r => r.Service == "cloud").Select(r => r.Host), Is.EqualTo(new[] { "a.example.com", "b.example.com", "c.example.com" }));
                Assert.That(reading.Routes.First(r => r.Service == "cloud").Targets, Is.EqualTo(new[] { "10.0.0.5:443", "10.0.0.6:8080" }), "port du schéma");
                Assert.That(reading.Routes.Single(r => r.Service == "split").Targets, Is.EqualTo(new[] { "10.0.1.1:80", "10.0.1.2:80" }), "services pondérés");
                Assert.That(reading.Routes.Any(r => r.Host.Contains("broken", StringComparison.Ordinal) || r.Host == ".+"), Is.False, "désactivé, interne : pas de site");
                Assert.That(reading.Routes.Any(r => r.Service == "web"), Is.False, "routeur sans nom");
            });
        }

        void HaproxyParse_WhenFrontendsUseHostAcls_ShouldGiveEachNameItsBackendServers()
        {
            var routes = HaproxyConfig.Parse(HaProxy);

            Assert.Multiple(() =>
            {
                Assert.That(routes.Single(r => r.Host == "grafana.example.com"), Is.EqualTo(routes.Single(r => r.Service == "bk_grafana")));
                Assert.That(routes.Single(r => r.Host == "grafana.example.com").Targets, Is.EqualTo(new[] { "10.0.100.61:3000" }));
                Assert.That(routes.Where(r => r.Service == "bk_wiki").Select(r => r.Host),
                    Is.EquivalentTo(new[] { "wiki.example.com", "docs.example.com", "encyclo.example.com" }), "acl à plusieurs noms, branche « || » et acl anonyme");
                Assert.That(routes.Single(r => r.Host == "wiki.example.com").Targets, Is.EqualTo(new[] { "10.0.100.62:80", "10.0.100.65:80" }), "préfixe ipv4@ retiré");
                Assert.That(routes.Single(r => r.Service == "bk_apps").Host, Is.EqualTo("*.apps.example.com"), "fin de nom : joker");
                Assert.That(routes.Any(r => r.Service is "bk_api" or "bk_secret" or "bk_blocked"), Is.False, "ni chemin seul, ni unless, ni acl niée");
                Assert.That(routes.Single(r => r.Service == "bk_default").Host, Is.Empty, "serveur par défaut");
                Assert.That(routes.Single(r => r.Service == "mqtt") is { Host: "", Targets: ["10.0.100.80:1883"] }, Is.True, "listen sans acl : par défaut");
                Assert.That(routes.Any(r => r.Service == "stats"), Is.False, "listen sans serveur");
            });
        }

        void HaproxyParse_WhenTheHostFetchTakesAnOccurrenceOrAConverter_ShouldStillReadTheHost()
        {
            const string config = """
                                  frontend https_in
                                      bind *:443
                                      acl h1 hdr(host,1) -i one.example.test
                                      acl h2 req.hdr(host,1) -i two.example.test
                                      acl h3 req.hdr(host),lower -i three.example.test
                                      use_backend bk_one if h1
                                      use_backend bk_two if h2
                                      use_backend bk_three if h3
                                  backend bk_one
                                      server s1 192.0.2.1:80
                                  backend bk_two
                                      server s2 192.0.2.2:80
                                  backend bk_three
                                      server s3 192.0.2.3:80
                                  """;

            var routes = HaproxyConfig.Parse(config);

            Assert.That(routes.Select(r => (r.Host, r.Service)), Is.EquivalentTo(new[]
            {
                ("one.example.test", "bk_one"), ("two.example.test", "bk_two"), ("three.example.test", "bk_three")
            }), "hdr(host,1), req.hdr(host,1) et un convertisseur après la parenthèse sont lus comme des règles d'hôte");
        }

        void Group_WhenTwoNamesServeTheSameBackend_ShouldShowOneSite()
        {
            var sites = ReverseProxySites.Group([
                new ProxyRoute("wiki.example.com", "bk_bookstack", ["10.0.100.62:80"]),
                new ProxyRoute("docs.example.com", "bk_bookstack", ["10.0.100.62:80"])
            ]);

            Assert.That(sites, Has.Count.EqualTo(1));
            Assert.Multiple(() =>
            {
                Assert.That(sites[0].Host, Is.EqualTo("docs.example.com"));
                Assert.That(sites[0].Others, Is.EqualTo(new[] { "wiki" }));
                Assert.That(sites[0].Application, Is.EqualTo("Bookstack"));
            });
        }

        void KeyPreview_WhenKeyIsLong_ShouldKeepStartAndEndWithoutEllipsis()
        {
            var key = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOabcdefghijklmnopqrstuvwxyz0123456789 wilco@host";
            var preview = ReverseProxySites.KeyPreview(key);

            Assert.Multiple(() =>
            {
                Assert.That(preview, Does.StartWith("ssh-ed25519 AAAAC3NzaC1lZDI1NT").And.EndWith("789 wilco@host"));
                Assert.That(preview, Does.Not.Contain("…").And.Not.Contain("..."));
                Assert.That(ReverseProxySites.KeyPreview("ssh-ed25519 AAAA host"), Is.EqualTo("ssh-ed25519 AAAA host"));
            });
        }

        void HaproxyParse_WhenEmptyOrNull_ShouldGiveNoRoute()
        {
            Assert.Multiple(() =>
            {
                Assert.That(HaproxyConfig.Parse(null), Is.Empty);
                Assert.That(HaproxyConfig.Parse("# rien\n\n"), Is.Empty);
            });
        }

        void HostAndApiPort_ShouldReadTheAddress(string address, string host, int? port)
        {
            Assert.Multiple(() =>
            {
                Assert.That(ReverseProxySites.Host(address), Is.EqualTo(host));
                Assert.That(ReverseProxySites.ApiPort(address), Is.EqualTo(port));
            });
        }

        void Domains_ShouldGiveTheMostServedFirst()
        {
            var domains = ReverseProxySites.Domains([
                new ProxyRoute("a.example.com", "a", []), new ProxyRoute("b.example.com", "b", []), new ProxyRoute("uptime.example.net", "u", []),
                new ProxyRoute("*.apps.example.com", "x", []), new ProxyRoute("{sub:[a-z]+}.example.com", "y", []), new ProxyRoute("", "z", [])
            ]);

            Assert.That(domains, Is.EqualTo(new[] { "*.example.com", "*.example.net" }));
        }

        void HaproxyTokens_WhenQuotesAndComment_ShouldKeepQuotedWordsAndDropTheComment() =>
            Assert.That(HaproxyConfig.Tokens("  http-request set-header X-Note \"deux mots\" # commentaire"),
                Is.EqualTo(new[] { "http-request", "set-header", "X-Note", "deux mots" }));

        void SiteUrl_WhenTheHostIsAPlainName_ShouldOpenItInHttps(string host, string? expected)
        {
            Assert.That(ReverseProxySites.SiteUrl(host), Is.EqualTo(expected));
        }

        void SiteUrl_WhenTheRouterHasNoTls_ShouldOpenItInHttp()
        {
            const string routers = """
                [{"service":"a","provider":"file","rule":"Host(`plain.example.com`)","entryPoints":["web"]},
                 {"service":"b","provider":"file","rule":"Host(`secure.example.com`)","entryPoints":["web"]},
                 {"service":"b","provider":"file","rule":"Host(`secure.example.com`)","entryPoints":["websecure"],"tls":{}}]
                """;
            var sites = ReverseProxySites.Group(TraefikConfig.Parse(routers, null).Routes);

            Assert.Multiple(() =>
            {
                Assert.That(ReverseProxySites.SiteUrl(sites.Single(s => s.Host == "plain.example.com").Host, sites.Single(s => s.Host == "plain.example.com").Tls),
                    Is.EqualTo("http://plain.example.com/"));
                Assert.That(sites.Single(s => s.Host == "secure.example.com").Tls, Is.True);
            });
        }

        void TargetHost_WhenTheTargetCarriesAPort_ShouldKeepTheAddress(string target, string expected)
        {
            Assert.That(ReverseProxySites.TargetHost(target), Is.EqualTo(expected));
        }

        void Application_ShouldCleanTheServiceName(string service, string expected) =>
            Assert.That(ReverseProxySites.Application(service), Is.EqualTo(expected));

        void ReverseProxyRequest_ToString_ShouldNeverShowThePassword() =>
            Assert.That(new ReverseProxyRequest { Name = "Traefik", Username = "admin", Secret = "s3cret" }.ToString(), Does.Not.Contain("s3cret").And.Contain("***"));

        void TraefikParse_WhenEmpty_ShouldGiveNoRoute() => Assert.That(TraefikConfig.Parse("[]", null).Routes, Is.Empty);

        void TraefikTarget_ShouldGiveHostAndPort(string url, string expected) => Assert.That(TraefikConfig.Target(url), Is.EqualTo(expected));
    }

    private const string Routers = """
                                   [
                                     {"entryPoints":["websecure"],"service":"forgejo","rule":"Host(`forgejo.example.com`)","tls":{"certResolver":"letsencrypt"},"status":"enabled","name":"forgejo@file","provider":"file"},
                                     {"entryPoints":["web"],"service":"forgejo@file","rule":"Host(`forgejo.example.com`)","status":"enabled","name":"forgejo-http@file","provider":"file"},
                                     {"service":"cloud@docker","rule":"Host(`a.example.com`, `B.example.com`) || Host(\"c.example.com\")","status":"enabled","name":"cloud@docker","provider":"docker"},
                                     {"service":"split","rule":"Host(`split.example.com`)","status":"enabled","name":"split@file","provider":"file"},
                                     {"service":"noop@internal","rule":"HostRegexp(`.+`)","status":"enabled","name":"redirect@file","provider":"file"},
                                     {"service":"api@internal","rule":"PathPrefix(`/api`)","status":"enabled","name":"api@internal","provider":"internal"},
                                     {"service":"web","rule":"PathPrefix(`/`)","status":"enabled","name":"catchall@file","provider":"file"},
                                     {"service":"broken","rule":"Host(`broken.example.com`)","status":"disabled","name":"broken@file","provider":"file"}
                                   ]
                                   """;

    private const string Services = """
                                    [
                                      {"loadBalancer":{"servers":[{"url":"http://172.21.0.54:3000"}]},"name":"forgejo@file","provider":"file"},
                                      {"loadBalancer":{"servers":[{"url":"https://10.0.0.5"},{"url":"http://10.0.0.6:8080"}]},"name":"cloud@docker","provider":"docker"},
                                      {"weighted":{"services":[{"name":"blue","weight":3},{"name":"green@file","weight":1}]},"name":"split@file","provider":"file"},
                                      {"loadBalancer":{"servers":[{"url":"http://10.0.1.1:80"}]},"name":"blue@file","provider":"file"},
                                      {"loadBalancer":{"servers":[{"url":"http://10.0.1.2:80"}]},"name":"green@file","provider":"file"},
                                      {"name":"api@internal","provider":"internal"}
                                    ]
                                    """;
}
