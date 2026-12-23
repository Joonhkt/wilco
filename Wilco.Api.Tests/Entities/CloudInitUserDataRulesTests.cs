using System.Diagnostics;
using System.Text;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Free-form user-data of a VM (pure core CloudInitUserDataRules): fixed file name, content passed in base64 never
///     interpreted, size and "#cloud-config" checked, "cicustom" touched only in its Wilco user= part, storages that already take
///     snippets; "snippet-user" and "snippet-user-remove" verbs run in a shell with a fake pvesm.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class CloudInitUserDataRulesTests
{
    private const string Evil = "#cloud-config\nruncmd:\n  - echo '$(touch /tmp/pwned)' \"`id`\" ; rm -rf / \\ && exit 0\n";

    private static StorageSummary Storage(string id, string node, string content, bool active = true, bool shared = false) =>
        new() { DatacenterId = "dc", Storage = id, Node = node, Content = content, Active = active, Shared = shared };

    // --- Invariant 2: fixed name, checked argument, content as data ---

    [Test]
    public void FileName_WhenAnyVm_ShouldBeFixedByTheVmNumber()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CloudInitUserDataRules.FileName(101), Is.EqualTo("wilco-101-user.yaml"));
            Assert.That(CloudInitUserDataRules.Volume("nfs-snip", 101), Is.EqualTo("nfs-snip:snippets/wilco-101-user.yaml"));
        });
    }

    [TestCase("local", 101, "local:101")]
    [TestCase("nfs-snip.1", 999_999_999, "nfs-snip.1:999999999")]
    [TestCase("../etc", 101, null)]
    [TestCase("local/x", 101, null)]
    [TestCase("local;reboot", 101, null)]
    [TestCase("local", 99, null)]
    [TestCase("", 101, null)]
    [TestCase(null, 101, null)]
    public void Argument_WhenStorageOrVmIsChecked_ShouldBeStorageColonVmOrNull(string? storage, int vmId, string? expected) =>
        Assert.That(CloudInitUserDataRules.Argument(storage, vmId), Is.EqualTo(expected));

    [Test]
    public void Input_WhenContentHasShellCharacters_ShouldBeOneBase64LineThatDecodesVerbatim()
    {
        var input = CloudInitUserDataRules.Input(Evil);

        Assert.Multiple(() =>
        {
            Assert.That(input, Does.Match("^[A-Za-z0-9+/=]+$"), "alphabet base64 seul : rien que le shell puisse lire");
            Assert.That(Encoding.UTF8.GetString(Convert.FromBase64String(input)), Is.EqualTo(Evil));
        });
    }

    // --- Invariant 4: the audit keeps the hash, never the content ---

    [Test]
    public void AuditDetails_WhenContentHoldsASecret_ShouldKeepOnlyItsHashAndSize()
    {
        const string content = "#cloud-config\npassword: S3cr3t-Value\n";

        var details = CloudInitUserDataRules.AuditDetails(content);

        Assert.Multiple(() =>
        {
            Assert.That(details, Does.Not.Contain("S3cr3t"));
            Assert.That(details, Does.Contain("sha256=" + CloudInitUserDataRules.Hash(content)).And.Contain($"{Encoding.UTF8.GetByteCount(content)} octets"));
            Assert.That(CloudInitUserDataRules.Hash(content), Does.Match("^[0-9a-f]{64}$"));
        });
    }

    // --- Invariant 3: size (setting) and "#cloud-config" ---

    [Test]
    public void Refusal_WhenContainsNul_ShouldNotTalkAboutTheHeader()
    {
        var refusal = CloudInitUserDataRules.Refusal("#cloud-config\npackages: [htop]\0\n", 1024);

        Assert.Multiple(() =>
        {
            Assert.That(refusal, Is.Not.Null);
            Assert.That(refusal, Is.Not.EqualTo(Messages.CloudInitUserData_NoHeader), "l'en-tête est bon : ce n'est pas lui qui est refusé");
            Assert.That(refusal, Is.EqualTo(Messages.CloudInitUserData_NulChar));
        });
    }

    [Test]
    public void Refusal_WhenContentIsEmptyTooLargeOrWithoutHeader_ShouldRefuse()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CloudInitUserDataRules.Refusal("#cloud-config\npackages: [htop]\n", 1024), Is.Null);
            Assert.That(CloudInitUserDataRules.Refusal("#cloud-config\r\npackages: [htop]\r\n", 1024), Is.Null, "fin de ligne Windows");
            Assert.That(CloudInitUserDataRules.Refusal("", 1024), Is.Not.Null);
            Assert.That(CloudInitUserDataRules.Refusal("  \n", 1024), Is.Not.Null);
            Assert.That(CloudInitUserDataRules.Refusal("packages: [htop]\n", 1024), Is.Not.Null, "sans #cloud-config");
            Assert.That(CloudInitUserDataRules.Refusal("#!/bin/sh\nreboot\n", 1024), Is.Not.Null, "un script n'est pas un cloud-config");
            Assert.That(CloudInitUserDataRules.Refusal(" #cloud-config\n", 1024), Is.Not.Null, "première ligne exacte");
            Assert.That(CloudInitUserDataRules.Refusal("#cloud-config\n" + new string('a', 2000), 1024), Is.Not.Null, "au-delà du réglage");
            Assert.That(CloudInitUserDataRules.Refusal("#cloud-config\n" + new string('a', 70_000), int.MaxValue), Is.Not.Null, "borne du script");
            Assert.That(CloudInitUserDataRules.Refusal("#cloud-config\na: \0\n", 1024), Is.Not.Null, "caractère nul");
        });
    }

    [Test]
    public void Setting_WhenRead_ShouldDefaultTo16KbAndStayUnderTheScriptBound()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ModelesSettings.UserDataMaxKb.Default, Is.EqualTo("16"));
            Assert.That(ModelesSettings.UserDataMaxKb.Max * 1024, Is.LessThanOrEqualTo(CloudInitUserDataRules.ScriptMaxBytes));
        });
    }

    // --- Invariant 5: "cicustom" touched only in its Wilco user= part ---

    [TestCase(null, "user=snip:snippets/wilco-101-user.yaml")]
    [TestCase("vendor=local:snippets/wilco-agent.yaml", "vendor=local:snippets/wilco-agent.yaml,user=snip:snippets/wilco-101-user.yaml")]
    [TestCase("user=local:snippets/mine.yaml,network=local:snippets/n.yaml", "network=local:snippets/n.yaml,user=snip:snippets/wilco-101-user.yaml")]
    public void WithUser_WhenSet_ShouldCiteTheWilcoFileAndKeepTheOtherParts(string? existing, string expected) =>
        Assert.That(CloudInitUserDataRules.WithUser(existing, "snip", 101), Is.EqualTo(expected));

    [TestCase("user=snip:snippets/wilco-101-user.yaml", "")]
    [TestCase("user=snip:snippets/wilco-101-user.yaml, vendor=local:snippets/wilco-agent.yaml", "vendor=local:snippets/wilco-agent.yaml")]
    [TestCase("user=snip:snippets/mine.yaml", null)]
    [TestCase("user=snip:snippets/wilco-102-user.yaml", null)]
    [TestCase("vendor=local:snippets/wilco-agent.yaml", null)]
    [TestCase(null, null)]
    public void WithoutUser_WhenRemoved_ShouldDropOnlyTheWilcoFileOfThisVm(string? existing, string? expected) =>
        Assert.That(CloudInitUserDataRules.WithoutUser(existing, 101), Is.EqualTo(expected));

    // --- Invariant 1: only a storage that already takes snippets ---

    [Test]
    public void Storages_WhenSomeTakeNoSnippets_ShouldListOnlyActiveOnesWithSnippetsSharedFirst()
    {
        StorageSummary[] storages =
        [
            Storage("local", "pve1", "iso,vztmpl,backup"), Storage("zlocal", "pve1", "snippets,iso"), Storage("cephfs", "pve1", "snippets", shared: true),
            Storage("off", "pve1", "snippets", active: false), Storage("other", "pve2", "snippets")
        ];

        Assert.That(CloudInitUserDataRules.Storages("pve1", storages), Is.EqualTo(new[] { "cephfs", "zlocal" }));
    }

    [Test]
    public void Command_WhenUserData_ShouldNeedVersion56AndCountAsAWrite()
    {
        Assert.Multiple(() =>
        {
            Assert.That(NodeSshRules.MinVersion(NodeSshCommand.SnippetUser), Is.EqualTo(56));
            Assert.That(NodeSshRules.MinVersion(NodeSshCommand.SnippetUserRemove), Is.EqualTo(56));
            Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(56));
            Assert.That(NodeSshRules.Modifies(NodeSshCommand.SnippetUser), Is.True, "veto d'armement et audit");
            Assert.That(NodeSshRules.Modifies(NodeSshCommand.SnippetUserRemove), Is.True, "veto d'armement et audit");
            Assert.That(NodeSshRules.Wire(NodeSshCommand.SnippetUser, "snip:101"), Is.EqualTo("snippet-user snip:101"));
            Assert.That(NodeSshRules.Wire(NodeSshCommand.SnippetUserRemove, "snip:101"), Is.EqualTo("snippet-user-remove snip:101"));
        });
    }

    // --- Node script run in a shell ---

    private string _Root = "";

    private string Harness()
    {
        var script = NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal);
        var start = script.IndexOf("snippet-user) ", StringComparison.Ordinal);
        var end = script.IndexOf("fi ;;", script.IndexOf("snippet-user-remove) ", StringComparison.Ordinal), StringComparison.Ordinal) + "fi ;;".Length;
        var body = script[start..end].Replace("/etc/pve/nodes", _Root + "/etc/pve/nodes", StringComparison.Ordinal);
        return "set -eu\nset -f\nnode=test\nset -- ${SSH_ORIGINAL_COMMAND:-}\ncmd=${1:-}\narg=${2:-}\n"
               + "refuse() { echo \"commande refusée : ${SSH_ORIGINAL_COMMAND:-}\" >&2; exit 2; }\ncase \"$cmd\" in\n  " + body + "\n  *) refuse ;;\nesac\n";
    }

    private (int Exit, string Output) Run(string command, string? stdin)
    {
        // Input read from a file of the test folder: a refusal exits without reading the input, and a write
        // into an already closed pipe ("Broken pipe") made the test flaky under load.
        var input = Path.Combine(_Root, "stdin");
        File.WriteAllText(input, stdin ?? "");
        var info = new ProcessStartInfo("sh") { RedirectStandardOutput = true, RedirectStandardError = true };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add("exec < \"$WILCO_TEST_STDIN\"\n" + Harness());
        info.Environment["SSH_ORIGINAL_COMMAND"] = command;
        info.Environment["WILCO_TEST_STDIN"] = input;
        info.Environment["PATH"] = _Root + "/bin:" + Environment.GetEnvironmentVariable("PATH");
        using var process = Process.Start(info)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd() + error.GetAwaiter().GetResult();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    private string Snippets(string storage) => Path.Combine(_Root, "store", storage, "snippets");

    [SetUp]
    public void SetUp()
    {
        if (!File.Exists("/bin/sh") || File.Exists("/etc/pve/storage.cfg"))
            Assert.Ignore("pas de /bin/sh, ou un vrai nœud Proxmox");
        _Root = Directory.CreateTempSubdirectory("userdata-").FullName;
        Directory.CreateDirectory(Path.Combine(_Root, "bin"));
        Directory.CreateDirectory(Path.Combine(_Root, "etc/pve/nodes/test/qemu-server"));
        File.WriteAllText(Path.Combine(_Root, "etc/pve/nodes/test/qemu-server/101.conf"), "name: vm\n");
        // Fake pvesm: "snip" takes snippets, "local" does not; "path" returns a path under the temporary folder.
        var pvesm = Path.Combine(_Root, "bin/pvesm");
        File.WriteAllText(pvesm, "#!/bin/sh\ncase \"$1\" in\n  status) echo 'Name Type Status'; echo 'snip dir active' ;;\n"
                                 + $"  path) st=${{2%%:*}}; echo \"{_Root}/store/$st/${{2#*:}}\" ;;\nesac\n");
        if (OperatingSystem.IsLinux())
            File.SetUnixFileMode(pvesm, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    [TearDown]
    public void TearDown()
    {
        if (_Root.Length > 0 && Directory.Exists(_Root))
            Directory.Delete(_Root, true);
    }

    [Test]
    public void SnippetUser_WhenContentHasShellCharacters_ShouldWriteItVerbatimUnderTheFixedName()
    {
        var (exit, output) = Run("snippet-user snip:101", CloudInitUserDataRules.Input(Evil));
        var file = Path.Combine(Snippets("snip"), "wilco-101-user.yaml");

        Assert.Multiple(() =>
        {
            Assert.That(exit, Is.Zero, output);
            Assert.That(File.ReadAllText(file), Is.EqualTo(Evil), "écrit tel quel, jamais interprété");
            Assert.That(output, Does.Contain("sha256=" + CloudInitUserDataRules.Hash(Evil)).And.Contain("snippet=snip:snippets/wilco-101-user.yaml"));
            Assert.That(File.Exists("/tmp/pwned"), Is.False);
        });
    }

    [Test]
    public void SnippetUser_WhenTheStorageTakesNoSnippets_ShouldRefuseWithCode3AndWriteNothing()
    {
        var (exit, output) = Run("snippet-user local:101", CloudInitUserDataRules.Input("#cloud-config\na: 1\n"));

        Assert.Multiple(() =>
        {
            Assert.That(exit, Is.EqualTo(3), output);
            Assert.That(output, Does.Contain("no snippets content"));
            Assert.That(Directory.Exists(Path.Combine(_Root, "store/local")), Is.False, "jamais activé ni créé");
        });
    }

    [TestCase("snippet-user ../x:101")]
    [TestCase("snippet-user snip:../../etc/passwd")]
    [TestCase("snippet-user snip:101 extra")]
    [TestCase("snippet-user snip")]
    [TestCase("snippet-user-remove snip:1/../x")]
    public void SnippetUser_WhenTheArgumentIsNotStorageColonVm_ShouldRefuseWithCode2(string command)
    {
        var (exit, output) = Run(command, CloudInitUserDataRules.Input("#cloud-config\na: 1\n"));

        Assert.Multiple(() =>
        {
            Assert.That(exit, Is.EqualTo(2), output);
            Assert.That(Directory.Exists(Path.Combine(_Root, "store")), Is.False);
        });
    }

    [Test]
    public void SnippetUser_WhenTheVmIsNotOnTheNode_ShouldRefuseWithCode3()
    {
        var (exit, output) = Run("snippet-user snip:102", CloudInitUserDataRules.Input("#cloud-config\na: 1\n"));

        Assert.That(exit, Is.EqualTo(3), output);
    }

    [TestCase("#!/bin/sh\nreboot\n", 3)]
    [TestCase("", 2)]
    public void SnippetUser_WhenTheContentIsNotACloudConfig_ShouldRefuseAndLeaveNoFile(string content, int code)
    {
        var (exit, output) = Run("snippet-user snip:101", content.Length == 0 ? "" : CloudInitUserDataRules.Input(content));

        Assert.Multiple(() =>
        {
            Assert.That(exit, Is.EqualTo(code), output);
            Assert.That(Directory.Exists(Snippets("snip")) ? Directory.GetFiles(Snippets("snip")) : [], Is.Empty, "ni le fichier ni son .new");
        });
    }

    [Test]
    public void SnippetUser_WhenTheInputIsNotBase64OrTooLong_ShouldRefuseWithCode2()
    {
        var (notBase64, _) = Run("snippet-user snip:101", "#cloud-config $(reboot)");
        var (tooLong, _) = Run("snippet-user snip:101", CloudInitUserDataRules.Input("#cloud-config\n" + new string('a', CloudInitUserDataRules.ScriptMaxBytes)));

        Assert.Multiple(() =>
        {
            Assert.That(notBase64, Is.EqualTo(2));
            Assert.That(tooLong, Is.EqualTo(2));
        });
    }

    [Test]
    public void SnippetUserRemove_WhenOtherSnippetsAreThere_ShouldDeleteOnlyTheWilcoFileOfThisVm()
    {
        Directory.CreateDirectory(Snippets("snip"));
        foreach (var name in new[] { "wilco-101-user.yaml", "wilco-102-user.yaml", "wilco-agent.yaml", "mine.yaml" })
            File.WriteAllText(Path.Combine(Snippets("snip"), name), "#cloud-config\n");

        var (exit, output) = Run("snippet-user-remove snip:101", null);
        var (again, second) = Run("snippet-user-remove snip:101", null);

        Assert.Multiple(() =>
        {
            Assert.That(exit, Is.Zero, output);
            Assert.That(output, Does.Contain("removed=snip:snippets/wilco-101-user.yaml"));
            Assert.That(Directory.GetFiles(Snippets("snip")).Select(Path.GetFileName).Order(StringComparer.Ordinal),
                Is.EqualTo(new[] { "mine.yaml", "wilco-102-user.yaml", "wilco-agent.yaml" }));
            Assert.That((again, second.Trim()), Is.EqualTo((0, "absent=snip:snippets/wilco-101-user.yaml")));
        });
    }

    [Test]
    public void Script_WhenUserDataVerbsArePlaced_ShouldStayAsciiWithoutTemplateMarks()
    {
        var script = NodeSshRules.NodeScript();
        var start = script.IndexOf("snippet-user) ", StringComparison.Ordinal);
        var end = script.IndexOf("fi ;;", script.IndexOf("snippet-user-remove) ", StringComparison.Ordinal), StringComparison.Ordinal);

        Assert.Multiple(() =>
        {
            Assert.That(script[start..end].AsSpan().IndexOfAnyExceptInRange((char)0, (char)127), Is.EqualTo(-1));
            Assert.That(script, Does.Not.Contain("@UDMAX"));
        });
    }
}
