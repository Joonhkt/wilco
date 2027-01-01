using Entities.Services;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Allow list of the writes exempt from arming: console and backup of a single VM, nothing else.</summary>
[TestFixture]
public sealed class ArmingExemptionsTests
{
    private static Dictionary<string, string?> Form(params (string Key, string? Value)[] fields) => fields.ToDictionary(f => f.Key, f => f.Value);

    [TestCase("nodes/pve1/qemu/100/vncproxy")]
    [TestCase("/nodes/pve-2.lan/lxc/103002/vncproxy")]
    public void Match_WhenConsoleIsOpened_ShouldReturnConsole(string path)
    {
        Assert.That(ArmingExemptions.Match(HttpMethod.Post, path, Form(("websocket", "1"))), Is.EqualTo(ArmingExemptions.Console));
    }

    [TestCase("nodes/pve1/lxc/103/termproxy")]
    [TestCase("/nodes/pve-2.lan/qemu/100/termproxy")]
    public void Match_WhenAGuestTerminalIsOpenedWithoutField_ShouldReturnGuestTerminal(string path)
    {
        Assert.Multiple(() =>
        {
            Assert.That(ArmingExemptions.Match(HttpMethod.Post, path, null), Is.EqualTo(ArmingExemptions.GuestTerminal));
            Assert.That(ArmingExemptions.Match(HttpMethod.Post, path, Form()), Is.EqualTo(ArmingExemptions.GuestTerminal));
        });
    }

    [TestCase("serial0")]
    [TestCase("serial3")]
    public void Match_WhenAVmTerminalNamesItsSerialPort_ShouldReturnGuestTerminal(string port)
    {
        Assert.That(ArmingExemptions.Match(HttpMethod.Post, "nodes/pve1/qemu/100/termproxy", Form(("serial", port))), Is.EqualTo(ArmingExemptions.GuestTerminal));
    }

    [TestCase("serial", "serial4")]
    [TestCase("serial", "serial0; reboot")]
    [TestCase("serial", "")]
    [TestCase("cmd", "upgrade")]
    [TestCase("cmd-opts", "--foo")]
    public void Match_WhenAGuestTerminalCarriesAnotherFieldOrPort_ShouldRequireArming(string key, string value)
    {
        Assert.That(ArmingExemptions.Match(HttpMethod.Post, "nodes/pve1/qemu/100/termproxy", Form((key, value))), Is.Null);
    }

    [Test]
    public void Match_WhenAGuestTerminalHasTwoFieldsOrParametersInThePath_ShouldRequireArming()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ArmingExemptions.Match(HttpMethod.Post, "nodes/pve1/qemu/100/termproxy", Form(("serial", "serial0"), ("cmd", "login"))), Is.Null);
            Assert.That(ArmingExemptions.Match(HttpMethod.Post, "nodes/pve1/lxc/103/termproxy?cmd=login", null), Is.Null);
            Assert.That(ArmingExemptions.Match(HttpMethod.Get, "nodes/pve1/lxc/103/termproxy", null), Is.Null);
            Assert.That(ArmingExemptions.Match(HttpMethod.Post, "nodes/pve1/lxc/abc/termproxy", null), Is.Null);
        });
    }

    [Test]
    public void Match_WhenANodeSshCommandIsSent_ShouldExemptOnlyTheHostBackup()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ArmingExemptions.Match(NodeSshCommand.HostBackup), Is.EqualTo(ArmingExemptions.HostBackup), "comme la sauvegarde d'une VM");
            Assert.That(Enum.GetValues<NodeSshCommand>().Where(c => c != NodeSshCommand.HostBackup).Select(ArmingExemptions.Match), Has.All.Null,
                "restauration, mise à jour du script et le reste : armement");
        });
    }

    [Test]
    public void Match_WhenOneGuestIsBackedUp_ShouldReturnGuestBackup()
    {
        var form = Form(("vmid", "100"), ("storage", "pbs"), ("mode", "snapshot"), ("notes-template", null), ("remove", "0"));

        Assert.That(ArmingExemptions.Match(HttpMethod.Post, "nodes/pve1/vzdump", form), Is.EqualTo(ArmingExemptions.GuestBackup));
    }

    [TestCase("mode", "stop")]
    [TestCase("all", "1")]
    [TestCase("pool", "prod")]
    [TestCase("exclude", "101")]
    public void Match_WhenBackupStopsTheGuestOrReachesBeyondIt_ShouldRequireArming(string key, string value)
    {
        var form = Form(("vmid", "100"), ("mode", "snapshot"), ("remove", "0"));
        form[key] = value;

        Assert.That(ArmingExemptions.Match(HttpMethod.Post, "nodes/pve1/vzdump", form), Is.Null);
    }

    [TestCase("prune-backups", "keep-last=1")]
    [TestCase("script", "/root/hook.sh")]
    [TestCase("mailto", "x@example.com")]
    [TestCase("dumpdir", "/tmp")]
    [TestCase("mode", "STOP")]
    [TestCase("mode", "autre")]
    [TestCase("Mode", "stop")]
    public void Match_WhenBackupCarriesAFieldTheApplicationNeverSends_ShouldRequireArming(string key, string value)
    {
        var form = Form(("vmid", "100"), ("storage", "pbs"), ("mode", "snapshot"), ("remove", "0"));
        form[key] = value;

        Assert.That(ArmingExemptions.Match(HttpMethod.Post, "nodes/pve1/vzdump", form), Is.Null);
    }

    [Test]
    public void Match_WhenBackupSendsEveryFieldOfTheApplication_ShouldReturnGuestBackup()
    {
        var form = Form(("vmid", "100"), ("storage", "local"), ("mode", "suspend"), ("notes-template", "{{guestname}}"), ("protected", "1"),
            ("compress", "zstd"), ("remove", "0"));

        Assert.That(ArmingExemptions.Match(HttpMethod.Post, "nodes/pve1/vzdump", form), Is.EqualTo(ArmingExemptions.GuestBackup));
    }

    [TestCase("nodes/pve1/vzdump?mode=stop")]
    [TestCase("nodes/pve1/vzdump?all=1")]
    [TestCase("nodes/pve1/qemu/100/vncproxy?x=1")]
    [TestCase("nodes/../qemu/100/vncproxy")]
    [TestCase("nodes/./vzdump")]
    public void Match_WhenPathCarriesParametersOrDotSegments_ShouldRequireArming(string path)
    {
        Assert.That(ArmingExemptions.Match(HttpMethod.Post, path, Form(("vmid", "100"), ("mode", "snapshot"), ("remove", "0"))), Is.Null);
    }

    [TestCase("100,101")]
    [TestCase("")]
    public void Match_WhenBackupVmIdIsNotASingleNumber_ShouldRequireArming(string vmId)
    {
        Assert.That(ArmingExemptions.Match(HttpMethod.Post, "nodes/pve1/vzdump", Form(("vmid", vmId), ("mode", "snapshot"), ("remove", "0"))), Is.Null);
    }

    [Test]
    public void Match_WhenBackupNamesNoMode_ShouldRequireArming()
    {
        // Without a mode, Proxmox applies the node default, which may stop the VM.
        var form = Form(("vmid", "100"), ("storage", "pbs"), ("remove", "0"));

        Assert.That(ArmingExemptions.Match(HttpMethod.Post, "nodes/pve1/vzdump", form), Is.Null);
    }

    [Test]
    public void Match_WhenBackupNamesTwoModes_ShouldRequireArming()
    {
        var form = new List<KeyValuePair<string, string?>> { new("vmid", "100"), new("mode", "snapshot"), new("mode", "suspend"), new("remove", "0") };

        Assert.That(ArmingExemptions.Match(HttpMethod.Post, "nodes/pve1/vzdump", form), Is.Null);
    }

    /// <summary>Without <c>remove=0</c>, Proxmox applies the retention of the storage: older backups would go without arming.</summary>
    [TestCase]
    [TestCase("1")]
    [TestCase("")]
    [TestCase("00")]
    [TestCase("0", "0")]
    [TestCase("0", "1")]
    public void Match_WhenBackupMayEraseOlderOnes_ShouldRequireArming(params string[] removes)
    {
        var form = new List<KeyValuePair<string, string?>> { new("vmid", "100"), new("storage", "pbs"), new("mode", "snapshot") };
        form.AddRange(removes.Select(r => new KeyValuePair<string, string?>("remove", r)));

        Assert.That(ArmingExemptions.Match(HttpMethod.Post, "nodes/pve1/vzdump", form), Is.Null);
    }

    [Test]
    public void Match_WhenBackupHasNoVmId_ShouldRequireArming()
    {
        Assert.That(ArmingExemptions.Match(HttpMethod.Post, "nodes/pve1/vzdump", null), Is.Null);
    }

    [TestCase("POST", "nodes/pve1/qemu/100/status/start")]
    [TestCase("POST", "nodes/pve1/termproxy")]
    [TestCase("POST", "nodes/pve1/qemu/100/vncproxy/extra")]
    [TestCase("PUT", "nodes/pve1/qemu/100/vncproxy")]
    [TestCase("DELETE", "nodes/pve1/vzdump")]
    [TestCase("POST", "nodes/pve1/vzdump/extractconfig")]
    public void Match_WhenWriteIsNotWhitelisted_ShouldRequireArming(string method, string path)
    {
        Assert.That(ArmingExemptions.Match(new HttpMethod(method), path, Form(("vmid", "100"))), Is.Null);
    }

    [TestCase("nodes/pve1/termproxy")]
    [TestCase("/nodes/pve-2.lan/termproxy")]
    public void Match_WhenNodeShellIsOpened_ShouldRequireArming(string path)
    {
        // PO's choice: the root shell of a node is no longer exempt; the console and terminal of a guest still are.
        Assert.Multiple(() =>
        {
            Assert.That(ArmingExemptions.Match(HttpMethod.Post, path, null), Is.Null);
            Assert.That(ArmingExemptions.Match(HttpMethod.Post, path, Form()), Is.Null);
        });
    }

    [TestCase("cmd", "upgrade")]
    [TestCase("cmd", "ceph_install")]
    [TestCase("cmd", "login")]
    [TestCase("cmd-opts", "x")]
    public void Match_WhenTermproxyCarriesACommandOrAField_ShouldRequireArming(string key, string value)
    {
        Assert.That(ArmingExemptions.Match(HttpMethod.Post, "nodes/pve1/termproxy", Form((key, value))), Is.Null);
    }

    [TestCase("POST", "nodes/pve1/termproxy?cmd=upgrade")]
    [TestCase("POST", "nodes/../termproxy")]
    [TestCase("PUT", "nodes/pve1/termproxy")]
    [TestCase("PUT", "nodes/pve1/qemu/100/termproxy")]
    [TestCase("POST", "nodes/pve1/qemu/100/termproxy/x")]
    public void Match_WhenTermproxyIsMalformed_ShouldRequireArming(string method, string path)
    {
        Assert.That(ArmingExemptions.Match(new HttpMethod(method), path, null), Is.Null);
    }
}
