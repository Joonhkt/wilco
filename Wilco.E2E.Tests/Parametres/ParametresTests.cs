using System.IO.Compression;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Parametres;

/// <summary>
///     Settings: search for a setting, name refused with an invisible character; import of a forged configuration file (a setting
///     the screen would refuse) refused at the check.
/// </summary>
[TestFixture]
public sealed class ParametresTests : Support.E2EPageTest
{
    private static readonly Uri _Api = new(Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078/");

    private const string AppNameLabel = "Nom et logo : nom de l'application";

    [Test]
    public async Task Settings_WhenSearchedThenGivenAHiddenCharacter_ShouldRefuseItBeforeSaving()
    {
        await GotoAsync("/settings");
        var search = Page.GetByPlaceholder("Un réglage, un seuil, une durée");
        await Expect(search).ToBeEnabledAsync();
        await search.FillAsync("nom de l'application");
        var name = Page.GetByLabel(AppNameLabel, new() { Exact = true });
        await Expect(name).ToBeVisibleAsync();

        await name.FillAsync("wil‮co");

        await Expect(Page.GetByText("sans caractère invisible").First).ToBeVisibleAsync();
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Enregistrer" })).ToBeDisabledAsync();
    }

    [Test]
    public async Task ConfigurationImport_WhenAForgedSettingWouldBeRefusedOnScreen_ShouldRefuseTheFileBeforeWriting()
    {
        using var api = new HttpClient { BaseAddress = _Api };
        var content = Package(new JsonObject
        {
            ["AppSettings"] = new JsonArray(new JsonObject { ["Key"] = "operations.failles.debian-site", ["Value"] = "javascript:alert(1)" })
        });

        using var response = await api.PostAsJsonAsync("api/configuration/verifier", new { contentBase64 = content, modes = new { reglages = 0 } });

        var body = await response.Content.ReadAsStringAsync();
        Assert.Multiple(() =>
        {
            Assert.That((int)response.StatusCode, Is.EqualTo(400), body);
            Assert.That(body, Does.Contain("Fichier refusé").And.Contain("traqueur Debian"));
        });
    }

    // Integrations at 1400 px: the header counters ("30 non envoyées (canal coupé)") are never cut at the edge of the page.
    [Test]
    public async Task Integrations_WhenSeenAt1400_ShouldShowEveryHeaderCounterWhole()
    {
        await GotoAsync("/integrations");
        var summary = Page.Locator(".integrations-summary");
        await Expect(summary).ToBeVisibleAsync();

        var cut = await summary.EvaluateAsync<string>("""
            s => {
                const view = document.documentElement.clientWidth;
                const box = s.getBoundingClientRect();
                const out = [];
                if (s.scrollWidth > s.clientWidth + 1) out.push('rangée qui défile : ' + s.scrollWidth + ' > ' + s.clientWidth);
                for (const item of s.children) {
                    const r = item.getBoundingClientRect();
                    if (r.right > Math.min(view, box.right) + 1) out.push(item.textContent.trim() + ' : ' + Math.round(r.right) + ' > ' + Math.round(Math.min(view, box.right)));
                }
                return out.join(' | ');
            }
            """);

        Assert.That(cut, Is.Empty);
    }

    private static string Package(JsonObject settings)
    {
        var manifest = new JsonObject
        {
            ["format"] = 1, ["appVersion"] = "0.0.1", ["secrets"] = "Excluded",
            ["parts"] = new JsonArray(new JsonObject { ["key"] = "reglages", ["file"] = "reglages.json", ["count"] = 1 })
        };
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (file, json) in new[] { ("manifeste.json", manifest), ("reglages.json", settings) })
            {
                using var writer = new StreamWriter(zip.CreateEntry(file).Open(), new UTF8Encoding(false));
                writer.Write(json.ToJsonString());
            }
        }

        return Convert.ToBase64String(stream.ToArray());
    }
}
