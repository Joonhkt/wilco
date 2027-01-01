using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Ceph;

/// <summary>
///     "End the Ceph maintenance" with a noout that wilco did not set: noout is kept by default, the window never blocks the
///     button; on click, the question (keep or remove) has a countdown, and closing the window during that time sends nothing.
///     Each test starts from the same state, set by itself: noout set directly on the fake Proxmox (hence "by someone else"), no
///     "set by wilco" mark in the database (a leftover mark is erased by removing noout through wilco, then noout is set again on the fake
///     Proxmox). The "Remove" test restores noout the same way, without going through wilco.
/// </summary>
[TestFixture]
public sealed class CephPauseNooutTests : Support.E2EPageTest
{
    private readonly HttpClient _Http = new()
    {
        BaseAddress = new Uri((Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078").TrimEnd('/') + "/api/"),
        Timeout = TimeSpan.FromSeconds(30),
    };

    private string _Id = "";
    private string _ProxmoxUrl = "";

    [OneTimeTearDown]
    public void DisposeHttp() => _Http.Dispose();

    [SetUp]
    public async Task ArmAndCheckAsync()
    {
        var main = await Support.StackApi.MainAsync();
        (_Id, _ProxmoxUrl) = (main.Id, main.ApiUrl);
        await ArmAsync();
        if ((await PauseAsync()).GetProperty("askNoout").GetBoolean())
            return;
        // noout set by wilco (mark left over from a trial): removed by wilco, which erases the mark; then set "by someone else".
        if (NooutSet(await PauseAsync()))
            (await _Http.PostAsJsonAsync($"datacenters/{_Id}/ceph/pause", new { pause = false, flag = "noout" })).EnsureSuccessStatusCode();
        await SetNooutOnProxmoxAsync();
        if ((await PauseAsync()).GetProperty("askNoout").GetBoolean() is false)
            Assert.Inconclusive("Pas de noout posé par un autre sur la pile (faux Proxmox) : voir CephPauseNooutIntegrationTests.");
    }

    [TearDown]
    public async Task DisarmAsync()
    {
        if (_Id.Length > 0)
            await _Http.DeleteAsync($"datacenters/{_Id}/arming");
    }

    [Test]
    public async Task EndMaintenance_WhenNooutWasAlreadySet_ShouldKeepItByDefaultAndCountDownAfterTheClick()
    {
        var dialog = await OpenAsync();
        await Expect(dialog.GetByText("ne l'a pas posé")).ToBeVisibleAsync();
        await Expect(dialog.GetByText("Il reste en place par défaut")).ToBeVisibleAsync();
        var submit = dialog.GetByRole(AriaRole.Button, new() { Name = "Terminer la maintenance" });
        await Expect(submit).ToBeEnabledAsync();

        await submit.ClickAsync();
        await Expect(dialog.GetByRole(AriaRole.Timer)).ToContainTextAsync("Garder noout dans");
        await Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "Garder noout" })).ToBeVisibleAsync();
        await Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "Retirer noout" })).ToBeVisibleAsync();
        await Page.ScreenshotAsync(new() { Path = Environment.GetEnvironmentVariable("WILCO_E2E_SHOTS") is { } dir ? Path.Combine(dir, "ceph-noout.png") : "ceph-noout.png" });

        await dialog.GetByRole(AriaRole.Button, new() { Name = "Fermer" }).Last.ClickAsync();
        await Expect(dialog).ToBeHiddenAsync();
        Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
        var after = await PauseAsync();
        Assert.That(after.GetProperty("flags").EnumerateArray().Any(f => f.GetProperty("name").GetString() == "noout" && f.GetProperty("set").GetBoolean()), Is.True,
            "fermer pendant le compte à rebours n'envoie rien : noout est toujours posé");
    }

    [Test]
    public async Task EndMaintenance_WhenRemoveNooutIsClicked_ShouldRemoveItAtOnce()
    {
        var dialog = await OpenAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Terminer la maintenance" }).ClickAsync();
        await Expect(dialog.GetByRole(AriaRole.Timer)).ToBeVisibleAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Retirer noout" }).ClickAsync();

        var removed = false;
        for (var i = 0; i < 40 && !removed; i++)
        {
            removed = !NooutSet(await PauseAsync());
            if (!removed)
                await Task.Delay(500);
        }

        // The fake Proxmox is restored as before (noout set by someone other than wilco: no mark in the database).
        await SetNooutOnProxmoxAsync();
        Assert.That(removed, Is.True, "« Retirer noout » retire noout tout de suite, sans attendre la fin du compte à rebours");
    }

    private async Task<ILocator> OpenAsync()
    {
        var end = Page.GetByRole(AriaRole.Button, new() { Name = "Terminer la maintenance" }).First;
        // The flag was just set behind the back of wilco: the page shows it at the next reading of the cluster.
        for (var i = 0; i < 12; i++)
        {
            await GotoAsync($"/datacenters/{_Id}/ceph");
            try
            {
                await end.WaitForAsync(new() { Timeout = 10_000 });
                break;
            }
            catch (TimeoutException)
            {
            }
        }

        var dialog = Page.GetByRole(AriaRole.Dialog);
        await ClickUntilVisibleAsync(end, dialog);
        return dialog;
    }

    private static bool NooutSet(JsonElement pause) =>
        pause.GetProperty("flags").EnumerateArray().Any(f => f.GetProperty("name").GetString() == "noout" && f.GetProperty("set").GetBoolean());

    /// <summary>Sets noout directly on the fake Proxmox (default token of Wilco.FakePve), like a tool other than wilco.</summary>
    private async Task SetNooutOnProxmoxAsync()
    {
        using var pve = new HttpClient { BaseAddress = new Uri(_ProxmoxUrl.TrimEnd('/') + "/api2/json/"), Timeout = TimeSpan.FromSeconds(30) };
        pve.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "PVEAPIToken=wilco@pve!wilco=00000000-0000-0000-0000-000000000000");
        using var form = new FormUrlEncodedContent([new KeyValuePair<string, string>("value", "1")]);
        (await pve.PutAsync("cluster/ceph/flags/noout", form)).EnsureSuccessStatusCode();
    }

    private async Task<JsonElement> PauseAsync() => (await _Http.GetFromJsonAsync<JsonElement>($"datacenters/{_Id}/ceph/pause")).GetProperty("data");

    private async Task ArmAsync()
    {
        using var challenge = JsonDocument.Parse(await (await _Http.PostAsync($"datacenters/{_Id}/arming/challenge", null)).Content.ReadAsStringAsync());
        var data = challenge.RootElement.GetProperty("data");
        (await _Http.PostAsJsonAsync($"datacenters/{_Id}/arming", new { challengeId = data.GetProperty("challengeId").GetString(), code = data.GetProperty("code").GetString() }))
            .EnsureSuccessStatusCode();
    }
}
