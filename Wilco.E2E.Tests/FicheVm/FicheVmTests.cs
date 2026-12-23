using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.FicheVm;

/// <summary>
///     VM page (<c>/datacenters/{dc}/vms/{vm}</c>) and console (<c>/vm-console/{dc}/{vm}</c>): the page opens, a power action
///     opens a single window (target + arming), the armed action goes out and is audited, the console opens without error.
/// </summary>
[TestFixture]
public sealed class FicheVmTests : Support.E2EPageTest
{
    private readonly HttpClient _Http = new()
    {
        BaseAddress = new Uri((Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078").TrimEnd('/') + "/api/"),
        Timeout = TimeSpan.FromSeconds(30)
    };

    private string _Dc = "";
    private string _VmName = "";
    private const int VmId = 101;

    [OneTimeSetUp]
    public async Task FindVmAsync()
    {
        try
        {
            using var list = JsonDocument.Parse(await _Http.GetStringAsync("datacenters"));
            var dc = list.RootElement.GetProperty("data").EnumerateArray()
                .FirstOrDefault(d => d.GetProperty("protection").GetString() == "Production" && d.GetProperty("kind").GetString() == "Pve");
            if (dc.ValueKind != JsonValueKind.Object)
                throw new IgnoreException("aucun datacenter Proxmox de production sur la pile locale.");
            _Dc = dc.GetProperty("id").GetString()!;
            using var guest = JsonDocument.Parse(await _Http.GetStringAsync($"datacenters/{_Dc}/guests/{VmId}"));
            _VmName = guest.RootElement.GetProperty("data").GetProperty("summary").GetProperty("name").GetString()!;
        }
        catch (HttpRequestException)
        {
            throw new IgnoreException("pile locale absente.");
        }
    }

    [SetUp]
    public async Task DisarmAsync() => await _Http.DeleteAsync($"datacenters/{_Dc}/arming");

    [OneTimeTearDown]
    public async Task CleanAsync()
    {
        try
        {
            await _Http.DeleteAsync($"datacenters/{_Dc}/arming");
        }
        catch (HttpRequestException)
        {
        }

        _Http.Dispose();
    }

    [Test]
    public async Task Sheet_WhenOpened_ShouldShowNameTabsAndPowerButtons()
    {
        await OpenSheetAsync();

        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = _VmName })).ToBeVisibleAsync();
        foreach (var tab in new[] { "Résumé", "Console", "Snapshots", "Pare-feu", "Tâches" })
            await Expect(Page.GetByRole(AriaRole.Tab, new() { Name = tab }).First).ToBeVisibleAsync();
        foreach (var button in new[] { "Démarrer", "Éteindre", "Redémarrer", "Snapshot", "Migrer" })
            await Expect(Page.GetByRole(AriaRole.Button, new() { Name = button, Exact = true })).ToBeVisibleAsync();
        Assert.That(ConsoleErrors, Is.Empty);
    }

    [Test]
    public async Task Reboot_WhenNotArmed_ShouldOpenOneWindowWithTargetAndArmingAndNoConfirm()
    {
        await OpenSheetAsync();

        await Page.GetByRole(AriaRole.Button, new() { Name = "Redémarrer", Exact = true }).ClickAsync();

        var dialog = Page.Locator("dialog[open]");
        await Expect(dialog).ToHaveCountAsync(1);
        await Expect(dialog).ToContainTextAsync("PRODUCTION");
        await Expect(dialog).ToContainTextAsync($"VM {VmId}");
        await Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "Armer" })).ToBeVisibleAsync();
        await Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "Redémarrer" })).ToHaveCountAsync(0);
    }

    [Test]
    public async Task Reboot_WhenArmed_ShouldRunInTheSameWindowAndBeAudited()
    {
        await ArmAsync();
        await OpenSheetAsync();
        var before = await AuditCountAsync("Reboot");

        await Page.GetByRole(AriaRole.Button, new() { Name = "Redémarrer", Exact = true }).ClickAsync();
        var dialog = Page.Locator("dialog[open]");
        await Expect(dialog).ToHaveCountAsync(1);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Redémarrer" }).ClickAsync();

        await Expect(dialog).ToHaveCountAsync(0);
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (await AuditCountAsync("Reboot") == before && DateTime.UtcNow < deadline)
            await Page.WaitForTimeoutAsync(300);
        Assert.That(await AuditCountAsync("Reboot"), Is.GreaterThan(before), "geste audité");
    }

    [Test]
    public async Task Tabs_WhenClicked_ShouldShowTheirContentWithoutErrors()
    {
        await OpenSheetAsync();

        foreach (var (tab, text) in new[] { ("Snapshots", "avant-maj"), ("Sauvegarde", "Sauvegarde"), ("Pare-feu", "règle"), ("Tâches", "Tâches"), ("Console", "Console") })
        {
            await Page.GetByRole(AriaRole.Tab, new() { Name = tab }).First.ClickAsync();
            await Expect(Page.GetByRole(AriaRole.Tabpanel).Or(Page.Locator("main")).GetByText(text).First).ToBeVisibleAsync();
        }

        Assert.That(ConsoleErrors, Is.Empty);
    }

    [Test]
    public async Task Migrate_WhenClicked_ShouldOpenOneWindowWithTheTarget()
    {
        await OpenSheetAsync();

        await Page.GetByRole(AriaRole.Button, new() { Name = "Migrer", Exact = true }).ClickAsync();

        var dialog = Page.Locator("dialog[open]");
        await Expect(dialog).ToHaveCountAsync(1);
        await Expect(dialog).ToContainTextAsync("PRODUCTION");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Fermer" }).First.ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
    }

    [Test]
    public async Task Snapshot_WhenCreatedThenDeleted_ShouldAppearThenDisappearAndBeAudited()
    {
        await ArmAsync();
        await OpenSheetAsync();
        var name = "e2e-u12-" + Guid.NewGuid().ToString("N")[..6];

        await Page.GetByRole(AriaRole.Button, new() { Name = "Snapshot", Exact = true }).ClickAsync();
        await Page.Locator("#snap-name").FillAsync(name);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Créer" }).ClickAsync();
        var confirm = Page.Locator("dialog[open]");
        await Expect(confirm).ToHaveCountAsync(1);
        await confirm.GetByRole(AriaRole.Button, new() { Name = "Créer" }).ClickAsync();
        var row = Page.GetByRole(AriaRole.Row).Filter(new() { HasText = name });
        await Expect(row).ToBeVisibleAsync(new() { Timeout = 20_000 });

        await row.GetByRole(AriaRole.Button).Last.ClickAsync();
        var dialog = Page.Locator("dialog[open]");
        await Expect(dialog).ToHaveCountAsync(1);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Supprimer" }).ClickAsync();

        await Expect(row).ToHaveCountAsync(0, new() { Timeout = 20_000 });
        Assert.That(await AuditCountAsync("SnapshotDelete"), Is.GreaterThan(0));
    }

    [Test]
    public async Task Console_WhenOpened_ShouldShowWithoutErrors()
    {
        await GotoAsync($"/vm-console/{_Dc}/{VmId}");

        await Expect(Page.GetByText(_VmName).First).ToBeVisibleAsync();
        Assert.That(ConsoleErrors, Is.Empty);
    }

    private async Task OpenSheetAsync()
    {
        await GotoAsync($"/datacenters/{_Dc}/vms/{VmId}");
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Redémarrer", Exact = true })).ToBeEnabledAsync();
    }

    private async Task ArmAsync()
    {
        using var challenge = JsonDocument.Parse(await (await _Http.PostAsync($"datacenters/{_Dc}/arming/challenge", null)).Content.ReadAsStringAsync());
        var data = challenge.RootElement.GetProperty("data");
        using var armed = await _Http.PostAsJsonAsync($"datacenters/{_Dc}/arming",
            new { challengeId = data.GetProperty("challengeId").GetString(), code = data.GetProperty("code").GetString() });
        armed.EnsureSuccessStatusCode();
    }

    private async Task<int> AuditCountAsync(string action)
    {
        using var doc = JsonDocument.Parse(await _Http.GetStringAsync($"audit?action={action}&datacenterId={_Dc}"));
        return doc.RootElement.GetProperty("data").GetProperty("items").GetArrayLength();
    }
}
