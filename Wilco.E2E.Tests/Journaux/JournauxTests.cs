using System.Net.Http.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Journaux;

/// <summary>Logs and Audit log: log alert added then removed through the API, traced in the audit; pattern with a hidden character refused.</summary>
[TestFixture]
public sealed class JournauxTests : Support.E2EPageTest
{
    private static readonly Uri _Api = new(Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078/");

    [Test]
    public async Task LogAlert_WhenAddedThenRemoved_ShouldShowInTheLogsPageThenInTheAudit()
    {
        var pattern = "e2e-journaux-" + Guid.NewGuid().ToString("N")[..8];
        using var api = new HttpClient { BaseAddress = _Api };
        using var created = await api.PostAsJsonAsync("api/logs/alerts", new { pattern, threshold = 3, minutes = 10, severity = 1 });
        Assert.That(created.IsSuccessStatusCode, Is.True, await created.Content.ReadAsStringAsync());
        var number = (await created.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("data").GetProperty("number").GetInt32();
        try
        {
            await GotoAsync("/logs");
            await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Journaux" })).ToBeVisibleAsync();
            await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.Button, new() { NameRegex = new System.Text.RegularExpressions.Regex("^Mes alertes") }),
                Page.GetByText(pattern).First);
        }
        finally
        {
            using var _ = await api.DeleteAsync($"api/logs/alerts/{number}");
        }

        await GotoAsync("/audit");
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Journal d'audit" })).ToBeVisibleAsync();
        // Addition and removal: two lines under the name of the pattern.
        await Expect(Page.GetByText(pattern, new() { Exact = true })).ToHaveCountAsync(2);
    }

    [Test]
    public async Task LogAlert_WhenThePatternHasADirectionMark_ShouldBeRefusedWithTheReason()
    {
        using var api = new HttpClient { BaseAddress = _Api };
        using var response = await api.PostAsJsonAsync("api/logs/alerts", new { pattern = "e2e‮bidi", threshold = 3, minutes = 10, severity = 1 });

        var body = await response.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That((int)response.StatusCode, Is.EqualTo(400));
            Assert.That(body, Does.Contain("invisible"));
        });
    }
}
