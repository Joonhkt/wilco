using System.Text.Json;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>"Reboot required": running kernel compared with the newest installed kernel, including after the dist-upgrade.</summary>
[TestFixture]
public sealed class KernelVersionsTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("NewestInstalled_WhenOptInBackportKernelOfProxmox8_ShouldCountIt", NewestInstalled_WhenOptInBackportKernelOfProxmox8_ShouldCountIt),
            ("NewestInstalled_ShouldOnlyConsiderInstalledVersionedKernels", NewestInstalled_ShouldOnlyConsiderInstalledVersionedKernels),
            ("Running_ShouldPreferCurrentKernelReleaseThenKversion", Running_ShouldPreferCurrentKernelReleaseThenKversion),
            ("NewestInstalled_WhenNoKernelPackage_ShouldBeNull", NewestInstalled_WhenNoKernelPackage_ShouldBeNull),
            ("""RebootRequired_ShouldCompareVersionsNumerically ("6.14.8-2-pve", "6.14.11-2-pve", true)""", () => RebootRequired_ShouldCompareVersionsNumerically("6.14.8-2-pve", "6.14.11-2-pve", true)),
            ("""RebootRequired_ShouldCompareVersionsNumerically ("6.8.12-9-pve", "6.8.12-10-pve", true)""", () => RebootRequired_ShouldCompareVersionsNumerically("6.8.12-9-pve", "6.8.12-10-pve", true)),
            ("""RebootRequired_ShouldCompareVersionsNumerically ("6.14.11-2-pve", "6.14.11-2-pve", false)""", () => RebootRequired_ShouldCompareVersionsNumerically("6.14.11-2-pve", "6.14.11-2-pve", false)),
            ("""RebootRequired_ShouldCompareVersionsNumerically ("6.17.1-1-pve", "6.14.11-2-pve", false)""", () => RebootRequired_ShouldCompareVersionsNumerically("6.17.1-1-pve", "6.14.11-2-pve", false)),
            ("""RebootRequired_ShouldCompareVersionsNumerically (null, "6.14.11-2-pve", false)""", () => RebootRequired_ShouldCompareVersionsNumerically(null, "6.14.11-2-pve", false)),
            ("""RebootRequired_ShouldCompareVersionsNumerically ("6.14.8-2-pve", null, false)""", () => RebootRequired_ShouldCompareVersionsNumerically("6.14.8-2-pve", null, false)),
            ("""RebootRequired_ShouldCompareVersionsNumerically ("noyau-maison", "6.14.11-2-pve", false)""", () => RebootRequired_ShouldCompareVersionsNumerically("noyau-maison", "6.14.11-2-pve", false)));

        void NewestInstalled_WhenOptInBackportKernelOfProxmox8_ShouldCountIt()
        {
            // "Opt-in" kernel of Proxmox VE 8 (Debian 12 backport): uname -r "6.14.11-1-bpo12-pve".
            var newest = KernelVersions.NewestInstalled(
            [
                Package("proxmox-kernel-6.8.12-11-pve-signed", "6.8.12-11"),
                Package("proxmox-kernel-6.14.8-2-bpo12-pve-signed", "6.14.8-2~bpo12+1"),
                Package("proxmox-kernel-6.14.11-1-bpo12-pve-signed", "6.14.11-1~bpo12+1")
            ]);

            Assert.Multiple(() =>
            {
                Assert.That(newest, Is.EqualTo("6.14.11-1-bpo12-pve"));
                Assert.That(KernelVersions.RebootRequired("6.14.8-2-bpo12-pve", newest), Is.True);
            });
        }

        void NewestInstalled_ShouldOnlyConsiderInstalledVersionedKernels()
        {
            var newest = KernelVersions.NewestInstalled(
            [
                Package("proxmox-kernel-6.14", "6.14.11-2"),
                Package("proxmox-default-kernel", "1.1.0"),
                Package("proxmox-kernel-6.14.8-2-pve-signed", "6.14.8-2"),
                Package("proxmox-kernel-6.14.11-2-pve-signed", "6.14.11-2"),
                Package("pve-kernel-5.15.158-2-pve", "5.15.158-2"),
                Package("proxmox-kernel-6.17.1-1-pve-signed", "6.17.1-1", "ConfigFiles")
            ]);

            Assert.That(newest, Is.EqualTo("6.14.11-2-pve"), "méta-paquets et noyaux désinstallés (ConfigFiles) ignorés");
        }

        void Running_ShouldPreferCurrentKernelReleaseThenKversion()
        {
            Assert.Multiple(() =>
            {
                Assert.That(KernelVersions.Running(Json("""{"current-kernel":{"release":"6.14.8-2-pve","sysname":"Linux"},"kversion":"Linux 6.1.0 #1"}""")),
                    Is.EqualTo("6.14.8-2-pve"));
                Assert.That(KernelVersions.Running(Json("""{"kversion":"Linux 6.8.12-4-pve #1 SMP PREEMPT_DYNAMIC PMX 6.8.12-4 x86_64"}""")),
                    Is.EqualTo("6.8.12-4-pve"));
                Assert.That(KernelVersions.Running(Json("{}")), Is.Null);
            });
        }

        void NewestInstalled_WhenNoKernelPackage_ShouldBeNull() =>
            Assert.That(KernelVersions.NewestInstalled([Package("pve-manager", "9.0.10")]), Is.Null);

        void RebootRequired_ShouldCompareVersionsNumerically(string? running, string? installed, bool expected) =>
            Assert.That(KernelVersions.RebootRequired(running, installed), Is.EqualTo(expected));
    }

    private static PveAptVersion Package(string name, string version, string state = "Installed") =>
        new() { Package = name, Version = version, OldVersion = version, CurrentState = state };

    private static JsonElement Json(string text)
    {
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    // Malformed output from a node (Unicode digits, number too long): unreadable version, never an exception.
    [TestCase("6.14.8-99999999999-pve")]
    [TestCase("99999999999.1.1-1-pve")]
    [TestCase("6.14.\u0668-2-pve")]
    public void RebootRequired_WhenAReleaseNumberIsUnreadable_ShouldBeFalse(string release) =>
        Assert.Multiple(() =>
        {
            Assert.That(KernelVersions.RebootRequired("6.14.8-2-pve", release), Is.False);
            Assert.That(KernelVersions.Compare(release, "6.14.8-2-pve"), Is.LessThan(0));
        });
}
