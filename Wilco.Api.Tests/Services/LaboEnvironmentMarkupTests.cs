namespace Wilco.Api.Tests.Services;

/// <summary>Lab environments: screen defects fixed in the pages, checked in their sources.</summary>
[TestFixture]
public sealed class LaboEnvironmentMarkupTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("AllMenu_WhenTheCeilingIsReached_ShouldGreyExtendWithItsReasonAndCloseTheMenu", AllMenu_WhenTheCeilingIsReached_ShouldGreyExtendWithItsReasonAndCloseTheMenu),
            ("NewDialog_WhenCreationIsRefused_ShouldDisableTheButtonWithTheReasonNextToIt", NewDialog_WhenCreationIsRefused_ShouldDisableTheButtonWithTheReasonNextToIt),
            ("EnvironmentPage_WhenTyping_ShouldCheckTheSnapshotNameAtEachKey", EnvironmentPage_WhenTyping_ShouldCheckTheSnapshotNameAtEachKey),
            ("EnvironmentPage_WhenTheNightlyResetIsOff_ShouldNotSayTheWorkIsErased", EnvironmentPage_WhenTheNightlyResetIsOff_ShouldNotSayTheWorkIsErased));

        void AllMenu_WhenTheCeilingIsReached_ShouldGreyExtendWithItsReasonAndCloseTheMenu()
        {
            var markup = Read("Wilco.Web", "Pages", "Labo", "LaboAll.razor");
            Assert.Multiple(() =>
            {
                Assert.That(markup, Does.Contain("LaboUi.CapReachedReason(env, _CapDays").And.Contain("capReason is not null)\" title=\"@capReason\""), "grisé avec la raison");
                Assert.That(markup, Does.Match(@"private async Task ExtendAsync\(LaboEnvironmentDto env\)\s*\{\s*_MenuFor = null;"), "le menu se ferme au clic");
            });
        }

        void NewDialog_WhenCreationIsRefused_ShouldDisableTheButtonWithTheReasonNextToIt() =>
            Assert.That(Read("Wilco.Web", "Pages", "Labo", "LaboNewDialog.razor"), Does.Contain("Unavailable=\"@(CreateBlocker is not null)\" Title=\"@CreateBlocker\"").And.Contain("private string? CreateBlocker"), "nom, capacité, quota : bouton grisé, raison à côté (plus de toast au clic)");

        void EnvironmentPage_WhenTyping_ShouldCheckTheSnapshotNameAtEachKey() =>
            Assert.That(Read("Wilco.Web", "Pages", "Labo", "LaboEnvironment.razor"), Does.Contain("@bind=\"_SnapshotName\" @bind:event=\"oninput\""), "nom du snapshot vérifié à la frappe");

        void EnvironmentPage_WhenTheNightlyResetIsOff_ShouldNotSayTheWorkIsErased()
        {
            var markup = Read("Wilco.Web", "Pages", "Labo", "LaboEnvironment.razor");
            Assert.That(markup, Does.Match(@"@if \(env\.NightlyReset\)\s*\{\s*<p class=""env-check-note"">@T\(""Chaque nuit, le travail de la journée"), "la phrase est sous la case cochée");
        }
    }

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path]));
}
