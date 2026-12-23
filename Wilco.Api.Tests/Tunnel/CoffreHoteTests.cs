using Wilco.Connecteur.Coffre;
using Wilco.Connecteur.Host;

namespace Wilco.Api.Tests.Tunnel;

[TestFixture]
public sealed class CoffreHoteTests
{
    [Test]
    public void JetonProvisionnement_WhenDatacenterUnknown_ShouldRefuseWithoutWriting()
    {
        var coffre = Substitute.For<ICoffreSecrets>();

        var code = CoffreHote.JetonProvisionnement(coffre, "autre", ["dc1"], new StringReader("SECRET\n"), TextWriter.Null, TextWriter.Null);

        Assert.Multiple(() =>
        {
            Assert.That(code, Is.EqualTo(1));
            coffre.DidNotReceiveWithAnyArgs().Ecrire(default!, default!);
        });
    }

    [Test]
    public void JetonProvisionnement_WhenSecretGiven_ShouldWriteItToTheVaultAndNeverPrintIt()
    {
        var coffre = Substitute.For<ICoffreSecrets>();
        var sortie = new StringWriter();

        var code = CoffreHote.JetonProvisionnement(coffre, "dc1", ["dc1"], new StringReader("  SECRET-PROVISION \n"), sortie, TextWriter.Null);

        Assert.Multiple(() =>
        {
            Assert.That(code, Is.Zero);
            coffre.Received(1).Ecrire(Arg.Is<CleSecret>(c => c.Texte == CleSecret.DuProvisionnement("dc1").Texte), "SECRET-PROVISION");
            Assert.That(sortie.ToString(), Does.Not.Contain("SECRET"));
        });
    }

    [Test]
    public void JetonProvisionnement_WhenInputEmpty_ShouldRemoveTheToken()
    {
        var coffre = Substitute.For<ICoffreSecrets>();

        CoffreHote.JetonProvisionnement(coffre, "dc1", ["dc1"], new StringReader(""), TextWriter.Null, TextWriter.Null);

        coffre.Received(1).Effacer(Arg.Is<CleSecret>(c => c.Texte == CleSecret.DuProvisionnement("dc1").Texte));
    }
}
