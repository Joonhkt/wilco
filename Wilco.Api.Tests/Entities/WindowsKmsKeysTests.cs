using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Empty key of a Windows installation: evaluation without a key, otherwise the public KMS key of the edition,
/// otherwise a clear block.</summary>
[TestFixture]
public sealed class WindowsKmsKeysTests
{
    /// <summary>The year in the storage name ("nas2019") does not choose the ISO key.</summary>
    [Test]
    public void For_WhenTheStorageNameHasAYear_ShouldReadOnlyTheFileName() =>
        Assert.That(WindowsKmsKeys.For("nas2019:iso/" + VolumeLicence2025[(VolumeLicence2025.IndexOf('/', StringComparison.Ordinal) + 1)..], 2), Is.EqualTo(WindowsKmsKeys.For(VolumeLicence2025, 2)).And.Not.Null);

    private const string VolumeLicence2025 = "local:iso/26100.1742.240906-0331.ge_release_svc_refresh_SERVER_VOL_x64FRE_fr-fr_SERVER_2025.iso";
    private const string Server2025Standard = "TVRH6-WHNXV-R9WG3-9XRFY-MY832";
    private const string Options = "https://cloudbase.it/x.msi";

    private static string Xml(string iso, int edition, string? typed) =>
        WindowsUnattend.Autounattend(new WindowsUnattendOptions("S3cret-Pass1", "fr-FR", edition, WindowsKmsKeys.Effective(iso, edition, typed), "2k25", Options, null));

    [Test]
    public void Autounattend_WhenVolumeLicenceAndEmptyKey_ShouldWriteStandardKmsKey()
    {
        Assert.That(Xml(VolumeLicence2025, 1, ""), Does.Contain($"<Key>{Server2025Standard}</Key>"));
        Assert.That(Xml(VolumeLicence2025, 2, null), Does.Contain(Server2025Standard));
    }

    [Test]
    public void Autounattend_WhenDatacenterEdition_ShouldWriteDatacenterKmsKey() =>
        Assert.That(Xml(VolumeLicence2025, 4, " "), Does.Contain("D764K-2NDRG-47T6Q-P8T8W-YP6DF"));

    [Test]
    public void Autounattend_WhenEvaluationAndEmptyKey_ShouldWriteNoProductKey() =>
        Assert.That(Xml("local:iso/SERVER_2025_EVAL_x64FRE_fr-fr.iso", 2, ""), Does.Not.Contain("ProductKey"));

    [Test]
    public void Autounattend_WhenKeyTyped_ShouldUseItAsIs() =>
        Assert.That(Xml(VolumeLicence2025, 2, " abcde-12345-abcde-12345-abcde "), Does.Contain("<Key>ABCDE-12345-ABCDE-12345-ABCDE</Key>").And.Not.Contain(Server2025Standard));

    [Test]
    public void For_WhenYearOrEditionUnknown_ShouldReturnNull()
    {
        Assert.That(WindowsKmsKeys.For("local:iso/Windows_Server_vNext.iso", 2), Is.Null);
        Assert.That(WindowsKmsKeys.For(VolumeLicence2025, 7), Is.Null);
    }

    [Test]
    public void For_WhenKnownYears_ShouldMatchPublishedKeys()
    {
        Assert.That(WindowsKmsKeys.For("SERVER_2022.iso", 2), Is.EqualTo("VDYBN-27WPP-V4HQT-9VMD4-VMK7H"));
        Assert.That(WindowsKmsKeys.For("SERVER_2022.iso", 3), Is.EqualTo("WX4NM-KYWYW-QJJR4-XV3QB-6VM33"));
        Assert.That(WindowsKmsKeys.For("SERVER_2019.iso", 1), Is.EqualTo("N69G4-B89J2-4G8F4-WWYCC-J464C"));
        Assert.That(WindowsKmsKeys.For("SERVER_2019.iso", 4), Is.EqualTo("WMDGN-G9PQG-XVVXX-R3X43-63DFG"));
    }

    [Test]
    public void WindowsIsoChecks_WhenVolumeLicenceAndEmptyKey_ShouldNotBlock()
    {
        var checks = ReadyTemplateRules.WindowsIsoChecks(VolumeLicence2025, true, "s", 60, "", 1);
        Assert.That(ReadyTemplateRules.Blocked(checks, false), Is.False);
        Assert.That(checks.Single(c => c.Label.Contains("produit", StringComparison.Ordinal) || c.Label.Contains("Product", StringComparison.Ordinal)).Detail, Does.Contain("Standard").And.Not.Contain(Server2025Standard));
    }

    [Test]
    public void WindowsIsoChecks_WhenUnknownEditionAndEmptyKey_ShouldBlockWithMessage()
    {
        var checks = ReadyTemplateRules.WindowsIsoChecks("local:iso/Windows_Server_vNext.iso", true, "s", 60, null, 2);
        Assert.That(ReadyTemplateRules.Blocked(checks, false), Is.True);
        Assert.That(checks.Single(c => c.Verdict == ReadyCheckVerdict.Manual).Detail, Does.Contain("clé produit").Or.Contain("product key"));
    }

    [Test]
    public void WindowsIsoChecks_WhenEvaluationOrKeyTyped_ShouldNotBlock()
    {
        Assert.That(ReadyTemplateRules.Blocked(ReadyTemplateRules.WindowsIsoChecks("SERVER_EVAL.iso", true, "s", 60, "", 2), false), Is.False);
        Assert.That(ReadyTemplateRules.Blocked(ReadyTemplateRules.WindowsIsoChecks("Windows_Server_vNext.iso", true, "s", 60, "ABCDE-12345-ABCDE-12345-ABCDE", 2), false), Is.False);
    }

    [Test]
    public void For_WhenLaboVolumeLicenceIso_ShouldGiveStandardKeyForBothStandardEditions()
    {
        const string iso = "cephfs:iso/SWDVD9_WinSrvSTDCORE2025_24H2.16_64Bit_French_DC_STD_MLF_X23-81908.ISO";
        Assert.That(WindowsKmsKeys.For(iso, 1), Is.EqualTo(Server2025Standard));
        Assert.That(WindowsKmsKeys.For(iso, 2), Is.EqualTo(Server2025Standard));
    }

    [Test]
    public void For_WhenIsoIsNotWindowsServer_ShouldGiveNoKey()
    {
        Assert.That(WindowsKmsKeys.For("local:iso/en-us_windows_10_enterprise_ltsc_2019_x64_dvd.iso", 1), Is.Null);
        Assert.That(Xml("local:iso/en-us_windows_10_enterprise_ltsc_2019_x64_dvd.iso", 2, ""), Does.Not.Contain("ProductKey"));
    }

    [Test]
    public void For_WhenBuildDateLooksLikeAnotherYear_ShouldReadTheStandaloneYear() =>
        Assert.That(WindowsKmsKeys.For("local:iso/26100.2033.220225-1200.ge_release_SERVER_VOL_x64FRE_fr-fr_SERVER_2025.iso", 1),
            Is.EqualTo(Server2025Standard));

    [Test]
    public void IsEvaluation_WhenStorageNamedEval_ShouldBeFalse()
    {
        const string retail = "eval-isos:iso/fr-fr_windows_server_2022_x64_dvd.iso";
        Assert.Multiple(() =>
        {
            Assert.That(WindowsKmsKeys.IsEvaluation(retail), Is.False, "le nom du stockage ne dit rien de l'ISO");
            Assert.That(WindowsKmsKeys.Effective(retail, 1, null), Is.Not.Null, "ISO retail : clé KMS publique, pas de réponse sans clé");
            Assert.That(WindowsKmsKeys.IsEvaluation("local:iso/26100.1.250101-0000.ge_release_SERVER_EVAL_x64FRE_fr-fr.iso"), Is.True);
            Assert.That(WindowsKmsKeys.IsEvaluation("local:iso/SERVER_EVAL_x64FRE_fr-fr.iso"), Is.True);
        });
    }
}
