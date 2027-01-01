using System.Diagnostics;
using System.Security.Cryptography;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Maintenance script: "self-update" only accepts a script signed by Wilco (signed_body function run
///     in a shell with openssl), and the pasted install command replaces only the key's line in authorized_keys.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class NodeScriptSigningRunTests
{
    private const string Blob = "AAAAE2VjZHNhLXNoYTItbmlzdHAyNTYAAAAIbmlzdHAyNTYAAABBBKey";
    private const string KeyLine = $"ecdsa-sha2-nistp256 {Blob} wilco-maintenance";
    private const string Other1 = "ssh-rsa AAAAB3NzaC1yc2EAAAADAQABAAABAQDother root@pve1";
    private const string Other2 = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOther2 root@pve2";

    private string _Dir = "";

    [SetUp]
    public void SetUp()
    {
        if (!File.Exists("/bin/sh") || !File.Exists("/usr/bin/openssl") || File.Exists("/etc/pve/storage.cfg"))
            Assert.Ignore("pas de /bin/sh ou d'openssl, ou un vrai nœud Proxmox");
        _Dir = Directory.CreateTempSubdirectory("wilco-sign-").FullName;
    }

    [TearDown]
    public void TearDown()
    {
        if (_Dir.Length > 0 && Directory.Exists(_Dir))
            Directory.Delete(_Dir, true);
    }

    [Test]
    public void SignedBody_WhenScenarios_ShouldAcceptOnlyWilcoSignature() => Scenarios.RunEach(SetUp, TearDown,
        ("script signé : accepté, la ligne de signature retirée", () =>
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var payload = NodeScriptSigning.Sign("#!/bin/sh\necho é\n", key);
            var (exit, body) = RunSigned(NodeScriptSigning.PublicKey(key), payload);
            Assert.That(exit, Is.Zero);
            Assert.That(body, Is.EqualTo("#!/bin/sh\necho é\n"));
            Assert.That(NodeScriptSigning.Verify(payload, NodeScriptSigning.PublicKey(key)), Is.EqualTo("#!/bin/sh\necho é\n"));
        }),
        ("script modifié après signature : refusé", () =>
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var payload = NodeScriptSigning.Sign("#!/bin/sh\necho ok\n", key).Replace("echo ok", "echo ko", StringComparison.Ordinal);
            Assert.That(RunSigned(NodeScriptSigning.PublicKey(key), payload).Exit, Is.Not.Zero);
            Assert.That(NodeScriptSigning.Verify(payload, NodeScriptSigning.PublicKey(key)), Is.Null);
        }),
        ("script non signé : refusé", () =>
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            Assert.That(RunSigned(NodeScriptSigning.PublicKey(key), "#!/bin/sh\necho ok\n").Exit, Is.Not.Zero);
        }),
        ("signé par une autre clé : refusé", () =>
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            Assert.That(RunSigned(NodeScriptSigning.PublicKey(key), NodeScriptSigning.Sign("#!/bin/sh\n", other)).Exit, Is.Not.Zero);
        }),
        ("script sans clé posée : tout remplacement refusé", () =>
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            Assert.That(RunSigned("", NodeScriptSigning.Sign("#!/bin/sh\n", key)).Exit, Is.Not.Zero);
        }),
        ("script porte la clé, la marque, le refus non signé et le shell sous pseudo-terminal", () =>
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var script = NodeSshRules.NodeScript(NodeScriptSigning.PublicKey(key));
            Assert.That(script, Does.Contain($"signing_key='{NodeScriptSigning.PublicKey(key)}'"));
            Assert.That(script, Does.Contain($"sig_marker='{NodeScriptSigning.Marker}'"));
            Assert.That(script, Does.Contain("script non signé par Wilco : rien n'est remplacé"));
            Assert.That(script, Does.Contain("[ -t 0 ] && [ -t 1 ] ||"));
            Assert.That(() => NodeSshRules.NodeScript("pas une clé"), Throws.ArgumentException);
        }));

    /// <summary>"self-update" really played: a script signed one day never brings its old faults back, the same version repairs the one in place.</summary>
    [TestCase("1.0.0-beta.4", "1.0.0-beta.3", false)]
    [TestCase("1.0.0-beta.4", "67", false)]
    [TestCase("1.0.0-beta.10", "1.0.0-beta.9", false)]
    [TestCase("1.0.0-rc.1", "1.0.0-beta.12", false)]
    [TestCase("1.0.0", "1.0.0-rc.2", false)]
    [TestCase("1.0.0.1", "1.0.0", false)]
    [TestCase("67", "9", false)]
    [TestCase("1.0.0-beta.4", "1.0.0-beta.4", true)]
    [TestCase("1.0.0-beta.9", "1.0.0-beta.10", true)]
    [TestCase("1.0.0-beta.4", "1.0.0", true)]
    [TestCase("1.0.0", "1.0.0.1", true)]
    [TestCase("67", "1.0.0-beta.4", true)]
    public void SelfUpdate_WhenTheSignedScriptIsOlder_ShouldKeepTheOneInPlace(string inPlace, string received, bool taken)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var file = Path.Combine(_Dir, "wilco-maint");
        var script = NodeSshRules.NodeScript(NodeScriptSigning.PublicKey(key)).Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace(NodeSshRules.ScriptVersionText, inPlace, StringComparison.Ordinal).Replace($"self={NodeSshRules.ScriptPath}", $"self='{file}'", StringComparison.Ordinal)
            .Replace("\nsigning_key=", $"\nroot='{_Dir}'\nsigning_key=", StringComparison.Ordinal);
        File.WriteAllText(file, script);
        var bin = Directory.CreateDirectory(Path.Combine(_Dir, "bin")).FullName;
        File.WriteAllText(Path.Combine(bin, "hostname"), "#!/bin/sh\necho pve1\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(Path.Combine(bin, "hostname"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var update = $"#!/bin/sh\n# wilco-maint version={received}\necho replaced\n";
        var frame = Path.Combine(_Dir, "frame");
        File.WriteAllText(frame, NodeScriptSigning.Sign(update, key));

        var (exit, output) = Run($"PATH='{bin}':/usr/bin:/bin SSH_ORIGINAL_COMMAND=self-update sh '{file}' <'{frame}'\n");

        Assert.Multiple(() =>
        {
            Assert.That(exit, Is.EqualTo(taken ? 0 : 3), output);
            Assert.That(output, taken ? Is.EqualTo("replaced\n") : Does.Contain($"({received}) plus ancien que celui de pve1 ({inPlace})"));
            Assert.That(File.ReadAllText(file), Is.EqualTo(taken ? update : script));
            Assert.That(File.Exists(file + ".new"), Is.False);
        });
    }

    [Test]
    public void AuthorizedKeyCommand_WhenScenarios_ShouldReplaceOnlyTheKeyLine() => Scenarios.RunEach(SetUp, TearDown,
        ("clé absente : ajoutée, les autres lignes intactes, pas de copie", () =>
        {
            var ak = Write($"{Other1}\n{Other2}\n");
            RunAk(ak);
            Assert.That(File.ReadAllText(ak), Is.EqualTo($"{Other1}\n{Other2}\n{NodeSshRules.AuthorizedKeyLine(KeyLine)}\n"));
            Assert.That(Backups(), Is.Empty);
        }),
        ("ancienne ligne restrict,command= entre deux clés : remplacée à sa place, copie gardée", () =>
        {
            var before = $"{Other1}\nrestrict,command=\"{NodeSshRules.ScriptPath}\" {KeyLine}\n{Other2}\n";
            var ak = Write(before);
            RunAk(ak);
            Assert.That(File.ReadAllText(ak), Is.EqualTo($"{Other1}\n{NodeSshRules.AuthorizedKeyLine(KeyLine)}\n{Other2}\n"));
            Assert.That(Backups().Select(File.ReadAllText), Is.EqualTo(new[] { before }));
        }),
        ("ligne déjà juste : rien ne change, pas de copie", () =>
        {
            var before = $"{Other1}\n{NodeSshRules.AuthorizedKeyLine(KeyLine)}\n";
            var ak = Write(before);
            RunAk(ak);
            RunAk(ak);
            Assert.That(File.ReadAllText(ak), Is.EqualTo(before));
            Assert.That(Backups(), Is.Empty);
        }),
        ("fichier absent : créé avec la ligne", () =>
        {
            var ak = Path.Combine(_Dir, "authorized_keys");
            RunAk(ak);
            Assert.That(File.ReadAllText(ak), Is.EqualTo(NodeSshRules.AuthorizedKeyLine(KeyLine) + "\n"));
        }),
        ("commande d'installation : la ligne avec pty", () =>
            Assert.That(NodeSshRules.InstallCommand(KeyLine), Does.Contain($"restrict,pty,command=\"{NodeSshRules.ScriptPath}\" {KeyLine}"))));

    private string Write(string text)
    {
        var path = Path.Combine(_Dir, "authorized_keys");
        File.WriteAllText(path, text);
        return path;
    }

    private IEnumerable<string> Backups() => Directory.GetFiles(_Dir, "authorized_keys.wilco-*");

    private static void RunAk(string path) => Assert.That(Run(NodeSshRules.AuthorizedKeyCommand(KeyLine, path)).Exit, Is.Zero);

    private (int Exit, string Body) RunSigned(string publicKey, string payload)
    {
        var script = NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal);
        var start = script.IndexOf("signed_body() {", StringComparison.Ordinal);
        var function = script[start..(script.IndexOf("\n}\n", start, StringComparison.Ordinal) + 3)];
        var file = Path.Combine(_Dir, "new");
        File.WriteAllText(file, payload);
        var (exit, _) = Run($"set -eu\nsigning_key='{publicKey}'\nsig_marker='{NodeScriptSigning.Marker}'\n{function}signed_body '{file}'\n");
        return (exit, File.Exists(file) ? File.ReadAllText(file) : "");
    }

    private static (int Exit, string Output) Run(string script)
    {
        var start = new ProcessStartInfo("/bin/sh") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using var process = Process.Start(start)!;
        process.StandardInput.Write(script);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }
}
