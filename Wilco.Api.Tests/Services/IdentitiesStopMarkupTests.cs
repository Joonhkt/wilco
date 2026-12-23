namespace Wilco.Api.Tests.Services;

/// <summary>Rollback of identities: the "Stop only" dialog tells the truth, the block has its "Stopped" state.</summary>
[TestFixture]
public sealed class IdentitiesStopMarkupTests
{
    [Test]
    public void StopDialog_WhenStopOnly_ShouldSayTheCreationTokenIsErasedAndHowToComeBack()
    {
        var dialog = Read("Wilco.Web", "Pages", "Datacenters", "IdentitiesStopDialog.razor");
        var english = Read("Entities", "Resources", "Ui", "en", "datacenters.json");

        Assert.Multiple(() =>
        {
            Assert.That(dialog, Does.Not.Contain("Retour facile"), "le niveau 1 efface le jeton de création : le retour n'est pas « facile »");
            Assert.That(dialog, Does.Contain("le jeton de création est effacé de {app}").And.Contain("Voir la préparation").And.Contain("nouveau jeton"));
            Assert.That(english, Does.Not.Contain("Easy to undo").And.Contain("the creation token is erased from {app}"));
        });
    }

    [Test]
    public void IdentityBlock_WhenStopped_ShouldHaveItsOwnStateWithKeptAccountsReadOnlyAndTheWayBack()
    {
        var block = Read("Wilco.Web", "Pages", "Datacenters", "DatacenterIdentities.razor");
        var stopped = block[block.IndexOf("case IdentityBlockState.Stopped:", StringComparison.Ordinal)..block.IndexOf("case IdentityBlockState.FirstPass:", StringComparison.Ordinal)];

        Assert.Multiple(() =>
        {
            Assert.That(block, Does.Contain("IdentityBlockState.Stopped => T(\"Arrêtées\")"), "pastille propre");
            Assert.That(stopped, Does.Contain("OpenPrepAsync").And.Contain("OpenTokenAsync"), "le chemin du retour : préparation, puis jeton collé");
            Assert.That(stopped, Does.Contain("LastTokenEnd"), "fin des jetons gardés");
            Assert.That(block, Does.Contain("data.State is IdentityBlockState.Active or IdentityBlockState.ReadFailed or IdentityBlockState.Stopped"), "comptes gardés listés");
            Assert.That(block, Does.Contain("IdentityBlockState.Disabled or IdentityBlockState.FirstPass or IdentityBlockState.Stopped"), "ni Relancer ni Désactiver : lecture seule");
        });
    }

    // In "view as", the block still offered "Paste the creation token", the only write action left on the page.
    [Test]
    public void IdentityBlock_WhenViewingAs_ShouldOfferNoWriteGesture()
    {
        var block = Read("Wilco.Web", "Pages", "Datacenters", "DatacenterIdentities.razor").ReplaceLineEndings("\n");
        var markup = block[..block.IndexOf("@code {", StringComparison.Ordinal)];
        var gestures = markup.Split('\n').Select((line, index) => (line, index))
            .Where(l => l.line.Contains("<button", StringComparison.Ordinal)
                        && (l.line.Contains("OpenTokenAsync", StringComparison.Ordinal) || l.line.Contains("OpenStopAsync", StringComparison.Ordinal) || l.line.Contains("\"RunAsync\"", StringComparison.Ordinal)))
            .ToList();
        var lines = markup.Split('\n');

        Assert.Multiple(() =>
        {
            Assert.That(block, Does.Contain("private bool CanWrite => !_Access.IsViewingAs;"));
            Assert.That(gestures, Has.Count.EqualTo(5), "jeton (2 états), relancer, désactiver (2 états)");
            foreach (var (line, index) in gestures)
                Assert.That(lines[index - 2], Does.Contain("CanWrite"), $"geste hors « CanWrite » : {line.Trim()[..60]}");
        });
    }

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path]));
}
