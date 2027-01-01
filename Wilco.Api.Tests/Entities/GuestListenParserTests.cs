using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Output of "listen" (SSH key script): ss, netstat, tasklist, JSON from qm guest exec, agent failures.</summary>
[TestFixture]
public sealed class GuestListenParserTests
{
    // Typical output (Windows Server 2025 in French: "État" badly encoded, as the agent returns it).
    private const string WindowsNetstat =
        """
        {
           "exitcode" : 0,
           "exited" : 1,
           "out-data" : "\r\nConnexions actives\r\n\r\n  Proto  Adresse locale         Adresse distante       �tat\r\n  TCP    0.0.0.0:135            0.0.0.0:0              LISTENING       604\r\n  TCP    0.0.0.0:445            0.0.0.0:0              LISTENING       4\r\n  TCP    0.0.0.0:3389           0.0.0.0:0              LISTENING       1168\r\n  TCP    172.21.9.216:139        0.0.0.0:0              LISTENING       4\r\n  TCP    172.21.9.216:49687      203.0.113.185:443      ESTABLISHED     3280\r\n",
           "out-truncated" : 0
        }
        """;

    private const string WindowsTasklist =
        """
        {
           "exitcode" : 0,
           "exited" : 1,
           "out-data" : "\"System\",\"4\",\"Services\",\"0\",\"156 Ko\"\r\n\"svchost.exe\",\"604\",\"Services\",\"0\",\"12 345 Ko\"\r\n\"svchost.exe\",\"1168\",\"Services\",\"0\",\"9 870 Ko\"\r\n"
        }
        """;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Parse_WhenSeveralGuests_ShouldReadEachWithItsFailure", Parse_WhenSeveralGuests_ShouldReadEachWithItsFailure),
            ("Parse_WhenWindowsSoftwareOutput_ShouldReadItWithoutChangingTheServices", Parse_WhenWindowsSoftwareOutput_ShouldReadItWithoutChangingTheServices),
            ("Parse_WhenLinuxVersion21_ShouldReadSoftwareFromTheSameOutput", Parse_WhenLinuxVersion21_ShouldReadSoftwareFromTheSameOutput),
            ("Parse_WhenContainerRunsDocker_ShouldReadItsContainersAndProjectsLikeAVm", Parse_WhenContainerRunsDocker_ShouldReadItsContainersAndProjectsLikeAVm),
            ("ParseUnix_WhenNetstat_ShouldReadPortsAndPrograms", ParseUnix_WhenNetstat_ShouldReadPortsAndPrograms),
            ("Parse_WhenWindows_ShouldReadListeningPortsWithProcessNames", Parse_WhenWindows_ShouldReadListeningPortsWithProcessNames),
            ("ParseUnix_WhenSs_ShouldReadPortsAndProgramsAndSkipLoopback", ParseUnix_WhenSs_ShouldReadPortsAndProgramsAndSkipLoopback),
            ("ParseUnix_WhenAPortListensOnSeveralAddresses_ShouldKeepTheMostOpenOne", ParseUnix_WhenAPortListensOnSeveralAddresses_ShouldKeepTheMostOpenOne),
            ("Parse_WhenTheAgentAnswersTooLateForPowerShell_ShouldKeepTheServicesAndSayTheSoftwareTimedOut", Parse_WhenTheAgentAnswersTooLateForPowerShell_ShouldKeepTheServicesAndSayTheSoftwareTimedOut),
            ("Parse_WhenNetstatFailedButTheNextOnesAnswered_ShouldNotTakeTasklistForNetstat", Parse_WhenNetstatFailedButTheNextOnesAnswered_ShouldNotTakeTasklistForNetstat),
            ("Parse_WhenACommandExitsWithAnErrorAfterItsJson_ShouldCountItOnce", Parse_WhenACommandExitsWithAnErrorAfterItsJson_ShouldCountItOnce),
            ("Parse_WhenTheAgentReturnsANumberTooLarge_ShouldOnlyLoseThatCommand", Parse_WhenTheAgentReturnsANumberTooLarge_ShouldOnlyLoseThatCommand),
            ("Parse_WhenEmptyOrCut_ShouldReadNothing (null)", () => Parse_WhenEmptyOrCut_ShouldReadNothing(null)),
            ("""Parse_WhenEmptyOrCut_ShouldReadNothing ("")""", () => Parse_WhenEmptyOrCut_ShouldReadNothing("")),
            ("""Parse_WhenEmptyOrCut_ShouldReadNothing ("guest=211\ntype=linux\n")""", () => Parse_WhenEmptyOrCut_ShouldReadNothing("guest=211\ntype=linux\n")));

        void Parse_WhenSeveralGuests_ShouldReadEachWithItsFailure()
        {
            var reads = GuestListenParser.Parse(
                """
                guest=211
                type=linux
                Agent error: Command guest-exec has been disabled: the command is not allowed
                exit=255
                guest-end=211
                guest=212
                type=linux
                QEMU guest agent is not running
                exit=255
                guest-end=212
                guest=300
                type=lxc
                LISTEN 0      128          0.0.0.0:22        0.0.0.0:*    users:(("sshd",pid=80,fd=3))
                guest-end=300
                guest=301
                type=absent
                guest-end=301
                guest=302
                type=lxc
                exit=1
                guest-end=302
                guest=303
                type=linux
                {
                   "exitcode" : 0,
                   "exited" : 1,
                   "out-data" : "LISTEN 0 511 0.0.0.0:443 0.0.0.0:* users:((\"nginx\",pid=1,fd=6))\n"
                }
                guest-end=303
                """);

            Assert.That(reads.Select(r => (r.VmId, r.Failure, r.Listeners.Count)), Is.EqualTo(new[]
            {
                (211, GuestListenFailure.ExecBlocked, 0), (212, GuestListenFailure.NoAgent, 0), (300, GuestListenFailure.None, 1),
                (301, GuestListenFailure.Absent, 0), (302, GuestListenFailure.Unreadable, 0), (303, GuestListenFailure.None, 1)
            }));
        }

        void Parse_WhenWindowsSoftwareOutput_ShouldReadItWithoutChangingTheServices()
        {
            const string software =
                """
                {
                   "exitcode" : 0,
                   "exited" : 1,
                   "out-data" : "os=windows|10.0.20348|Microsoft Windows Server 2022 Standard\nsvc=W3SVC\nver=iis 10.0\npkgs=windows\n"
                }
                """;
            const string unfinished =
                """
                {
                   "exited" : 0
                }
                """;

            var read = GuestListenParser.Parse($"guest=216\ntype=windows\n{WindowsNetstat}\n{WindowsTasklist}\n{software}\nguest-end=216").Single();
            var slow = GuestListenParser.Parse($"guest=216\ntype=windows\n{WindowsNetstat}\n{WindowsTasklist}\n{unfinished}\nguest-end=216").Single();
            var old = GuestListenParser.Parse($"guest=216\ntype=windows\n{WindowsNetstat}\n{WindowsTasklist}\nguest-end=216").Single();

            Assert.Multiple(() =>
            {
                Assert.That(read.Software?.Versions.Single().Text, Is.EqualTo("10.0"));
                Assert.That(read.Listeners, Has.Count.EqualTo(4));
                Assert.That((slow.Failure, slow.Listeners.Count, slow.Software, slow.SoftwareTimedOut), Is.EqualTo((GuestListenFailure.None, 4, (GuestSoftwareRead?)null, true)),
                    "PowerShell trop lent : la VM garde ses services");
                Assert.That((old.Software, old.SoftwareTimedOut), Is.EqualTo(((GuestSoftwareRead?)null, false)), "script trop ancien");
            });
        }

        void Parse_WhenLinuxVersion21_ShouldReadSoftwareFromTheSameOutput()
        {
            var read = GuestListenParser.Parse(
                """
                guest=212
                type=linux
                {
                   "exitcode" : 0,
                   "exited" : 1,
                   "out-data" : "LISTEN 0 511 0.0.0.0:80 0.0.0.0:* users:((\"nginx\",pid=812,fd=8))\nos=debian|12|Debian GNU/Linux 12 (bookworm)\nver=nginx nginx version: nginx/1.22.1\n"
                }
                guest-end=212
                """).Single();

            Assert.Multiple(() =>
            {
                Assert.That(read.Listeners.Single().Port, Is.EqualTo(80));
                Assert.That(read.Software?.Os?.Id, Is.EqualTo("debian"));
            });
        }

        void Parse_WhenContainerRunsDocker_ShouldReadItsContainersAndProjectsLikeAVm()
        {
            var reads = GuestListenParser.Parse("""
                guest=204
                type=lxc
                LISTEN 0      4096         0.0.0.0:8080      0.0.0.0:*    users:(("docker-proxy",pid=80,fd=4))
                docker=guacamole|guacamole/guacamole:1.5.5|0.0.0.0:8080->8080/tcp|guacamole|guacamole|
                docker=guacd|guacamole/guacd:1.5.5|4822/tcp|guacamole|guacd|
                guest-end=204
                """);

            Assert.Multiple(() =>
            {
                Assert.That(reads.Single().Failure, Is.EqualTo(GuestListenFailure.None));
                Assert.That(reads.Single().Probe!.Containers, Has.Count.EqualTo(2));
                Assert.That(reads.Single().Probe!.Containers.Select(c => c.Project).Distinct(), Is.EqualTo(new[] { "guacamole" }));
            });
        }

        void ParseUnix_WhenNetstat_ShouldReadPortsAndPrograms()
        {
            var listeners = GuestListenParser.ParseUnix(
                """
                Active Internet connections (only servers)
                Proto Recv-Q Send-Q Local Address           Foreign Address         State       PID/Program name
                tcp        0      0 0.0.0.0:22              0.0.0.0:*               LISTEN      812/sshd
                tcp6       0      0 :::80                   :::*                    LISTEN      1204/nginx: master
                tcp        0      0 0.0.0.0:3306            0.0.0.0:*               LISTEN      -
                """);

            Assert.That(listeners, Is.EqualTo(new[]
            {
                new GuestListener(22, "0.0.0.0", "sshd"), new GuestListener(80, "::", "nginx"), new GuestListener(3306, "0.0.0.0", null)
            }));
        }

        void Parse_WhenWindows_ShouldReadListeningPortsWithProcessNames()
        {
            var reads = GuestListenParser.Parse($"guest=216\ntype=windows\n{WindowsNetstat}\n{WindowsTasklist}\nguest-end=216");

            Assert.Multiple(() =>
            {
                Assert.That(reads.Single().Failure, Is.EqualTo(GuestListenFailure.None));
                Assert.That(reads.Single().Listeners, Is.EqualTo(new[]
                {
                    new GuestListener(135, "0.0.0.0", "svchost"), new GuestListener(139, "172.21.9.216", "System"),
                    new GuestListener(445, "0.0.0.0", "System"), new GuestListener(3389, "0.0.0.0", "svchost")
                }));
            });
        }

        void ParseUnix_WhenSs_ShouldReadPortsAndProgramsAndSkipLoopback()
        {
            var listeners = GuestListenParser.ParseUnix(
                """
                LISTEN 0      4096   127.0.0.53%lo:53        0.0.0.0:*    users:(("systemd-resolve",pid=512,fd=14))
                LISTEN 0      128          0.0.0.0:22        0.0.0.0:*    users:(("sshd",pid=801,fd=3))
                LISTEN 0      128             [::]:22           [::]:*    users:(("sshd",pid=801,fd=4))
                LISTEN 0      511                *:8080              *:*    users:(("java",pid=1502,fd=6))
                LISTEN 0      244        127.0.0.1:5432      0.0.0.0:*    users:(("postgres",pid=990,fd=5))
                LISTEN 0      244            [::1]:5432         [::]:*    users:(("postgres",pid=990,fd=6))
                """);

            Assert.That(listeners, Is.EqualTo(new[] { new GuestListener(22, "0.0.0.0", "sshd"), new GuestListener(8080, "*", "java") }));
        }

        void ParseUnix_WhenAPortListensOnSeveralAddresses_ShouldKeepTheMostOpenOne()
        {
            var listeners = GuestListenParser.ParseUnix(
                """
                LISTEN 0      511       172.21.9.21:443      0.0.0.0:*    users:(("nginx",pid=700,fd=6))
                LISTEN 0      511      203.0.113.7:443      0.0.0.0:*    users:(("nginx",pid=700,fd=7))
                LISTEN 0      244       172.21.9.21:5432     0.0.0.0:*    users:(("postgres",pid=990,fd=5))
                LISTEN 0      244             [::]:5432        [::]:*
                """);

            Assert.That(listeners, Is.EqualTo(new[] { new GuestListener(443, "203.0.113.7", "nginx"), new GuestListener(5432, "::", "postgres") }),
                "adresse publique, puis toutes les interfaces, programme gardé");
        }

        void Parse_WhenTheAgentAnswersTooLateForPowerShell_ShouldKeepTheServicesAndSayTheSoftwareTimedOut()
        {
            // Lab, vm-win1 (VM 216, memory full): "qm guest exec" returns the host error as text, without a JSON object, then "exit=255".
            const string failed = "VM 216 qga command 'guest-exec-status' failed - got timeout\nexit=255";

            var read = GuestListenParser.Parse($"guest=216\ntype=windows\n{WindowsNetstat}\n{WindowsTasklist}\n{failed}\nguest-end=216").Single();

            Assert.Multiple(() =>
            {
                Assert.That((read.Failure, read.Listeners.Count, read.Software, read.SoftwareTimedOut), Is.EqualTo((GuestListenFailure.None, 4, (GuestSoftwareRead?)null, true)));
            });
        }

        void Parse_WhenNetstatFailedButTheNextOnesAnswered_ShouldNotTakeTasklistForNetstat()
        {
            const string failed = "QEMU guest agent is not running\nexit=255";
            const string powershell = "{\n   \"exitcode\" : 0,\n   \"exited\" : 1,\n   \"out-data\" : \"os=windows|10.0.26100|Windows Server 2025\\npkgs=windows\\n\"\n}";

            var read = GuestListenParser.Parse($"guest=216\ntype=windows\n{failed}\n{WindowsTasklist}\n{powershell}\nguest-end=216").Single();

            Assert.That((read.Failure, read.Listeners), Is.EqualTo((GuestListenFailure.NoAgent, Array.Empty<GuestListener>())), "netstat manque : la VM est dite sans agent, rien n'est mélangé");
        }

        void Parse_WhenACommandExitsWithAnErrorAfterItsJson_ShouldCountItOnce()
        {
            const string powershell = "{\n   \"exitcode\" : 1,\n   \"exited\" : 1,\n   \"out-data\" : \"os=windows|10.0.26100|Windows Server 2025\\npkgs=windows\\n\"\n}\nexit=1";

            var read = GuestListenParser.Parse($"guest=216\ntype=windows\n{WindowsNetstat}\n{WindowsTasklist}\n{powershell}\nguest-end=216").Single();

            Assert.That((read.Failure, read.Listeners.Count, read.Software is not null), Is.EqualTo((GuestListenFailure.None, 4, true)));
        }

        // <summary>The agent belongs to the VM: a number that is no integer must not stop the reading of the other VMs.</summary>
        void Parse_WhenTheAgentReturnsANumberTooLarge_ShouldOnlyLoseThatCommand()
        {
            const string large = "{\n   \"exitcode\" : 99999999999,\n   \"exited\" : 1\n}";
            const string fraction = "{\n   \"exitcode\" : 0,\n   \"exited\" : 1.5\n}";

            var reads = GuestListenParser.Parse($"guest=215\ntype=windows\n{large}\n{fraction}\nguest-end=215\nguest=216\ntype=windows\n{WindowsNetstat}\n{WindowsTasklist}\nguest-end=216");

            Assert.That(reads.Single(r => r.VmId == 216).Listeners, Is.Not.Empty, "l'autre VM reste lue");
        }

        void Parse_WhenEmptyOrCut_ShouldReadNothing(string? output) =>
            Assert.That(GuestListenParser.Parse(output), Is.Empty);
    }
}
