using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Programmations;

/// <summary>
///     Scheduled actions: a schedule created through the API shows up in the list, is edited in its page then deleted (recycle bin),
///     a past date is refused server side with a readable sentence, an account that is not armed is refused at creation.
/// </summary>
[TestFixture]
public sealed class ProgrammationsTests : Support.E2EPageTest
{
    private readonly HttpClient _Http = new()
    {
        BaseAddress = new Uri((Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078").TrimEnd('/') + "/api/"),
        Timeout = TimeSpan.FromSeconds(30)
    };

    private readonly List<int> _Created = [];
    private string _Dc = "";
    private string _DcName = "";

    [OneTimeSetUp]
    public async Task FindDatacenterAsync()
    {
        try
        {
            var main = await Support.StackApi.MainAsync();
            _Dc = main.Id;
            _DcName = main.Name;
        }
        catch (HttpRequestException)
        {
            throw new IgnoreException("pile locale absente.");
        }
    }

    [OneTimeTearDown]
    public async Task CleanAsync()
    {
        try
        {
            foreach (var id in _Created)
                await _Http.DeleteAsync($"action-planner/{id}");
            await _Http.DeleteAsync($"datacenters/{_Dc}/arming");
        }
        catch (HttpRequestException)
        {
        }

        _Http.Dispose();
    }

    [Test]
    public async Task Schedule_WhenEditedAndDeletedFromItsPage_ShouldChangeThenLeaveTheList()
    {
        await ArmAsync();
        var name = "e2e-plan-" + Guid.NewGuid().ToString("N")[..6];
        var id = await CreateAsync(name, new { repeat = 1, time = "03:15:00" });

        await GotoAsync($"/tools/action-planner/{id}");
        var field = Page.GetByRole(AriaRole.Textbox, new() { Name = "Nom", Exact = true });
        await Expect(field).ToHaveValueAsync(name);
        var renamed = name + "-b";
        await field.FillAsync(renamed);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Enregistrer" }).ClickAsync();
        await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/tools/action-planner/?$"));
        await Expect(Page.GetByText(renamed).First).ToBeVisibleAsync();
        Assert.That(await NameOfAsync(id), Is.EqualTo(renamed));

        await GotoAsync($"/tools/action-planner/{id}");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Supprimer", Exact = true }).ClickAsync();
        await Page.GetByRole(AriaRole.Dialog).GetByRole(AriaRole.Button, new() { Name = "Supprimer", Exact = true }).ClickAsync();
        await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/tools/action-planner/?$"));
        using var gone = await _Http.GetAsync($"action-planner/{id}");
        Assert.That((int)gone.StatusCode, Is.EqualTo(404));
    }

    [Test]
    public async Task Schedule_WhenBuiltOnTheNewPage_ShouldBeSavedWithItsSnapshotWithoutADescriptionField()
    {
        await ArmAsync();
        var name = "e2e-new-" + Guid.NewGuid().ToString("N")[..6];
        await GotoAsync("/tools/action-planner/new");
        var field = Page.GetByPlaceholder("MAJ mensuelle des web");
        await Expect(field).ToBeVisibleAsync();
        await field.FillAsync(name);
        // The armed datacenter, chosen here (chosen automatically if it is the only one): without it, "Snapshot" is added without a settings window.
        var datacenter = Page.GetByRole(AriaRole.Radio, new() { Name = _DcName }).First;
        if (await datacenter.GetAttributeAsync("aria-checked") != "true")
            await datacenter.ClickAsync();
        await Expect(Page.Locator("tbody tr", new() { HasText = "dev-sql-01" })).ToBeVisibleAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Snapshot", Exact = true }).ClickAsync();

        // C1-106: in a schedule, the Snapshot action no longer has a "Description" field.
        var dialog = Page.GetByRole(AriaRole.Dialog);
        await Expect(dialog.GetByText("Description")).ToHaveCountAsync(0);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Valider l'action" }).ClickAsync();
        await Page.Locator("tbody tr", new() { HasText = "dev-sql-01" }).GetByRole(AriaRole.Checkbox).CheckAsync();
        await Page.Locator("input[type=date][aria-label=Jour]").FillAsync(DateTime.Now.AddDays(3).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        await Page.Locator("input[type=time][aria-label=Heure]").First.FillAsync("03:10");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Armer et programmer" }).ClickAsync();
        await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/tools/action-planner/?$"));

        using var list = JsonDocument.Parse(await _Http.GetStringAsync("action-planner"));
        var made = list.RootElement.GetProperty("data").EnumerateArray().First(x => x.GetProperty("name").GetString() == name);
        _Created.Add(made.GetProperty("id").GetInt32());
        Assert.That(made.GetProperty("vmIds").EnumerateArray().Select(v => v.GetInt32()), Has.Exactly(1).EqualTo(100));
        Assert.That(made.GetProperty("steps")[0].GetProperty("kind").GetInt32(), Is.EqualTo(0));
    }

    [Test]
    public async Task Schedule_WhenCreatedWithAPastDateOrWithoutArming_ShouldBeRefusedWithAReadableMessage()
    {
        await _Http.DeleteAsync($"datacenters/{_Dc}/arming");
        using var locked = await _Http.PostAsJsonAsync("action-planner", Request("e2e-locked", new { repeat = 1, time = "03:15:00" }));
        Assert.That((int)locked.StatusCode, Is.EqualTo(403));
        Assert.That(await locked.Content.ReadAsStringAsync(), Does.Contain("armez-le"));

        await ArmAsync();
        using var past = await _Http.PostAsJsonAsync("action-planner",
            Request("e2e-past", new { repeat = 0, runAt = DateTimeOffset.UtcNow.AddMinutes(-5) }));
        Assert.That((int)past.StatusCode, Is.EqualTo(400));
        Assert.That(await past.Content.ReadAsStringAsync(), Does.Contain("Choisissez une date à venir."));
    }

    [Test]
    public async Task Schedule_WhenOverlappingOrBadlyNamedOrAskedForAnEmptyAgenda_ShouldWarnOrRefuseWithAReadableMessage()
    {
        await ArmAsync();
        var when = new { repeat = 1, time = "04:37:00" };
        await CreateAsync("e2e-first", when);
        using var second = await _Http.PostAsJsonAsync("action-planner", Request("e2e-second", when));
        second.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await second.Content.ReadAsStringAsync());
        _Created.Add(doc.RootElement.GetProperty("data").GetProperty("id").GetInt32());
        var warnings = doc.RootElement.GetProperty("data").GetProperty("warnings").EnumerateArray().Select(w => w.GetString()).ToList();
        Assert.That(warnings, Has.Count.EqualTo(1));
        Assert.That(warnings[0], Does.Contain("à la même minute").And.Contain("e2e-first"));

        using var reversed = await _Http.PostAsJsonAsync("action-planner", Request("e2e-\u202Ertl", when));
        Assert.That((int)reversed.StatusCode, Is.EqualTo(400));
        Assert.That(await reversed.Content.ReadAsStringAsync(), Does.Contain("80 caractères au plus"));

        var at = Uri.EscapeDataString(DateTimeOffset.UtcNow.ToString("O"));
        using var empty = await _Http.GetAsync($"action-planner/agenda?from={at}&to={at}");
        Assert.That((int)empty.StatusCode, Is.EqualTo(400));
        Assert.That(await empty.Content.ReadAsStringAsync(), Does.Contain("La fin doit suivre le début."));
    }

    [Test]
    public async Task Schedule_WhenPaused_ShouldSayOnItsPageThatItDoesNotRun()
    {
        await ArmAsync();
        var id = await CreateAsync("e2e-paused-" + Guid.NewGuid().ToString("N")[..6], new { repeat = 1, time = "03:15:00" });
        await GotoAsync($"/tools/action-planner/{id}");
        await Expect(Page.GetByText("Prochaine exécution :")).ToBeVisibleAsync();

        using var paused = await _Http.PostAsync($"action-planner/{id}/pause", null);
        paused.EnsureSuccessStatusCode();
        await GotoAsync($"/tools/action-planner/{id}");
        await Expect(Page.GetByText("En pause : elle ne part pas")).ToBeVisibleAsync();
        await Expect(Page.GetByText("Prochaine exécution :")).ToHaveCountAsync(0);
    }

    private object Request(string name, object when) => new
    {
        datacenterId = _Dc, name, targetKind = 0, vmIds = new[] { 100 }, steps = new[] { new { kind = 0, snapshotName = "e2esnap" } }, when, active = true
    };

    private async Task<int> CreateAsync(string name, object when)
    {
        using var response = await _Http.PostAsJsonAsync("action-planner", Request(name, when));
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var id = doc.RootElement.GetProperty("data").GetProperty("id").GetInt32();
        _Created.Add(id);
        return id;
    }

    private async Task<string> NameOfAsync(int id)
    {
        using var doc = JsonDocument.Parse(await _Http.GetStringAsync($"action-planner/{id}"));
        return doc.RootElement.GetProperty("data").GetProperty("name").GetString()!;
    }

    private async Task ArmAsync()
    {
        using var challenge = JsonDocument.Parse(await (await _Http.PostAsync($"datacenters/{_Dc}/arming/challenge", null)).Content.ReadAsStringAsync());
        var data = challenge.RootElement.GetProperty("data");
        using var armed = await _Http.PostAsJsonAsync($"datacenters/{_Dc}/arming",
            new { challengeId = data.GetProperty("challengeId").GetString(), code = data.GetProperty("code").GetString() });
        armed.EnsureSuccessStatusCode();
    }
}
