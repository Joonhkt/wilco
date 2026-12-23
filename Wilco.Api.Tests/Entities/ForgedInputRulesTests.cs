using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>Forged inputs (no more exception), commands to copy, line breaks, secrets.</summary>
[TestFixture]
public sealed class ForgedInputRulesTests
{
    [Test]
    public void Parsers_WhenTheInputIsForged_ShouldRefuseItWithoutThrowing()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ClusterConfigRules.ToKib(79_000_000_000_000_000_000_000_000m), Is.EqualTo(long.MaxValue / 1024 * 1024), "montant énorme plafonné");
            Assert.That(PasskeyOutcome.Parse("[]").Ok, Is.False, "réponse de passkey vide");
            Assert.That(ReadyTemplateRules.CopyOf("wilco-pret-copie=99999999999999"), Is.Null, "n° de copie hors bornes");
            Assert.That(PbsSyncPairRules.Transferred(["sync job pulled 1.5 GiB in 99999999999999 chunks"]), Is.Null, "nombre de blocs hors bornes");
            Assert.That(TaskLinks.FromUpid("dc", "DC", "UPID:pve1:00001234:00005678:FFFFFFFFFFFF:qmstart:100:root@pam:"), Is.Null, "UPID à date hors bornes");
            Assert.That(AuditDetail.FromJson("[null]"), Is.Null, "détail d'audit nul");
            Assert.That(ProxmoxValidator.CephFsCreate(new CephFsCreateRequest { Name = "cephfs", PgNum = 32, MdsNodes = [null!] }), Is.Not.Null, "nœud MDS nul");
            Assert.That(SdnValidator.Zone(new SdnZoneRequest { Name = "z1", Type = "simple", Nodes = [null!] }, create: true), Is.Not.Null, "nœud de zone nul");
            Assert.That(WallColumns.LayoutValid([WallRules.MainBlocks[0] with { Page = -1 }], [new WallPageDto(2)]), Is.False, "page négative");
        });
    }

    [Test]
    public void ServicePeriods_WhenTheCustomPeriodTouchesTheCalendarEnds_ShouldBeNull() =>
        Assert.That(ServicePeriods.Bounds(new ServicePeriod(ServicePeriodKind.Custom, DateOnly.MinValue, DateOnly.MaxValue), DateTimeOffset.UtcNow,
            TimeZoneInfo.Utc), Is.Null);

    [Test]
    public void PbsEncryption_WhenTheModeIsUnknown_ShouldAskForAKey() =>
        Assert.That(PbsEncryptionRules.Validate(new StorageAddRequest { Type = StorageAddType.Pbs, Encryption = (PbsEncryptionMode)42 }), Is.EqualTo("Clé illisible : coller le fichier de clé (JSON) entier."));

    [Test]
    public void CopiedCommands_WhenAValueCarriesShellSyntax_ShouldQuoteIt()
    {
        var owner = PbsContentRules.ChangeOwnerCommand("vm/100", "bkp@pbs'; reboot; '", "", "10.0.0.4", "store$(id)");

        Assert.Multiple(() =>
        {
            Assert.That(owner, Does.Not.Contain("'bkp@pbs'; reboot").And.Contain("reboot"), "apostrophe échappée");
            Assert.That(owner, Does.EndWith("--repository 'root@pam@10.0.0.4:store$(id)'"));
            Assert.That(PbsContentRules.ChangeOwnerCommand("vm/100 ; id", "bkp@pbs", "", "10.0.0.4", "backups"), Does.Contain("change-owner 'vm/100 ; id' "));
        });
    }

    [Test]
    public void SingleLineValues_WhenTheyCarryALineBreak_ShouldBeRefused()
    {
        Assert.Multiple(() =>
        {
            Assert.That(SdnValidator.Alias("lan\nvnet"), Is.Not.Null, "alias sur deux lignes");
            Assert.That(SdnValidator.Alias("lan (paris)"), Is.Null);
            Assert.That(ProxmoxValidator.IsoVolume("local:iso/a\nb.iso"), Is.Not.Null, "ISO sur deux lignes");
            Assert.That(ProxmoxValidator.IsoVolume("local:iso/debian 13.iso"), Is.Null);
            Assert.That(CloudInitRules.ParseKey("ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOMqqnkVzrm0SdG6UOoqKLsabgH5C9okWi0dh2l9GKJl ab\nssh-rsa AAAA evil"), Is.Null, "deux clés sur deux lignes");
        });
    }

    [Test]
    public void SecretRequests_ToString_ShouldHideTheSecret()
    {
        Assert.Multiple(() =>
        {
            Assert.That(new NodeCertificateImportRequest { Certificates = "PEM", Key = "PRIVATE-KEY" }.ToString(), Does.Not.Contain("PRIVATE-KEY"));
            Assert.That(new AcmeActivationRequest { Domain = "pve.example", DnsData = "CF_Token=SECRET" }.ToString(), Does.Not.Contain("SECRET").And.Contain("pve.example"));
            Assert.That(new AdminRevocationLinkRequest { Token = "SECRET" }.ToString(), Does.Not.Contain("SECRET"));
        });
    }

    [Test]
    public void ConfigDrift_WhenASecretIsNestedInAnObject_ShouldMaskTheWholeValue()
    {
        var (lines, _) = ConfigDrift.Compare("""{"db":{"host":"a","password":"MODEL-SECRET"}}""", """{"db":{"host":"b","password":"CLIENT-SECRET"}}""", null);

        Assert.That(JsonSerializer.Serialize(lines), Does.Not.Contain("SECRET"));
    }

    [Test]
    public void Settings_WhenALinkIsNotWebOrALineHasABreak_ShouldRefuseIt()
    {
        Assert.Multiple(() =>
        {
            Assert.That(SettingRules.Validate(ClientsOperatorSettings.RdpUser, "support\nfull address:s:evil"), Is.Not.Null, "utilisateur RDP sur deux lignes");
            Assert.That(SettingRules.Validate(ClientsOperatorSettings.RdpUser, "DOMAINE\\support"), Is.Null);
            Assert.That(SettingRules.Validate(ClientsOperatorSettings.PortalLink, "javascript:alert(1)"), Is.Not.Null, "lien javascript:");
            Assert.That(SettingRules.Validate(ClientsOperatorSettings.PortalLink, "https://portail.example/clients/{client}"), Is.Null);
            Assert.That(SettingRules.Validate(ClientsOperatorSettings.GuacamoleLink, "{base}/#/client/{vm}"), Is.Null);
            Assert.That(SettingRules.Validate(FaillesSettings.OsvSite, "file:///etc/passwd"), Is.Not.Null);
            Assert.That(SettingRules.Validate(FaillesSettings.DebianTrackerUrl, ""), Is.Null, "vide : pas lu");
        });
    }
}
