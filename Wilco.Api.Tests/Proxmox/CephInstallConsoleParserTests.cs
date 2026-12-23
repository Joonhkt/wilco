using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>
///     Reading of the output of "pveceph install" (termproxy cmd=ceph_install): apt confirmation, end recognized, apt error, login
///     prompt opened by Proxmox for an API token.
/// </summary>
[TestFixture]
public sealed class CephInstallConsoleParserTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Feed_WhenAptAsksToContinue_ShouldAnswerYes", Feed_WhenAptAsksToContinue_ShouldAnswerYes),
            ("Feed_WhenProxmoxOpensALoginPrompt_ShouldStopWithoutAnswering", Feed_WhenProxmoxOpensALoginPrompt_ShouldStopWithoutAnswering),
            ("Feed_WhenPvecephSaysItInstalledCeph_ShouldSucceed", Feed_WhenPvecephSaysItInstalledCeph_ShouldSucceed),
            ("Feed_WhenAptFails_ShouldFailWithTheError", Feed_WhenAptFails_ShouldFailWithTheError),
            ("Feed_WhenAnUnexpectedQuestionComes_ShouldStop", Feed_WhenAnUnexpectedQuestionComes_ShouldStop));

        void Feed_WhenAptAsksToContinue_ShouldAnswerYes()
        {
            var parser = new CephInstallConsoleParser();

            var step = parser.Feed("update available package list\r\nstart installation\r\nDo you want to continue? [Y/n] ");

            Assert.Multiple(() =>
            {
                Assert.That(step.Answer, Is.EqualTo("y\n"));
                Assert.That(step.Outcome, Is.EqualTo(UpgradeConsoleOutcome.Running));
                Assert.That(step.Lines, Is.EqualTo(new[] { "update available package list", "start installation" }));
            });
        }

        void Feed_WhenProxmoxOpensALoginPrompt_ShouldStopWithoutAnswering()
        {
            var parser = new CephInstallConsoleParser();

            var step = parser.Feed("\r\npve-node-01 login: ");

            Assert.Multiple(() =>
            {
                Assert.That(step.Outcome, Is.EqualTo(UpgradeConsoleOutcome.Question));
                Assert.That(step.Answer, Is.Null);
                Assert.That(parser.LoginPrompt, Is.True);
            });
        }

        void Feed_WhenPvecephSaysItInstalledCeph_ShouldSucceed()
        {
            var parser = new CephInstallConsoleParser();
            parser.Feed("Setting up ceph-osd (19.2.3-pve1) ...\r\n");

            var step = parser.Feed("\r\ninstalled ceph squid successfully!\r\n\r\nreloading API to load new Ceph RADOS library...\r\n");

            Assert.Multiple(() =>
            {
                Assert.That(step.Outcome, Is.EqualTo(UpgradeConsoleOutcome.Succeeded));
                Assert.That(parser.Installed, Is.True);
            });
        }

        void Feed_WhenAptFails_ShouldFailWithTheError()
        {
            var parser = new CephInstallConsoleParser();

            var step = parser.Feed("E: Unable to locate package ceph-volume\r\napt failed during ceph installation (25600)\r\n");

            Assert.Multiple(() =>
            {
                Assert.That(step.Outcome, Is.EqualTo(UpgradeConsoleOutcome.Failed));
                Assert.That(step.Reason, Is.EqualTo("E: Unable to locate package ceph-volume"));
            });
        }

        void Feed_WhenAnUnexpectedQuestionComes_ShouldStop()
        {
            var parser = new CephInstallConsoleParser();

            var step = parser.Feed("Do you want to remove the old configuration? [y/N] ");

            Assert.Multiple(() =>
            {
                Assert.That(step.Outcome, Is.EqualTo(UpgradeConsoleOutcome.Question));
                Assert.That(parser.LoginPrompt, Is.False);
            });
        }
    }
}
