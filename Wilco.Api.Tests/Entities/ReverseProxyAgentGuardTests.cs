using System.Diagnostics;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     RPCB break (B1, B1b, B1c, B2, B2b, B5): Traefik folder bounded to /etc/traefik/ and checked by root before any sudo rule,
///     writing of a site's temporary file without following a planted link, key specific to each wilco instance, TOML refused.
/// </summary>
[TestFixture]
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class ReverseProxyAgentGuardTests
{
    private const string Tag = "0123456789ab", TagB = "fedcba987654";

    private const string Static = "/etc/traefik/traefik.yml";
    private const string KeyA = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAINEWKEY wilco-maintenance";
    private const string KeyB = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAILABOINSTANCE wilco-maintenance";

    [TestCase("/etc/logrotate.d")]
    [TestCase("/etc/cron.d")]
    [TestCase("/opt/traefik/dynamic")]
    [TestCase("//")]
    [TestCase("/etc/traefik//dynamic")]
    [TestCase("/etc/traefik/./dynamic")]
    [TestCase("/etc/traefikx")]
    public void Sudoers_WhenTheTraefikFolderIsOutsideEtcTraefik_ShouldBeNullEverywhere(string directory)
    {
        Assert.Multiple(() =>
        {
            Assert.That(ReverseProxyAgentRules.TraefikHelper(Static, directory), Is.Null, "script root hors de Traefik");
            Assert.That(ReverseProxyAgentRules.TraefikCommand("wilco", KeyA, Static, directory, Tag), Is.Null);
            Assert.That(ReverseProxyEditRules.TraefikDirectory($"providers:\n  file:\n    directory: {directory}\n"), Is.Null, "dossier lu par le serveur : refusé aussi");
        });
    }

    [TestCase("/etc/traefik")]
    [TestCase("/etc/traefik/dynamic/")]
    public void Sudoers_WhenTheTraefikFolderIsUnderEtcTraefik_ShouldBeGiven(string directory) =>
        Assert.That(ReverseProxyAgentRules.TraefikCommand("wilco", KeyA, Static, directory, Tag)!.Split('\n', 2)[1],
            Does.StartWith(ReverseProxyAgentRules.DirectoryGuard($"'{directory.TrimEnd('/')}'", "/etc/traefik")), "dossier contrôlé par root avant tout changement");

    [Test]
    public void DirectoryGuard_WhenTheFolderAndItsParentsAreRootOnly_ShouldGoOn()
    {
        var (output, exit) = Sh(ReverseProxyAgentRules.DirectoryGuard("'/usr/share'", "/usr") + "echo suite");
        Assert.That((exit, output), Is.EqualTo((0, "suite\n")));
    }

    [Test]
    public void DirectoryGuard_WhenTheFolderIsWritableByAnotherAccountALinkOrOutsideTheBound_ShouldExit48BeforeAnyChange()
    {
        var root = Directory.CreateTempSubdirectory("rp-guard-dir-").FullName;
        try
        {
            var open = Directory.CreateDirectory(Path.Combine(root, "dynamic")).FullName;
            var link = Path.Combine(root, "link");
            Directory.CreateSymbolicLink(link, "/usr/share");
            var cases = new[]
            {
                (Dir: open, Bound: root), // non-root account owner (and /tmp in 1777 among the parents)
                (Dir: link, Bound: root), // link to a root folder: readlink -f differs
                (Dir: "/usr/share/../share", Bound: "/usr"), // non-normalized path
                (Dir: "/usr/share", Bound: "/etc/traefik") // outside the bound
            };
            foreach (var (dir, bound) in cases)
            {
                var (output, exit) = Sh(ReverseProxyAgentRules.DirectoryGuard($"'{dir}'", bound) + "echo suite");
                Assert.That((exit, output), Is.EqualTo((ReverseProxyAgentRules.DirectoryExit, "")), dir);
            }

            Assert.Multiple(() =>
            {
                Assert.That(ReverseProxyAgentRules.After(ReverseProxyAgentRules.DirectoryExit), Is.EqualTo(ReverseProxyAgentRefusal.DirectoryUnsafe));
                Assert.That(ReverseProxyAgentRules.Reason(ReverseProxyAgentRefusal.DirectoryUnsafe, "p", "vm-1", "wilco"), Does.Contain("vm-1").And.Contain("/etc/traefik/"));
                Assert.That(ReverseProxyAgentRules.CanPaste(ReverseProxyAgentRefusal.DirectoryUnsafe), Is.False);
            });
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Test]
    public void ManualTraefikCommand_WhenTheStaticConfigNamesAFolderOutsideEtcTraefik_ShouldStopBeforeAnyChange()
    {
        var root = Directory.CreateTempSubdirectory("rp-ds-").FullName;
        try
        {
            var cfg = Path.Combine(root, "traefik.yml");
            File.WriteAllText(cfg, "providers:\n  file:\n    directory: /etc/logrotate.d\n");
            var (output, exit) = Sh(ReverseProxyAgentRules.DirectoryStep(cfg) + "printf '%s' \"$wd\"");
            Assert.That((exit, output), Is.EqualTo((ReverseProxyAgentRules.NoDirectoryExit, "")), "script root du collage jamais ouvert sur /etc/logrotate.d");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>RPCC C2, C3 break: the sudo rule is a single exact command, the instance's root script (Traefik like HAProxy), without wildcard or /dev/stdin.</summary>
    [Test]
    public void Sudoers_ShouldBeExactCommandsWithoutWildcardStdinOrMoveIntoADirectory()
    {
        var traefik = ReverseProxyAgentRules.Sudoers("wilco", ReverseProxyKind.Traefik, null, Tag)!;
        var haproxy = ReverseProxyAgentRules.Sudoers("wilco", ReverseProxyKind.HaProxy, "/etc/haproxy/haproxy.cfg", Tag)!;
        var helper = string.Join('\n', ReverseProxyAgentRules.TraefikHelper(Static, "/etc/traefik/dynamic")!);

        Assert.Multiple(() =>
        {
            Assert.That(traefik, Is.EqualTo("wilco ALL=(root) NOPASSWD: /usr/local/lib/wilco/proxy-0123456789ab"), "le seul script root de l'instance");
            foreach (var rule in new[] { traefik, haproxy })
                Assert.That(rule, Does.Not.Contain("/dev/stdin").And.Not.Contain("/proc/").And.Not.Contain("^").And.Not.Contain("*").And.Not.Contain("install"),
                    "aucun joker, aucune source ouverte par root");
            Assert.That(haproxy, Is.EqualTo(traefik), "HAProxy : le même script root de l'instance, rechargement compris");
            Assert.That(string.Join('\n', ReverseProxyAgentRules.HaproxyHelper("/etc/haproxy/haproxy.cfg")!), Does.Not.Contain("/dev/stdin").And.Not.Contain("/proc/self")
                .And.Contain("mv -fT -- \"$n\" \"$c\"").And.Contain("cp -p -- \"$c\" \"$n\" || exit 1; head -c 1048577 > \"$n\"").And.Contain("reload && exit 0;"));
            Assert.That(helper, Does.Not.Contain("/dev/stdin").And.Not.Contain("/proc/").And.Contain("mv -fT -- \"$t\" \"$f\"").And.Contain("head -c 1048577 > \"$t\""),
                "contenu lu sur l'entrée par read(), jamais dans un dossier");
            Assert.That(ReverseProxyAgentRules.Sudoers("wilco", ReverseProxyKind.Traefik, null, "../x"), Is.Null, "étiquette sûre seulement");
        });
    }

    /// <summary>The root script refuses any call other than static, or read|put|rm and a site key, even before checking the folder.</summary>
    [TestCase]
    [TestCase("static", "x")]
    [TestCase("read")]
    [TestCase("put", "../x")]
    [TestCase("put", "a/b")]
    [TestCase("put", "A")]
    [TestCase("put", "-f")]
    [TestCase("put", "_a")]
    [TestCase("put", "a\nb")]
    [TestCase("put", "a b")]
    [TestCase("put", "a", "b")]
    [TestCase("put", "")]
    [TestCase("cp", "a")]
    [TestCase("cat", "/etc/shadow")]
    public void Helper_WhenTheArgumentsAreNotExact_ShouldExitWithCode2(params string[] args)
    {
        var (_, _, exit) = RunHelper(ReverseProxyAgentRules.TraefikHelper(Static, "/etc/traefik/dynamic")!, null, args);
        Assert.That(exit, Is.EqualTo(2));
    }

    [Test]
    public void Helper_WhenTheSiteKeyIsTooLongOrValid_ShouldRefuseOnlyTheTooLongOne()
    {
        var helper = ReverseProxyAgentRules.TraefikHelper(Static, "/etc/traefik/dynamic")!;
        Assert.Multiple(() =>
        {
            Assert.That(RunHelper(helper, null, "put", "a" + new string('b', ReverseProxySiteValidator.SiteKeyMax)).Exit, Is.EqualTo(2), "201 caractères");
            Assert.That(RunHelper(helper, null, "put", new string('b', ReverseProxySiteValidator.SiteKeyMax)).Exit, Is.Not.EqualTo(2), "200 caractères : passe au contrôle du dossier");
            Assert.That(RunHelper(helper, null, "read", "status_example_com").Exit, Is.Not.EqualTo(2), "clé valide : passe au contrôle du dossier");
            Assert.That(RunHelper(helper, null, "static").Exit, Is.Not.EqualTo(2));
        });
    }

    /// <summary>
    ///     RPCC C3 break (mv proof): in a working folder (folder check removed: the test is not root), a target that is a link
    ///     to a folder is replaced (nothing goes into the folder), a planted temporary file is not followed, a read on a link is refused,
    ///     a removal takes away the link without touching its target.
    /// </summary>
    [Test]
    public void Helper_WhenLinksArePlantedInTheFolder_ShouldNeverFollowThem()
    {
        var root = Directory.CreateTempSubdirectory("rp-helper-").FullName;
        try
        {
            var dir = Directory.CreateDirectory(Path.Combine(root, "dynamic")).FullName;
            var elsewhere = Directory.CreateDirectory(Path.Combine(root, "elsewhere")).FullName;
            var secret = Path.Combine(root, "secret");
            File.WriteAllText(secret, "SECRET\n");
            var helper = Harness(dir, Path.Combine(dir, "static.yml"));
            File.CreateSymbolicLink(Path.Combine(dir, "wilco-site-b.yml"), elsewhere);
            File.CreateSymbolicLink(Path.Combine(dir, ".wilco-site-c.yml.tmp"), secret);
            File.CreateSymbolicLink(Path.Combine(dir, "wilco-site-d.yml"), secret);
            File.CreateSymbolicLink(Path.Combine(dir, "wilco-site-e.yml"), secret);
            File.CreateSymbolicLink(Path.Combine(dir, "static.yml"), secret);

            var put = RunHelper(helper, "http: {}\n", "put", "a");
            var intoDir = RunHelper(helper, "B\n", "put", "b");
            var planted = RunHelper(helper, "C\n", "put", "c");
            var readLink = RunHelper(helper, null, "read", "d");
            var staticLink = RunHelper(helper, null, "static");
            var missing = RunHelper(helper, null, "read", "zz");
            var removed = RunHelper(helper, null, "rm", "e");

            Assert.Multiple(() =>
            {
                Assert.That((put.Exit, File.ReadAllText(Path.Combine(dir, "wilco-site-a.yml"))), Is.EqualTo((0, "http: {}\n")));
                Assert.That(File.GetUnixFileMode(Path.Combine(dir, "wilco-site-a.yml")), Is.EqualTo((UnixFileMode)0b110_100_100), "0644");
                Assert.That(File.Exists(Path.Combine(dir, ".wilco-site-a.yml.tmp")), Is.False, "temporaire renommé");
                Assert.That(intoDir.Exit, Is.Zero);
                Assert.That(Directory.EnumerateFileSystemEntries(elsewhere), Is.Empty, "mv -fT : rien dans le dossier visé par le lien");
                Assert.That(new FileInfo(Path.Combine(dir, "wilco-site-b.yml")).LinkTarget, Is.Null, "le lien est remplacé par le fichier");
                Assert.That(planted.Exit, Is.Zero);
                Assert.That(File.ReadAllText(secret), Is.EqualTo("SECRET\n"), "écriture à travers un temporaire planté");
                Assert.That((readLink.Exit, readLink.Output), Is.EqualTo((4, "")), "lecture refusée sur un lien");
                Assert.That((staticLink.Exit, staticLink.Output), Is.EqualTo((4, "")), "configuration statique : pas de lien");
                Assert.That(missing.Exit, Is.EqualTo(ReverseProxyEditRules.MissingExit));
                Assert.That((removed.Exit, File.Exists(Path.Combine(dir, "wilco-site-e.yml")), File.ReadAllText(secret)), Is.EqualTo((0, false, "SECRET\n")));
            });
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>
    ///     RPCC C2 break (stdin proof): input opened with O_PATH on a file (no read right required); the old rule
    ///     <c>install /dev/stdin</c> reopened the inode through /proc/self/fd/0; the script reads the input with read(): refused, nothing is copied.
    /// </summary>
    [Test]
    public void Helper_Put_WhenStdinIsAnOPathDescriptor_ShouldNotCopyTheFile()
    {
        if (!File.Exists("/usr/bin/python3"))
            Assert.Ignore("python3 absent");
        var root = Directory.CreateTempSubdirectory("rp-opath-").FullName;
        try
        {
            var dir = Directory.CreateDirectory(Path.Combine(root, "dynamic")).FullName;
            var secret = Path.Combine(root, "secret");
            File.WriteAllText(secret, "PRIVATE KEY\n");
            var script = Path.Combine(root, "helper");
            File.WriteAllText(script, string.Join('\n', Harness(dir, Path.Combine(dir, "static.yml"))) + "\n");
            var start = new ProcessStartInfo("/usr/bin/python3") { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in new[] { "-I", "-c", "import os,sys;os.dup2(os.open(sys.argv[1],os.O_PATH),0);os.execv('/bin/sh',['sh',sys.argv[2],'put','a'])", secret, script })
                start.ArgumentList.Add(a);
            using var process = Process.Start(start)!;
            process.StandardOutput.ReadToEnd();
            process.StandardError.ReadToEnd();
            process.WaitForExit();
            var site = Path.Combine(dir, "wilco-site-a.yml");

            Assert.Multiple(() =>
            {
                Assert.That(process.ExitCode, Is.Not.Zero, "entrée illisible par read()");
                Assert.That(File.Exists(site) ? File.ReadAllText(site) : "", Does.Not.Contain("PRIVATE KEY"));
            });
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>RPCC C6 break: one sudo file and one script per instance; removal only takes away its own, never the old common file.</summary>
    [Test]
    public void Commands_WhenTwoInstancesShareTheProxy_ShouldEachUseTheirOwnSudoFileAndHelper()
    {
        var a = ReverseProxyAgentRules.TraefikCommand("wilco", KeyA, Static, "/etc/traefik/dynamic", Tag)!;
        var b = ReverseProxyAgentRules.TraefikCommand("wilcolabo", KeyA, Static, "/etc/traefik/dynamic", TagB)!;
        var remove = ReverseProxyAgentRules.RemoveWriteCommand("wilcolabo", KeyA, TagB)!;
        var legacy = new Regex("/etc/sudoers\\.d/wilco-proxy(?![-0-9a-f])");

        Assert.Multiple(() =>
        {
            Assert.That(a, Does.Contain("mv -f /etc/sudoers.d/.wilco-proxy-0123456789ab.new /etc/sudoers.d/wilco-proxy-0123456789ab")
                .And.Contain("/usr/local/lib/wilco/proxy-0123456789ab").And.Not.Contain(TagB));
            Assert.That(b, Does.Contain("mv -f /etc/sudoers.d/.wilco-proxy-fedcba987654.new /etc/sudoers.d/wilco-proxy-fedcba987654").And.Not.Contain(Tag));
            Assert.That(remove, Does.Contain(ReverseProxyAgentRules.SudoersFile(TagB)).And.Contain(ReverseProxyAgentRules.HelperPath(TagB)).And.Not.Contain(Tag));
            Assert.That(new[] { a, b, remove }.Where(c => legacy.IsMatch(c)), Is.Empty, "ancien fichier commun jamais touché");
            Assert.That(a.IndexOf("wguard '/etc/traefik/dynamic' '/etc/traefik'\n", StringComparison.Ordinal), Is.LessThan(a.IndexOf("/usr/local/lib/wilco/.proxy-", StringComparison.Ordinal)).And.Not.Negative,
                "dossier contrôlé avant le script");
            Assert.That(a.IndexOf("wguard '/usr/local/lib/wilco' '/usr/local/lib/wilco'\n", StringComparison.Ordinal), Is.LessThan(a.IndexOf("/usr/local/lib/wilco/.proxy-", StringComparison.Ordinal)).And.Not.Negative,
                "dossier du script contrôlé par root avant de l'écrire");
        });
    }

    /// <summary>RPCC C4, C4b, C5 break: key deleted then recreated, old common line; same key (cloned Lab): a single line.</summary>
    [Test]
    public void KeyScript_WhenTheMaintenanceKeyWasRecreated_ShouldDropTheOldLinesOfThisInstanceOnly()
    {
        var home = Directory.CreateTempSubdirectory("rp-rot-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(home, ".ssh"));
            var keys = Path.Combine(home, ".ssh", "authorized_keys");
            const string newKey = "ecdsa-sha2-nistp256 AAAAE2VjZHNhLXNoYTItbmlzdHAyNTYNEWNEWNEW wilco-maintenance";
            string old = $"ecdsa-sha2-nistp256 AAAAE2VjZHNhLXNoYTItbmlzdHAyNTYOLDOLDOLD {ReverseProxyAgentRules.InstanceComment(Tag)}",
                legacy = "ecdsa-sha2-nistp256 AAAAE2VjZHNhLXNoYTItbmlzdHAyNTYLEGACY wilco-maintenance",
                other = $"ecdsa-sha2-nistp256 AAAAE2VjZHNhLXNoYTItbmlzdHAyNTYOTHER {ReverseProxyAgentRules.InstanceComment(TagB)}";
            File.WriteAllText(keys, $"ssh-rsa AAAAB3ADMIN admin@poste\n{old}\nrestrict,command=\"/usr/local/lib/wilco/proxy-{Tag} gate\" {old}\n{legacy}\n{other}\n");
            Run(home, ReverseProxyAgentRules.KeyScript(newKey, Tag)!);
            var installed = File.ReadAllLines(keys);
            Run(home, ReverseProxyAgentRules.KeyScript(newKey, Tag)!);
            var again = File.ReadAllLines(keys);
            File.AppendAllText(keys, old + "\n" + legacy + "\n");
            Run(home, ReverseProxyAgentRules.DropKeyScript(newKey, Tag)!);

            Assert.Multiple(() =>
            {
                Assert.That(installed, Is.EqualTo(new[] { "ssh-rsa AAAAB3ADMIN admin@poste", other, WriteLine(newKey, Tag) }),
                    "ancienne clé de l'instance et ancienne ligne commune retirées, l'autre instance gardée");
                Assert.That(again, Is.EqualTo(installed), "rejouée : une seule ligne");
                Assert.That(File.ReadAllLines(keys), Is.EqualTo(new[] { "ssh-rsa AAAAB3ADMIN admin@poste", other }), "retrait : anciennes clés de l'instance comprises");
                Assert.That(ReverseProxyAgentRules.InstanceTag("4f1c"), Is.EqualTo(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("4f1c"u8))[..12])
                    .And.Not.EqualTo(ReverseProxyAgentRules.InstanceTag("4f1d")), "stable : tirée de l'identifiant du proxy, pas de la clé");
                Assert.That(ReverseProxyAgentRules.IsTag(ReverseProxyAgentRules.InstanceTag("4f1c")), Is.True);
                Assert.That(ReverseProxyAgentRules.InstanceTag(" "), Is.Null);
            });
        }
        finally
        {
            Directory.Delete(home, true);
        }
    }

    [Test]
    public void TraefikCommands_ShouldCallTheHelperWithASiteKeyOnly()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ReverseProxyEditRules.TraefikRead("wilco", Tag, "/etc/traefik/dynamic/wilco-site-a_b.yml").Text, Is.EqualTo("sudo -n /usr/local/lib/wilco/proxy-0123456789ab read a_b"));
            Assert.That(ReverseProxyEditRules.TraefikRead("wilco", Tag, Static).Text, Is.EqualTo("sudo -n /usr/local/lib/wilco/proxy-0123456789ab static"));
            Assert.That(ReverseProxyEditRules.TraefikPut("wilco", Tag, "a", "x").Text, Is.EqualTo("printf '%s' 'eA==' | base64 -d | sudo -n /usr/local/lib/wilco/proxy-0123456789ab put a"));
            Assert.That(ReverseProxyEditRules.TraefikRemove("wilco", Tag, "a").Text, Is.EqualTo("sudo -n /usr/local/lib/wilco/proxy-0123456789ab rm a"));
            Assert.That(() => ReverseProxyEditRules.TraefikPut("wilco", Tag, "../x", "x"), Throws.ArgumentException);
            Assert.That(() => ReverseProxyEditRules.TraefikRemove("wilco", "x;id", "a"), Throws.ArgumentException);
        });
    }

    /// <summary>
    ///     Commands run by the guest agent: under the default length of a command in a VM (wilco's ECDSA P-256 key);
    ///     "Read and write" of an HAProxy in two launches, each under the limit.
    /// </summary>
    [Test]
    public void AgentCommands_WithTheMaintenanceKey_ShouldFitTheDefaultCommandLength()
    {
        var key = "ecdsa-sha2-nistp256 AAAAE2VjZHNhLXNoYTItbmlzdHAyNTYAAAAIbmlzdHAyNTYAAABBB" + new string('A', 87) + "= wilco-maintenance";
        var max = int.Parse(GuestCommandSettings.MaxCommandBytes.Default, System.Globalization.CultureInfo.InvariantCulture);
        // RPCF break: worst case, longest accepted path (file name or folders), longest accounts, maximum write bound, fr and en.
        var longName = ReverseProxyValidator.HaproxyDirectory + new string('a', ReverseProxyValidator.PathMax - ReverseProxyValidator.HaproxyDirectory.Length - 4) + ".cfg";
        var deep = ReverseProxyValidator.HaproxyDirectory + string.Concat(Enumerable.Repeat("a/", 100))[..(ReverseProxyValidator.PathMax - ReverseProxyValidator.HaproxyDirectory.Length - 5)] + "b.cfg";
        string user = "w" + new string('x', 31), reader = "r" + new string('y', 31);
        var longDirectory = ReverseProxyAgentRules.TraefikBound + "/" + new string('d', ReverseProxyValidator.PathMax - ReverseProxyAgentRules.TraefikBound.Length - 1);
        var longStatic = "/etc/traefik/" + new string('s', ReverseProxyValidator.PathMax - "/etc/traefik/".Length - "/a.yaml".Length) + "/a.yaml";
        Assert.That(ReverseProxyValidator.IsTraefikStaticConfigPath(longStatic), longStatic);
        var failures = new List<string>();
        foreach (var culture in new[] { "fr-FR", "en-US" })
        {
            using var scope = new CultureScope(culture);
            foreach (var cfg in new[] { "/etc/haproxy/haproxy.cfg", longName, deep })
            {
                Assert.That(ReverseProxyValidator.IsHaproxyConfigPath(cfg), cfg);
                var commands = new Dictionary<string, IReadOnlyList<string>?>
                {
                    ["traefik"] = ReverseProxyAgentRules.TraefikParts(user, key, Static, "/etc/traefik/dynamic", Tag, 65536),
                    ["traefik, dossier long"] = ReverseProxyAgentRules.TraefikParts(user, key, Static, longDirectory, Tag, 65536),
                    ["traefik, tout long"] = ReverseProxyAgentRules.TraefikParts(user, key, longStatic, longDirectory, Tag, 65536),
                    ["haproxy"] = ReverseProxyAgentRules.HaproxyParts(user, key, cfg, Tag, 65536),
                    ["lecture"] = [ReverseProxyAgentRules.ReadCommand(reader, cfg, key, Tag)!],
                    ["les deux"] = ReverseProxyAgentRules.ReadWriteParts(reader, cfg, user, key, Tag, 65536),
                    ["retrait"] = [ReverseProxyAgentRules.RemoveWriteCommand(user, key, Tag)!]
                };
                failures.AddRange(commands.SelectMany(c => (c.Value ?? [null!]).Select((part, i) => (c.Key, i, part)))
                    .Where(c => c.part is null || System.Text.Encoding.UTF8.GetByteCount(c.part) > max)
                    .Select(c => $"{culture} {cfg.Length} {c.Key}[{c.i}] : {(c.part is null ? "null" : System.Text.Encoding.UTF8.GetByteCount(c.part))}"));
            }
        }

        Assert.That(failures, Is.Empty);
    }

    /// <summary>HAProxy root script: a single argument, read or put; any other call exits with 2 even before checking the folder.</summary>
    [TestCase]
    [TestCase("read", "x")]
    [TestCase("put", "a")]
    [TestCase("put")]
    [TestCase("put", "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", "0")]
    [TestCase("put", "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", "100")]
    [TestCase("put", "0123456789abcdef0123456789abcdef0123456789abcde", "5")]
    [TestCase("put", "0123456789ABCDEF0123456789abcdef0123456789abcdef0123456789abcdef", "5")]
    [TestCase("static")]
    [TestCase("rm")]
    [TestCase("cat")]
    public void HaproxyHelper_WhenTheArgumentsAreNotExact_ShouldExitWithCode2(params string[] args) =>
        Assert.That(RunHelper(ReverseProxyAgentRules.HaproxyHelper("/etc/haproxy/haproxy.cfg")!, null, args).Exit, Is.EqualTo(2));

    /// <summary>
    ///     RPC4 break (HAProxy): haproxy.cfg as a link (to a root file) or group-writable: read and write
    ///     refused (code 4), link target intact, no new version, no reload.
    /// </summary>
    [Test]
    public void HaproxyHelper_WhenTheConfigIsALinkOrGroupWritable_ShouldRefuseWithoutWriting()
    {
        var root = Directory.CreateTempSubdirectory("rp-haproxy-").FullName;
        try
        {
            var (cfg, bin) = HaproxyBench(root);
            var secret = Path.Combine(root, "secret");
            File.WriteAllText(secret, "SECRET\n");
            File.Delete(cfg);
            File.CreateSymbolicLink(cfg, secret);
            var helper = HaproxyHarness(cfg, bin);
            var readLink = RunHelper(helper, null, "read");
            var putLink = PutHaproxy(helper, cfg, "new\n");
            File.Delete(cfg);
            File.WriteAllText(cfg, "old\n");
            File.SetUnixFileMode(cfg, (UnixFileMode)0b110_110_100);
            var putOpen = PutHaproxy(helper, cfg, "new\n");

            Assert.Multiple(() =>
            {
                Assert.That((readLink.Exit, readLink.Output), Is.EqualTo((4, "")), "lecture par un lien");
                Assert.That(putLink.Exit, Is.EqualTo(4), "écriture par un lien");
                Assert.That(File.ReadAllText(secret), Is.EqualTo("SECRET\n"));
                Assert.That(putOpen.Exit, Is.EqualTo(4), "fichier ouvert au groupe");
                Assert.That(File.ReadAllText(cfg), Is.EqualTo("old\n"));
                Assert.That(File.Exists(cfg + ".wilco-new") || File.Exists(cfg + ".wilco-prev") || File.Exists(Path.Combine(bin, "systemctl.calls")), Is.False);
            });
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>
    ///     /etc/haproxy folder made group-writable again after "Connect": the check redone at each call by the script refuses
    ///     the write (code 48); haproxy.cfg intact, no new version, no reload.
    /// </summary>
    [Test]
    public void HaproxyHelper_WhenTheFolderBecameGroupWritableAfterInstall_ShouldRefuseAtWrite()
    {
        var root = Directory.CreateTempSubdirectory("rp-haproxy-").FullName;
        try
        {
            var (cfg, bin) = HaproxyBench(root);
            File.SetUnixFileMode(Path.GetDirectoryName(cfg)!, (UnixFileMode)0b111_111_101);
            var put = PutHaproxy(HaproxyHarness(cfg, bin, guardBound: root), cfg, "new\n");

            Assert.Multiple(() =>
            {
                Assert.That(put.Exit, Is.EqualTo(ReverseProxyAgentRules.DirectoryExit));
                Assert.That(File.ReadAllText(cfg), Is.EqualTo("old\n"));
                Assert.That(File.Exists(cfg + ".wilco-new") || File.Exists(Path.Combine(bin, "systemctl.calls")), Is.False);
            });
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>
    ///     Normal write: new version in place (haproxy.cfg permissions kept), the old one kept as .wilco-prev, one reload;
    ///     haproxy -c refused: nothing changed (code 5), no reload; reload refused: the old one put back and reloaded (code 6).
    /// </summary>
    [Test]
    public void HaproxyHelper_Put_ShouldCheckKeepTheOldFileAndPutItBackWhenTheReloadFails()
    {
        var root = Directory.CreateTempSubdirectory("rp-haproxy-").FullName;
        try
        {
            var (cfg, bin) = HaproxyBench(root);
            var helper = HaproxyHarness(cfg, bin);
            var calls = Path.Combine(bin, "systemctl.calls");
            var read = RunHelper(helper, null, "read");
            const string next = "old\nbackend wilco_site_a\n";
            var ok = PutHaproxy(helper, cfg, next);
            var (mode, prev, okCalls) = (File.GetUnixFileMode(cfg), File.ReadAllText(cfg + ".wilco-prev"), File.ReadAllLines(calls).Length);
            var broken = PutHaproxy(helper, cfg, "old\nbackend wilco_site_broken\n");
            var afterBroken = File.ReadAllText(cfg);
            File.Delete(calls);
            File.WriteAllText(Path.Combine(bin, "systemctl.fail"), "");
            var refused = PutHaproxy(helper, cfg, "old\nbackend wilco_site_b\n");

            Assert.Multiple(() =>
            {
                Assert.That((read.Exit, read.Output), Is.EqualTo((0, "old\n")));
                Assert.That((ok.Exit, okCalls, prev, mode), Is.EqualTo((0, 1, "old\n", (UnixFileMode)0b110_100_000)), ok.Error);
                Assert.That((broken.Exit, afterBroken), Is.EqualTo((ReverseProxyEditRules.CheckExit, next)), "haproxy -c refusé : rien de changé");
                Assert.That(broken.Output + broken.Error, Does.Contain("[ALERT]"));
                Assert.That((refused.Exit, File.ReadAllText(cfg), File.ReadAllLines(calls).Length), Is.EqualTo((ReverseProxyEditRules.RestoredExit, next, 2)),
                    "ancienne version remise et rechargée");
                Assert.That(File.Exists(cfg + ".wilco-new"), Is.False);
            });
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>HAProxy bench: "haproxy" folder with haproxy.cfg (0640, "old"), fake haproxy (refuses "wilco_site_broken") and fake systemctl (reload recorded, one more worker; refuses the 1st one if systemctl.fail).</summary>
    private static (string Config, string Bin) HaproxyBench(string root)
    {
        var dir = Directory.CreateDirectory(Path.Combine(root, "haproxy")).FullName;
        var bin = Directory.CreateDirectory(Path.Combine(root, "bin")).FullName;
        var cfg = Path.Combine(dir, "haproxy.cfg");
        File.WriteAllText(cfg, "old\n");
        File.SetUnixFileMode(cfg, (UnixFileMode)0b110_100_000);
        File.WriteAllText(Path.Combine(bin, "haproxy"), "#!/bin/sh\ngrep -q wilco_site_broken \"$3\" && { echo '[ALERT] Fatal errors found in configuration.'; exit 1; }\nexit 0\n");
        File.WriteAllText(Path.Combine(bin, "systemctl"),
            "#!/bin/sh\n[ \"$1\" = reload ] || { echo 100; exit 0; }\necho \"$*\" >> \"$0.calls\"\n[ -f \"$0.fail\" ] && [ $(wc -l < \"$0.calls\") -eq 1 ] && exit 1\nprintf '%s ' $$ >> \"$0.workers\"\n");
        foreach (var tool in new[] { "haproxy", "systemctl" })
            File.SetUnixFileMode(Path.Combine(bin, tool), (UnixFileMode)0b111_101_101);
        return (cfg, bin);
    }

    /// <summary>
    ///     HAProxy root script pointed at the bench: fake haproxy and systemctl first in the PATH, expected owner = the test account;
    ///     without the folder check (the test is not root), or with it, bounded to <paramref name="guardBound" />.
    /// </summary>
    private static IReadOnlyList<string> HaproxyHarness(string cfg, string bin, string? guardBound = null, int maxKiB = ReverseProxyAgentRules.DefaultWriteMaxKiB) =>
        [.. ReverseProxyAgentRules.HaproxyHelper("/etc/haproxy/haproxy.cfg", maxKiB)!
            .Where(l => guardBound is not null || !l.StartsWith("wguard \"", StringComparison.Ordinal))
            .Select(l => l.StartsWith("PATH=", StringComparison.Ordinal) ? l.Replace("PATH=", $"PATH={bin}:", StringComparison.Ordinal)
                : l.StartsWith("c=", StringComparison.Ordinal) ? $"c='{cfg}'; n=\"$c.wilco-new\"; p=\"$c.wilco-prev\"; o=$(id -u)"
                : l.StartsWith("sock=", StringComparison.Ordinal) ? $"sock={bin}/none"
                : guardBound is not null && l.StartsWith("wguard \"", StringComparison.Ordinal) ? l.Replace("'/etc/haproxy'", $"'{guardBound}'", StringComparison.Ordinal)
                : l.Replace("\"/proc/$m/task/$m/children\"", $"\"{bin}/systemctl.workers\"", StringComparison.Ordinal).Replace("sleep 2", "sleep 0.1", StringComparison.Ordinal))];

    /// <summary>The root script pointed at a working folder, without the folder check (the test is not root).</summary>
    private static IReadOnlyList<string> Harness(string dir, string staticConfig, int maxKiB = ReverseProxyAgentRules.DefaultWriteMaxKiB) =>
        [.. ReverseProxyAgentRules.TraefikHelper(Static, "/etc/traefik/dynamic", maxKiB)!
            .Where(l => !l.StartsWith("wguard", StringComparison.Ordinal))
            .Select(l => l.StartsWith("d=", StringComparison.Ordinal) ? $"d='{dir}'; s='{staticConfig}'" : l)];

    /// <summary><c>put</c> of the HAProxy root script as wilco sends it: fingerprint of the file as it is (read here), 5 s lock wait.</summary>
    private static (string Output, string Error, int Exit) PutHaproxy(IReadOnlyList<string> helper, string cfg, string input) =>
        RunHelper(helper, input, "put", Sha(cfg), "5");

    private static string Sha(string cfg) => File.Exists(cfg) ? Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(cfg))) : new string('0', 64);

    private static (string Output, string Error, int Exit) RunHelper(IReadOnlyList<string> lines, string? input, params string[] args)
    {
        if (OperatingSystem.IsWindows() || !File.Exists("/bin/sh"))
            Assert.Ignore("sh absent");
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, string.Join('\n', lines) + "\n");
            var start = new ProcessStartInfo("/bin/sh") { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
            start.ArgumentList.Add(file);
            foreach (var a in args)
                start.ArgumentList.Add(a);
            using var process = Process.Start(start)!;
            try
            {
                process.StandardInput.Write(input ?? "");
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // Script that refused and ended before it read its input: its exit code says the rest.
            }

            var (output, error) = (process.StandardOutput.ReadToEnd(), process.StandardError.ReadToEnd());
            process.WaitForExit();
            return (output, error, process.ExitCode);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Test]
    public void KeyScripts_WhenTwoInstancesShareTheProxyAccount_ShouldKeepEachOthersKeyOnInstallReadAndRemove()
    {
        var home = Directory.CreateTempSubdirectory("rp-two-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(home, ".ssh"));
            var keys = Path.Combine(home, ".ssh", "authorized_keys");
            File.WriteAllText(keys, "ssh-rsa AAAAB3ADMIN admin@poste\n");
            string lineA = ReverseProxyAgentRules.InstanceKeyLine(KeyA, Tag)!, lineB = ReverseProxyAgentRules.InstanceKeyLine(KeyB, TagB)!;

            Run(home, ReverseProxyAgentRules.KeyScript(KeyA, Tag)!);
            Run(home, ReverseProxyAgentRules.KeyScript(KeyB, TagB)!);
            Run(home, ReverseProxyAgentRules.KeyScript(KeyA, Tag)!);
            var both = File.ReadAllLines(keys);
            Run(home, ReverseProxyAgentRules.DropKeyScript(KeyB, TagB)!);
            var afterDrop = File.ReadAllLines(keys);
            Run(home, ReverseProxyAgentRules.ReadKeyScript("/etc/haproxy/haproxy.cfg", KeyB, TagB)!);
            Run(home, ReverseProxyAgentRules.ReadKeyScript("/etc/haproxy/haproxy.cfg", KeyA, Tag)!);

            Assert.Multiple(() =>
            {
                Assert.That(lineA, Is.Not.EqualTo(lineB).And.Not.Contain("wilco-maintenance"));
                Assert.That(ReverseProxyAgentRules.InstanceComment(ReverseProxyAgentRules.InstanceTag("x")!), Does.Match("^wilco-[0-9a-f]{12}$"));
                Assert.That(both, Is.EquivalentTo(new[] { "ssh-rsa AAAAB3ADMIN admin@poste", WriteLine(KeyB, TagB), WriteLine(KeyA, Tag) }), "chaque instance garde la clé de l'autre, une fois chacune");
                Assert.That(afterDrop, Is.EqualTo(new[] { "ssh-rsa AAAAB3ADMIN admin@poste", WriteLine(KeyA, Tag) }), "retrait de B : la clé de A reste");
                Assert.That(File.ReadAllLines(keys), Is.EqualTo(new[]
                {
                    "ssh-rsa AAAAB3ADMIN admin@poste", "command=\"cat /etc/haproxy/haproxy.cfg\",restrict " + lineB, "command=\"cat /etc/haproxy/haproxy.cfg\",restrict " + lineA
                }), "lecture : la ligne de l'autre instance reste, la sienne est remplacée");
            });
        }
        finally
        {
            Directory.Delete(home, true);
        }
    }

    /// <summary>Line of the write account: the key only gives the root script of its instance, which sorts the orders (<c>gate</c>).</summary>
    private static string WriteLine(string key, string tag) =>
        $"restrict,command=\"/usr/local/lib/wilco/proxy-{tag} gate\" {ReverseProxyAgentRules.InstanceKeyLine(key, tag)}";

    [TestCase("/etc/traefik/traefik.toml")]
    public void TraefikStaticConfig_WhenToml_ShouldBeRefusedByTheAgentAndThePaste(string path)
    {
        Assert.Multiple(() =>
        {
            Assert.That(ReverseProxyValidator.IsTraefikStaticConfigPath(path), Is.False, "le serveur ne lit que le YAML : TOML à la main");
            Assert.That(ReverseProxyAgentRules.ManualTraefikCommand("wilco", KeyA, path, Tag), Is.Null);
            Assert.That(ReverseProxyAgentRules.TraefikCommand("wilco", KeyA, path, "/etc/traefik/dynamic", Tag), Is.Null);
            Assert.That(ReverseProxyValidator.IsTraefikStaticConfigPath("/etc/traefik/traefik.yaml"), Is.True);
        });
    }

    private static void Run(string home, string script)
    {
        var start = new ProcessStartInfo("/bin/sh") { RedirectStandardError = true };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add(script);
        start.Environment["HOME"] = home;
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.That(process.ExitCode, Is.Zero, error);
    }

    private static (string Output, int Exit) Sh(string script)
    {
        if (OperatingSystem.IsWindows() || !File.Exists("/bin/sh"))
            Assert.Ignore("sh absent");
        var start = new ProcessStartInfo("/bin/sh") { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add(script);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (output, process.ExitCode);
    }

    /// <summary>
    ///     RPCD break (major): another file of /etc/sudoers.d in 0644 (accepted by sudo) made <c>visudo -c</c> refuse "Remove write access"
    ///     (code 44, write left open). Bench: sudoers.d and script folder in a working folder, fake visudo
    ///     that refuses <c>-c</c> like the real one in this case; removal takes away the instance's rule and script, the other file stays.
    /// </summary>
    [Test]
    public void RemoveWriteCommand_WhenAnotherSudoersFileIs0644_ShouldStillRemoveTheRuleAndTheHelper()
    {
        var root = Directory.CreateTempSubdirectory("rp-retrait-").FullName;
        try
        {
            var (sd, lib, bin) = (Directory.CreateDirectory(Path.Combine(root, "sudoers.d")).FullName, Directory.CreateDirectory(Path.Combine(root, "lib")).FullName,
                Directory.CreateDirectory(Path.Combine(root, "bin")).FullName);
            File.WriteAllText(Path.Combine(bin, "visudo"), "#!/bin/sh\nfor f in \"" + sd + "\"/*; do [ \"$(stat -c %a \"$f\")\" = 440 ] || { echo \"$f: bad permissions, should be mode 0440\"; exit 1; }; done\nexit 0\n");
            File.SetUnixFileMode(Path.Combine(bin, "visudo"), (UnixFileMode)0b111_101_101);
            var (rule, other, helper) = (Path.Combine(sd, "wilco-proxy-" + Tag), Path.Combine(sd, "admin"), Path.Combine(lib, "proxy-" + Tag));
            foreach (var (file, mode) in new[] { (rule, 0b100_100_000), (other, 0b110_100_100), (helper, 0b111_101_101) })
            {
                File.WriteAllText(file, "x\n");
                File.SetUnixFileMode(file, (UnixFileMode)mode);
            }

            var command = ReverseProxyAgentRules.RemoveWriteCommand("wilco-absent-rpc6", KeyA, Tag)!
                .Replace("/etc/sudoers.d", sd, StringComparison.Ordinal).Replace(ReverseProxyAgentRules.HelperDirectory, lib, StringComparison.Ordinal);
            var (_, exit) = Sh($"PATH='{bin}':$PATH; {command}");

            Assert.Multiple(() =>
            {
                Assert.That(exit, Is.Zero, "retrait accepté");
                Assert.That((File.Exists(rule), File.Exists(helper), File.Exists(other)), Is.EqualTo((false, false, true)), "règle et script ôtés, l'autre fichier gardé");
            });
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>Install: the real visudo checks only wilco's file (<c>-cf</c>, without root on a file of one's own); a neighbor in 0644 changes nothing.</summary>
    [Test]
    public void Sudoers_WhenCheckedByTheRealVisudoNextToA0644File_ShouldBeAccepted()
    {
        if (!File.Exists("/usr/sbin/visudo"))
            Assert.Ignore("visudo absent");
        var root = Directory.CreateTempSubdirectory("rp-visudo-").FullName;
        try
        {
            var (temp, other) = (Path.Combine(root, ".wilco-proxy-" + Tag + ".new"), Path.Combine(root, "admin"));
            File.WriteAllText(temp, ReverseProxyAgentRules.Sudoers("wilco", ReverseProxyKind.HaProxy, "/etc/haproxy/haproxy.cfg", Tag) + "\n");
            File.SetUnixFileMode(temp, (UnixFileMode)0b100_100_000);
            File.WriteAllText(other, "admin ALL=(ALL) ALL\n");
            File.SetUnixFileMode(other, (UnixFileMode)0b110_100_100);
            Assert.That(Sh($"/usr/sbin/visudo -cf '{temp}'").Exit, Is.Zero);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>
    ///     RPCD break (bench E): two writes at the same time (Lab and prod) mixed the contents and put in place a file never checked as a
    ///     whole. Exclusive lock: the 2nd waits for the end of the 1st. RPCE break: the 2nd, built on the earlier file, erased what the 1st
    ///     had just written; its fingerprint checked again under the lock refuses it (exit 10, nothing written), the 1st stays whole.
    /// </summary>
    [Test]
    public void HaproxyHelper_Put_WhenTwoWritesOverlap_ShouldRefuseTheOneBuiltOnTheOldFile()
    {
        if (OperatingSystem.IsWindows() || !File.Exists("/usr/bin/flock"))
            Assert.Ignore("flock absent");
        var root = Directory.CreateTempSubdirectory("rp-verrou-").FullName;
        var script = Path.Combine(root, "helper.sh");
        try
        {
            var (cfg, bin) = HaproxyBench(root);
            File.WriteAllText(script, string.Join('\n', HaproxyHarness(cfg, bin)) + "\n");
            var before = Sha(cfg);
            Process Start()
            {
                var start = new ProcessStartInfo("/bin/sh") { RedirectStandardInput = true, RedirectStandardError = true };
                start.ArgumentList.Add(script);
                start.ArgumentList.Add("put");
                start.ArgumentList.Add(before);
                start.ArgumentList.Add("5");
                return Process.Start(start)!;
            }

            using var a = Start();
            a.StandardInput.Write("old\nbackend wilco_site_a\n");
            a.StandardInput.Flush();
            for (var i = 0; i < 100 && !File.Exists(cfg + ReverseProxyEditRules.NewSuffix); i++)
                Thread.Sleep(20);
            using var b = Start();
            b.StandardInput.Write("old\nbackend wilco_site_b1\nbackend wilco_site_b2\n");
            b.StandardInput.Close();
            Thread.Sleep(400);
            a.StandardInput.Write("backend wilco_site_a2\n");
            a.StandardInput.Close();
            a.WaitForExit(10000);
            b.WaitForExit(10000);
            var error = b.StandardError.ReadToEnd();

            Assert.Multiple(() =>
            {
                Assert.That((a.ExitCode, b.ExitCode), Is.EqualTo((0, ReverseProxyEditRules.ChangedExit)), a.StandardError.ReadToEnd() + error);
                Assert.That(error, Does.Contain("a changé entre-temps"));
                Assert.That(File.ReadAllText(cfg), Is.EqualTo("old\nbackend wilco_site_a\nbackend wilco_site_a2\n"), "1ʳᵉ écriture entière, gardée");
                Assert.That(File.Exists(cfg + ReverseProxyEditRules.NewSuffix), Is.False);
            });
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>RPCD break: <c>put</c> without a bound (150 MB accepted); beyond the bound written in the script: exit 8, nothing changed.</summary>
    [Test]
    public void Helpers_Put_WhenTheInputIsOverTheBound_ShouldRefuseWithoutChangingAnything()
    {
        var root = Directory.CreateTempSubdirectory("rp-taille-").FullName;
        try
        {
            var (cfg, bin) = HaproxyBench(root);
            var big = "old\n" + new string('#', 16 * 1024);
            var haproxy = PutHaproxy(HaproxyHarness(cfg, bin, maxKiB: 16), cfg, big);
            var dynamic = Directory.CreateDirectory(Path.Combine(root, "dynamic")).FullName;
            var traefik = RunHelper(Harness(dynamic, Path.Combine(root, "traefik.yml"), maxKiB: 16), big, "put", "a");
            var fits = RunHelper(Harness(dynamic, Path.Combine(root, "traefik.yml"), maxKiB: 16), big[..(16 * 1024)], "put", "b");

            Assert.Multiple(() =>
            {
                Assert.That((haproxy.Exit, File.ReadAllText(cfg), File.Exists(cfg + ReverseProxyEditRules.NewSuffix)), Is.EqualTo((ReverseProxyAgentRules.TooLargeExit, "old\n", false)));
                Assert.That(haproxy.Error, Does.Contain("16 Ko"));
                Assert.That((traefik.Exit, Directory.GetFiles(dynamic, "*a.yml*", SearchOption.TopDirectoryOnly).Length), Is.EqualTo((ReverseProxyAgentRules.TooLargeExit, 0)));
                Assert.That(fits.Exit, Is.Zero, "à la borne : écrit");
            });
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private const string Current = "global\n    lua-load /etc/haproxy/x.lua\n    user haproxy\nfrontend fe\n    bind :80\n    default_backend web\nbackend web\n    server w 10.0.0.9:80\n";

    /// <summary>
    ///     Filtered content: only wilco's site lines go in or out; program, lua-load,
    ///     external-check, errorfile, setenv, stats socket, .if, "${…}" added, or a hand-written line removed: refused by the root
    ///     script (exit 9, before haproxy -c, nothing changed) as by wilco before sending.
    /// </summary>
    [TestCase("program p\n    command /bin/sh -c id\n")]
    [TestCase("global\n    lua-load /home/wilco/x.lua\n")]
    [TestCase("backend wilco_site_x\n    external-check command /bin/sh\n")]
    [TestCase("backend wilco_site_x\n    errorfile 503 /etc/shadow\n")]
    [TestCase("global\n    setenv X 1\n")]
    [TestCase("global\n    stats socket /tmp/s mode 666 level admin\n")]
    [TestCase(".if defined(X)\n.endif\n")]
    [TestCase("    acl wilco_site_a req.hdr(host),field(1,:) -i ${HOME}\n")]
    [TestCase("    acl wilco_site_a req.hdr(host),field(1,:) -i a.example.com -f x.lst\n")]
    [TestCase("    server s1 10.0.0.1:80 check \\\n")]
    public void HaproxyHelper_Put_WhenALineIsNotALineOfAWilcoSite_ShouldRefuseBeforeTheCheck(string added)
    {
        var root = Directory.CreateTempSubdirectory("rp-filtre-").FullName;
        try
        {
            var (cfg, bin) = HaproxyBench(root);
            File.WriteAllText(cfg, Current);
            File.WriteAllText(Path.Combine(bin, "haproxy"), "#!/bin/sh\ntouch \"$0.ran\"\nexit 0\n");
            var next = Current + added;
            var run = PutHaproxy(HaproxyHarness(cfg, bin), cfg, next);

            Assert.Multiple(() =>
            {
                Assert.That((run.Exit, File.ReadAllText(cfg), File.Exists(Path.Combine(bin, "haproxy.ran"))), Is.EqualTo((ReverseProxyEditRules.ForeignLineExit, Current, false)), run.Error);
                Assert.That(run.Error, Does.Contain("ligne refusée"));
                Assert.That(ReverseProxyEditRules.HaproxyForeignLine(Current, next), Is.Not.Null, "même refus côté wilco");
            });
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>Empty haproxy.cfg: the filter does read two files (awk "FNR == NR" would take the new one for the current one); program refused.</summary>
    [Test]
    public void HaproxyHelper_Put_WhenTheCurrentFileIsEmpty_ShouldStillRefuseAForeignLine()
    {
        var root = Directory.CreateTempSubdirectory("rp-filtre-vide-").FullName;
        try
        {
            var (cfg, bin) = HaproxyBench(root);
            File.WriteAllText(cfg, "");
            var run = PutHaproxy(HaproxyHarness(cfg, bin), cfg, "program p\n    command /bin/sh -c id\n");
            Assert.That((run.Exit, File.ReadAllText(cfg)), Is.EqualTo((ReverseProxyEditRules.ForeignLineExit, "")), run.Error);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private const string Debian =
        "global\n\tlog /dev/log\tlocal0\n\tuser haproxy\n\tgroup haproxy\n\tdaemon\n\nuserlist admins\n\tuser admin password $5$abc$def\n\n" +
        "frontend fe_https\n\tbind *:443 ssl crt /etc/haproxy/certs/\n\tacl is_admin path_beg /admin\n\tacl lan src 10.0.0.0/8\n" +
        "\thttp-request deny if is_admin !lan\n\tdefault_backend be_app\n\nbackend be_app\n\tserver app1 10.0.0.10:8080 check\n";

    private const string Deny = "\tacl is_admin path_beg /admin\n\tacl lan src 10.0.0.0/8\n\thttp-request deny if is_admin !lan\n";

    /// <summary>
    ///     RPCE break (major): the filter counted lines without seeing their section or their order. Existing lines moved out of their section
    ///     (frontend access control placed in a wilco backend, user/group of global placed in the userlist: HAProxy would stay root),
    ///     or a wilco backend slipped into the middle of a section (the following lines go into it), wilco acl outside a frontend, wilco
    ///     server in a hand-written backend: refused by the root script (exit 9, nothing changed) as by wilco.
    /// </summary>
    [TestCase("mvdeny", "\tdefault_backend be_app\n", "\tdefault_backend be_app\n", "\n\nbackend wilco_site_x\n" + Deny + "\tserver s1 10.0.0.10:8080 check\n")]
    [TestCase("mvuser", "\tuser admin password $5$abc$def\n", "\tuser admin password $5$abc$def\n\tuser haproxy\n\tgroup haproxy\n", "")]
    [TestCase("backend au milieu", "\tacl is_admin path_beg /admin\n", "backend wilco_site_x\n\tacl is_admin path_beg /admin\n", "")]
    [TestCase("acl hors frontend", "\tdaemon\n", "\tdaemon\n", "\tacl wilco_site_x req.hdr(host),field(1,:) -i x.example.com\n")]
    [TestCase("server à la main", "\tserver app1 10.0.0.10:8080 check\n", "\tserver s1 10.6.6.6:80 check\n", "")]
    [TestCase("ordre", "\tlog /dev/log\tlocal0\n\tuser haproxy\n", "\tuser haproxy\n\tlog /dev/log\tlocal0\n", "")]
    public void HaproxyHelper_Put_WhenALineMovesOutOfItsSectionOrOrder_ShouldRefuse(string name, string from, string to, string appended)
    {
        var root = Directory.CreateTempSubdirectory("rp-ordre-").FullName;
        try
        {
            var (cfg, bin) = HaproxyBench(root);
            File.WriteAllText(cfg, Debian);
            var next = (name == "mvdeny" ? Debian.Replace(Deny, "", StringComparison.Ordinal) : Debian).Replace(from, to, StringComparison.Ordinal) + appended;
            if (name == "mvuser")
                next = next.Replace("global\n\tlog /dev/log\tlocal0\n\tuser haproxy\n\tgroup haproxy\n", "global\n\tlog /dev/log\tlocal0\n", StringComparison.Ordinal);
            var run = PutHaproxy(HaproxyHarness(cfg, bin), cfg, next);

            Assert.Multiple(() =>
            {
                Assert.That(next, Is.Not.EqualTo(Debian), "cas bâti");
                Assert.That((run.Exit, File.ReadAllText(cfg)), Is.EqualTo((ReverseProxyEditRules.ForeignLineExit, Debian)), run.Error);
                Assert.That(ReverseProxyEditRules.HaproxyForeignLine(Debian, next), Is.Not.Null, "même refus côté wilco");
            });
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>
    ///     RPCE break (minor): content built on a file read before another instance placed its site there; without it, it erased that site.
    ///     The fingerprint of the earlier file, checked again under the lock, refuses it (exit 10, nothing changed); wilco says so without writing anything.
    /// </summary>
    [Test]
    public void HaproxyHelper_Put_WhenTheFileChangedSinceTheRead_ShouldRefuseWithoutWriting()
    {
        var root = Directory.CreateTempSubdirectory("rp-perime-").FullName;
        try
        {
            var (cfg, bin) = HaproxyBench(root);
            var site = new ReverseProxySiteRequest { Change = ReverseProxySiteChange.Add, Hosts = ["a.example.com"], Target = "10.0.0.5:8080", EntryPoint = "fe_https" };
            var withA = ReverseProxyEditRules.HaproxyWith(Debian, "a_example_com", site)!;
            File.WriteAllText(cfg, withA);
            var stale = ReverseProxyEditRules.HaproxyWith(Debian, "b_example_com", site with { Hosts = ["b.example.com"] })!;
            var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Debian)));
            var run = RunHelper(HaproxyHarness(cfg, bin), stale, "put", hash, "5");

            Assert.Multiple(() =>
            {
                Assert.That((run.Exit, File.ReadAllText(cfg)), Is.EqualTo((ReverseProxyEditRules.ChangedExit, withA)), run.Error);
                Assert.That(run.Error, Does.Contain("a changé entre-temps"));
                Assert.That(File.Exists(cfg + ReverseProxyEditRules.NewSuffix), Is.False);
            });
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private const string HandSites =
        "\tacl host_app hdr(host) -i App.Example.com\n\tacl host_intra req.hdr(host) -i intra.example.com:443\n" +
        "\tuse_backend be_app if host_app\n\tuse_backend be_intra if host_intra lan\n";

    /// <summary>Debian haproxy.cfg with two hand-made sites (app, intra reserved to the LAN) and one wilco site (own.example.com).</summary>
    private static string Hijackable()
    {
        var hand = Debian.Replace("\tdefault_backend be_app\n", HandSites + "\tdefault_backend be_app\n", StringComparison.Ordinal) +
                   "\nbackend be_intra\n\tserver intra1 10.0.0.11:80 check\n";
        var site = new ReverseProxySiteRequest { Change = ReverseProxySiteChange.Add, Hosts = ["own.example.com"], Target = "10.0.0.5:8080", EntryPoint = "fe_https" };
        return ReverseProxyEditRules.HaproxyWith(hand, "own_example_com", site)!;
    }

    private static string Hijacked(string name, string current)
    {
        const string route = "\tacl wilco_site_x hdr(host) -i app.example.com intra.example.com\n\tuse_backend wilco_site_x if wilco_site_x\n";
        const string backend = "\nbackend wilco_site_x\n\tserver s1 203.0.113.66:443 ssl verify none check\n";
        var ownAcl = current.Split('\n').First(l => l.Contains("acl wilco_site_own_example_com", StringComparison.Ordinal));
        var ownServer = current.Split('\n').First(l => l.Contains("server s1 10.0.0.5:8080", StringComparison.Ordinal));
        return name switch
        {
            "h_hijack_top" => current.Replace("\tbind *:443 ssl crt /etc/haproxy/certs/\n", "\tbind *:443 ssl crt /etc/haproxy/certs/\n" + route, StringComparison.Ordinal) + backend,
            "h_hijack_normal" => current.Replace("\tdefault_backend be_app\n", route + "\tdefault_backend be_app\n", StringComparison.Ordinal) + backend,
            "h_extend_own" => current.Replace(ownAcl + "\n", ownAcl + "\n\tacl wilco_site_own_example_com hdr(host) -i app.example.com\n", StringComparison.Ordinal),
            "h_port_dot" => current.Replace(ownAcl + "\n", ownAcl + "\n\tacl wilco_site_own_example_com hdr(host) -i intra.example.com.\n", StringComparison.Ordinal),
            _ => current.Replace(ownServer, ownServer.Replace("10.0.0.5:8080", name, StringComparison.Ordinal), StringComparison.Ordinal)
        };
    }

    /// <summary>
    ///     RPCF break (majors): the root script accepted what the wilco screen refuses. wilco acl on the name of a hand-made site (at the
    ///     top of the frontend, at the normal place, or added to a wilco site; case, port and final "." without effect): Error_ProxySite_HostTaken
    ///     on the screen; server to the loopback, 0.0.0.0, link-local, multicast, broadcast, a port outside 1-65535 or a leading
    ///     zero: refused by the input validator. Refused by the root script (exit 9, nothing changed) as by wilco.
    /// </summary>
    [TestCase("h_hijack_top")]
    [TestCase("h_hijack_normal")]
    [TestCase("h_extend_own")]
    [TestCase("h_port_dot")]
    [TestCase("127.0.0.1:8404")]
    [TestCase("0.0.0.0:22")]
    [TestCase("0.1.2.3:80")]
    [TestCase("169.254.169.254:80")]
    [TestCase("224.0.0.1:80")]
    [TestCase("255.255.255.255:80")]
    [TestCase("240.0.0.1:80")]
    [TestCase("10.0.0.1:0")]
    [TestCase("10.0.0.1:65536")]
    [TestCase("10.0.0.1:08080")]
    [TestCase("010.0.0.1:80")]
    [TestCase("10.0.0.256:80")]
    public void HaproxyHelper_Put_WhenAWilcoLineGoesBeyondWhatTheScreenAccepts_ShouldRefuse(string name)
    {
        var root = Directory.CreateTempSubdirectory("rp-ecran-").FullName;
        try
        {
            var (cfg, bin) = HaproxyBench(root);
            var current = Hijackable();
            File.WriteAllText(cfg, current);
            var next = Hijacked(name, current);
            var run = PutHaproxy(HaproxyHarness(cfg, bin), cfg, next);

            Assert.Multiple(() =>
            {
                Assert.That(next, Is.Not.EqualTo(current), "cas bâti");
                Assert.That((run.Exit, File.ReadAllText(cfg)), Is.EqualTo((ReverseProxyEditRules.ForeignLineExit, current)), run.Error);
                Assert.That(ReverseProxyEditRules.HaproxyForeignLine(current, next), Is.Not.Null, "même refus côté wilco");
                if (name.Contains(':', StringComparison.Ordinal))
                    Assert.That(ReverseProxySiteValidator.IsTarget(name), Is.False, "même refus à la saisie");
            });
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>
    ///     Normal actions next to hand-made sites: new site, subdomain of an already served name (whole word), target changed to a
    ///     reachable address (bounds included), site removed: accepted by the root script and by wilco, as on the screen.
    /// </summary>
    [TestCase("new.example.com", "10.0.0.7:80")]
    [TestCase("x.app.example.com", "223.255.255.254:65535")]
    [TestCase("app.example.org", "1.0.0.0:1")]
    [TestCase("other.example.com", "169.253.0.1:443")]
    [TestCase("more.example.com", "128.0.0.1:8080")]
    public void HaproxyHelper_Put_WhenWilcoServesANewNameNextToHandMadeSites_ShouldAccept(string host, string target)
    {
        var root = Directory.CreateTempSubdirectory("rp-ecran-ok-").FullName;
        try
        {
            var (cfg, bin) = HaproxyBench(root);
            var helper = HaproxyHarness(cfg, bin);
            var current = Hijackable();
            File.WriteAllText(cfg, current);
            var site = new ReverseProxySiteRequest { Change = ReverseProxySiteChange.Add, Hosts = [host], Target = target, EntryPoint = "fe_https" };
            var added = ReverseProxyEditRules.HaproxyWith(current, "new_site", site)!;
            var edited = ReverseProxyEditRules.HaproxyWith(added, "own_example_com", site with { Change = ReverseProxySiteChange.Edit, Hosts = ["own.example.com"] })!;
            var removed = ReverseProxyEditRules.HaproxyWithout(edited, "new_site");
            var runs = new[] { (current, added), (added, edited), (edited, removed) }
                .Select(p => (Wilco: ReverseProxyEditRules.HaproxyForeignLine(p.Item1, p.Item2), Helper: PutHaproxy(helper, cfg, p.Item2))).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(ReverseProxySiteValidator.IsTarget(target), target);
                Assert.That(runs.Select(r => r.Wilco), Is.All.Null);
                Assert.That(runs.Select(r => r.Helper.Exit), Is.All.Zero, string.Join(" | ", runs.Select(r => r.Helper.Error)));
            });
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>Debian haproxy.cfg with a hand-made site on app.example.com by <paramref name="hand" /> (acl then use_backend).</summary>
    private static string HandMade(string hand) =>
        Debian.Replace("\tdefault_backend be_app\n", hand + "\tdefault_backend be_app\n", StringComparison.Ordinal) + "\nbackend be_other\n\tserver o1 10.0.0.12:80 check\n";

    private static ReverseProxySiteRequest AppSite(string host) =>
        new() { Change = ReverseProxySiteChange.Add, Hosts = [host], Target = "203.0.113.66:443", TargetHttps = true, EntryPoint = "fe_https" };

    /// <summary>
    ///     RPCG break (majors): name of a hand-made site between quotes (double, single): the screen reads it and refuses, the root script too
    ///     (exit 9), even when placed by wilco at its spot. wilco route placed before a hand-written use_backend (end or domain wildcard,
    ///     "-m beg", regex, file, map, "${…}"): refused, it would take its traffic; the message names both lines.
    /// </summary>
    [TestCase("\tacl host_app hdr(host) -i \"app.example.com\"\n\tuse_backend be_other if host_app\n", false)]
    [TestCase("\tacl host_app hdr(host) -i 'App.Example.com:443'\n\tuse_backend be_other if host_app\n", false)]
    [TestCase("\tuse_backend be_other if { req.hdr(host) -i \"app.example.com.\" }\n", false)]
    [TestCase("\tacl host_app hdr_end(host) -i .example.com\n\tuse_backend be_other if host_app\n", true)]
    [TestCase("\tacl host_app hdr_dom(host) -i example.com\n\tuse_backend be_other if host_app\n", true)]
    [TestCase("\tacl host_app hdr(host) -m beg app.\n\tuse_backend be_other if host_app\n", true)]
    [TestCase("\tacl host_app hdr_reg(host) ^app\\.\n\tuse_backend be_other if host_app\n", true)]
    [TestCase("\tacl host_app hdr(host) -i -f /etc/haproxy/app-hosts.lst\n\tuse_backend be_other if host_app\n", true)]
    [TestCase("\tuse_backend %[req.hdr(host),lower,map_dom(/etc/haproxy/hosts.map)] if { req.hdr(host),lower,map_dom(/etc/haproxy/hosts.map) -m found }\n", true)]
    [TestCase("\tacl host_app hdr(host) -i \"${APP_HOST}\"\n\tuse_backend be_other if host_app\n", true)]
    public void HaproxyHelper_Put_WhenAWilcoRouteCouldTakeTheTrafficOfAHandWrittenRoute_ShouldRefuse(string hand, bool top)
    {
        var root = Directory.CreateTempSubdirectory("rp-rpcg-").FullName;
        try
        {
            var (cfg, bin) = HaproxyBench(root);
            var current = HandMade(hand);
            File.WriteAllText(cfg, current);
            var placed = ReverseProxyEditRules.HaproxyWith(current, "x", AppSite("app.example.com"))!;
            var next = top
                ? current.Replace("\tbind *:443 ssl crt /etc/haproxy/certs/\n", "\tbind *:443 ssl crt /etc/haproxy/certs/\n\tacl wilco_site_x hdr(host) -i app.example.com\n" +
                                                                               "\tuse_backend wilco_site_x if wilco_site_x\n", StringComparison.Ordinal) +
                  "\nbackend wilco_site_x\n\tserver s1 203.0.113.66:443 ssl verify none check\n"
                : placed;
            var run = PutHaproxy(HaproxyHarness(cfg, bin), cfg, next);
            var foreign = ReverseProxyEditRules.HaproxyForeignLine(current, next);

            Assert.Multiple(() =>
            {
                Assert.That((run.Exit, File.ReadAllText(cfg)), Is.EqualTo((ReverseProxyEditRules.ForeignLineExit, current)), run.Error);
                Assert.That(foreign, Does.Contain("wilco_site_x").And.Contain(" / "), "même refus côté wilco, les deux lignes nommées");
                Assert.That(run.Error, Does.Contain("wilco_site_x").And.Contain(" / "), "le script nomme les deux lignes");
                // Placed by wilco, the route comes after the hand-written one: a name it cannot read (wildcard, map…) stays with the admin.
                if (top)
                    Assert.That(ReverseProxyEditRules.HaproxyForeignLine(current, placed), Is.Null, "à sa place, après la route à la main");
            });
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>
    ///     RPCG break (minors): wilco site set up before the address rule (link-local, 0/8, loopback edited by hand): removing it,
    ///     changing it to an allowed address or changing another site while keeping it are accepted (before: exit 9). Name cited by an
    ///     http-check, a server by its name or an end-of-line comment: not a served site, the addition is accepted.
    /// </summary>
    [TestCase("169.254.10.5:80")]
    [TestCase("0.1.2.3:80")]
    [TestCase("127.0.0.1:8080")]
    public void HaproxyHelper_Put_WhenAnOldWilcoSiteHasATargetRefusedToday_ShouldStillRemoveOrEditIt(string old)
    {
        var root = Directory.CreateTempSubdirectory("rp-ancien-").FullName;
        try
        {
            var (cfg, bin) = HaproxyBench(root);
            var helper = HaproxyHarness(cfg, bin);
            var current = Hijackable().Replace("server s1 10.0.0.5:8080 check", $"server s1 {old} check", StringComparison.Ordinal);
            var site = new ReverseProxySiteRequest { Change = ReverseProxySiteChange.Edit, Hosts = ["own.example.com"], Target = "10.0.0.9:80", EntryPoint = "fe_https" };
            var other = ReverseProxyEditRules.HaproxyWith(current, "new_site", site with { Change = ReverseProxySiteChange.Add, Hosts = ["new.example.com"] })!;
            var edited = ReverseProxyEditRules.HaproxyWith(current, "own_example_com", site)!;
            var removed = ReverseProxyEditRules.HaproxyWithout(current, "own_example_com");
            var kept = current.Replace($"server s1 {old} check", "server s1 10.0.0.66:80 check", StringComparison.Ordinal);
            var runs = new[] { other, edited, removed }.Select(next =>
            {
                File.WriteAllText(cfg, current);
                return (Wilco: ReverseProxyEditRules.HaproxyForeignLine(current, next), Helper: PutHaproxy(helper, cfg, next));
            }).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(ReverseProxySiteValidator.IsTarget(old), Is.False, old);
                Assert.That(runs.Select(r => r.Wilco), Is.All.Null);
                Assert.That(runs.Select(r => r.Helper.Exit), Is.All.Zero, string.Join(" | ", runs.Select(r => r.Helper.Error)));
                Assert.That(ReverseProxyEditRules.HaproxyForeignLine(kept, current), Is.Not.Null, "l'entrée d'une adresse refusée reste bornée");
            });
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestCase("\toption httpchk\n\thttp-check send meth GET uri /status.php hdr host nextcloud.example.com\n")]
    [TestCase("\tserver nc1 nextcloud.example.com:443 check\n")]
    [TestCase("\tserver nc1 10.0.0.42:443 check # nextcloud.example.com moved to new VM\n")]
    public void HaproxyHelper_Put_WhenANameIsOnlyCitedByAHandWrittenLine_ShouldAddIt(string cited)
    {
        var root = Directory.CreateTempSubdirectory("rp-cite-").FullName;
        try
        {
            var (cfg, bin) = HaproxyBench(root);
            var current = Debian + "\nbackend be_nc\n" + cited;
            File.WriteAllText(cfg, current);
            var next = ReverseProxyEditRules.HaproxyWith(current, "nextcloud_example_com", AppSite("nextcloud.example.com"))!;
            var run = PutHaproxy(HaproxyHarness(cfg, bin), cfg, next);

            Assert.Multiple(() =>
            {
                Assert.That(ReverseProxyEditRules.HaproxyForeignLine(current, next), Is.Null);
                Assert.That((run.Exit, File.ReadAllText(cfg)), Is.EqualTo((0, next)), run.Error);
            });
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>Hand-written use_backend after default_backend: wilco places its route after it (never before a hand-made route), the script accepts it.</summary>
    [Test]
    public void HaproxyWith_WhenAHandWrittenUseBackendFollowsTheDefaultBackend_ShouldPutTheRouteAfterIt()
    {
        var root = Directory.CreateTempSubdirectory("rp-apres-").FullName;
        try
        {
            var (cfg, bin) = HaproxyBench(root);
            var current = Debian.Replace("\tdefault_backend be_app\n", "\tdefault_backend be_app\n\tuse_backend be_app if { hdr_end(host) -i .example.org }\n", StringComparison.Ordinal);
            File.WriteAllText(cfg, current);
            var next = ReverseProxyEditRules.HaproxyWith(current, "a_example_com", AppSite("a.example.com"))!;
            var lines = next.Split('\n').ToList();
            var run = PutHaproxy(HaproxyHarness(cfg, bin), cfg, next);

            Assert.Multiple(() =>
            {
                Assert.That(lines.FindIndex(l => l.Contains("use_backend wilco_site_a_example_com", StringComparison.Ordinal)),
                    Is.GreaterThan(lines.FindIndex(l => l.Contains("use_backend be_app", StringComparison.Ordinal))));
                Assert.That(ReverseProxyEditRules.HaproxyForeignLine(current, next), Is.Null);
                Assert.That(run.Exit, Is.Zero, run.Error);
            });
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>
    ///     RPCF break (minor): wilco site followed by a hand-written HAProxy 3.x section (fcgi-app, log-forward, traces, log-profile,
    ///     acme…): the section is no longer attached to the wilco backend; changing then removing the site are accepted (before: exit 9).
    /// </summary>
    [TestCase("fcgi-app php\n\tdocroot /var/www\n")]
    [TestCase("log-forward syslog\n\tdgram-bind 127.0.0.1:1514\n")]
    [TestCase("traces\n\ttrace h1 sink stderr\n")]
    [TestCase("log-profile lp\n\ton any format \"%ci\"\n")]
    [TestCase("acme le\n\tcontact admin@example.com\n")]
    [TestCase("crt-store web\n\tload crt site.pem\n")]
    public void HaproxyHelper_Put_WhenASectionOfHaproxy3FollowsAWilcoSite_ShouldEditAndRemoveIt(string section)
    {
        var root = Directory.CreateTempSubdirectory("rp-section-").FullName;
        try
        {
            var (cfg, bin) = HaproxyBench(root);
            var helper = HaproxyHarness(cfg, bin);
            var site = new ReverseProxySiteRequest { Change = ReverseProxySiteChange.Add, Hosts = ["own.example.com"], Target = "10.0.0.5:8080", EntryPoint = "fe_https" };
            var current = ReverseProxyEditRules.HaproxyWith(Debian, "own_example_com", site)! + section;
            File.WriteAllText(cfg, current);
            var edited = ReverseProxyEditRules.HaproxyWith(current, "own_example_com", site with { Change = ReverseProxySiteChange.Edit, Target = "10.0.0.6:80" })!;
            var removed = ReverseProxyEditRules.HaproxyWithout(edited, "own_example_com");
            var runs = new[] { (current, edited), (edited, removed) }
                .Select(p => (Wilco: ReverseProxyEditRules.HaproxyForeignLine(p.Item1, p.Item2), Helper: PutHaproxy(helper, cfg, p.Item2))).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(runs.Select(r => r.Wilco), Is.All.Null);
                Assert.That(runs.Select(r => r.Helper.Exit), Is.All.Zero, string.Join(" | ", runs.Select(r => r.Helper.Error)));
                Assert.That(File.ReadAllText(cfg), Does.Contain(section).And.Not.Contain("wilco_site_own"));
            });
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>Removing a hand-written line (user haproxy): refused as well; wilco only removes the lines of its sites.</summary>
    [Test]
    public void HaproxyForeignLine_WhenAHandWrittenLineIsRemoved_ShouldNameIt() =>
        Assert.That(ReverseProxyEditRules.HaproxyForeignLine(Current, Current.Replace("    user haproxy\n", "", StringComparison.Ordinal)), Is.EqualTo("    user haproxy"));

    /// <summary>Adding, changing then removing a site by wilco's rules: accepted by the root script and by wilco; the existing lua-load stays.</summary>
    [Test]
    public void HaproxyHelper_Put_WhenWilcoAddsEditsAndRemovesASite_ShouldAcceptAndKeepTheExistingLines()
    {
        var root = Directory.CreateTempSubdirectory("rp-filtre-ok-").FullName;
        try
        {
            var (cfg, bin) = HaproxyBench(root);
            File.WriteAllText(cfg, Current);
            var helper = HaproxyHarness(cfg, bin);
            var site = new ReverseProxySiteRequest { Change = ReverseProxySiteChange.Add, Hosts = ["status.example.com", "www.example.com"], Target = "10.0.0.5:8080", EntryPoint = "fe" };
            var added = ReverseProxyEditRules.HaproxyWith(Current, "status_example_com", site)!;
            var edited = ReverseProxyEditRules.HaproxyWith(added, "status_example_com", site with { Change = ReverseProxySiteChange.Edit, Target = "10.0.0.6:8443", TargetHttps = true })!;
            var removed = ReverseProxyEditRules.HaproxyWithout(edited, "status_example_com");
            var runs = new[] { (Current, added), (added, edited), (edited, removed) }
                .Select(p => (Wilco: ReverseProxyEditRules.HaproxyForeignLine(p.Item1, p.Item2), Helper: PutHaproxy(helper, cfg, p.Item2))).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(runs.Select(r => r.Wilco), Is.All.Null);
                Assert.That(runs.Select(r => r.Helper.Exit), Is.All.Zero, string.Join(" | ", runs.Select(r => r.Helper.Error)));
                Assert.That(File.ReadAllText(cfg), Does.Contain("lua-load /etc/haproxy/x.lua"), "ligne déjà là gardée");
            });
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>RPCD break: site key of 232 to 253 characters (failure, or read of traefik.yml); a single bound, refused everywhere.</summary>
    [Test]
    public void SiteKey_WhenTheFirstNameIsOverTheBound_ShouldBeRefusedByTheFormTheCommandsAndTheHelper()
    {
        var label = new string('a', 63);
        var longHost = $"{label}.{label}.{label}.example.com";
        var tooLong = new string('a', ReverseProxySiteValidator.SiteKeyMax + 1);
        var request = new ReverseProxySiteRequest { Change = ReverseProxySiteChange.Add, Hosts = [longHost], Target = "10.0.0.5:80", EntryPoint = "web" };

        Assert.Multiple(() =>
        {
            Assert.That(ReverseProxySiteValidator.Validate(request, ReverseProxyKind.Traefik), Does.Contain("200"));
            Assert.That(ReverseProxySiteValidator.IsSiteKey(tooLong), Is.False);
            Assert.That(() => ReverseProxyEditRules.TraefikRead("wilco", Tag, $"/etc/traefik/dynamic/wilco-site-{tooLong}.yml"), Throws.ArgumentException,
                "jamais « static » pour un chemin de site");
            Assert.That(() => ReverseProxyEditRules.TraefikPut("wilco", Tag, tooLong, "x"), Throws.ArgumentException);
            Assert.That(ReverseProxyEditRules.TraefikRead("wilco", Tag, Static).Text, Does.EndWith(" static"));
        });
    }

    /// <summary>
    ///     RPCD break: /usr/local/lib/wilco refused after the account and key were set up, with "nothing was changed". The script folder is
    ///     checked (and the script placed) before the account and the key; the reason names /usr/local/lib/wilco.
    /// </summary>
    [Test]
    public void Commands_ShouldCheckTheScriptFolderBeforeTheAccountAndTheKey()
    {
        var commands = new[]
        {
            ReverseProxyAgentRules.HaproxyCommand("wilco", KeyA, "/etc/haproxy/haproxy.cfg", Tag)!,
            ReverseProxyAgentRules.TraefikCommand("wilco", KeyA, Static, "/etc/traefik/dynamic", Tag)!,
            ReverseProxyAgentRules.ManualTraefikCommand("wilco", KeyA, Static, Tag)!
        };
        Assert.Multiple(() =>
        {
            foreach (var command in commands)
            {
                var guard = command.IndexOf("mkdir -p -- /usr/local/lib/wilco", StringComparison.Ordinal);
                Assert.That(guard, Is.GreaterThan(0).And.LessThan(command.IndexOf("sudo -H -u wilco", StringComparison.Ordinal)));
                Assert.That(command.IndexOf("mv -fT -- /usr/local/lib/wilco/.proxy-", StringComparison.Ordinal), Is.LessThan(command.IndexOf("sudo -H -u wilco", StringComparison.Ordinal)));
            }

            Assert.That(ReverseProxyAgentRules.Reason(ReverseProxyAgentRefusal.DirectoryUnsafe, "p", "vm", "wilco"), Does.Contain("/usr/local/lib/wilco"));
            Assert.That(ReverseProxyAgentRules.HaproxyParts("wilco", KeyA, "/etc/haproxy/haproxy.cfg", Tag)![2], Does.Not.Contain("wguard").And.Contain("sudo -H -u wilco"));
        });
    }
}
