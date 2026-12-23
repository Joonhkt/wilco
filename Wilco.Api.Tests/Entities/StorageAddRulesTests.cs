using System.Text.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Add a storage": validated request, POST /storage form (whole cluster), text without password, status read.</summary>
[TestFixture]
public sealed class StorageAddRulesTests
{
    private const string Fingerprint = "a5:3c:17:9e:2b:44:0f:81:6d:c2:97:30:5e:b8:14:aa:6f:02:d9:3b:71:c4:58:e6:0a:9d:23:f1:bc:47:86:15";

    private static StorageAddRequest Nfs() => new()
    {
        Type = StorageAddType.Nfs, Id = "nfs-vm", Server = "10.0.100.50", Export = "/export/vm", Content = ["backup", "images"], NfsVersion = "4.2"
    };

    private static StorageAddRequest Pbs() => new()
    {
        Type = StorageAddType.Pbs, Id = "pbs-paris", Server = "pbs.exemple.lan", Datastore = "backups", Username = "sauvegarde@pbs", Password = "s3cret!",
        Fingerprint = Fingerprint, Namespace = "paris"
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Validate_WhenAFieldIsWrong_ShouldSayWhich", Validate_WhenAFieldIsWrong_ShouldSayWhich),
            ("Pick_WhenSeveralAreFound_ShouldAskToChoose", Pick_WhenSeveralAreFound_ShouldAskToChoose),
            ("Form_WhenTheNfsVersionIsLeftOnAuto_ShouldLetProxmoxNegotiate", Form_WhenTheNfsVersionIsLeftOnAuto_ShouldLetProxmoxNegotiate),
            ("Form_ForAnNfs_ShouldTargetTheWholeClusterWithTheVersionOption", Form_ForAnNfs_ShouldTargetTheWholeClusterWithTheVersionOption),
            ("Form_ForAPbs_ShouldCarryTheCredentialsAndANormalizedFingerprint", Form_ForAPbs_ShouldCarryTheCredentialsAndANormalizedFingerprint),
            ("Validate_WhenTheRequestsAreComplete_ShouldAccept", Validate_WhenTheRequestsAreComplete_ShouldAccept),
            ("Describe_ShouldNeverShowThePassword", Describe_ShouldNeverShowThePassword),
            ("Validate_WhenPbsCertificateTrustedWithoutFingerprint_ShouldAcceptAndOmitIt", Validate_WhenPbsCertificateTrustedWithoutFingerprint_ShouldAcceptAndOmitIt),
            ("PbsFingerprint_WhenVerifyModeOrPinned_ShouldTrustOrKeepThePin", PbsFingerprint_WhenVerifyModeOrPinned_ShouldTrustOrKeepThePin),
            ("Validate_WhenTheNameIsTakenWhateverTheCase_ShouldRefuse", Validate_WhenTheNameIsTakenWhateverTheCase_ShouldRefuse),
            ("""IsActive_ShouldReadTheProxmoxBoolean ("{\"active\":1}", true)""", () => IsActive_ShouldReadTheProxmoxBoolean("{\"active\":1}", true)),
            ("""IsActive_ShouldReadTheProxmoxBoolean ("{\"active\":true}", true)""", () => IsActive_ShouldReadTheProxmoxBoolean("{\"active\":true}", true)),
            ("""IsActive_ShouldReadTheProxmoxBoolean ("{\"active\":0}", false)""", () => IsActive_ShouldReadTheProxmoxBoolean("{\"active\":0}", false)),
            ("""IsActive_ShouldReadTheProxmoxBoolean ("{}", false)""", () => IsActive_ShouldReadTheProxmoxBoolean("{}", false)),
            ("""IsActive_ShouldReadTheProxmoxBoolean ("null", false)""", () => IsActive_ShouldReadTheProxmoxBoolean("null", false)));

        void Pick_WhenSeveralAreFound_ShouldAskToChoose() =>
            Assert.Multiple(() =>
            {
                Assert.That(StorageAddRules.Pick(true, 0), Is.EqualTo(StoragePick.Reading));
                Assert.That(StorageAddRules.Pick(false, 0), Is.EqualTo(StoragePick.Empty));
                Assert.That(StorageAddRules.Pick(false, 6), Is.EqualTo(StoragePick.Choose), "six pools trouvés, pas « Rien trouvé »");
                Assert.That(StorageAddRules.Pick(true, 6), Is.EqualTo(StoragePick.Reading));
            });

        void Validate_WhenAFieldIsWrong_ShouldSayWhich() =>
            Assert.Multiple(() =>
            {
                Assert.That(StorageAddRules.Validate(Nfs() with { Id = "f1 dc bad!" }, []), Does.StartWith("Nom").And.Contain("lettre"));
                Assert.That(StorageAddRules.Validate(Nfs() with { Id = "1nfs" }, []), Does.StartWith("Nom"), "un chiffre d'abord");
                Assert.That(StorageAddRules.Validate(Nfs() with { Server = "10.0.0.5; reboot" }, []), Does.Contain("Serveur"));
                Assert.That(StorageAddRules.Validate(Nfs() with { Export = "export" }, []), Does.Contain("Partage"));
                Assert.That(StorageAddRules.Validate(Nfs() with { Content = [] }, []), Does.Contain("contenu"));
                Assert.That(StorageAddRules.Validate(Nfs() with { Content = ["pas-un-contenu"] }, []), Does.Contain("contenu"));
                Assert.That(StorageAddRules.Validate(Nfs() with { NfsVersion = "5" }, []), Does.Contain("Version"));
                Assert.That(StorageAddRules.Validate(Pbs() with { Datastore = "" }, []), Does.Contain("Datastore"));
                Assert.That(StorageAddRules.Validate(Pbs() with { Username = "root" }, []), Does.Contain("Utilisateur"));
                Assert.That(StorageAddRules.Validate(Pbs() with { Password = "" }, []), Does.Contain("Mot de passe"));
                Assert.That(StorageAddRules.Validate(Pbs() with { Fingerprint = "" }, []), Does.Contain("Empreinte"));
                Assert.That(StorageAddRules.Validate(Pbs() with { Namespace = "a//b" }, []), Does.Contain("Namespace"));
            });

        void Form_WhenTheNfsVersionIsLeftOnAuto_ShouldLetProxmoxNegotiate()
        {
            var request = new StorageAddRequest { Type = StorageAddType.Nfs, Id = "nfs-vm", Server = "10.0.100.50", Export = "/export/vm", Content = ["images"] };
            var form = StorageAddRules.Form(request).ToDictionary(kv => kv.Key, kv => kv.Value);

            Assert.Multiple(() =>
            {
                Assert.That(StorageAddRules.NfsVersions[0], Is.EqualTo("auto"), "« auto » proposé d'abord");
                Assert.That(StorageAddRules.NfsVersions, Is.SupersetOf(new[] { "3", "4.1", "4.2" }));
                Assert.That(StorageAddRules.Validate(request, []), Is.Null, "« auto » par défaut");
                Assert.That(form.ContainsKey("options"), Is.False, "pas de « vers= » : Proxmox négocie");
                Assert.That(StorageAddRules.Describe(request), Is.EqualTo("NFS 10.0.100.50:/export/vm (vers=auto)"));
            });
        }

        void Form_ForAnNfs_ShouldTargetTheWholeClusterWithTheVersionOption()
        {
            var form = StorageAddRules.Form(Nfs()).ToDictionary(kv => kv.Key, kv => kv.Value);

            Assert.Multiple(() =>
            {
                Assert.That(form["type"], Is.EqualTo("nfs"));
                Assert.That(form["content"], Is.EqualTo("images,backup"), "ordre de Proxmox");
                Assert.That(form["options"], Is.EqualTo("vers=4.2"));
                Assert.That(form.ContainsKey("nodes"), Is.False, "tout le cluster");
            });
        }

        // Let's Encrypt or equivalent: no fingerprint, nothing breaks at renewal; without a recognized certificate, the fingerprint is still required.
        void Validate_WhenPbsCertificateTrustedWithoutFingerprint_ShouldAcceptAndOmitIt()
        {
            var request = Pbs() with { Fingerprint = "" };
            var form = StorageAddRules.Form(request).Select(kv => kv.Key).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(StorageAddRules.Validate(request, [], certificateTrusted: true), Is.Null);
                Assert.That(StorageAddRules.Validate(request, []), Does.Contain("Empreinte"));
                Assert.That(StorageAddRules.Validate(Pbs() with { Fingerprint = "zz" }, [], certificateTrusted: true), Does.Contain("Empreinte"), "saisie fausse");
                Assert.That(form, Does.Not.Contain("fingerprint"));
            });
        }

        void PbsFingerprint_WhenVerifyModeOrPinned_ShouldTrustOrKeepThePin()
        {
            var verify = StorageAddRules.PbsFingerprint(null, declaredVerify: true, Fingerprint, seenTrusted: false, null);
            var trustedSeen = StorageAddRules.PbsFingerprint(null, declaredVerify: false, Fingerprint, seenTrusted: true, null);
            var pinned = StorageAddRules.PbsFingerprint(Fingerprint, declaredVerify: false, null, seenTrusted: false, null);
            var selfSigned = StorageAddRules.PbsFingerprint(null, declaredVerify: false, Fingerprint, seenTrusted: false, null);
            var unreachable = StorageAddRules.PbsFingerprint(null, declaredVerify: false, null, seenTrusted: false, "injoignable");

            Assert.Multiple(() =>
            {
                Assert.That(verify.Trusted, Is.True, "PBS en « Vérifier » : sans empreinte");
                Assert.That(trustedSeen.Trusted, Is.True);
                Assert.That((pinned.Fingerprint, pinned.FromWilco, pinned.Trusted), Is.EqualTo((Fingerprint, true, false)), "épinglé : inchangé");
                Assert.That((selfSigned.Fingerprint, selfSigned.Trusted), Is.EqualTo((Fingerprint, false)));
                Assert.That((unreachable.Fingerprint, unreachable.Error, unreachable.Trusted), Is.EqualTo(((string?)null, "injoignable", false)));
            });
        }

        void Form_ForAPbs_ShouldCarryTheCredentialsAndANormalizedFingerprint()
        {
            var form = StorageAddRules.Form(Pbs() with { Fingerprint = Fingerprint.ToUpperInvariant() }).ToDictionary(kv => kv.Key, kv => kv.Value);

            Assert.Multiple(() =>
            {
                Assert.That(form["type"], Is.EqualTo("pbs"));
                Assert.That(form["content"], Is.EqualTo("backup"));
                Assert.That((form["datastore"], form["username"], form["password"], form["namespace"]), Is.EqualTo(("backups", "sauvegarde@pbs", "s3cret!", "paris")));
                Assert.That(form["fingerprint"], Is.EqualTo(Fingerprint));
            });
        }

        void Validate_WhenTheRequestsAreComplete_ShouldAccept() =>
            Assert.Multiple(() =>
            {
                Assert.That(StorageAddRules.Validate(Nfs(), ["local"]), Is.Null);
                Assert.That(StorageAddRules.Validate(Pbs() with { Namespace = null }, []), Is.Null);
                Assert.That(StorageAddRules.Validate(Pbs() with { Username = "sauvegarde@pbs!pve" }, []), Is.Null, "jeton d'API");
            });

        void Describe_ShouldNeverShowThePassword() =>
            Assert.Multiple(() =>
            {
                Assert.That(StorageAddRules.Describe(Pbs()), Is.EqualTo("PBS pbs.exemple.lan:backups/paris (sauvegarde@pbs)"));
                Assert.That(StorageAddRules.Describe(Nfs()), Is.EqualTo("NFS 10.0.100.50:/export/vm (vers=4.2)"));
                Assert.That(Pbs().ToString(), Does.Not.Contain("s3cret"));
            });

        void Validate_WhenTheNameIsTakenWhateverTheCase_ShouldRefuse() =>
            Assert.That(StorageAddRules.Validate(Nfs(), ["NFS-VM"]), Does.Contain("existe déjà"));

        void IsActive_ShouldReadTheProxmoxBoolean(string json, bool expected) =>
            Assert.That(StorageAddRules.IsActive(JsonDocument.Parse(json).RootElement), Is.EqualTo(expected));
    }
}
