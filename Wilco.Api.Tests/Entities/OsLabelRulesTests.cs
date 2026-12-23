using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class OsLabelRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Label_WhenSystemRead_ShouldGiveOneLabelPerVersion", Label_WhenSystemRead_ShouldGiveOneLabelPerVersion),
            ("MatchesOsType_WhenTheVmNumberWasTakenByAnotherFamily_ShouldDropTheKnownLabel", MatchesOsType_WhenTheVmNumberWasTakenByAnotherFamily_ShouldDropTheKnownLabel),
            ("SameVm_WhenTheUuidChangedUnderTheSameNumber_ShouldForgetTheKnownSystem", SameVm_WhenTheUuidChangedUnderTheSameNumber_ShouldForgetTheKnownSystem),
            ("System_WhenDebian11_ShouldShowCodename", System_WhenDebian11_ShouldShowCodename),
            ("Of_WhenDebian11At31Oct2026_ShouldBeEnded", Of_WhenDebian11At31Oct2026_ShouldBeEnded),
            ("Label_WhenNodeKernelIsPve_ShouldBeProxmoxFamily", Label_WhenNodeKernelIsPve_ShouldBeProxmoxFamily),
            ("FailureReason_WhenEnded_ShouldNameSystemAndDate", FailureReason_WhenEnded_ShouldNameSystemAndDate),
            ("Label_WhenGuestSeesAPveKernel_ShouldKeepItsOwnSystem", Label_WhenGuestSeesAPveKernel_ShouldKeepItsOwnSystem),
            ("Label_WhenTwoDebianVersions_ShouldNotMergeThem", Label_WhenTwoDebianVersions_ShouldNotMergeThem),
            ("Of_WhenEndWithinThreshold_ShouldBeEndingSoonWithDays", Of_WhenEndWithinThreshold_ShouldBeEndingSoonWithDays),
            ("Of_WhenEndBeyondThreshold_ShouldBeSupported", Of_WhenEndBeyondThreshold_ShouldBeSupported),
            ("Of_WhenThresholdZero_ShouldNeverWarn", Of_WhenThresholdZero_ShouldNeverWarn),
            ("FailureReason_WhenSupported_ShouldBeNull", FailureReason_WhenSupported_ShouldBeNull),
            ("Label_WhenNothingKnown_ShouldBeNull", Label_WhenNothingKnown_ShouldBeNull),
            ("Of_WhenBranchUnknown_ShouldBeUnknown", Of_WhenBranchUnknown_ShouldBeUnknown));

        void Label_WhenSystemRead_ShouldGiveOneLabelPerVersion()
        {
            (string text, string? osType, string expected)[] table =
            [
                ("Debian GNU/Linux 11 (bullseye)", null, "Debian 11 (bullseye)"),
                ("Debian GNU/Linux 12 (bookworm)", null, "Debian 12 (bookworm)"),
                ("Debian GNU/Linux 13 (trixie)", null, "Debian 13 (trixie)"),
                ("Debian 12", null, "Debian 12 (bookworm)"),
                ("Ubuntu 22.04.5 LTS", null, "Ubuntu 22.04"),
                ("Microsoft Windows Server 2022 Standard", null, "Windows Server 2022"),
                ("Microsoft Windows 11 Pro", null, "Windows 11"),
                ("AlmaLinux 9.4 (Seafoam Ocelot)", null, "AlmaLinux 9"),
                ("CentOS Linux 7 (Core)", null, "CentOS Linux 7"),
                ("Rocky Linux 9.3 (Blue Onyx)", null, "Rocky Linux 9"),
                ("", "l26", "Linux"),
            ];
            var fautes = new List<string>();
            foreach (var (text, osType, expected) in table)
                try { Label_WhenSystemRead_ShouldGiveOneLabelPerVersionCas(text, osType, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({text}, {osType}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void MatchesOsType_WhenTheVmNumberWasTakenByAnotherFamily_ShouldDropTheKnownLabel()
        {
            (string known, string? osType, bool expected)[] table =
            [
                ("Debian 10 (buster)", "win11", false),
                ("Windows 11", "l26", false),
                ("Debian 10 (buster)", "l26", true),
                ("Windows Server 2022", "win11", true),
                ("Debian 10 (buster)", null, true),
                ("Debian 10 (buster)", "other", true),
            ];
            var fautes = new List<string>();
            foreach (var (known, osType, expected) in table)
                try { MatchesOsType_WhenTheVmNumberWasTakenByAnotherFamily_ShouldDropTheKnownLabelCas(known, osType, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({known}, {osType}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void SameVm_WhenTheUuidChangedUnderTheSameNumber_ShouldForgetTheKnownSystem()
        {
            var uuid = OsLabelRules.SmbiosUuid("manufacturer=QEMU,uuid=A1B2C3D4-0000-4000-8000-000000000105,base64=1");
            Assert.That(uuid, Is.EqualTo("a1b2c3d4-0000-4000-8000-000000000105"));
            Assert.That(OsLabelRules.SmbiosUuid("manufacturer=QEMU"), Is.Null);
            Assert.That(OsLabelRules.SameVm(uuid, uuid), Is.True, "même VM");
            Assert.That(OsLabelRules.SameVm(uuid, "ffffffff-0000-4000-8000-000000000105"), Is.False, "autre VM sous le même n°");
            Assert.That(OsLabelRules.SameVm(null, uuid), Is.True, "ancienne ligne sans identifiant : on garde");
            Assert.That(OsLabelRules.SameVm(uuid, null), Is.True, "config pas encore lue : on garde");
        }

        void System_WhenDebian11_ShouldShowCodename()
        {
            var os = new GuestOsRelease("debian", "11", "Debian GNU/Linux 11 (bullseye)");
            var system = SoftwareCatalog.System(os, null, []);
            Assert.That(system!.Value.Version, Is.EqualTo("11 (bullseye)"));
            Assert.That(system.Value.Cycle, Is.EqualTo("11"));
        }

        void Of_WhenDebian11At31Oct2026_ShouldBeEnded()
        {
            var today = new DateOnly(2026, 10, 31);
            var status = EndOfLifeRules.Status(EndOfLifeRules.Parse("""[{"cycle":"11","eol":"2026-08-31","lts":true,"releaseDate":"2021-08-14"},{"cycle":"12","eol":"2028-06-30"}]"""), "11", today);
            Assert.That(OsSupportRules.Of(status, today, 90).State, Is.EqualTo(OsSupportState.Ended));
        }

        void Label_WhenNodeKernelIsPve_ShouldBeProxmoxFamily()
        {
            const string debian = "Debian GNU/Linux 13 (trixie)";
            const string kernel = "6.14.8-2-pve";
            string[] pveServices = ["pveproxy", "sshd"];
            string[] pbsServices = ["proxmox-backup-proxy", "sshd"];
            InstalledPackage[] pbsPackage = [new("proxmox-backup-server", "4.0.4-1")];
            (string? kernelRead, bool isVm, string[]? services, InstalledPackage[]? packages, string expected)[] table =
            [
                (kernel, false, pveServices, null, "Debian 13 (trixie)"),
                (kernel, true, pveServices, null, "Proxmox VE"),
                (kernel, true, pveServices, [new InstalledPackage("pve-manager", "9.0.3")], "Proxmox VE 9"),
                (kernel, true, pbsServices, pbsPackage, "Proxmox Backup Server 4"),
                (kernel, true, pbsServices, null, "Proxmox Backup Server"),
                (kernel, true, null, null, "Proxmox VE"),
                ("6.1.0-13-amd64", true, pveServices, null, "Debian 13 (trixie)")
            ];
            var fautes = new List<string>();
            foreach (var (kernelRead, isVm, services, packages, expected) in table)
            {
                var label = OsLabelRules.Label(debian, "l26", kernelRead, isVm, services, packages);
                if (label != expected)
                    fautes.Add($"({kernelRead}, VM {isVm}, {string.Join('+', services ?? [])}) : {label} au lieu de {expected}");
            }

            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
            Assert.That(OsFamilies.Of("l26", "Debian GNU/Linux", OsLabelRules.Label(debian, "l26", kernel, true, pbsServices)), Is.EqualTo(OsFamily.Proxmox));
        }

        void FailureReason_WhenEnded_ShouldNameSystemAndDate() =>
            Assert.That(OsSupportRules.FailureReason("Debian 11 (bullseye)", new OsSupportDto(OsSupportState.Ended, new DateOnly(2026, 8, 31), null)),
                Does.Contain("Debian 11 (bullseye)").And.Contain("31/08/2026"));

        void Label_WhenGuestSeesAPveKernel_ShouldKeepItsOwnSystem() =>
            Assert.That(OsLabelRules.Label("Debian GNU/Linux 12 (bookworm)", "l26", "6.8.12-4-pve"), Is.EqualTo("Debian 12 (bookworm)"));

        void Label_WhenTwoDebianVersions_ShouldNotMergeThem() =>
            Assert.That(OsLabelRules.Label("Debian GNU/Linux 11 (bullseye)", null), Is.Not.EqualTo(OsLabelRules.Label("Debian GNU/Linux 12 (bookworm)", null)));

        void Of_WhenEndWithinThreshold_ShouldBeEndingSoonWithDays() =>
            Assert.That(OsSupportRules.Of(Status(new DateOnly(2026, 12, 1), false), new DateOnly(2026, 10, 31), 90), Is.EqualTo(new OsSupportDto(OsSupportState.EndingSoon, new DateOnly(2026, 12, 1), 31)));

        void Of_WhenEndBeyondThreshold_ShouldBeSupported() =>
            Assert.That(OsSupportRules.Of(Status(new DateOnly(2028, 6, 30), false), new DateOnly(2026, 10, 31), 90).State, Is.EqualTo(OsSupportState.Supported));

        void Of_WhenThresholdZero_ShouldNeverWarn() =>
            Assert.That(OsSupportRules.Of(Status(new DateOnly(2026, 11, 2), false), new DateOnly(2026, 10, 31), 0).State, Is.EqualTo(OsSupportState.Supported));

        void FailureReason_WhenSupported_ShouldBeNull() =>
            Assert.That(OsSupportRules.FailureReason("Debian 12 (bookworm)", new OsSupportDto(OsSupportState.Supported, null, null)), Is.Null);

        void Label_WhenNothingKnown_ShouldBeNull() => Assert.That(OsLabelRules.Label(null, null), Is.Null);

        void Of_WhenBranchUnknown_ShouldBeUnknown() => Assert.That(OsSupportRules.Of(null, new DateOnly(2026, 10, 31), 90).State, Is.EqualTo(OsSupportState.Unknown));
    }

    private static void Label_WhenSystemRead_ShouldGiveOneLabelPerVersionCas(string text, string? osType, string expected) =>
        Assert.That(OsLabelRules.Label(text, osType), Is.EqualTo(expected));

    private static void MatchesOsType_WhenTheVmNumberWasTakenByAnotherFamily_ShouldDropTheKnownLabelCas(string known, string? osType, bool expected) =>
        Assert.That(OsLabelRules.MatchesOsType(known, osType), Is.EqualTo(expected));

    private static EndOfLifeStatus Status(DateOnly? eol, bool ended) => new(new EndOfLifeCycle("11", null, null, eol, ended, true, null), ended, eol);
}
