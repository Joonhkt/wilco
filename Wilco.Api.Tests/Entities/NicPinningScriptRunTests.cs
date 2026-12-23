using System.Diagnostics;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     "nic-pin", "nic-pin-verify", "nic-pin-undo" and "nic-pin-check" of the SSH key script run in a shell, node paths
///     moved into a temporary folder: stale pinning from the installer (cloned node) fixed then put back, SDN VLAN (interfaces.d) renamed,
///     read back after rollback and put back, injection refused.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class NicPinningScriptRunTests
{
    private const string OldMac = "bc:24:11:0d:8b:de";
    private const string CardMac = "bc:24:11:ec:84:d8";
    private const string Interfaces = "auto lo\niface lo inet loopback\n\niface ens18 inet manual\n\nauto vmbr0\niface vmbr0 inet static\n\taddress 10.0.0.12/24\n"
        + "\tgateway 10.0.0.1\n\tbridge-ports ens18\n\nauto ens18.140\niface ens18.140 inet manual\n# ens180 reste\n";
    private const string Sdn = "#version:3\n\nauto ln_vnet140\niface ln_vnet140\n\tlink-type veth\n\tveth-peer-name pr_vnet140\n\nauto vnet140\niface vnet140\n"
        + "\tbridge_ports ln_vnet140\n\tbridge_stp off\n\nauto vmbr0v140\niface vmbr0v140\n\tbridge_ports ens18.140 pr_vnet140\n\tbridge_stp off\n";
    private const string InstallerLink = $"# setup by the Proxmox installer.\n[Match]\nMACAddress={OldMac}\nType=ether\n\n[Link]\nName=nic0\n";

    private string _Root = "";
    private string _Harness = "";

    [SetUp]
    public void SetUp()
    {
        if (!File.Exists("/bin/sh") || !File.Exists("/usr/bin/perl") || File.Exists("/etc/pve/storage.cfg"))
            Assert.Ignore("pas de /bin/sh ou de perl, ou un vrai nœud Proxmox");
        _Root = Directory.CreateTempSubdirectory("nicpin-").FullName;
        foreach (var dir in new[] { "usr/local/lib/systemd/network", "etc/systemd/network", "etc/network", "etc/pve/sdn", "sys/class/net/ens18", "sys/class/net/vmbr0", "bin",
                     "etc/network/interfaces.d", "sys/class/net/ens18.140", "sys/class/net/vmbr0v140", "sys/class/net/vnet140" })
            Directory.CreateDirectory(Path.Combine(_Root, dir));
        Write("usr/local/lib/systemd/network/50-pmx-nic0.link", InstallerLink);
        Write("etc/network/interfaces", Interfaces);
        Write("sys/class/net/ens18/address", CardMac + "\n");
        Write("sys/class/net/vmbr0/address", CardMac + "\n");
        Write("etc/pve/sdn/zones.cfg", "vlan: x\n\tbridge vmbr0\n");
        // SDN VLAN zone (pve-demo2): interfaces.d/sdn cites ens18.140 hard-coded; VLAN, bridge and VNet active; "ip" reads the simulated state.
        Write("etc/network/interfaces.d/sdn", Sdn);
        foreach (var link in new[] { "ens18", "vmbr0", "ens18.140", "vmbr0v140", "vnet140" })
            Write($"sys/class/net/{link}/state", "UP");
        File.CreateSymbolicLink(Path.Combine(_Root, "sys/class/net/ens18.140/master"), "../vmbr0v140");
        Write("bin/ip", $"#!/bin/sh\nf={_Root}/sys/class/net/$5/state\n[ -f \"$f\" ] || exit 1\necho \"$5 $(cat \"$f\") x\"\n");
        // The Proxmox tool would fail (MAC not found): the stale case must never call it.
        Write("bin/pve-network-interface-pinning", "#!/bin/sh\necho OUTIL >&2\nexit 9\n");
        if (OperatingSystem.IsLinux())
        {
            foreach (var tool in new[] { "bin/pve-network-interface-pinning", "bin/ip" })
                File.SetUnixFileMode(Path.Combine(_Root, tool), UnixFileMode.UserRead | UnixFileMode.UserExecute | UnixFileMode.UserWrite);
        }

        var script = NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal);
        var helpers = script.Split('\n').Where(l => new[] { "refuse()", "no_arg()", "nic_name()", "nic_pair()", "nic_links()", "mac_present()", "nic_rename()", "nic_state()", "nic_master()", "nic_watch()" }
            .Any(h => l.StartsWith(h, StringComparison.Ordinal)));
        var body = script[script.IndexOf("  nic-pin) nic_pair", StringComparison.Ordinal)..script.IndexOf("  iperf-server) no_arg", StringComparison.Ordinal)];
        var harness = "set -eu\nset -f\nnode=test\nnic_saved=/var/lib/wilco-maint/nic-pin\nset -- ${SSH_ORIGINAL_COMMAND:-}\ncmd=${1:-}\narg=${2:-}\n"
            + string.Join('\n', helpers) + "\ncase \"$cmd\" in\n" + body + "  *) refuse ;;\nesac\n";
        foreach (var path in new[] { "/usr/local/lib/systemd/network", "/etc/systemd/network", "/etc/network/interfaces", "/etc/pve/sdn", "/sys/class/net", "/var/lib/wilco-maint" })
            harness = harness.Replace(path, _Root + path, StringComparison.Ordinal);
        _Harness = harness;
    }

    [TearDown]
    public void TearDown()
    {
        if (_Root.Length > 0 && Directory.Exists(_Root))
            Directory.Delete(_Root, true);
    }

    [Test]
    public void AllRules()
    {
        Scenarios.RunEach(
            SetUp,
            TearDown,
            ("NicPin_WhenTheSdnHasAVlanOnTheCard_ShouldRenameItCheckItAfterRestartAndUndoIt", NicPin_WhenTheSdnHasAVlanOnTheCard_ShouldRenameItCheckItAfterRestartAndUndoIt),
            ("NicPin_WhenTheInstallerLinkPointsToAMissingCard_ShouldFixItsMacRenameAndUndoBackToTheOriginal", NicPin_WhenTheInstallerLinkPointsToAMissingCard_ShouldFixItsMacRenameAndUndoBackToTheOriginal),
            ("NicPinUndo_WhenAFileCannotBePutBack_ShouldNameEveryFileLeftAndTheBackup", NicPinUndo_WhenAFileCannotBePutBack_ShouldNameEveryFileLeftAndTheBackup),
            ("NicPinUndo_WhenNothingChanged_ShouldSayNothingToUndo", NicPinUndo_WhenNothingChanged_ShouldSayNothingToUndo),
            ("NicPin_WhenTheLinkMacIsPresent_ShouldCallTheProxmoxTool", NicPin_WhenTheLinkMacIsPresent_ShouldCallTheProxmoxTool),
            ("""NicPin_WhenTheArgumentIsInjected_ShouldRefuseBeforeTouchingAnything ("nic-pin ens18;reboot:nic0")""", () => NicPin_WhenTheArgumentIsInjected_ShouldRefuseBeforeTouchingAnything("nic-pin ens18;reboot:nic0")),
            ("""NicPin_WhenTheArgumentIsInjected_ShouldRefuseBeforeTouchingAnything ("nic-pin ens18:nic0 --prefix")""", () => NicPin_WhenTheArgumentIsInjected_ShouldRefuseBeforeTouchingAnything("nic-pin ens18:nic0 --prefix")),
            ("""NicPin_WhenTheArgumentIsInjected_ShouldRefuseBeforeTouchingAnything ("nic-pin ens18:$(reboot)")""", () => NicPin_WhenTheArgumentIsInjected_ShouldRefuseBeforeTouchingAnything("nic-pin ens18:$(reboot)")),
            ("""NicPin_WhenTheArgumentIsInjected_ShouldRefuseBeforeTouchingAnything ("nic-pin-undo ens18:nic0:x")""", () => NicPin_WhenTheArgumentIsInjected_ShouldRefuseBeforeTouchingAnything("nic-pin-undo ens18:nic0:x")));

        void NicPin_WhenTheSdnHasAVlanOnTheCard_ShouldRenameItCheckItAfterRestartAndUndoIt()
        {
            var pin = Run("nic-pin ens18:nic0");
            var sdn = Read("etc/network/interfaces.d/sdn");
            var before = Run("nic-pin-verify ens18:nic0");
            // Simulated reboot: the card and its VLAN come back under the new name, in the same bridge.
            Directory.Move(Path.Combine(_Root, "sys/class/net/ens18"), Path.Combine(_Root, "sys/class/net/nic0"));
            Directory.Move(Path.Combine(_Root, "sys/class/net/ens18.140"), Path.Combine(_Root, "sys/class/net/nic0.140"));
            var after = Run("nic-pin-verify ens18:nic0");
            Directory.Delete(Path.Combine(_Root, "sys/class/net/nic0.140"), true);
            var lost = Run("nic-pin-verify ens18:nic0");
            Directory.Move(Path.Combine(_Root, "sys/class/net/nic0"), Path.Combine(_Root, "sys/class/net/ens18"));
            var undo = Run("nic-pin-undo ens18:nic0");

            Assert.Multiple(() =>
            {
                Assert.That(pin.Exit, Is.EqualTo(0), pin.Error);
                Assert.That(pin.Output, Does.Contain($"file={_Root}/etc/network/interfaces.d/sdn"));
                Assert.That(sdn, Is.EqualTo(Sdn.Replace("ens18.140", "nic0.140", StringComparison.Ordinal)), "seul le VLAN de la carte change");
                Assert.That(before.Output, Does.Contain("ifdold=\tbridge_ports ens18.140 pr_vnet140").And.Contain("ifdnew=\tbridge_ports nic0.140 pr_vnet140")
                    .And.Contain("ifdleft=0").And.Contain("vlan=nic0.140 vmbr0v140 absent -").And.Contain("vlan=vmbr0v140 - UP -").And.Contain("vlan=vnet140 - UP -"));
                Assert.That(Wilco.Api.Proxmox.NicPinningRules.Verify(before.Output.Split('\n'), "ens18", "nic0").Ok, Is.True, before.Output);
                Assert.That(after.Output, Does.Contain("vlan=nic0.140 vmbr0v140 UP vmbr0v140"));
                Assert.That(Wilco.Api.Proxmox.NicPinningRules.LinksBack(after.Output.Split('\n')).Ok, Is.True, after.Output);
                Assert.That(Wilco.Api.Proxmox.NicPinningRules.LinksBack(lost.Output.Split('\n')).Problem, Does.Contain("nic0.140"));
                Assert.That(undo.Exit, Is.EqualTo(0), undo.Error);
                Assert.That(undo.Output, Does.Contain($"restored={_Root}/etc/network/interfaces.d/sdn"));
                Assert.That(Read("etc/network/interfaces.d/sdn"), Is.EqualTo(Sdn));
                Assert.That(Read("etc/network/interfaces"), Is.EqualTo(Interfaces));
            });
        }

        void NicPin_WhenTheInstallerLinkPointsToAMissingCard_ShouldFixItsMacRenameAndUndoBackToTheOriginal()
        {
            var check = Run("nic-pin-check");
            var pin = Run("nic-pin ens18:nic0");
            var link = Read("usr/local/lib/systemd/network/50-pmx-nic0.link");
            var interfaces = Read("etc/network/interfaces");
            var verify = Run("nic-pin-verify ens18:nic0");
            var undo = Run("nic-pin-undo ens18:nic0");

            Assert.Multiple(() =>
            {
                Assert.That(check.Output, Does.Contain("pinned=nic0").And.Contain("stale=nic0"));
                Assert.That(pin.Exit, Is.EqualTo(0), pin.Error);
                Assert.That(pin.Error, Does.Not.Contain("OUTIL"), "outil de Proxmox jamais appelé");
                Assert.That(pin.Output, Does.Contain("stale=").And.Contain("pinned=ens18:nic0"));
                Assert.That(link, Is.EqualTo(InstallerLink.Replace(OldMac, CardMac, StringComparison.Ordinal)), "seule la MAC change");
                Assert.That(interfaces, Is.EqualTo(Interfaces.Replace("ens18 ", "nic0 ", StringComparison.Ordinal).Replace("ens18\n", "nic0\n", StringComparison.Ordinal)
                    .Replace("ens18.140", "nic0.140", StringComparison.Ordinal)), "mot entier, « ens180 » intact");
                Assert.That(verify.Output, Does.Contain($"link=fixed {CardMac} ").And.Contain($"linkold=MACAddress={OldMac}").And.Contain("left=0"));
                Assert.That(Wilco.Api.Proxmox.NicPinningRules.Verify(verify.Output.Split('\n'), "ens18", "nic0").Ok, Is.True);
                Assert.That(undo.Exit, Is.EqualTo(0), undo.Error);
                Assert.That(undo.Output, Does.Contain("undone=ens18:nic0"));
                Assert.That(Read("usr/local/lib/systemd/network/50-pmx-nic0.link"), Is.EqualTo(InstallerLink), "fichier de l'installateur remis, jamais retiré");
                Assert.That(Read("etc/network/interfaces"), Is.EqualTo(Interfaces));
            });
        }

        void NicPinUndo_WhenAFileCannotBePutBack_ShouldNameEveryFileLeftAndTheBackup()
        {
            Run("nic-pin ens18:nic0");
            var sdn = Path.Combine(_Root, "etc/network/interfaces.d/sdn");
            File.Delete(sdn);
            Directory.CreateDirectory(sdn);

            var undo = Run("nic-pin-undo ens18:nic0");

            Assert.Multiple(() =>
            {
                Assert.That(undo.Exit, Is.EqualTo(5));
                Assert.That(undo.Error, Does.Contain("fichiers encore modifiés").And.Contain("interfaces.d/sdn").And.Contain("sauvegarde : ").And.Contain("ens18-nic0"));
                Assert.That(Read("etc/network/interfaces"), Is.EqualTo(Interfaces), "le reste est remis");
            });
        }

        void NicPinUndo_WhenNothingChanged_ShouldSayNothingToUndo()
        {
            Run("nic-pin ens18:nic0");
            var saved = Read("var/lib/wilco-maint/nic-pin/last-ens18-nic0").Trim();
            File.Copy(saved + "/interfaces", Path.Combine(_Root, "etc/network/interfaces"), true);
            File.Copy(saved + "/link-orig", Path.Combine(_Root, "usr/local/lib/systemd/network/50-pmx-nic0.link"), true);
            File.Copy(saved + "/ifd/sdn", Path.Combine(_Root, "etc/network/interfaces.d/sdn"), true);

            var undo = Run("nic-pin-undo ens18:nic0");

            Assert.Multiple(() =>
            {
                Assert.That(undo.Exit, Is.EqualTo(0), undo.Error);
                Assert.That(undo.Output.Trim(), Is.EqualTo("nothing=ens18:nic0"));
            });
        }

        void NicPin_WhenTheLinkMacIsPresent_ShouldCallTheProxmoxTool()
        {
            Write("sys/class/net/vmbr0/address", OldMac + "\n");

            var pin = Run("nic-pin ens18:nic0");

            Assert.Multiple(() =>
            {
                Assert.That(pin.Error, Does.Contain("OUTIL"));
                Assert.That(pin.Exit, Is.EqualTo(9));
                Assert.That(Read("usr/local/lib/systemd/network/50-pmx-nic0.link"), Is.EqualTo(InstallerLink));
            });
        }

        void NicPin_WhenTheArgumentIsInjected_ShouldRefuseBeforeTouchingAnything(string command)
        {
            var run = Run(command);

            Assert.Multiple(() =>
            {
                Assert.That(run.Exit, Is.EqualTo(2), run.Error);
                Assert.That(Read("usr/local/lib/systemd/network/50-pmx-nic0.link"), Is.EqualTo(InstallerLink));
                Assert.That(Directory.Exists(Path.Combine(_Root, "var/lib/wilco-maint")), Is.False);
            });
        }
    }

    private (int Exit, string Output, string Error) Run(string command)
    {
        var info = new ProcessStartInfo("/bin/sh", ["-s"])
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            Environment = { ["SSH_ORIGINAL_COMMAND"] = command, ["PATH"] = $"{_Root}/bin:/usr/bin:/bin" }
        };
        using var process = Process.Start(info)!;
        process.StandardInput.Write(_Harness);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, error);
    }

    private void Write(string path, string text) => File.WriteAllText(Path.Combine(_Root, path), text);

    private string Read(string path) => ReadSource(Path.Combine(_Root, path));
}
