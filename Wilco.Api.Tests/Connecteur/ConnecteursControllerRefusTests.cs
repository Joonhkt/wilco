using Wilco.Api.Controllers;
using Wilco.Connecteur.MiseAJour;
using Wilco.Connecteur.Zone;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Connecteur;

/// <summary>Refusal of a connector update request: a stated cause, never "Ordre refusé par le connecteur ()".</summary>
[TestFixture]
public sealed class ConnecteursControllerRefusTests
{
    private static Resultat Erreur(string? code, string? raison) => new("o1", StatutResultat.Erreur, code, null, raison, null, null, 1);

    [Test]
    public void Update_DossierIllisible_MessageSansParentheseVide()
    {
        var dossier = ConnecteursController.RefusMiseAJour(Erreur(CodesMiseAJour.DossierIllisible, "Dossier de mise à jour illisible"), "Prod 3");
        var sansCode = ConnecteursController.RefusMiseAJour(Erreur(null, "cause inattendue"), "Prod 3");
        var sansOutil = ConnecteursController.RefusMiseAJour(Erreur(CodesVeto.CorpsInattendu, ""), "Prod 3");

        Assert.Multiple(() =>
        {
            Assert.That(dossier.StatusCode, Is.EqualTo(409), "état de la VM à régler, pas un refus de droit");
            Assert.That(dossier.Message, Does.Contain("Prod 3").And.Contain("/var/lib/wilco-connecteur-maj"));
            Assert.That(sansCode.Message, Does.Not.Contain("()").And.Contain("cause inattendue"));
            Assert.That(sansCode.StatusCode, Is.EqualTo(403));
            Assert.That(sansOutil.StatusCode, Is.EqualTo(400));
        });
    }
}
