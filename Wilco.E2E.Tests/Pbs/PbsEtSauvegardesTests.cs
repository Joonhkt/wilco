using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Pbs;

/// <summary>PBS server and backup scheduler, read only on the local stack (nothing is restored nor saved).</summary>
[TestFixture]
public sealed partial class PbsEtSauvegardesTests : Support.E2EPageTest
{
    private readonly HttpClient _Http = new()
    {
        BaseAddress = new Uri((Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078").TrimEnd('/') + "/api/"),
        Timeout = TimeSpan.FromSeconds(30),
    };

    [OneTimeTearDown]
    public void DisposeHttp() => _Http.Dispose();

    [Test]
    public async Task Restore_WhenTheBackedUpVmStillExists_ShouldOfferANewVmAndNeverReplaceByDefault()
    {
        var id = await FirstPbsAsync();
        await GotoAsync($"/pbs/{id}?tab=content&store=backups");
        var search = Page.GetByPlaceholder("VMID, nom de la VM, commentaire, propriétaire");
        await Expect(search).ToBeVisibleAsync(new() { Timeout = 20_000 });
        await search.FillAsync("vm/100");
        var group = Page.GetByRole(AriaRole.Row).Filter(new() { HasText = "vm/100" }).Filter(new() { HasText = "pve-paris" }).First;
        await Expect(group).ToBeVisibleAsync();
        var restore = Page.GetByRole(AriaRole.Button, new() { Name = "Restaurer", Exact = true }).First;
        await ClickUntilVisibleAsync(group, restore);
        var dialog = Page.GetByRole(AriaRole.Dialog);
        await ClickUntilVisibleAsync(restore, dialog);

        await Expect(dialog.GetByRole(AriaRole.Radio, new() { NameRegex = NewVm() })).ToHaveAttributeAsync("aria-checked", "true");
        await Expect(dialog.GetByRole(AriaRole.Radio, new() { NameRegex = SamePlace() })).ToHaveAttributeAsync("aria-checked", "false");
        await Page.Keyboard.PressAsync("Escape");
        await Expect(dialog).ToBeHiddenAsync();
        Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
    }

    [Test]
    public async Task BackupPlanner_WhenOpened_ShouldShowTheWeekAgendaWithoutConsoleErrors()
    {
        await GotoAsync("/tools/backup-planner");

        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Planificateur de sauvegardes" })).ToBeVisibleAsync();
        await Expect(Page.GetByText("Agenda de la semaine")).ToBeVisibleAsync(new() { Timeout = 20_000 });
        Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
    }

    private async Task<string> FirstPbsAsync()
    {
        var body = await _Http.GetFromJsonAsync<JsonElement>("pbs");
        var servers = body.GetProperty("data");
        if (servers.GetArrayLength() == 0)
            Assert.Ignore("aucun serveur PBS déclaré sur la pile locale");
        return servers[0].GetProperty("id").GetString()!;
    }

    [GeneratedRegex("^Nouvelle VM")]
    private static partial Regex NewVm();

    [GeneratedRegex("^Reprendre sa place")]
    private static partial Regex SamePlace();
}
