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
        // nfs-backup keeps the last 3 and wilco refuses one more. Protected backups are not counted: all are protected until there are four, then released.
        var counted = await BackupsAsync(id, unprotected: true);
        await ProtectAsync(id, counted, true);
        while (counted.Count < 4)
        {
            var known = await BackupsAsync(id);
            (await _Http.PostAsJsonAsync($"datacenters/{id}/guests/100/backups",
                new { storage = "nfs-backup", mode = "Snapshot", compression = "Zstd", @protected = true })).EnsureSuccessStatusCode();
            List<string> added = [];
            for (var wait = 0; wait < 30 && added.Count == 0; wait++)
            {
                await Task.Delay(1000);
                added = [.. (await BackupsAsync(id)).Except(known)];
            }

            Assert.That(added, Has.Count.EqualTo(1), "la sauvegarde demandée est là");
            counted.AddRange(added);
        }

        await ProtectAsync(id, counted, false);
        var preview = (await _Http.GetFromJsonAsync<JsonElement>($"datacenters/{id}/storages/nfs-backup/purge")).GetProperty("data");
        Assert.That(preview.GetProperty("removeCount").GetInt32(), Is.Positive, "il y a de quoi purger avant d'ouvrir la fenêtre");

        var shown = preview.GetProperty("removeVolumes").EnumerateArray().Select(v => v.GetProperty("volId").GetString()!).ToHashSet();
        var before = await BackupsAsync(id);
        await GotoAsync($"/datacenters/{id}?tab=storage");
        var dialog = Page.GetByRole(AriaRole.Dialog);
        // Its row: the follow-up of the backups just made also names the storage, elsewhere on the page.
        var row = Page.GetByRole(AriaRole.Row).Filter(new() { HasText = "nfs-backup" }).First;
        await Expect(row).ToBeVisibleAsync();
        await row.ClickAsync(new() { Button = MouseButton.Right });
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

    private async Task ProtectAsync(string id, IEnumerable<string> volumes, bool on)
    {
        foreach (var volId in volumes)
            (await _Http.PutAsJsonAsync($"datacenters/{id}/guests/100/backups/volume", new { volId, notes = "", @protected = on })).EnsureSuccessStatusCode();
    }

    private async Task<List<string>> BackupsAsync(string id, bool unprotected = false) =>
        [.. (await _Http.GetFromJsonAsync<JsonElement>($"datacenters/{id}/guests/100/backups")).GetProperty("data").GetProperty("backups").EnumerateArray()
            .Where(b => b.GetProperty("storage").GetString() == "nfs-backup" && !(unprotected && b.GetProperty("protected").GetBoolean())).Select(b => b.GetProperty("volId").GetString()!)];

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
