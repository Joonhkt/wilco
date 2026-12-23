using System.Text.RegularExpressions;
using Entities.Services;

namespace Wilco.Api.Tests.Web;

/// <summary>"Guest agent" page: a failed reading shows (alert, "Retry"), an unreadable datacenter is not declared healthy.</summary>
[TestFixture]
public sealed class GuestAgentPageTests
{
    private static string Page() => ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Tools", "GuestAgentPage.razor"));

    [Test]
    public void LectureEnEchecAfficheErreurEtReessayer()
    {
        var page = Page();
        var failure = Regex.Match(page, @"if \(!dashboard\.Success.*?return;", RegexOptions.Singleline);

        Assert.Multiple(() =>
        {
            Assert.That(failure.Success, Is.True, "la branche d'échec de la lecture du tableau de bord");
            // The reading starts from OnAfterRenderAsync: without StateHasChanged, the stored error is never drawn and the spinner turns forever.
            Assert.That(failure.Value, Does.Contain("StateHasChanged()"), "l'échec redessine la page avant de sortir");
            Assert.That(page, Does.Contain("<ApiErrorAlert Error=\"_Error\" OnRetry=\"() => LoadAsync(false)\"/>"), "alerte avec « Réessayer »");
        });
    }

    [Test]
    public void DatacenterIllisibleNAffichePasToutVaBien()
    {
        var page = Page();
        var empty = page[page.IndexOf("_Rows.Count == 0", StringComparison.Ordinal)..];
        empty = empty[..empty.IndexOf("else if (_Loaded)", StringComparison.Ordinal)];

        Assert.Multiple(() =>
        {
            Assert.That(empty, Does.Contain("GuestAgentTriageRules.EmptyVerdict(_Datacenters.Count, _Failed.Count)"), "le message vide dépend des datacenters lus");
            Assert.That(empty, Does.Contain("Aucune VM sans agent sur les datacenters lus."));
            Assert.That(page, Does.Contain("_Loaded && _Error is null && _Rows.Count == 0"), "jamais de message vide à côté d'une erreur de lecture");
        });
    }

    [Test]
    public void EmptyVerdict_WhenSomeDatacentersAreUnreadable_ShouldNotClaimEveryVmIsFine() =>
        Assert.Multiple(() =>
        {
            Assert.That(GuestAgentTriageRules.EmptyVerdict(0, 0), Is.EqualTo(GuestAgentEmptyVerdict.NoDatacenter));
            Assert.That(GuestAgentTriageRules.EmptyVerdict(3, 0), Is.EqualTo(GuestAgentEmptyVerdict.AllRead));
            Assert.That(GuestAgentTriageRules.EmptyVerdict(3, 1), Is.EqualTo(GuestAgentEmptyVerdict.SomeRead));
            Assert.That(GuestAgentTriageRules.EmptyVerdict(3, 3), Is.EqualTo(GuestAgentEmptyVerdict.NoneRead));
            Assert.That(GuestAgentTriageRules.EmptyVerdict(1, 1), Is.EqualTo(GuestAgentEmptyVerdict.NoneRead));
        });
}
