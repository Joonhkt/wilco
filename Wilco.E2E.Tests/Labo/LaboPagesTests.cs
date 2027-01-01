using System.Text.Json;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Labo;

/// <summary>
///     Lab (local stack, fake Proxmox): each page opens without console error, and the "model → environment" journey shows
///     the created VMs. Without an environment or model in the database, the tests that need one are skipped.
/// </summary>
[TestFixture]
public sealed class LaboPagesTests : Support.E2EPageTest
{
    private static string Api => (Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078").TrimEnd('/') + "/api/";

    private static async Task<JsonElement> HomeAsync()
    {
        using var http = new HttpClient();
        using var doc = JsonDocument.Parse(await http.GetStringAsync(Api + "labo/accueil"));
        return doc.RootElement.GetProperty("data").Clone();
    }

    [TestCase("/lab")]
    [TestCase("/lab/all")]
    [TestCase("/lab/requests")]
    [TestCase("/lab/settings")]
    [TestCase("/lab/templates")]
    public async Task Page_WhenOpened_ShouldRenderWithoutConsoleError(string path)
    {
        await GotoAsync(path);
        await Expect(Page.Locator("main, .page, body").First).ToBeVisibleAsync();
        await Page.WaitForTimeoutAsync(1500);
        await Expect(Page.GetByText("Une erreur non gérée")).ToHaveCountAsync(0);
        Assert.That(ConsoleErrors, Is.Empty, string.Join("\n", ConsoleErrors));
    }

    [Test]
    public async Task EnvironmentPage_WhenOpened_ShouldListItsMachines()
    {
        var home = await HomeAsync();
        var env = home.GetProperty("environments").EnumerateArray().FirstOrDefault();
        if (env.ValueKind == JsonValueKind.Undefined) Assert.Ignore("aucun environnement de labo en base");
        var vm = env.GetProperty("vms").EnumerateArray().First().GetProperty("name").GetString()!;
        await GotoAsync("/lab/environments/" + env.GetProperty("id").GetString());
        // The page starts with what the person does (connect, go back); its machines are behind this button.
        await ClickUntilVisibleAsync(Page.GetByRole(Microsoft.Playwright.AriaRole.Button, new() { Name = "Détails des machines" }), Page.GetByText(vm).First);
        Assert.That(ConsoleErrors, Is.Empty, string.Join("\n", ConsoleErrors));
    }
}
