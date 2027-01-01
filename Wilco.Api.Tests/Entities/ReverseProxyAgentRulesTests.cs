using System.Diagnostics;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     "Install the write account" of a reverse proxy through the guest agent: identical sudo rules to the help, wilco key
///     replaced (others kept), refusals before and after the launch.
/// </summary>
[TestFixture]
public sealed class ReverseProxyAgentRulesTests
{
    private const string Tag = "0123456789ab";

    private const string Key = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAINEW wilco-maintenance";
    private const string Static = "/etc/traefik/traefik.yml", Dynamic = "/etc/traefik/dynamic", Haproxy = "/etc/haproxy/haproxy.cfg";

    [TestCase("reverse-proxy.md")]
    [TestCase("en/reverse-proxy.md")]
    public void Sudoers_WithTheHelpPaths_ShouldBeExactlyTheRulesOfTheHelp(string page)
    {
        var text = File.ReadAllText(Path.Combine(RepositoryFiles.RepositoryRoot(), "docs", page)).ReplaceLineEndings("\n");
        var placeholder = page.StartsWith("en/", StringComparison.Ordinal) ? "<tag>" : "<étiquette>";

        Assert.Multiple(() =>
        {
            foreach (var kind in new[] { ReverseProxyKind.Traefik, ReverseProxyKind.HaProxy })
                Assert.That(text, Does.Contain("\n" + ReverseProxyAgentRules.Sudoers("wilco", kind, Haproxy, Tag)!.Replace(Tag, placeholder, StringComparison.Ordinal) + "\n"),
                    $"{kind} : l'aide, rien de plus");
            Assert.That(ReverseProxyAgentRules.Sudoers("wilco", ReverseProxyKind.HaProxy, Haproxy, Tag), Is.EqualTo(ReverseProxyAgentRules.Sudoers("wilco", ReverseProxyKind.Traefik, null, Tag)),
                "HAProxy : le même script root, rien de plus");
        });
    }

    [Test]
    public void Sudoers_WhenAPathOrTheAccountIsNotSafe_ShouldBeNull()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ReverseProxyAgentRules.Sudoers("wilco", ReverseProxyKind.Traefik, null, null), Is.Null);
            Assert.That(ReverseProxyAgentRules.Sudoers("wilco", ReverseProxyKind.Traefik, null, "0123456789AB"), Is.Null, "étiquette en minuscules seulement");
            Assert.That(ReverseProxyAgentRules.Sudoers("wilco", ReverseProxyKind.HaProxy, "/etc/../shadow", Tag), Is.Null);
            Assert.That(ReverseProxyAgentRules.Sudoers("root ALL=(ALL) ALL #", ReverseProxyKind.HaProxy, Haproxy, Tag), Is.Null);
            Assert.That(ReverseProxyAgentRules.TraefikHelper(Static, "/etc/traefik/sites.d"), Does.Contain("d='/etc/traefik/sites.d'; s='/etc/traefik/traefik.yml'"),
                "dossier et configuration statique écrits dans le script, entre guillemets simples");
        });
    }

    [Test]
    public void Command_ShouldCheckSudoFirstThenCreateTheAccountThenCheckTheRulesWithVisudo()
    {
        var command = ReverseProxyAgentRules.HaproxyCommand("wilco", Key, Haproxy, Tag)!;
        int At(string part) => command.IndexOf(part, StringComparison.Ordinal);

        Assert.Multiple(() =>
        {
            Assert.That(command[(command.IndexOf('\n', StringComparison.Ordinal) + 1)..], Does.StartWith(ReverseProxyAgentRules.DirectoryGuard("'/etc/haproxy'", "/etc/haproxy")),
                "dossier contrôlé par root d'abord (après la ligne « # 1. »)");
            Assert.That(At("command -v sudo >/dev/null 2>&1 && command -v visudo >/dev/null 2>&1 || exit 43\n"), Is.GreaterThan(At("exit 48")));
            Assert.That(At("groupadd wilco >/dev/null 2>&1\n  useradd -m -g wilco -s /bin/sh -p '*' wilco"), Is.GreaterThan(0));
            Assert.That(At("sudo -H -u wilco sh -c "), Is.GreaterThan(At("useradd")), "la clé est posée par le compte, pas par root dans son dossier");
            Assert.That(At("visudo -cf /etc/sudoers.d/.wilco-proxy-0123456789ab.new"), Is.GreaterThan(At("sudo -H")));
            Assert.That(command, Does.Contain("rm -f /etc/sudoers.d/.wilco-proxy-0123456789ab.new; exit 44;"), "refusée par visudo : rien n'est posé");
            Assert.That(command, Does.EndWith("mv -f /etc/sudoers.d/.wilco-proxy-0123456789ab.new /etc/sudoers.d/wilco-proxy-0123456789ab"));
            Assert.That(command, Does.Contain("umask 0227"), "fichier sudoers en 0440");
            Assert.That(ReverseProxyAgentRules.HaproxyCommand("wilco; id", Key, Haproxy, Tag), Is.Null);
            Assert.That(ReverseProxyAgentRules.HaproxyCommand("wilco", "", Haproxy, Tag), Is.Null);
            Assert.That(ReverseProxyAgentRules.HaproxyCommand("wilco", "ssh-ed25519 AAAA$(id) x", Haproxy, Tag), Is.Null);
            Assert.That(ReverseProxyAgentRules.HaproxyCommand("wilco", Key, null, Tag), Is.Null);
            Assert.That(ReverseProxyAgentRules.SudoersFile(Tag), Is.EqualTo("/etc/sudoers.d/wilco-proxy-0123456789ab"), "un fichier par rôle et par instance");
        });
    }

    [Test]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void KeyScript_WhenAnOldKeyOfWilcoIsThere_ShouldReplaceItAndKeepTheOtherKeys()
    {
        if (OperatingSystem.IsWindows() || !File.Exists("/bin/sh"))
            Assert.Ignore("sh absent");
        var home = Directory.CreateTempSubdirectory("rp-agent-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(home, ".ssh"));
            var keys = Path.Combine(home, ".ssh", "authorized_keys");
            File.WriteAllText(keys, "ssh-rsa AAAAB3OTHER admin@poste\nssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOLD wilco-maintenance\nssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAINEW ancien-nom\n");

            Run(home);
            Run(home);

            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllLines(keys), Is.EqualTo(new[] { "ssh-rsa AAAAB3OTHER admin@poste", $"restrict,command=\"/usr/local/lib/wilco/proxy-{Tag} gate\" {ReverseProxyAgentRules.InstanceKeyLine(Key, Tag)}" }),
                    "même corps retiré, une seule fois la clé (commentaire de l'instance) ; ancienne ligne au seul commentaire commun retirée (clé peut-être supprimée)");
                Assert.That(File.GetUnixFileMode(keys), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
                Assert.That(File.GetUnixFileMode(Path.Combine(home, ".ssh")), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));
            });
        }
        finally
        {
            Directory.Delete(home, true);
        }

        static void Run(string home)
        {
            var start = new ProcessStartInfo("/bin/sh") { RedirectStandardError = true };
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(ReverseProxyAgentRules.KeyScript(Key, Tag)!);
            start.Environment["HOME"] = home;
            using var process = Process.Start(start)!;
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            Assert.That(process.ExitCode, Is.Zero, error);
        }
    }

    [Test]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void ReadCommand_WhenTheAccountIsMissingThenThere_ShouldCreateItOnceAndReplaceOnlyTheLineOfWilco()
    {
        if (OperatingSystem.IsWindows() || !File.Exists("/bin/sh"))
            Assert.Ignore("sh absent");
        var root = Directory.CreateTempSubdirectory("rp-read-").FullName;
        try
        {
            // Fake id, getent, groupadd, useradd, su (the account script run with HOME), setfacl: they record their calls.
            var bin = Directory.CreateDirectory(Path.Combine(root, "bin")).FullName;
            var stubs = new Dictionary<string, string>
            {
                ["id"] = "[ -f \"$T/exists\" ]", ["getent"] = "exit 1", ["groupadd"] = "echo \"groupadd $*\" >> \"$T/log\"",
                ["useradd"] = "echo \"useradd $*\" >> \"$T/log\"; touch \"$T/exists\"", ["setfacl"] = "echo \"setfacl $*\" >> \"$T/log\"",
                // The account's "test -r": true once the right is granted ("readable" file).
                ["su"] = "case \"$4\" in test*) [ -f \"$T/readable\" ];; *) HOME=\"$T/home\" /bin/sh -c \"$4\";; esac"
            };
            foreach (var (name, body) in stubs)
            {
                File.WriteAllText(Path.Combine(bin, name), "#!/bin/sh\n" + body + "\n");
                File.SetUnixFileMode(Path.Combine(bin, name), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            // The /etc/haproxy/ folder of the real command replaced by a test folder (same text elsewhere).
            var folder = Directory.CreateDirectory(Path.Combine(root, "haproxy")).FullName + "/";
            var config = folder + "haproxy.cfg";
            File.WriteAllText(config, "global\n");
            var command = ReverseProxyAgentRules.ReadCommand("wilco-ro", Haproxy, Key, Tag)!.Replace("/etc/haproxy/", folder, StringComparison.Ordinal);
            var keys = Path.Combine(root, "home", ".ssh", "authorized_keys");
            var limited = $"command=\"cat {config}\",restrict {ReverseProxyAgentRules.InstanceKeyLine(Key, Tag)}";

            Run();
            var created = File.ReadAllLines(Path.Combine(root, "log"));
            var first = File.ReadAllLines(keys);
            File.Delete(Path.Combine(root, "log"));
            File.WriteAllText(Path.Combine(root, "readable"), "");
            File.WriteAllText(keys, $"ssh-rsa AAAAB3OTHER admin@poste\ncommand=\"cat {config}\",restrict ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOLD {ReverseProxyAgentRules.InstanceComment("AAAAC3NzaC1lZDI1NTE5AAAAINEW")}\n");
            Run();

            Assert.Multiple(() =>
            {
                Assert.That(created, Is.EqualTo(new[] { "groupadd wilco-ro", "useradd -m -g wilco-ro -s /bin/sh -p * wilco-ro", $"setfacl -m u:wilco-ro:r {config}" }),
                    "compte absent : créé, droit de lire posé");
                Assert.That(first, Is.EqualTo(new[] { limited }), "clé limitée à la lecture");
                Assert.That(File.Exists(Path.Combine(root, "log")), Is.False, "compte présent et fichier lisible : ni useradd, ni setfacl");
                Assert.That(File.ReadAllLines(keys), Is.EqualTo(new[] { "ssh-rsa AAAAB3OTHER admin@poste", limited }), "seule la ligne de wilco remplacée");
            });

            void Run()
            {
                var start = new ProcessStartInfo("/bin/sh") { RedirectStandardError = true };
                start.ArgumentList.Add("-c");
                start.ArgumentList.Add(command);
                start.Environment["T"] = root;
                start.Environment["PATH"] = bin + ":" + Environment.GetEnvironmentVariable("PATH");
                using var process = Process.Start(start)!;
                var error = process.StandardError.ReadToEnd();
                process.WaitForExit();
                Assert.That(process.ExitCode, Is.Zero, error);
            }
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Test]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void RemoveWriteCommand_ShouldRemoveOnlyThisInstanceFilesAndDropOnlyTheKeyOfWilco()
    {
        if (OperatingSystem.IsWindows() || !File.Exists("/bin/sh"))
            Assert.Ignore("sh absent");
        var command = ReverseProxyAgentRules.RemoveWriteCommand("wilco", Key, Tag)!;
        var home = Directory.CreateTempSubdirectory("rp-remove-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(home, ".ssh"));
            var keys = Path.Combine(home, ".ssh", "authorized_keys");
            File.WriteAllText(keys, $"ssh-rsa AAAAB3OTHER admin@poste\n{Key}\n");
            var start = new ProcessStartInfo("/bin/sh") { RedirectStandardError = true };
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(ReverseProxyAgentRules.DropKeyScript(Key, Tag)!);
            start.Environment["HOME"] = home;
            using var process = Process.Start(start)!;
            process.WaitForExit();

            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllLines(keys), Is.EqualTo(new[] { "ssh-rsa AAAAB3OTHER admin@poste" }), "clé de wilco retirée, les autres gardées");
                Assert.That(command.Split('\n')[1], Is.EqualTo("rm -f -- /etc/sudoers.d/wilco-proxy-0123456789ab /etc/sudoers.d/.wilco-proxy-0123456789ab.old " +
                    "/usr/local/lib/wilco/proxy-0123456789ab || exit 1"), "fichiers de l'instance seulement");
                Assert.That(command, Does.Not.Contain("visudo"), "casse RPCD : pas de visudo -c de toute la configuration");
                Assert.That(command[command.IndexOf("id -u wilco", StringComparison.Ordinal)..],
                    Is.EqualTo("id -u wilco >/dev/null 2>&1 || exit 0\nsu -s /bin/sh -c '" + ReverseProxyAgentRules.DropKeyScript(Key, Tag)!.Replace("'", "'\\''", StringComparison.Ordinal) + "' wilco || exit 1"),
                    "compte gardé, sa clé retirée par lui-même");
                Assert.That(command, Does.Not.Contain("userdel").And.Not.Contain("NOPASSWD"));
            });
        }
        finally
        {
            Directory.Delete(home, true);
        }
    }

    /// <summary>RPCA P1 break: a "configuration" path outside /etc/haproxy/ (system secret): neither root command nor sudo rule.</summary>
    [TestCase("/etc/shadow")]
    [TestCase("/root/.ssh/id_ed25519")]
    [TestCase("/etc/sudoers")]
    [TestCase("/etc/haproxy/x.conf")]
    [TestCase("/etc/haproxy//haproxy.cfg")]
    [TestCase("/etc/haproxy/../shadow.cfg")]
    [TestCase("/etc/haproxy/.cfg")]
    [TestCase("/etc/haproxyx/haproxy.cfg")]
    public void ReadCommand_WhenTheConfigPathIsNotACfgFileUnderTheHaproxyFolder_ShouldBeNull(string path)
    {
        Assert.Multiple(() =>
        {
            Assert.That(ReverseProxyAgentRules.ReadCommand("wilco-ro", path, Key, Tag), Is.Null, "commande root");
            Assert.That(ReverseProxyAgentRules.ReadKeyScript(path, Key, Tag), Is.Null, "clé cat");
            Assert.That(ReverseProxyAgentRules.Sudoers("wilco", ReverseProxyKind.HaProxy, path, Tag), Is.Null, "règles sudo de l'écriture");
            Assert.That(ReverseProxyAgentRules.HaproxyHelper(path), Is.Null, "script root de l'écriture");
        });
    }

    /// <summary>Traefik static configuration outside /etc/traefik/: neither sudo rule (cat as root) nor command to paste.</summary>
    [TestCase("/etc/shadow")]
    [TestCase("/etc/traefik/../shadow.yml")]
    [TestCase("/opt/traefik/traefik.yml")]
    [TestCase("/etc/traefik/traefik.cfg")]
    public void Sudoers_WhenTheTraefikStaticConfigIsNotUnderTheTraefikFolder_ShouldBeNull(string path)
    {
        Assert.Multiple(() =>
        {
            Assert.That(ReverseProxyAgentRules.TraefikHelper(path, Dynamic), Is.Null);
            Assert.That(ReverseProxyAgentRules.ManualTraefikCommand("wilco", Key, path, Tag), Is.Null);
        });
    }

    /// <summary>
    ///     RPCA P1 bis break: the real command played (fake id, su, setfacl); the proxy file is a link to a secret outside the folder:
    ///     root stops at the check (code 47, message) before the account, the key and the read right.
    /// </summary>
    [TestCase(true)]
    [TestCase(false)]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void ReadCommand_WhenTheConfigIsALinkOutsideTheFolderOrMissing_ShouldStopBeforeAnyChange(bool link)
    {
        if (OperatingSystem.IsWindows() || !File.Exists("/bin/sh"))
            Assert.Ignore("sh absent");
        var root = Directory.CreateTempSubdirectory("rp-guard-").FullName;
        try
        {
            var bin = Directory.CreateDirectory(Path.Combine(root, "bin")).FullName;
            foreach (var name in new[] { "id", "getent", "groupadd", "useradd", "su", "setfacl" })
            {
                File.WriteAllText(Path.Combine(bin, name), $"#!/bin/sh\necho \"{name} $*\" >> \"$T/log\"\n");
                File.SetUnixFileMode(Path.Combine(bin, name), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            var folder = Directory.CreateDirectory(Path.Combine(root, "haproxy")).FullName + "/";
            var secret = Path.Combine(root, "shadow");
            File.WriteAllText(secret, "root:x\n");
            if (link)
                File.CreateSymbolicLink(folder + "haproxy.cfg", secret);
            var command = ReverseProxyAgentRules.ReadCommand("wilco-ro", Haproxy, Key, Tag)!.Replace("/etc/haproxy/", folder, StringComparison.Ordinal);
            var start = new ProcessStartInfo("/bin/sh") { RedirectStandardError = true };
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(command);
            start.Environment["T"] = root;
            start.Environment["PATH"] = bin + ":" + Environment.GetEnvironmentVariable("PATH");
            using var process = Process.Start(start)!;
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();

            Assert.Multiple(() =>
            {
                Assert.That(process.ExitCode, Is.EqualTo(ReverseProxyAgentRules.PathExit), error);
                Assert.That(File.Exists(Path.Combine(root, "log")), Is.False, "ni compte, ni clé, ni setfacl");
                Assert.That(error, Does.Contain(folder + "haproxy.cfg"), "message lisible");
                Assert.That(ReverseProxyAgentRules.After(ReverseProxyAgentRules.PathExit), Is.EqualTo(ReverseProxyAgentRefusal.PathRefused));
                Assert.That(command.Split('\n')[1], Does.StartWith("wp=$(readlink -f -- "), "contrôle avant tout changement (après la ligne « # 1. »)");
            });
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>RPCA P4 and P4b break: removal by the exact body of the key; a key of another instance (same comment) kept, CRLF and ending without newline kept.</summary>
    [Test]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void DropKeyScript_WhenAnotherWilcoInstanceKeyHasTheSameComment_ShouldKeepItAndDropOnlyTheExactKey()
    {
        if (OperatingSystem.IsWindows() || !File.Exists("/bin/sh"))
            Assert.Ignore("sh absent");
        var home = Directory.CreateTempSubdirectory("rp-drop-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(home, ".ssh"));
            var keys = Path.Combine(home, ".ssh", "authorized_keys");
            const string other = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAILABOINSTANCE wilco-fedcba987654";
            var body = Key.Split(' ')[1];
            File.WriteAllText(keys, $"ssh-rsa AAAAB3OTHER admin@poste\r\n{other}\r\n{Key}\r\ncommand=\"cat /etc/haproxy/haproxy.cfg\",restrict ssh-ed25519 {body}\r\nssh-ed25519 AAAAC3ADMIN2 ops");
            var start = new ProcessStartInfo("/bin/sh") { RedirectStandardError = true };
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(ReverseProxyAgentRules.DropKeyScript(Key, Tag)!);
            start.Environment["HOME"] = home;
            using var process = Process.Start(start)!;
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();

            Assert.That(process.ExitCode, Is.Zero, error);
            Assert.That(File.ReadAllText(keys), Is.EqualTo($"ssh-rsa AAAAB3OTHER admin@poste\r\n{other}\r\nssh-ed25519 AAAAC3ADMIN2 ops\n"));
        }
        finally
        {
            Directory.Delete(home, true);
        }
    }

    [Test]
    public void ReadWriteCommand_ShouldBeTheReadPartThenTheWriteAccountAndCode46NameTheReadAccount()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ReverseProxyAgentRules.ReadWriteCommand("wilco-ro", Haproxy, "wilco", Key, Tag),
                Is.EqualTo(ReverseProxyAgentRules.ReadCommand("wilco-ro", Haproxy, Key, Tag) + "\n" + System.Text.RegularExpressions.Regex.Replace(
                    ReverseProxyAgentRules.HaproxyCommand("wilco", Key, Haproxy, Tag)!, @"(?m)^# (\d+)\. ", m => $"# {int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) + 4}. ")),
                "la lecture (4 temps) puis l'écriture, numéros suivis");
            Assert.That(ReverseProxyAgentRules.ReadCommand("wilco-ro", "/etc/x;id", Key, Tag), Is.Null, "chemin pas sûr");
            Assert.That(ReverseProxyAgentRules.After(46), Is.EqualTo(ReverseProxyAgentRefusal.ReadFailed));
            Assert.That(ReverseProxyAgentRules.Reason(ReverseProxyAgentRefusal.ReadFailed, "p", "vm-1", "wilco-ro", Haproxy), Does.Contain("wilco-ro").And.Contain(Haproxy));
        });
    }

    [Test]
    public void ManualCommand_ShouldBeTheCommandOfTheAgentInAOneShotRootShellWithoutAnySecret()
    {
        var auto = ReverseProxyAgentRules.HaproxyCommand("wilco", Key, Haproxy, Tag)!;
        var manual = ReverseProxyAgentRules.Manual(ReverseProxyAgentRules.HaproxyCommand("wilco", Key, Haproxy, Tag))!;
        var other = ReverseProxyAgentRules.Manual(ReverseProxyAgentRules.TraefikCommand("proxyw", Key, Static, Dynamic, Tag))!;

        Assert.Multiple(() =>
        {
            Assert.That(Pasted(manual), Is.EqualTo(auto), "un seul générateur : la commande de l'agent, recopiée telle quelle");
            Assert.That(manual, Does.StartWith("sh -c \"$(cat <<'").And.EndWith("&& echo OK || echo \"KO ($?)\""), "ses exit ne ferment pas le terminal");
            Assert.That(manual, Does.Contain("visudo -cf /etc/sudoers.d/.wilco-proxy-0123456789ab.new").And.Contain("mv -f /etc/sudoers.d/.wilco-proxy-0123456789ab.new /etc/sudoers.d/wilco-proxy-0123456789ab"),
                "règles vérifiées par visudo avant d'être mises en place");
            Assert.That(manual, Does.Contain("id -u wilco >/dev/null 2>&1 ||").And.Contain("groupadd wilco"), "compte et groupe créés seulement s'ils manquent");
            Assert.That(manual, Does.Contain(Key.Split(' ')[1]).And.Not.Contain("PRIVATE"), "la clé publique seulement");
            Assert.That(other, Does.Contain("groupadd proxyw").And.Contain("sudo -H -u proxyw").And.Contain("proxyw ALL=(root) NOPASSWD: ").And.Not.Contain("wilco ALL="),
                "compte et groupe du réglage");
            Assert.That(ReverseProxyAgentRules.Manual(ReverseProxyAgentRules.HaproxyCommand("wilco; id", Key, Haproxy, Tag)), Is.Null);
            Assert.That(ReverseProxyAgentRules.Manual(ReverseProxyAgentRules.HaproxyCommand("wilco", "", Haproxy, Tag)), Is.Null);
            Assert.That(ReverseProxyAgentRules.Manual(ReverseProxyAgentRules.TraefikCommand("wilco", Key, Static, "/etc/cron.d", Tag)), Is.Null);
        });
    }

    private const string YamlWithFolder = "entryPoints:\n  web:\n    address: ':80'\nproviders:\n  docker: {}\n  file:\n    directory: \"/etc/traefik/sites.d/\"   # sites\n    watch: true\n";

    /// <summary>Runs the folder reading step (the shell of the command to paste) on a configuration file, then "suite" if it did not stop.</summary>
    private static (string Output, string Error, int Exit) RunDirectoryStep(string fileName, string? content)
    {
        if (OperatingSystem.IsWindows() || !File.Exists("/bin/sh"))
            Assert.Ignore("sh absent");
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var path = Path.Combine(folder, fileName);
            if (content is not null)
                File.WriteAllText(path, content);
            var start = new ProcessStartInfo("/bin/sh") { RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(ReverseProxyAgentRules.DirectoryStep(path) + "printf '%s' \"$wd\"; echo; echo suite");
            using var process = Process.Start(start)!;
            var (output, error) = (process.StandardOutput.ReadToEnd(), process.StandardError.ReadToEnd());
            process.WaitForExit();
            return (output.Replace(path, "/conf/x", StringComparison.Ordinal), error.Replace(path, "/conf/x", StringComparison.Ordinal), process.ExitCode);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [TestCase("traefik.yml", YamlWithFolder)]
    [TestCase("traefik.yaml", YamlWithFolder)]
    public void DirectoryStep_WhenTheStaticConfigHasTheFileFolder_ShouldBuildTheSameRuleAsTheGenerator(string fileName, string content)
    {
        var (output, error, exit) = RunDirectoryStep(fileName, content);
        var manual = ReverseProxyAgentRules.ManualTraefikCommand("wilco", Key, "/etc/traefik/" + fileName, Tag)!;
        var auto = ReverseProxyAgentRules.TraefikHelper("/etc/traefik/" + fileName, "/etc/traefik/sites.d")!;
        var inner = Pasted(manual);

        Assert.Multiple(() =>
        {
            Assert.That(exit, Is.Zero, error);
            Assert.That(output, Is.EqualTo("/etc/traefik/sites.d\nsuite\n"), "dossier lu dans le fichier, « / » final ôté");
            Assert.That(manual, Does.Contain("sed -i \"s|@DIR@|$wd|g\"").And.Contain(ReverseProxyAgentRules.Sudoers("wilco", ReverseProxyKind.Traefik, null, Tag)),
                "même règle et même script que par l'agent, le dossier lu mis à la place du jeton");
            Assert.That(auto.Select(l => l.Replace("/etc/traefik/sites.d", "@DIR@", StringComparison.Ordinal)).Where(l => !inner.Contains("  '" + l.Replace("'", "'\\''", StringComparison.Ordinal) + "'", StringComparison.Ordinal)),
                Is.Empty, "chaque ligne du script, dossier remplacé par le jeton");
        });
    }

    [TestCase("traefik.yml", "entryPoints:\n  web:\n    address: ':80'\nproviders:\n  file:\n    filename: /etc/traefik/one.yml\n")]
    [TestCase("traefik.yml", "providers:\n  file:\n    directory: ../x\n")]
    [TestCase("traefik.yml", "providers:\n  docker:\n    directory: /etc/other\n")]
    [TestCase("traefik.yml", "providers:\n  file:\n    directory: /etc/logrotate.d\n")]
    [TestCase("traefik.yml", "providers:\n  file:\n    directory: /opt/traefik/dynamic\n")]
    [TestCase("traefik.yml", "providers:\n  file:\n    directory: //\n")]
    [TestCase("traefik.yml", "providers:\n  file:\n    directory: /etc/traefik//x\n")]
    [TestCase("traefik.yml", null)]
    public void DirectoryStep_WhenNoFileFolderIsFound_ShouldStopWithAMessageBeforeAnyChange(string fileName, string? content)
    {
        var (output, error, exit) = RunDirectoryStep(fileName, content);

        Assert.Multiple(() =>
        {
            Assert.That(exit, Is.EqualTo(ReverseProxyAgentRules.NoDirectoryExit));
            Assert.That(output, Is.Empty, "rien après l'arrêt : ni règle, ni « suite »");
            Assert.That(error, Does.Contain("providers.file.directory").And.Contain("/conf/x").And.Contain("Rien n'a été changé"));
        });
    }

    [Test]
    public void ManualTraefikCommand_ShouldReadTheFolderFirstThenDoTheSameAsTheCommandOfTheAgent()
    {
        var manual = ReverseProxyAgentRules.ManualTraefikCommand("wilco", Key, Static, Tag)!;
        var haproxy = ReverseProxyAgentRules.Manual(ReverseProxyAgentRules.HaproxyCommand("wilco", Key, Haproxy, Tag))!;
        int At(string part) => manual.IndexOf(part, StringComparison.Ordinal);

        Assert.Multiple(() =>
        {
            Assert.That(Pasted(manual).Split('\n')[1], Does.StartWith("wf="), "le dossier est lu avant tout le reste");
            Assert.That(At("exit 45"), Is.LessThan(At("command -v sudo")));
            Assert.That(At("command -v sudo"), Is.LessThan(At("groupadd wilco")));
            Assert.That(manual, Does.Contain("visudo -cf /etc/sudoers.d/.wilco-proxy-0123456789ab.new").And.Contain("mv -f /etc/sudoers.d/.wilco-proxy-0123456789ab.new /etc/sudoers.d/wilco-proxy-0123456789ab").And.Contain(Key.Split(' ')[1]));
            Assert.That(At("exit 48"), Is.GreaterThan(At("exit 45")).And.LessThan(At("command -v sudo")), "dossier lu, puis contrôlé par root, avant tout changement");
            Assert.That(manual, Does.Not.Contain("/etc/traefik/dynamic"), "aucun dossier venu d'un réglage");
            Assert.That(Pasted(haproxy).Split('\n')[1], Is.EqualTo("wguard() {"), "HAProxy : dossier du fichier contrôlé d'abord");
            Assert.That(ReverseProxyAgentRules.ManualTraefikCommand("wilco; id", Key, Static, Tag), Is.Null);
            Assert.That(ReverseProxyAgentRules.ManualTraefikCommand("wilco", "", Static, Tag), Is.Null);
            Assert.That(ReverseProxyAgentRules.ManualTraefikCommand("wilco", Key, "/etc/../shadow", Tag), Is.Null);
        });
    }

    [Test]
    public void RootOneShot_WhenRunByASh_ShouldKeepTheCommandVerbatimSayOkOrKoAndNeverExitTheCaller()
    {
        if (OperatingSystem.IsWindows() || !File.Exists("/bin/sh"))
            Assert.Ignore("sh absent");
        Assert.Multiple(() =>
        {
            Assert.That(Shell(DockerAgentRules.RootOneShot("printf '%s' 'a b'; true")), Is.EqualTo("a bOK"));
            Assert.That(Shell(DockerAgentRules.RootOneShot("exit 44")), Is.EqualTo("KO (44)"));
            Assert.That(Shell(DockerAgentRules.RootOneShot("exit 42") + "; echo suite"), Is.EqualTo("KO (42)\nsuite"), "le shell de l'administrateur continue");
            Assert.That(Shell(DockerAgentRules.ManualCommand(DockerAccessStep.ReadWrite, "wilco", Key, Tag)!.Replace("sh -c \"$(cat", "sh -n -c \"$(cat", StringComparison.Ordinal).Split(" && echo OK")[0]), Is.Empty, "syntaxe valide");
            Assert.That(Shell(ReverseProxyAgentRules.ManualTraefikCommand("wilco", Key, Static, Tag)!.Replace("sh -c \"$(cat", "sh -n -c \"$(cat", StringComparison.Ordinal).Split(" && echo OK")[0]), Is.Empty,
                "Traefik à coller (script root compris) : syntaxe valide");
        });

        static string Shell(string script)
        {
            var start = new ProcessStartInfo("/bin/sh") { RedirectStandardOutput = true };
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(script);
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEnd().TrimEnd();
            process.WaitForExit();
            return output;
        }
    }

    /// <summary>The script copied into the command to paste (between the header and the end line); empty if it is not there as is.</summary>
    private static string Pasted(string manual)
    {
        const string head = "sh -c \"$(cat <<'" + ReverseProxyAgentRules.PasteEnd + "'\n";
        var end = "\n" + ReverseProxyAgentRules.PasteEnd + "\n)\" && echo OK || echo \"KO ($?)\"";
        return manual.StartsWith(head, StringComparison.Ordinal) && manual.EndsWith(end, StringComparison.Ordinal) ? manual[head.Length..^end.Length] : "";
    }

    /// <summary>
    ///     "Unreadable command" break: shown, run and pasted are a single text. For each level, the script shown
    ///     (probe command, <see cref="ReverseProxyAgentRules.JoinParts" />) is the exact sequence of the commands the agent runs, and
    ///     the command to paste contains it byte for byte; one instruction per line, each step preceded by "# n.".
    /// </summary>
    [Test]
    public void Scripts_ShouldBeShownRunAndPastedByteForByteWithOneCommentedStepPerBlock()
    {
        var levels = new Dictionary<string, IReadOnlyList<string>>
        {
            ["lecture"] = [ReverseProxyAgentRules.ReadCommand("wilco-ro", Haproxy, Key, Tag)!],
            ["écriture"] = ReverseProxyAgentRules.HaproxyParts("wilco", Key, Haproxy, Tag)!,
            ["les deux"] = ReverseProxyAgentRules.ReadWriteParts("wilco-ro", Haproxy, "wilco", Key, Tag)!,
            ["traefik"] = ReverseProxyAgentRules.TraefikParts("wilco", Key, Static, Dynamic, Tag)!,
            ["retrait"] = [ReverseProxyAgentRules.RemoveWriteCommand("wilco", Key, Tag)!]
        };
        var shown = new Dictionary<string, string?>
        {
            ["lecture"] = ReverseProxyAgentRules.ReadCommand("wilco-ro", Haproxy, Key, Tag),
            ["écriture"] = ReverseProxyAgentRules.HaproxyCommand("wilco", Key, Haproxy, Tag),
            ["les deux"] = ReverseProxyAgentRules.ReadWriteCommand("wilco-ro", Haproxy, "wilco", Key, Tag),
            ["traefik"] = ReverseProxyAgentRules.TraefikCommand("wilco", Key, Static, Dynamic, Tag),
            ["retrait"] = ReverseProxyAgentRules.RemoveWriteCommand("wilco", Key, Tag)
        };

        Assert.Multiple(() =>
        {
            foreach (var (level, parts) in levels)
            {
                var script = ReverseProxyAgentRules.JoinParts(parts);
                Assert.That(shown[level], Is.EqualTo(script), $"{level} : montré = lancé par l'agent");
                Assert.That(Pasted(ReverseProxyAgentRules.Manual(script)!), Is.EqualTo(script), $"{level} : collé = montré");
                Assert.That(parts.All(p => p.StartsWith("# ", StringComparison.Ordinal)), $"{level} : chaque commande de l'agent commence par son temps commenté");
                var steps = script.Split('\n').Where(l => l.StartsWith("# ", StringComparison.Ordinal) && char.IsAsciiDigit(l[2])).Select(l => l[2..l.IndexOf('.', StringComparison.Ordinal)]).ToList();
                Assert.That(steps, Is.EqualTo(Enumerable.Range(1, steps.Count).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture))), $"{level} : temps numérotés de 1 à n");
                Assert.That(steps, Has.Count.GreaterThanOrEqualTo(2), level);
                var longest = script.Split('\n').Where(l => !l.StartsWith("  '", StringComparison.Ordinal) && !l.StartsWith("su ", StringComparison.Ordinal)
                                                           && !l.StartsWith("sudo ", StringComparison.Ordinal) && !l.StartsWith("wd=$(awk", StringComparison.Ordinal)).MaxBy(l => l.Length)!;
                Assert.That(longest.Length, Is.LessThan(200), $"{level} : une instruction par ligne (seuls le texte du script root, la clé posée par le compte et l'awk restent longs) : {longest}");
            }

            Assert.That(ReverseProxyAgentRules.ReadCommand("wilco-ro", Haproxy, Key, Tag), Does.StartWith("# 1. ").And.Contain("\n# 2. ").And.Contain("\n# 3. ").And.Contain("\n# 4. "));
            Assert.That(ReverseProxyAgentRules.Manual("x\n" + ReverseProxyAgentRules.PasteEnd + "\ny"), Is.Null, "une ligne de fin dans le script : rien à coller");
        });
    }

    /// <summary>The command to paste, run by a sh: the script as is ("$", "!", quotes, comments), "OK" or "KO (code)", the administrator's shell goes on.</summary>
    [Test]
    public void Manual_WhenRunByASh_ShouldRunTheScriptVerbatimAndNeverExitTheCaller()
    {
        if (OperatingSystem.IsWindows() || !File.Exists("/bin/sh"))
            Assert.Ignore("sh absent");
        var script = "# 1. Écrire l'essai (s'il manque)\nx='a b'; case $x in [!0-9]*) printf '%s' \"$x!\" ;; esac\n# 2. Sortir\nexit 44";
        var start = new ProcessStartInfo("/bin/sh") { RedirectStandardOutput = true };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add(ReverseProxyAgentRules.Manual(script) + "; echo suite");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd().TrimEnd();
        process.WaitForExit();

        Assert.That(output, Is.EqualTo("a b!KO (44)\nsuite"));
    }

    [Test]
    public void DockerManualCommand_ShouldBeTheCommandOfTheAgentInAOneShotRootShell()
    {
        var auto = DockerAgentRules.Command(DockerAccessStep.ReadWrite, "wilco", Key, Tag)!;
        var manual = DockerAgentRules.ManualCommand(DockerAccessStep.ReadWrite, "wilco", Key, Tag)!;
        Assert.Multiple(() =>
        {
            Assert.That(Pasted(manual), Is.EqualTo(auto), "collé = lancé, octet pour octet");
            Assert.That(manual, Does.Contain("groupadd wilco").And.Contain("usermod -aG docker wilco").And.Contain(Key.Split(' ')[1]), "compte et groupe créés, groupe docker, clé publique");
            Assert.That(DockerAgentRules.ManualCommand(DockerAccessStep.ReadWrite, "wilco; id", Key, Tag), Is.Null);
            Assert.That(DockerAgentRules.ManualCommand(DockerAccessStep.ReadWrite, "wilco", "", Tag), Is.Null);
        });
    }

    [Test]
    public void Reason_ForEachRefusalWhereTheCommandIsOffered_ShouldSayItsOwnPlainSentence()
    {
        var proxy = new[] { ReverseProxyAgentRefusal.NoVm, ReverseProxyAgentRefusal.NotVm, ReverseProxyAgentRefusal.Stopped, ReverseProxyAgentRefusal.AgentSilent }
            .Select(r => ReverseProxyAgentRules.Reason(r, "rp", "vm-proxy", "wilco")!).ToArray();
        var docker = new[] { DockerAgentRefusal.NotVm, DockerAgentRefusal.Stopped, DockerAgentRefusal.AgentSilent }
            .Select(r => DockerAgentRules.Reason(r, "vm-docker", "wilco")!).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(proxy.Distinct(), Has.Exactly(4).Items, "une phrase par cas");
            Assert.That(docker.Distinct(), Has.Exactly(3).Items);
            Assert.That(proxy[0], Does.Contain("rp").And.Contain("ne trouve aucune VM à cette adresse").And.Contain("pas d'agent QEMU invité possible"));
            Assert.That(proxy[1], Does.Contain("conteneur").And.Contain("sans agent QEMU invité"));
            Assert.That(proxy[2], Does.Contain("vm-proxy est arrêtée"));
            Assert.That(proxy[3], Does.Contain("vm-proxy n'a pas d'agent QEMU invité qui répond").And.Contain("qemu-guest-agent").And.Contain("tout seul"));
            Assert.That(docker[1], Does.Contain("vm-docker est arrêtée"));
            Assert.That(docker[2], Does.Contain("vm-docker n'a pas d'agent QEMU invité qui répond").And.Contain("qemu-guest-agent"));
            Assert.That(proxy.Concat(docker), Has.None.Contain("…").And.None.Contain("à la main"));
        });
    }

    [Test]
    public void CanPaste_ShouldBeOfferedForTheRefusalsOfTheAgentAndNotWhenAutoWorksOrForWindows()
    {
        var offered = Enum.GetValues<ReverseProxyAgentRefusal>().Where(ReverseProxyAgentRules.CanPaste).ToArray();
        Assert.That(offered, Is.EquivalentTo(new[]
            { ReverseProxyAgentRefusal.NoVm, ReverseProxyAgentRefusal.NotVm, ReverseProxyAgentRefusal.Stopped, ReverseProxyAgentRefusal.AgentSilent }));
    }

    [Test]
    public void Before_And_After_ShouldGiveTheDockerRefusalsWithTheProxyWording()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ReverseProxyAgentRules.Before(false, GuestType.Qemu, false, true, true, false), Is.EqualTo(ReverseProxyAgentRefusal.NoVm));
            Assert.That(ReverseProxyAgentRules.Before(true, GuestType.Lxc, false, true, true, false), Is.EqualTo(ReverseProxyAgentRefusal.NotVm));
            Assert.That(ReverseProxyAgentRules.Before(true, GuestType.Qemu, false, false, false, false), Is.EqualTo(ReverseProxyAgentRefusal.Stopped));
            Assert.That(ReverseProxyAgentRules.Before(true, GuestType.Qemu, false, true, false, false), Is.EqualTo(ReverseProxyAgentRefusal.AgentSilent));
            Assert.That(ReverseProxyAgentRules.Before(true, GuestType.Qemu, false, true, true, true), Is.EqualTo(ReverseProxyAgentRefusal.Windows));
            Assert.That(ReverseProxyAgentRules.Before(true, GuestType.Qemu, false, true, true, false), Is.EqualTo(ReverseProxyAgentRefusal.None));
            Assert.That(new[] { 0, 42, 43, 44, 1 }.Select(c => ReverseProxyAgentRules.After(c)), Is.EqualTo(new[]
            {
                ReverseProxyAgentRefusal.None, ReverseProxyAgentRefusal.NoAccount, ReverseProxyAgentRefusal.NoSudo, ReverseProxyAgentRefusal.SudoRejected,
                ReverseProxyAgentRefusal.Failed
            }));
            Assert.That(ReverseProxyAgentRules.Reason(ReverseProxyAgentRefusal.NoAccount, "rp", "vm-proxy", "wilco"), Does.Contain("vm-proxy").And.Contain("wilco"));
            Assert.That(ReverseProxyAgentRules.Reason(ReverseProxyAgentRefusal.NoVm, "Traefik public", "", "wilco"), Does.Contain("Traefik public"));
            Assert.That(ReverseProxyAgentRules.Reason(ReverseProxyAgentRefusal.None, "rp", "vm", "u"), Is.Null);
        });
    }
}
