using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Absolute link of an outgoing message, shared by the sending and the "What is sent" preview (pure core).</summary>
[TestFixture]
public sealed class AbsoluteLinkRulesTests
{
    [Test]
    public void Absolute_WhenPublicUrlIsSet_ShouldUseItAndNeverInventOne() =>
        Assert.Multiple(() =>
        {
            Assert.That(AbsoluteLinkRules.Absolute("https://labo-wilco.example.org/", "/integrations"), Is.EqualTo("https://labo-wilco.example.org/integrations"));
            Assert.That(AbsoluteLinkRules.Absolute(null, "/integrations"), Is.Null, "adresse publique non réglée : pas de lien");
            Assert.That(AbsoluteLinkRules.Absolute("https://x.test", "//evil.example/x"), Is.Null);
        });
}
