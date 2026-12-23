using System.Diagnostics;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>SSH key script: package updates inside VMs (pkg-update, pkg-status, pkg-pending).</summary>
[TestFixture]
public sealed class NodeSshPackagesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("NodeScript_WhenSentIntoAGuest_ShouldBeAsciiOnly", NodeScript_WhenSentIntoAGuest_ShouldBeAsciiOnly),
            ("WindowsRun_WhenAKbAsksForARebootThenSomethingBreaks_ShouldKeepTheRebootAndTheErrorLine", WindowsRun_WhenAKbAsksForARebootThenSomethingBreaks_ShouldKeepTheRebootAndTheErrorLine),
            ("NodeScript_WhenVersion23_ShouldControlArgumentsAndRunAptOrDnfDetachedInTheGuest", NodeScript_WhenVersion23_ShouldControlArgumentsAndRunAptOrDnfDetachedInTheGuest),
            ("Commands_WhenVersion25_ShouldBeWiredWithTheirVersionAndOnlyTheUpdateModifies", Commands_WhenVersion25_ShouldBeWiredWithTheirVersionAndOnlyTheUpdateModifies),
            ("NodeScript_WhenWindows_ShouldRunWindowsUpdateThroughEncodedPowerShell", NodeScript_WhenWindows_ShouldRunWindowsUpdateThroughEncodedPowerShell),
            ("Arguments_WhenNotAscii_ShouldNeverReachTheGuest", Arguments_WhenNotAscii_ShouldNeverReachTheGuest),
            ("WindowsScripts_WhenVersion28_ShouldWriteTheirOutputInUtf8", WindowsScripts_WhenVersion28_ShouldWriteTheirOutputInUtf8));

        // <summary>
        // Ratchet: everything the script passes to "qm guest exec" (and to pct exec) is ASCII only: VM scripts between
        // apostrophes, PowerShell, lines that call the agent. The QEMU agent of Debian 13 crashes on an accented argument (code 125).
        // </summary>
        void NodeScript_WhenSentIntoAGuest_ShouldBeAsciiOnly()
        {
            var script = NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal);
            var sent = System.Text.RegularExpressions.Regex.Matches(script, "(?m)^\\s*(?<name>pkg_[a-z]+|probe)='(?<body>[^']*)'")
                .Select(m => (Name: m.Groups["name"].Value, Text: m.Groups["body"].Value)).ToList();
            sent.AddRange(script.Split('\n').Where(l => l.Contains("guest exec", StringComparison.Ordinal) || l.Contains("pct exec", StringComparison.Ordinal)
                                                       || l.TrimStart().StartsWith("win_", StringComparison.Ordinal) || l.TrimStart().StartsWith("b=$(", StringComparison.Ordinal)
                                                       || l.Contains("pkg_in \"$guest\"", StringComparison.Ordinal))
                .Select(l => ("ligne", l)));
            sent.AddRange(new[]
            {
                ("WindowsPending", NodeSshRules.WindowsPending), ("WindowsRun", NodeSshRules.WindowsRun), ("WindowsLaunch", NodeSshRules.WindowsLaunch),
                ("WindowsStatus", NodeSshRules.WindowsStatus), ("WindowsProbe", NodeSshRules.WindowsProbe)
            });
            Assert.That(sent.Select(s => s.Name), Is.SupersetOf(new[] { "pkg_launch", "pkg_run", "pkg_status", "pkg_pending", "probe" }), "scripts de la VM trouvés");
            foreach (var (name, text) in sent)
            {
                var index = text.AsSpan().IndexOfAnyExceptInRange((char)0, (char)127);
                Assert.That(index, Is.EqualTo(-1), () => $"{name} : « {text[index]} » hors ASCII dans « {text[Math.Max(0, index - 30)..Math.Min(text.Length, index + 30)]} »");
            }
        }

        // <summary>
        // "[4/5] KB… installed  reboot required", an error without a line number, then "reboot=0". The
        // restart requested by a KB is recorded right away in a file read back at the end, a KB that breaks stays within its try, and the
        // error line never raises an error again (InvocationInfo.Line null).
        // </summary>
        void WindowsRun_WhenAKbAsksForARebootThenSomethingBreaks_ShouldKeepTheRebootAndTheErrorLine()
        {
            var run = NodeSshRules.WindowsRun.Replace("\r\n", "\n", StringComparison.Ordinal);
            var lines = run.Split('\n');
            int Line(string text) => Array.FindIndex(lines, l => l.Contains(text, StringComparison.Ordinal));
            Assert.Multiple(() =>
            {
                Assert.That(run, Does.Contain("$rb=\"$d\\$id.reboot\""));
                Assert.That(run, Does.Contain("if($res.RebootRequired){$reboot=1;if(-not $why){$why=$k};Set-Content -Path $rb -Value $k}"), "noté dès la KB");
                Assert.That(Line("if(Test-Path $rb){$reboot=1"), Is.GreaterThan(Line("}catch{$ii=$_.InvocationInfo")).And.LessThan(Line("L \"== fin")), "relu au bilan, après l'erreur");
                Assert.That(Line("Auto Update\\RebootRequired'){$reboot=1}"), Is.GreaterThan(0).And.LessThan(Line("L \"== fin")), "comme la fiche (registre)");
                Assert.That(lines[Line("[void]$one.Add($u)")], Does.StartWith("try{$one=New-Object"), "une KB qui casse reste dans son try");
                Assert.That(run, Does.Not.Contain(".Line.Trim()"), "un .Trim() sur null relance « méthode dans une expression Null »");
                Assert.That(run, Does.Contain("$ii.ScriptLineNumber,\"$($ii.Line)\".Trim()"), "numéro et texte de la ligne");
                Assert.That(PackageUpdateRules.WindowsFailures(["[5/5] KB5127691  Mise à jour  FAILED  0x80131501  Impossible d'appeler une méthode"]).Single().HResult,
                    Is.EqualTo("0x80131501"), "message ajouté après le code, toujours lu");
            });
        }

        void NodeScript_WhenVersion23_ShouldControlArgumentsAndRunAptOrDnfDetachedInTheGuest()
        {
            var script = NodeSshRules.NodeScript();
            Assert.Multiple(() =>
            {
                Assert.That(script, Does.Not.Match("@[A-Z]+@"), "gabarits posés");
                Assert.That(NodeSshRules.PackagesProbe.Split('\n').Where(l => l.TrimStart().StartsWith("pkg_", StringComparison.Ordinal) && l.Contains("='", StringComparison.Ordinal)).Count(),
                    Is.EqualTo(4), "quatre scripts de VM entre apostrophes");
                Assert.That(script, Does.Contain("pkg-update) pkg_arg"));
                Assert.That(script, Does.Contain("pkg-pending) listen_arg"));
                Assert.That(script, Does.Contain("DEBIAN_FRONTEND=noninteractive").And.Contain("--force-confold").And.Contain("--only-upgrade"));
                Assert.That(script, Does.Contain("upgrade --security").And.Contain("dnf needs-restarting").And.Contain("/var/run/reboot-required"));
                Assert.That(script, Does.Contain("systemd-run --unit=\"wilco-paquets-$1\"").And.Contain("setsid sh -c"), "détachée dans la VM");
                Assert.That(script, Does.Contain("qm guest exec \"$g\" --timeout").And.Contain("pct exec \"$g\""));
                Assert.That(script, Does.Contain("case \"$mode:$pkgs\" in pkg:|plus:|all:?*|security:?*|winget:?*) refuse ;; esac"));
            });
        }

        void Commands_WhenVersion25_ShouldBeWiredWithTheirVersionAndOnlyTheUpdateModifies()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(NodeSshRules.PackagesAsciiSince));
                Assert.That(NodeSshRules.Wire(NodeSshCommand.PkgUpdate, "105:all:a1b2c3d4e5f6"), Is.EqualTo("pkg-update 105:all:a1b2c3d4e5f6"));
                Assert.That(NodeSshRules.Wire(NodeSshCommand.PkgStatus), Is.EqualTo("pkg-status"));
                Assert.That(NodeSshRules.Wire(NodeSshCommand.PkgPending), Is.EqualTo("pkg-pending"));
                Assert.That(new[] { NodeSshCommand.PkgStatus, NodeSshCommand.PkgPending }.Select(NodeSshRules.MinVersion), Is.All.EqualTo(NodeSshRules.PackagesAsciiSince), "version 26 : en ASCII");
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.PkgUpdate), Is.EqualTo(NodeSshRules.PackagesAppliancesSince), "version 48 : pfSense, OPNsense et TrueNAS SCALE");
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.PkgUpdate), Is.True, "veto d'armement, audit");
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.PkgStatus), Is.False);
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.PkgPending), Is.False);
            });
        }

        void NodeScript_WhenWindows_ShouldRunWindowsUpdateThroughEncodedPowerShell()
        {
            var script = NodeSshRules.NodeScript();
            var run = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(System.Text.RegularExpressions.Regex.Match(script, "printf '%s' \"([A-Za-z0-9+/=]{200,})\" \\| base64 -d").Groups[1].Value));
            Assert.Multiple(() =>
            {
                Assert.That(script, Does.Contain("if win_guest \"$guest\"; then win_update; else"));
                Assert.That(script, Does.Contain("iconv -f UTF-8 -t UTF-16LE | base64 -w 0"));
                Assert.That(script, Does.Contain("(all|security|pkg|plus|winget)"));
                Assert.That(run, Does.Contain("Microsoft.Update.Session").And.Contain("IsInstalled=0 and IsHidden=0").And.Contain("RebootRequired"));
                Assert.That(NodeSshRules.WindowsRun, Does.Contain(NodeSshRules.CategoryDrivers).And.Contain(NodeSshRules.CategoryUpgrades), "pilotes et mises à niveau écartés");
                Assert.That(System.Text.Encoding.Unicode.GetString(Convert.FromBase64String(NodeSshRules.WindowsPendingEncoded())), Does.Contain("DisableWindowsUpdateAccess"));
            });
        }

        void Arguments_WhenNotAscii_ShouldNeverReachTheGuest()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PackageUpdateRules.UpdateArgument(105, PackageUpdateMode.Package, "a1b2c3d4e5f6", ["libé"]), Is.Null, "paquet accentué refusé");
                Assert.That(PackageUpdateRules.UpdateArgument(105, PackageUpdateMode.Package, "a1b2c3d4e5f6", ["openssl"]), Is.EqualTo("105:pkg:a1b2c3d4e5f6:openssl"));
                Assert.That(PackageUpdateRules.UpdateArgument(105, PackageUpdateMode.All, "é1b2c3d4e5f6", []), Is.Null, "id accentué refusé");
                Assert.That(PackageUpdateRules.StatusArgument(105, "é1b2c3d4e5f6", 0), Is.Null);
                Assert.That(NodeSshRules.NodeScript(), Does.Contain("| LC_ALL=C grep -Eq '^[1-9][0-9]{2,8}:(all|security|pkg|plus|winget)"), "le script refait le contrôle en ASCII");
            });
        }

        void WindowsScripts_WhenVersion28_ShouldWriteTheirOutputInUtf8()
        {
            Assert.Multiple(() =>
            {
                foreach (var script in new[] { NodeSshRules.WindowsPending, NodeSshRules.WindowsStatus })
                    Assert.That(script, Does.Contain("[Text.Encoding]::UTF8.GetBytes(").And.Contain("[Console]::OpenStandardOutput()"), "octets UTF-8 écrits tels quels");
                Assert.That(NodeSshRules.WindowsRun, Does.Contain("[Console]::OutputEncoding=New-Object System.Text.UTF8Encoding $false"), "winget lu en UTF-8");
                Assert.That(NodeSshRules.PackagesProbe, Does.Contain("sh \"$@\" | qm_out"), "même décodage pour Linux");
            });
        }
    }

    /// <summary>
    ///     "Mise  jour", "slection": the Windows VM writes its output as UTF-8, the QEMU agent returns it byte for
    ///     byte (Latin-1); qm_out rebuilds the UTF-8, and leaves a text that is not UTF-8 as is.
    /// </summary>
    [TestCase("Mise \u00c3\u00a0 jour de s\u00c3\u00a9curit\u00c3\u00a9 (x64)\u00c2\u00a0-", "Mise à jour de sécurité (x64)\u00a0-")]
    [TestCase("\u00ef\u00bb\u00bftool=windows", "tool=windows")]
    [TestCase("d\u00e9j\u00e0 lisible", "déjà lisible")]
    [TestCase("ascii", "ascii")]
    public void QmOut_WhenTheAgentReturnsUtf8BytesAsLatin1_ShouldGiveBackTheText(string outData, string expected)
    {
        if (!File.Exists("/usr/bin/python3"))
            Assert.Ignore("python3 absent");
        var python = System.Text.RegularExpressions.Regex.Match(NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal),
            "qm_out\\(\\) \\{ python3 -c '(?<py>[^']*)'; \\}").Groups["py"].Value;
        Assert.That(python, Does.Contain("latin-1"), "qm_out trouvé");
        var start = new ProcessStartInfo("/usr/bin/python3", ["-I", "-c", python])
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8
        };
        using var py = Process.Start(start)!;
        py.StandardInput.Write("{\"exited\":1,\"exitcode\":0,\"out-data\":\"" + outData + "\"}");
        py.StandardInput.Close();
        var output = py.StandardOutput.ReadToEnd();
        var error = py.StandardError.ReadToEnd();
        py.WaitForExit(10_000);
        Assert.Multiple(() =>
        {
            Assert.That(py.ExitCode, Is.Zero, error);
            Assert.That(output, Is.EqualTo(expected));
        });
    }

    // AlmaLinux 9: the needs-restarting binary no longer exists, "dnf needs-restarting -r" replaces it; without it the kernel
    // is compared, and with nothing readable the answer is "?" (never "0"). The VM commands are replaced by dummy scripts.
    [TestCase("dnf", 1, "Core libraries or services have been updated since boot-up:\n  * glibc\n  * kernel\nReboot is required to fully utilize these updates.", "", "", "1|glibc kernel")]
    [TestCase("dnf", 0, "No core libraries or services have been updated since boot-up.\nReboot should not be required.", "", "", "0|")]
    [TestCase("dnf", 1, "No such command: needs-restarting.", "5.14.0-1.el9.x86_64\n5.14.0-2.el9.x86_64", "5.14.0-1.el9.x86_64", "1|kernel-5.14.0-2.el9.x86_64")]
    [TestCase("dnf", 1, "No such command: needs-restarting.", "5.14.0-1.el9.x86_64\n5.14.0-2.el9.x86_64", "5.14.0-2.el9.x86_64", "0|")]
    [TestCase("dnf", 1, "No such command: needs-restarting.", "", "5.14.0-2.el9.x86_64", "?|")]
    [TestCase("dnf", 1, "No such command: needs-restarting.", "5.14.0-1.el9.x86_64", "5.14.0-9.el9.x86_64.rt", "?|")]
    [TestCase("needs-restarting", 1, "Reboot is required to fully utilize these updates.", "", "", "1|")]
    public void RebootCheck_WhenTheGuestIsRpm_ShouldNeverSayNoWithoutHavingRead(string tool, int exit, string output, string kernels, string running, string expected)
    {
        if (!File.Exists("/bin/sh"))
            Assert.Ignore("sh absent");
        var bin = Path.Combine(Path.GetTempPath(), $"wilco-rb-{Guid.NewGuid():N}");
        Directory.CreateDirectory(bin);
        void Stub(string name, string body)
        {
            var path = Path.Combine(bin, name);
            File.WriteAllText(path, "#!/bin/sh\n" + body + "\n");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        try
        {
            foreach (var name in new[] { "needs-restarting", "dnf", "dnf5" })
                Stub(name, name == tool ? $"printf '%s\\n' '{output.Replace("'", "'\\''", StringComparison.Ordinal)}'; exit {exit}" : "echo not found >&2; exit 127");
            Stub("rpm", kernels.Length == 0 ? "exit 1" : $"printf '{kernels}\\n'");
            Stub("uname", $"echo '{running}'");
            var script = NodeSshRules.PackagesRebootCheck.Replace("\r\n", "\n", StringComparison.Ordinal) + "\nrb_check\necho \"$rb|$rbwhy\"\n";
            var start = new ProcessStartInfo("/bin/sh", ["-c", script]) { RedirectStandardOutput = true, RedirectStandardError = true };
            start.Environment["PATH"] = bin + ":/usr/bin:/bin";
            start.Environment["LC_ALL"] = "C";
            using var sh = Process.Start(start)!;
            var result = sh.StandardOutput.ReadToEnd().Trim();
            var error = sh.StandardError.ReadToEnd();
            sh.WaitForExit(20_000);
            Assert.That(result, Is.EqualTo(expected), error);
        }
        finally
        {
            Directory.Delete(bin, true);
        }
    }

    [Test]
    public void NodeScript_WhenVersion23_ShouldStayValidShell()
    {
        if (!File.Exists("/bin/sh"))
            Assert.Ignore("sh absent");
        var path = Path.Combine(Path.GetTempPath(), $"wilco-maint-{Guid.NewGuid():N}.sh");
        File.WriteAllText(path, NodeSshRules.NodeScript());
        try
        {
            using var sh = Process.Start(new ProcessStartInfo("/bin/sh", ["-n", path]) { RedirectStandardError = true })!;
            var error = sh.StandardError.ReadToEnd();
            sh.WaitForExit(10_000);
            Assert.That(sh.ExitCode, Is.Zero, error);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
