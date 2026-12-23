using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Entities.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Configuration export package: manifest, parts, secret encryption, version rule, line-by-line report.</summary>
[TestFixture]
public sealed class ConfigurationPackageTests
{
    private static ConfigurationManifest Manifest(params ConfigurationPartInfo[] parts) => new()
    {
        AppVersion = "1.2.1", ExportedAt = new DateTimeOffset(2026, 10, 26, 14, 32, 0, TimeSpan.Zero), ExportedBy = "admin", Parts = parts
    };

    private static JsonObject Row(string id, string value) => new() { ["id"] = id, ["value"] = value };

    [Test]
    public void Imports_WhenTheFileIsOlderThanTheTable_ShouldNeitherReadNorEmptyIt()
    {
        // An export from before Docker hosts ("Datacenters" without "DockerHosts") does not empty the Docker hosts in "Replace" mode.
        var oldPart = new JsonObject { ["Endpoints"] = new JsonArray() };
        var newPart = new JsonObject { ["Endpoints"] = new JsonArray(), ["DockerHosts"] = new JsonArray(), ["DockerKeys"] = new JsonArray() };

        Assert.Multiple(() =>
        {
            Assert.That(ConfigurationPackage.Imports(oldPart, "DockerHosts", secretsOnly: false, secretsExcluded: false), Is.False);
            Assert.That(ConfigurationPackage.Imports(oldPart, "Endpoints", secretsOnly: false, secretsExcluded: true), Is.True);
            Assert.That(ConfigurationPackage.Imports(newPart, "DockerHosts", secretsOnly: false, secretsExcluded: false), Is.True);
            Assert.That(ConfigurationPackage.Imports(newPart, "DockerKeys", secretsOnly: true, secretsExcluded: true), Is.False);
            Assert.That(ConfigurationPackage.Imports(newPart, "DockerKeys", secretsOnly: true, secretsExcluded: false), Is.True);
        });
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("CompareVersion_WhenFileVersionGiven_ShouldClassifyIt", CompareVersion_WhenFileVersionGiven_ShouldClassifyIt),
            ("Write_WhenReadBack_ShouldGiveTheManifestAndEachPart", Write_WhenReadBack_ShouldGiveTheManifestAndEachPart),
            ("Cipher_WhenSamePassword_ShouldDecryptAndNeverKeepThePlainText", Cipher_WhenSamePassword_ShouldDecryptAndNeverKeepThePlainText),
            ("Cipher_WhenWrongPassword_ShouldRefuseTheCheckAndTheValues", Cipher_WhenWrongPassword_ShouldRefuseTheCheckAndTheValues),
            ("Accepts_WhenNewerOrInvalid_ShouldRefuse", Accepts_WhenNewerOrInvalid_ShouldRefuse),
            ("Compare_WhenMerge_ShouldCountAddedReplacedUnchangedAndIgnored", Compare_WhenMerge_ShouldCountAddedReplacedUnchangedAndIgnored),
            ("Compare_WhenOnlyAnIgnoredColumnDiffers_ShouldSayUnchanged", Compare_WhenOnlyAnIgnoredColumnDiffers_ShouldSayUnchanged),
            ("Compare_WhenOnlyTheLastLoginDiffers_ShouldSayUnchanged", Compare_WhenOnlyTheLastLoginDiffers_ShouldSayUnchanged),
            ("Read_WhenManifestMissing_ShouldRefuse", Read_WhenManifestMissing_ShouldRefuse),
            ("Read_WhenAFileIsTooLarge_ShouldRefuse", Read_WhenAFileIsTooLarge_ShouldRefuse),
            ("Compare_WhenReplace_ShouldCountWhatIsNotInTheFileAsRemoved", Compare_WhenReplace_ShouldCountWhatIsNotInTheFileAsRemoved),
            ("FileName_WhenZoneIsParis_ShouldUseLocalTime", FileName_WhenZoneIsParis_ShouldUseLocalTime),
            ("Read_WhenNotAZip_ShouldRefuse", Read_WhenNotAZip_ShouldRefuse));

        void CompareVersion_WhenFileVersionGiven_ShouldClassifyIt()
        {
            (string? file, string app, ConfigurationVersionStatus expected)[] cases =
            [
                ("1.2.1", "1.2.1", ConfigurationVersionStatus.Same),
                ("1.2", "1.2.0", ConfigurationVersionStatus.Same),
                ("1.1.2.1", "1.2.1", ConfigurationVersionStatus.Older),
                ("1.2.2", "1.2.1", ConfigurationVersionStatus.Newer),
                ("1.2.1+abc", "1.2.1", ConfigurationVersionStatus.Same),
                ("n'importe quoi", "1.2.1", ConfigurationVersionStatus.Invalid),
                (null, "1.2.1", ConfigurationVersionStatus.Invalid),
            ];
            var fautes = new List<string>();
            foreach (var (file, app, expected) in cases)
            {
                var obtenu = ConfigurationImportRules.CompareVersion(file, app);
                if (!Equals(obtenu, expected))
                    fautes.Add($"({file}, {app}) : attendu {expected}, obtenu {obtenu}");
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Write_WhenReadBack_ShouldGiveTheManifestAndEachPart()
        {
            var part = new JsonObject { ["AppSettings"] = new JsonArray(Row("a", "1"), Row("b", "2")) };
            var bytes = ConfigurationPackage.Write(Manifest(new ConfigurationPartInfo(ConfigurationParts.Settings, "reglages.json", 2)),
                new Dictionary<string, JsonObject> { [ConfigurationParts.Settings] = part });

            var content = ConfigurationPackage.Read(bytes, 1_000_000);

            Assert.Multiple(() =>
            {
                Assert.That(content.Manifest.AppVersion, Is.EqualTo("1.2.1"));
                Assert.That(content.Manifest.Parts.Single().Count, Is.EqualTo(2));
                Assert.That(ConfigurationPackage.Rows(content.Parts[ConfigurationParts.Settings], "AppSettings").Select(r => (string?)r["id"]),
                    Is.EqualTo(new[] { "a", "b" }));
                Assert.That(ConfigurationPackage.Rows(content.Parts[ConfigurationParts.Settings], "Absente"), Is.Empty);
            });
        }

        void Cipher_WhenSamePassword_ShouldDecryptAndNeverKeepThePlainText()
        {
            var salt = ConfigurationCipher.NewSalt();
            var cipher = ConfigurationCipher.Derive("export-secret", salt, 1000);

            var encrypted = cipher.Encrypt("jeton-tres-secret");

            Assert.Multiple(() =>
            {
                Assert.That(encrypted, Does.StartWith(ConfigurationCipher.Prefix));
                Assert.That(encrypted, Does.Not.Contain("jeton-tres-secret"));
                Assert.That(ConfigurationCipher.Derive("export-secret", salt, 1000).TryDecrypt(encrypted, out var plain), Is.True);
                Assert.That(plain, Is.EqualTo("jeton-tres-secret"));
                Assert.That(cipher.Encrypt("jeton-tres-secret"), Is.Not.EqualTo(encrypted), "nonce neuf à chaque valeur");
            });
        }

        void Cipher_WhenWrongPassword_ShouldRefuseTheCheckAndTheValues()
        {
            var salt = ConfigurationCipher.NewSalt();
            var good = ConfigurationCipher.Derive("bon", salt, 1000);
            var check = good.NewCheck();
            var bad = ConfigurationCipher.Derive("mauvais", salt, 1000);

            Assert.Multiple(() =>
            {
                Assert.That(good.Matches(check), Is.True);
                Assert.That(bad.Matches(check), Is.False);
                Assert.That(bad.TryDecrypt(good.Encrypt("x"), out _), Is.False);
                Assert.That(good.TryDecrypt("en clair", out _), Is.False);
            });
        }

        void Accepts_WhenNewerOrInvalid_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ConfigurationImportRules.Accepts(ConfigurationVersionStatus.Same), Is.True);
                Assert.That(ConfigurationImportRules.Accepts(ConfigurationVersionStatus.Older), Is.True);
                Assert.That(ConfigurationImportRules.Accepts(ConfigurationVersionStatus.Newer), Is.False);
                Assert.That(ConfigurationImportRules.Accepts(ConfigurationVersionStatus.Invalid), Is.False);
            });
        }

        void Compare_WhenMerge_ShouldCountAddedReplacedUnchangedAndIgnored()
        {
            var current = new Dictionary<string, JsonObject> { ["a"] = Row("a", "1"), ["b"] = Row("b", "2"), ["c"] = Row("c", "3") };
            var incoming = new (string?, JsonObject)[] { ("a", Row("a", "1")), ("b", Row("b", "20")), ("d", Row("d", "4")), ("d", Row("d", "5")), (null, Row("", "")) };

            var diff = ConfigurationImportRules.Compare(current, incoming, ConfigurationImportMode.Merge);

            Assert.That(diff, Is.EqualTo(new ConfigurationDiff(Added: 1, Replaced: 1, Unchanged: 1, Removed: 0, Ignored: 2)));
        }

        void Compare_WhenOnlyAnIgnoredColumnDiffers_ShouldSayUnchanged()
        {
            var current = new Dictionary<string, JsonObject> { ["a"] = new() { ["id"] = "a", ["tokenSecret"] = "chiffré en base" } };
            var incoming = new (string?, JsonObject)[] { ("a", new JsonObject { ["id"] = "a", ["tokenSecret"] = null }) };

            var diff = ConfigurationImportRules.Compare(current, incoming, ConfigurationImportMode.Merge, new HashSet<string> { "tokenSecret" });

            Assert.That(diff.Unchanged, Is.EqualTo(1));
        }

        void Compare_WhenOnlyTheLastLoginDiffers_ShouldSayUnchanged()
        {
            var current = new Dictionary<string, JsonObject> { ["a"] = new() { ["Id"] = "a", ["LastLoginAt"] = "2026-11-13T10:00:00Z" } };
            var incoming = new (string?, JsonObject)[] { ("a", new JsonObject { ["Id"] = "a", ["LastLoginAt"] = "2026-11-13T09:00:00Z" }) };

            var diff = ConfigurationImportRules.Compare(current, incoming, ConfigurationImportMode.Merge, ConfigurationImportRules.VolatileColumns);

            Assert.That(diff.Unchanged, Is.EqualTo(1));
        }

        void Read_WhenManifestMissing_ShouldRefuse()
        {
            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
                zip.CreateEntry("autre.json");

            Assert.Throws<ConfigurationPackageException>(() => ConfigurationPackage.Read(buffer.ToArray(), 1000));
        }

        void Read_WhenAFileIsTooLarge_ShouldRefuse()
        {
            var part = new JsonObject { ["AppSettings"] = new JsonArray(Row("a", new string('x', 5000))) };
            var bytes = ConfigurationPackage.Write(Manifest(new ConfigurationPartInfo(ConfigurationParts.Settings, "reglages.json", 1)),
                new Dictionary<string, JsonObject> { [ConfigurationParts.Settings] = part });

            Assert.Throws<ConfigurationPackageException>(() => ConfigurationPackage.Read(bytes, 2000));
        }

        void Compare_WhenReplace_ShouldCountWhatIsNotInTheFileAsRemoved()
        {
            var current = new Dictionary<string, JsonObject> { ["a"] = Row("a", "1"), ["b"] = Row("b", "2") };

            var diff = ConfigurationImportRules.Compare(current, [("a", Row("a", "1"))], ConfigurationImportMode.Replace);

            Assert.That(diff, Is.EqualTo(new ConfigurationDiff(0, 0, 1, 1, 0)));
        }

        void FileName_WhenZoneIsParis_ShouldUseLocalTime()
        {
            var paris = TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris");

            Assert.That(ConfigurationPackage.FileName(new DateTimeOffset(2026, 11, 1, 7, 33, 0, TimeSpan.Zero), paris), Is.EqualTo("wilco-config-2026-11-01-0833.zip"));
        }

        void Read_WhenNotAZip_ShouldRefuse() =>
            Assert.Throws<ConfigurationPackageException>(() => ConfigurationPackage.Read(Encoding.UTF8.GetBytes("pas un zip"), 1000));
    }
}
