using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Vms;

/// <summary>
///     New VM, Clone and Migrate (local stack, fake Proxmox): a single window per action (target + arming), name and
///     number refusals are read in the window without sending anything, and the refusal of the number by the API gives both bounds.
/// </summary>
[TestFixture]
public sealed class NouvelleVmClonageTests : Support.E2EPageTest
{
    private static readonly HttpClient _Http = new()
    {
        BaseAddress = new Uri((Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078").TrimEnd('/') + "/api/"),
        Timeout = TimeSpan.FromSeconds(30)
    };

    private string _Dc = "";
    private string _DcName = "";
    private int _VmId;

    [OneTimeSetUp]
    public async Task FindAsync()
    {
        try
        {
            using var list = JsonDocument.Parse(await _Http.GetStringAsync("datacenters"));
            var dc = list.RootElement.GetProperty("data").EnumerateArray()
                .FirstOrDefault(d => d.GetProperty("protection").GetString() == "Production" && d.GetProperty("kind").GetString() == "Pve");
            if (dc.ValueKind != JsonValueKind.Object)
                throw new IgnoreException("aucun datacenter Proxmox de production sur la pile locale.");
            _Dc = dc.GetProperty("id").GetString()!;
            _DcName = dc.GetProperty("name").GetString()!;
            _VmId = 101;
            (await _Http.GetAsync($"datacenters/{_Dc}/guests/{_VmId}")).EnsureSuccessStatusCode();
            // The creation and migration windows require the datacenter to be armed: armed here, disarmed at the end.
            using var challenge = JsonDocument.Parse(await (await _Http.PostAsync($"datacenters/{_Dc}/arming/challenge", null)).Content.ReadAsStringAsync());
            var data = challenge.RootElement.GetProperty("data");
            using var armed = await _Http.PostAsJsonAsync($"datacenters/{_Dc}/arming", new { challengeId = data.GetProperty("challengeId").GetString(), code = data.GetProperty("code").GetString() });
            armed.EnsureSuccessStatusCode();
        }
        catch (HttpRequestException)
        {
            throw new IgnoreException("pile locale absente.");
        }
    }

    [OneTimeTearDown]
    public async Task DisarmAsync()
    {
        if (_Dc.Length > 0)
            await _Http.DeleteAsync($"datacenters/{_Dc}/arming");
    }

    private async Task<ILocator> OpenNewVmAsync()
    {
        await GotoAsync("/inventory");
        var create = Page.GetByRole(AriaRole.Button, new() { Name = "Créer", Exact = true }).First;
        var target = Page.GetByRole(AriaRole.Menuitem, new() { Name = _DcName });
        await ClickUntilVisibleAsync(create, target);
        await target.ClickAsync();
        var dialog = Page.GetByRole(AriaRole.Dialog);
        await Expect(dialog).ToHaveCountAsync(1);
        return dialog;
    }

    /// <summary>"New VM" window of a page: name, cloud-init model, VNet then the first proposed IP.</summary>
    private async Task<ILocator> PrepareVmAsync(IPage page, string name)
    {
        await page.GotoAsync(BaseUrl + "/inventory");
        var create = page.GetByRole(AriaRole.Button, new() { Name = "Créer", Exact = true }).First;
        var target = page.GetByRole(AriaRole.Menuitem, new() { Name = _DcName });
        await ClickUntilVisibleAsync(create, target);
        await target.ClickAsync();
        var dialog = page.GetByRole(AriaRole.Dialog);
        await dialog.GetByRole(AriaRole.Textbox).First.FillAsync(name);
        await dialog.GetByLabel("Modèle").ClickAsync();
        await page.GetByRole(AriaRole.Option, new() { NameRegex = new System.Text.RegularExpressions.Regex("tpl-debian13") }).First.ClickAsync();
        await dialog.GetByLabel("VNet").ClickAsync();
        await page.GetByRole(AriaRole.Option, new() { NameRegex = new System.Text.RegularExpressions.Regex("vnet30") }).First.ClickAsync();
        await dialog.GetByRole(AriaRole.Button, new() { NameRegex = new System.Text.RegularExpressions.Regex("^Prendre \\.") }).First.ClickAsync();
        await Expect(dialog.GetByText("libre · N°")).ToBeVisibleAsync();
        return dialog;
    }

    [Test]
    public async Task NewVm_WhenAnotherTabTookTheNumber_ShouldShowTheRefusalInViewAndTurnTheBadgeToTaken()
    {
        var other = await Page.Context.NewPageAsync();
        try
        {
            var first = await PrepareVmAsync(Page, "e2e-onglet-a");
            var second = await PrepareVmAsync(other, "e2e-onglet-b");
            await second.GetByRole(AriaRole.Button, new() { Name = "Créer la VM" }).ClickAsync();
            await Expect(other.GetByRole(AriaRole.Dialog)).ToHaveCountAsync(0);

            await first.GetByRole(AriaRole.Button, new() { Name = "Créer la VM" }).ClickAsync();
            var refusal = first.Locator(".api-error-alert");
            await Expect(refusal).ToBeVisibleAsync();
            await Expect(refusal).ToBeInViewportAsync();
            await Expect(first.GetByText("libre · N°")).ToHaveCountAsync(0);
        }
        finally
        {
            await other.CloseAsync();
        }
    }

    [Test]
    public async Task NewLxc_WhenThePasswordIsEmptyOrShort_ShouldSayItLiveAndDisableTheButton()
    {
        var dialog = await OpenNewVmAsync();
        await dialog.GetByText("LXC", new() { Exact = true }).First.ClickAsync();
        await dialog.GetByRole(AriaRole.Textbox).First.FillAsync("e2e-ct-acces");
        await dialog.GetByRole(AriaRole.Button, new() { NameRegex = new System.Text.RegularExpressions.Regex("^Prendre \\.") }).First.ClickAsync();
        var create = dialog.GetByRole(AriaRole.Button, new() { Name = "Créer le LXC" });
        var password = dialog.Locator("input[type=password]").First;

        await password.FillAsync("abc");
        await Expect(dialog.GetByText("Mot de passe : 5 caractères au moins")).ToBeVisibleAsync();
        await Expect(create).ToBeDisabledAsync();
        await password.FillAsync("");
        await Expect(dialog.GetByText("Un mot de passe root ou une clé SSH.").First).ToBeVisibleAsync();
        await Expect(create).ToBeDisabledAsync();
        await password.FillAsync("secret-solide");
        await Expect(create).ToBeEnabledAsync();
    }

    [Test]
    public async Task NewVm_WhenTheNameIsInvalid_ShouldRefuseInTheWindowAndNotCreate()
    {
        var dialog = await OpenNewVmAsync();
        await dialog.GetByRole(AriaRole.Textbox).First.FillAsync("nom_invalide");

        await Expect(dialog.GetByText("lettres, chiffres, tirets")).ToBeVisibleAsync();
        await Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "Créer la VM" })).ToBeDisabledAsync();
        // The target (datacenter) is recalled in the same window: no second confirmation.
        await Expect(dialog.GetByText(_DcName).First).ToBeVisibleAsync();
        await Expect(Page.GetByRole(AriaRole.Dialog)).ToHaveCountAsync(1);
    }

    [Test]
    public async Task NewVm_WhenTheNameIsTaken_ShouldOfferTheNextFreeOne()
    {
        var dialog = await OpenNewVmAsync();
        using var options = JsonDocument.Parse(await _Http.GetStringAsync($"datacenters/{_Dc}/new-vm/options"));
        var used = options.RootElement.GetProperty("data").GetProperty("usedNames").EnumerateArray().Select(n => n.GetString()!).First(n => n.Length > 0);
        await dialog.GetByRole(AriaRole.Textbox).First.FillAsync(used);

        await Expect(dialog.GetByText("existe déjà")).ToBeVisibleAsync();
        await Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "Prendre " }).First).ToBeVisibleAsync();
    }

    [Test]
    public async Task Clone_WhenTheNumberIsOutOfRange_ShouldRefuseInTheWindow()
    {
        await GotoAsync($"/datacenters/{_Dc}/vms/{_VmId}");
        var other = Page.GetByRole(AriaRole.Region, new() { Name = "Identité de la VM" }).GetByRole(AriaRole.Button, new() { Name = "Autres actions" });
        var clone = Page.GetByRole(AriaRole.Menuitem, new() { Name = "Cloner" });
        await ClickUntilVisibleAsync(other, clone);
        await clone.ClickAsync();
        var dialog = Page.GetByRole(AriaRole.Dialog);
        await Expect(dialog).ToHaveCountAsync(1);

        await dialog.Locator("#clone-id").FillAsync("50");
        await Expect(dialog.GetByRole(AriaRole.Alert).GetByText("de 100 à 999999999")).ToBeVisibleAsync();
        await Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "Cloner", Exact = true })).ToBeDisabledAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Annuler" }).ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
    }

    [Test]
    public async Task Migrate_WhenOpened_ShouldBeOneWindowWithTheTargetAndTheArming()
    {
        await GotoAsync($"/datacenters/{_Dc}/vms/{_VmId}");
        var migrate = Page.GetByRole(AriaRole.Button, new() { Name = "Migrer", Exact = true });
        var dialog = Page.GetByRole(AriaRole.Dialog);
        await ClickUntilVisibleAsync(migrate, dialog);

        await Expect(dialog).ToHaveCountAsync(1);
        await Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "Annuler" })).ToBeVisibleAsync();
        await Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "Migrer vers" })).ToBeVisibleAsync();
        await Expect(dialog.GetByText(_DcName).First).ToBeVisibleAsync();
    }

    [Test]
    public async Task CloneApi_WhenTheNumberIsTooBig_ShouldNameBothLimits()
    {
        var response = await _Http.PostAsJsonAsync($"datacenters/{_Dc}/guests/{_VmId}/clone", new { name = "refus-n", vmId = 2_000_000_000 });
        var body = await response.Content.ReadAsStringAsync();

        Assert.That(response.StatusCode, Is.EqualTo(System.Net.HttpStatusCode.BadRequest), body);
        Assert.That(body, Does.Contain("999999999"));
    }
}
