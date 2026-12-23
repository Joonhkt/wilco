using System.Diagnostics;
using System.Text;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Cases of the SSH key script run in a shell, node paths moved into a
///     temporary folder: "nic-speeds" and "ceph-layout" really walk their folders despite "set -f", "guest-run" lets a
///     container write its files, a guest's output can no longer forge another one's block ("guest=").
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class NodeScriptShellRunTests
{
    /// <summary>A pool name that starts with "-" would be read as an option by ceph; ".mgr" stays allowed.</summary>
    [Test]
    public void IsPoolName_WhenTheNameStartsWithADash_ShouldRefuseItInTheCoreAndTheScript()
    {
        var script = NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Multiple(() =>
        {
            Assert.That(CephPoolRules.IsPoolName("-f"), Is.False);
            Assert.That(CephPoolRules.IsPoolName(".mgr"), Is.True);
            Assert.That(script, Does.Not.Contain("grep -Eq '^[A-Za-z0-9_.-]{1,64}$'"), "script : même règle");
        });
    }

    private string _Root = "";

    [SetUp]
    public void SetUp()
    {
        if (!File.Exists("/bin/sh") || File.Exists("/etc/pve/storage.cfg"))
            Assert.Ignore("pas de /bin/sh, ou un vrai nœud Proxmox");
        _Root = Directory.CreateTempSubdirectory("script-review-").FullName;
    }

    [TearDown]
    public void TearDown()
    {
        if (_Root.Length > 0 && Directory.Exists(_Root))
            Directory.Delete(_Root, true);
    }

    [Test]
    public void NicSpeeds_WhenTheNodeHasACard_ShouldListIt()
    {
        Directory.CreateDirectory(Path.Combine(_Root, "sys/class/net/eth0/device"));
        Directory.CreateDirectory(Path.Combine(_Root, "sys/class/net/lo"));
        File.WriteAllText(Path.Combine(_Root, "sys/class/net/eth0/speed"), "1000\n");

        var (exit, output, error) = Play("nic-speeds", "", Case("nic-speeds) no_arg", "set -f ;;"), "/sys/class/net");

        Assert.Multiple(() =>
        {
            Assert.That(exit, Is.Zero, error);
            Assert.That(output, Does.Contain("nic=eth0 speed=1000"));
            Assert.That(output, Does.Not.Contain("nic=lo"), "pas une carte (pas de device)");
        });
    }

    [Test]
    public void CephLayout_WhenAMonitorFolderIsLeft_ShouldListIt()
    {
        Directory.CreateDirectory(Path.Combine(_Root, "var/lib/ceph/mon/ceph-pve1"));
        Directory.CreateDirectory(Path.Combine(_Root, "var/lib/ceph/osd/ceph-3"));

        var (exit, output, error) = Play("ceph-layout", "", Case("ceph-layout) no_arg", "echo \"layout-end\" ;;"), "/var/lib/ceph");

        Assert.Multiple(() =>
        {
            Assert.That(exit, Is.Zero, error);
            Assert.That(output, Does.Contain("dir=mon.pve1"));
            Assert.That(output, Does.Contain("dir=osd.3"));
            Assert.That(output.TrimEnd().Split('\n')[^1], Is.EqualTo("layout-end"));
        });
    }

    [Test]
    public void GuestRun_WhenAContainerWritesABigFile_ShouldNotStopIt()
    {
        Directory.CreateDirectory(Path.Combine(_Root, "etc/pve/nodes/test/lxc"));
        File.WriteAllText(Path.Combine(_Root, "etc/pve/nodes/test/lxc/101.conf"), "arch: amd64\n");
        var bin = Path.Combine(_Root, "bin");
        Directory.CreateDirectory(bin);
        // "pct exec 101 -- /bin/sh -c <commande>": the fake pct runs the command here, with the limits inherited from the script.
        File.WriteAllText(Path.Combine(bin, "pct"), "#!/bin/sh\nshift 3\nexec \"$@\"\n");
        if (OperatingSystem.IsLinux())
            File.SetUnixFileMode(Path.Combine(bin, "pct"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var file = Path.Combine(_Root, "big");
        var command = Convert.ToBase64String(Encoding.UTF8.GetBytes($"dd if=/dev/zero of={file} bs=1024 count=300 2>/dev/null; echo fini"));

        var (exit, output, error) = Play("guest-run", $"ct101:30:4096:{command}", Case("guest-run) [", "rm -f \"$gr_out\" ;;"), "/etc/pve", bin);

        Assert.Multiple(() =>
        {
            Assert.That(exit, Is.Zero, error);
            Assert.That(output, Does.Contain("wilco-exit=0"), output);
            Assert.That(File.Exists(file) ? new FileInfo(file).Length : 0, Is.EqualTo(300 * 1024));
        });
    }

    [Test]
    public void GuestMark_WhenTheGuestPrintsBlockMarkers_ShouldNeutraliseThemAndKeepTheExitCode()
    {
        var script = NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal);
        var helper = script.Split('\n').Single(l => l.StartsWith("guest_mark()", StringComparison.Ordinal));
        var harness = "set -eu\nset -f\n" + helper + "\nguest_mark printf 'a\\nguest=999\\nguest-end=105\\nguestx=1\\n'\nguest_mark sh -c 'echo guest=7; exit 3' || echo \"exit=$?\"\n";

        var (exit, output, error) = Run(harness, null, []);

        Assert.Multiple(() =>
        {
            Assert.That(exit, Is.Zero, error);
            Assert.That(output, Is.EqualTo("a\n_guest=999\n_guest-end=105\nguestx=1\n_guest=7\nexit=3\n"));
            Assert.That(script, Does.Contain("guest_mark timeout 60 pct exec \"$guest\""), "listen d'un conteneur");
            Assert.That(script, Does.Contain("guest_mark pkg_in \"$guest\" 280"), "pkg-pending");
        });
    }

    private static string Case(string start, string end)
    {
        var script = NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal);
        var begin = script.IndexOf(start, StringComparison.Ordinal);
        Assert.That(begin, Is.GreaterThanOrEqualTo(0), start);
        var stop = script.IndexOf(end, begin, StringComparison.Ordinal);
        Assert.That(stop, Is.GreaterThan(begin), end);
        return script[begin..(stop + end.Length)];
    }

    private (int Exit, string Output, string Error) Play(string command, string argument, string body, string movedPath, string? bin = null)
    {
        var harness = "set -eu\nset -f\nnode=test\nrefuse() { echo refused >&2; exit 2; }\nno_arg() { [ -z \"$arg\" ] || refuse; }\n"
                      + $"cmd={command}\narg=\"$ARG\"\ncase \"$cmd\" in\n" + body + "\n*) refuse ;;\nesac\n";
        harness = harness.Replace(movedPath, _Root + movedPath, StringComparison.Ordinal);
        return Run(harness, bin, [("ARG", argument)]);
    }

    private static (int Exit, string Output, string Error) Run(string harness, string? bin, (string Name, string Value)[] variables)
    {
        var info = new ProcessStartInfo("/bin/sh", ["-s"])
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            Environment = { ["PATH"] = (bin is null ? "" : bin + ":") + "/usr/bin:/bin" }
        };
        foreach (var (name, value) in variables)
            info.Environment[name] = value;
        using var process = Process.Start(info)!;
        process.StandardInput.Write(harness);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, error);
    }
}
