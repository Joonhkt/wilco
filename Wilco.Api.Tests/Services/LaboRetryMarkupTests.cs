namespace Wilco.Api.Tests.Services;

/// <summary>"Start again" on a failed creation: same choices, the failed environment deleted at the new creation.</summary>
[TestFixture]
public sealed class LaboRetryMarkupTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("FailedCard_ShouldOfferRetryThatReopensTheDialogWithTheSameChoices", FailedCard_ShouldOfferRetryThatReopensTheDialogWithTheSameChoices),
            ("CreateAsync_WhenRetrying_ShouldOnlyReplaceTheCallersFailedEnvironment", CreateAsync_WhenRetrying_ShouldOnlyReplaceTheCallersFailedEnvironment));

        void FailedCard_ShouldOfferRetryThatReopensTheDialogWithTheSameChoices()
        {
            var page = Read("Wilco.Web", "Pages", "Labo", "AccueilLabo.razor");
            var dialog = Read("Wilco.Web", "Pages", "Labo", "LaboNewDialog.razor");

            Assert.Multiple(() =>
            {
                Assert.That(page, Does.Contain("RetryAsync(env)").And.Contain("_NewDialog.ShowAsync(env)"), "bouton sur la carte en échec");
                Assert.That(dialog, Does.Contain("ReplacesEnvironmentId = _Replaces?.Id").And.Contain("Restore(c, retry, maxDays)"), "choix repris, ancien environnement désigné");
                Assert.That(dialog, Does.Contain("UsedEnvs(c), UsedMemory(c)"), "l'environnement remplacé ne compte pas dans le quota du formulaire");
            });
        }

        void CreateAsync_WhenRetrying_ShouldOnlyReplaceTheCallersFailedEnvironment()
        {
            var service = Read("Wilco.Api", "Services", "LaboService.Creation.cs");

            Assert.Multiple(() =>
            {
                Assert.That(service, Does.Contain("e.Id == request.ReplacesEnvironmentId && e.State == LaboState.Failed").And.Contain("Messages.Error_Labo_RetryNotFailed"),
                    "seulement un environnement en échec, parmi ceux de la personne");
                Assert.That(service, Does.Contain("e.Name == request.Name && e.Id != replaced?.Id").And.Contain("e.State != LaboState.Deleting && e.Id != replaced?.Id"), "nom et quota libérés");
                Assert.That(service, Does.Contain("await DeleteAsync(replaced.Id, user, access, ct)"), "suppression par le geste habituel (audité)");
            });
        }
    }

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path]));
}
