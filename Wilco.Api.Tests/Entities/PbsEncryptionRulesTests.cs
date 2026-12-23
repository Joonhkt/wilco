using System.Text;
using System.Text.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class PbsEncryptionRulesTests
{
    // proxmox-backup-client key without passphrase (null "kdf"), as Proxmox returns it after "autogen".
    private const string Key =
        """{"kdf":null,"created":"2026-11-10T08:41:02+01:00","modified":"2026-11-10T08:41:02+01:00","data":"AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=","fingerprint":"4c:9a:e1:07:b2:31:5d:c8:00:11:22:33:44:55:66:77:88:99:aa:bb:cc:dd:ee:ff:00:11:22:33:44:55:66:77"}""";

    private const string Pem = "-----BEGIN PUBLIC KEY-----\nMIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8AMIIBCgKCAQEAu3rQ\n-----END PUBLIC KEY-----";

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("IsEncrypted_WhenProxmoxGivesAFingerprintOrOne_ShouldSayEncrypted", IsEncrypted_WhenProxmoxGivesAFingerprintOrOne_ShouldSayEncrypted),
            ("Fingerprint_WhenTheValueIsOnlyOne_ShouldGiveNothing", Fingerprint_WhenTheValueIsOnlyOne_ShouldGiveNothing),
            ("EncryptedValue_WhenProxmoxSendsTextOrNumber_ShouldKeepOnlyEncrypted", EncryptedValue_WhenProxmoxSendsTextOrNumber_ShouldKeepOnlyEncrypted),
            ("Short_WhenAFullFingerprint_ShouldKeepTheFirstEightBytes", Short_WhenAFullFingerprint_ShouldKeepTheFirstEightBytes),
            ("SnapshotEncrypted_WhenAFileIsEncryptedOrOnlySigned_ShouldSayIt", SnapshotEncrypted_WhenAFileIsEncryptedOrOnlySigned_ShouldSayIt),
            ("ReadKey_WhenAProxmoxKeyIsPasted_ShouldGiveItsFingerprint", ReadKey_WhenAProxmoxKeyIsPasted_ShouldGiveItsFingerprint),
            ("ReadKey_WhenTheKeyHasAPassphrase_ShouldRefuseIt", ReadKey_WhenTheKeyHasAPassphrase_ShouldRefuseIt),
            ("ReadKey_WhenTheTextIsNotAKey_ShouldRefuseIt", ReadKey_WhenTheTextIsNotAKey_ShouldRefuseIt),
            ("MasterKey_WhenAPemPublicKey_ShouldAcceptItAndSendItInBase64", MasterKey_WhenAPemPublicKey_ShouldAcceptItAndSendItInBase64),
            ("MasterKey_WhenAPrivateKeyIsPasted_ShouldRefuseIt", MasterKey_WhenAPrivateKeyIsPasted_ShouldRefuseIt),
            ("Form_WhenNoEncryption_ShouldSendNoKey", Form_WhenNoEncryption_ShouldSendNoKey),
            ("Form_WhenGenerated_ShouldAskProxmoxForAKey", Form_WhenGenerated_ShouldAskProxmoxForAKey),
            ("Form_WhenPasted_ShouldSendTheKeyAndTheMasterKey", Form_WhenPasted_ShouldSendTheKeyAndTheMasterKey),
            ("Validate_WhenPastedWithoutKey_ShouldRefuse", Validate_WhenPastedWithoutKey_ShouldRefuse),
            ("GeneratedKey_WhenProxmoxReturnsTheConfig_ShouldGiveTheKey", GeneratedKey_WhenProxmoxReturnsTheConfig_ShouldGiveTheKey),
            ("Describe_WhenEncrypted_ShouldNeverHoldTheKey", Describe_WhenEncrypted_ShouldNeverHoldTheKey),
            ("ToString_WhenTheRequestHoldsAKey_ShouldHideIt", ToString_WhenTheRequestHoldsAKey_ShouldHideIt),
            ("ResultToString_WhenTheResultHoldsAKey_ShouldHideIt", ResultToString_WhenTheResultHoldsAKey_ShouldHideIt));

        void IsEncrypted_WhenProxmoxGivesAFingerprintOrOne_ShouldSayEncrypted()
        {
            Assert.That(PbsEncryptionRules.IsEncrypted("4c:9a:e1:07:b2:31:5d:c8"), Is.True);
            Assert.That(PbsEncryptionRules.IsEncrypted("1"), Is.True);
            Assert.That(PbsEncryptionRules.IsEncrypted(null), Is.False);
            Assert.That(PbsEncryptionRules.IsEncrypted(""), Is.False);
            Assert.That(PbsEncryptionRules.IsEncrypted("0"), Is.False);
        }

        void Fingerprint_WhenTheValueIsOnlyOne_ShouldGiveNothing()
        {
            Assert.That(PbsEncryptionRules.Fingerprint("1"), Is.Null);
            Assert.That(PbsEncryptionRules.Fingerprint("4C:9A:E1:07:B2:31:5D:C8"), Is.EqualTo("4c:9a:e1:07:b2:31:5d:c8"));
        }

        void EncryptedValue_WhenProxmoxSendsTextOrNumber_ShouldKeepOnlyEncrypted()
        {
            using var doc = JsonDocument.Parse("""{"a":"4c:9a:e1:07:b2:31:5d:c8","b":1,"c":0,"d":"","e":null}""");
            var root = doc.RootElement;
            Assert.That(PbsEncryptionRules.EncryptedValue(root.GetProperty("a")), Is.EqualTo("4c:9a:e1:07:b2:31:5d:c8"));
            Assert.That(PbsEncryptionRules.EncryptedValue(root.GetProperty("b")), Is.EqualTo("1"));
            Assert.That(PbsEncryptionRules.EncryptedValue(root.GetProperty("c")), Is.Null);
            Assert.That(PbsEncryptionRules.EncryptedValue(root.GetProperty("d")), Is.Null);
            Assert.That(PbsEncryptionRules.EncryptedValue(root.GetProperty("e")), Is.Null);
            Assert.That(PbsEncryptionRules.EncryptedValue(null), Is.Null);
        }

        void SnapshotEncrypted_WhenAFileIsEncryptedOrOnlySigned_ShouldSayIt()
        {
            Assert.That(PbsEncryptionRules.SnapshotEncrypted("4c:9a:e1:07:b2:31:5d:c8", ["encrypt"]), Is.EqualTo("4c:9a:e1:07:b2:31:5d:c8"));
            Assert.That(PbsEncryptionRules.SnapshotEncrypted(null, ["none", "encrypt"]), Is.EqualTo("1"));
            Assert.That(PbsEncryptionRules.SnapshotEncrypted(null, ["sign-only", "none"]), Is.Null);
            Assert.That(PbsEncryptionRules.SnapshotEncrypted(null, null), Is.Null);
        }

        void Short_WhenAFullFingerprint_ShouldKeepTheFirstEightBytes() =>
            Assert.That(PbsEncryptionRules.Short("4c:9a:e1:07:b2:31:5d:c8:00:11:22:33"), Is.EqualTo("4c:9a:e1:07:b2:31:5d:c8"));

        void ReadKey_WhenAProxmoxKeyIsPasted_ShouldGiveItsFingerprint()
        {
            var (error, fingerprint) = PbsEncryptionRules.ReadKey($"  {Key}\n");
            Assert.That(error, Is.Null);
            Assert.That(fingerprint, Does.StartWith("4c:9a:e1:07:b2:31:5d:c8"));
        }

        void ReadKey_WhenTheKeyHasAPassphrase_ShouldRefuseIt()
        {
            var protectedKey = Key.Replace("\"kdf\":null", "\"kdf\":{\"Scrypt\":{\"n\":65536,\"r\":8,\"p\":1,\"salt\":\"AAEC\"}}", StringComparison.Ordinal);
            Assert.That(PbsEncryptionRules.ReadKey(protectedKey).Error, Is.EqualTo("Clé protégée par une phrase secrète : Proxmox ne peut pas s'en servir, exporter la clé sans phrase.")
            .And.Not.EqualTo(PbsEncryptionRules.ReadKey("x").Error));
        }

        void ReadKey_WhenTheTextIsNotAKey_ShouldRefuseIt()
        {
            Assert.That(PbsEncryptionRules.ReadKey("").Error, Is.EqualTo("Clé illisible : coller le fichier de clé (JSON) entier."));
            Assert.That(PbsEncryptionRules.ReadKey("{\"kdf\":null}").Error, Is.EqualTo("Clé illisible : coller le fichier de clé (JSON) entier."));
            Assert.That(PbsEncryptionRules.ReadKey("{\"kdf\":null,\"data\":\"AAEC\"}").Error, Is.EqualTo("Clé illisible : coller le fichier de clé (JSON) entier."), "16 ou 32 octets attendus");
            Assert.That(PbsEncryptionRules.ReadKey("[1,2]").Error, Is.EqualTo("Clé illisible : coller le fichier de clé (JSON) entier."));
        }

        void MasterKey_WhenAPemPublicKey_ShouldAcceptItAndSendItInBase64()
        {
            Assert.That(PbsEncryptionRules.MasterKey(Pem), Is.Null);
            Assert.That(PbsEncryptionRules.MasterKey(""), Is.Null, "facultative");
            var sent = PbsEncryptionRules.MasterKeyParam(Pem);
            Assert.That(Encoding.UTF8.GetString(Convert.FromBase64String(sent)), Does.StartWith("-----BEGIN PUBLIC KEY-----"));
        }

        void MasterKey_WhenAPrivateKeyIsPasted_ShouldRefuseIt()
        {
            Assert.That(PbsEncryptionRules.MasterKey("-----BEGIN PRIVATE KEY-----\nMIIE\n-----END PRIVATE KEY-----"), Is.EqualTo("Clé maître illisible : coller la clé publique (PEM) entière."));
            Assert.That(PbsEncryptionRules.MasterKey("bonjour"), Is.EqualTo("Clé maître illisible : coller la clé publique (PEM) entière."));
        }

        void Form_WhenNoEncryption_ShouldSendNoKey()
        {
            var form = PbsEncryptionRules.Form(Request(PbsEncryptionMode.None, Key, Pem));
            Assert.That(form, Is.Empty);
        }

        void Form_WhenGenerated_ShouldAskProxmoxForAKey()
        {
            var form = PbsEncryptionRules.Form(Request(PbsEncryptionMode.Generate, null, null));
            Assert.That(form, Is.EqualTo(new[] { new KeyValuePair<string, string?>("encryption-key", "autogen") }));
        }

        void Form_WhenPasted_ShouldSendTheKeyAndTheMasterKey()
        {
            var form = PbsEncryptionRules.Form(Request(PbsEncryptionMode.Paste, $" {Key} ", Pem)).ToDictionary(p => p.Key, p => p.Value);
            Assert.That(form["encryption-key"], Is.EqualTo(Key));
            Assert.That(form["master-pubkey"], Is.EqualTo(PbsEncryptionRules.MasterKeyParam(Pem)));
        }

        void Validate_WhenPastedWithoutKey_ShouldRefuse()
        {
            Assert.That(PbsEncryptionRules.Validate(Request(PbsEncryptionMode.Paste, "", null)), Is.Not.Null);
            Assert.That(PbsEncryptionRules.Validate(Request(PbsEncryptionMode.Generate, null, "pas une clé")), Is.Not.Null);
            Assert.That(PbsEncryptionRules.Validate(Request(PbsEncryptionMode.Generate, null, Pem)), Is.Null);
            Assert.That(PbsEncryptionRules.Validate(Request(PbsEncryptionMode.None, "n'importe", "quoi")), Is.Null, "rien n'est envoyé");
        }

        void GeneratedKey_WhenProxmoxReturnsTheConfig_ShouldGiveTheKey()
        {
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new { storage = "pbs-paris", type = "pbs", config = new Dictionary<string, string> { ["encryption-key"] = Key } }));
            Assert.That(PbsEncryptionRules.GeneratedKey(doc.RootElement), Is.EqualTo(Key));
            using var none = JsonDocument.Parse("""{"storage":"pbs-paris","type":"pbs"}""");
            Assert.That(PbsEncryptionRules.GeneratedKey(none.RootElement), Is.Null);
        }

        void Describe_WhenEncrypted_ShouldNeverHoldTheKey()
        {
            var text = PbsEncryptionRules.Describe(Request(PbsEncryptionMode.Paste, Key, Pem));
            Assert.That(text, Does.Not.Contain("AAECAwQF").And.Not.Contain("MIIB"));
            Assert.That(text, Is.Not.Empty);
            Assert.That(PbsEncryptionRules.Describe(Request(PbsEncryptionMode.None, Key, null)), Is.Empty);
        }

        void ToString_WhenTheRequestHoldsAKey_ShouldHideIt() =>
            Assert.That(Request(PbsEncryptionMode.Paste, Key, Pem).ToString(), Does.Not.Contain("AAECAwQF").And.Contain("Encryption = Paste"));

        void ResultToString_WhenTheResultHoldsAKey_ShouldHideIt() =>
            Assert.That(new StorageAddResultDto { Job = new JobDto { Id = "j", Tool = "storage-add", Title = "t", DatacenterId = "dc", DatacenterName = "Lyon", RequestedBy = "jules" }, EncryptionKey = Key, Fingerprint = "4c:9a" }.ToString(),
                Does.Not.Contain("AAECAwQF"));
    }

    private static StorageAddRequest Request(PbsEncryptionMode mode, string? key, string? master) => new()
    {
        Type = StorageAddType.Pbs, Id = "pbs-paris", Server = "pbs.lan", Datastore = "paris", Username = "sauvegarde@pbs", Password = "secret",
        Fingerprint = "AA:BB", Encryption = mode, EncryptionKey = key, MasterPubKey = master
    };
}
