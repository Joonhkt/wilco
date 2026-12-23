using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Parcours;

/// <summary>
///     Journey 6: a Lab extension request (environment, then list of requests) cannot be approved by its own author as long as the
///     "approve one's own request" setting is off; once enabled in Settings, the approval goes through and the environment is extended.
///     The environment is set in the database (the Lab is not installed on the stack) by the command of the variable <c>WILCO_E2E_PSQL</c>
///     (psql client on the stack database, e.g. "docker exec -i &lt;conteneur&gt; psql -U &lt;rôle&gt; -d &lt;base&gt; -q"); without it, the test is skipped.
/// </summary>
[TestFixture]
public sealed class LaboParcoursTests : ParcoursTest
{
    private const string EnvId = "e2eparcours6";
    private const string SettingKey = "labo.prolongation.accord-par-soi";
    private const string SettingLabel = "Labo : accorder sa propre demande de prolongation";

    [Test]
    public async Task ExtensionRequest_WhenGrantedByItsOwnRequester_ShouldBeRefusedUntilTheSettingIsOn()
    {
        var psql = Environment.GetEnvironmentVariable("WILCO_E2E_PSQL");
        if (string.IsNullOrWhiteSpace(psql))
            Assert.Ignore("WILCO_E2E_PSQL (client psql de la base de la pile) absent : environnement du Labo impossible à poser.");
        var dc = await DatacenterIdAsync("qprod1");
        var me = (await Http.GetFromJsonAsync<JsonElement>("me/access")).GetProperty("data").GetProperty("principalId").GetString()!;
        await Http.DeleteAsync("settings/" + SettingKey);
        var name = "e2e-p6-" + Guid.NewGuid().ToString("N")[..5];
        await SqlAsync(psql, $"delete from labo_extension_requests where environment_id = '{EnvId}'; delete from labo_environments where id = '{EnvId}'; " +
            "insert into labo_environments (id, name, owner_id, owner_name, datacenter_id, model_name, state, created_at, expires_at, auto_shutdown, nightly_reset, memory_mb, extensions) " +
            $"values ('{EnvId}', '{name}', '{me}', 'dev', '{dc}', 'modele', 'Ready', now(), now() + interval '3 days', false, false, 1024, 2)");
        try
        {
            // Self-service used up: the request goes out (an admin extends their own directly on the page, the request is made through the API);
            // page 1: the environment page shows its previous lifetime.
            using var asked = await Http.PostAsJsonAsync($"labo/environments/{EnvId}/extension-requests", new { reason = "recette client prolongée de quelques jours" });
            asked.EnsureSuccessStatusCode();
            await GotoAsync($"/lab/environments/{EnvId}");
            await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = name })).ToBeVisibleAsync(new() { Timeout = 30_000 });
            await Expect(Page.GetByText("3 jours", new() { Exact = true })).ToBeVisibleAsync();

            // Page 2: the request is in the list; approving it oneself is refused with its message.
            await GotoAsync("/lab/requests");
            var card = Page.Locator("article, li, section").Filter(new() { HasText = name }).Filter(new() { Has = Page.GetByRole(AriaRole.Button, new() { Name = "Accorder" }) }).Last;
            await Expect(card).ToBeVisibleAsync(new() { Timeout = 30_000 });
            await DecideAsync(card);
            await Expect(Page.GetByText("Vous ne pouvez pas accorder votre propre demande")).ToBeVisibleAsync(new() { Timeout = 15_000 });

            // Page 3: Settings, setting enabled.
            await GotoAsync("/settings");
            var search = Page.GetByPlaceholder("Un réglage, un seuil, une durée");
            await Expect(search).ToBeEnabledAsync();
            await search.FillAsync("accorder sa propre demande");
            var toggle = Page.GetByLabel(SettingLabel, new() { Exact = true });
            await Expect(toggle).ToBeAttachedAsync();
            await Expect(toggle).Not.ToBeCheckedAsync();
            await toggle.SetCheckedAsync(true, new() { Force = true });
            await Page.GetByRole(AriaRole.Button, new() { Name = "Enregistrer" }).ClickAsync();
            await WaitSettingOnAsync();

            // Page 4: the same request can be approved, the environment is extended.
            await GotoAsync("/lab/requests");
            card = Page.Locator("article, li, section").Filter(new() { HasText = name }).Filter(new() { Has = Page.GetByRole(AriaRole.Button, new() { Name = "Accorder" }) }).Last;
            await Expect(card).ToBeVisibleAsync(new() { Timeout = 30_000 });
            await DecideAsync(card);
            await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Accorder" }).Filter(new() { HasText = "Accorder" }).And(card.GetByRole(AriaRole.Button))).ToHaveCountAsync(0, new() { Timeout = 15_000 });

            // Page 5: the environment page shows the lifetime extended by 30 days.
            await GotoAsync($"/lab/environments/{EnvId}");
            await Expect(Page.GetByText("33 jours", new() { Exact = true })).ToBeVisibleAsync(new() { Timeout = 30_000 });
            var env = (await Http.GetFromJsonAsync<JsonElement>("labo/environments/" + EnvId)).GetProperty("data");
            Assert.Multiple(() =>
            {
                Assert.That(env.GetProperty("extensions").GetInt32(), Is.EqualTo(3), "prolongation comptée");
                Assert.That(env.GetProperty("expiresAt").GetDateTimeOffset(), Is.GreaterThan(DateTimeOffset.UtcNow.AddDays(32)), "date d'expiration repoussée de 30 jours");
                Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
            });
        }
        finally
        {
            await Http.DeleteAsync("settings/" + SettingKey);
            await SqlAsync(psql, $"delete from labo_extension_requests where environment_id = '{EnvId}'; delete from labo_environments where id = '{EnvId}'");
        }
    }

    /// <summary>Waits for the setting to be saved (the "Save" button disappears or greys out depending on the moment: we read the API).</summary>
    private static async Task WaitSettingOnAsync()
    {
        var value = "";
        for (var i = 0; i < 40 && value != "true"; i++)
        {
            using var doc = JsonDocument.Parse(await Http.GetStringAsync("settings"));
            value = doc.RootElement.GetProperty("data").EnumerateArray().First(x => x.GetProperty("key").GetString() == SettingKey).GetProperty("value").GetString() ?? "";
            if (value != "true")
                await Task.Delay(250);
        }

        Assert.That(value, Is.EqualTo("true"), "réglage enregistré par la page Paramètres");
    }

    private async Task DecideAsync(ILocator card)
    {
        var confirm = Page.Locator("dialog[open]");
        await ClickUntilVisibleAsync(card.GetByRole(AriaRole.Button, new() { Name = "Accorder" }), confirm);
        await confirm.GetByRole(AriaRole.Button, new() { Name = "Accorder" }).ClickAsync();
    }

    private static async Task SqlAsync(string psql, string sql)
    {
        var start = new ProcessStartInfo("bash") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add(psql);
        using var process = Process.Start(start)!;
        await process.StandardInput.WriteAsync(sql);
        process.StandardInput.Close();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.That(process.ExitCode, Is.Zero, await error);
    }
}
