using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class NodeScriptVersionTests
{
    private static int R(string text) => NodeScriptVersion.Parse(text) ?? 0;

    [Test]
    public void Parse_WhenReleaseCandidate_ShouldRankAboveEveryBetaAndBelowTheFinal() =>
        Assert.Multiple(() =>
        {
            Assert.That(R("1.0.0-rc.1"), Is.GreaterThan(R("1.0.0-beta.2")));
            Assert.That(R("1.0.0-rc.1"), Is.GreaterThan(R("1.0.0-beta.99")));
            Assert.That(R("1.0.0-rc.2"), Is.GreaterThan(R("1.0.0-rc.1")));
            Assert.That(R("1.0.0-rc.9"), Is.LessThan(R("1.0.0")));
            Assert.That(R("1.0.0-rc.1"), Is.GreaterThan(R("0.99.99.8999")));
        });

    [TestCase("1.0.0-rc.1")]
    [TestCase("1.0.0-rc.12")]
    [TestCase("1.0.0-beta.1")]
    [TestCase("1.0.0-beta.2")]
    [TestCase("1.0.0")]
    [TestCase("1.2.3.4")]
    public void Text_WhenParsed_ShouldRenderTheVersionAsWritten(string text) =>
        Assert.That(NodeScriptVersion.Text(NodeScriptVersion.Parse(text)), Is.EqualTo(text));

    [Test]
    public void Parse_WhenBeta_ShouldKeepItsRank() =>
        Assert.Multiple(() =>
        {
            Assert.That(R("1.0.0-beta.1"), Is.EqualTo(1_099_999_001), "un nœud déjà équipé reste à jour");
            Assert.That(R("1.0.0-beta.2"), Is.EqualTo(1_099_999_002));
        });

    [Test]
    public void Script_WhenEmbeddedVersionIsRead_ShouldBeRankable() =>
        Assert.That(NodeScriptVersion.Text(NodeScriptVersion.Script), Is.EqualTo(NodeScriptVersion.ScriptText),
            "la version du script doit se lire comme un rang, sinon le script des nœuds ne se met plus à jour");
}
