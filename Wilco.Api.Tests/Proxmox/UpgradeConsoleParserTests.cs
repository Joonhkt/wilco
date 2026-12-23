using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>
///     Reading the output of "pveupgrade --shell" (Proxmox "Upgrade" button): ANSI sequences, progress bar, lines split across
///     two frames, only the apt confirmation gets an answer, any other question stops, end and errors recognized.
/// </summary>
[TestFixture]
public sealed class UpgradeConsoleParserTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Feed_WhenAptAsksToContinue_ShouldAnswerYesOnlyOnce", Feed_WhenAptAsksToContinue_ShouldAnswerYesOnlyOnce),
            ("Feed_WhenAptAnnouncesRemovals_ShouldAskInsteadOfAnswering", Feed_WhenAptAnnouncesRemovals_ShouldAskInsteadOfAnswering),
            ("Feed_WhenAptRemovesOnlyOldKernels_ShouldStillAnswerYes", Feed_WhenAptRemovesOnlyOldKernels_ShouldStillAnswerYes),
            ("Feed_WhenNoRemoval_ShouldStillAnswerYes", Feed_WhenNoRemoval_ShouldStillAnswerYes),
            ("Feed_WhenTheConfirmationIsEchoedAtTheEndOfAnotherLine_ShouldNotAnswer", Feed_WhenTheConfirmationIsEchoedAtTheEndOfAnotherLine_ShouldNotAnswer),
            ("Feed_WhenALineIsSplitAcrossFrames_ShouldRebuildIt", Feed_WhenALineIsSplitAcrossFrames_ShouldRebuildIt),
            ("Feed_WhenPveupgradeStartsItsShell_ShouldSucceedAndNoticeTheKernel", Feed_WhenPveupgradeStartsItsShell_ShouldSucceedAndNoticeTheKernel),
            ("TermProxyProtocol_ShouldFrameLikeTheProxmoxTerminal", TermProxyProtocol_ShouldFrameLikeTheProxmoxTerminal),
            ("Feed_WhenDpkgAsksAboutAConfigurationFile_ShouldStopWithoutAnswering", Feed_WhenDpkgAsksAboutAConfigurationFile_ShouldStopWithoutAnswering),
            ("Feed_WhenAptFailed_ShouldEndInErrorWithTheFirstErrorLine", Feed_WhenAptFailed_ShouldEndInErrorWithTheFirstErrorLine),
            ("Feed_WhenNothingToUpgrade_ShouldSucceedUpToDate", Feed_WhenNothingToUpgrade_ShouldSucceedUpToDate),
            ("Flush_ShouldGiveBackTheUnfinishedLineOnce", Flush_ShouldGiveBackTheUnfinishedLineOnce),
            ("Feed_WhenTheShellPromptComesBackAfterTheConfirmation_ShouldConsiderTheUpgradeFinished", Feed_WhenTheShellPromptComesBackAfterTheConfirmation_ShouldConsiderTheUpgradeFinished),
            ("Feed_ShouldStripAnsiSequencesAndApplyCarriageReturns", Feed_ShouldStripAnsiSequencesAndApplyCarriageReturns),
            ("""Feed_WhenAnotherQuestionComes_ShouldStop ("Do you want to continue? [y/N] ")""", () => Feed_WhenAnotherQuestionComes_ShouldStop("Do you want to continue? [y/N] ")),
            ("""Feed_WhenAnotherQuestionComes_ShouldStop ("You are about to do something potentially harmful.\r\nTo continue type in the phrase 'Yes, do as I say!'\r\n ?] ")""", () => Feed_WhenAnotherQuestionComes_ShouldStop("You are about to do something potentially harmful.\r\nTo continue type in the phrase 'Yes, do as I say!'\r\n ?] ")),
            ("""Feed_WhenAnotherQuestionComes_ShouldStop ("Press [ENTER] to continue")""", () => Feed_WhenAnotherQuestionComes_ShouldStop("Press [ENTER] to continue")));

        void Feed_WhenAptAnnouncesRemovals_ShouldAskInsteadOfAnswering()
        {
            var parser = new UpgradeConsoleParser();

            // Real output of apt-get dist-upgrade (mixed repositories), cut into frames in the middle of the block.
            parser.Feed("Reading package lists... Done\r\nCalculating upgrade... Done\r\nThe following packages will be REMOVED:\r\n  ceph-osd ");
            var asked = parser.Feed("zfsutils-linux*\r\n  proxmox-kernel-6.5.13-6-pve-signed\r\nThe following packages will be upgraded:\r\n  pve-manager\r\n"
                                    + "1 upgraded, 0 newly installed, 3 to remove and 0 not upgraded.\r\nDo you want to continue? [Y/n] ");

            Assert.Multiple(() =>
            {
                Assert.That(asked.Answer, Is.Null);
                Assert.That(asked.Outcome, Is.EqualTo(UpgradeConsoleOutcome.Question));
                Assert.That(asked.Reason, Does.Contain("ceph-osd").And.Contain("zfsutils-linux").And.Contain("proxmox-kernel-6.5.13-6-pve-signed"));
                Assert.That(parser.Answers, Is.Zero);
            });
        }

        void Feed_WhenAptRemovesOnlyOldKernels_ShouldStillAnswerYes()
        {
            var parser = new UpgradeConsoleParser();

            var asked = parser.Feed("The following packages will be REMOVED:\r\n  proxmox-kernel-6.5.13-6-pve-signed pve-kernel-5.15.30-2-pve\r\n"
                                    + "  proxmox-headers-6.5.13-6-pve linux-image-6.1.0-18-amd64\r\n"
                                    + "0 upgraded, 0 newly installed, 4 to remove and 0 not upgraded.\r\nDo you want to continue? [Y/n] ");

            Assert.That(asked.Answer, Is.EqualTo("y\n"));
        }

        void Feed_WhenNoRemoval_ShouldStillAnswerYes()
        {
            var parser = new UpgradeConsoleParser();

            var asked = parser.Feed("The following packages will be upgraded:\r\n  pve-manager\r\n1 upgraded, 0 newly installed, 0 to remove and 0 not upgraded.\r\n"
                                    + "Do you want to continue? [Y/n] ");
            var meta = new UpgradeConsoleParser().Feed("The following packages will be REMOVED:\r\n  proxmox-kernel-6.8\r\nDo you want to continue? [Y/n] ");

            Assert.Multiple(() =>
            {
                Assert.That(asked.Answer, Is.EqualTo("y\n"));
                Assert.That(meta.Outcome, Is.EqualTo(UpgradeConsoleOutcome.Question), "méta-paquet du noyau : jamais retiré sans demander");
            });
        }

        void Feed_WhenTheConfirmationIsEchoedAtTheEndOfAnotherLine_ShouldNotAnswer()
        {
            var asked = new UpgradeConsoleParser().Feed("postinst: Do you want to continue? [Y/n] ");

            Assert.That(asked.Answer, Is.Null);
        }

        void Feed_WhenAptAsksToContinue_ShouldAnswerYesOnlyOnce()
        {
            var parser = new UpgradeConsoleParser();

            var asked = parser.Feed("2 upgraded, 0 newly installed.\r\nDo you want to continue? [Y/n] ");
            var again = parser.Feed("");

            Assert.Multiple(() =>
            {
                Assert.That(asked.Answer, Is.EqualTo("y\n"));
                Assert.That(asked.Outcome, Is.EqualTo(UpgradeConsoleOutcome.Running));
                Assert.That(again.Answer, Is.Null, "pas deux réponses à la même question");
                Assert.That(parser.Answers, Is.EqualTo(1));
            });
        }

        void Feed_WhenALineIsSplitAcrossFrames_ShouldRebuildIt()
        {
            var parser = new UpgradeConsoleParser();

            var first = parser.Feed("Setting up pve-man");
            var second = parser.Feed("ager (9.0.11) ...\r\n");

            Assert.Multiple(() =>
            {
                Assert.That(first.Lines, Is.Empty);
                Assert.That(parser.PendingLine, Is.Empty);
                Assert.That(second.Lines, Is.EqualTo(new[] { "Setting up pve-manager (9.0.11) ..." }));
            });
        }

        void Feed_WhenPveupgradeStartsItsShell_ShouldSucceedAndNoticeTheKernel()
        {
            var parser = new UpgradeConsoleParser();

            parser.Feed("Do you want to continue? [Y/n] ");
            var step = parser.Feed("y\r\nSetting up proxmox-kernel-6.14.11-2-pve-signed ...\r\n\r\nSeems you installed a kernel update - Please consider rebooting\r\n\r\nstarting shell\r\n");

            Assert.Multiple(() =>
            {
                Assert.That(step.Outcome, Is.EqualTo(UpgradeConsoleOutcome.Succeeded));
                Assert.That(parser.KernelUpdated, Is.True);
                Assert.That(parser.UpToDate, Is.False);
            });
        }

        void TermProxyProtocol_ShouldFrameLikeTheProxmoxTerminal()
        {
            Assert.Multiple(() =>
            {
                Assert.That(TermProxyProtocol.Auth("manager@pve!token", "PVEVNC:ABC"), Is.EqualTo("manager@pve!token:PVEVNC:ABC\n"));
                Assert.That(TermProxyProtocol.Input("é\n"), Is.EqualTo("0:3:é\n"), "longueur en octets UTF-8");
                Assert.That(TermProxyProtocol.Resize(200, 50), Is.EqualTo("1:200:50:"));
                Assert.That(TermProxyProtocol.IsAuthenticated("OK"), Is.True);
                Assert.That(TermProxyProtocol.IsAuthenticated("permission denied"), Is.False);
            });
        }

        void Feed_WhenDpkgAsksAboutAConfigurationFile_ShouldStopWithoutAnswering()
        {
            var parser = new UpgradeConsoleParser();

            var step = parser.Feed("Configuration file '/etc/issue'\r\n ==> Modified (by you or by a script) since installation.\r\n*** issue (Y/I/N/O/D/Z) [default=N] ? ");

            Assert.Multiple(() =>
            {
                Assert.That(step.Outcome, Is.EqualTo(UpgradeConsoleOutcome.Question));
                Assert.That(step.Answer, Is.Null, "jamais de réponse au hasard");
                Assert.That(step.Reason, Is.EqualTo("*** issue (Y/I/N/O/D/Z) [default=N] ?"));
            });
        }

        void Feed_WhenAptFailed_ShouldEndInErrorWithTheFirstErrorLine()
        {
            var parser = new UpgradeConsoleParser();

            parser.Feed("E: Could not get lock /var/lib/dpkg/lock-frontend. It is held by process 1234 (apt-get)\r\n");
            var step = parser.Feed("E: Unable to acquire the dpkg frontend lock\r\nstarting shell\r\n");

            Assert.Multiple(() =>
            {
                Assert.That(step.Outcome, Is.EqualTo(UpgradeConsoleOutcome.Failed));
                Assert.That(step.Reason, Does.StartWith("E: Could not get lock"));
            });
        }

        void Feed_WhenNothingToUpgrade_ShouldSucceedUpToDate()
        {
            var parser = new UpgradeConsoleParser();

            var step = parser.Feed("0 upgraded, 0 newly installed, 0 to remove and 0 not upgraded.\r\n\r\nYour System is up-to-date\r\n\r\nstarting shell\r\n");

            Assert.Multiple(() =>
            {
                Assert.That(step.Outcome, Is.EqualTo(UpgradeConsoleOutcome.Succeeded));
                Assert.That(parser.UpToDate, Is.True);
            });
        }

        void Flush_ShouldGiveBackTheUnfinishedLineOnce()
        {
            var parser = new UpgradeConsoleParser();
            parser.Feed("Unpacking pve-manager");

            Assert.Multiple(() =>
            {
                Assert.That(parser.Flush(), Is.EqualTo("Unpacking pve-manager"));
                Assert.That(parser.Flush(), Is.Null);
            });
        }

        void Feed_WhenTheShellPromptComesBackAfterTheConfirmation_ShouldConsiderTheUpgradeFinished()
        {
            var parser = new UpgradeConsoleParser();

            parser.Feed("Do you want to continue? [Y/n] ");
            var step = parser.Feed("y\r\nSetting up pve-manager ...\r\nroot@pve-node-02:~# ");

            Assert.That(step.Outcome, Is.EqualTo(UpgradeConsoleOutcome.Succeeded));
        }

        void Feed_ShouldStripAnsiSequencesAndApplyCarriageReturns()
        {
            var parser = new UpgradeConsoleParser();

            var step = parser.Feed("\u001b[?1034h\u001b]0;root@pve: ~\u0007Reading package lists...\r\n\r0% [Working]\r42% [Connecting]\rFetched 112 MB in 4s\r\n");

            Assert.That(step.Lines, Is.EqualTo(new[] { "Reading package lists...", "Fetched 112 MB in 4s" }));
        }

        void Feed_WhenAnotherQuestionComes_ShouldStop(string output) =>
            Assert.That(new UpgradeConsoleParser().Feed(output).Outcome, Is.EqualTo(UpgradeConsoleOutcome.Question));
    }
}
