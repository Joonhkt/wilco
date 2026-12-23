using System.Net;
using System.Text;
using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Wilco.FakePve;

namespace Wilco.Api.Tests.FakePve;

/// <summary>
///     Fake firewalls and fake UniFi controller of the fake services, in the real format and read by the parsing cores: the demo has one
///     down tunnel on each box, and wrong keys or accounts are refused as by the real box.
/// </summary>
[TestFixture]
public sealed class FakeNetworkAppliancesTests
{
    private readonly FakeNetworkOptions _Options = new();
    private WebApplication _App = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _App = FakeServicesApp.Build(new FakeServicesOptions { SmtpPort = -1 }, configure: builder => builder.WebHost.UseTestServer());
        await _App.StartAsync();
        _Client = _App.GetTestServer().CreateClient();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _App.DisposeAsync();
    }

    private async Task<(HttpStatusCode Status, string Body)> GetAsync(string url, string? header = null, string? value = null, string? cookie = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (header is not null)
            request.Headers.TryAddWithoutValidation(header, value);
        if (cookie is not null)
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
        using var response = await _Client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static JsonElement Json(string body) => JsonDocument.Parse(body).RootElement.Clone();

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("Appliances_WhenLiveDemo_ShouldHaveEveryTunnelUpButLilleNegotiating", Appliances_WhenLiveDemo_ShouldHaveEveryTunnelUpButLilleNegotiating),
            ("Unifi_ShouldPageDevicesAndClientsAndRefuseAMissingKey", Unifi_ShouldPageDevicesAndClientsAndRefuseAMissingKey),
            ("Stormshield_ShouldRequireTheBase64LoginThenTheSession", Stormshield_ShouldRequireTheBase64LoginThenTheSession),
            ("PfSense_ShouldAnswerLikePfSenseRestApiAndHaveTheMetzTunnelDown", PfSense_ShouldAnswerLikePfSenseRestApiAndHaveTheMetzTunnelDown),
            ("StrongSwan_ShouldRefuseSwanctlWithoutSudoForANonRootAccount", StrongSwan_ShouldRefuseSwanctlWithoutSudoForANonRootAccount));

        async Task Appliances_WhenLiveDemo_ShouldHaveEveryTunnelUpButLilleNegotiating()
        {
            var options = new FakeNetworkOptions { LiveDemo = true };
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            await using var app = builder.Build();
            FakeNetworkAppliances.Map(app, options);
            await app.StartAsync();
            using var client = app.GetTestServer().CreateClient();

            async Task<JsonElement> ReadAsync(string url, string? header = null, string? value = null)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (header is not null)
                    request.Headers.TryAddWithoutValidation(header, value);
                using var response = await client.SendAsync(request);
                return Json(await response.Content.ReadAsStringAsync());
            }

            var pfSense = FirewallParsers.PfSense(await ReadAsync("/pfsense/api/v2/vpn/ipsec/phase1s", "X-API-Key", options.PfSenseKey),
                await ReadAsync("/pfsense/api/v2/vpn/ipsec/phase2s", "X-API-Key", options.PfSenseKey),
                await ReadAsync("/pfsense/api/v2/status/ipsec/sas", "X-API-Key", options.PfSenseKey));
            var sas = await ReadAsync($"/strongswan/ssh?host=fw-metz&user=root&command={Uri.EscapeDataString("swanctl --list-sas")}");
            var conns = await ReadAsync($"/strongswan/ssh?host=fw-metz&user=root&command={Uri.EscapeDataString("swanctl --list-conns")}");
            var swan = FirewallParsers.Swanctl(sas.GetProperty("output").GetString()!, conns.GetProperty("output").GetString());
            var site = UnifiParsers.Site(await ReadAsync("/unifi/proxy/network/integration/v1/sites", "X-API-KEY", options.UnifiKey), "default")!.Value;
            var vpns = UnifiParsers.Vpns(await ReadAsync($"/unifi/proxy/network/integration/v1/sites/{site.Id}/vpn/site-to-site-tunnels", "X-API-KEY", options.UnifiKey),
                UnifiParsers.ConfiguredVpns(await ReadAsync("/unifi/proxy/network/api/s/default/rest/networkconf", "X-API-KEY", options.UnifiKey)));

            Assert.Multiple(() =>
            {
                Assert.That(pfSense.Select(t => (t.Description, t.State)), Is.EquivalentTo(new[]
                {
                    ("Paris", TunnelState.Up), ("Metz", TunnelState.Up), ("Bureau Nantes", TunnelState.Up), ("Lille", TunnelState.Connecting)
                }));
                Assert.That(swan.Select(t => (t.Name, t.State)), Is.EquivalentTo(new[]
                {
                    ("metz-paris", TunnelState.Up), ("metz-lyon", TunnelState.Up), ("client-acme", TunnelState.Up)
                }));
                Assert.That(vpns.Select(v => (v.Name, v.State)), Is.EquivalentTo(new[] { ("Paris ⇄ Lyon", TunnelState.Up), ("Paris ⇄ Metz", TunnelState.Up) }));
            });
        }

        async Task Unifi_ShouldPageDevicesAndClientsAndRefuseAMissingKey()
        {
            var (refused, _) = await GetAsync("/unifi/proxy/network/integration/v1/sites");
            var sites = Json((await GetAsync("/unifi/proxy/network/integration/v1/sites", "X-API-KEY", _Options.UnifiKey)).Body);
            var site = UnifiParsers.Site(sites, "default")!.Value;
            var firstPage = Json((await GetAsync($"/unifi/proxy/network/integration/v1/sites/{site.Id}/clients?offset=0&limit=4", "X-API-KEY", _Options.UnifiKey)).Body);
            var devices = UnifiParsers.Devices(Json((await GetAsync($"/unifi/proxy/network/integration/v1/sites/{site.Id}/devices", "X-API-KEY", _Options.UnifiKey)).Body));
            var vpns = Json((await GetAsync($"/unifi/proxy/network/integration/v1/sites/{site.Id}/vpn/site-to-site-tunnels", "X-API-KEY", _Options.UnifiKey)).Body);
            var conf = Json((await GetAsync("/unifi/proxy/network/api/s/default/rest/networkconf", "X-API-KEY", _Options.UnifiKey)).Body);

            Assert.Multiple(() =>
            {
                Assert.That(refused, Is.EqualTo(HttpStatusCode.Unauthorized));
                Assert.That(UnifiParsers.Page(firstPage), Is.EqualTo((4, 6)));
                Assert.That(devices.Count(d => d.Kind == UnifiDeviceKind.Gateway), Is.EqualTo(1));
                Assert.That(devices.Single(d => !d.Online).Name, Is.EqualTo("ap-paris-bureau"));
                Assert.That(UnifiParsers.Vpns(vpns, UnifiParsers.ConfiguredVpns(conf)).Select(v => (v.Name, v.State)), Is.EquivalentTo(new[]
                {
                    ("Paris ⇄ Lyon", TunnelState.Up), ("Paris ⇄ Metz", TunnelState.Down)
                }));
            });
        }

        async Task Stormshield_ShouldRequireTheBase64LoginThenTheSession()
        {
            using var wrong = await _Client.PostAsync("/stormshield/auth/admin.html", Form("autre", "faux"));
            using var auth = await _Client.PostAsync("/stormshield/auth/admin.html", Form(_Options.StormshieldUser, _Options.StormshieldPassword));
            var cookie = auth.Headers.GetValues("Set-Cookie").First().Split(';')[0];
            using var loginRequest = new HttpRequestMessage(HttpMethod.Post, "/stormshield/api/auth/login") { Content = new FormUrlEncodedContent([KeyValuePair.Create("app", "sslclient")]) };
            loginRequest.Headers.TryAddWithoutValidation("Cookie", cookie);
            using var login = await _Client.SendAsync(loginRequest);
            var session = System.Xml.Linq.XDocument.Parse(await login.Content.ReadAsStringAsync()).Descendants("sessionid").Single().Value;
            var spd = await GetAsync($"/stormshield/api/command?sessionid={session}&cmd={Uri.EscapeDataString("MONITOR GETSPD")}", cookie: cookie);
            var sa = await GetAsync($"/stormshield/api/command?sessionid={session}&cmd={Uri.EscapeDataString("MONITOR GETSA")}", cookie: cookie);
            var noSession = await GetAsync($"/stormshield/api/command?sessionid=x&cmd=QUIT", cookie: cookie);

            var tunnels = FirewallParsers.Stormshield(spd.Body, sa.Body);
            var refusal = await wrong.Content.ReadAsStringAsync();
            Assert.Multiple(() =>
            {
                Assert.That(refusal, Does.Contain("AUTH_FAILED"));
                Assert.That(tunnels.Select(t => (t.Name, t.State)), Is.EquivalentTo(new[] { ("Paris", TunnelState.Up), ("Lyon", TunnelState.Down) }));
                Assert.That(noSession.Status, Is.EqualTo(HttpStatusCode.Unauthorized));
            });
        }

        async Task PfSense_ShouldAnswerLikePfSenseRestApiAndHaveTheMetzTunnelDown()
        {
            var (refused, refusal) = await GetAsync("/pfsense/api/v2/status/ipsec/sas", "X-API-Key", "mauvaise");
            var p1 = await GetAsync("/pfsense/api/v2/vpn/ipsec/phase1s", "X-API-Key", _Options.PfSenseKey);
            var p2 = await GetAsync("/pfsense/api/v2/vpn/ipsec/phase2s", "X-API-Key", _Options.PfSenseKey);
            var sas = await GetAsync("/pfsense/api/v2/status/ipsec/sas", "X-API-Key", _Options.PfSenseKey);

            var tunnels = FirewallParsers.PfSense(Json(p1.Body), Json(p2.Body), Json(sas.Body));
            Assert.Multiple(() =>
            {
                Assert.That(refused, Is.EqualTo(HttpStatusCode.Unauthorized));
                Assert.That(refusal, Does.Contain("AUTH_FAILED"));
                Assert.That(tunnels.Select(t => (t.Description, t.State)), Is.EquivalentTo(new[]
                {
                    ("Paris", TunnelState.Up), ("Metz", TunnelState.Down), ("Bureau Nantes", TunnelState.Up)
                }));
            });
        }

        async Task StrongSwan_ShouldRefuseSwanctlWithoutSudoForANonRootAccount()
        {
            var plain = Json((await GetAsync($"/strongswan/ssh?host=fw-metz&user=wilco&command={Uri.EscapeDataString("swanctl --list-sas")}")).Body);
            var sudo = Json((await GetAsync($"/strongswan/ssh?host=fw-metz&user=wilco&command={Uri.EscapeDataString("sudo -n swanctl --list-sas")}")).Body);
            var conns = Json((await GetAsync($"/strongswan/ssh?host=fw-metz&user=root&command={Uri.EscapeDataString("swanctl --list-conns")}")).Body);
            var legacy = Json((await GetAsync($"/strongswan/ssh?host=fw-legacy&user=root&command={Uri.EscapeDataString("ipsec statusall")}")).Body);

            var tunnels = FirewallParsers.Swanctl(sudo.GetProperty("output").GetString()!, conns.GetProperty("output").GetString());
            Assert.Multiple(() =>
            {
                Assert.That(FirewallCommands.Refused(plain.GetProperty("exit").GetInt32(), plain.GetProperty("output").GetString()!), Is.True);
                Assert.That(tunnels.Select(t => (t.Name, t.State)), Is.EquivalentTo(new[]
                {
                    ("metz-paris", TunnelState.Connecting), ("client-acme", TunnelState.Up), ("metz-lyon", TunnelState.Down)
                }));
                Assert.That(FirewallParsers.IpsecStatusAll(legacy.GetProperty("output").GetString()!).Select(t => t.Name), Is.EquivalentTo(new[] { "metz-paris", "client-acme" }));
            });
        }
    }

    private static FormUrlEncodedContent Form(string user, string password) => new([
        KeyValuePair.Create("uid", Convert.ToBase64String(Encoding.UTF8.GetBytes(user))),
        KeyValuePair.Create("pswd", Convert.ToBase64String(Encoding.UTF8.GetBytes(password))), KeyValuePair.Create("app", "sslclient")
    ]);
}
