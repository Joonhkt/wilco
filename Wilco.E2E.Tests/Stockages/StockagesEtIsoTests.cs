using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Stockages;

/// <summary>ISO page (selection, download from an address) and storage addition, on the local stack (nothing is saved).</summary>
[TestFixture]
public sealed class StockagesEtIsoTests : Support.E2EPageTest
{
    private readonly HttpClient _Http = new()
    {
        BaseAddress = new Uri((Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078").TrimEnd('/') + "/api/"),
        Timeout = TimeSpan.FromSeconds(30),
    };

    [OneTimeTearDown]
    public void DisposeHttp() => _Http.Dispose();

    [Test]
    public async Task IsoPage_WhenOneIsoIsSelectedThenTheDatacenterChanges_ShouldSayOneIsoSelectedThenClearIt()
    {
        var (id, _) = await FirstDatacenterAsync();
        await GotoAsync($"/isos?dc={id}");
        var box = Page.GetByRole(AriaRole.Checkbox).First;
        await ClickUntilVisibleAsync(box, Page.GetByRole(AriaRole.Button, new() { Name = "Tout désélectionner" }));

        await Expect(Page.GetByText("1 ISO sélectionnée", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(Page.GetByText("1 ISO sélectionnées")).ToHaveCountAsync(0);

        var others = Page.Locator("[role=group][aria-label=Datacenter] button:not([aria-pressed=true])");
        if (await others.CountAsync() > 0)
        {
            await others.First.ClickAsync();
            await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Tout désélectionner" })).ToHaveCountAsync(0);
        }

        Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
    }

    [Test]
    public async Task IsoDownloadDialog_WhenTheAddressIsLoopback_ShouldRefuseInTheWindowAndStayOpen()
    {
        var (id, _) = await FirstDatacenterAsync();
        await ArmAsync(id);
        await GotoAsync($"/isos?dc={id}");
        var dialog = Page.GetByRole(AriaRole.Dialog);
        await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.Button, new() { Name = "Depuis une URL" }), dialog);

        await dialog.GetByLabel("Adresse").FillAsync("http://127.0.0.1/a.iso");
        await dialog.GetByLabel("Nom du fichier").FillAsync("q24-loop.iso");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Télécharger" }).ClickAsync();

        await Expect(dialog.GetByText("Adresse refusée")).ToBeVisibleAsync();
        await Expect(dialog).ToBeVisibleAsync();
    }

    [Test]
    public async Task StorageAddDialog_WhenNfsFormIsEmptyAndAddIsClicked_ShouldSayWhyAndEscapeShouldClose()
    {
        var (id, _) = await FirstDatacenterAsync();
        await GotoAsync($"/datacenters/{id}?tab=storage");
        var dialog = Page.GetByRole(AriaRole.Dialog);
        await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.Button, new() { Name = "Ajouter un stockage" }), dialog);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Partage NFS" }).ClickAsync();

        await Expect(dialog.GetByLabel("Nom", new() { Exact = true })).ToBeVisibleAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Ajouter", Exact = true }).ClickAsync();
        await Expect(dialog.Locator(".sad-invalid")).ToBeVisibleAsync();
        await Expect(dialog).ToBeVisibleAsync();

        await Page.Keyboard.PressAsync("Escape");
        await Expect(dialog).ToBeHiddenAsync();
        Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
    }

    [Test]
    public async Task StoragePurgeDialog_WhenLaunched_ShouldDeleteOnlyTheBackupsItShowed()
    {
        var (id, _) = await FirstDatacenterAsync();
        await ArmAsync(id);
        // Backups of VM 100 on nfs-backup ("keep last 3") until there are some to prune.
        JsonElement preview = default;
        for (var i = 0; i < 8; i++)
        {
            preview = (await _Http.GetFromJsonAsync<JsonElement>($"datacenters/{id}/storages/nfs-backup/purge")).GetProperty("data");
            if (preview.GetProperty("removeCount").GetInt32() > 0)
                break;
            await _Http.PostAsJsonAsync($"datacenters/{id}/guests/100/backups", new { storage = "nfs-backup", mode = "Snapshot", compression = "Zstd" });
            await Task.Delay(3000);
        }

        var shown = preview.GetProperty("removeVolumes").EnumerateArray().Select(v => v.GetProperty("volId").GetString()!).ToHashSet();
        var before = await BackupsAsync(id);
        await GotoAsync($"/datacenters/{id}?tab=storage");
        var dialog = Page.GetByRole(AriaRole.Dialog);
        await Expect(Page.GetByText("nfs-backup").First).ToBeVisibleAsync();
        await Page.GetByText("nfs-backup").First.ClickAsync(new() { Button = MouseButton.Right });
        await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.Menuitem, new() { NameRegex = new System.Text.RegularExpressions.Regex("^Purger") }), dialog);
        await dialog.Locator("#spd-confirm").FillAsync("nfs-backup");
        await dialog.GetByRole(AriaRole.Button, new() { NameRegex = new System.Text.RegularExpressions.Regex("^Supprimer") }).ClickAsync();
        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = 15000 });
        await Task.Delay(6000);
        var gone = before.Except(await BackupsAsync(id)).ToList();

        Assert.That(shown, Is.Not.Empty);
        Assert.That(gone, Is.Not.Empty, "la purge a supprimé les sauvegardes montrées");
        Assert.That(gone.Where(v => !shown.Contains(v)), Is.Empty, "jamais une sauvegarde que la fenêtre n'a pas montrée");
        Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
    }

    private async Task<List<string>> BackupsAsync(string id) =>
        [.. (await _Http.GetFromJsonAsync<JsonElement>($"datacenters/{id}/guests/100/backups")).GetProperty("data").GetProperty("backups").EnumerateArray()
            .Where(b => b.GetProperty("storage").GetString() == "nfs-backup").Select(b => b.GetProperty("volId").GetString()!)];

    private async Task ArmAsync(string id)
    {
        var challenge = (await (await _Http.PostAsync($"datacenters/{id}/arming/challenge", null)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var body = new { challengeId = challenge.GetProperty("challengeId").GetString(), code = challenge.GetProperty("code").GetString() };
        (await _Http.PostAsJsonAsync($"datacenters/{id}/arming", body)).EnsureSuccessStatusCode();
    }

    private async Task<(string Id, string Name)> FirstDatacenterAsync()
    {
        var body = await _Http.GetFromJsonAsync<JsonElement>("datacenters");
        var first = body.GetProperty("data").EnumerateArray().First();
        return (first.GetProperty("id").GetString()!, first.GetProperty("name").GetString()!);
    }
}
