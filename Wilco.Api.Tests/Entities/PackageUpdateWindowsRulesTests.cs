using Entities.Localization;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class PackageUpdateWindowsRulesTests
{
    private const string Pending = """
        guest=115
        tool=windows
        wu=b1|KB5068861|2026-10 Mise à jour cumulative pour Windows 11, version 24H2|0fa1201d-4330-4fa8-8ae9-b877473b6441|812|1|1
        wu=b3|KB5067036|Mise à jour de la pile de maintenance|e6cf1350-c01b-414d-a61f-263d14d133b4|22|1|0
        wu=b4|KB2267602|Microsoft Defender Antivirus|e0789628-ce08-4437-be74-2495b842f43b|96|1|0
        wu=d1||Intel Corporation, System, 10.0.119.4|ebfc1fc5-71a4-4f7b-9aca-3b9a503104a0|2|2|0
        wu=u1||Windows 11, version 25H2|3689bdc8-b205-4af4-8d4a-a63924c5e9d5|3900|1|0
        reboot=1
        winget=1
        wg=Name                Id                       Version  Available Source
        wg=----------------------------------------------------------------------
        wg=7-Zip 24.08 (x64)   7zip.7zip                24.08    25.01     winget
        wg=Notepad++ (64-bit)  Notepad++.Notepad++      8.7.1    8.8.6     winget
        wg=2 upgrades available.
        guest-end=115
        guest=117
        tool=windows
        wugpo=DisableWindowsUpdateAccess
        wuerr=0x8024002E
        winget=0
        guest-end=117
        """;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ParsePending_WhenWindows_ShouldReadUpdatesByCategoryIdWingetAndThePolicy", ParsePending_WhenWindows_ShouldReadUpdatesByCategoryIdWingetAndThePolicy),
            ("WindowsFailures_WhenAKbFails_ShouldGiveItsCodeAndKnownCause", WindowsFailures_WhenAKbFails_ShouldGiveItsCodeAndKnownCause),
            ("Selected_WhenEachMode_ShouldLeaveDriversAndUpgradesOutUnlessTicked", Selected_WhenEachMode_ShouldLeaveDriversAndUpgradesOutUnlessTicked),
            ("CategoryText_WhenReadInTheBackground_ShouldShowTheCategoryInTheViewersLanguage", CategoryText_WhenReadInTheBackground_ShouldShowTheCategoryInTheViewersLanguage),
            ("Selected_WhenOnlyKbsFromAVulnerability_ShouldTakeThoseAloneAndSendPkg", Selected_WhenOnlyKbsFromAVulnerability_ShouldTakeThoseAloneAndSendPkg),
            ("""IsKbList_WhenPackagesForAWindowsVm_ShouldAcceptKbsOnly (new[] { "KB5126655" }, true)""", () => IsKbList_WhenPackagesForAWindowsVm_ShouldAcceptKbsOnly(new[] { "KB5126655" }, true)),
            ("""IsKbList_WhenPackagesForAWindowsVm_ShouldAcceptKbsOnly (new[] { "KB5126655", "KB5012170" }, true)""", () => IsKbList_WhenPackagesForAWindowsVm_ShouldAcceptKbsOnly(new[] { "KB5126655", "KB5012170" }, true)),
            ("""IsKbList_WhenPackagesForAWindowsVm_ShouldAcceptKbsOnly (new[] { "openssl" }, false)""", () => IsKbList_WhenPackagesForAWindowsVm_ShouldAcceptKbsOnly(new[] { "openssl" }, false)),
            ("""IsKbList_WhenPackagesForAWindowsVm_ShouldAcceptKbsOnly (new[] { "KB5126655", "openssl" }, false)""", () => IsKbList_WhenPackagesForAWindowsVm_ShouldAcceptKbsOnly(new[] { "KB5126655", "openssl" }, false)),
            ("IsKbList_WhenPackagesForAWindowsVm_ShouldAcceptKbsOnly (new string[0], false)", () => IsKbList_WhenPackagesForAWindowsVm_ShouldAcceptKbsOnly(Array.Empty<string>(), false)));

        void ParsePending_WhenWindows_ShouldReadUpdatesByCategoryIdWingetAndThePolicy()
        {
            var reads = PackageUpdateRules.ParsePending(Pending);
            var win = reads[0].Windows!;
            Assert.Multiple(() =>
            {
                Assert.That(reads[0].Tool, Is.EqualTo("windows"));
                Assert.That(win.Updates.Select(u => u.Kind), Is.EqualTo(new[]
                {
                    WindowsUpdateKind.Normal, WindowsUpdateKind.Normal, WindowsUpdateKind.Normal, WindowsUpdateKind.Driver, WindowsUpdateKind.Upgrade
                }));
                Assert.That(win.Updates.Select(u => u.Security), Is.EqualTo(new[] { true, true, false, false, false }), "Sécurité et Critique");
                Assert.That(reads[0].Packages, Has.Count.EqualTo(3), "en attente : sans pilote ni mise à niveau");
                Assert.That(reads[0].Security, Is.EqualTo(2));
                Assert.That(reads[0].RebootRequired, Is.True);
                Assert.That(win.Winget, Is.True);
                Assert.That(win.WingetApps, Is.EqualTo(new[] { new WingetAppDto("7-Zip 24.08 (x64)", "24.08", "25.01"), new WingetAppDto("Notepad++ (64-bit)", "8.7.1", "8.8.6") }));
                Assert.That(reads[1].Windows!.Gpo, Is.EqualTo("DisableWindowsUpdateAccess"));
                Assert.That(reads[1].Failed, Is.False, "lue : la stratégie est une réponse");
            });
        }

        void WindowsFailures_WhenAKbFails_ShouldGiveItsCodeAndKnownCause()
        {
            string[] output =
            [
                "to install: 2", "[1/2] KB5068787  2026-10 Mise à jour cumulative  installed  0x00000000  reboot required",
                "[2/2] KB5034439  Mise à jour de l'environnement de récupération Windows (WinRE)  FAILED  0x80070643", "== fin code=1 reboot=1 KB5068787"
            ];
            Assert.Multiple(() =>
            {
                Assert.That(PackageUpdateRules.WindowsFailures(output).Single(), Is.EqualTo(new WindowsUpdateFailure("KB5034439",
                    "Mise à jour de l'environnement de récupération Windows (WinRE)", "0x80070643")));
                Assert.That(PackageUpdateRules.WindowsWarning(output), Does.Contain("KB5034439").And.Contain("ERROR_INSTALL_FAILURE").And.Contain("WinRE"));
                Assert.That(PackageUpdateRules.Progress(output), Is.EqualTo(new PackageRunProgress(2, 2)));
                Assert.That(PackageUpdateRules.Updated(output), Is.EqualTo(1), "la KB en échec ne compte pas");
                Assert.That(PackageUpdateRules.HResultName("0x8024002e"), Is.EqualTo("WU_E_WU_DISABLED"));
            });
        }

        void Selected_WhenEachMode_ShouldLeaveDriversAndUpgradesOutUnlessTicked()
        {
            var updates = PackageUpdateRules.ParsePending(Pending)[0].Windows!.Updates;
            Assert.Multiple(() =>
            {
                Assert.That(PackageUpdateRules.Selected(updates, PackageUpdateMode.All, []).Select(u => u.Kb), Is.EqualTo(new[] { "KB5068861", "KB5067036", "KB2267602" }));
                Assert.That(PackageUpdateRules.Selected(updates, PackageUpdateMode.All, ["d1"]).Select(u => u.Id), Does.Contain("d1"));
                Assert.That(PackageUpdateRules.Selected(updates, PackageUpdateMode.Security, []).Select(u => u.Kb), Is.EqualTo(new[] { "KB5068861", "KB5067036" }));
                Assert.That(PackageUpdateRules.WindowsWire(PackageUpdateMode.All, ["d1"]), Is.EqualTo(("plus", (IReadOnlyList<string>)["d1"])).Using<(string, IReadOnlyList<string>)>((a, b) => a.Item1 == b.Item1 && a.Item2.SequenceEqual(b.Item2)));
                Assert.That(PackageUpdateRules.WindowsWire(PackageUpdateMode.Security, ["d1"]).Mode, Is.EqualTo("security"));
                Assert.That(PackageUpdateRules.WindowsArgument(115, "plus", "a1b2c3d4e5f6", ["d1"]), Is.EqualTo("115:plus:a1b2c3d4e5f6:d1"));
                Assert.That(PackageUpdateRules.WindowsArgument(115, "plus", "a1b2c3d4e5f6", []), Is.Null, "plus sans mise à jour en plus");
                Assert.That(PackageUpdateRules.WindowsArgument(115, "winget", "a1b2c3d4e5f6", []), Is.EqualTo("115:winget:a1b2c3d4e5f6"));
                Assert.That(PackageUpdateRules.WindowsArgument(115, "rm", "a1b2c3d4e5f6", []), Is.Null);
            });
        }

        void CategoryText_WhenReadInTheBackground_ShouldShowTheCategoryInTheViewersLanguage()
        {
            var updates = LanguageScope.Render(Languages.English, () => PackageUpdateRules.ParsePending(Pending)[0].Windows!.Updates);
            Assert.Multiple(() =>
            {
                Assert.That(updates[0].Category, Is.EqualTo("Sécurité"), "le français en base, quelle que soit la langue de la lecture");
                Assert.That(LanguageScope.Render(Languages.French, () => updates.Select(PackageUpdateRules.CategoryText).ToList()),
                    Is.EqualTo(new[] { "Sécurité", "Critique", "Définitions", "Pilote", "Mise à niveau" }));
                Assert.That(LanguageScope.Render(Languages.English, () => updates.Select(PackageUpdateRules.CategoryText).ToList()),
                    Is.EqualTo(new[] { "Security", "Critical", "Definitions", "Driver", "Upgrade" }));
                Assert.That(LanguageScope.Render(Languages.English, () => PackageUpdateRules.CategoryText(new WindowsUpdateDto { Category = "Pilote" })),
                    Is.EqualTo("Pilote"), "lecture d'avant, sans les textes : telle quelle");
            });
        }

        void Selected_WhenOnlyKbsFromAVulnerability_ShouldTakeThoseAloneAndSendPkg()
        {
            var updates = PackageUpdateRules.ParsePending(Pending)[0].Windows!.Updates;
            Assert.Multiple(() =>
            {
                Assert.That(PackageUpdateRules.Selected(updates, PackageUpdateMode.Package, ["KB5068861"]).Select(u => u.Kb), Is.EqualTo(new[] { "KB5068861" }));
                Assert.That(PackageUpdateRules.WindowsWire(PackageUpdateMode.Package, ["KB5068861"]).Mode, Is.EqualTo("pkg"));
                Assert.That(PackageUpdateRules.WindowsArgument(115, "pkg", "a1b2c3d4e5f6", ["KB5068861"]), Is.EqualTo("115:pkg:a1b2c3d4e5f6:KB5068861"));
                Assert.That(PackageUpdateRules.WindowsArgument(115, "pkg", "a1b2c3d4e5f6", []), Is.Null, "pkg sans KB");
            });
        }

        void IsKbList_WhenPackagesForAWindowsVm_ShouldAcceptKbsOnly(string[] packages, bool expected) =>
            Assert.That(PackageUpdateRules.IsKbList(packages), Is.EqualTo(expected));
    }
}
