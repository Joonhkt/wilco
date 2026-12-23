using System.Text.RegularExpressions;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Armement;

/// <summary>Banner of a production datacenter: small arming window (code to copy), disarming.</summary>
[TestFixture]
public sealed partial class BandeauArmementTests : Support.E2EPageTest
{
    private readonly ArmementApi _Api = new();
    private (string Id, string Name) _Dc;

    [OneTimeSetUp]
    public async Task FindProductionAsync()
    {
        _Dc = await _Api.ProductionAsync() ?? throw new IgnoreException("aucun datacenter de production sur la pile locale.");
    }

    [SetUp]
    public async Task ResetAsync()
    {
        await _Api.SetPasskeyArmingAsync(false);
        await _Api.DisarmAsync(_Dc.Id);
    }

    [OneTimeTearDown]
    public async Task CleanAsync()
    {
        if (_Dc.Id is not null)
        {
            await _Api.SetPasskeyArmingAsync(false);
            await _Api.DisarmAsync(_Dc.Id);
        }

        _Api.Dispose();
    }

    [Test]
    public async Task Banner_WhenWrongThenRightCodeCopied_ShouldArmThenDisarm()
    {
        await GotoAsync($"/datacenters/{_Dc.Id}");
        var dialog = Page.GetByRole(AriaRole.Dialog, new() { Name = $"Armer {_Dc.Name}" });
        await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.Button, new() { Name = "Lecture seule" }).First, dialog);
        var code = Digits().Match(await dialog.GetByText(CodeText()).InnerTextAsync()).Value.Replace(" ", "", StringComparison.Ordinal);
        Assert.That(code, Has.Length.EqualTo(4));

        // Wrong code: input cleared and message, the window stays open.
        var input = dialog.GetByLabel("Code recopié");
        await input.FillAsync(code == "0000" ? "1111" : "0000");
        await Expect(dialog.GetByRole(AriaRole.Alert)).ToContainTextAsync("Code d'armement incorrect");
        await Expect(input).ToHaveValueAsync("");

        // Right code: armed by itself at the last digit, the window closes, the button says until when.
        await input.FillAsync(code);
        await Expect(dialog).ToBeHiddenAsync();
        var armed = Page.GetByRole(AriaRole.Button, new() { NameRegex = ArmedUntil() }).First;
        await Expect(armed).ToBeVisibleAsync();

        await armed.ClickAsync();
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Lecture seule" }).First).ToBeVisibleAsync();
        Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
    }

    // The code pasted as displayed ("7 4 6 0", one digit per line) arms like the typed code: the input is cleaned before any truncation.
    [TestCase(" ")]
    [TestCase("\n")]
    public async Task Banner_WhenCodeIsPastedWithSeparators_ShouldArm(string separator)
    {
        await GotoAsync($"/datacenters/{_Dc.Id}");
        var dialog = Page.GetByRole(AriaRole.Dialog, new() { Name = $"Armer {_Dc.Name}" });
        await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.Button, new() { Name = "Lecture seule" }).First, dialog);
        var code = Digits().Match(await dialog.GetByText(CodeText()).InnerTextAsync()).Value.Replace(" ", "", StringComparison.Ordinal);

        await dialog.GetByLabel("Code recopié").FocusAsync();
        // Real paste (text inserted at the keyboard: the maxlength attribute, if it existed, would cut here).
        await Page.Keyboard.InsertTextAsync(string.Join(separator, code.ToCharArray()));

        await Expect(dialog).ToBeHiddenAsync();
        var armed = Page.GetByRole(AriaRole.Button, new() { NameRegex = ArmedUntil() }).First;
        await Expect(armed).ToBeVisibleAsync();
        await armed.ClickAsync();
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Lecture seule" }).First).ToBeVisibleAsync();
    }

    [Test]
    public async Task Banner_WhenPasskeyArmingIsOn_ShouldShowThePasskeyWindowInsteadOfAFailedArming()
    {
        await _Api.SetPasskeyArmingAsync(true);
        await GotoAsync($"/datacenters/{_Dc.Id}");
        var dialog = Page.GetByRole(AriaRole.Dialog, new() { Name = $"Armer {_Dc.Name}" });
        await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.Button, new() { Name = "Lecture seule" }).First, dialog);
        await Expect(dialog.GetByText("signez avec votre passkey")).ToBeVisibleAsync();
        await Expect(Page.GetByText("En production, l'armement se signe avec une passkey.")).ToHaveCountAsync(0);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Annuler" }).ClickAsync();
        await Expect(dialog).ToBeHiddenAsync();
    }

    [Test]
    public async Task ActionWindow_WhenWrongThenRightCodeTyped_ShouldArmInTheWindow()
    {
        await GotoAsync($"/datacenters/{_Dc.Id}/vms/102");
        var dialog = Page.GetByRole(AriaRole.Dialog).Last;
        await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.Button, new() { Name = "Redémarrer", Exact = true }).First,
            dialog.GetByRole(AriaRole.Button, new() { Name = "Armer", Exact = true }));
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Armer", Exact = true }).ClickAsync();
        var code = Digits().Match(await dialog.GetByText(InlineCodeText()).InnerTextAsync()).Value.Replace(" ", "", StringComparison.Ordinal);
        Assert.That(code, Has.Length.EqualTo(4));

        var input = dialog.GetByLabel("Code recopié");
        await input.FillAsync(code == "0000" ? "1111" : "0000");
        await Expect(dialog.GetByRole(AriaRole.Alert).Filter(new() { HasText = "Code d'armement incorrect" })).ToBeVisibleAsync();
        await Expect(input).ToHaveValueAsync("");

        await input.FillAsync(code);
        await Expect(input).ToBeHiddenAsync();
        await Expect(dialog.GetByRole(AriaRole.Button, new() { NameRegex = ConfirmRestart() })).ToBeEnabledAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Annuler" }).ClickAsync();
        Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
    }

    [Test]
    public async Task ActionWindow_WhenProductionArmsByPasskey_ShouldSignWithThePasskeyThenArm()
    {
        await _Api.KeepOneActivePasskeyAsync();
        await _Api.SetPasskeyArmingAsync(true);
        await GotoAsync($"/datacenters/{_Dc.Id}/vms/102");
        var dialog = Page.GetByRole(AriaRole.Dialog).Last;
        var sign = dialog.GetByRole(AriaRole.Button, new() { Name = "Signer avec ma passkey" });
        await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.Button, new() { Name = "Redémarrer", Exact = true }).First,
            dialog.GetByRole(AriaRole.Button, new() { Name = "Armer", Exact = true }));
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Armer", Exact = true }).ClickAsync();
        await Expect(dialog.GetByText("Ta passkey signe :")).ToBeVisibleAsync();

        await sign.ClickAsync();
        await Expect(sign).ToBeHiddenAsync();
        await Expect(dialog.GetByRole(AriaRole.Button, new() { NameRegex = ConfirmRestart() })).ToBeEnabledAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Annuler" }).ClickAsync();
        Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
    }

    [GeneratedRegex(@"^Redémarrer|Confirmer")]
    private static partial Regex ConfirmRestart();

    [GeneratedRegex(@"à recopier")]
    private static partial Regex InlineCodeText();

    [GeneratedRegex(@"Code à recopier")]
    private static partial Regex CodeText();

    [GeneratedRegex(@"(\d ?){4}")]
    private static partial Regex Digits();

    [GeneratedRegex(@"Armé jusqu'à")]
    private static partial Regex ArmedUntil();
}
