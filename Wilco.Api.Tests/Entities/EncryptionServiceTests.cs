using System.Security.Cryptography;
using Entities.Services;
using Microsoft.Extensions.Configuration;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class EncryptionServiceTests
{
    private static EncryptionService Create(string? key = null) =>
        new(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Encryption:MasterKey"] = key ?? Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) })
            .Build());

    [Test]
    public void Encrypt_WhenPlainText_ShouldRoundTripWithPrefix()
    {
        var service = Create();

        var encrypted = service.Encrypt("9f1c2d3e-secret")!;

        Assert.Multiple(() =>
        {
            Assert.That(encrypted, Does.StartWith("ENC:"));
            Assert.That(encrypted, Does.Not.Contain("9f1c2d3e"));
            Assert.That(service.Decrypt(encrypted), Is.EqualTo("9f1c2d3e-secret"));
        });
    }

    [Test]
    public void Encrypt_WhenCalledTwice_ShouldUseRandomIv()
    {
        var service = Create();
        var first = service.Encrypt("abc");
        var second = service.Encrypt("abc");
        Assert.That(first, Is.Not.EqualTo(second));
    }

    [Test]
    public void Decrypt_WhenTampered_ShouldThrow()
    {
        var service = Create();
        var raw = Convert.FromBase64String(service.Encrypt("abc")![4..]);
        raw[^1] ^= 0xff;

        Assert.Throws<ArgumentException>(() => service.Decrypt("ENC:" + Convert.ToBase64String(raw)));
    }

    [Test]
    public void Decrypt_WhenOtherKey_ShouldThrow()
    {
        var encrypted = Create().Encrypt("abc")!;
        Assert.Throws<ArgumentException>(() => Create().Decrypt(encrypted));
    }

    [TestCase("")]
    [TestCase("pas-du-base64!")]
    [TestCase("c2hvcnQ=")]
    public void Constructor_WhenKeyInvalid_ShouldFailFast(string key) =>
        Assert.Throws<InvalidOperationException>(() => Create(key));

    // Fixed vectors (key 0..31, IV 100..111): the format stored in the database ("ENC:" + base64 of IV[12] + ciphertext + tag[16]) never changes.
    private const string FixedKey = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=";

    [Test]
    public void Decrypt_WhenStoredCiphertext_ShouldReadExistingFormat() =>
        Assert.That(Create(FixedKey).Decrypt("ENC:ZGVmZ2hpamtsbW5vIn6qCRfEJuhbWJxB4wNbnkN4VaItaGHl4HoccXy+F0k="), Is.EqualTo("jeton-pve:é9f1c"));

    [Test]
    public void DecryptBytes_WhenStoredCiphertext_ShouldReadExistingFormat() =>
        Assert.That(Create(FixedKey).DecryptBytes(Convert.FromBase64String("ZGVmZ2hpamtsbW5vSRndnJKPbMcXiZlGEG2izY/pm9U=")), Is.EqualTo(new byte[] { 1, 2, 3, 250 }));

    [Test]
    public void Encrypt_WhenRoundTrip_ShouldKeepIvCipherTagLayout()
    {
        var service = Create(FixedKey);
        var raw = Convert.FromBase64String(service.Encrypt("abc")![4..]);
        Assert.Multiple(() =>
        {
            Assert.That(raw, Has.Length.EqualTo(12 + 3 + 16));
            Assert.That(service.DecryptBytes(raw), Is.EqualTo("abc"u8.ToArray()));
            Assert.That(service.Decrypt("ENC:" + Convert.ToBase64String(service.EncryptBytes("abc"u8.ToArray()))), Is.EqualTo("abc"));
        });
    }

    [TestCase(null, ExpectedResult = false)]
    [TestCase("abc", ExpectedResult = false)]
    [TestCase("ENC:abc", ExpectedResult = true)]
    public bool IsEncrypted_WhenValue_ShouldCheckPrefix(string? value) => Create(FixedKey).IsEncrypted(value);

    [Test]
    public void Encrypt_WhenNull_ShouldReturnNull() => Assert.That(Create(FixedKey).Encrypt(null), Is.Null);
}
