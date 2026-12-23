using System.Text;
using System.Text.Json.Nodes;
using Entities.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Full database in the package: always encrypted, confirmation code, backups kept.</summary>
[TestFixture]
public sealed class ConfigurationDatabasePackageTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Write_WhenDatabaseIsGiven_ShouldReadItBackEncryptedAndDecryptOnlyWithThePassword", Write_WhenDatabaseIsGiven_ShouldReadItBackEncryptedAndDecryptOnlyWithThePassword),
            ("ConfirmationCode_WhenSameOrOtherContent_ShouldBeStableSixDigits", ConfirmationCode_WhenSameOrOtherContent_ShouldBeStableSixDigits),
            ("BackupsToDelete_WhenOverCountOrAge_ShouldListThem", BackupsToDelete_WhenOverCountOrAge_ShouldListThem));

        void Write_WhenDatabaseIsGiven_ShouldReadItBackEncryptedAndDecryptOnlyWithThePassword()
        {
            var salt = ConfigurationCipher.NewSalt();
            var cipher = ConfigurationCipher.Derive("bon-mot-de-passe", salt, 1000);
            var dump = Encoding.UTF8.GetBytes("PGDMP jeton-secret-en-base");
            var manifest = new ConfigurationManifest
            {
                AppVersion = "0.50.1", Secrets = ConfigurationSecrets.Encrypted, Salt = Convert.ToBase64String(salt), Iterations = 1000,
                Check = cipher.NewCheck(), DatabaseBytes = dump.Length
            };

            var content = ConfigurationPackage.Write(manifest, new Dictionary<string, JsonObject>(), cipher.EncryptBytes(dump));
            var package = ConfigurationPackage.Read(content, 1024 * 1024);

            Assert.Multiple(() =>
            {
                Assert.That(Encoding.Latin1.GetString(content), Does.Not.Contain("jeton-secret"), "rien en clair dans le fichier");
                Assert.That(cipher.TryDecryptBytes(package.Database, out var plain), Is.True);
                Assert.That(plain, Is.EqualTo(dump));
                Assert.That(ConfigurationCipher.Derive("mauvais-mot-de-passe", salt, 1000).TryDecryptBytes(package.Database, out _), Is.False);
            });
        }

        void ConfirmationCode_WhenSameOrOtherContent_ShouldBeStableSixDigits()
        {
            var code = ConfigurationImportRules.ConfirmationCode([1, 2, 3]);

            Assert.Multiple(() =>
            {
                Assert.That(code, Does.Match("^[0-9]{6}$"));
                Assert.That(ConfigurationImportRules.ConfirmationCode([1, 2, 3]), Is.EqualTo(code));
                Assert.That(ConfigurationImportRules.ConfirmationCode([1, 2, 4]), Is.Not.EqualTo(code));
            });
        }

        void BackupsToDelete_WhenOverCountOrAge_ShouldListThem()
        {
            var now = new DateTimeOffset(2026, 10, 26, 12, 0, 0, TimeSpan.Zero);
            (string, DateTimeOffset)[] backups = [("a", now.AddDays(-1)), ("b", now.AddDays(-40)), ("c", now.AddDays(-2)), ("d", now.AddDays(-3)), ("e", now.AddDays(-4))];

            Assert.That(ConfigurationImportRules.BackupsToDelete(backups, keep: 3, days: 30, now), Is.EquivalentTo(new[] { "b", "e" }));
        }
    }
}
