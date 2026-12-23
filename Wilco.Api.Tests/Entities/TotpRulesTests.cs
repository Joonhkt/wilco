using System.Text;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>TOTP of root@pam: base32, otpauth:// address, RFC 6238 codes, and the QR code that shows it.</summary>
[TestFixture]
public sealed class TotpRulesTests
{
    /// <summary>RFC 6238 secret (appendix B): "12345678901234567890" in ASCII.</summary>
    private static readonly string _RfcSecret = TotpRules.Base32(Encoding.ASCII.GetBytes("12345678901234567890"));

    [Test]
    public void Base32_ShouldFollowRfc4648WithoutPadding()
    {
        Assert.Multiple(() =>
        {
            Assert.That(TotpRules.Base32("foobar"u8), Is.EqualTo("MZXW6YTBOI"));
            Assert.That(TotpRules.Base32("f"u8), Is.EqualTo("MY"));
            Assert.That(_RfcSecret, Is.EqualTo("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ"));
            Assert.That(TotpRules.FromBase32("mzxw 6ytb oi"), Is.EqualTo("foobar"u8.ToArray()), "minuscules et espaces acceptés");
            Assert.That(TotpRules.FromBase32("MZX1"), Is.Null);
        });
    }

    [TestCase(59L, "287082")]
    [TestCase(1111111109L, "081804")]
    [TestCase(1234567890L, "005924")]
    [TestCase(2000000000L, "279037")]
    public void Code_WithTheRfc6238Secret_ShouldGiveTheSixLastDigitsOfTheVectors(long seconds, string expected) =>
        Assert.That(TotpRules.Code(_RfcSecret, DateTimeOffset.FromUnixTimeSeconds(seconds)), Is.EqualTo(expected));

    [Test]
    public void Accepts_ShouldTakeThePeriodBeforeAndAfterButNothingFurther()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1234567890);
        Assert.Multiple(() =>
        {
            Assert.That(TotpRules.Accepts(_RfcSecret, "005924", now), Is.True);
            Assert.That(TotpRules.Accepts(_RfcSecret, TotpRules.Code(_RfcSecret, now.AddSeconds(-30)), now), Is.True);
            Assert.That(TotpRules.Accepts(_RfcSecret, TotpRules.Code(_RfcSecret, now.AddSeconds(-90)), now), Is.False);
            Assert.That(TotpRules.Accepts(_RfcSecret, null, now), Is.False);
        });
    }

    [Test]
    public void NewSecret_ShouldBeTwentyRandomBytesAndItsUriAcceptedByTheScript()
    {
        var secret = TotpRules.NewSecret();
        var uri = TotpRules.Uri("wilco Paris DC1", "root@pam", secret);

        Assert.Multiple(() =>
        {
            Assert.That(secret, Has.Length.EqualTo(32));
            Assert.That(TotpRules.FromBase32(secret), Has.Length.EqualTo(20));
            Assert.That(TotpRules.NewSecret(), Is.Not.EqualTo(secret));
            Assert.That(uri, Does.StartWith("otpauth://totp/wilco%20Paris%20DC1:root%40pam?secret=" + secret));
            Assert.That(uri, Does.EndWith("&issuer=wilco%20Paris%20DC1&algorithm=SHA1&digits=6&period=30"));
            Assert.That(NodeSshRules.IsTotpUri(uri), Is.True);
        });
    }

    [Test]
    public void QrEncode_ShouldPickTheSmallestVersionAndDrawTheFinderPatterns()
    {
        var small = QrCode.Encode("HELLO WORLD")!;
        var uri = QrCode.Encode(TotpRules.Uri("wilco Paris DC1", "root@pam", TotpRules.NewSecret()))!;

        Assert.Multiple(() =>
        {
            Assert.That(small.Version, Is.EqualTo(1));
            Assert.That(small.Size, Is.EqualTo(21));
            Assert.That(uri.Version, Is.InRange(6, 9), "adresse otpauth:// d'environ 150 caractères");
            foreach (var (x, y) in new[] { (0, 0), (small.Size - 7, 0), (0, small.Size - 7) })
            {
                Assert.That(small[x, y] && small[x + 6, y] && small[x, y + 6] && small[x + 6, y + 6], Is.True, "coins du repère");
                Assert.That(small[x + 1, y + 1], Is.False, "anneau clair");
                Assert.That(small[x + 3, y + 3], Is.True, "centre foncé");
            }

            Assert.That(small[8, small.Size - 8], Is.True, "module foncé fixe");
            Assert.That(Enumerable.Range(8, small.Size - 16).Select(i => small[i, 6]), Is.EqualTo(Enumerable.Range(8, small.Size - 16).Select(i => i % 2 == 0)),
                "ligne de synchronisation");
            Assert.That(QrCode.Encode(new string('x', 300)), Is.Null, "au-delà de la version 10");
        });
    }

    [Test]
    public void QrFormatBits_ShouldCarryCorrectionMAndTheChosenMask()
    {
        var qr = QrCode.Encode("otpauth://totp/x:root%40pam?secret=ABCDEFGH")!;
        // Format bits around the top left finder pattern (bits 0 to 14), mask 0x5412 removed: M correction (00) and the mask.
        var bits = 0;
        for (var i = 0; i <= 5; i++)
            bits |= (qr[8, i] ? 1 : 0) << i;
        bits |= (qr[8, 7] ? 1 : 0) << 6;
        bits |= (qr[8, 8] ? 1 : 0) << 7;
        bits |= (qr[7, 8] ? 1 : 0) << 8;
        for (var i = 9; i < 15; i++)
            bits |= (qr[14 - i, 8] ? 1 : 0) << i;
        var data = (bits ^ 0x5412) >> 10;

        Assert.That(data, Is.EqualTo(qr.Mask), "niveau M (00) suivi du masque");
    }

    [Test]
    public void ToSvg_ShouldDrawOneSquarePerDarkModuleWithAQuietZone()
    {
        var qr = QrCode.Encode("a")!;
        var svg = qr.ToSvg();
        var dark = Enumerable.Range(0, qr.Size).Sum(y => Enumerable.Range(0, qr.Size).Count(x => qr[x, y]));

        Assert.Multiple(() =>
        {
            Assert.That(svg, Does.StartWith("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 29 29\""));
            Assert.That(svg.Split("h1v1h-1z").Length - 1, Is.EqualTo(dark));
            Assert.That(svg, Does.Contain("M4,4h1v1h-1z"), "repère décalé de la marge");
        });
    }
}
