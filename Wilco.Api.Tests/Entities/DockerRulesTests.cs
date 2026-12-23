using System.Text;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Renci.SshNet;

namespace Wilco.Api.Tests.Entities;

/// <summary>Docker rules: actions depending on state, search, validation of connections and files, ed25519 key in OpenSSH format.</summary>
[TestFixture]
public sealed class DockerRulesTests
{
    private static DockerStackDto Stack(DockerStackState state, int running, int total, bool editable = true) => new()
    {
        Name = "web", Directory = editable ? "/opt/stacks/web" : "", ComposeFile = editable ? "compose.yaml" : "", Running = running, Total = total, State = state
    };

    private static DockerContainerDto Container(string state, string? service = "nginx") => new()
    {
        Id = "abc", Name = "web-nginx-1", Image = "nginx:alpine", State = state, Stack = service is null ? null : "web", Service = service,
        Ports = [new DockerPortDto { HostPort = 8080, ContainerPort = 80 }]
    };

    [TestCase(DockerAction.Stop, DockerTargetKind.Stack, "web", "running", ExpectedResult = true)]
    [TestCase(DockerAction.Kill, DockerTargetKind.Container, "web-nginx-1", "running", ExpectedResult = true)]
    [TestCase(DockerAction.Stop, DockerTargetKind.Stack, "web", "exited", ExpectedResult = false)]
    [TestCase(DockerAction.Stop, DockerTargetKind.Stack, "outils", "running", ExpectedResult = false, Description = "une autre pile en marche n'attend pas")]
    [TestCase(DockerAction.Stop, DockerTargetKind.Container, "web-php-1", "running", ExpectedResult = false)]
    [TestCase(DockerAction.Restart, DockerTargetKind.Stack, "web", "running", ExpectedResult = false, Description = "seul un arrêt attend")]
    [TestCase(DockerAction.Remove, DockerTargetKind.Stack, "web", "running", ExpectedResult = false)]
    public bool StillRunning_WhenTheTargetWasStopped_ShouldTellIfDockerStillShowsItRunning(DockerAction action, DockerTargetKind kind, string name, string state) =>
        DockerRules.StillRunning([Container(state)], kind, name, action);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Validator_ShouldRefuseUnsafeUsersFoldersAndNames", Validator_ShouldRefuseUnsafeUsersFoldersAndNames),
            ("IsAllowed_WhenTheStackHasSeveralComposeFiles_ShouldStartAndUpdateIt", IsAllowed_WhenTheStackHasSeveralComposeFiles_ShouldStartAndUpdateIt),
            ("IsKnownAddress_WhenNotAnIpOfThisVmAlone_ShouldRefuse", IsKnownAddress_WhenNotAnIpOfThisVmAlone_ShouldRefuse),
            ("KeyFormat_ShouldGiveAnOpenSshKeyThatSshNetReads", KeyFormat_ShouldGiveAnOpenSshKeyThatSshNetReads),
            ("StackState_WhenEveryContainerIsPaused_ShouldBePausedNeitherStoppedNorStartable", StackState_WhenEveryContainerIsPaused_ShouldBePausedNeitherStoppedNorStartable),
            ("StatusLabel_ShouldTranslateDockerStatusShortly", StatusLabel_ShouldTranslateDockerStatusShortly),
            ("IsFetchableAddress_WhenLocalToTheWilco_ShouldRefuse", IsFetchableAddress_WhenLocalToTheWilco_ShouldRefuse),
            ("IsPrivateAddress_WhenRfc1918OrUla_ShouldBeTrue", IsPrivateAddress_WhenRfc1918OrUla_ShouldBeTrue),
            ("IsAllowedPrivate_ShouldFollowTheListOfHostsAndNetworks", IsAllowedPrivate_ShouldFollowTheListOfHostsAndNetworks),
            ("IsAllowed_Stack_ShouldFollowItsState", IsAllowed_Stack_ShouldFollowItsState),
            ("IsAllowed_Container_ShouldUpdateOnlyAServiceOfAKnownStack", IsAllowed_Container_ShouldUpdateOnlyAServiceOfAKnownStack),
            ("Matches_ShouldSearchNameImageStackPortAndHost", Matches_ShouldSearchNameImageStackPortAndHost),
            ("ConfirmMessage_ShouldSayWhatHappensInOneSentence", ConfirmMessage_ShouldSayWhatHappensInOneSentence),
            ("IsAllowed_WhenContainerIsPaused_ShouldOfferStopNotStart", IsAllowed_WhenContainerIsPaused_ShouldOfferStopNotStart),
            ("HostKey_WhenTrailingNewline_ShouldRefuseIt", HostKey_WhenTrailingNewline_ShouldRefuseIt),
            ("JobTitle_ShouldNameActionTargetAndVm", JobTitle_ShouldNameActionTargetAndVm),
            ("""Validator_Address ("172.21.9.220", null)""", () => Validator_Address("172.21.9.220", null)),
            ("""Validator_Address ("docker-demo1.example.com", null)""", () => Validator_Address("docker-demo1.example.com", null)),
            ("""Validator_Address ("fe80::1", null)""", () => Validator_Address("fe80::1", null)),
            ("""Validator_Address ("", "adresse")""", () => Validator_Address("", "adresse")),
            ("""Validator_Address ("10.0.0.1; rm -rf /", "adresse")""", () => Validator_Address("10.0.0.1; rm -rf /", "adresse")),
            ("""AllowListError_ShouldNameTheFirstUnreadableEntry ("", null)""", () => AllowListError_ShouldNameTheFirstUnreadableEntry("", null)),
            ("""AllowListError_ShouldNameTheFirstUnreadableEntry ("forgejo.example.com, 10.20.0.0/16 fd00::/8 192.168.1.5", null)""", () => AllowListError_ShouldNameTheFirstUnreadableEntry("forgejo.example.com, 10.20.0.0/16 fd00::/8 192.168.1.5", null)),
            ("""AllowListError_ShouldNameTheFirstUnreadableEntry ("forge.interne, forge!interne", "forge!interne")""", () => AllowListError_ShouldNameTheFirstUnreadableEntry("forge.interne, forge!interne", "forge!interne")),
            ("""AllowListError_ShouldNameTheFirstUnreadableEntry ("https://forge.interne", "https://forge.interne")""", () => AllowListError_ShouldNameTheFirstUnreadableEntry("https://forge.interne", "https://forge.interne")),
            ("""AllowListError_ShouldNameTheFirstUnreadableEntry ("10.20.0.0/40", "10.20.0.0/40")""", () => AllowListError_ShouldNameTheFirstUnreadableEntry("10.20.0.0/40", "10.20.0.0/40")),
            ("""IsTransportFailure_WhenExitAndError_ShouldTellLinkFailures (-1, "injoignable", true)""", () => IsTransportFailure_WhenExitAndError_ShouldTellLinkFailures(-1, "injoignable", true)),
            ("""IsTransportFailure_WhenExitAndError_ShouldTellLinkFailures (255, "ssh", true)""", () => IsTransportFailure_WhenExitAndError_ShouldTellLinkFailures(255, "ssh", true)),
            ("""IsTransportFailure_WhenExitAndError_ShouldTellLinkFailures (1, "code 1", false)""", () => IsTransportFailure_WhenExitAndError_ShouldTellLinkFailures(1, "code 1", false)),
            ("IsTransportFailure_WhenExitAndError_ShouldTellLinkFailures (-1, null, false)", () => IsTransportFailure_WhenExitAndError_ShouldTellLinkFailures(-1, null, false)),
            ("IsTransportFailure_WhenExitAndError_ShouldTellLinkFailures (0, null, false)", () => IsTransportFailure_WhenExitAndError_ShouldTellLinkFailures(0, null, false)));

        void Validator_ShouldRefuseUnsafeUsersFoldersAndNames()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DockerValidator.Host(new DockerHostRequest { Address = "172.21.9.220", Port = 22, User = "wilco", StacksDir = "/opt/stacks" }), Is.Null);
                Assert.That(DockerValidator.User("Root"), Is.Not.Null);
                Assert.That(DockerValidator.User("wilco$"), Is.Not.Null);
                Assert.That(DockerValidator.Directory("opt/stacks"), Is.Not.Null, "relatif");
                Assert.That(DockerValidator.Directory("/opt/../etc"), Is.Not.Null);
                Assert.That(DockerValidator.Directory("/opt/stacks dir"), Is.Not.Null);
                Assert.That(DockerValidator.Port(0), Is.Not.Null);
                Assert.That(DockerValidator.Stack("Web"), Is.Not.Null, "Compose met les noms en minuscules");
                Assert.That(DockerValidator.Container("web-nginx-1"), Is.Null);
                Assert.That(DockerValidator.Container("-x"), Is.Not.Null);
                Assert.That(DockerValidator.Files(new DockerStackFilesRequest { Compose = " " }, 256), Is.EqualTo(Messages.Validation_DockerComposeEmpty));
                Assert.That(DockerValidator.Files(new DockerStackFilesRequest { Compose = "services: {}", Env = new string('x', 16 * 1024 + 1) }, 16),
                    Does.Contain("16 Ko"), "taille du paramètre");
                Assert.That(DockerValidator.Files(new DockerStackFilesRequest { Compose = "services: {}", Env = new string('x', 16 * 1024) }, 16), Is.Null);
                Assert.That(DockerValidator.HostKey("SHA256:" + new string('A', 43)), Is.Null);
                Assert.That(DockerValidator.HostKey("SHA256:x; reboot"), Is.Not.Null);
            });
        }

        void IsAllowed_WhenTheStackHasSeveralComposeFiles_ShouldStartAndUpdateIt()
        {
            // "-f compose.yaml -f compose.prod.yaml": not editable (several files), but startable through its project.
            var stack = new DockerStackDto
            {
                Name = "app", Directory = "/srv/app", ConfigFiles = ["/srv/app/compose.yaml", "/srv/app/compose.prod.yaml"], Running = 0, Total = 2,
                State = DockerStackState.Stopped
            };
            Assert.Multiple(() =>
            {
                Assert.That(stack.Editable, Is.False);
                Assert.That(DockerRules.IsAllowed(stack, DockerAction.Start), Is.True, "démarrer");
                Assert.That(DockerRules.IsAllowed(stack, DockerAction.Update), Is.True, "mettre à jour");
                Assert.That(DockerRules.Refusal(stack, DockerAction.Start), Is.Null);
                Assert.That(DockerRules.IsAllowed(Container("exited"), DockerAction.Update, stack), Is.True, "service de la pile");
                Assert.That(DockerCommands.StackAction(stack, DockerAction.Start).Script,
                    Is.EqualTo("cd '/srv/app' && docker compose --ansi never -p 'app' -f '/srv/app/compose.yaml' -f '/srv/app/compose.prod.yaml' up -d"));
            });
        }

        // <summary>
        // The SSH address was not tied to the VM; a test VM "connected" to the IP of a production host (same key
        // everywhere) bypassed scope and arming. Only an IP of the VM, and of that VM alone, passes.
        // </summary>
        void IsKnownAddress_WhenNotAnIpOfThisVmAlone_ShouldRefuse()
        {
            string[] mine = ["172.21.9.221/24", "172.17.0.1", "fe80::1%2", "2001:db8::0:5"];
            string[] others = ["10.0.101.5", "172.17.0.1"];

            Assert.Multiple(() =>
            {
                Assert.That(DockerRules.IsKnownAddress("172.21.9.221", mine, others), Is.True);
                Assert.That(DockerRules.IsKnownAddress(" 2001:db8::5 ", mine, others), Is.True, "IPv6 sous une autre écriture");
                Assert.That(DockerRules.IsKnownAddress("10.0.101.5", mine, others), Is.False, "IP d'une autre VM");
                Assert.That(DockerRules.IsKnownAddress("172.17.0.1", mine, others), Is.False, "pont docker0 commun à plusieurs VM");
                Assert.That(DockerRules.IsKnownAddress("prod-docker1.local", mine, others), Is.False, "nom d'hôte");
                Assert.That(DockerRules.IsKnownAddress("172.21.2525", ["172.21.9.221"]), Is.False, "écriture abrégée");
                Assert.That(DockerRules.IsKnownAddress("127.0.0.1", ["127.0.0.1", "172.21.9.221"]), Is.False, "bouclage : wilco lui-même");
                Assert.That(DockerRules.IsKnownAddress("::1", ["::1"]), Is.False, "bouclage IPv6");
                Assert.That(DockerRules.IsKnownAddress("169.254.10.1", ["169.254.10.1"]), Is.False, "lien local");
                Assert.That(DockerRules.IsKnownAddress("fe80::1", ["fe80::1%2"]), Is.False, "lien local IPv6");
                Assert.That(DockerRules.IsKnownAddress("0.0.0.0", ["0.0.0.0"]), Is.False, "adresse nulle");
                Assert.That(DockerRules.KnownAddresses(mine, others), Is.EqualTo(new[] { "172.21.9.221", "fe80::1", "2001:db8::5" }), "celles à proposer, IPv4 d'abord");
                Assert.That(DockerRules.IsBridgeInterface("docker0") && DockerRules.IsBridgeInterface("br-4f2a") && !DockerRules.IsBridgeInterface("eth0"), Is.True);
            });
        }

        void KeyFormat_ShouldGiveAnOpenSshKeyThatSshNetReads()
        {
            var key = new Org.BouncyCastle.Crypto.Parameters.Ed25519PrivateKeyParameters(new Org.BouncyCastle.Security.SecureRandom());
            var (seed, publicKey) = (key.GetEncoded(), key.GeneratePublicKey().GetEncoded());

            var pem = DockerKeyFormat.PrivateKeyPem(seed, publicKey, 0x01020304);
            using var file = new PrivateKeyFile(new MemoryStream(Encoding.ASCII.GetBytes(pem)));

            Assert.Multiple(() =>
            {
                Assert.That(pem, Does.StartWith("-----BEGIN OPENSSH PRIVATE KEY-----\n").And.EndWith("-----END OPENSSH PRIVATE KEY-----\n"));
                Assert.That(pem.Split('\n').Max(l => l.Length), Is.LessThanOrEqualTo(70));
                Assert.That(file.Key.ToString(), Is.EqualTo("ssh-ed25519"));
                Assert.That(DockerKeyFormat.PublicKeyLine(publicKey), Does.StartWith("ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAI").And.EndWith(" wilco-docker"));
                Assert.That(CloudInitRules.ParseKey(DockerKeyFormat.PublicKeyLine(publicKey))?.Fingerprint, Is.EqualTo(DockerKeyFormat.Fingerprint(publicKey)));
            });
        }

        void StackState_WhenEveryContainerIsPaused_ShouldBePausedNeitherStoppedNorStartable()
        {
            var paused = Stack(DockerStackState.Paused, 0, 2);

            Assert.Multiple(() =>
            {
                Assert.That(DockerOutput.StackState(0, 2, paused: 2), Is.EqualTo(DockerStackState.Paused), "toute en pause, pas « arrêtée »");
                Assert.That(DockerOutput.StackState(0, 2, paused: 1), Is.EqualTo(DockerStackState.Partial), "une en pause, une arrêtée");
                Assert.That(DockerOutput.StackState(0, 2), Is.EqualTo(DockerStackState.Stopped));
                Assert.That(DockerRules.IsAllowed(paused, DockerAction.Start), Is.False, "docker start refuse un conteneur en pause");
                Assert.That(DockerRules.IsAllowed(paused, DockerAction.Stop), Is.True);
                Assert.That(DockerRules.StateLabel(DockerStackState.Paused), Is.EqualTo("en pause"));
                Assert.That(DockerRules.StackTone(DockerStackState.Paused), Is.EqualTo("warning"));
            });
        }

        void StatusLabel_ShouldTranslateDockerStatusShortly()
        {
            var fautes = new List<string>();
            foreach (var (status, expected) in StatusLabel_ShouldTranslateDockerStatusShortlyCases)
            {
                try { Check(status, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({status}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string status, string expected)
            {
                Assert.That(DockerRules.StatusLabel(status), Is.EqualTo(expected));
            }
        }

        void IsFetchableAddress_WhenLocalToTheWilco_ShouldRefuse()
        {
            var fautes = new List<string>();
            foreach (var (address, fetchable) in IsFetchableAddress_WhenLocalToTheWilco_ShouldRefuseCases)
            {
                try { Check(address, fetchable); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({address}, {fetchable}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string address, bool fetchable)
            {
                Assert.That(DockerRules.IsFetchableAddress(System.Net.IPAddress.Parse(address)), Is.EqualTo(fetchable));
            }
        }

        void IsPrivateAddress_WhenRfc1918OrUla_ShouldBeTrue()
        {
            var fautes = new List<string>();
            foreach (var (address, expected) in IsPrivateAddress_WhenRfc1918OrUla_ShouldBeTrueCases)
            {
                try { Check(address, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({address}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string address, bool expected)
            {
                Assert.That(DockerRules.IsPrivateAddress(System.Net.IPAddress.Parse(address)), Is.EqualTo(expected));
            }
        }

        void IsAllowedPrivate_ShouldFollowTheListOfHostsAndNetworks()
        {
            var fautes = new List<string>();
            foreach (var (host, address, list, expected) in IsAllowedPrivate_ShouldFollowTheListOfHostsAndNetworksCases)
            {
                try { Check(host, address, list, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({host}, {address}, {list}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string host, string address, string list, bool expected)
            {
                Assert.That(DockerRules.IsAllowedPrivate(host, System.Net.IPAddress.Parse(address), list), Is.EqualTo(expected));
            }
        }

        void IsAllowed_Stack_ShouldFollowItsState()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DockerRules.IsAllowed(Stack(DockerStackState.Running, 2, 2), DockerAction.Start), Is.False, "déjà en marche");
                Assert.That(DockerRules.IsAllowed(Stack(DockerStackState.Partial, 1, 2), DockerAction.Start), Is.True);
                Assert.That(DockerRules.IsAllowed(Stack(DockerStackState.Stopped, 0, 2), DockerAction.Stop), Is.False);
                Assert.That(DockerRules.IsAllowed(Stack(DockerStackState.Empty, 0, 0), DockerAction.Remove), Is.True, "pile vide : son dossier se supprime");
                Assert.That(DockerRules.IsAllowed(Stack(DockerStackState.Stopped, 0, 2, editable: false), DockerAction.Update), Is.False, "dossier inconnu");
                Assert.That(DockerRules.Refusal(Stack(DockerStackState.Stopped, 0, 2, editable: false), DockerAction.Start), Does.Contain("dossier"));
                Assert.That(DockerRules.Refusal(Stack(DockerStackState.Running, 2, 2), DockerAction.Restart), Is.Null);
            });
        }

        void IsAllowed_Container_ShouldUpdateOnlyAServiceOfAKnownStack()
        {
            var stack = Stack(DockerStackState.Running, 1, 1);
            Assert.Multiple(() =>
            {
                Assert.That(DockerRules.IsAllowed(Container("running"), DockerAction.Start, stack), Is.False);
                Assert.That(DockerRules.IsAllowed(Container("exited"), DockerAction.Start, stack), Is.True);
                Assert.That(DockerRules.IsAllowed(Container("running"), DockerAction.Update, stack), Is.True);
                Assert.That(DockerRules.IsAllowed(Container("running", service: null), DockerAction.Update, null), Is.False);
                Assert.That(DockerRules.Refusal(Container("running", service: null), DockerAction.Update, null), Is.EqualTo(Messages.Docker_UpdateStandalone));
                Assert.That(DockerRules.IsAllowed(Container("exited"), DockerAction.Remove, null), Is.True);
            });
        }

        void Matches_ShouldSearchNameImageStackPortAndHost()
        {
            var container = Container("running");
            Assert.Multiple(() =>
            {
                Assert.That(DockerRules.Matches(container, "docker-demo1 · Lyon Lab", ""), Is.True);
                Assert.That(DockerRules.Matches(container, "docker-demo1 · Lyon Lab", "NGINX"), Is.True);
                Assert.That(DockerRules.Matches(container, "docker-demo1 · Lyon Lab", "lyon web"), Is.True, "tous les mots");
                Assert.That(DockerRules.Matches(container, "docker-demo1 · Lyon Lab", "8080"), Is.True);
                Assert.That(DockerRules.Matches(container, "docker-demo1 · Lyon Lab", "redis"), Is.False);
            });
        }

        void ConfirmMessage_ShouldSayWhatHappensInOneSentence()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DockerRules.ConfirmTitle("web", DockerAction.Restart), Is.EqualTo("Redémarrer web"));
                Assert.That(DockerRules.ConfirmMessage(DockerTargetKind.Stack, "web", DockerAction.Stop), Is.Empty, "la carte cible dit déjà quoi et où");
                Assert.That(DockerRules.ConfirmMessage(DockerTargetKind.Stack, "web", DockerAction.Remove), Does.Contain("docker compose down"));
                Assert.That(DockerRules.ConfirmMessage(DockerTargetKind.Container, "web-nginx-1", DockerAction.Kill), Does.Contain("docker kill"));
                Assert.That(DockerRules.ConfirmMessage(DockerTargetKind.Container, "web-nginx-1", DockerAction.Update),
                    Is.EqualTo("Télécharger les images, puis relancer le conteneur web-nginx-1 si elles ont changé."));
            });
        }

        void IsAllowed_WhenContainerIsPaused_ShouldOfferStopNotStart()
        {
            var paused = Container("paused");
            Assert.Multiple(() =>
            {
                Assert.That(DockerRules.IsAllowed(paused, DockerAction.Start, null), Is.False, "docker start refuse un conteneur en pause");
                Assert.That(DockerRules.IsAllowed(paused, DockerAction.Stop, null), Is.True);
                Assert.That(DockerRules.IsAllowed(paused, DockerAction.Kill, null), Is.True);
                Assert.That(DockerRules.IsAllowed(paused, DockerAction.Restart, null), Is.True);
            });
        }

        void HostKey_WhenTrailingNewline_ShouldRefuseIt() =>
            Assert.Multiple(() =>
            {
                Assert.That(DockerValidator.HostKey("SHA256:" + new string('A', 43)), Is.Null);
                Assert.That(DockerValidator.HostKey("SHA256:" + new string('A', 43) + "\n"), Is.Not.Null);
            });

        void JobTitle_ShouldNameActionTargetAndVm() =>
            Assert.That(DockerRules.JobTitle(DockerTargetKind.Stack, "web", DockerAction.Restart, "docker-demo1"), Is.EqualTo("Redémarrer la pile web · docker-demo1"));

        void Validator_Address(string address, string? error) =>
            Assert.That(DockerValidator.Address(address), error is null ? Is.Null : Is.EqualTo(Messages.Validation_DockerAddress));

        void AllowListError_ShouldNameTheFirstUnreadableEntry(string list, string? expected) =>
            Assert.That(DockerRules.AllowListError(list), Is.EqualTo(expected));

        // <summary>Host down, key changed or output too large (-1) and failed ssh (255) are failures; a command's exit code is not.</summary>
        void IsTransportFailure_WhenExitAndError_ShouldTellLinkFailures(int exit, string? error, bool expected) =>
            Assert.That(DockerRules.IsTransportFailure(exit, error), Is.EqualTo(expected));
    }

    private static readonly (string status, string expected)[] StatusLabel_ShouldTranslateDockerStatusShortlyCases =
    [
        ("Up 6 hours", "depuis 6 h"),
        ("Up About an hour (healthy)", "depuis 1 h · sain"),
        ("Up 12 days (unhealthy)", "depuis 12 j · en échec"),
        ("Up Less than a second", "depuis quelques secondes"),
        ("Exited (0) 42 minutes ago", "arrêté il y a 42 min"),
        ("Exited (137) 3 weeks ago", "arrêté il y a 3 sem. (code 137)"),
        ("Restarting (1) 5 seconds ago", "redémarre (code 1)"),
        ("Created", "créé, jamais démarré"),
        ("Removal In Progress", "Removal In Progress"),
    ];

    /// <summary>
    ///     The "URL" of the New stack made Wilco read its own services (http://127.0.0.1:…/api/datacenters rendered in
    ///     the editor) or a cloud's metadata (169.254.169.254). Loopback and link-local refused; the private network is judged separately
    ///     (<c>IsAllowedPrivate_ShouldFollowTheListOfHostsAndNetworks</c>).
    /// </summary>
    private static readonly (string address, bool fetchable)[] IsFetchableAddress_WhenLocalToTheWilco_ShouldRefuseCases =
    [
        ("127.0.0.1", false),
        ("127.8.9.10", false),
        ("::1", false),
        ("::ffff:127.0.0.1", false),
        ("169.254.169.254", false),
        ("fe80::1", false),
        ("0.0.0.0", false),
        ("::", false),
        ("255.255.255.255", false),
        ("224.0.0.1", false),
        ("10.20.0.15", true),
        ("192.168.1.10", true),
        ("140.82.112.3", true),
        ("2001:db8::5", true),
    ];

    /// <summary>Private network (RFC 1918, ULA) refused by default for the "URL" of a new stack; the Internet stays allowed.</summary>
    private static readonly (string address, bool expected)[] IsPrivateAddress_WhenRfc1918OrUla_ShouldBeTrueCases =
    [
        ("10.20.0.15", true),
        ("172.16.0.1", true),
        ("172.31.255.254", true),
        ("192.168.1.10", true),
        ("::ffff:10.0.0.1", true),
        ("fd12:3456::1", true),
        ("fc00::1", true),
        ("172.32.0.1", false),
        ("172.15.0.1", false),
        ("140.82.112.3", false),
        ("2001:db8::5", false),
    ];

    /// <summary>A listed name (the requested one, or that of the redirect), a listed IP or CIDR network: allowed; empty list: nothing private.</summary>
    private static readonly (string host, string address, string list, bool expected)[] IsAllowedPrivate_ShouldFollowTheListOfHostsAndNetworksCases =
    [
        ("forge.interne", "10.0.0.5", "", false),
        ("forge.interne", "10.0.0.5", "forge.interne", true),
        ("FORGE.interne.", "10.0.0.5", "forge.interne", true),
        ("autre.interne", "10.0.0.5", "forge.interne", false),
        ("autre.interne", "10.20.3.4", "forge.interne, 10.20.0.0/16", true),
        ("autre.interne", "10.21.3.4", "forge.interne; 10.20.0.0/16", false),
        ("10.0.0.5", "10.0.0.5", "10.0.0.5", true),
        ("10.0.0.6", "10.0.0.6", "10.0.0.5", false),
        ("git", "::ffff:192.168.1.2", "192.168.1.0/24", true),
        ("git", "fd00::42", "fd00::/8", true),
        ("git", "fd00::42", "oops/99", false),
    ];
}
