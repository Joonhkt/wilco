using System.Text;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Translation of a node shell: browser messages ("i", "r") to termproxy, "OK" answer from Proxmox.</summary>
[TestFixture]
public sealed class NodeShellProtocolTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ToPty : frappes, taille bornée, le reste ignoré", () =>
            {
                Assert.That(NodeShellProtocol.ToPty("ils\r"), Is.EqualTo(new NodePtyMessage("ls\r", 0, 0)));
                Assert.That(NodeShellProtocol.ToPty("r120x32"), Is.EqualTo(new NodePtyMessage(null, 120, 32)));
                foreach (var invalid in new[] { null, "", "i", "r0x10", "r5000x10", "r12", "x", "rAxB" })
                    Assert.That(NodeShellProtocol.ToPty(invalid), Is.Null, invalid ?? "null");
            }),
            ("ToTermProxy_WhenMessageIsInvalid_ShouldReturnNull", ToTermProxy_WhenMessageIsInvalid_ShouldReturnNull),
            ("Realm_WhenATokenIsGiven_ShouldReadTheRealmOfItsAccount", Realm_WhenATokenIsGiven_ShouldReadTheRealmOfItsAccount),
            ("Start_WhenThePromptComesInSeveralFramesOrThePersonTypes_ShouldDecideOnceAndKeepIt", Start_WhenThePromptComesInSeveralFramesOrThePersonTypes_ShouldDecideOnceAndKeepIt),
            ("""ToTermProxy_WhenMessageIsInputOrResize_ShouldTranslate ("ils\r", "0:3:ls\r")""", () => ToTermProxy_WhenMessageIsInputOrResize_ShouldTranslate("ils\r", "0:3:ls\r")),
            ("""ToTermProxy_WhenMessageIsInputOrResize_ShouldTranslate ("ié", "0:2:é")""", () => ToTermProxy_WhenMessageIsInputOrResize_ShouldTranslate("ié", "0:2:é")),
            ("""ToTermProxy_WhenMessageIsInputOrResize_ShouldTranslate ("r120x32", "1:120:32:")""", () => ToTermProxy_WhenMessageIsInputOrResize_ShouldTranslate("r120x32", "1:120:32:")),
            ("""AuthenticatedSkip_WhenFirstFrameIsRead_ShouldSkipOkOrRefuse ("OK", 2)""", () => AuthenticatedSkip_WhenFirstFrameIsRead_ShouldSkipOkOrRefuse("OK", 2)),
            ("""AuthenticatedSkip_WhenFirstFrameIsRead_ShouldSkipOkOrRefuse ("OKroot@pve1:~# ", 2)""", () => AuthenticatedSkip_WhenFirstFrameIsRead_ShouldSkipOkOrRefuse("OKroot@pve1:~# ", 2)),
            ("""AuthenticatedSkip_WhenFirstFrameIsRead_ShouldSkipOkOrRefuse ("NO", -1)""", () => AuthenticatedSkip_WhenFirstFrameIsRead_ShouldSkipOkOrRefuse("NO", -1)),
            ("""AuthenticatedSkip_WhenFirstFrameIsRead_ShouldSkipOkOrRefuse ("O", -1)""", () => AuthenticatedSkip_WhenFirstFrameIsRead_ShouldSkipOkOrRefuse("O", -1)),
            ("""AuthenticatedSkip_WhenFirstFrameIsRead_ShouldSkipOkOrRefuse ("", -1)""", () => AuthenticatedSkip_WhenFirstFrameIsRead_ShouldSkipOkOrRefuse("", -1)),
            ("""Start_WhenTheFirstOutputArrives_ShouldTellShellFromLoginPrompt ("\r\npve1 login: ", "Login")""", () => Start_WhenTheFirstOutputArrives_ShouldTellShellFromLoginPrompt("\r\npve1 login: ", "Login")),
            ("""Start_WhenTheFirstOutputArrives_ShouldTellShellFromLoginPrompt ("\u001b[0m\r\npve1 Login:", "Login")""", () => Start_WhenTheFirstOutputArrives_ShouldTellShellFromLoginPrompt("\u001b[0m\r\npve1 Login:", "Login")),
            ("""Start_WhenTheFirstOutputArrives_ShouldTellShellFromLoginPrompt ("Linux pve1 6.14\r\n\r\nroot@pve1:~# ", "Shell")""", () => Start_WhenTheFirstOutputArrives_ShouldTellShellFromLoginPrompt("Linux pve1 6.14\r\n\r\nroot@pve1:~# ", "Shell")),
            ("""Start_WhenTheFirstOutputArrives_ShouldTellShellFromLoginPrompt ("\u001b]0;root@pve1: ~\u0007\u001b[01;32mroot@pve1\u001b[00m:~$ ", "Shell")""", () => Start_WhenTheFirstOutputArrives_ShouldTellShellFromLoginPrompt("\u001b]0;root@pve1: ~\u0007\u001b[01;32mroot@pve1\u001b[00m:~$ ", "Shell")),
            ("""Start_WhenTheFirstOutputArrives_ShouldTellShellFromLoginPrompt ("Linux pve1 6.14\r\nLast login: Mon Oct 19 10:00:00 2026\r\n", "Pending")""", () => Start_WhenTheFirstOutputArrives_ShouldTellShellFromLoginPrompt("Linux pve1 6.14\r\nLast login: Mon Oct 19 10:00:00 2026\r\n", "Pending")));

        void ToTermProxy_WhenMessageIsInvalid_ShouldReturnNull()
        {
            string?[] table =
            [
                null,
                "",
                "i",
                "r0x32",
                "r120x",
                "r1001x40",
                "r-1x40",
                "r12x34x5",
                "2",
                "x",
            ];
            var fautes = new List<string>();
            foreach (var message in table)
                try { ToTermProxy_WhenMessageIsInvalid_ShouldReturnNullCas(message); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"{message} : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Realm_WhenATokenIsGiven_ShouldReadTheRealmOfItsAccount()
        {
            (string token, string? expected)[] table =
            [
                ("wilco@pve!wilco", "pve"),
                ("root@pam!wilco", "pam"),
                ("root@pam", "pam"),
                ("admin@ad.example@ldap!t", "ldap"),
                ("sans-realm", null),
                ("", null),
            ];
            var fautes = new List<string>();
            foreach (var (token, expected) in table)
                try { Realm_WhenATokenIsGiven_ShouldReadTheRealmOfItsAccountCas(token, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({token}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Start_WhenThePromptComesInSeveralFramesOrThePersonTypes_ShouldDecideOnceAndKeepIt()
        {
            var split = new NodeShellStartDetector();
            var typed = new NodeShellStartDetector();
            var long_ = new NodeShellStartDetector();

            Assert.Multiple(() =>
            {
                Assert.That(split.Feed("\r\npve1 log"u8), Is.EqualTo(NodeShellStart.Pending));
                Assert.That(split.Feed("in: "u8), Is.EqualTo(NodeShellStart.Login));
                Assert.That(split.Feed("root@x:~# "u8), Is.EqualTo(NodeShellStart.Login), "tranché une fois pour toutes");
                typed.Feed("Bienvenue\r\n"u8);
                typed.Typed();
                Assert.That(typed.State, Is.EqualTo(NodeShellStart.Shell), "une frappe ne bloque pas une invite inconnue");
                Assert.That(long_.Feed(new byte[NodeShellStartDetector.MaxBytes]), Is.EqualTo(NodeShellStart.Shell), "shell bavard");
            });
        }

        void ToTermProxy_WhenMessageIsInputOrResize_ShouldTranslate(string message, string expected)
        {
            Assert.That(NodeShellProtocol.ToTermProxy(message), Is.EqualTo(expected));
        }

        void AuthenticatedSkip_WhenFirstFrameIsRead_ShouldSkipOkOrRefuse(string first, int expected)
        {
            Assert.That(NodeShellProtocol.AuthenticatedSkip(Encoding.UTF8.GetBytes(first)), Is.EqualTo(expected));
        }

        void Start_WhenTheFirstOutputArrives_ShouldTellShellFromLoginPrompt(string output, string expected)
        {
            Assert.That(new NodeShellStartDetector().Feed(Encoding.UTF8.GetBytes(output)).ToString(), Is.EqualTo(expected));
        }
    }

    private static void ToTermProxy_WhenMessageIsInvalid_ShouldReturnNullCas(string? message)
    {
        Assert.That(NodeShellProtocol.ToTermProxy(message), Is.Null);
    }

    private static void Realm_WhenATokenIsGiven_ShouldReadTheRealmOfItsAccountCas(string token, string? expected)
    {
        Assert.That(NodeShellProtocol.Realm(token), Is.EqualTo(expected));
    }
}
