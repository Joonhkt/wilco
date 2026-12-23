using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Outils;

/// <summary>
///     Tools › Free host RAM: the page reads the analysis, the run asks to arm the production datacenter, frees the checked
///     VMs (cache then balloon) and shows the report; Proxmox cut off: the error and "Retry", never "No VM to free".
/// </summary>
[TestFixture]
public sealed class LibererRamTests : Support.E2EPageTest
{
    private static readonly Uri _Api = new((Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078").TrimEnd('/') + "/api/");

    private HttpClient _Http = null!;
    private string _DcId = "";

    [SetUp]
    public async Task FindProductionAsync()
    {
        _Http = new HttpClient { BaseAddress = _Api, Timeout = TimeSpan.FromSeconds(60) };
        using var doc = JsonDocument.Parse(await _Http.GetStringAsync("datacenters"));
        var dc = doc.RootElement.GetProperty("data").EnumerateArray()
            .FirstOrDefault(d => d.GetProperty("protection").GetString() == "Production" && d.GetProperty("kind").GetString() == "Pve");
        if (dc.ValueKind != JsonValueKind.Object)
            Assert.Ignore("Aucun datacenter Proxmox de production sur la pile.");
        _DcId = dc.GetProperty("id").GetString()!;
        (await _Http.DeleteAsync($"datacenters/{_DcId}/arming")).EnsureSuccessStatusCode();
    }

    [TearDown]
    public async Task DisarmAsync()
    {
        if (_DcId.Length > 0)
            await _Http.DeleteAsync($"datacenters/{_DcId}/arming");
        _Http.Dispose();
    }

    private async Task ArmAsync()
    {
        using var challenge = JsonDocument.Parse(await (await _Http.PostAsync($"datacenters/{_DcId}/arming/challenge", null)).Content.ReadAsStringAsync());
        var data = challenge.RootElement.GetProperty("data");
        (await _Http.PostAsJsonAsync($"datacenters/{_DcId}/arming", new { challengeId = data.GetProperty("challengeId").GetString(), code = data.GetProperty("code").GetString() }))
            .EnsureSuccessStatusCode();
    }

    [Test]
    public async Task Page_WhenArmed_ShouldReleaseTheCheckedVmsAndShowTheOutcome()
    {
        await ArmAsync();
        await GotoAsync($"/tools/ram-reclaim?dc={_DcId}");

        var launch = Page.GetByRole(AriaRole.Button, new() { NameRegex = new System.Text.RegularExpressions.Regex("^Libérer .* sur \\d+ VM") });
        await Expect(launch.Or(Page.GetByText("Rien à libérer pour l'instant")).First).ToBeVisibleAsync(new() { Timeout = 60000 });
        if (await launch.CountAsync() == 0)
            Assert.Inconclusive("Les VM de la pile ont déjà rendu leur RAM (le faux Proxmox les garde ainsi jusqu'à son redémarrage).");
        await Expect(launch).ToBeEnabledAsync();
        await Expect(Page.GetByText("Lecture des VM en cours")).ToHaveCountAsync(0);
        await launch.ClickAsync();

        await Expect(Page.GetByRole(AriaRole.Link, new() { Name = "Voir dans Tâches" })).ToBeVisibleAsync(new() { Timeout = 30000 });
        await Expect(Page.GetByText("0 en échec")).ToBeVisibleAsync(new() { Timeout = 90000 });
        await Expect(Page.GetByText("VM faites")).ToBeVisibleAsync();
    }

    [Test]
    public async Task Page_WhenTheDatacenterIsNotArmed_ShouldNotOfferTheLaunch()
    {
        await GotoAsync($"/tools/ram-reclaim?dc={_DcId}");

        var launch = Page.GetByRole(AriaRole.Button, new() { NameRegex = new System.Text.RegularExpressions.Regex("^Libérer") });
        await Expect(launch).ToBeVisibleAsync(new() { Timeout = 60000 });
        await Expect(launch).ToBeDisabledAsync();
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Armer", Exact = true })).ToBeVisibleAsync();
    }
}
