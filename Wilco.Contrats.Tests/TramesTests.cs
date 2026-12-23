namespace Wilco.Contrats.Tests;

[TestFixture]
public sealed class TramesTests
{
    [Test]
    public void Lire_WhenFrameWritten_ShouldGiveSameChannelTypeAndPayload()
    {
        byte[] octets = CodecTrames.Ecrire(new Trame(0x01020304, TypeTrame.Ordre, new byte[] { 9, 8, 7 }));

        Trame? lue = CodecTrames.Lire(octets);

        Assert.Multiple(() =>
        {
            Assert.That(octets[..5], Is.EqualTo(new byte[] { 1, 2, 3, 4, (byte)TypeTrame.Ordre }), "canal u32 gros-boutiste puis type u8");
            Assert.That(lue?.Canal, Is.EqualTo(0x01020304u));
            Assert.That(lue?.Type, Is.EqualTo(TypeTrame.Ordre));
            Assert.That(lue?.Charge.ToArray(), Is.EqualTo(new byte[] { 9, 8, 7 }));
        });
    }

    [Test]
    public void Lire_WhenTooShortTooBigOrUnknownType_ShouldReturnNull()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CodecTrames.Lire(new byte[] { 0, 0, 0, 0 }), Is.Null);
            Assert.That(CodecTrames.Lire(new byte[20], tailleMax: 10), Is.Null);
            Assert.That(CodecTrames.Lire(new byte[] { 0, 0, 0, 0, 200 }), Is.Null);
        });
    }

    [Test]
    public void Ecrire_WhenFrameExceedsMaximum_ShouldThrow()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => CodecTrames.Ecrire(new Trame(0, TypeTrame.Donnees, new byte[100]), tailleMax: 50));
    }

    [Test]
    public void LireNonVerifie_WhenPayloadIsGarbage_ShouldReturnNull()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Correlation.LireNonVerifie(new EnveloppeSignee(1, "k", "@@@", "x")), Is.Null);
            Assert.That(Correlation.LireNonVerifie(new EnveloppeSignee(1, "k", "e30", "x")), Is.Null);
            Assert.That(Correlation.LireNonVerifie(null), Is.Null);
        });
    }
}
