using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Maintenance;

/// <summary>
///     Tools › Maintenance: "Test without changing anything" on a server and on the whole cluster gives a result and runs nothing;
///     no maintenance is in progress afterwards.
/// </summary>
[TestFixture]
public sealed class MaintenancePageTests : Support.E2EPageTest
{
    private readonly HttpClient _Http = new()
    {
        BaseAddress = new Uri((Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078").TrimEnd('/') + "/api/")
    };

    private (string Id, string Name) _Dc;
    private string _Node = "";

    [OneTimeSetUp]
    public async Task FindDatacenterAsync()
    {
        try
        {
            using var list = JsonDocument.Parse(await _Http.GetStringAsync("datacenters"));
            var dc = list.RootElement.GetProperty("data").EnumerateArray().FirstOrDefault();
            if (dc.ValueKind != JsonValueKind.Object)
                throw new IgnoreException("aucun datacenter sur la pile locale.");
            _Dc = (dc.GetProperty("id").GetString()!, dc.GetProperty("name").GetString()!);
            using var nodes = JsonDocument.Parse(await _Http.GetStringAsync($"datacenters/{_Dc.Id}/maintenance"));
            _Node = nodes.RootElement.GetProperty("data").EnumerateArray().First().GetProperty("node").GetString()!;
        }
        catch (HttpRequestException)
        {
            throw new IgnoreException("pile locale absente.");
        }
    }

    [OneTimeTearDown]
    public void Clean() => _Http.Dispose();

    [Test]
    public async Task Node_WhenTestedWithoutChanging_ShouldShowResultAndStartNothing()
    {
        await OpenAsync(_Node);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Tester sans rien changer" }).First.ClickAsync();

        var result = Page.GetByRole(AriaRole.Region, new() { Name = "Résultat du test" });
        await Expect(result).ToBeVisibleAsync(new() { Timeout = 60_000 });
        await Expect(result.Locator(".mw-sim-verdict")).Not.ToBeEmptyAsync();
        Assert.That(await ActiveJobsAsync(), Is.Empty, "le test ne lance aucune maintenance");
    }

    [Test]
    public async Task Cluster_WhenTestedWithoutChanging_ShouldShowResultAndStartNothing()
    {
        await OpenAsync("Tout le cluster");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Tester sans rien changer" }).First.ClickAsync();

        var result = Page.GetByRole(AriaRole.Region, new() { Name = "Résultat du test" });
        await Expect(result).ToBeVisibleAsync(new() { Timeout = 90_000 });
        await Expect(result.Locator(".mw-sim-verdict")).Not.ToBeEmptyAsync();
        Assert.That(await ActiveJobsAsync(), Is.Empty, "le test ne lance aucune maintenance");
    }

    // A VM with a local disk and no destination storage: "Run" is greyed out, so "Test without changing anything" does not say "It passes".
    [Test]
    public async Task Node_WhenALocalDiskVmHasNoArrivalStorage_ShouldBlockTheTestLikeLaunch()
    {
        await OpenAsync(_Node);
        var preview = await _Http.GetFromJsonAsync<JsonElement>($"datacenters/{_Dc.Id}/maintenance/{_Node}/preview?operations=Evacuate");
        Assert.That(preview.GetProperty("data").GetProperty("arrivalChoices").GetArrayLength(), Is.GreaterThan(0),
            "la pile locale doit avoir une VM à disque local sur ce serveur");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Tester sans rien changer" }).First.ClickAsync();

        var result = Page.GetByRole(AriaRole.Region, new() { Name = "Résultat du test" });
        await Expect(result).ToBeVisibleAsync(new() { Timeout = 60_000 });
        await Expect(result.Locator(".mw-sim-verdict")).ToContainTextAsync("stockage d'arrivée");
        await Expect(result.Locator(".mw-sim-verdict")).Not.ToContainTextAsync("Ça passe");
    }

    // Phone: the page title (breadcrumb) wraps, it is never cut by "…".
    [Test]
    public async Task Cluster_WhenOnAPhone_ShouldShowTheWholeTitle()
    {
        await Page.SetViewportSizeAsync(390, 800);
        await OpenAsync("Tout le cluster");

        var title = Page.Locator(".breadcrumb-item.active").First;
        await Expect(title).ToBeVisibleAsync();
        var cut = await title.EvaluateAsync<bool>("e => e.scrollWidth > e.clientWidth + 1 || getComputedStyle(e).whiteSpace === 'nowrap'");
        Assert.That(cut, Is.False, "le titre « Maintenance du datacenter » reste entier");
    }

    /// <summary>Opens the tool, chooses the datacenter then the server (or "The whole cluster").</summary>
    private async Task OpenAsync(string target)
    {
        await GotoAsync("/tools?tool=maintenance");
        var servers = Page.GetByRole(AriaRole.List, new() { Name = $"Serveurs de {_Dc.Name}" });
        await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.List, new() { Name = "Datacenters" }).GetByRole(AriaRole.Button)
            .Filter(new() { HasText = _Dc.Name }).First, servers);
        var launch = Page.GetByRole(AriaRole.Button, new() { Name = "Tester sans rien changer" }).First;
        await ClickUntilVisibleAsync(servers.GetByRole(AriaRole.Button).Filter(new() { HasText = target }).First, launch);
        await Expect(launch).ToBeEnabledAsync(new() { Timeout = 60_000 });
    }

    /// <summary>Maintenances in progress on the datacenter (none expected after a test).</summary>
    private async Task<IReadOnlyList<string>> ActiveJobsAsync()
    {
        var nodes = await _Http.GetFromJsonAsync<JsonElement>($"datacenters/{_Dc.Id}/maintenance");
        return nodes.GetProperty("data").EnumerateArray()
            .Where(n => n.GetProperty("activeJobId").ValueKind == JsonValueKind.String)
            .Select(n => n.GetProperty("node").GetString()!).ToList();
    }
}
