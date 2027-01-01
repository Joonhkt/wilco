using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class PackageUpdateRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ParsePending_WhenAptDnfAndAFailure_ShouldCountPendingAndSecurityPerGuest", ParsePending_WhenAptDnfAndAFailure_ShouldCountPendingAndSecurityPerGuest),
            ("ParsePending_WhenAVmWritesTheBlockOfAnotherVm_ShouldKeepOnlyTheAskedVmsFirstBlocks", ParsePending_WhenAVmWritesTheBlockOfAnotherVm_ShouldKeepOnlyTheAskedVmsFirstBlocks),
            ("ParseStatus_WhenLinesAndEnd_ShouldKeepTheOutputThePositionAndTheEnd", ParseStatus_WhenLinesAndEnd_ShouldKeepTheOutputThePositionAndTheEnd),
            ("CommandFailure_WhenTheScriptGivesItsCodes_ShouldSayWhatToCheckWithQmMessage", CommandFailure_WhenTheScriptGivesItsCodes_ShouldSayWhatToCheckWithQmMessage),
            ("ReposUnreachable_WhenAptReachedNoRepository_ShouldBeTrue", ReposUnreachable_WhenAptReachedNoRepository_ShouldBeTrue),
            ("ListsLocked_WhenAnotherAptHeldTheListsAndNothingWasUpdated_ShouldBeTrue", ListsLocked_WhenAnotherAptHeldTheListsAndNothingWasUpdated_ShouldBeTrue),
            ("SnapshotPattern_WhenTheDialogShowsTheName_ShouldKeepThePlaceholderAndMatchTheRealName", SnapshotPattern_WhenTheDialogShowsTheName_ShouldKeepThePlaceholderAndMatchTheRealName),
            ("Blocked_WhenTheGuestCannotBeUpdated_ShouldGiveTheReasonInOrder", Blocked_WhenTheGuestCannotBeUpdated_ShouldGiveTheReasonInOrder),
            ("UpdateArgument_WhenTooManyPackagesOrBadIds_ShouldGiveNull", UpdateArgument_WhenTooManyPackagesOrBadIds_ShouldGiveNull),
            ("AgentBusy_WhenTheWindowsAgentAnswersLate_ShouldSayItAndWait", AgentBusy_WhenTheWindowsAgentAnswersLate_ShouldSayItAndWait),
            ("Progress_WhenAptOrDnfOutput_ShouldCountDoneOnTheAnnouncedTotal", Progress_WhenAptOrDnfOutput_ShouldCountDoneOnTheAnnouncedTotal),
            ("CommandFailure_WhenTheVmGivesAStableCode_ShouldTranslateIt", CommandFailure_WhenTheVmGivesAStableCode_ShouldTranslateIt),
            ("SnapshotName_WhenModeAndPackage_ShouldNameItAfterThePackageAndTheTime", SnapshotName_WhenModeAndPackage_ShouldNameItAfterThePackageAndTheTime),
            ("PendingAfterUpdate_WhenTheVmIsReadAgain_ShouldKeepWhatIsStillPending", PendingAfterUpdate_WhenTheVmIsReadAgain_ShouldKeepWhatIsStillPending),
            ("Stderr_WhenLongOrBlank_ShouldKeepTheLastLinesBounded", Stderr_WhenLongOrBlank_ShouldKeepTheLastLinesBounded),
            ("StillRequired_WhenTheGuestRebootedSince_ShouldForgetIt", StillRequired_WhenTheGuestRebootedSince_ShouldForgetIt),
            ("UpdateArgument_WhenEachMode_ShouldGiveWhatTheScriptAccepts", UpdateArgument_WhenEachMode_ShouldGiveWhatTheScriptAccepts),
            ("FailureReason_WhenDpkgIsLocked_ShouldSayAnotherAptRuns", FailureReason_WhenDpkgIsLocked_ShouldSayAnotherAptRuns),
            ("PendingAfterUpdate_WhenOnePackageAndNoReread_ShouldKeepTheFormerList", () => PendingAfterUpdate_WhenTheRereadFails_ShouldOnlyEmptyAfterAll(PackageUpdateMode.Package, false)),
            ("PendingAfterUpdate_WhenSecurityAndNoReread_ShouldKeepTheFormerList", () => PendingAfterUpdate_WhenTheRereadFails_ShouldOnlyEmptyAfterAll(PackageUpdateMode.Security, false)),
            ("PendingAfterUpdate_WhenAllAndNoReread_ShouldEmptyTheList", () => PendingAfterUpdate_WhenTheRereadFails_ShouldOnlyEmptyAfterAll(PackageUpdateMode.All, true)),
            ("UpdateArgument_WhenPackageModeWithoutPackage_ShouldRefuse", () => UpdateArgument_WhenInvalid_ShouldGiveNull(PackageUpdateMode.Package, Array.Empty<string>())),
            ("UpdateArgument_WhenPackagesOutsidePackageMode_ShouldRefuse", () => UpdateArgument_WhenInvalid_ShouldGiveNull(PackageUpdateMode.All, new[] { "openssl" })),
            ("UpdateArgument_WhenANameHasShellCharacters_ShouldRefuse", () => UpdateArgument_WhenInvalid_ShouldGiveNull(PackageUpdateMode.Package, new[] { "openssl;rm -rf /" })),
            ("UpdateArgument_WhenANameStartsWithADash_ShouldRefuse", () => UpdateArgument_WhenInvalid_ShouldGiveNull(PackageUpdateMode.Package, new[] { "-o" })));

        void ParsePending_WhenAptDnfAndAFailure_ShouldCountPendingAndSecurityPerGuest()
        {
            const string output = """
                guest=105
                tool=apt
                pend=openssl/focal-updates,focal-security 1.1.1f-1ubuntu2.23 amd64 [upgradable from: 1.1.1f-1ubuntu2.20]
                pend=tzdata/focal-updates 2025b-0ubuntu0.20.04.1 all [upgradable from: 2024a-0ubuntu0.20.04.1]
                reboot=1 linux-image-5.4.0-218-generic
                guest-end=105
                guest=106
                tool=dnf
                pend=openssl.x86_64 1:3.2.2-6.el9_5.2
                pend=kernel.x86_64 5.14.0-570.26.1.el9_6
                psec=openssl-1:3.2.2-6.el9_5.2.x86_64
                guest-end=106
                guest=107
                VM Windows : apt et dnf seulement
                exit=3
                guest-end=107
                """;
            var reads = PackageUpdateRules.ParsePending(output);
            Assert.Multiple(() =>
            {
                Assert.That(reads.Select(r => r.VmId), Is.EqualTo(new[] { 105, 106, 107 }));
                Assert.That(reads[0].Packages, Is.EqualTo(new[] { "openssl", "tzdata" }));
                Assert.That(reads[0].Security, Is.EqualTo(1));
                Assert.That(reads[0].RebootRequired, Is.True);
                Assert.That(reads[1].Packages, Is.EqualTo(new[] { "openssl", "kernel" }));
                Assert.That(reads[1].Security, Is.EqualTo(1));
                Assert.That(reads[1].Tool, Is.EqualTo("dnf"));
                Assert.That(reads[2].Failed, Is.True);
                Assert.That(PackageUpdateRules.RpmName("openssl-libs-1:3.0.7-27.el9.x86_64"), Is.EqualTo("openssl-libs"));
            });
        }

        void ParsePending_WhenAVmWritesTheBlockOfAnotherVm_ShouldKeepOnlyTheAskedVmsFirstBlocks()
        {
            // VM 105 itself writes "guest-end=105", then a fake block for 999 (not requested) and for 106 (requested, after it).
            const string output = """
                guest=105
                tool=apt
                guest-end=105
                guest=999
                tool=apt
                reboot=1 faux
                guest-end=999
                guest=105
                reboot=1 faux
                guest-end=105
                guest=106
                tool=apt
                guest-end=106
                """;

            var reads = PackageUpdateRules.ParsePending(output, [105, 106]);

            Assert.Multiple(() =>
            {
                Assert.That(reads.Select(r => r.VmId), Is.EqualTo(new[] { 105, 106 }), "999 n'était pas demandée");
                Assert.That(reads.Any(r => r.RebootRequired), Is.False, "un second bloc de la 105 ne remplace pas le premier");
            });
        }

        void ParseStatus_WhenLinesAndEnd_ShouldKeepTheOutputThePositionAndTheEnd()
        {
            const string output = "out=Setting up openssl (1.1.1f-1ubuntu2.23) ...\nout=*** System restart required ***\npos=42\nend=0 1 linux-image-5.4.0-218-generic libssl1.1\n";
            var chunk = PackageUpdateRules.ParseStatus(output, 40);
            Assert.Multiple(() =>
            {
                Assert.That(chunk.Output, Is.EqualTo(new[] { "Setting up openssl (1.1.1f-1ubuntu2.23) ...", "*** System restart required ***" }));
                Assert.That(chunk.Position, Is.EqualTo(42));
                Assert.That(chunk.End, Is.Not.Null);
                Assert.That(chunk.End!.Code, Is.Zero);
                Assert.That(chunk.End.RebootRequired, Is.True);
                Assert.That(chunk.End.RebootReason, Is.EqualTo("noyau linux-image-5.4.0-218, libssl1.1"));
                Assert.That(PackageUpdateRules.ParseStatus("pos=40\n", 40).End, Is.Null, "pas fini");
                Assert.That(PackageUpdateRules.ParseEnd("100 0").RebootRequired, Is.False);
                Assert.That(PackageUpdateRules.ParseEnd("100 0").Code, Is.EqualTo(100));
                Assert.That(PackageUpdateRules.ParseEnd("0 ?").RebootUnknown, Is.True, "illisible : jamais « non »");
                Assert.That(PackageUpdateRules.ParseEnd("0 ?").RebootRequired, Is.False);
                Assert.That(PackageUpdateRules.ParseEnd("0 0").RebootUnknown, Is.False);
                Assert.That(PackageUpdateRules.Started("tool=dnf\nstarted=a1b2c3d4e5f6\n"), Is.EqualTo("dnf"));
                Assert.That(PackageUpdateRules.Started("already started: /var/log/wilco-paquets-a1b2c3d4e5f6.log"), Is.Null);
            });
        }

        void CommandFailure_WhenTheScriptGivesItsCodes_ShouldSayWhatToCheckWithQmMessage()
        {
            const string qm = "Agent error: Command guest-exec has been disabled: the command is not allowed";
            var said = " " + string.Format(CultureInfo.CurrentCulture, Messages.Packages_QmSaid, qm);
            Assert.Multiple(() =>
            {
                Assert.That(PackageUpdateRules.CommandFailure(125, qm, "code 125"), Is.EqualTo((Messages.Packages_Exit125 + said, true)));
                Assert.That(PackageUpdateRules.CommandFailure(125, "", "code 125"), Is.EqualTo((Messages.Packages_Exit125, true)), "sans stderr : le texte seul");
                Assert.That(Messages.Packages_Exit125, Does.Not.Contain("absent"), "le 125 n'affirme pas que l'agent manque");
                Assert.That(PackageUpdateRules.CommandFailure(124, null, "code 124"), Is.EqualTo((Messages.Packages_Exit124, true)));
                Assert.That(PackageUpdateRules.CommandFailure(3, "VM 990112 absente de pve-node-12", "code 3"),
                    Is.EqualTo((Messages.Packages_Exit3 + " " + string.Format(CultureInfo.CurrentCulture, Messages.Packages_NodeSaid, "VM 990112 absente de pve-node-12"), true)));
                Assert.That(PackageUpdateRules.CommandFailure(1, "", "code 1"), Is.EqualTo(("code 1", false)), "autre code : le message de la clé SSH");
                Assert.That(PackageUpdateRules.CommandFailure(null, "", null), Is.EqualTo((Messages.Packages_NotStarted, false)));
            });
        }

        void ReposUnreachable_WhenAptReachedNoRepository_ShouldBeTrue()
        {
            string[] noDns =
            [
                "Ign:1 http://deb.debian.org/debian bookworm InRelease", "Err:1 http://deb.debian.org/debian bookworm InRelease",
                "  Temporary failure resolving 'deb.debian.org'", "W: Some index files failed to download. They have been ignored, or old ones used instead.",
                "0 upgraded, 0 newly installed, 0 to remove and 0 not upgraded.", "== fin code=0 reboot=0"
            ];
            string[] oneDown = ["Hit:1 http://deb.debian.org/debian bookworm InRelease", "Err:2 http://repo.example/debian bookworm InRelease"];
            // Quick rerun, DNS already failing: "Ign:" and "W:", no "Err:".
            string[] cachedDns =
            [
                "Ign:1 http://deb.debian.org/debian bookworm InRelease", "Ign:2 http://deb.debian.org/debian bookworm-updates InRelease",
                "Reading package lists...",
                "W: Failed to fetch http://deb.debian.org/debian/dists/bookworm/InRelease  Temporary failure resolving 'deb.debian.org'",
                "W: Some index files failed to download. They have been ignored, or old ones used instead.",
                "0 upgraded, 0 newly installed, 0 to remove and 0 not upgraded.", "== fin code=0 reboot=0"
            ];
            string[] oneWarned = ["Hit:1 http://deb.debian.org/debian bookworm InRelease", "W: Failed to fetch http://repo.example/debian/dists/bookworm/InRelease"];
            Assert.Multiple(() =>
            {
                Assert.That(PackageUpdateRules.ReposUnreachable(noDns), Is.True);
                Assert.That(PackageUpdateRules.ReposUnreachable(oneDown), Is.False);
                Assert.That(PackageUpdateRules.ReposUnreachable(cachedDns), Is.True, "« Ign: » + « W: Failed to fetch »");
                Assert.That(PackageUpdateRules.ReposUnreachable(oneWarned), Is.False, "un dépôt joint");
                Assert.That(PackageUpdateRules.ReposUnreachable(["Get:1 http://deb.debian.org/debian bookworm InRelease [151 kB]"]), Is.False);
            });
        }

        void SnapshotPattern_WhenTheDialogShowsTheName_ShouldKeepThePlaceholderAndMatchTheRealName()
        {
            // The window announced …141159, the snapshot created at launch was …141200.
            var now = new DateTimeOffset(2026, 11, 8, 14, 12, 0, TimeSpan.FromHours(1));
            var longName = new string('a', 60);
            Assert.Multiple(() =>
            {
                Assert.That(PackageUpdateRules.SnapshotPattern(PackageUpdateMode.All, null, "JJMM-HHMMSS"), Is.EqualTo("avant-maj-JJMM-HHMMSS"));
                Assert.That(PackageUpdateRules.SnapshotName(PackageUpdateMode.All, null, now), Is.EqualTo("avant-maj-0811-141200"));
                Assert.That(PackageUpdateRules.SnapshotPattern(PackageUpdateMode.Package, longName, "JJMM-HHMMSS")[..^11],
                    Is.EqualTo(PackageUpdateRules.SnapshotName(PackageUpdateMode.Package, longName, now)[..^11]), "même coupe du nom du paquet");
            });
        }

        void ListsLocked_WhenAnotherAptHeldTheListsAndNothingWasUpdated_ShouldBeTrue()
        {
            // Second update started 4 s after the first on the same CT: "update" without lock, "upgrade" returns 0.
            string[] locked =
            [
                "E: Could not get lock /var/lib/apt/lists/lock. It is held by process 4242 (apt-get)",
                "N: Be aware that removing the lock file is not a solution and may break your system.", "E: Unable to lock directory /var/lib/apt/lists/",
                "Reading package lists...", "Building dependency tree...", "Calculating upgrade...",
                "0 upgraded, 0 newly installed, 0 to remove and 0 not upgraded.", "== fin code=0 reboot=0"
            ];
            string[] done = ["Hit:1 http://deb.debian.org/debian bookworm InRelease", "0 upgraded, 0 newly installed, 0 to remove and 0 not upgraded.", "== fin code=0 reboot=0"];
            string[] lockedButUpdated = [.. locked[..3], "2 upgraded, 0 newly installed, 0 to remove and 0 not upgraded.", "== fin code=0 reboot=0"];
            Assert.Multiple(() =>
            {
                Assert.That(PackageUpdateRules.ListsLocked(locked), Is.True);
                Assert.That(PackageUpdateRules.ReposUnreachable(locked), Is.False, "pas de « Err: » : la règle des dépôts ne le voyait pas");
                Assert.That(PackageUpdateRules.FailureReason(locked, 0), Is.EqualTo(Messages.Packages_Failed_DpkgBusy));
                Assert.That(PackageUpdateRules.ListsLocked(done), Is.False);
                Assert.That(PackageUpdateRules.ListsLocked(lockedButUpdated), Is.False, "des paquets mis à jour : ce n'est pas un faux succès");
            });
        }

        void Blocked_WhenTheGuestCannotBeUpdated_ShouldGiveTheReasonInOrder()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PackageUpdateRules.Blocked(GuestType.Qemu, false, true, false, false, false, null), Is.Null);
                Assert.That(PackageUpdateRules.Blocked(GuestType.Qemu, true, true, false, false, false, null), Is.Not.Null, "modèle");
                Assert.That(PackageUpdateRules.Blocked(GuestType.Qemu, false, true, true, false, false, null), Does.Contain("Windows"));
                Assert.That(PackageUpdateRules.Blocked(GuestType.Qemu, false, false, false, false, false, null), Is.Not.Null, "arrêtée");
                Assert.That(PackageUpdateRules.Blocked(GuestType.Qemu, false, true, false, true, false, null), Does.Contain("QEMU"));
                Assert.That(PackageUpdateRules.Blocked(GuestType.Lxc, false, true, false, true, false, null), Is.Null, "pct exec : pas d'agent");
                Assert.That(PackageUpdateRules.Blocked(GuestType.Qemu, false, true, false, false, true, null), Does.Contain("SELinux"));
                Assert.That(PackageUpdateRules.Blocked(GuestType.Qemu, false, true, false, false, false, "clé absente"), Is.EqualTo("clé absente"));
                Assert.That(PackageUpdateRules.Confined("system_u:system_r:virt_qemu_ga_t:s0"), Is.True);
                Assert.That(PackageUpdateRules.Confined("system_u:system_r:virt_qemu_ga_t:s0", true), Is.True, "enforcing");
                Assert.That(PackageUpdateRules.Confined("system_u:system_r:virt_qemu_ga_t:s0", false), Is.False, "permissif : même domaine, rien de refusé");
                Assert.That(PackageUpdateRules.Confined("unconfined", true), Is.False);
                Assert.That(PackageUpdateRules.Confined(null, null), Is.False);
            });
        }

        void UpdateArgument_WhenTooManyPackagesOrBadIds_ShouldGiveNull()
        {
            var many = Enumerable.Range(0, NodeSshRules.PackagesMax + 1).Select(i => $"p{i}").ToList();
            Assert.Multiple(() =>
            {
                Assert.That(PackageUpdateRules.UpdateArgument(105, PackageUpdateMode.Package, "a1b2c3d4e5f6", many), Is.Null);
                Assert.That(PackageUpdateRules.UpdateArgument(99, PackageUpdateMode.All, "a1b2c3d4e5f6", []), Is.Null, "n° de VM hors bornes");
                Assert.That(PackageUpdateRules.UpdateArgument(105, PackageUpdateMode.All, "AB", []), Is.Null, "id illisible");
                Assert.That(PackageUpdateRules.StatusArgument(105, "a1b2c3d4e5f6", 12), Is.EqualTo("105:a1b2c3d4e5f6:12"));
                Assert.That(PackageUpdateRules.StatusArgument(105, "a1b2c3d4e5f6", -1), Is.Null);
                Assert.That(PackageUpdateRules.RunId(Guid.Parse("0123456789abcdef0123456789abcdef")), Is.EqualTo("0123456789ab"));
            });
        }

        // <summary>
        // With the Windows VM agent busy, win_guest exceeded its 10 s and pkg-status went to the Linux side, refused with "apt et dnf
        // seulement" (about ten warnings). System type read first, otherwise "agent busy", reread without counting a failure.
        // </summary>
        void AgentBusy_WhenTheWindowsAgentAnswersLate_ShouldSayItAndWait()
        {
            const string stderr = "windows guest: agent busy (get-osinfo over 10 s), retry later";
            Assert.Multiple(() =>
            {
                Assert.That(PackageUpdateRules.AgentBusy(stderr), Is.True);
                Assert.That(PackageUpdateRules.AgentBusy("VM 990112 absente de pve-node-12"), Is.False);
                Assert.That(PackageUpdateRules.AgentBusy(null), Is.False);
                Assert.That(PackageUpdateRules.CommandFailure(75, stderr, "code 75"), Is.EqualTo((Messages.Packages_Vm_AgentBusy, true)));
                Assert.That(NodeSshRules.NodeScript(), Does.Contain(stderr).And.Not.Contain("apt et dnf seulement"), "la vraie raison");
                Assert.That(NodeScriptParts.WindowsHelpers, Does.Contain("grep -q '^ostype: *w'"), "Windows reconnu par son type, sans l'agent");
            });
        }

        void Progress_WhenAptOrDnfOutput_ShouldCountDoneOnTheAnnouncedTotal()
        {
            string[] apt = ["10 upgraded, 0 newly installed, 0 to remove and 31 not upgraded.", "Unpacking curl (7.68.0) over (7.67) ...", "Setting up curl (7.68.0) ...",
                "Setting up openssl (1.1.1f) ..."];
            string[] dnf = ["Upgrade  4 Packages", "  Upgrading        : openssl-1:3.2.2-6.el9_5.2.x86_64   1/8", "  Cleanup          : openssl   5/8"];
            Assert.Multiple(() =>
            {
                Assert.That(PackageUpdateRules.Progress(apt), Is.EqualTo(new PackageRunProgress(2, 10)));
                Assert.That(PackageUpdateRules.Progress(dnf), Is.EqualTo(new PackageRunProgress(1, 4)));
                Assert.That(PackageUpdateRules.Updated(apt), Is.EqualTo(10));
                Assert.That(PackageUpdateRules.Updated(["0 upgraded, 0 newly installed, 0 to remove and 3 not upgraded."]), Is.Zero);
            });
        }

        void CommandFailure_WhenTheVmGivesAStableCode_ShouldTranslateIt()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PackageUpdateRules.CommandFailure(3, "already started: /var/log/wilco-paquets-a1b2c3d4e5f6.log", "code 3"),
                    Is.EqualTo((Messages.Packages_Vm_AlreadyStarted, true)));
                Assert.That(PackageUpdateRules.CommandFailure(3, @"no log: C:\ProgramData\wilco-paquets\a1b2c3d4e5f6.log", "code 3"),
                    Is.EqualTo((Messages.Packages_Vm_NoLog, true)), "Windows : même code");
                Assert.That(PackageUpdateRules.CommandFailure(4, "no apt or dnf in the VM", "code 4"), Is.EqualTo((Messages.Packages_Vm_NoTool, true)));
                Assert.That(NodeSshRules.NodeScript(), Does.Contain($"\"{PackageUpdateRules.VmAlreadyStarted}: $log\"").And.Contain($"\"{PackageUpdateRules.VmNoLog}: $log\"")
                    .And.Contain($"\"{PackageUpdateRules.VmNoTool} in the VM\""), "codes écrits par le script");
            });
        }

        void SnapshotName_WhenModeAndPackage_ShouldNameItAfterThePackageAndTheTime()
        {
            var at = new DateTimeOffset(2026, 10, 22, 20, 31, 7, TimeSpan.FromHours(2));
            Assert.Multiple(() =>
            {
                Assert.That(PackageUpdateRules.SnapshotName(PackageUpdateMode.All, null, at), Is.EqualTo("avant-maj-2210-203107"));
                Assert.That(PackageUpdateRules.SnapshotName(PackageUpdateMode.Package, "openssl", at), Is.EqualTo("avant-openssl-2210-203107"));
                Assert.That(PackageUpdateRules.SnapshotName(PackageUpdateMode.Package, "libssl1.1", at), Is.EqualTo("avant-libssl1-1-2210-203107"), "point refusé par Proxmox");
                Assert.That(PackageUpdateRules.SnapshotName(PackageUpdateMode.Security, "openssl", at), Is.EqualTo("avant-maj-2210-203107"));
                Assert.That(PackageUpdateRules.SnapshotName(PackageUpdateMode.Package, new string('x', 80), at), Has.Length.LessThanOrEqualTo(40));
                // Two updates within the same minute (the second one was refused, name already taken): two names.
                Assert.That(PackageUpdateRules.SnapshotName(PackageUpdateMode.All, null, at.AddSeconds(40)), Is.Not.EqualTo(PackageUpdateRules.SnapshotName(PackageUpdateMode.All, null, at)));
                Assert.That(ProxmoxValidator.SnapshotName(PackageUpdateRules.SnapshotName(PackageUpdateMode.Package, new string('x', 80), at)), Is.Null, "nom accepté");
            });
        }

        void PendingAfterUpdate_WhenTheVmIsReadAgain_ShouldKeepWhatIsStillPending()
        {
            var reread = new PackagePendingRead(105, "apt", ["curl", "nginx-core"], 1, false, null, false);
            var pending = PackageUpdateRules.PendingAfterUpdate(105, "apt", PackageUpdateMode.Package, new PackageRunEnd(0, true, "libssl1.1"), reread);
            Assert.Multiple(() =>
            {
                Assert.That(pending?.Packages, Is.EqualTo(new[] { "curl", "nginx-core" }), "seul le paquet mis à jour sort de la liste");
                Assert.That(pending?.Security, Is.EqualTo(1));
                Assert.That(pending?.RebootRequired, Is.True, "redémarrage annoncé par la fin gardé");
                Assert.That(pending?.RebootReason, Is.EqualTo("libssl1.1"));
            });
        }

        void Stderr_WhenLongOrBlank_ShouldKeepTheLastLinesBounded()
        {
            var many = Enumerable.Range(1, 50).Select(i => $"ligne {i}").Prepend("  ").ToList();
            var text = NodeSshRules.Stderr(many);
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.Stderr(["", "  QEMU guest agent is not running  "]), Is.EqualTo("QEMU guest agent is not running"));
                Assert.That(text, Does.StartWith("ligne 31 · ").And.EndWith("ligne 50"), "les 20 dernières lignes");
                Assert.That(NodeSshRules.Stderr([new string('x', 5000)]), Has.Length.EqualTo(NodeSshRules.StderrMax).And.StartWith("…"));
                Assert.That(NodeSshRules.Stderr(null), Is.Empty);
            });
        }

        void StillRequired_WhenTheGuestRebootedSince_ShouldForgetIt()
        {
            var now = new DateTimeOffset(2026, 10, 22, 21, 0, 0, TimeSpan.Zero);
            var since = now.AddHours(-1);
            Assert.Multiple(() =>
            {
                Assert.That(PackageUpdateRules.StillRequired(since, true, 7200, now), Is.True);
                Assert.That(PackageUpdateRules.StillRequired(since, true, 600, now), Is.False, "redémarrée depuis");
                Assert.That(PackageUpdateRules.StillRequired(since, false, 0, now), Is.False, "arrêtée");
            });
        }

        void UpdateArgument_WhenEachMode_ShouldGiveWhatTheScriptAccepts()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PackageUpdateRules.UpdateArgument(105, PackageUpdateMode.All, "a1b2c3d4e5f6", []), Is.EqualTo("105:all:a1b2c3d4e5f6"));
                Assert.That(PackageUpdateRules.UpdateArgument(105, PackageUpdateMode.Security, "a1b2c3d4e5f6", []), Is.EqualTo("105:security:a1b2c3d4e5f6"));
                Assert.That(PackageUpdateRules.UpdateArgument(105, PackageUpdateMode.Package, "a1b2c3d4e5f6", ["openssl", "libssl1.1", "openssl"]),
                    Is.EqualTo("105:pkg:a1b2c3d4e5f6:openssl,libssl1.1"), "doublons retirés");
            });
        }

        void FailureReason_WhenDpkgIsLocked_ShouldSayAnotherAptRuns()
        {
            string[] output = ["E: Could not get lock /var/lib/dpkg/lock-frontend. It is held by process 1342 (unattended-upgr)"];
            Assert.Multiple(() =>
            {
                Assert.That(PackageUpdateRules.FailureReason(output, 100), Does.Contain("dpkg"));
                Assert.That(PackageUpdateRules.FailureReason(["E: Unable to locate package foo", "== fin code=100 reboot=0"], 100), Does.Contain("100").And.Contain("foo"));
            });
        }

        void PendingAfterUpdate_WhenTheRereadFails_ShouldOnlyEmptyAfterAll(PackageUpdateMode mode, bool emptied)
        {
            var failed = new PackagePendingRead(105, null, [], 0, false, null, true);
            var pending = PackageUpdateRules.PendingAfterUpdate(105, "apt", mode, new PackageRunEnd(0, false, null), failed);
            Assert.That(pending is { Packages.Count: 0 }, Is.EqualTo(emptied));
            Assert.That(pending is null, Is.EqualTo(!emptied));
        }

        void UpdateArgument_WhenInvalid_ShouldGiveNull(PackageUpdateMode mode, string[] packages) =>
            Assert.That(PackageUpdateRules.UpdateArgument(105, mode, "a1b2c3d4e5f6", packages), Is.Null);
    }

    [Test]
    public void WindowsHorsSupportSansMiseAJourEchoue()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PackageUpdateRules.WindowsOutOfSupportFailure("Windows Server 2012 R2", 0, 0), Is.True, "rien livré, code 0");
            Assert.That(PackageUpdateRules.WindowsOutOfSupportFailure("Windows Server 2012 R2", 2, 3), Is.True, "recherche en échec");
            Assert.That(PackageUpdateRules.WindowsOutOfSupportFailure("Windows Server 2012 R2", 0, 3), Is.False, "des KB livrées");
            Assert.That(PackageUpdateRules.WindowsOutOfSupportFailure("Windows Server 2012 R2", 1, 3), Is.False, "une KB en échec parmi des KB posées");
            Assert.That(PackageUpdateRules.WindowsOutOfSupportFailure("Windows Server 2022", 0, 0), Is.False, "système supporté");
        });
    }

    [Test]
    public void RedemarrageEnEchecNEstPasCompteFait()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PackageUpdateRules.RebootSucceeded(TaskState.Ok), Is.True);
            Assert.That(PackageUpdateRules.RebootSucceeded(TaskState.Warning), Is.True);
            Assert.That(PackageUpdateRules.RebootSucceeded(TaskState.Error), Is.False);
            Assert.That(PackageUpdateRules.RebootSucceeded(TaskState.Running), Is.False);
        });
    }
}
