using System.Text.Json;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Check before rebooting a pinning (output of "nic-pin-verify") and re-read after the reboot.</summary>
[TestFixture]
public sealed class NicPinVerifyRulesTests
{
    private const string Mac = "bc:24:11:5e:00:01";

    private static List<string> Clean() =>
    [
        "backup=/var/lib/wilco-maint/nic-pin/20261030-101500-ens18-nic0", $"mac={Mac}", $"link=new {Mac} /usr/local/lib/systemd/network/50-pmx-nic0.link",
        "old=iface ens18 inet manual", "new=iface nic0 inet manual", "old=\tbridge-ports ens18", "new=\tbridge-ports nic0", "left=0"
    ];

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Verify_WhenNoLinkWasCreatedOrTheNameGoesToAnotherCard_ShouldRefuse", Verify_WhenNoLinkWasCreatedOrTheNameGoesToAnotherCard_ShouldRefuse),
            ("Verify_WhenTheInstallerLinkWasFixed_ShouldPass", Verify_WhenTheInstallerLinkWasFixed_ShouldPass),
            ("AfterReboot_WhenTheCardTheBridgeAndTheAddressFollow_ShouldReturnNull", AfterReboot_WhenTheCardTheBridgeAndTheAddressFollow_ShouldReturnNull),
            ("Verify_WhenTheNameIsTakenOrTheCardStillCitedOrNoBackup_ShouldRefuse", Verify_WhenTheNameIsTakenOrTheCardStillCitedOrNoBackup_ShouldRefuse),
            ("Verify_WhenOnlyTheRenameChanged_ShouldPassAndListEachCheck", Verify_WhenOnlyTheRenameChanged_ShouldPassAndListEachCheck),
            ("Verify_WhenTheSdnVlanFileWasOnlyRenamed_ShouldPass", Verify_WhenTheSdnVlanFileWasOnlyRenamed_ShouldPass),
            ("LinksBack_WhenEachSdnLinkIsUpInItsBridge_ShouldPass", LinksBack_WhenEachSdnLinkIsUpInItsBridge_ShouldPass),
            ("""Verify_WhenAnotherLineChanged_ShouldRefuse ("old=\taddress 10.0.0.12/24", "new=\taddress 10.0.0.99/24", "10.0.0.12")""", () => Verify_WhenAnotherLineChanged_ShouldRefuse("old=\taddress 10.0.0.12/24", "new=\taddress 10.0.0.99/24", "10.0.0.12")),
            ("""Verify_WhenAnotherLineChanged_ShouldRefuse ("old=\tgateway 10.0.0.1", "new=\tgateway 10.0.0.254", "10.0.0.1")""", () => Verify_WhenAnotherLineChanged_ShouldRefuse("old=\tgateway 10.0.0.1", "new=\tgateway 10.0.0.254", "10.0.0.1")),
            ("""Verify_WhenAnotherLineChanged_ShouldRefuse ("old=\tbridge-stp off", "new=\tbridge-stp on", "bridge-stp off")""", () => Verify_WhenAnotherLineChanged_ShouldRefuse("old=\tbridge-stp off", "new=\tbridge-stp on", "bridge-stp off")),
            ("""Verify_WhenAnotherLineChanged_ShouldRefuse ("old=auto ens19", "new=auto nic1", "ens19")""", () => Verify_WhenAnotherLineChanged_ShouldRefuse("old=auto ens19", "new=auto nic1", "ens19")),
            ("""Verify_WhenAnotherLineChanged_ShouldRefuse ("old=", "new=\tmtu 9000", "mtu")""", () => Verify_WhenAnotherLineChanged_ShouldRefuse("old=", "new=\tmtu 9000", "mtu")),
            ("Verify_WhenSdnFollowsOrNot_ShouldJudgeItTheSameWay", Verify_WhenSdnFollowsOrNot_ShouldJudgeItTheSameWay),
            ("Rename_WhenTheCardHasAVlanOrAPrefix_ShouldOnlyRenameWholeNames", Rename_WhenTheCardHasAVlanOrAPrefix_ShouldOnlyRenameWholeNames),
            ("""Verify_WhenTheFixedLinkChangedBeyondItsMac_ShouldRefuse ("linkold=Name=nic0", "linknew=Name=nic9")""", () => Verify_WhenTheFixedLinkChangedBeyondItsMac_ShouldRefuse("linkold=Name=nic0", "linknew=Name=nic9")),
            ("""Verify_WhenTheFixedLinkChangedBeyondItsMac_ShouldRefuse ("linkold=MACAddress=bc:24:11:0d:8b:de", "linknew=OriginalName=ens18")""", () => Verify_WhenTheFixedLinkChangedBeyondItsMac_ShouldRefuse("linkold=MACAddress=bc:24:11:0d:8b:de", "linknew=OriginalName=ens18")),
            ("""Verify_WhenTheSdnVlanFileChangedBeyondTheRename_ShouldRefuse ("ifdold=\tbridge_ports ens18.140 pr_vnet140", "ifdnew=\tbridge_ports nic0.140 pr_vnet141", "ifdleft=0", "pr_vnet140")""", () => Verify_WhenTheSdnVlanFileChangedBeyondTheRename_ShouldRefuse("ifdold=\tbridge_ports ens18.140 pr_vnet140", "ifdnew=\tbridge_ports nic0.140 pr_vnet141", "ifdleft=0", "pr_vnet140")),
            ("""Verify_WhenTheSdnVlanFileChangedBeyondTheRename_ShouldRefuse ("ifdold=\tbridge_ports ens18.140 pr_vnet140", "ifdnew=\tbridge_ports nic0.140 pr_vnet140", "ifdleft=1", "ens18")""", () => Verify_WhenTheSdnVlanFileChangedBeyondTheRename_ShouldRefuse("ifdold=\tbridge_ports ens18.140 pr_vnet140", "ifdnew=\tbridge_ports nic0.140 pr_vnet140", "ifdleft=1", "ens18")),
            ("""Verify_WhenTheSdnVlanFileChangedBeyondTheRename_ShouldRefuse ("ifdgone=/etc/network/interfaces.d/sdn", "ifdleft=0", "ifdleft=0", "interfaces.d/sdn")""", () => Verify_WhenTheSdnVlanFileChangedBeyondTheRename_ShouldRefuse("ifdgone=/etc/network/interfaces.d/sdn", "ifdleft=0", "ifdleft=0", "interfaces.d/sdn")),
            ("""LinksBack_WhenAnSdnVlanIsMissingDownOrOutOfItsBridge_ShouldRefuse ("vlan=nic0.140 vmbr0v140 absent -", "nic0.140")""", () => LinksBack_WhenAnSdnVlanIsMissingDownOrOutOfItsBridge_ShouldRefuse("vlan=nic0.140 vmbr0v140 absent -", "nic0.140")),
            ("""LinksBack_WhenAnSdnVlanIsMissingDownOrOutOfItsBridge_ShouldRefuse ("vlan=nic0.140 vmbr0v140 DOWN vmbr0v140", "DOWN")""", () => LinksBack_WhenAnSdnVlanIsMissingDownOrOutOfItsBridge_ShouldRefuse("vlan=nic0.140 vmbr0v140 DOWN vmbr0v140", "DOWN")),
            ("""LinksBack_WhenAnSdnVlanIsMissingDownOrOutOfItsBridge_ShouldRefuse ("vlan=nic0.140 vmbr0v140 UP -", "vmbr0v140")""", () => LinksBack_WhenAnSdnVlanIsMissingDownOrOutOfItsBridge_ShouldRefuse("vlan=nic0.140 vmbr0v140 UP -", "vmbr0v140")),
            ("Verify_WhenTheExistingLinkWasLeftUnchanged_ShouldRefuse", Verify_WhenTheExistingLinkWasLeftUnchanged_ShouldRefuse),
            ("AfterReboot_WhenSomethingDidNotFollow_ShouldSayWhat (\"\"\"[ { \"iface\": \"ens18\", \"type\": \"eth\", \"active\": 1 }, { \"iface\": \"vmbr0\", \"bridge_ports\": \"ens18\", \"cidr\": \"10.0.0.12/24\", \"active\": 1 } ]\"\"\", \"nic0\")", () => AfterReboot_WhenSomethingDidNotFollow_ShouldSayWhat("""[ { "iface": "ens18", "type": "eth", "active": 1 }, { "iface": "vmbr0", "bridge_ports": "ens18", "cidr": "10.0.0.12/24", "active": 1 } ]""", "nic0")),
            ("AfterReboot_WhenSomethingDidNotFollow_ShouldSayWhat (\"\"\"[ { \"iface\": \"nic0\", \"type\": \"eth\" }, { \"iface\": \"vmbr0\", \"bridge_ports\": \"nic0\", \"cidr\": \"10.0.0.12/24\", \"active\": 1 } ]\"\"\", \"nic0\")", () => AfterReboot_WhenSomethingDidNotFollow_ShouldSayWhat("""[ { "iface": "nic0", "type": "eth" }, { "iface": "vmbr0", "bridge_ports": "nic0", "cidr": "10.0.0.12/24", "active": 1 } ]""", "nic0")),
            ("AfterReboot_WhenSomethingDidNotFollow_ShouldSayWhat (\"\"\"[ { \"iface\": \"nic0\", \"type\": \"eth\", \"active\": 1 }, { \"iface\": \"vmbr0\", \"bridge_ports\": \"nic0\", \"cidr\": \"10.0.0.12/24\" } ]\"\"\", \"vmbr0\")", () => AfterReboot_WhenSomethingDidNotFollow_ShouldSayWhat("""[ { "iface": "nic0", "type": "eth", "active": 1 }, { "iface": "vmbr0", "bridge_ports": "nic0", "cidr": "10.0.0.12/24" } ]""", "vmbr0")),
            ("AfterReboot_WhenSomethingDidNotFollow_ShouldSayWhat (\"\"\"[ { \"iface\": \"nic0\", \"type\": \"eth\", \"active\": 1 }, { \"iface\": \"vmbr0\", \"bridge_ports\": \"nic0\", \"active\": 1 } ]\"\"\", \"10.0.0.12/24\")", () => AfterReboot_WhenSomethingDidNotFollow_ShouldSayWhat("""[ { "iface": "nic0", "type": "eth", "active": 1 }, { "iface": "vmbr0", "bridge_ports": "nic0", "active": 1 } ]""", "10.0.0.12/24")),
            ("LinksBack_WhenNoBackupWasRead_ShouldRefuse", LinksBack_WhenNoBackupWasRead_ShouldRefuse));

        void Verify_WhenNoLinkWasCreatedOrTheNameGoesToAnotherCard_ShouldRefuse()
        {
            var noLink = Clean().Where(l => !l.StartsWith("link=", StringComparison.Ordinal)).ToList();
            var oldLink = Clean().Select(l => l.Replace("link=new", "link=old", StringComparison.Ordinal)).ToList();
            List<string> otherMac = [.. Clean(), "link=old bc:24:11:00:00:99 /etc/systemd/network/10-nic0.link"];

            Assert.Multiple(() =>
            {
                Assert.That(NicPinningRules.Verify(noLink, "ens18", "nic0").Problem, Does.Contain(Mac));
                Assert.That(NicPinningRules.Verify(oldLink, "ens18", "nic0").Ok, Is.False, "un .link déjà là n'est pas celui de l'épinglage");
                Assert.That(NicPinningRules.Verify(otherMac, "ens18", "nic0").Problem, Does.Contain("bc:24:11:00:00:99"));
            });
        }

        void Verify_WhenTheInstallerLinkWasFixed_ShouldPass()
        {
            List<string> lines = [.. Clean().Select(l => l.StartsWith("link=", StringComparison.Ordinal) ? $"link=fixed {Mac} /usr/local/lib/systemd/network/50-pmx-nic0.link" : l)];
            lines.InsertRange(3, ["linkold=MACAddress=bc:24:11:0d:8b:de", $"linknew=MACAddress={Mac}"]);

            var verdict = NicPinningRules.Verify(lines, "ens18", "nic0");

            Assert.Multiple(() =>
            {
                Assert.That(verdict.Ok, Is.True, verdict.Problem);
                Assert.That(verdict.Checked[0], Does.Contain(Mac).And.Contain("50-pmx-nic0.link"));
            });
        }

        void AfterReboot_WhenTheCardTheBridgeAndTheAddressFollow_ShouldReturnNull()
        {
            var before = Json("""[ { "iface": "ens18", "type": "eth" }, { "iface": "vmbr0", "type": "bridge", "bridge_ports": "ens18", "cidr": "10.0.0.12/24", "active": 1 } ]""");
            var holders = NicPinningRules.Holders(before, "ens18");
            var after = Json("""[ { "iface": "nic0", "type": "eth", "active": 1 }, { "iface": "vmbr0", "type": "bridge", "bridge_ports": "nic0", "cidr": "10.0.0.12/24", "active": 1 } ]""");

            Assert.Multiple(() =>
            {
                Assert.That(holders, Is.EqualTo(new[] { new NicPinHolder("vmbr0", "10.0.0.12/24") }));
                Assert.That(NicPinningRules.AfterReboot(after, "ens18", "nic0", holders), Is.Null);
            });
        }

        void Verify_WhenTheNameIsTakenOrTheCardStillCitedOrNoBackup_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NicPinningRules.Verify([.. Clean(), "taken=1"], "ens18", "nic0").Problem, Does.Contain("nic0"));
                Assert.That(NicPinningRules.Verify([.. Clean().Where(l => l != "left=0"), "left=1"], "ens18", "nic0").Problem, Does.Contain("ens18"));
                Assert.That(NicPinningRules.Verify(Clean().Skip(1), "ens18", "nic0").Ok, Is.False, "sans sauvegarde");
                Assert.That(NicPinningRules.Verify([], "ens18", "nic0").Ok, Is.False);
            });
        }

        void Verify_WhenOnlyTheRenameChanged_ShouldPassAndListEachCheck()
        {
            var verdict = NicPinningRules.Verify(Clean(), "ens18", "nic0");

            Assert.Multiple(() =>
            {
                Assert.That(verdict.Ok, Is.True, verdict.Problem);
                Assert.That(verdict.Checked, Has.Count.EqualTo(6));
                Assert.That(verdict.Checked[0], Does.Contain(Mac));
            });
        }

        void Verify_WhenTheSdnVlanFileWasOnlyRenamed_ShouldPass()
        {
            List<string> lines = [.. Clean(), "ifdold=\tbridge_ports ens18.140 pr_vnet140", "ifdnew=\tbridge_ports nic0.140 pr_vnet140", "ifdleft=0", "vlan=nic0.140 vmbr0v140 absent -"];

            var verdict = NicPinningRules.Verify(lines, "ens18", "nic0");

            Assert.Multiple(() =>
            {
                Assert.That(verdict.Ok, Is.True, verdict.Problem);
                Assert.That(verdict.Checked[^1], Does.Contain("interfaces.d").And.Contain('1'));
            });
        }

        void LinksBack_WhenEachSdnLinkIsUpInItsBridge_ShouldPass()
        {
            var verdict = NicPinningRules.LinksBack([.. Clean(), "vlan=nic0.140 vmbr0v140 UP vmbr0v140", "vlan=vmbr0v140 - UP -", "vlan=vnet140 - UP -"]);

            Assert.Multiple(() =>
            {
                Assert.That(verdict.Ok, Is.True, verdict.Problem);
                Assert.That(verdict.Checked.Single(), Does.Contain('3'));
            });
        }

        void Verify_WhenAnotherLineChanged_ShouldRefuse(string old, string @new, string shown)
        {
            var verdict = NicPinningRules.Verify([.. Clean(), old, @new], "ens18", "nic0");

            Assert.Multiple(() =>
            {
                Assert.That(verdict.Ok, Is.False);
                Assert.That(verdict.Problem, Does.Contain(shown));
            });
        }

        void Verify_WhenSdnFollowsOrNot_ShouldJudgeItTheSameWay()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NicPinningRules.Verify([.. Clean(), "sdnold=\tinterfaces ens18", "sdnnew=\tinterfaces nic0"], "ens18", "nic0").Ok, Is.True);
                Assert.That(NicPinningRules.Verify([.. Clean(), "sdnold=\tmtu 1500", "sdnnew=\tmtu 9000"], "ens18", "nic0").Ok, Is.False);
            });
        }

        void Rename_WhenTheCardHasAVlanOrAPrefix_ShouldOnlyRenameWholeNames()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NicPinningRules.Rename("iface ens18.100 inet manual", "ens18", "nic0"), Is.EqualTo("iface nic0.100 inet manual"));
                Assert.That(NicPinningRules.Rename("bridge-ports ens180 ens18", "ens18", "nic0"), Is.EqualTo("bridge-ports ens180 nic0"));
            });
        }

        void Verify_WhenTheFixedLinkChangedBeyondItsMac_ShouldRefuse(string old, string @new)
        {
            List<string> lines = [.. Clean().Select(l => l.StartsWith("link=", StringComparison.Ordinal) ? $"link=fixed {Mac} /usr/local/lib/systemd/network/50-pmx-nic0.link" : l)];
            lines.InsertRange(3, [old, @new]);

            Assert.That(NicPinningRules.Verify(lines, "ens18", "nic0").Ok, Is.False);
        }

        void Verify_WhenTheSdnVlanFileChangedBeyondTheRename_ShouldRefuse(string first, string second, string third, string shown)
        {
            var verdict = NicPinningRules.Verify([.. Clean(), first, second, third], "ens18", "nic0");

            Assert.That(verdict.Problem, Does.Contain(shown));
        }

        void LinksBack_WhenAnSdnVlanIsMissingDownOrOutOfItsBridge_ShouldRefuse(string line, string shown)
        {
            var verdict = NicPinningRules.LinksBack([.. Clean(), "vlan=vmbr0v140 - UP -", line]);

            Assert.That(verdict.Problem, Does.Contain(shown));
        }

        void Verify_WhenTheExistingLinkWasLeftUnchanged_ShouldRefuse()
        {
            List<string> lines = [.. Clean().Select(l => l.StartsWith("link=", StringComparison.Ordinal) ? $"link=old {Mac} /usr/local/lib/systemd/network/50-pmx-nic0.link" : l)];

            Assert.That(NicPinningRules.Verify(lines, "ens18", "nic0").Ok, Is.False);
        }

        void AfterReboot_WhenSomethingDidNotFollow_ShouldSayWhat(string network, string shown)
        {
            var problem = NicPinningRules.AfterReboot(Json(network), "ens18", "nic0", [new NicPinHolder("vmbr0", "10.0.0.12/24")]);

            Assert.That(problem, Does.Contain(shown));
        }

        void LinksBack_WhenNoBackupWasRead_ShouldRefuse()
        {
            Assert.That(NicPinningRules.LinksBack(["vlan=nic0.140 vmbr0v140 UP vmbr0v140"]).Ok, Is.False);
        }
    }
}
