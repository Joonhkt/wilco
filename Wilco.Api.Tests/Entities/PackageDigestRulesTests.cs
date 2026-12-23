using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>What an update brings: title, groups, changelog excerpt, cited vulnerabilities.</summary>
[TestFixture]
public class PackageDigestRulesTests
{
    private static PackageUpdateDto P(string name, string? old, string version, bool security = false) =>
        new() { Package = name, OldVersion = old, Version = version, Security = security };

    [Test]
    public void Rules_WhenPackagesPending_ShouldSummariseWhatTheUpdateBrings() => Scenarios.Run(
        ("titre : Proxmox VE, noyau et redémarrage, Ceph, correctifs de sécurité", () =>
        {
            IReadOnlyList<PackageUpdateDto> packages =
            [
                P("pve-manager", "9.0.10", "9.0.11"), P("proxmox-kernel-6.14", "6.14.8-1", "6.14.11-2"), P("ceph-common", "19.2.1", "19.2.2"),
                P("openssl", "3.5.1-1", "3.5.1-2", security: true), P("libc6", "2.41-11", "2.41-12", security: true), P("vim", "9.1", "9.1.1")
            ];
            Assert.That(PackageDigestRules.Headline(packages, rebootNeeded: true), Is.EqualTo(new[]
            {
                "Proxmox VE 9.0.10 → 9.0.11", "noyau 6.14.8-1 → 6.14.11-2 (redémarrage nécessaire)", "Ceph 19.2.1 → 19.2.2", "2 correctifs de sécurité"
            }));
            Assert.That(PackageDigestRules.Groups(packages).Select(g => (g.Group, g.Packages.Count)), Is.EqualTo(new[]
            {
                (PackageGroup.Kernel, 1), (PackageGroup.Security, 2), (PackageGroup.Proxmox, 1), (PackageGroup.Ceph, 1), (PackageGroup.System, 1)
            }));
        }),
        ("noyau neuf sans ancienne version : lu dans le nom", () =>
            Assert.That(PackageDigestRules.Headline([P("proxmox-kernel-6.14.11-2-pve-signed", null, "6.14.11-2")], false), Is.EqualTo(new[] { "noyau 6.14.11-2" }))),
        ("rien de notable : le nombre de paquets ; rien : vide", () =>
        {
            Assert.That(PackageDigestRules.Headline([P("vim", "1", "2"), P("curl", "1", "2")], false), Is.EqualTo(new[] { "2 paquets" }));
            Assert.That(PackageDigestRules.Headline([], true), Is.Empty);
        }),
        ("journal : première entrée seulement, au plus N lignes, failles citées", () =>
        {
            const string log = "pve-manager (9.0.11) trixie; urgency=medium\n\n  * fix CVE-2025-1111 and CVE-2025-1111\n  * ui fix\n\n -- Proxmox <x@y>  Mon\n\npve-manager (9.0.10) trixie\n  * old CVE-2024-9";
            var excerpt = PackageDigestRules.Excerpt(log, 30);
            Assert.That(excerpt, Does.Contain("ui fix").And.Not.Contain("9.0.10"));
            Assert.That(PackageDigestRules.Excerpt(log, 2).Split('\n'), Has.Length.EqualTo(2));
            Assert.That(PackageDigestRules.Cves(excerpt), Is.EqualTo(new[] { "CVE-2025-1111" }));
        }),
        ("nom et version validés avant tout appel", () =>
        {
            Assert.That(PackageDigestRules.IsPackageName("libpve-common-perl"), Is.True);
            Assert.That(PackageDigestRules.IsPackageName("pve&x=1"), Is.False);
            Assert.That(PackageDigestRules.IsVersion("1:2.3-4+deb13u1"), Is.True);
            Assert.That(PackageDigestRules.IsVersion("1.0;rm"), Is.False);
        }));
}
