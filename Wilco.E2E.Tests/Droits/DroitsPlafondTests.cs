using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Droits;

/// <summary>
///     Ceiling of "Permissions and accounts": stack started with only the right to manage rights (`pile.sh restart Wilco.RightsManage`), a role
///     one does not have is greyed out in the wizard, with the reason in a tooltip. With another stack (admin), the test is skipped.
///     The test creates its group (the wizard opens from a chosen person or group), then deletes it: it does not depend on the database.
/// </summary>
[TestFixture]
public sealed class DroitsPlafondTests : Support.E2EPageTest
{
    [Test]
    public async Task Assistant_WhenTheCallerOnlyManagesRights_ShouldGreyARoleHeDoesNotHoldWithTheReason()
    {
        var name = "e2e-plafond-" + Guid.NewGuid().ToString("N")[..6];
        using var created = await _Http.PostAsJsonAsync("rights/groups", new { name, description = "" });
        created.EnsureSuccessStatusCode();
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;
        try
        {
            await GotoAsync("/rights");
            await Page.GetByRole(AriaRole.Button, new() { Name = name }).ClickAsync();
            var developer = Page.GetByRole(AriaRole.Radio, new() { Name = "Développeur" });
            await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.Button, new() { Name = "Assistant" }), developer);
            if (await developer.IsEnabledAsync())
                Assert.Ignore("pile lancée avec des droits d'admin : relancer par pile.sh restart Wilco.RightsManage");

            var card = Page.Locator("label.radio-card", new() { Has = developer });
            await Expect(developer).ToBeDisabledAsync();
            await Expect(card).ToHaveAttributeAsync("title", new System.Text.RegularExpressions.Regex("^Vous ne pouvez pas donner un droit que vous n'avez pas : "));
            Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
        }
        finally
        {
            await _Http.DeleteAsync("rights/groups/" + id);
        }
    }

    private static readonly HttpClient _Http = new()
    {
        BaseAddress = new Uri((Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078").TrimEnd('/') + "/api/"),
        Timeout = TimeSpan.FromSeconds(30),
    };
}
