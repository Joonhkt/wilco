using System.Diagnostics;
using System.Text;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Scripts that write the files of a stack, run by a real sh with a fake docker: input cut in the middle, folder created meanwhile.</summary>
[TestFixture]
[Platform(Exclude = "Win")]
public sealed class DockerStackInputTests
{
    private const string Compose = "services: {}\n";
    private const string Env = "PASSWORD=kept\n";
    private string _Root = "";
    private string _Stacks = "";

    [SetUp]
    public void SetUp()
    {
        _Root = Directory.CreateTempSubdirectory("wilco-stack").FullName;
        _Stacks = Path.Combine(_Root, "stacks");
        Directory.CreateDirectory(Path.Combine(_Root, "bin"));
        Directory.CreateDirectory(Path.Combine(_Stacks, "web"));
        File.WriteAllText(Path.Combine(_Stacks, "web", "compose.yaml"), Compose);
        File.WriteAllText(Path.Combine(_Stacks, "web", ".env"), Env);
        Fake("docker", "exit 0");
    }

    /// <summary>Program of the host replaced for the script: nothing of this machine is touched.</summary>
    private void Fake(string name, string body)
    {
        var path = Path.Combine(_Root, "bin", name);
        File.WriteAllText(path, $"#!/bin/sh\n{body}\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_Root, true);

    private DockerStackDto Web => new() { Name = "web", Directory = Path.Combine(_Stacks, "web"), ComposeFile = "compose.yaml" };

    private static string Line(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text)) + "\n";

    private Process Start(string script)
    {
        var start = new ProcessStartInfo("/bin/sh") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add(script);
        start.Environment["PATH"] = Path.Combine(_Root, "bin") + ":" + Environment.GetEnvironmentVariable("PATH");
        return Process.Start(start)!;
    }

    private static async Task<int> SendAsync(Process process, string input)
    {
        try
        {
            await process.StandardInput.WriteAsync(input);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // The script refused before reading its input.
        }

        await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        return process.ExitCode;
    }

    private async Task<int> RunAsync(string script, string input)
    {
        using var process = Start(script);
        return await SendAsync(process, input);
    }

    [Test]
    public async Task SaveFiles_WhenTheInputIsCut_ShouldRefuseAndKeepTheFiles()
    {
        var script = DockerCommands.SaveFiles(Web).Script;
        var firstLineOnly = await RunAsync(script, Line("services: {a: {}}\n"));
        var secondLineCut = await RunAsync(script, Line("services: {a: {}}\n") + "QUJD");
        var kept = (File.ReadAllText(Path.Combine(_Stacks, "web", "compose.yaml")), File.ReadAllText(Path.Combine(_Stacks, "web", ".env")));
        var whole = await RunAsync(script, Line("services: {a: {}}\n") + Line("A=1\n"));

        Assert.Multiple(() =>
        {
            Assert.That((firstLineOnly, secondLineCut), Is.EqualTo((3, 3)));
            Assert.That(kept, Is.EqualTo((Compose, Env)));
            Assert.That(whole, Is.Zero);
            Assert.That(File.ReadAllText(Path.Combine(_Stacks, "web", ".env")), Is.EqualTo("A=1\n"));
        });
    }

    /// <summary>Played by two real terminals: only the one that carries the mark is ended.</summary>
    [Test]
    public async Task EndTerminal_ShouldEndTheShellOfThisTerminalOnly()
    {
        if (!File.Exists("/usr/bin/script"))
            Assert.Ignore("script absent");
        Fake("docker", "shift 2; exec \"$@\"");
        string mark = Guid.NewGuid().ToString("N"), other = Guid.NewGuid().ToString("N");
        // A shell that waits for its command, as a terminal left on "sleep".
        using var closed = Start($"WILCO_TERMINAL={mark} exec script -qec 'sleep 60; true' /dev/null");
        using var open = Start($"WILCO_TERMINAL={other} exec script -qec 'sleep 60; true' /dev/null");
        try
        {
            await Task.Delay(1000);
            var exit = await RunAsync(DockerCommands.EndTerminal("web-nginx-1", mark).Script, "");
            var isEnded = closed.WaitForExit(5000);

            Assert.That((exit, isEnded, open.HasExited), Is.EqualTo((0, true, false)));
        }
        finally
        {
            foreach (var terminal in new[] { closed, open })
                if (!terminal.HasExited)
                    terminal.Kill(true);
        }
    }

    [Test]
    public async Task WriteFile_WhenTheInputIsCut_ShouldRefuseAndKeepTheFile()
    {
        var path = Path.Combine(_Stacks, "web", ".env");
        var cut = await RunAsync(DockerCommands.WriteFile(path).Script, "QUJD");
        var kept = File.ReadAllText(path);
        var whole = await RunAsync(DockerCommands.WriteFile(path).Script, Line("A=1\n"));

        Assert.Multiple(() =>
        {
            Assert.That((cut, kept), Is.EqualTo((3, Env)));
            Assert.That((whole, File.ReadAllText(path)), Is.EqualTo((0, "A=1\n")));
        });
    }

    [Test]
    public async Task CreateStack_WhenTheStacksFolderIsClosedToTheAccount_ShouldEndWithItsOwnCode()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
            return;
        File.SetUnixFileMode(_Stacks, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var inside = await RunAsync(DockerCommands.CreateStack(_Stacks, "new").Script, Line(Compose) + Line(""));
            var missing = await RunAsync(DockerCommands.CreateStack(Path.Combine(_Stacks, "absent"), "new").Script, Line(Compose) + Line(""));

            Assert.That((inside, missing), Is.EqualTo((69, 69)));
        }
        finally
        {
            File.SetUnixFileMode(_Stacks, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>Run as root on the host: the stacks folder is made or given to the account only if it holds nothing but stacks.</summary>
    [Test]
    public async Task AgentCommand_WhenTheStacksFolderIsAbsentOrOfRoot_ShouldGiveItOnlyIfItHoldsNothingElse()
    {
        Fake("sudo", "case \"$*\" in *\" test -w \"*) exit 1;; esac");
        Fake("chown", "echo \"$*\" >> \"$0.calls\"");
        Fake("stat", "cat \"$0.owner\"");
        Fake("rm", "");
        Fake("usermod", "");
        var bin = Path.Combine(_Root, "bin");
        async Task<(int Exit, string Given)> InstallAsync(string dir, string owner)
        {
            await File.WriteAllTextAsync(Path.Combine(bin, "stat.owner"), owner + "\n");
            File.Delete(Path.Combine(bin, "chown.calls"));
            // An account that is there: nothing is created on this machine.
            var exit = await RunAsync(DockerAgentRules.Command(DockerAccessStep.ReadWrite, "nobody", "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOv5 wilco-docker", "0123456789ab", dir)!, "");
            return (exit, File.Exists(Path.Combine(bin, "chown.calls")) ? (await File.ReadAllTextAsync(Path.Combine(bin, "chown.calls"))).TrimEnd() : "");
        }

        var absent = await InstallAsync(Path.Combine(_Root, "opt", "new"), "0");
        var stacks = await InstallAsync(_Stacks, "0");
        var someone = await InstallAsync(_Stacks, "1000");
        await File.WriteAllTextAsync(Path.Combine(_Stacks, "notes.txt"), "");
        var mixed = await InstallAsync(_Stacks, "0");

        Assert.Multiple(() =>
        {
            Assert.That(absent, Is.EqualTo((0, $"nobody {Path.Combine(_Root, "opt", "new")}")));
            Assert.That(Directory.Exists(Path.Combine(_Root, "opt", "new")), Is.True);
            Assert.That(stacks, Is.EqualTo((0, $"nobody {_Stacks}")));
            Assert.That(someone, Is.EqualTo((0, "")), "à un autre compte : laissé, la connexion se fait");
            Assert.That(mixed, Is.EqualTo((0, "")), "autre chose que des piles : laissé");
        });
    }

    /// <summary>The account may not give a file away: written into the one in place when it may, otherwise nothing changes and it is said.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task SaveAndWriteFile_WhenTheOwnerCannotBeKept_ShouldWriteInPlaceOrRefuse(bool isReadOnly)
    {
        if (OperatingSystem.IsWindows() || (isReadOnly && Environment.IsPrivilegedProcess))
            return;
        Fake("chown", "exit 1");
        string compose = Path.Combine(_Stacks, "web", "compose.yaml"), env = Path.Combine(_Stacks, "web", ".env");
        // A hard link follows the file in place, not the one that would replace it.
        await RunAsync($"ln '{compose}' '{Path.Combine(_Root, "same")}'", "");
        foreach (var file in new[] { compose, env })
            File.SetUnixFileMode(file, isReadOnly ? UnixFileMode.UserRead : UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);

        var saved = await RunAsync(DockerCommands.SaveFiles(Web).Script, Line("services: {a: {}}\n") + Line("A=1\n"));
        var texts = (await File.ReadAllTextAsync(Path.Combine(_Root, "same")), await File.ReadAllTextAsync(env));
        var written = await RunAsync(DockerCommands.WriteFile(env).Script, Line("A=2\n"));

        Assert.Multiple(() =>
        {
            Assert.That((saved, written), Is.EqualTo(isReadOnly ? (64, 64) : (0, 0)));
            Assert.That(texts, Is.EqualTo(isReadOnly ? (Compose, Env) : ("services: {a: {}}\n", "A=1\n")));
            Assert.That(File.ReadAllText(env), Is.EqualTo(isReadOnly ? Env : "A=2\n"));
            Assert.That(Directory.GetFiles(Path.Combine(_Stacks, "web")), Has.Length.EqualTo(2), "aucun fichier temporaire laissé");
        });
    }

    /// <summary>Images noted before "Update": a list that was not read is not an empty one, the update must not start.</summary>
    [TestCase("exit 1")]
    [TestCase("[ \"$1\" = ps ] && echo c1 && exit 0; exit 1")]
    public async Task Snapshot_WhenDockerDoesNotAnswer_ShouldFail(string docker)
    {
        Fake("docker", docker);

        Assert.That(await RunAsync(DockerCommands.Snapshot(Web).Script, ""), Is.Not.Zero);
    }

    [Test]
    public async Task CopyStack_WhenTheInputIsCut_ShouldCreateNothing()
    {
        var script = DockerCommands.CopyStack(_Stacks, "new").Script;
        var cut = await RunAsync(script, Line(Compose));
        var created = Directory.Exists(Path.Combine(_Stacks, "new"));
        var whole = await RunAsync(script, Line(Compose) + Line(""));

        Assert.Multiple(() =>
        {
            Assert.That((cut, created), Is.EqualTo((3, false)));
            Assert.That(whole, Is.Zero);
            Assert.That(File.ReadAllText(Path.Combine(_Stacks, "new", "compose.yaml")), Is.EqualTo(Compose));
        });
    }

    [Test]
    public async Task CopyStack_WhenTheFolderIsCreatedMeanwhile_ShouldRefuseAndLeaveIt()
    {
        using var process = Start(DockerCommands.CopyStack(_Stacks, "new").Script);
        // The script has found no folder and waits for its input.
        await Task.Delay(1000);
        Directory.CreateDirectory(Path.Combine(_Stacks, "new"));
        await File.WriteAllTextAsync(Path.Combine(_Stacks, "new", "compose.yaml"), "services: {other: {}}\n");

        var exit = await SendAsync(process, Line(Compose) + Line(""));

        Assert.Multiple(() =>
        {
            Assert.That(exit, Is.EqualTo(5));
            Assert.That(File.ReadAllText(Path.Combine(_Stacks, "new", "compose.yaml")), Is.EqualTo("services: {other: {}}\n"));
        });
    }
}
