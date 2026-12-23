using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Clients;

/// <summary>
///     Connectors (Semaphore, Guacamole, Uptime Kuma, Gatus, Terrakube) that never answer: each page keeps its title on screen right
///     away, only its readings wait for the connector timeout; they block neither the registry nor the wall.
/// </summary>
[TestFixture]
public sealed class ConnecteursInjoignablesTests : Support.E2EPageTest
{
    private static readonly HttpClient _Http = new() { BaseAddress = new Uri((Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078").TrimEnd('/') + "/") };

    private static readonly string[] _Types = ["Semaphore", "Guacamole", "UptimeKuma", "Gatus", "Terrakube"];

    private static readonly string[] _StatusPages = ["main"];

    private TcpListener? _Silent;
    private readonly List<TcpClient> _Held = [];

    /// <summary>Server that accepts connections and never answers: on the network address (the loopback is refused to connectors).</summary>
    [SetUp]
    public async Task UnreachableConnectorsAsync()
    {
        var host = (await Dns.GetHostAddressesAsync(Dns.GetHostName())).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));
        if (host is null)
            Assert.Ignore("Pas d'adresse réseau locale pour un connecteur muet.");
        _Silent = new TcpListener(host, 0);
        _Silent.Start();
        _ = Task.Run(async () =>
        {
            while (true)
                _Held.Add(await _Silent.AcceptTcpClientAsync());
        });
        var url = $"http://{host}:{((IPEndPoint)_Silent.LocalEndpoint).Port}";
        foreach (var type in _Types)
        {
            using var saved = await _Http.PutAsJsonAsync("api/integrations/" + type, new
            {
                enabled = true, url, username = "svc", secret = "x", options = new { projectId = 1, statusPages = _StatusPages }
            });
            saved.EnsureSuccessStatusCode();
        }
    }

    [TearDown]
    public async Task ForgetConnectorsAsync()
    {
        foreach (var type in _Types)
            await _Http.PutAsJsonAsync("api/integrations/" + type, new { enabled = false, url = "", clearSecret = true });
        _Silent?.Stop();
        _Silent?.Dispose();
        foreach (var held in _Held.ToArray())
            held.Dispose();
    }

    [TestCase("/clients", "Clients")]
    [TestCase("/clients/alerts", "Alertes")]
    [TestCase("/clients/registry", "Registre des clients")]
    [TestCase("/clients/catalog", "Catalogue des opérations")]
    [TestCase("/certificates", "Certificats")]
    [TestCase("/integrations", "Intégrations")]
    [TestCase("/health", "Santé")]
    [TestCase("/lab/settings", "Réglages du labo")]
    [TestCase("/lab/all", "Tous les environnements")]
    public async Task Page_WhenEveryConnectorIsUnreachable_ShouldShowItsTitleAtOnce(string path, string title)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        await Page.GotoAsync(BaseUrl + path, new PageGotoOptions { WaitUntil = WaitUntilState.Commit });

        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = title, Level = 1 })).ToBeVisibleAsync(new() { Timeout = 2000 });
        TestContext.Out.WriteLine($"{path} : titre après {started.Elapsed.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} s");
        Assert.That(started.Elapsed, Is.LessThan(TimeSpan.FromSeconds(2)), "titre de " + path);
    }

    [Test]
    public async Task Registre_WhenSemaphoreIsUnreachable_ShouldListTheClientsWithoutWaitingForIt()
    {
        var started = DateTime.UtcNow;
        await GotoAsync("/clients/registry");

        // Empty registry: the import opens as soon as the list is read; the reading of Semaphore (silent, 5 s) no longer comes before it.
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Importer des clients" })).ToBeVisibleAsync(new() { Timeout = 4000 });
        TestContext.Out.WriteLine("liste lue après " + (DateTime.UtcNow - started).TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s");
        Assert.That(DateTime.UtcNow - started, Is.LessThan(TimeSpan.FromSeconds(3)));
    }

    [Test]
    public async Task ReglageDelai_ShouldDefaultToFiveSeconds()
    {
        var settings = await _Http.GetFromJsonAsync<System.Text.Json.JsonElement>("api/settings");
        var row = settings.GetProperty("data").EnumerateArray().First(s => s.GetProperty("key").GetString() == "clients.connecteurs.delai");

        Assert.That(row.GetProperty("default").ToString(), Is.EqualTo("5"));
    }
}
