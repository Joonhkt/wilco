namespace Wilco.Api.Tests.Services;

/// <summary>Texts never stuck together or unstyled: note of the CPU and RAM dialog, help of the hidden operations block of My account.</summary>
[TestFixture]
public sealed class DialogAndAccountMarkupTests
{
    private static string Source(params string[] parts) => ReadSource(Path.Combine([RepositoryRoot(), "Wilco.Web", "Pages", .. parts]));

    [Test]
    public void CpuRamDialog_WhenAChangeAndARestartNote_ShouldShowTheNoteOnItsOwnLine() =>
        Assert.That(Source("Vms", "GuestCpuRamDialog.razor"), Does.Contain("<span class=\"text-muted small d-block\">@restart</span>"));

    [Test]
    public void HiddenOperationsBlock_WhenItsHintIsShown_ShouldCarryItsOwnHintStyle()
    {
        var block = Source("Account", "HiddenOperationsBlock.razor");
        var css = Source("Account", "HiddenOperationsBlock.razor.css");

        Assert.Multiple(() =>
        {
            Assert.That(block, Does.Contain("class=\"account-hint\""));
            Assert.That(css, Does.Contain(".account-hint {"), "une feuille isolée ne s'applique pas à un composant enfant");
        });
    }
}
