using Entities.Models;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Services;

/// <summary>Clone of a lab VM: its number is forgotten only when it is certain that nothing was started.</summary>
[TestFixture]
public sealed class LaboCloneOutcomeTests
{
    private static ProxmoxApiException Answer(int? status) => new(ApiErrorCodes.ProxmoxUnreachable, "x", 502, status, null, "DC 1");

    [TestCase(null)]
    [TestCase(502)]
    [TestCase(504)]
    [TestCase(596)]
    [TestCase(599)]
    public void SurelyNotCloned_WhenTheAnswerIsLostOnTheWay_ShouldBeFalse(int? status) => Assert.That(LaboService.SurelyNotCloned(Answer(status)), Is.False);

    [TestCase(CodesTunnel.IssueInconnue)]
    [TestCase(CodesTunnel.Delai)]
    public void SurelyNotCloned_WhenTheRemoteConnectorLosesTheAnswer_ShouldBeFalse(string code) =>
        Assert.That(LaboService.SurelyNotCloned(EmetteurOrdres.Refus(new Resultat("o1", StatutResultat.Refuse, code, null, null, null, null, 0), TestData.Datacenter())),
            Is.False);

    [Test]
    public void SurelyNotCloned_WhenProxmoxOrWilcoRefuses_ShouldBeTrue() =>
        Assert.Multiple(() =>
        {
            Assert.That(LaboService.SurelyNotCloned(Answer(500)), Is.True, "numéro déjà pris");
            Assert.That(LaboService.SurelyNotCloned(Answer(403)), Is.True);
            Assert.That(LaboService.SurelyNotCloned(ApiException.InvalidState("refusé")), Is.True);
        });
}
