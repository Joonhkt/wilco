using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Parcours;

/// <summary>
///     Journey 3: the Ceph maintenance set by wilco (Ceph page) shows on the datacenter card and in Health, and ends without
///     a question; with a noout set by someone else, "Finish" asks the question with its countdown (noout kept by default).
/// </summary>
[TestFixture]
public sealed class CephParcoursTests : ParcoursTest
{

    private static readonly string[] OnlyNoout = ["noout"];

    private string _Dc = "";
    private string _ProxmoxUrl = "";

    [Test]
    public async Task CephMaintenance_WhenPausedThenEnded_ShouldFollowOnTheCardAndInHealthAndAskOnlyForNooutSetByAnother()
    {
        _Dc = await DatacenterIdAsync("qprod1");
        _ProxmoxUrl = (await Http.GetFromJsonAsync<JsonElement>($"datacenters/{_Dc}")).GetProperty("data").GetProperty("apiUrl").GetString()!;
        await ArmAsync(_Dc);
        await ResetFlagsAsync();
        try
        {
            // Page 1: Ceph, entering maintenance (noout set by wilco).
            await GotoAsync($"/datacenters/{_Dc}/ceph");
            var dialog = Page.GetByRole(AriaRole.Dialog);
            await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.Button, new() { Name = "Maintenance Ceph" }).First, dialog);
            await dialog.GetByRole(AriaRole.Button, new() { Name = "Mettre en maintenance" }).ClickAsync();
            var banner = Page.GetByRole(AriaRole.Status).Filter(new() { HasText = "Ceph en maintenance" });
            await Expect(banner).ToBeVisibleAsync(new() { Timeout = 60_000 });
            Assert.That(await FlagsAsync(), Does.Contain("noout").And.Contain("norebalance"), "flags posés sur Proxmox");

            // Page 2: the datacenter card shows the flags.
            await GotoAsync("/datacenters");
            var pausedFlag = Page.Locator(".dcs-ceph-flag").Filter(new() { HasText = "norebalance" });
            await Expect(pausedFlag).ToHaveCountAsync(1, new() { Timeout = 30_000 });

            // Page 3: Health says it too (run again after the action).
            await WaitHealthAsync("Flags Ceph posés", present: true);
            await GotoAsync("/health");
            await Expect(Page.GetByText("Flags Ceph posés", new() { Exact = false }).First).ToBeVisibleAsync(new() { Timeout = 30_000 });

            // Page 4: Ceph, "Finish": noout is wilco's, no question, everything is removed.
            await GotoAsync($"/datacenters/{_Dc}/ceph");
            await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.Button, new() { Name = "Terminer la maintenance" }).First, dialog);
            await Expect(dialog.GetByText("ne l'a pas posé")).ToHaveCountAsync(0);
            await dialog.GetByRole(AriaRole.Button, new() { Name = "Terminer la maintenance" }).ClickAsync();
            await Expect(dialog.GetByRole(AriaRole.Timer)).ToHaveCountAsync(0);
            await Expect(banner).ToBeHiddenAsync(new() { Timeout = 60_000 });
            Assert.That(await FlagsAsync(), Is.Empty, "noout retiré par wilco, sans question");
            await GotoAsync("/datacenters");
            await Expect(Page.Locator(".dcs-ceph-flag").Filter(new() { HasText = "norebalance" })).ToHaveCountAsync(0, new() { Timeout = 30_000 });
            await WaitHealthAsync("Flags Ceph posés", present: false);

            // With noout set beforehand by someone else: the question, countdown, "Keep" by default; closing sends nothing.
            await SetFlagOnProxmoxAsync("noout", true);
            // Set outside wilco: the kept Ceph view does not know it before it is re-read.
            (await Http.GetAsync($"datacenters/{_Dc}/ceph/overview?refresh=true")).EnsureSuccessStatusCode();
            await GotoAsync($"/datacenters/{_Dc}/ceph");
            await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.Button, new() { Name = "Terminer la maintenance" }).First, dialog);
            await Expect(dialog.GetByText("Il reste en place par défaut")).ToBeVisibleAsync();
            await dialog.GetByRole(AriaRole.Button, new() { Name = "Terminer la maintenance" }).ClickAsync();
            await Expect(dialog.GetByRole(AriaRole.Timer)).ToContainTextAsync("Garder noout dans");
            await Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "Retirer noout" })).ToBeVisibleAsync();
            await dialog.GetByRole(AriaRole.Button, new() { Name = "Fermer" }).Last.ClickAsync();
            await Expect(dialog).ToBeHiddenAsync();
            Assert.Multiple(() =>
            {
                Assert.That(FlagsAsync().GetAwaiter().GetResult(), Is.EqualTo(OnlyNoout), "fermer pendant le compte à rebours garde noout");
                Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
            });
        }
        finally
        {
            // Back to the initial state of the stack: noout set "by someone else", as when the fake Proxmox starts.
            await ResetFlagsAsync();
            await SetFlagOnProxmoxAsync("noout", true);
        }
    }

    private async Task<JsonElement> PauseAsync() => (await Http.GetFromJsonAsync<JsonElement>($"datacenters/{_Dc}/ceph/pause")).GetProperty("data");

    private async Task<string[]> FlagsAsync() =>
        (await PauseAsync()).GetProperty("flags").EnumerateArray().Where(f => f.GetProperty("set").GetBoolean()).Select(f => f.GetProperty("name").GetString()!).ToArray();

    /// <summary>No more flag, nor "set by wilco" mark: what wilco set is removed by wilco, the rest directly on the fake Proxmox.</summary>
    private async Task ResetFlagsAsync()
    {
        if ((await FlagsAsync()).Length > 0 && !(await PauseAsync()).GetProperty("askNoout").GetBoolean())
            (await Http.PostAsJsonAsync($"datacenters/{_Dc}/ceph/pause", new { pause = false })).EnsureSuccessStatusCode();
        for (var i = 0; i < 40 && (await FlagsAsync()).Length > 0 && !(await PauseAsync()).GetProperty("askNoout").GetBoolean(); i++)
            await Task.Delay(500);
        foreach (var flag in await FlagsAsync())
            await SetFlagOnProxmoxAsync(flag, false);
        Assert.That(await FlagsAsync(), Is.Empty, "départ sans flag Ceph");
    }

    private async Task SetFlagOnProxmoxAsync(string flag, bool value)
    {
        using var pve = new HttpClient { BaseAddress = new Uri(_ProxmoxUrl.TrimEnd('/') + "/api2/json/"), Timeout = TimeSpan.FromSeconds(30) };
        pve.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "PVEAPIToken=wilco@pve!wilco=00000000-0000-0000-0000-000000000000");
        using var form = new FormUrlEncodedContent([new KeyValuePair<string, string>("value", value ? "1" : "0")]);
        (await pve.PutAsync($"cluster/ceph/flags/{flag}", form)).EnsureSuccessStatusCode();
    }

    /// <summary>Waits until Health (read through the API) has, or no longer has, an item that starts with this text.</summary>
    private static async Task WaitHealthAsync(string titleStart, bool present)
    {
        var found = !present;
        for (var i = 0; i < 60 && found != present; i++)
        {
            using var doc = JsonDocument.Parse(await Http.GetStringAsync("health"));
            found = doc.RootElement.GetProperty("data").GetProperty("findings").EnumerateArray()
                .Any(f => f.GetProperty("title").GetString()!.StartsWith(titleStart, StringComparison.Ordinal));
            if (found != present)
                await Task.Delay(500);
        }

        Assert.That(found, Is.EqualTo(present), $"Santé {(present ? "porte" : "ne porte plus")} « {titleStart} »");
    }
}
