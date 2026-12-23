namespace Wilco.Contrats.Tests;

[TestFixture]
public sealed class VersionsContratTests
{
    [TestCase(new[] { 1, 2, 3 }, 3, 3)]
    [TestCase(new[] { 1, 2 }, 3, 2)]
    [TestCase(new[] { 1 }, 3, null)]
    [TestCase(new[] { 4 }, 3, null)]
    [TestCase(new int[0], 3, null)]
    public void Negocier_WhenConnectorAnnouncesVersions_ShouldPickHighestOfNAndNMinusOne(int[] versions, int courante, int? attendue)
    {
        Assert.That(VersionsContrat.Negocier(versions, courante), Is.EqualTo(attendue));
    }

    [Test]
    public void NumeroOrdre_WhenGenerated_ShouldBeUnique128BitHex()
    {
        HashSet<string> numeros = [.. Enumerable.Range(0, 1000).Select(_ => NumeroOrdre.Nouveau())];

        Assert.Multiple(() =>
        {
            Assert.That(numeros, Has.Count.EqualTo(1000));
            Assert.That(numeros.All(NumeroOrdre.EstValide), Is.True);
            Assert.That(NumeroOrdre.EstValide("0123456789ABCDEF0123456789ABCDEF"), Is.False);
        });
    }
}
