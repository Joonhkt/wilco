using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>New host commands: arguments checked as the script does, "host-facts" response, script.</summary>
[TestFixture]
public sealed class NodeSshRulesOnboardingTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ParseHostFacts_ShouldReadTheJsonOfTheApiPingsAndPbs", ParseHostFacts_ShouldReadTheJsonOfTheApiPingsAndPbs),
            ("Arguments_WhenAValueWouldBeRefusedByTheScript_ShouldSendNothing", Arguments_WhenAValueWouldBeRefusedByTheScript_ShouldSendNothing),
            ("NodeScript_ShouldControlTheNewHostCommandsAndKeepTheirRemovalsToWhatItSet", NodeScript_ShouldControlTheNewHostCommandsAndKeepTheirRemovalsToWhatItSet),
            ("Arguments_WhenValuesAreThoseTheScriptAccepts_ShouldJoinThem", Arguments_WhenValuesAreThoseTheScriptAccepts_ShouldJoinThem),
            ("OnboardingCommands_ShouldNeedVersionTwentyAndOnlyHostFactsShouldRead", OnboardingCommands_ShouldNeedVersionTwentyAndOnlyHostFactsShouldRead),
            ("NetPlanInput_ShouldWriteOneLinePerInterfaceWithCommasForSpaces", NetPlanInput_ShouldWriteOneLinePerInterfaceWithCommasForSpaces),
            ("NetPlanInput_WhenNoLineOrABadName_ShouldSendNothing", NetPlanInput_WhenNoLineOrABadName_ShouldSendNothing),
            ("""NetPlanInput_WhenAKeyOrValueWouldBeRefused_ShouldSendNothing ("post-up", "reboot")""", () => NetPlanInput_WhenAKeyOrValueWouldBeRefused_ShouldSendNothing("post-up", "reboot")),
            ("""NetPlanInput_WhenAKeyOrValueWouldBeRefused_ShouldSendNothing ("type", "bond;reboot")""", () => NetPlanInput_WhenAKeyOrValueWouldBeRefused_ShouldSendNothing("type", "bond;reboot")),
            ("""NetPlanInput_WhenAKeyOrValueWouldBeRefused_ShouldSendNothing ("cidr", "-x")""", () => NetPlanInput_WhenAKeyOrValueWouldBeRefused_ShouldSendNothing("cidr", "-x")),
            ("""NetPlanInput_WhenAKeyOrValueWouldBeRefused_ShouldSendNothing ("comments", "Ceph")""", () => NetPlanInput_WhenAKeyOrValueWouldBeRefused_ShouldSendNothing("comments", "Ceph")));

        void ParseHostFacts_ShouldReadTheJsonOfTheApiPingsAndPbs()
        {
            const string output = """
                                  clock=1792610653
                                  versions=[{"Package":"pve-manager","Version":"9.0.11"}]
                                  repositories={"standard-repos":[{"handle":"enterprise","status":1}]}
                                  time={"time":1792610653,"timezone":"UTC"}
                                  dns={"search":"demo.lan","dns1":"10.0.100.1"}
                                  network=
                                  subscription=active
                                  ntp=0
                                  ntp-servers=2.debian.pool.ntp.org,ntp1.demo.lan
                                  exporter=1
                                  ping=10.0.100.11:0.305
                                  ping=172.27.1.1:-
                                  tcp=fake-pbs:1
                                  """;

            var facts = NodeSshRules.ParseHostFacts(output)!;

            Assert.Multiple(() =>
            {
                Assert.That(facts.Clock, Is.EqualTo(1792610653));
                Assert.That(facts.Versions?.GetArrayLength(), Is.EqualTo(1));
                Assert.That(facts.Time?.GetProperty("timezone").GetString(), Is.EqualTo("UTC"));
                Assert.That(facts.Network, Is.Null, "illisible : rien d'affirmé");
                Assert.That(facts.Subscription, Is.EqualTo("active"));
                Assert.That(facts.Ntp, Is.False);
                Assert.That(facts.NtpServers, Is.EqualTo(new[] { "2.debian.pool.ntp.org", "ntp1.demo.lan" }));
                Assert.That(facts.Exporter, Is.True);
                Assert.That(facts.Pings["10.0.100.11"], Is.EqualTo(0.305));
                Assert.That(facts.Pings["172.27.1.1"], Is.Null, "pas de réponse");
                Assert.That(facts.Tcp["fake-pbs"], Is.True);
                Assert.That(NodeSshRules.ParseHostFacts("commande refusée : host-facts"), Is.Null);
                Assert.That(NodeSshRules.AnswerValues("created=jdupont\ncreated=svc\nexporter=installed", "created"), Is.EqualTo(new[] { "jdupont", "svc" }));
            });
        }

        void Arguments_WhenAValueWouldBeRefusedByTheScript_ShouldSendNothing()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.HostFactsArgument(["010.1.0.11"], []), Is.Null);
                Assert.That(NodeSshRules.HostFactsArgument(["10.0.100.11"], ["PBS;reboot"]), Is.Null);
                Assert.That(NodeSshRules.NtpArgument("Europe/Paris", []), Is.Null);
                Assert.That(NodeSshRules.NtpArgument("Europe/../etc", ["pool.ntp.org"]), Is.Null);
                Assert.That(NodeSshRules.NtpArgument(null, ["pool.ntp.org;reboot"]), Is.Null);
                Assert.That(NodeSshRules.ReposArgument(["Enterprise"]), Is.Null);
                Assert.That(NodeSshRules.DnsArgument("demo.lan", ["10.0.100.1", "10.0.100.2", "10.0.100.3", "10.0.100.4"]), Is.Null, "trois serveurs au plus");
                Assert.That(NodeSshRules.DnsArgument("demo.lan", ["fe80::1"]), Is.Null);
                Assert.That(NodeSshRules.NicNamesArgument([("eno1", "eno1")]), Is.Null, "une carte qui garde son nom");
                Assert.That(NodeSshRules.NicNamesArgument([("eno1", "eth0;reboot")]), Is.Null);
                Assert.That(NodeSshRules.NetApplyArgument(29), Is.Null);
                Assert.That(NodeSshRules.NetApplyArgument(901), Is.Null);
                Assert.That(NodeSshRules.AccountsArgument(["root"]), Is.Null);
                Assert.That(NodeSshRules.AccountsArgument(["Jean Dupont"]), Is.Null);
                Assert.That(NodeSshRules.AccountsArgument(NodeSshRules.AcceptedAccounts(["jdupont", "Jean.Dupont", "root", "svc_backup"])),
                    Is.EqualTo("jdupont,svc_backup"), "un nom refusé n'annule pas les autres comptes");
                Assert.That(NodeSshRules.TotpCodeArgument("12345"), Is.Null);
                Assert.That(NodeSshRules.TfaIdArgument("../x"), Is.Null);
                Assert.That(NodeSshRules.IsTotpUri("otpauth://totp/Wilco:root%40pam?secret=ABC&issuer=wilco"), Is.True);
                Assert.That(NodeSshRules.IsTotpUri("otpauth://totp/x?secret=A B"), Is.False);
            });
        }

        void NodeScript_ShouldControlTheNewHostCommandsAndKeepTheirRemovalsToWhatItSet()
        {
            var script = NodeSshRules.NodeScript();

            Assert.Multiple(() =>
            {
                Assert.That(script, Does.Contain("host-facts) pings=${arg%%/*}"));
                Assert.That(script, Does.Contain("[ \"$arg\" -ge 30 ] && [ \"$arg\" -le 900 ] || refuse"), "délai du retour arrière borné");
                Assert.That(script, Does.Contain("net_run wilco-net-revert timer --on-active="), "minuterie du retour");
                Assert.That(script.IndexOf("net_hold \"$arg\"", StringComparison.Ordinal),
                    Is.LessThan(script.IndexOf("--unit=wilco-net-apply", StringComparison.Ordinal)), "minuterie d'abord, puis l'application");
                Assert.That(script, Does.Contain("case \"$key\" in type|slaves|bond_mode"), "clés de l'API seulement");
                Assert.That(script, Does.Not.Contain("post-up"), "aucune commande dans le plan");
                Assert.That(script, Does.Contain("trap 'pvesh delete \"/nodes/$node/network\""), "plan refusé : interfaces.new retiré");
                Assert.That(script, Does.Contain("IFS= read -r uri"), "adresse du TOTP sur l'entrée standard");
                Assert.That(script, Does.Contain("grep -qx \"$name\" \"$conf/accounts\""), "seuls les comptes créés par le script sont retirés");
                Assert.That(script, Does.Contain("[ -e \"$conf/exporter\" ]"), "seul l'exporteur posé par le script est retiré");
                Assert.That(script, Does.Contain("grep -qx \"$arg\" \"$conf/tfa\""), "seul le TOTP posé par le script est retiré");
                Assert.That(script, Does.Not.Contain("@MINREVERT@").And.Not.Contain("@MAXREVERT@"));
            });
        }

        void Arguments_WhenValuesAreThoseTheScriptAccepts_ShouldJoinThem()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.HostFactsArgument(["10.0.100.11", "172.27.1.1"], ["fake-pbs", "10.0.100.50"]), Is.EqualTo("10.0.100.11,172.27.1.1/fake-pbs,10.0.100.50"));
                Assert.That(NodeSshRules.HostFactsArgument(["10.0.100.11"], []), Is.EqualTo("10.0.100.11"));
                Assert.That(NodeSshRules.HostFactsArgument([], []), Is.Empty);
                Assert.That(NodeSshRules.NtpArgument("Europe/Paris", ["ntp1.demo.lan", "10.0.100.1"]), Is.EqualTo("Europe/Paris,ntp1.demo.lan,10.0.100.1"));
                Assert.That(NodeSshRules.NtpArgument(null, ["pool.ntp.org"]), Is.EqualTo("_,pool.ntp.org"));
                Assert.That(NodeSshRules.ReposArgument(["enterprise", "ceph-squid-enterprise"]), Is.EqualTo("enterprise,ceph-squid-enterprise"));
                Assert.That(NodeSshRules.DnsArgument("demo.lan", ["10.0.100.1", "1.1.1.1"]), Is.EqualTo("demo.lan,10.0.100.1,1.1.1.1"));
                Assert.That(NodeSshRules.NicNamesArgument([("enp1s0f0", "eno1"), ("enp1s0f1", "eno2")]), Is.EqualTo("enp1s0f0:eno1,enp1s0f1:eno2"));
                Assert.That(NodeSshRules.NetApplyArgument(120), Is.EqualTo("120"));
                Assert.That(NodeSshRules.AccountsArgument(["jdupont", "svc_backup"]), Is.EqualTo("jdupont,svc_backup"));
                Assert.That(NodeSshRules.TotpCodeArgument("012345"), Is.EqualTo("012345"));
                Assert.That(NodeSshRules.TfaIdArgument("totp-0001c0c0"), Is.EqualTo("totp-0001c0c0"));
            });
        }

        void OnboardingCommands_ShouldNeedVersionTwentyAndOnlyHostFactsShouldRead()
        {
            NodeSshCommand[] commands =
            [
                NodeSshCommand.HostFacts, NodeSshCommand.Ntp, NodeSshCommand.Repos, NodeSshCommand.Dns, NodeSshCommand.NicNames, NodeSshCommand.NetApply,
                NodeSshCommand.NetKeep, NodeSshCommand.NetRevert, NodeSshCommand.IperfServer, NodeSshCommand.Iperf, NodeSshCommand.Accounts,
                NodeSshCommand.AccountsRemove, NodeSshCommand.Exporter, NodeSshCommand.ExporterRemove, NodeSshCommand.TfaRoot, NodeSshCommand.TfaRootRemove
            ];

            Assert.Multiple(() =>
            {
                Assert.That(commands.Where(c => c != NodeSshCommand.NetApply).Select(NodeSshRules.MinVersion), Is.All.EqualTo(20));
                Assert.That(commands.Where(c => !NodeSshRules.Modifies(c)), Is.EqualTo(new[] { NodeSshCommand.HostFacts }));
                Assert.That(commands.Select(c => NodeSshRules.Wire(c)).Distinct().Count(), Is.EqualTo(commands.Length), "un mot par commande");
                Assert.That(commands.Where(NodeSshRules.InputIsPublic), Is.EqualTo(new[] { NodeSshCommand.NetApply }), "jamais le TOTP vers la démo");
                Assert.That(NodeSshRules.InputIsPublic(NodeSshCommand.Join), Is.False, "jamais le mot de passe");
            });
        }

        void NetPlanInput_ShouldWriteOneLinePerInterfaceWithCommasForSpaces()
        {
            var input = NodeSshRules.NetPlanInput(
            [
                new NetPlanLine(true, "bond0", [new("type", "bond"), new("slaves", "eno1 eno2"), new("bond_mode", "802.3ad"), new("bond_xmit_hash_policy", "layer3+4")]),
                new NetPlanLine(false, "vmbr0", [new("type", "bridge"), new("bridge_ports", "bond0")])
            ]);

            Assert.That(input, Is.EqualTo("create bond0 type=bond slaves=eno1,eno2 bond_mode=802.3ad bond_xmit_hash_policy=layer3+4\nupdate vmbr0 type=bridge bridge_ports=bond0\n"));
        }

        void NetPlanInput_WhenNoLineOrABadName_ShouldSendNothing()
        {
            Assert.That(NodeSshRules.NetPlanInput([]), Is.Null);
            Assert.That(NodeSshRules.NetPlanInput([new NetPlanLine(true, "vmbr1;x", [new("type", "bridge")])]), Is.Null);
        }

        void NetPlanInput_WhenAKeyOrValueWouldBeRefused_ShouldSendNothing(string key, string value) =>
            Assert.That(NodeSshRules.NetPlanInput([new NetPlanLine(true, "vmbr1", [new("type", "bridge"), new(key, value)])]), Is.Null);
    }

    [Test]
    public void NetPlanKeys_ShouldBeThoseTheScriptAccepts()
    {
        var accepted = NodeSshRules.NodeScript().Split('\n').Single(l => l.Contains("in type|slaves|", StringComparison.Ordinal));

        Assert.That(accepted.Split("in ")[1].Split(')')[0].Split('|'), Is.EquivalentTo(NodeSshRules.NetPlanKeys));
    }

    [Test]
    public void NodeScript_ShouldPassShellSyntaxCheck()
    {
        if (!File.Exists("/bin/sh"))
            Assert.Ignore("pas de /bin/sh ici");
        var path = Path.Combine(Path.GetTempPath(), $"wilco-maint-{Guid.NewGuid():N}.sh");
        File.WriteAllText(path, NodeSshRules.NodeScript());
        try
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/bin/sh", ["-n", path]) { RedirectStandardError = true })!;
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            Assert.That(process.ExitCode, Is.Zero, error);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
