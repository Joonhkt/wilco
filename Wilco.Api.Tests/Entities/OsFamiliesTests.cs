using Entities.Localization;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Small system icon: the family comes from the Proxmox ostype, refined by the name given by the QEMU agent.</summary>
[TestFixture]
public sealed class OsFamiliesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Of_WhenOnlyTheProxmoxOsType_ShouldGiveItsFamily", Of_WhenOnlyTheProxmoxOsType_ShouldGiveItsFamily),
            ("Of_WhenAQemuVmAnswersWithItsSystem_ShouldRefineLinux", Of_WhenAQemuVmAnswersWithItsSystem_ShouldRefineLinux),
            ("Of_WhenTheAgentSaysDebianButTheDetailNamesAnAppliance_ShouldGiveTheAppliance", Of_WhenTheAgentSaysDebianButTheDetailNamesAnAppliance_ShouldGiveTheAppliance),
            ("Of_WhenAgentNameIsNotKnown_ShouldKeepTheOsTypeFamily", Of_WhenAgentNameIsNotKnown_ShouldKeepTheOsTypeFamily),
            ("Title_ShouldPreferTheAgentNameThenTheOsTypeThenTheFamily", Title_ShouldPreferTheAgentNameThenTheOsTypeThenTheFamily),
            ("Label_ShouldNameEveryFamily", Label_ShouldNameEveryFamily),
            ("Of_WhenOsTypeIsWindows_ShouldKeepWindowsWhateverTheAgentSays", Of_WhenOsTypeIsWindows_ShouldKeepWindowsWhateverTheAgentSays));

        // Real Proxmox VE ostype values: VM (qm.conf) then containers (pct.conf).
        void Of_WhenOnlyTheProxmoxOsType_ShouldGiveItsFamily()
        {
            (string? osType, OsFamily expected)[] table =
            [
                ("l26", OsFamily.Linux),
                ("l24", OsFamily.Linux),
                ("win11", OsFamily.Windows),
                ("win10", OsFamily.Windows),
                ("win8", OsFamily.Windows),
                ("win7", OsFamily.Windows),
                ("wvista", OsFamily.Windows),
                ("w2k8", OsFamily.Windows),
                ("w2k3", OsFamily.Windows),
                ("wxp", OsFamily.Windows),
                ("w2k", OsFamily.Windows),
                ("solaris", OsFamily.Unknown),
                ("other", OsFamily.Unknown),
                ("debian", OsFamily.Debian),
                ("ubuntu", OsFamily.Ubuntu),
                ("centos", OsFamily.Rhel),
                ("fedora", OsFamily.Fedora),
                ("alpine", OsFamily.Alpine),
                ("archlinux", OsFamily.Arch),
                ("opensuse", OsFamily.OpenSuse),
                ("gentoo", OsFamily.Linux),
                ("nixos", OsFamily.Linux),
                ("devuan", OsFamily.Linux),
                ("unmanaged", OsFamily.Linux),
                (null, OsFamily.Unknown),
                ("", OsFamily.Unknown),
                ("inconnu", OsFamily.Unknown),
            ];
            var fautes = new List<string>();
            foreach (var (osType, expected) in table)
                try { Of_WhenOnlyTheProxmoxOsType_ShouldGiveItsFamilyCas(osType, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({osType}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        // Real pretty-name values returned by get-osinfo (guest os-release, or Windows).
        void Of_WhenAQemuVmAnswersWithItsSystem_ShouldRefineLinux()
        {
            (string agentName, OsFamily expected)[] table =
            [
                ("Debian GNU/Linux 12 (bookworm)", OsFamily.Debian),
                ("Ubuntu 22.04.3 LTS", OsFamily.Ubuntu),
                ("AlmaLinux 9.8", OsFamily.Alma),
                ("Rocky Linux 9.2 (Blue Onyx)", OsFamily.Rocky),
                ("Red Hat Enterprise Linux 9.2 (Plow)", OsFamily.Rhel),
                ("CentOS Stream 9", OsFamily.Rhel),
                ("Oracle Linux Server 8.9", OsFamily.Rhel),
                ("Fedora Linux 39 (Server Edition)", OsFamily.Fedora),
                ("Alpine Linux v3.18", OsFamily.Alpine),
                ("Arch Linux", OsFamily.Arch),
                ("openSUSE Leap 15.5", OsFamily.OpenSuse),
                ("SUSE Linux Enterprise Server 15 SP5", OsFamily.OpenSuse),
                ("Gentoo Linux", OsFamily.Linux),
                ("Microsoft Windows Server 2022 Standard", OsFamily.Windows),
                ("FreeBSD 14.0-RELEASE", OsFamily.FreeBsd),
                ("OPNsense 24.1", OsFamily.OpnSense),
                ("pfSense 2.7.2", OsFamily.PfSense),
                ("Proxmox VE 8.2", OsFamily.Proxmox),
                ("TrueNAS", OsFamily.TrueNas),
                ("TrueNAS SCALE 24.10", OsFamily.TrueNas),
                ("TrueNAS CORE 13.0", OsFamily.TrueNas),
            ];
            var fautes = new List<string>();
            foreach (var (agentName, expected) in table)
                try { Of_WhenAQemuVmAnswersWithItsSystem_ShouldRefineLinuxCas(agentName, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({agentName}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Of_WhenTheAgentSaysDebianButTheDetailNamesAnAppliance_ShouldGiveTheAppliance() =>
            Assert.Multiple(() =>
            {
                Assert.That(OsFamilies.Of("l26", "Debian GNU/Linux 12 (bookworm)", "TrueNAS SCALE 24.10"), Is.EqualTo(OsFamily.TrueNas));
                Assert.That(OsFamilies.Of("l26", "Debian GNU/Linux 12 (bookworm)", "6.6.44-production+truenas"), Is.EqualTo(OsFamily.TrueNas));
                Assert.That(OsFamilies.Of("l26", "Debian GNU/Linux 12 (bookworm)", "6.8.12-4-pve"), Is.EqualTo(OsFamily.Proxmox));
                Assert.That(OsFamilies.Of("l26", null, "Proxmox VE 8.2"), Is.EqualTo(OsFamily.Proxmox));
                Assert.That(OsFamilies.Of("l26", "Debian GNU/Linux 12 (bookworm)", "Debian 12 (bookworm)"), Is.EqualTo(OsFamily.Debian));
                Assert.That(OsFamilies.Of("l26", "Debian GNU/Linux 12", "6.1.0-18-amd64"), Is.EqualTo(OsFamily.Debian));
                Assert.That(OsFamilies.Of("other", "FreeBSD 14.1", "pfSense 2.7"), Is.EqualTo(OsFamily.PfSense), "pfSense se dit FreeBSD");
            });

        void Of_WhenAgentNameIsNotKnown_ShouldKeepTheOsTypeFamily() =>
            Assert.Multiple(() =>
            {
                Assert.That(OsFamilies.Of("l26", "Haiku R1"), Is.EqualTo(OsFamily.Linux));
                Assert.That(OsFamilies.Of("l26", "  "), Is.EqualTo(OsFamily.Linux));
                Assert.That(OsFamilies.Of("other", "Haiku R1"), Is.EqualTo(OsFamily.Unknown));
                Assert.That(OsFamilies.Of("other", "FreeBSD 14.0"), Is.EqualTo(OsFamily.FreeBsd), "ostype « other » : seul l'agent le dit");
                Assert.That(OsFamilies.Of("other", null), Is.EqualTo(OsFamily.Unknown));
            });

        void Title_ShouldPreferTheAgentNameThenTheOsTypeThenTheFamily() =>
            Assert.Multiple(() =>
            {
                Assert.That(OsFamilies.Title("l26", "Debian GNU/Linux 12"), Is.EqualTo("Debian GNU/Linux 12"));
                Assert.That(OsFamilies.Title("win11", null), Is.EqualTo("Windows 11 / 2022 / 2025"));
                Assert.That(OsFamilies.Title("debian", null), Is.EqualTo("Debian"));
                Assert.That(LanguageScope.Render("fr", () => OsFamilies.Title(null, null)), Is.EqualTo("Système inconnu"));
                Assert.That(LanguageScope.Render("en", () => OsFamilies.Title("other", null)), Is.EqualTo("Unknown system"));
            });

        void Label_ShouldNameEveryFamily() =>
            Assert.Multiple(() =>
            {
                var labels = Enum.GetValues<OsFamily>().Select(OsFamilies.Label).ToList();
                Assert.That(labels, Has.None.Empty);
                Assert.That(labels.Distinct().Count(), Is.EqualTo(labels.Count));
            });

        void Of_WhenOsTypeIsWindows_ShouldKeepWindowsWhateverTheAgentSays() =>
            Assert.That(OsFamilies.Of("win11", "Microsoft Windows 11 Pro"), Is.EqualTo(OsFamily.Windows));
    }

    private static void Of_WhenOnlyTheProxmoxOsType_ShouldGiveItsFamilyCas(string? osType, OsFamily expected) =>
        Assert.That(OsFamilies.Of(osType), Is.EqualTo(expected));

    private static void Of_WhenAQemuVmAnswersWithItsSystem_ShouldRefineLinuxCas(string agentName, OsFamily expected) =>
        Assert.That(OsFamilies.Of("l26", agentName), Is.EqualTo(expected));
}
