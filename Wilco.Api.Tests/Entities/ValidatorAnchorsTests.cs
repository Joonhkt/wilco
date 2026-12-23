using System.Text.RegularExpressions;
using Entities.Validation;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Shared validators: a value ending in a newline is refused. In .NET "$" accepts a final "\n"; the end is written
///     "\z" (a value "nom\n" sent to the API passed validation then went into a Proxmox form, a command or a mail).
/// </summary>
[TestFixture]
public sealed partial class ValidatorAnchorsTests
{
    [Test]
    public void GeneratedRegex_WhenAValidatorAnchorsTheEnd_ShouldUseTheAbsoluteEndNotDollar()
    {
        var folder = Path.Combine(RepositoryRoot(), "Entities", "Validation");
        var faults = Directory.GetFiles(folder, "*.cs").Concat(_InputRules.Select(f => Path.Combine(RepositoryRoot(), f)))
            .SelectMany(file => File.ReadAllLines(file).Select((line, index) => (file, line, index)))
            .Where(l => l.line.Contains("GeneratedRegex(", StringComparison.Ordinal) && !l.line.Contains("Multiline", StringComparison.Ordinal)
                        && DollarEnd().IsMatch(l.line))
            .Select(l => $"{Path.GetFileName(l.file)}:{l.index + 1}")
            .ToList();

        Assert.That(faults, Is.Empty, "« $ » accepte un retour à la ligne final : écrire « \\z »");
    }

    /// <summary>Rules outside <c>Entities/Validation</c> that validate an input, an armed path or a value put into a command.</summary>
    private static readonly string[] _InputRules =
    [
        "Entities/Services/AiCommandRules.cs", "Entities/Services/CertificateRules.cs", "Entities/Services/CephPoolRules.cs",
        "Entities/Services/NodeSshRules.Onboarding.cs", "Entities/Services/NodeSshRules.HealthGestures.cs", "Entities/Services/NewLxcRules.cs",
        "Entities/Services/DockerRevertRules.cs", "Entities/Services/PbsPrivileges.cs", "Entities/Services/CephSetupRules.cs",
        "Entities/Services/CephSiteRules.cs", "Entities/Services/WallRules.cs", "Entities/Services/TokenArmingRules.cs",
        "Entities/Services/SignInRules.cs", "Entities/Services/WebConfigurationRules.cs", "Entities/Services/ThemeTokens.cs",
        "Entities/Services/RestoreAccessRules.cs", "Wilco.Api/Portail/Annuaire/RegleAnnuaire.cs", "Wilco.Contrats/Portail.cs",
        "Wilco.Contrats/ThemePortail.cs", "Wilco.Portail/Identites.cs", "Wilco.Connecteur.Host/DatacentersHote.cs",
        "Wilco.Connecteur/Proxmox/ProxmoxTransportTypes.cs", "Wilco.Connecteur/Proxmox/ArmingExemptions.cs",
        "Entities/Services/DefenderRules.cs", "Entities/Services/DockerUpdateRules.cs", "Entities/Services/DocsLinks.cs", "Entities/Services/GuestCommandRules.cs",
        "Entities/Services/HaRepairRules.cs", "Entities/Services/IsoMoveRules.cs", "Entities/Services/IsoRules.cs", "Entities/Services/NodeDeviceRules.cs",
        "Entities/Services/NodeJoinRules.cs", "Entities/Services/PackageDigestRules.cs"
    ];

    /// <summary>Allowlist without arming: a path ending in a newline is not part of it.</summary>
    [Test]
    public void ArmingExemptions_WhenThePathEndsWithALineBreak_ShouldNotBeExempt()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ArmingExemptions.Match(HttpMethod.Post, "nodes/pve1/qemu/100/vncproxy", null), Is.EqualTo(ArmingExemptions.Console));
            Assert.That(ArmingExemptions.Match(HttpMethod.Post, "nodes/pve1/qemu/100/vncproxy\n", null), Is.Null);
        });
    }

    [Test]
    public void Validators_WhenTheValueEndsWithALineBreak_ShouldRefuseIt()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RightsValidator.Email("alice@example.com"), Is.Null);
            Assert.That(RightsValidator.Email("alice@example.com\n"), Is.Not.Null, "adresse reprise comme destinataire");
            Assert.That(RightsValidator.Login("alice"), Is.Null);
            Assert.That(RightsValidator.Login("alice\n"), Is.Not.Null);
            Assert.That(ProxmoxValidator.SnapshotName("avant"), Is.Null);
            Assert.That(ProxmoxValidator.SnapshotName("avant\n"), Is.Not.Null);
        });
    }

    // Unescaped "$" just before the end of the pattern or before a top-level alternative.
    [GeneratedRegex("""(?<!\\)\$(?:"\s*[,)]|\|\^)""")]
    private static partial Regex DollarEnd();
}
