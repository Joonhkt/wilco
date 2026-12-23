using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Last errors" of a VM's log: the read command is fixed, chosen according to the system.</summary>
[TestFixture]
public sealed class GuestErrorsRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Command_WhenWindows_ShouldReadSystemAndApplicationErrors", Command_WhenWindows_ShouldReadSystemAndApplicationErrors),
            ("Command_ShouldFitTheCommandLimitAndTheWireFormat", Command_ShouldFitTheCommandLimitAndTheWireFormat),
            ("Command_WhenLinux_ShouldReadTheJournalErrors", Command_WhenLinux_ShouldReadTheJournalErrors),
            ("CommandFor_WhenSignedByPasskey_ShouldBeTheExactCommandTheApiRuns", () =>
            {
                Assert.That(GuestErrorsRules.CommandFor(global::Entities.Models.GuestType.Qemu, "win11", 9999), Is.EqualTo(GuestErrorsRules.Command(true, 500)));
                Assert.That(GuestErrorsRules.CommandFor(global::Entities.Models.GuestType.Lxc, "win11", 50), Is.EqualTo(GuestErrorsRules.Command(false, 50)), "conteneur : Linux");
                Assert.That(GuestErrorsRules.CommandFor(global::Entities.Models.GuestType.Qemu, "l26", 50), Is.EqualTo(GuestErrorsRules.Command(false, 50)));
                var plan = PasskeyPlan.ForGuestCommand(global::Entities.Models.GuestType.Qemu, 104, GuestErrorsRules.CommandFor(global::Entities.Models.GuestType.Qemu, "l26", 50));
                Assert.That(plan.Targets, Does.Contain(GuestCommandRules.FingerprintTargetPrefix + GuestCommandRules.Fingerprint(GuestErrorsRules.Command(false, 50))).And.Contain("qemu/104"),
                    "le connecteur exige l'empreinte de la commande exacte et la VM");
            }),
            ("Explain_WhenSelinuxDeniesOrNoJournalExists_ShouldSayTheRealReasonAndKeepRealErrors", () =>
            {
                Assert.That(GuestErrorsRules.Command(false, 50), Does.EndWith("esac").And.Contain(GuestErrorsRules.DeniedMarker).And.Contain(GuestErrorsRules.NoneMarker));
                Assert.That(GuestErrorsRules.Explain(GuestErrorsRules.DeniedMarker + "\n"), Does.Contain("setsebool -P virt_qemu_ga_run_unconfined on"));
                Assert.That(GuestErrorsRules.Explain("No journal files were opened due to insufficient permissions."), Does.Contain("SELinux"));
                Assert.That(GuestErrorsRules.Explain(GuestErrorsRules.NoneMarker), Does.Contain("/var/log/messages").And.Not.Contain("SELinux"));
                const string debian = "nov. 06 10:00:01 docker-demo1 sshd[812]: error: Permission denied (publickey)";
                Assert.That(GuestErrorsRules.Explain(debian), Is.EqualTo(debian), "une vraie ligne d'erreur reste telle quelle (Debian)");
            }),
            ("""Command_WhenLinesOutOfRange_ShouldClamp (0, "1")""", () => Command_WhenLinesOutOfRange_ShouldClamp(0, "1")),
            ("""Command_WhenLinesOutOfRange_ShouldClamp (-5, "1")""", () => Command_WhenLinesOutOfRange_ShouldClamp(-5, "1")),
            ("""Command_WhenLinesOutOfRange_ShouldClamp (9999, "500")""", () => Command_WhenLinesOutOfRange_ShouldClamp(9999, "500")));

        void Command_WhenWindows_ShouldReadSystemAndApplicationErrors()
        {
            var command = GuestErrorsRules.Command(true, 50);
            Assert.That(command, Does.StartWith("Get-WinEvent -FilterHashtable @{LogName='System','Application';Level=2} -MaxEvents 50"));
            Assert.That(command, Does.Not.Contain("Remove-").And.Not.Contain("Set-").And.Not.Contain("Stop-").And.Not.Contain("Restart-"));
        }

        void Command_ShouldFitTheCommandLimitAndTheWireFormat()
        {
            Assert.That(GuestCommandRules.Problem(GuestErrorsRules.Command(true, 500), GuestCommandRules.MaxCommandBytes), Is.Null);
            Assert.That(GuestCommandRules.Argument(global::Entities.Models.GuestType.Qemu, 101, 60, 65536, GuestErrorsRules.Command(true, 50)), Is.Not.Null);
        }

        void Command_WhenLinux_ShouldReadTheJournalErrors()
        {
            var command = GuestErrorsRules.Command(false, 50);
            Assert.That(command, Does.StartWith("N=50; "));
            Assert.That(command, Does.Contain("command -v journalctl").And.Contain("/usr/bin/journalctl").And.Contain("/bin/journalctl"));
            Assert.That(command, Does.Contain("-p err -n \"$N\" --no-pager").And.Contain("/var/log/messages"));
        }

        void Command_WhenLinesOutOfRange_ShouldClamp(int lines, string expected) =>
            Assert.That(GuestErrorsRules.Command(false, lines), Does.StartWith($"N={expected}; "));
    }
}
