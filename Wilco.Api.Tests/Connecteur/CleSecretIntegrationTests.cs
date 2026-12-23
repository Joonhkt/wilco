using Wilco.Connecteur.Coffre;

namespace Wilco.Api.Tests.Connecteur;

[TestFixture]
public sealed class CleSecretIntegrationTests
{
    [Test]
    public void DeLIntegration_WhenColumnAndRowAreGiven_ShouldNameThemWithoutTheSecret()
    {
        var cle = CleSecret.DeLIntegration("Webhooks.Secret", "abc123");

        Assert.Multiple(() =>
        {
            Assert.That(cle.Sorte, Is.EqualTo(SorteSecret.Integration));
            Assert.That(cle.Texte, Is.EqualTo("Integration/Webhooks.Secret/abc123"));
            Assert.That(cle.ToString(), Is.EqualTo(cle.Texte));
        });
    }

    [TestCase("")]
    [TestCase("a/b")]
    [TestCase("a\nb")]
    public void DeLIntegration_WhenTheRowIdIsInvalid_ShouldThrow(string id) =>
        Assert.That(() => CleSecret.DeLIntegration("Webhooks.Url", id), Throws.ArgumentException);
}
