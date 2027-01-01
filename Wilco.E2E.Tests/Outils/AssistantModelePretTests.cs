using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Outils;

/// <summary>
///     ISO and images › Models › "Prepare a ready-to-use template" on a production datacenter: as long as it is not armed, a line
///     says what to do next to the arming action; once armed, the progress of the run (step 4) stays visible, without a large loading
///     indicator on top.
/// </summary>
[TestFixture]
public sealed partial class AssistantModelePretTests : Support.E2EPageTest
{
    private readonly Armement.ArmementApi _Api = new();
    private const string TemplateName = "tpl-e2e-u18";
    private (string Id, string Name) _Dc;
    private int _VmId;
    private string? _Protection;

    [OneTimeSetUp]
    public async Task FindProductionAsync()
    {
        // The wizard opens on the first datacenter of the list: in production for the time of these tests, then as it was.
        var first = (await Support.StackApi.DataAsync("datacenters")).EnumerateArray().OrderBy(d => d.GetProperty("name").GetString(), StringComparer.Ordinal).First();
        _Dc = (first.GetProperty("id").GetString()!, first.GetProperty("name").GetString()!);
        _Protection = await Support.StackApi.SetProtectionAsync(_Dc.Id, "Production");
    }

    [SetUp]
    public async Task ResetAsync()
    {
        _VmId = 0;
        await _Api.DisarmAsync(_Dc.Id);
    }

    // The model prepared by the test is deleted (datacenter still armed): it would take the number that other tests expect to be free.
    [TearDown]
    public async Task DeleteTemplateAsync()
    {
        if (_VmId == 0)
            return;
        using var http = new HttpClient { BaseAddress = new Uri((Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078").TrimEnd('/') + "/") };
        using var response = await http.PostAsJsonAsync("api/guests/delete", new { targets = new[] { new { datacenterId = _Dc.Id, vmId = _VmId } }, confirm = TemplateName });
        response.EnsureSuccessStatusCode();
        using var started = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var job = started.RootElement.GetProperty("data").GetProperty("id").GetString();
        for (var i = 0; i < 60; i++)
        {
            using var state = JsonDocument.Parse(await http.GetStringAsync($"api/jobs/{job}"));
            if (state.RootElement.GetProperty("data").GetProperty("isFinished").GetBoolean())
                return;
            await Task.Delay(500);
        }
    }

    [OneTimeTearDown]
    public async Task CleanAsync()
    {
        // A datacenter only leaves production armed.
        if (_Protection is not null && _Dc.Id is not null)
        {
            await Support.StackApi.ArmAsync(_Dc.Id);
            await Support.StackApi.SetProtectionAsync(_Dc.Id, _Protection);
        }

        if (_Dc.Id is not null)
            await _Api.DisarmAsync(_Dc.Id);
        _Api.Dispose();
    }

    [Test]
    public async Task Wizard_WhenTheDatacenterIsNotArmed_ShouldSayToArmItNextToTheArmingControl()
    {
        var dialog = await OpenWizardAsync();

        await Expect(dialog.GetByText($"Armez le datacenter {_Dc.Name} pour continuer.")).ToBeVisibleAsync();
        await Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "Armer", Exact = true })).ToBeVisibleAsync();
        await Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "Suivant" })).ToHaveCountAsync(0);

        await ArmAsync(dialog);
        await Expect(dialog.GetByText("Armez le datacenter")).ToHaveCountAsync(0);
        await Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "Suivant" })).ToBeVisibleAsync();
    }

    [Test]
    public async Task Wizard_WhenTheTemplateIsPreparedOnAnArmedDatacenter_ShouldKeepTheJobViewVisibleWithoutTheLoadingOverlay()
    {
        var dialog = await OpenWizardAsync();
        await ArmAsync(dialog);
        await dialog.GetByPlaceholder("tpl-").FillAsync(TemplateName);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Suivant" }).ClickAsync();
        // New database: no snippet storage configured, the QEMU agent is "impossible"; we continue without it (window's choice).
        await Expect(dialog.GetByText("Agent QEMU", new() { Exact = true })).ToBeVisibleAsync();
        var withoutAgent = dialog.GetByRole(AriaRole.Button, new() { Name = "Continuer sans l'agent" });
        if (await withoutAgent.IsVisibleAsync())
            await withoutAgent.ClickAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Suivant" }).ClickAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Préparer le modèle" }).ClickAsync();

        // Beyond the second when the large indicator would appear, then until the end of the job: the progress is readable, nothing covers it.
        await Expect(dialog.GetByRole(AriaRole.List, new() { Name = "Avancement" })).ToBeVisibleAsync();
        await Page.WaitForTimeoutAsync(2500);
        await Expect(dialog.Locator(".dialog-busy-overlay")).ToHaveCountAsync(0);
        await Expect(dialog.GetByRole(AriaRole.List, new() { Name = "Avancement" })).ToBeVisibleAsync();
        await Expect(dialog.GetByText("est prêt")).ToBeVisibleAsync(new() { Timeout = 60000 });
        _VmId = int.Parse(VmNumber().Match(await dialog.GetByText("est prêt").InnerTextAsync()).Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        await Expect(dialog.Locator(".dialog-busy-overlay")).ToHaveCountAsync(0);
        await Expect(dialog.GetByRole(AriaRole.Link, new() { Name = "Voir le modèle" })).ToBeVisibleAsync();
    }

    private async Task<ILocator> OpenWizardAsync()
    {
        await GotoAsync("/isos?view=templates");
        var dialog = Page.Locator("dialog.rtd[open]");
        await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.Button, new() { Name = "Préparer un modèle prêt à l'emploi" }).First, dialog);
        await Expect(dialog.GetByPlaceholder("tpl-")).ToBeVisibleAsync();
        return dialog;
    }

    // "Arm" of the window target asks for the code to copy, in the window itself.
    private static async Task ArmAsync(ILocator wizard)
    {
        await wizard.GetByRole(AriaRole.Button, new() { Name = "Armer", Exact = true }).ClickAsync();
        var code = Digits().Match(await wizard.GetByText(CodeText()).InnerTextAsync()).Value.Replace(" ", "", StringComparison.Ordinal);
        await wizard.GetByLabel("Code recopié").FillAsync(code);
        await Expect(wizard.GetByLabel("Code recopié")).ToHaveCountAsync(0);
    }

    [GeneratedRegex(@"\(n° (\d+)\)")]
    private static partial Regex VmNumber();

    [GeneratedRegex(@"(\d ?){4}")]
    private static partial Regex Digits();

    [GeneratedRegex(@"Code d'armement à recopier")]
    private static partial Regex CodeText();
}
