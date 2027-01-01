using System.Diagnostics;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     "Read-only" of a Docker host: the real read script run by sh (docker and su played by fake programs at the head of
///     PATH), the requests built by <see cref="DockerCommands" />, and the setup scripts (shown = run = pasted).
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class DockerReadRulesTests
{
    private const string Key = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOv5 wilco-docker";
    private const string Tag = "0123456789ab";
    private string _Root = "";
    private string _Stacks = "";
    private string _Log = "";
    private string _Script = "";

    [SetUp]
    public void SetUp()
    {
        if (OperatingSystem.IsWindows() || !File.Exists("/bin/sh"))
            Assert.Ignore("sh absent");
        _Root = Path.Combine(Path.GetTempPath(), "dro-" + Guid.NewGuid().ToString("N")[..12]);
        _Stacks = Path.Combine(_Root, "stacks");
        var bin = Path.Combine(_Root, "bin");
        Directory.CreateDirectory(Path.Combine(_Stacks, "web"));
        Directory.CreateDirectory(bin);
        _Log = Path.Combine(_Root, "log");
        File.WriteAllText(Path.Combine(_Stacks, "web", "compose.yaml"), "services: {}\n");
        File.WriteAllText(Path.Combine(_Stacks, "web", ".env"), "A=1\n");
        // Docker run with "env -i": log at the hard-coded path; current folder and Docker/Compose environment received are recorded.
        Fake(Path.Combine(bin, "docker"), $"#!/bin/sh\necho \"docker $*\" >> '{_Log}'\necho \"cwd=$(pwd) env=$(env | grep -E '^(DOCKER|COMPOSE)_' | tr '\\n' ' ')\" >> '{_Log}'\n" +
            "case \"$*\" in *missing*) exit 1;; esac\n[ ! -f .env ] || cat .env\necho \"docker $*\"\n");
        Fake(Path.Combine(bin, "su"), "#!/bin/sh\n[ \"$1\" = -s ] && [ \"$3\" = -c ] || exit 99\necho \"su $5\" >> \"$DRO_LOG\"\nexec /bin/sh -c \"$4\"\n");
        var lines = DockerReadRules.Helper("wilco", _Stacks)!;
        _Script = Path.Combine(_Root, "helper");
        File.WriteAllText(_Script, string.Join('\n', lines).Replace("PATH=/usr/sbin:", $"PATH={bin}:/usr/sbin:", StringComparison.Ordinal) + "\n");
    }

    [TearDown]
    public void TearDown()
    {
        if (_Root.Length > 0 && Directory.Exists(_Root))
            Directory.Delete(_Root, true);
    }

    private static void Fake(string path, string text)
    {
        File.WriteAllText(path, text);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    /// <summary>The read script run as by the forced command: the request in a single argument.</summary>
    private (int Exit, string Output) Helper(params string[] args)
    {
        var start = new ProcessStartInfo("/bin/sh") { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(_Script);
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        start.Environment["DRO_LOG"] = _Log;
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    private string Logged() => File.Exists(_Log) ? File.ReadAllText(_Log) : "";

    private static (int Exit, string Output) Sh(string script, IReadOnlyDictionary<string, string>? env = null)
    {
        var start = new ProcessStartInfo("/bin/sh") { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add(script);
        foreach (var (name, value) in env ?? new Dictionary<string, string>())
            start.Environment[name] = value;
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output + error);
    }

    [Test]
    public void Helper_WhenTheRequestIsNotAReadOrAnArgumentIsUnsafe_ShouldRefuseWithCode2AndRunNothing()
    {
        string[] refused =
        [
            "", "start web", "exec web sh", "rm -rf /", "read 2", "read", "check extra", "df -a", "logs c 10 ../x", "logs x 10 web", "logs c 1234567890 web",
            "logs c 10 -v", "logs c ten web", "tail 5 $(id)", "tail 5 *", "tail 5 a;b", "since 5 60", "files ../etc compose.yaml", "files .. compose.yaml",
            "files web passwd", "files web ../compose.yaml", "files -x compose.yaml", "updates 10 -x", "updates 10 a;b", "updates", "rights now", "compose up -d"
        ];
        var results = refused.Select(r => (Request: r, Helper(r).Exit)).ToList();
        var twoArgs = Helper("check", "extra").Exit;

        Assert.Multiple(() =>
        {
            foreach (var (request, exit) in results)
                Assert.That(exit, Is.EqualTo(DockerReadRules.RefusedExit), request);
            Assert.That(twoArgs, Is.EqualTo(DockerReadRules.RefusedExit), "deux arguments : refusé");
            Assert.That(Logged(), Is.Empty, "ni docker ni su lancés");
        });
    }

    [Test]
    public void Helper_WhenTheRequestIsARead_ShouldRunOnlyThatDockerReadAndReadFilesAsTheAccount()
    {
        var check = Helper("check");
        var read = Helper("read 0");
        var files = Helper("files web compose.yaml");
        var logs = Helper("logs c 50 web");
        var stack = Helper("logs s 50 web");
        var since = Helper("since 5 60 web");
        var tail = Helper("tail 5 web");
        var df = Helper("df");
        var updates = Helper("updates 10 nginx:1.27 ghcr.io/a/b@sha256:abc");
        var rights = Helper("rights");

        Assert.Multiple(() =>
        {
            Assert.That(check.Exit, Is.Zero);
            Assert.That(check.Output, Does.Contain("docker version --format {{.Server.Version}}").And.Contain(DockerOutput.StacksPrefix));
            Assert.That(read.Exit, Is.Zero);
            Assert.That(read.Output, Does.Contain(DockerOutput.PsMarker).And.Contain("docker ps -a --no-trunc").And.Contain(Path.Combine(_Stacks, "web", "compose.yaml")));
            Assert.That(read.Output, Does.Not.Contain("docker stats"), "read 0 : sans docker stats");
            Assert.That(files.Output, Does.Contain("file=compose.yaml " + Convert.ToBase64String("services: {}\n"u8.ToArray())).And.Contain("env=" + Convert.ToBase64String("A=1\n"u8.ToArray())));
            Assert.That(logs.Output.Trim(), Is.EqualTo("docker logs -f --tail 50 web"));
            Assert.That(stack.Output.Trim(), Is.EqualTo("docker compose --ansi never --project-directory / --env-file /dev/null -p web logs -f --tail 50"));
            Assert.That(since.Output.Trim(), Is.EqualTo("docker logs --timestamps --since 60s --tail 5 web"));
            Assert.That(tail.Output.Trim(), Is.EqualTo("docker logs --tail 5 web"));
            Assert.That(df.Output, Does.StartWith("docker system df"));
            Assert.That(updates.Output, Does.Contain("nginx:1.27\t").And.Contain("ghcr.io/a/b@sha256:abc\t"));
            Assert.That(rights.Output, Does.Contain("user=wilco").And.Contain("socket=ok").And.Contain("dir=ro"));
            Assert.That(Logged().Split('\n').Where(l => l.StartsWith("su ", StringComparison.Ordinal)), Is.Not.Empty.And.All.EqualTo("su wilco"), "fichiers lus par le compte");
            Assert.That(Logged(), Does.Not.Contain("docker exec").And.Not.Contain(" up").And.Not.Contain(" rm"));
        });
    }

    [Test]
    public void Helper_WhenTheStackFolderOrFileIsALink_ShouldNotReadThroughIt()
    {
        var target = Path.Combine(_Root, "secret");
        File.WriteAllText(target, "secret\n");
        File.Delete(Path.Combine(_Stacks, "web", "compose.yaml"));
        File.CreateSymbolicLink(Path.Combine(_Stacks, "web", "compose.yaml"), target);
        Directory.CreateSymbolicLink(Path.Combine(_Stacks, "lien"), Path.Combine(_Stacks, "web"));

        var file = Helper("files web compose.yaml");
        var folder = Helper("files lien compose.yaml");

        Assert.Multiple(() =>
        {
            Assert.That(file.Output, Does.Not.Contain("file="), "fichier lien : pas lu");
            Assert.That(folder.Exit, Is.EqualTo(3), "dossier lien : refusé");
            Assert.That(folder.Output, Does.Not.Contain("env="));
        });
    }

    [Test]
    public void ReadOnly_ForEachReadOfDockerCommands_ShouldBeAcceptedByTheHelperAndWritesShouldHaveNone()
    {
        var stack = new DockerStackDto { Name = "web", Directory = Path.Combine(_Stacks, "web"), ComposeFile = "compose.yaml" };
        DockerCommand[] reads =
        [
            DockerCommands.Check(), DockerCommands.Read(_Stacks), DockerCommands.Read(_Stacks, false), DockerCommands.DiskUsage(), DockerCommands.ReadFiles(stack),
            DockerCommands.Logs(DockerTargetKind.Container, "web-app-1", 200), DockerCommands.Logs(DockerTargetKind.Stack, "web", 200, stack),
            DockerCommands.LogsSince("web-app-1", 100, 300), DockerCommands.LogsOnce("web-app-1", 100), DockerCommands.CheckUpdates(["nginx:1.27"], 20),
            DockerCommands.CheckUpdates([], 20), HostRightsRules.DockerProbe(_Stacks)
        ];
        DockerCommand[] writes =
        [
            DockerCommands.Prune(), DockerCommands.StackAction(stack, DockerAction.Stop), DockerCommands.ContainerAction("web-app-1", DockerAction.Restart),
            DockerCommands.CreateStack(_Stacks, "neuve"), DockerCommands.CopyStack(_Stacks, "neuve"), DockerCommands.SaveFiles(stack), DockerCommands.WriteFile("/opt/gatus/wilco.yaml"),
            DockerCommands.Terminal("web-app-1", "m1"), DockerCommands.EndTerminal("web-app-1", "m1"), DockerCommands.Exec("web-app-1", "id", 10), DockerCommands.Snapshot(stack), DockerCommands.Apply(stack).Pull,
            DockerCommands.Apply(stack).Up, DockerCommands.RemoveEmptyStack(_Stacks, "web")
        ];
        var runs = reads.Select(c => (c.Verb, c.ReadOnly, Helper(c.ReadOnly ?? "").Exit)).ToList();

        Assert.Multiple(() =>
        {
            foreach (var (verb, request, exit) in runs)
                Assert.That(exit, Is.Zero, $"{verb} : « {request} »");
            foreach (var write in writes)
                Assert.That(write.ReadOnly, Is.Null, $"{write.Verb} : un geste d'écriture n'a pas de demande de lecture");
        });
    }

    [Test]
    public void Command_ForEachStep_ShouldBeShownRunAndPastedByteForByteAsNumberedValidSh()
    {
        Assert.Multiple(() =>
        {
            foreach (var step in Enum.GetValues<DockerAccessStep>())
            {
                var command = DockerAgentRules.Command(step, "wilco", Key, Tag, "/opt/stacks")!;
                var manual = DockerAgentRules.ManualCommand(step, "wilco", Key, Tag, "/opt/stacks")!;
                var head = "sh -c \"$(cat <<'" + ReverseProxyAgentRules.PasteEnd + "'\n";
                Assert.That(manual, Is.EqualTo(head + command + "\n" + ReverseProxyAgentRules.PasteEnd + "\n)\" && echo OK || echo \"KO ($?)\""), $"{step} : collé = lancé");
                Assert.That(command, Does.StartWith("# 1. ").And.Contain("\n# 2. "), $"{step} : une étape « # n. » par temps");
                Assert.That(Sh("sh -n -c " + DockerCommands.Quote(command)).Exit, Is.Zero, $"{step} : syntaxe sh valide");
                var parts = DockerAgentRules.Parts(step, new string('a', 32), Key, Tag, "/" + new string('d', 250))!;
                Assert.That(parts.Select(p => System.Text.Encoding.UTF8.GetByteCount(p)), Is.All.LessThanOrEqualTo(4096),
                    $"{step} : chaque commande de l'agent sous 4 096 octets, compte et dossier les plus longs");
                Assert.That(string.Join("\n", DockerAgentRules.Parts(step, "wilco", Key, Tag, "/opt/stacks")!), Is.EqualTo(command), $"{step} : montré = commandes lancées");
            }

            var read = DockerAgentRules.Command(DockerAccessStep.Read, "wilco", Key, Tag, "/opt/stacks")!;
            var remove = DockerAgentRules.Command(DockerAccessStep.RemoveWrite, "wilco", Key, Tag, "/opt/stacks")!;
            var write = DockerAgentRules.Command(DockerAccessStep.ReadWrite, "wilco", Key, Tag)!;
            Assert.That(read, Does.Not.Contain("usermod").And.Contain("visudo -cf /etc/sudoers.d/.wilco-docker-0123456789ab.new"));
            Assert.That(read.IndexOf("gpasswd -d wilco docker", StringComparison.Ordinal), Is.InRange(0, read.IndexOf("sudo -H -u wilco", StringComparison.Ordinal)),
                "lecture seule sur un compte existant : hors du groupe docker avant la clé");
            foreach (var step in Enum.GetValues<DockerAccessStep>())
                Assert.That(DockerAgentRules.Parts(step, "wilco", Key, Tag, "/opt/stacks")!.Select(p => p.Split('\n')[1]), Is.All.EqualTo("umask 022"),
                    $"{step} : umask fixé en tête de chaque commande de l'agent");
            Assert.That(read, Does.Contain("wilco ALL=(root) NOPASSWD: /usr/local/lib/wilco/docker-read-0123456789ab"), "règle sudo : le seul script, sans joker");
            Assert.That(remove.IndexOf("gpasswd -d wilco docker", StringComparison.Ordinal), Is.InRange(0, remove.IndexOf("sudo -H -u wilco", StringComparison.Ordinal)),
                "retrait de l'écriture : hors du groupe docker avant la clé");
            Assert.That(write, Does.Contain("rm -f -- /etc/sudoers.d/wilco-docker-0123456789ab /usr/local/lib/wilco/docker-read-0123456789ab").And.EndWith("usermod -aG docker wilco"));
            Assert.That(DockerAgentRules.Command(DockerAccessStep.Read, "wilco", Key, Tag, "/opt/../etc"), Is.Null);
            Assert.That(DockerAgentRules.Command(DockerAccessStep.Read, "wilco; id", Key, Tag, "/opt/stacks"), Is.Null);
            Assert.That(DockerAgentRules.Command(DockerAccessStep.ReadWrite, "wilco", Key, "nope"), Is.Null);
        });
    }

    [Test]
    public void Command_WhenRead_ShouldWriteExactlyTheHelperAndAForcedCommandKeyReplacingTheOldLine()
    {
        var read = DockerAgentRules.Command(DockerAccessStep.Read, "wilco", Key, Tag, _Stacks)!;
        var steps = read.Split("\n# ").ToList();
        var helperStep = steps.First(s => s.Contains("printf '%s\\n' \\", StringComparison.Ordinal) && s.Contains("docker-read-", StringComparison.Ordinal));
        var keyStep = steps.First(s => s.Contains("sudo -H -u wilco sh -c", StringComparison.Ordinal));
        var written = Path.Combine(_Root, "written");
        var home = Path.Combine(_Root, "home");
        Directory.CreateDirectory(Path.Combine(home, ".ssh"));
        var keys = Path.Combine(home, ".ssh", "authorized_keys");
        File.WriteAllText(keys, "ssh-ed25519 AAAAOTHER admin@poste\nssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOv5 wilco-docker\n");

        var body = helperStep[helperStep.IndexOf('\n', StringComparison.Ordinal)..];
        var helper = Sh("rm() { :; }; chmod() { :; }; mv() { cp -- \"$3\" \"$OUT\"; }; " + body.Replace("/usr/local/lib/wilco/.docker-read-", Path.Combine(_Root, ".r-"), StringComparison.Ordinal),
            new Dictionary<string, string> { ["OUT"] = written });
        var key = keyStep[keyStep.IndexOf('\n', StringComparison.Ordinal)..].Replace("sudo -H -u wilco ", "", StringComparison.Ordinal);
        var env = new Dictionary<string, string> { ["HOME"] = home };
        var once = Sh(key, env);
        var twice = Sh(key, env);
        var line = DockerReadRules.KeyLine(Key, Tag)!;
        var forced = line[(line.IndexOf('"', StringComparison.Ordinal) + 1)..line.IndexOf("\",restrict", StringComparison.Ordinal)].Replace("\\\"", "\"", StringComparison.Ordinal)
            .Replace("sudo -n ", "printf '[%s]' ", StringComparison.Ordinal);
        var split = Sh(forced, new Dictionary<string, string> { ["SSH_ORIGINAL_COMMAND"] = "tail 5 $(id) *" });

        Assert.Multiple(() =>
        {
            Assert.That(helper.Exit, Is.Zero, helper.Output);
            Assert.That(File.ReadAllText(written), Is.EqualTo(string.Join('\n', DockerReadRules.Helper("wilco", _Stacks)!) + "\n"), "script posé = script testé");
            Assert.That((once.Exit, twice.Exit), Is.EqualTo((0, 0)));
            Assert.That(File.ReadAllLines(keys), Is.EqualTo(new[] { "ssh-ed25519 AAAAOTHER admin@poste", line }), "autre clé gardée, ancienne ligne de wilco remplacée, une seule fois");
            Assert.That(line, Does.StartWith("command=\"sudo -n /usr/local/lib/wilco/docker-read-0123456789ab \\\"$SSH_ORIGINAL_COMMAND\\\"\",restrict ssh-ed25519 "));
            Assert.That(split.Output, Is.EqualTo("[/usr/local/lib/wilco/docker-read-0123456789ab][tail 5 $(id) *]"), "la demande : un seul argument, rien d'interprété");
        });
    }

    /// <summary>
    ///     Caller who has their own access (sudo keeps their folder): their own current folder, .env linked to a root file,
    ///     DOCKER_*/COMPOSE_* environment; the script runs neither Docker nor Compose from that folder, nor with that environment, nor with a .env.
    /// </summary>
    [Test]
    public void Helper_WhenCalledFromAHostileFolderWithALinkedEnvAndDockerVariables_ShouldNeverUseThem()
    {
        var hostile = Path.Combine(_Root, "att");
        Directory.CreateDirectory(hostile);
        var secret = Path.Combine(_Root, "secret");
        File.WriteAllText(secret, "{\"auths\":{\"reg\":{\"auth\":\"c2VjcmV0\"}}}\n");
        File.CreateSymbolicLink(Path.Combine(hostile, ".env"), secret);
        var start = new ProcessStartInfo("/bin/sh") { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = hostile };
        start.ArgumentList.Add(_Script);
        start.ArgumentList.Add("logs s 1 x");
        start.Environment["DOCKER_HOST"] = "tcp://evil:2375";
        start.Environment["COMPOSE_FILE"] = secret;
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        var check = Helper("check");

        Assert.Multiple(() =>
        {
            Assert.That(process.ExitCode, Is.Zero, output);
            Assert.That(output, Does.Not.Contain("c2VjcmV0"), "le .env de l'appelant n'est jamais lu");
            Assert.That(Logged(), Does.Contain("cwd=/ env=\n").And.Not.Contain(hostile).And.Not.Contain("evil").And.Not.Contain("COMPOSE_FILE"),
                "Docker lancé depuis « / », sans DOCKER_*/COMPOSE_* reçus");
            Assert.That(output, Does.Contain("--project-directory / --env-file /dev/null -p x logs"), "Compose : projet « / », aucun .env");
            Assert.That(DockerOutput.CheckDir(check.Output), Is.EqualTo(_Stacks), "« check » dit le dossier écrit dans le script");
            Assert.That(DockerOutput.Check(check.Output).Version, Does.StartWith("docker version"), "la version reste la première ligne");
        });
    }

    /// <summary>"updates": registry queried only for an image present on the host, and by the account (never with root's credentials).</summary>
    [Test]
    public void Helper_WhenUpdatesAsksForAnImageAbsentFromTheHost_ShouldNotQueryTheRegistryAndQueryOthersAsTheAccount()
    {
        var updates = Helper("updates 10 nginx:1.27 missing:1");
        var su = Logged().Split('\n').Where(l => l.StartsWith("su ", StringComparison.Ordinal)).ToList();
        var docker = Logged().Split('\n').Where(l => l.StartsWith("docker ", StringComparison.Ordinal)).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(updates.Exit, Is.Zero);
            Assert.That(updates.Output, Does.Contain("nginx:1.27\t").And.Contain("missing:1\t\t\n"), "image absente : ni condensat local ni registre");
            Assert.That(su, Is.EqualTo(new[] { "su wilco" }), "registre interrogé par le compte, une fois");
            Assert.That(docker.Count(l => l.Contains("buildx imagetools inspect nginx:1.27", StringComparison.Ordinal)), Is.EqualTo(1));
            Assert.That(docker, Has.None.Contains("buildx imagetools inspect missing:1"), "aucun registre pour une image absente de l'hôte");
        });
    }

    [Test]
    public void StaleDir_WhenTheHelperReadsAnotherFolder_ShouldBeTrueOnlyWithADifferentFolderLine()
    {
        Assert.Multiple(() =>
        {
            Assert.That(DockerReadRules.StaleDir("/opt/stacks/", "26.1\npiles=1\ndossier=/opt/stacks"), Is.False);
            Assert.That(DockerReadRules.StaleDir("/srv/stacks", "26.1\npiles=1\ndossier=/opt/stacks"), Is.True);
            Assert.That(DockerReadRules.StaleDir("/srv/stacks", "26.1\npiles=1"), Is.False, "sans ligne : ancien script ou simulateur");
        });
    }

    [Test]
    public void InstanceTag_ShouldBeStablePerHostAndDifferBetweenHosts()
    {
        Assert.Multiple(() =>
        {
            Assert.That(DockerReadRules.InstanceTag("dc1", 104), Is.EqualTo(DockerReadRules.InstanceTag(" dc1 ", 104)));
            Assert.That(DockerReadRules.InstanceTag("dc1", 104), Is.Not.EqualTo(DockerReadRules.InstanceTag("dc1", 105)));
            Assert.That(ReverseProxyAgentRules.IsTag(DockerReadRules.InstanceTag("dc1", 104)), Is.True);
        });
    }
}
