using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Deleting a stack without containers: its folder is removed, under the stacks root, never on a doubtful name.</summary>
[TestFixture]
public sealed class DockerEmptyStackTests
{
    [Test]
    public void IsAllowed_WhenStackEmpty_ShouldAllowRemove()
    {
        var empty = new DockerStackDto { Name = "web", Directory = "/opt/stacks/web", ComposeFile = "compose.yaml", Total = 0, State = DockerStackState.Empty };
        Assert.Multiple(() =>
        {
            Assert.That(DockerRules.IsAllowed(empty, DockerAction.Remove), Is.True);
            Assert.That(DockerRules.ConfirmMessage(DockerTargetKind.Stack, "web", DockerAction.Remove, emptyStack: true), Does.Contain("dossier de la pile web"));
            Assert.That(DockerRules.ConfirmMessage(DockerTargetKind.Stack, "web", DockerAction.Remove), Does.Contain("docker compose down"));
        });
    }

    [Test]
    public void IsAllowed_WhenStackHasNoContainer_ShouldGreyStopRestartAndForce()
    {
        var empty = new DockerStackDto { Name = "web", Directory = "/opt/stacks/web", ComposeFile = "compose.yaml", Total = 0, State = DockerStackState.Failed };
        Assert.Multiple(() =>
        {
            Assert.That(DockerRules.IsAllowed(empty, DockerAction.Stop), Is.False);
            Assert.That(DockerRules.IsAllowed(empty, DockerAction.Restart), Is.False);
            Assert.That(DockerRules.IsAllowed(empty, DockerAction.Kill), Is.False);
            Assert.That(DockerRules.IsAllowed(empty, DockerAction.ForceRestart), Is.False);
            Assert.That(DockerRules.IsAllowed(empty with { Total = 2, State = DockerStackState.Running }, DockerAction.Stop), Is.True);
        });
    }

    [Test]
    public void ConfirmMessage_WhenRemovingAStackWithContainers_ShouldSayTheSecondRemoveDeletesTheFolder()
    {
        Assert.That(DockerRules.ConfirmMessage(DockerTargetKind.Stack, "web", DockerAction.Remove), Does.Contain("second"));
    }

    [Test]
    public void EnvKeys_WhenEnvHasSecrets_ShouldListNamesOnly()
    {
        var keys = DockerComposeRules.EnvKeys("# c\nDB_PASSWORD=hunter2\n\nexport TOKEN=abc=def\nbad line\n");
        Assert.That(keys, Is.EqualTo(new[] { "DB_PASSWORD", "TOKEN" }));
    }

    [Test]
    public void MenuCss_WhenKill_ShouldBePlainRedNotForceRed()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ActionTones.MenuCss(DockerAction.Kill), Is.EqualTo("act-red"));
            Assert.That(ActionTones.MenuCss(DockerAction.Start), Is.EqualTo("act-green"));
        });
    }

    [TestCase("")]
    [TestCase(".")]
    [TestCase("..")]
    [TestCase("a/b")]
    [TestCase("../etc")]
    [TestCase("a b")]
    [TestCase("a;rm")]
    public void RemoveEmptyStack_WhenNameHasDotDot_ShouldRefuse(string name) =>
        Assert.Throws<ArgumentException>(() => DockerCommands.RemoveEmptyStack("/opt/stacks", name));

    [TestCase("")]
    [TestCase("/")]
    [TestCase("opt/stacks")]
    [TestCase("/opt/../etc")]
    public void RemoveEmptyStack_WhenStacksRootIsDoubtful_ShouldRefuse(string root) =>
        Assert.Throws<ArgumentException>(() => DockerCommands.RemoveEmptyStack(root, "web"));

    [Test]
    public void RemoveEmptyStack_WhenValidName_ShouldQuotePathUnderStacksRoot()
    {
        var command = DockerCommands.RemoveEmptyStack("/opt/stacks/", "web-2");
        Assert.Multiple(() =>
        {
            Assert.That(command.Script, Does.Contain("rm -rf -- '/opt/stacks/web-2'"));
            Assert.That(command.Directory, Is.EqualTo("/opt/stacks/web-2"));
            Assert.That(command.Action, Is.EqualTo(DockerAction.Remove));
            Assert.That(command.Kind, Is.EqualTo(DockerTargetKind.Stack));
        });
    }

    [Test]
    public void RemoveEmptyStack_ShouldCheckNoContainerBeforeRemoving()
    {
        var script = DockerCommands.RemoveEmptyStack("/opt/stacks", "web").Script;
        var check = script.IndexOf("docker ps -a -q --filter 'label=com.docker.compose.project=web'", StringComparison.Ordinal);
        Assert.Multiple(() =>
        {
            Assert.That(check, Is.GreaterThan(-1));
            Assert.That(script.IndexOf("rm -rf", StringComparison.Ordinal), Is.GreaterThan(check));
            Assert.That(script, Does.Contain("exit 4"));
        });
    }

    [TestCase("exit 1", false)]
    [TestCase("echo abc123", false)]
    [TestCase("exit 0", true)]
    public void RemoveEmptyStack_WhenDockerAnswers_ShouldRemoveTheFolderOnlyOnAnEmptyList(string docker, bool removed)
    {
        if (OperatingSystem.IsWindows())
            Assert.Ignore("/bin/sh");
        var root = Directory.CreateTempSubdirectory("wilco-pile-").FullName;
        try
        {
            var (bin, stack) = (Directory.CreateDirectory(Path.Combine(root, "bin")).FullName, Directory.CreateDirectory(Path.Combine(root, "web")).FullName);
            var fake = Path.Combine(bin, "docker");
            File.WriteAllText(fake, $"#!/bin/sh\n{docker}\n");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var info = new System.Diagnostics.ProcessStartInfo("/bin/sh", ["-c", DockerCommands.RemoveEmptyStack(root, "web").Script])
            {
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            info.Environment["PATH"] = $"{bin}:/usr/bin:/bin";
            using var process = System.Diagnostics.Process.Start(info)!;
            process.WaitForExit();

            Assert.Multiple(() =>
            {
                Assert.That(Directory.Exists(stack), Is.EqualTo(!removed));
                Assert.That(process.ExitCode == 0, Is.EqualTo(removed));
            });
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
