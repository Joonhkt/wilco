using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Armement;

/// <summary>Page of an arming request made by an API key (/arming/{datacenter}/{n°}): allow, refuse, a single answer.</summary>
[TestFixture]
public sealed class DemandeArmementTests : Support.E2EPageTest
{
    private readonly ArmementApi _Api = new();
    private (string Id, string Name) _Dc;

    [OneTimeSetUp]
    public async Task FindProductionAsync()
    {
        _Dc = await _Api.ProductionAsync() ?? throw new IgnoreException("aucun datacenter de production sur la pile locale.");
    }

    [OneTimeTearDown]
    public void Clean() => _Api.Dispose();

    [Test]
    public async Task Request_WhenGranted_ShouldSayGrantedAndHideTheButtons()
    {
        var id = await _Api.TokenArmingRequestAsync(_Dc.Id, "start", 102);

        await GotoAsync($"/arming/{_Dc.Id}/{id}");
        await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.Button, new() { NameRegex = new("^Autoriser \\d+ min$") }), Page.GetByText("accordée · jusqu'à"));
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Refuser" })).ToHaveCountAsync(0);
        Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
    }

    [Test]
    public async Task Request_WhenRefusedInOneTabThenGrantedInAnother_ShouldKeepTheFirstAnswer()
    {
        var id = await _Api.TokenArmingRequestAsync(_Dc.Id, "start", 102);
        await GotoAsync($"/arming/{_Dc.Id}/{id}");
        var other = await Page.Context.NewPageAsync();
        await other.GotoAsync($"{BaseUrl}/arming/{_Dc.Id}/{id}");
        await Expect(other.GetByRole(AriaRole.Button, new() { Name = "Refuser" })).ToBeVisibleAsync();

        await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.Button, new() { Name = "Refuser" }), Page.GetByText("refusée", new() { Exact = true }));
        await other.GetByRole(AriaRole.Button, new() { NameRegex = new("^Autoriser \\d+ min$") }).ClickAsync();

        // The second answer is refused by the API (already handled): the request stays refused.
        await other.ReloadAsync();
        await Expect(other.GetByText("refusée", new() { Exact = true })).ToBeVisibleAsync();
        await other.CloseAsync();
    }
}
