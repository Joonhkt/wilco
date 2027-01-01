using System.Diagnostics;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     guest-exec unblocked on Alma, Rocky and RHEL (pure core QemuGaRules): the script that goes into the cloud-init snippet and into the
///     command to copy is really run (sh, awk) on copies of /etc/sysconfig/qemu-ga (files reconstructed from the
///     qemu-guest-agent packages of RHEL 8 and 9), never on the test system.
/// </summary>
[TestFixture]
public sealed class QemuGaRulesTests
{
    private const string Header = "# This is a systemd environment file, not a shell script.\n# It provides settings for \"/lib/systemd/system/qemu-guest-agent.service\".\n\n";
    private const string Hook = "\n# Fsfreeze hook script specification.\n# FSFREEZE_HOOK_PATHNAME=/dev/null : disables the feature.\nFSFREEZE_HOOK_PATHNAME=/etc/qemu-ga/fsfreeze-hook\n";
    private const string FileRpcs = "guest-file-open,guest-file-close,guest-file-read,guest-file-write,guest-file-seek,guest-file-flush";

    /// <summary>RHEL 8 (qemu-guest-agent 6.x): blocklist between single quotes, guest-exec last.</summary>
    private static readonly string _Rhel8 = Header + "# Comma-separated blacklist of RPCs to disable, or empty list to enable all.\n#\n# You can get the list of RPC commands using \"qemu-ga --blacklist='?'\".\n# There should be no spaces between commas and commands in the blacklist.\n"
        + $"BLACKLIST_RPC='{FileRpcs},guest-exec,guest-exec-status'\n" + Hook;

    /// <summary>Rocky 9 (unquoted blacklist, guest-exec in the middle).</summary>
    private static readonly string _Rocky9 = Header + "# Comma-separated blacklist of RPCs to disable, or empty list to enable all.\n"
        + $"BLACKLIST_RPC=guest-file-open,guest-file-close,guest-exec,guest-exec-status,guest-file-read,guest-file-write,guest-file-seek,guest-file-flush\n" + Hook;

    /// <summary>Recent Alma 9: FILTER_RPC_ARGS as an allowlist, without guest-exec; a commented line keeps the old variable.</summary>
    private static readonly string _Alma9Allow = Header + "# Filter RPCs (replaces BLACKLIST_RPC).\n# BLACKLIST_RPC=guest-exec,guest-exec-status\n"
        + "FILTER_RPC_ARGS=\"--allow-rpcs=guest-sync-delimited,guest-sync,guest-ping,guest-get-time,guest-set-time,guest-info,guest-shutdown,guest-fsfreeze-status,guest-fsfreeze-freeze,guest-fsfreeze-thaw,guest-fstrim,guest-network-get-interfaces,guest-get-vcpus,guest-get-disks,guest-get-fsinfo,guest-get-host-name,guest-get-users,guest-get-timezone,guest-get-osinfo,guest-get-load\"\n" + Hook;

    /// <summary>Alma 9: FILTER_RPC_ARGS as a blocklist.</summary>
    private static readonly string _Alma9Block = Header + $"FILTER_RPC_ARGS=\"--block-rpcs={FileRpcs},guest-exec,guest-exec-status\"\n" + Hook;

    private string _Dir = "";

    [SetUp]
    public void SetUp() => _Dir = Directory.CreateTempSubdirectory("wilco-qga-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_Dir, true);

    private string Path(string name) => System.IO.Path.Combine(_Dir, name);

    /// <summary>
    ///     Runs the script (sh, on standard input) on this file; returns its output and exit code. The notices of awk itself are left out: recent
    ///     versions of gawk say that an escape of the program is needless, which changes nothing in what the script does.
    /// </summary>
    private static (int Code, string Output) Run(string script, string file)
    {
        var info = new ProcessStartInfo("sh") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        info.ArgumentList.Add("-s");
        info.Environment[QemuGaRules.PathVariable] = file;
        using var process = Process.Start(info)!;
        process.StandardInput.Write(script);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEnd()
                     + string.Join('\n', process.StandardError.ReadToEnd().Split('\n').Where(l => !l.StartsWith("awk: ", StringComparison.Ordinal)));
        Assert.That(process.WaitForExit(20000), Is.True, "le script ne rend pas la main");
        return (process.ExitCode, output);
    }

    private string Fixture(string content)
    {
        var file = Path("qemu-ga");
        File.WriteAllText(file, content);
        return file;
    }

    [Test]
    public void AllRules()
    {
        Scenarios.RunEach(
            SetUp,
            TearDown,
            ("Snippet_ShouldKeepTheAgentPackageAndCarryTheScriptVerbatim", Snippet_ShouldKeepTheAgentPackageAndCarryTheScriptVerbatim),
            ("Script_WhenRhel8BlacklistInApostrophes_ShouldDropOnlyTheTwoExecCommands", Script_WhenRhel8BlacklistInApostrophes_ShouldDropOnlyTheTwoExecCommands),
            ("Script_WhenAlma9AllowList_ShouldAddTheTwoCommandsAndLeaveTheCommentAlone", Script_WhenAlma9AllowList_ShouldAddTheTwoCommandsAndLeaveTheCommentAlone),
            ("Script_WhenRunTwice_ShouldBeIdempotent", Script_WhenRunTwice_ShouldBeIdempotent),
            ("""Script_WhenAlreadyAllowed_ShouldChangeNothingAndKeepNoCopy ("")""", () => Script_WhenAlreadyAllowed_ShouldChangeNothingAndKeepNoCopy("")),
            ("""Script_WhenAlreadyAllowed_ShouldChangeNothingAndKeepNoCopy ("BLACKLIST_RPC=\n")""", () => Script_WhenAlreadyAllowed_ShouldChangeNothingAndKeepNoCopy("BLACKLIST_RPC=\n")),
            ("""Script_WhenAlreadyAllowed_ShouldChangeNothingAndKeepNoCopy ("BLACKLIST_RPC=guest-file-open,guest-file-close\n")""", () => Script_WhenAlreadyAllowed_ShouldChangeNothingAndKeepNoCopy("BLACKLIST_RPC=guest-file-open,guest-file-close\n")),
            ("""Script_WhenAlreadyAllowed_ShouldChangeNothingAndKeepNoCopy ("FILTER_RPC_ARGS=\"--allow-rpcs=guest-ping,guest-exec,guest-exec-status\"\n")""", () => Script_WhenAlreadyAllowed_ShouldChangeNothingAndKeepNoCopy("FILTER_RPC_ARGS=\"--allow-rpcs=guest-ping,guest-exec,guest-exec-status\"\n")),
            ("""Script_WhenAlreadyAllowed_ShouldChangeNothingAndKeepNoCopy ("# BLACKLIST_RPC=guest-exec,guest-exec-status\nFSFREEZE_HOOK_PATHNAME=/etc/qemu-ga/fsfreeze-hook\n")""", () => Script_WhenAlreadyAllowed_ShouldChangeNothingAndKeepNoCopy("# BLACKLIST_RPC=guest-exec,guest-exec-status\nFSFREEZE_HOOK_PATHNAME=/etc/qemu-ga/fsfreeze-hook\n")),
            ("""Script_WhenAlreadyAllowed_ShouldChangeNothingAndKeepNoCopy ("FILTER_RPC_ARGS=\n")""", () => Script_WhenAlreadyAllowed_ShouldChangeNothingAndKeepNoCopy("FILTER_RPC_ARGS=\n")),
            ("Script_WhenNoSysconfigFile_ShouldDoNothing", Script_WhenNoSysconfigFile_ShouldDoNothing),
            ("Script_ShouldOnlyTouchTheTwoExecCommands", Script_ShouldOnlyTouchTheTwoExecCommands),
            ("Script_WhenRocky9ExecInTheMiddle_ShouldKeepTheNeighbours", Script_WhenRocky9ExecInTheMiddle_ShouldKeepTheNeighbours),
            ("Script_WhenAlma9BlockList_ShouldDropThemInsideTheQuotes", Script_WhenAlma9BlockList_ShouldDropThemInsideTheQuotes),
            ("""Script_WhenVariants_ShouldGiveTheExpectedLine ("BLACKLIST_RPC=guest-exec,guest-exec-status\n", "BLACKLIST_RPC=\n", "liste réduite à ces deux commandes : vide, donc tout permis")""", () => Script_WhenVariants_ShouldGiveTheExpectedLine("BLACKLIST_RPC=guest-exec,guest-exec-status\n", "BLACKLIST_RPC=\n", "liste réduite à ces deux commandes : vide, donc tout permis")),
            ("""Script_WhenVariants_ShouldGiveTheExpectedLine ("BLACKLIST_RPC=guest-exec-status,guest-exec\n", "BLACKLIST_RPC=\n", "ordre inversé")""", () => Script_WhenVariants_ShouldGiveTheExpectedLine("BLACKLIST_RPC=guest-exec-status,guest-exec\n", "BLACKLIST_RPC=\n", "ordre inversé")),
            ("""Script_WhenVariants_ShouldGiveTheExpectedLine ("  BLACKLIST_RPC=\"guest-file-open,guest-exec\"\n", "  BLACKLIST_RPC=\"guest-file-open\"\n", "guillemets et retrait")""", () => Script_WhenVariants_ShouldGiveTheExpectedLine("  BLACKLIST_RPC=\"guest-file-open,guest-exec\"\n", "  BLACKLIST_RPC=\"guest-file-open\"\n", "guillemets et retrait")),
            ("""Script_WhenVariants_ShouldGiveTheExpectedLine ("FILTER_RPC_ARGS=\"--allow-rpcs=guest-ping,guest-exec\"\n", "FILTER_RPC_ARGS=\"--allow-rpcs=guest-ping,guest-exec,guest-exec-status\"\n", "guest-exec déjà permis, il manque le statut")""", () => Script_WhenVariants_ShouldGiveTheExpectedLine("FILTER_RPC_ARGS=\"--allow-rpcs=guest-ping,guest-exec\"\n", "FILTER_RPC_ARGS=\"--allow-rpcs=guest-ping,guest-exec,guest-exec-status\"\n", "guest-exec déjà permis, il manque le statut")),
            ("""Script_WhenVariants_ShouldGiveTheExpectedLine ("FILTER_RPC_ARGS=--blacklist=guest-exec,guest-file-read\n", "FILTER_RPC_ARGS=--blacklist=guest-file-read\n", "ancienne option --blacklist")""", () => Script_WhenVariants_ShouldGiveTheExpectedLine("FILTER_RPC_ARGS=--blacklist=guest-exec,guest-file-read\n", "FILTER_RPC_ARGS=--blacklist=guest-file-read\n", "ancienne option --blacklist")));

        void Snippet_ShouldKeepTheAgentPackageAndCarryTheScriptVerbatim()
        {
            var snippet = NodeSshRules.AgentSnippet;
            var lines = snippet.Split('\n');
            var start = Array.IndexOf(lines, "    content: |") + 1;
            var body = lines.Skip(start).TakeWhile(l => l.StartsWith("      ", StringComparison.Ordinal)).Select(l => l[6..]);

            Assert.Multiple(() =>
            {
                Assert.That(snippet, Does.StartWith("#cloud-config\npackages:\n  - qemu-guest-agent\nwrite_files:\n  - path: /usr/local/sbin/wilco-qga-exec\n    permissions: \"0755\"\n"));
                Assert.That(string.Join('\n', body), Is.EqualTo(QemuGaRules.Script), "le script du snippet est celui de la commande à copier");
                Assert.That(snippet, Does.EndWith("runcmd:\n  - [systemctl, enable, --now, qemu-guest-agent]\n  - [sh, /usr/local/sbin/wilco-qga-exec]\n"), "agent démarré, puis débloqué");
                Assert.That(snippet.AsSpan().IndexOfAnyExceptInRange((char)0, (char)127), Is.EqualTo(-1), "ASCII pur");
                Assert.That(snippet, Does.Not.Contain("'"), "le snippet passe entre apostrophes dans le script du nœud");
                Assert.That(snippet, Does.Not.Contain("\t").And.Not.Contain("\r"));
                Assert.That(lines.Where(l => l.Trim().Length == 0 && l.Length > 0), Is.Empty);
            });
        }

        void Script_WhenRhel8BlacklistInApostrophes_ShouldDropOnlyTheTwoExecCommands()
        {
            var file = Fixture(_Rhel8);

            var (code, output) = Run(QemuGaRules.Script, file);

            Assert.Multiple(() =>
            {
                Assert.That(code, Is.EqualTo(0), output);
                Assert.That(File.ReadAllText(file), Is.EqualTo(_Rhel8.Replace(",guest-exec,guest-exec-status", "", StringComparison.Ordinal)), "le reste du fichier, commentaires compris, est intact");
                Assert.That(File.ReadAllText(file), Does.Contain($"BLACKLIST_RPC='{FileRpcs}'"), "guest-file-* restent bloquées");
                Assert.That(File.ReadAllText(Path("qemu-ga.wilco-bak")), Is.EqualTo(_Rhel8), "copie de l'ancien fichier");
                Assert.That(output, Does.Contain("guest-exec allowed"));
                Assert.That(Directory.GetFiles(_Dir).Select(System.IO.Path.GetFileName), Is.EquivalentTo(new[] { "qemu-ga", "qemu-ga.wilco-bak" }), "aucun fichier de travail laissé");
            });
        }

        void Script_WhenAlma9AllowList_ShouldAddTheTwoCommandsAndLeaveTheCommentAlone()
        {
            var file = Fixture(_Alma9Allow);

            var (code, output) = Run(QemuGaRules.Script, file);
            var text = File.ReadAllText(file);

            Assert.Multiple(() =>
            {
                Assert.That(code, Is.EqualTo(0), output);
                Assert.That(text, Does.Contain("guest-get-load,guest-exec,guest-exec-status\"\n"), "ajoutées en fin de liste, guillemet refermé");
                Assert.That(text, Does.Contain("# BLACKLIST_RPC=guest-exec,guest-exec-status\n"), "le commentaire n'est pas touché");
                Assert.That(text, Does.EndWith(Hook), "la suite du fichier est intacte");
            });
        }

        void Script_WhenRunTwice_ShouldBeIdempotent()
        {
            var file = Fixture(_Rhel8);
            Run(QemuGaRules.Script, file);
            var first = File.ReadAllText(file);

            var (code, output) = Run(QemuGaRules.Script, file);

            Assert.Multiple(() =>
            {
                Assert.That(code, Is.EqualTo(0));
                Assert.That(File.ReadAllText(file), Is.EqualTo(first));
                Assert.That(output, Is.Empty);
            });
        }

        void Script_WhenAlreadyAllowed_ShouldChangeNothingAndKeepNoCopy(string content)
        {
            var file = Fixture(content);

            var (code, output) = Run(QemuGaRules.Script, file);

            Assert.Multiple(() =>
            {
                Assert.That(code, Is.EqualTo(0), output);
                Assert.That(File.ReadAllText(file), Is.EqualTo(content));
                Assert.That(Directory.GetFiles(_Dir), Has.Length.EqualTo(1), "pas de copie ni de reste");
                Assert.That(output, Is.Empty, "rien n'est dit, l'agent n'est pas relancé");
            });
        }

        void Script_WhenNoSysconfigFile_ShouldDoNothing()
        {
            var file = Path("absent");

            var (code, output) = Run(QemuGaRules.Script, file);

            Assert.Multiple(() =>
            {
                Assert.That(code, Is.EqualTo(0), "Debian et Ubuntu : pas de /etc/sysconfig/qemu-ga");
                Assert.That(output, Is.Empty);
                Assert.That(Directory.GetFileSystemEntries(_Dir), Is.Empty);
            });
        }

        void Script_ShouldOnlyTouchTheTwoExecCommands()
        {
            Assert.Multiple(() =>
            {
                Assert.That(QemuGaRules.Script.Count(c => c == '\''), Is.Zero, "pas d'apostrophe");
                Assert.That(QemuGaRules.Script, Does.Not.Contain("guest-file").And.Not.Contain("guest-shutdown"));
                Assert.That(QemuGaRules.SysconfigPath, Is.EqualTo("/etc/sysconfig/qemu-ga"));
            });
        }

        void Script_WhenRocky9ExecInTheMiddle_ShouldKeepTheNeighbours()
        {
            var file = Fixture(_Rocky9);

            Run(QemuGaRules.Script, file);

            Assert.That(File.ReadAllText(file), Does.Contain($"\nBLACKLIST_RPC={FileRpcs}\n"));
        }

        void Script_WhenAlma9BlockList_ShouldDropThemInsideTheQuotes()
        {
            var file = Fixture(_Alma9Block);

            Run(QemuGaRules.Script, file);

            Assert.That(File.ReadAllText(file), Does.Contain($"FILTER_RPC_ARGS=\"--block-rpcs={FileRpcs}\"\n"));
        }

        void Script_WhenVariants_ShouldGiveTheExpectedLine(string before, string after, string why)
        {
            var file = Fixture(before);

            Run(QemuGaRules.Script, file);

            Assert.That(File.ReadAllText(file), Is.EqualTo(after), why);
        }
    }

    [Test]
    public void ManualCommand_ShouldRunTheSameScriptFromAPastedHeredoc()
    {
        var file = Fixture(_Rocky9);
        var command = QemuGaRules.ManualCommand;
        Assume.That(command, Does.StartWith("sudo sh -s <<\\WILCO_QGA\n"));

        var (code, output) = Run(command["sudo ".Length..], file);

        Assert.Multiple(() =>
        {
            Assert.That(code, Is.EqualTo(0), output);
            Assert.That(File.ReadAllText(file), Does.Contain($"\nBLACKLIST_RPC={FileRpcs}\n"));
            Assert.That(command, Does.EndWith("\nWILCO_QGA\n"));
        });
    }
}
