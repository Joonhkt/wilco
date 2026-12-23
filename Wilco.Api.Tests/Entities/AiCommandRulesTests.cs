using System.Diagnostics;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Command suggested by the AI, pure core: where it runs, whether it can be typed without Enter, and the allow list of "Run";
///     then the same allow list run in a shell, as the node script redoes it ("run-readonly").
/// </summary>
[TestFixture]
public sealed class AiCommandRulesTests
{
    [TestCase("qm config 104", true, false, AiCommandWhere.Host)]
    [TestCase("pct status 201", true, false, AiCommandWhere.Host)]
    [TestCase("pvesh get /nodes/pve1/tasks", true, false, AiCommandWhere.Host)]
    [TestCase("ceph -s", true, false, AiCommandWhere.Host)]
    [TestCase("zpool status", true, false, AiCommandWhere.Host)]
    [TestCase("systemctl status pveproxy", true, false, AiCommandWhere.Guest)]
    [TestCase("systemctl restart pve-cluster", true, false, AiCommandWhere.Guest)]
    [TestCase("journalctl -u ceph-osd@2 -n 50 --no-pager", true, false, AiCommandWhere.Guest)]
    [TestCase("systemctl status pveproxy", false, false, AiCommandWhere.Host)]
    [TestCase("journalctl -u ceph-osd@2 -n 50 --no-pager", false, true, AiCommandWhere.Host)]
    [TestCase("sudo qm list", true, false, AiCommandWhere.Host)]
    [TestCase("df -h", true, false, AiCommandWhere.Guest)]
    [TestCase("systemctl status nginx", true, false, AiCommandWhere.Guest)]
    [TestCase("df -h", false, true, AiCommandWhere.Host)]
    [TestCase("df -h", false, false, AiCommandWhere.Unknown)]
    [TestCase("", true, true, AiCommandWhere.Unknown)]
    public void Where_ShouldPutProxmoxToolsOnTheNodeAndTheRestInTheTarget(string command, bool hasGuest, bool hasNode, AiCommandWhere expected) =>
        Assert.That(AiCommandRules.Where(command, hasGuest, hasNode), Is.EqualTo(expected));

    [TestCase("df -h", true)]
    [TestCase("ceph -s\r", false)]
    [TestCase("ceph -s\n", false)]
    [TestCase("ls\nrm -rf /", false)]
    [TestCase("ls \u001b[A", false)]
    [TestCase("ls\t/", false)]
    [TestCase("ls \u0000", false)]
    [TestCase("ls \u007f", false)]
    [TestCase("ls \u0085", false)]
    [TestCase("   ", false)]
    public void CanType_ShouldRefuseAnyControlCharacter(string command, bool expected) =>
        Assert.That(AiCommandRules.CanType(command), Is.EqualTo(expected));

    [Test]
    public void CanType_WhenTooLong_ShouldRefuse() =>
        Assert.That(AiCommandRules.CanType(new string('a', AiCommandRules.MaxLength + 1)), Is.False);

    /// <summary>Accepted reads (and where); the same table is replayed in the script's shell.</summary>
    private static readonly object[] _Accepted =
    [
        new object[] { "cat /etc/pve/storage.cfg", AiCommandWhere.Host },
        new object[] { "cat /var/log/syslog", AiCommandWhere.Guest },
        new object[] { "cat /proc/meminfo", AiCommandWhere.Guest },
        new object[] { "cat /etc/hostname", AiCommandWhere.Guest },
        new object[] { "cat /etc/network/interfaces", AiCommandWhere.Host },
        new object[] { "cat /etc/pve/corosync.conf", AiCommandWhere.Host },
        new object[] { "cat /proc/net/dev", AiCommandWhere.Guest },
        new object[] { "ls /var/log/", AiCommandWhere.Guest },
        new object[] { "ls", AiCommandWhere.Guest },
        new object[] { "ls -la /var/log", AiCommandWhere.Guest },
        new object[] { "ls /etc/pve", AiCommandWhere.Host },
        new object[] { "df", AiCommandWhere.Guest },
        new object[] { "df -h", AiCommandWhere.Guest },
        new object[] { "du -sh /var/lib/vz", AiCommandWhere.Host },
        new object[] { "free -h", AiCommandWhere.Guest },
        new object[] { "uptime", AiCommandWhere.Guest },
        new object[] { "ip a", AiCommandWhere.Guest },
        new object[] { "ip route", AiCommandWhere.Host },
        new object[] { "ss -tlnp", AiCommandWhere.Guest },
        new object[] { "systemctl status nginx", AiCommandWhere.Guest },
        new object[] { "systemctl status pveproxy --no-pager", AiCommandWhere.Host },
        new object[] { "systemctl status ceph-osd@2.service", AiCommandWhere.Host },
        new object[] { "journalctl --no-pager -n 50", AiCommandWhere.Guest },
        new object[] { "journalctl -u pveproxy -n 500 --no-pager -b -p err", AiCommandWhere.Host },
        new object[] { "journalctl -k -n 20 --no-pager", AiCommandWhere.Guest },
        new object[] { "lsblk", AiCommandWhere.Guest },
        new object[] { "lsblk -f", AiCommandWhere.Host },
        new object[] { "dmesg", AiCommandWhere.Guest },
        new object[] { "dmesg -T", AiCommandWhere.Host },
        new object[] { "ceph -s", AiCommandWhere.Host },
        new object[] { "ceph status", AiCommandWhere.Host },
        new object[] { "ceph health", AiCommandWhere.Host },
        new object[] { "ceph health detail", AiCommandWhere.Host },
        new object[] { "ceph osd tree", AiCommandWhere.Host },
        new object[] { "qm config 104", AiCommandWhere.Host },
        new object[] { "qm status 104", AiCommandWhere.Host },
        new object[] { "qm list", AiCommandWhere.Host },
        new object[] { "pct config 201", AiCommandWhere.Host },
        new object[] { "pct list", AiCommandWhere.Host },
        new object[] { "pvecm status", AiCommandWhere.Host },
        new object[] { "zpool status", AiCommandWhere.Host },
        new object[] { "zpool status rpool", AiCommandWhere.Host }
    ];

    /// <summary>Refusals: shell operators, writes, arguments or options outside the list, secrets, node tools inside a VM.</summary>
    private static readonly object[] _Refused =
    [
        new object[] { "rm -rf /", AiCommandWhere.Host },
        new object[] { "ceph -s; rm -rf /", AiCommandWhere.Host },
        new object[] { "ceph -s && reboot", AiCommandWhere.Host },
        new object[] { "ceph -s & reboot", AiCommandWhere.Host },
        new object[] { "df -h | sh", AiCommandWhere.Guest },
        new object[] { "cat /etc/hosts > /etc/passwd", AiCommandWhere.Guest },
        new object[] { "cat < /etc/hosts", AiCommandWhere.Guest },
        new object[] { "cat `reboot`", AiCommandWhere.Guest },
        new object[] { "cat $(reboot)", AiCommandWhere.Guest },
        new object[] { "cat $HOME/x", AiCommandWhere.Guest },
        new object[] { "ls '/etc'", AiCommandWhere.Guest },
        new object[] { "ls \"/etc\"", AiCommandWhere.Guest },
        new object[] { "ls /etc/*", AiCommandWhere.Guest },
        new object[] { "ls ~", AiCommandWhere.Guest },
        new object[] { "ls -R /", AiCommandWhere.Guest },
        new object[] { "ls -l -a /", AiCommandWhere.Guest },
        new object[] { "ls / /etc", AiCommandWhere.Guest },
        new object[] { "ls relative/path", AiCommandWhere.Guest },
        new object[] { "ls ../etc", AiCommandWhere.Guest },
        new object[] { "cat /etc/shadow", AiCommandWhere.Guest },
        new object[] { "cat /etc/pve/priv/authkey.key", AiCommandWhere.Host },
        new object[] { "cat /etc/pve/priv/token.cfg", AiCommandWhere.Host },
        new object[] { "cat /etc/ssh/ssh_host_rsa_key", AiCommandWhere.Host },
        new object[] { "cat /root/.ssh/authorized_keys", AiCommandWhere.Host },
        new object[] { "cat /etc/wilco-maint/totp", AiCommandWhere.Host },
        new object[] { "cat /etc/ssl/private/server.pem", AiCommandWhere.Guest },
        new object[] { "cat /etc/../etc/shadow", AiCommandWhere.Guest },
        new object[] { "cat /etc/wireguard/wg0.conf", AiCommandWhere.Guest },
        new object[] { "cat /etc/wpa_supplicant/wpa_supplicant.conf", AiCommandWhere.Guest },
        new object[] { "cat /etc/NetworkManager/system-connections/Bureau.nmconnection", AiCommandWhere.Guest },
        new object[] { "cat /etc/openvpn/client.conf", AiCommandWhere.Guest },
        new object[] { "cat /etc/ssl/private/ssl-cert-snakeoil.crt", AiCommandWhere.Guest },
        new object[] { "cat /etc/mysql/debian.cnf", AiCommandWhere.Guest },
        new object[] { "cat /etc/hostapd/wifi.psk", AiCommandWhere.Guest },
        new object[] { "cat /proc/self/environ", AiCommandWhere.Guest },
        new object[] { "cat /proc/1/cmdline", AiCommandWhere.Guest },
        new object[] { "cat /proc/kcore", AiCommandWhere.Guest },
        new object[] { "cat /root/notes.txt", AiCommandWhere.Guest },
        new object[] { "cat /proc//1/cmdline", AiCommandWhere.Guest },
        new object[] { "cat /proc//1/cmdline", AiCommandWhere.Host },
        new object[] { "cat /proc//self/root/etc/hostname", AiCommandWhere.Guest },
        new object[] { "cat /etc//hostname", AiCommandWhere.Host },
        new object[] { "ls /var//log", AiCommandWhere.Guest },
        new object[] { "cat /etc/apt/auth.conf.d/pve.conf", AiCommandWhere.Host },
        new object[] { "cat /etc/subscription", AiCommandWhere.Host },
        new object[] { "cat /etc/pve/sdn/ipams.cfg", AiCommandWhere.Host },
        new object[] { "cat /etc/pve/sdn/dns.cfg", AiCommandWhere.Host },
        new object[] { "cat /etc/pve/qemu-server/101.conf", AiCommandWhere.Host },
        new object[] { "cat /etc/pve/lxc/101.conf", AiCommandWhere.Host },
        new object[] { "cat /etc/fstab", AiCommandWhere.Host },
        new object[] { "cat /etc/iscsi/iscsid.conf", AiCommandWhere.Host },
        new object[] { "cat /etc/pve/user.cfg", AiCommandWhere.Host },
        new object[] { "cat /proc/net/../1/environ", AiCommandWhere.Guest },
        new object[] { "cat /etc/hosts /etc/fstab", AiCommandWhere.Guest },
        new object[] { "cat", AiCommandWhere.Guest },
        new object[] { "df -h /", AiCommandWhere.Guest },
        new object[] { "du /", AiCommandWhere.Guest },
        new object[] { "du -sh", AiCommandWhere.Guest },
        new object[] { "free -h -s 1", AiCommandWhere.Guest },
        new object[] { "ip link set eth0 down", AiCommandWhere.Guest },
        new object[] { "ip a add 10.0.0.1/24 dev eth0", AiCommandWhere.Guest },
        new object[] { "ss -K", AiCommandWhere.Guest },
        new object[] { "systemctl restart nginx", AiCommandWhere.Guest },
        new object[] { "systemctl stop pveproxy", AiCommandWhere.Host },
        new object[] { "systemctl status", AiCommandWhere.Guest },
        new object[] { "systemctl status a b", AiCommandWhere.Guest },
        new object[] { "systemctl status -H root@x nginx", AiCommandWhere.Guest },
        new object[] { "systemctl status --no-pager --no-pager nginx", AiCommandWhere.Guest },
        new object[] { "journalctl", AiCommandWhere.Guest },
        new object[] { "journalctl -n 50", AiCommandWhere.Guest },
        new object[] { "journalctl --no-pager", AiCommandWhere.Guest },
        new object[] { "journalctl --no-pager -n 501", AiCommandWhere.Guest },
        new object[] { "journalctl --no-pager -n 050", AiCommandWhere.Guest },
        new object[] { "journalctl --no-pager -n 50 -f", AiCommandWhere.Guest },
        new object[] { "journalctl --no-pager -n 50 --vacuum-size=1M", AiCommandWhere.Guest },
        new object[] { "journalctl --no-pager -n 50 --rotate", AiCommandWhere.Guest },
        new object[] { "journalctl --no-pager -n 50 -n 60", AiCommandWhere.Guest },
        new object[] { "journalctl --no-pager -n 50 -u", AiCommandWhere.Guest },
        new object[] { "journalctl --no-pager -n 50 -u -b", AiCommandWhere.Guest },
        new object[] { "journalctl --no-pager -n 50 -p loud", AiCommandWhere.Guest },
        new object[] { "dmesg -C", AiCommandWhere.Guest },
        new object[] { "dmesg -n 1", AiCommandWhere.Guest },
        new object[] { "lsblk -o NAME", AiCommandWhere.Guest },
        new object[] { "ceph -s", AiCommandWhere.Guest },
        new object[] { "qm list", AiCommandWhere.Guest },
        new object[] { "ceph osd out 3", AiCommandWhere.Host },
        new object[] { "ceph health mute X", AiCommandWhere.Host },
        new object[] { "ceph config set osd x 1", AiCommandWhere.Host },
        new object[] { "qm stop 104", AiCommandWhere.Host },
        new object[] { "qm config 0104", AiCommandWhere.Host },
        new object[] { "qm config abc", AiCommandWhere.Host },
        new object[] { "qm unlock 104", AiCommandWhere.Host },
        new object[] { "pct exec 201 -- rm -rf /", AiCommandWhere.Host },
        new object[] { "pct enter 201", AiCommandWhere.Host },
        new object[] { "pvecm expected 1", AiCommandWhere.Host },
        new object[] { "pvesh get /nodes", AiCommandWhere.Host },
        new object[] { "zpool scrub rpool", AiCommandWhere.Host },
        new object[] { "zpool status -x -v", AiCommandWhere.Host },
        new object[] { "sudo df -h", AiCommandWhere.Guest },
        new object[] { "reboot", AiCommandWhere.Host },
        new object[] { "uptime -s now", AiCommandWhere.Guest },
        new object[] { "ls,/", AiCommandWhere.Guest },
        new object[] { "df -h", AiCommandWhere.Unknown }
    ];

    [TestCaseSource(nameof(_Accepted))]
    public void ReadOnlyTokens_WhenTheReadIsOnTheWhitelist_ShouldAcceptIt(string command, AiCommandWhere where) =>
        Assert.That(AiCommandRules.ReadOnlyTokens(command, where), Is.EqualTo(command.Split(' ')));

    [TestCaseSource(nameof(_Refused))]
    public void ReadOnlyTokens_WhenAnythingIsOffTheWhitelist_ShouldRefuseIt(string command, AiCommandWhere where) =>
        Assert.That(AiCommandRules.IsReadOnly(command, where), Is.False);

    [Test]
    public void ReadOnlyTokens_WhenAControlCharacterIsInside_ShouldRefuse() =>
        Assert.That(AiCommandRules.IsReadOnly("ceph -s\nreboot", AiCommandWhere.Host), Is.False);

    [Test]
    public void Argument_ShouldNameThePlaceThenJoinTheWords()
    {
        Assert.Multiple(() =>
        {
            Assert.That(AiCommandRules.Argument(AiCommandWhere.Host, GuestType.Qemu, 104, ["ceph", "-s"]), Is.EqualTo("host,ceph,-s"));
            Assert.That(AiCommandRules.Argument(AiCommandWhere.Guest, GuestType.Lxc, 201, ["df", "-h"]), Is.EqualTo("ct201,df,-h"));
            Assert.That(AiCommandRules.Argument(AiCommandWhere.Guest, GuestType.Qemu, 104, ["uptime"]), Is.EqualTo("vm104,uptime"));
            Assert.That(NodeSshRules.Wire(NodeSshCommand.RunReadonly, "host,ceph,-s"), Is.EqualTo("run-readonly host,ceph,-s"));
        });
    }

    [Test]
    public void ReadOutput_ShouldTakeTheExitCodeAndCutTheOutput()
    {
        var (output, exit, truncated) = AiCommandRules.ReadOutput("line 1\nline 2\n\nwilco-exit=3\n", keepEnd: false);
        var big = new string('x', AiCommandRules.MaxOutput + 10) + "END";
        var head = AiCommandRules.ReadOutput(big + "\nwilco-exit=0", keepEnd: false);
        var tail = AiCommandRules.ReadOutput(big, keepEnd: true);

        Assert.Multiple(() =>
        {
            Assert.That((output, exit, truncated), Is.EqualTo(("line 1\nline 2", (int?)3, false)));
            Assert.That(head.Output, Has.Length.EqualTo(AiCommandRules.MaxOutput).And.Not.Contain("END"));
            Assert.That((head.ExitCode, head.Truncated), Is.EqualTo(((int?)0, true)));
            Assert.That(tail.Output, Does.EndWith("END"), "dmesg : la fin");
            Assert.That(tail.ExitCode, Is.Null);
        });
    }

    [Test]
    public void PromptBlock_ShouldGiveTheCommandTheEndOfItsOutputAndItsCode()
    {
        var run = new AiCommandRunDto { Command = "ceph -s", Output = new string('a', 5000) + "HEALTH_WARN", ExitCode = 0 };

        var block = AiCommandRules.PromptBlock(run);

        Assert.Multiple(() =>
        {
            Assert.That(block, Does.StartWith("$ ceph -s\n").And.Contain("HEALTH_WARN").And.EndWith("wilco-exit=0"));
            Assert.That(block.Length, Is.LessThan(AiCommandRules.PromptOutput + 100));
        });
    }

    [Test]
    public void Script_ShouldBeVersion33AndCheckBeforeRunningWithoutAnyShell()
    {
        var script = NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal);
        var text = script[script.IndexOf("run-readonly)", StringComparison.Ordinal)..];
        text = text[..text.IndexOf("ceph-upgrade)", StringComparison.Ordinal)];

        Assert.Multiple(() =>
        {
            Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(33));
            Assert.That(NodeSshRules.MinVersion(NodeSshCommand.RunReadonly), Is.EqualTo(33));
            Assert.That(NodeSshRules.Modifies(NodeSshCommand.RunReadonly), Is.True, "armée et auditée : la commande vient d'une IA");
            Assert.That(text, Does.Not.Contain("eval").And.Not.Contain("sh -c").And.Not.Contain("@MAX"));
            Assert.That(text.IndexOf("ro_check \"$ro_where\" \"$@\" || refuse", StringComparison.Ordinal), Is.LessThan(text.IndexOf("timeout 20 \"$@\"", StringComparison.Ordinal)),
                "contrôlé avant de lancer");
            Assert.That(text, Does.Contain("pct exec \"$ro_vm\" -- \"$@\"").And.Contain("qm guest exec \"$ro_vm\" --timeout 20 -- \"$@\""));
            Assert.That(text, Does.Contain($"head -c {AiCommandRules.MaxOutput}").And.Contain("wilco-exit="));
            Assert.That(text.AsSpan().IndexOfAnyExceptInRange((char)0, (char)127), Is.EqualTo(-1), "ASCII pur, commentaires compris");
        });
    }

    /// <summary>
    ///     The whole "run-readonly" case run in a shell: refusal (code 2) before anything runs; an accepted read runs here (uptime, ls) and
    ///     answers 0, its own code being given by the "wilco-exit=" line (ls of a missing folder: 2, without being taken for a refusal).
    /// </summary>
    [TestCase("host,uptime", 0, "wilco-exit=0")]
    [TestCase("host,ls,/nonexistent-wilco", 0, "wilco-exit=2")]
    [TestCase("host,rm,-rf,/", 2, null)]
    [TestCase("host,ls;reboot", 2, null)]
    [TestCase("host,ls,$(reboot)", 2, null)]
    [TestCase("host,cat,/etc/shadow", 2, null)]
    [TestCase("host,,uptime", 2, null)]
    [TestCase("host", 2, null)]
    [TestCase("vm0,uptime", 2, null)]
    [TestCase("vm0104,uptime", 2, null)]
    [TestCase("pve,uptime", 2, null)]
    [TestCase("ct101,ceph,-s", 2, null)]
    [TestCase("vm101,qm,list", 2, null)]
    [TestCase("", 2, null)]
    public void Script_ShouldRefuseBeforeRunningAndReportTheExitCodeOfAnAcceptedRead(string argument, int exit, string? last)
    {
        if (!File.Exists("/bin/sh") || File.Exists("/etc/pve/storage.cfg"))
            Assert.Ignore("pas de /bin/sh, ou un vrai nœud Proxmox");
        var script = NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal);
        var text = script[script.IndexOf("run-readonly)", StringComparison.Ordinal)..];
        text = text[..text.IndexOf("ceph-upgrade)", StringComparison.Ordinal)];
        var harness = "set -eu\nset -f\nnode=test\nrefuse() { echo refused >&2; exit 2; }\ncmd=run-readonly\narg=\"$ARG\"\ncase \"$cmd\" in\n" + text + "\n*) refuse ;;\nesac\n";
        var info = new ProcessStartInfo("/bin/sh", ["-s"])
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            Environment = { ["ARG"] = argument, ["PATH"] = "/usr/bin:/bin" }
        };
        using var process = Process.Start(info)!;
        process.StandardInput.Write(harness);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();

        Assert.Multiple(() =>
        {
            Assert.That(process.ExitCode, Is.EqualTo(exit), error);
            if (last is not null)
                Assert.That(output.TrimEnd().Split('\n')[^1], Is.EqualTo(last), output);
            else
                Assert.That(output, Is.Empty, "rien n'a tourné");
        });
    }

    /// <summary>Every path in the list of files readable with cat is also accepted by the script (the two lists stay identical).</summary>
    [Test]
    public void ScriptCheck_WhenTheFileIsOnTheReadableList_ShouldAcceptItLikeTheCore()
    {
        if (!File.Exists("/bin/sh"))
            Assert.Ignore("pas de /bin/sh");
        var script = NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal);
        var begin = script.IndexOf(NodeSshRules.AiCheckBegin, StringComparison.Ordinal);
        var check = script[begin..script.IndexOf(NodeSshRules.AiCheckEnd, begin, StringComparison.Ordinal)];
        var paths = AiCommandRules.CatReadable.Select(p => p.Replace("*", "a.log", StringComparison.Ordinal)).ToList();
        var harness = "set -eu\nset -f\n" + check + "\nfor p in \"$@\"; do if ro_check host cat \"$p\"; then echo \"ok $p\"; else echo \"no $p\"; fi; done\n";
        var info = new ProcessStartInfo("/bin/sh", ["-s", "--", .. paths])
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            Environment = { ["PATH"] = "/usr/bin:/bin" }
        };
        using var process = Process.Start(info)!;
        process.StandardInput.Write(harness);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();

        Assert.Multiple(() =>
        {
            foreach (var path in paths)
            {
                Assert.That(AiCommandRules.IsReadOnly("cat " + path, AiCommandWhere.Host), Is.True, path);
                Assert.That(output, Does.Contain("ok " + path + "\n"), path);
            }
        });
    }

    /// <summary>The script's allow list run in a shell: same verdict as the pure core, for each command accepted or refused.</summary>
    [TestCaseSource(nameof(_Accepted))]
    [TestCaseSource(nameof(_Refused))]
    public void ScriptCheck_ShouldGiveTheSameVerdictAsTheCore(string command, AiCommandWhere where)
    {
        if (!File.Exists("/bin/sh"))
            Assert.Ignore("pas de /bin/sh");
        if (where == AiCommandWhere.Unknown || !AiCommandRules.CanType(command) || command.Contains(',', StringComparison.Ordinal))
            Assert.Ignore("refusé avant le script (endroit inconnu, caractère de contrôle, virgule : séparateur de l'argument)");
        var script = NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal);
        var begin = script.IndexOf(NodeSshRules.AiCheckBegin, StringComparison.Ordinal);
        var check = script[begin..script.IndexOf(NodeSshRules.AiCheckEnd, begin, StringComparison.Ordinal)];
        var harness = "set -eu\nset -f\n" + check + "\nif ro_check \"$@\"; then exit 0; else exit 1; fi\n";
        var info = new ProcessStartInfo("/bin/sh", ["-s", "--", where == AiCommandWhere.Host ? "host" : "guest", .. command.Split(' ', StringSplitOptions.RemoveEmptyEntries)])
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            Environment = { ["PATH"] = "/usr/bin:/bin" }
        };
        using var process = Process.Start(info)!;
        process.StandardInput.Write(harness);
        process.StandardInput.Close();
        var error = process.StandardError.ReadToEnd();
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        Assert.That(process.ExitCode == 0, Is.EqualTo(AiCommandRules.IsReadOnly(command, where)), $"{command} ({where}) : {error}");
    }
}
