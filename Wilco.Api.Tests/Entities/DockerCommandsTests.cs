using Entities.Models;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>Docker commands sent over SSH: sh quoting, Dockge actions on a stack and a container, files, logs, terminal.</summary>
[TestFixture]
public sealed class DockerCommandsTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ContainerAction_ShouldTargetTheContainerOrItsService", ContainerAction_ShouldTargetTheContainerOrItsService),
            ("Read_ShouldListContainersStacksAndComposeFilesOfTheFolder", Read_ShouldListContainersStacksAndComposeFilesOfTheFolder),
            ("KeyCommand_WhenCopiedForRoot_ShouldPoseTheKeyOnceAndAddTheAccountToDocker", KeyCommand_WhenCopiedForRoot_ShouldPoseTheKeyOnceAndAddTheAccountToDocker),
            ("SaveFiles_ShouldValidateBeforeReplacing", SaveFiles_ShouldValidateBeforeReplacing),
            ("SaveFiles_ShouldUseUniqueTemporaryFilesAndKeepModeAndOwner", SaveFiles_ShouldUseUniqueTemporaryFilesAndKeepModeAndOwner),
            ("ReadFiles_ShouldReadTheFileThatWillBeWritten", ReadFiles_ShouldReadTheFileThatWillBeWritten),
            ("Terminal_ShouldBeASingleExecOfDockerExec", Terminal_ShouldBeASingleExecOfDockerExec),
            ("Check_ShouldGiveTheVersionThenTheNumberOfStacks", Check_ShouldGiveTheVersionThenTheNumberOfStacks),
            ("LogsAndTerminal_ShouldFollowAndQuote", LogsAndTerminal_ShouldFollowAndQuote),
            ("Exec_WhenBuilt_ShouldBoundTheCommandInsideTheContainer", Exec_WhenBuilt_ShouldBoundTheCommandInsideTheContainer),
            ("StackAction_WithSeveralComposeFiles_ShouldPassEachOne", StackAction_WithSeveralComposeFiles_ShouldPassEachOne),
            ("""StackAction_ShouldTargetTheProjectAndItsFiles (DockerAction.Start, $"cd '/opt/stacks/web' && {WebCompose} up -d")""", () => StackAction_ShouldTargetTheProjectAndItsFiles(DockerAction.Start, $"cd '/opt/stacks/web' && {WebCompose} up -d")),
            ("""StackAction_ShouldTargetTheProjectAndItsFiles (DockerAction.Stop, $"cd '/opt/stacks/web' && {WebCompose} stop")""", () => StackAction_ShouldTargetTheProjectAndItsFiles(DockerAction.Stop, $"cd '/opt/stacks/web' && {WebCompose} stop")),
            ("""StackAction_ShouldTargetTheProjectAndItsFiles (DockerAction.Restart, $"cd '/opt/stacks/web' && {WebCompose} restart")""", () => StackAction_ShouldTargetTheProjectAndItsFiles(DockerAction.Restart, $"cd '/opt/stacks/web' && {WebCompose} restart")),
            ("""StackAction_ShouldTargetTheProjectAndItsFiles (DockerAction.Update, $"cd '/opt/stacks/web' && {WebCompose} pull && {WebCompose} up -d")""", () => StackAction_ShouldTargetTheProjectAndItsFiles(DockerAction.Update, $"cd '/opt/stacks/web' && {WebCompose} pull && {WebCompose} up -d")),
            ("""StackAction_ShouldTargetTheProjectAndItsFiles (DockerAction.Remove, $"cd '/opt/stacks/web' && {WebCompose} down")""", () => StackAction_ShouldTargetTheProjectAndItsFiles(DockerAction.Remove, $"cd '/opt/stacks/web' && {WebCompose} down")),
            ("EveryValidName_ShouldNeedNoEscapingInsideQuotes", EveryValidName_ShouldNeedNoEscapingInsideQuotes),
            ("StackAction_WhenFolderUnknown_ShouldUseTheProjectName", StackAction_WhenFolderUnknown_ShouldUseTheProjectName),
            ("""Quote_ShouldProtectEveryCharacter ("web", "'web'")""", () => Quote_ShouldProtectEveryCharacter("web", "'web'")),
            ("""Quote_ShouldProtectEveryCharacter ("l'app", "'l'\\''app'")""", () => Quote_ShouldProtectEveryCharacter("l'app", "'l'\\''app'")),
            ("""Quote_ShouldProtectEveryCharacter ("$(rm -rf /)", "'$(rm -rf /)'")""", () => Quote_ShouldProtectEveryCharacter("$(rm -rf /)", "'$(rm -rf /)'")));

        void ContainerAction_ShouldTargetTheContainerOrItsService()
        {
            var fautes = new List<string>();
            foreach (var (action, expected) in ContainerAction_ShouldTargetTheContainerOrItsServiceCases)
            {
                try { Check(action, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({action}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(DockerAction action, string expected)
            {
                Assert.That(DockerCommands.ContainerAction("web-nginx-1", action, _Web, "nginx").Script, Is.EqualTo(expected));
            }
        }

        void Read_ShouldListContainersStacksAndComposeFilesOfTheFolder()
        {
            var script = DockerCommands.Read("/opt/stacks/").Script;

            Assert.Multiple(() =>
            {
                Assert.That(script, Does.Contain("docker ps -a --no-trunc --format '{{json .}}' || exit 3"));
                Assert.That(script, Does.Contain("docker compose --ansi never ls -a --format json"));
                Assert.That(script, Does.Contain("'/opt/stacks'/*/compose.yaml '/opt/stacks'/*/compose.yml"), "dossier cité, glob hors des apostrophes");
                Assert.That(script.IndexOf("##ps", StringComparison.Ordinal), Is.LessThan(script.IndexOf("##ls", StringComparison.Ordinal)));
                Assert.That(script, Does.Contain("echo '##stats'; docker stats --no-stream --format '{{json .}}' 2>/dev/null; true"), "CPU et RAM, sans faire échouer la lecture");
                Assert.That(DockerCommands.Read("/opt/stacks", stats: false).Script, Does.Not.Contain("docker stats"), "avant une action : sans les 2 s de docker stats");
            });
        }

        void KeyCommand_WhenCopiedForRoot_ShouldPoseTheKeyOnceAndAddTheAccountToDocker()
        {
            var command = DockerCommands.KeyCommand(" deploy ", Key);

            Assert.Multiple(() =>
            {
                Assert.That(command, Does.StartWith("sudo -H -u deploy sh -c 'umask 077; mkdir -p ~/.ssh && chmod 700 ~/.ssh"));
                Assert.That(command, Does.Contain("chmod 600 ~/.ssh/authorized_keys"));
                Assert.That(command, Does.Contain("grep -qF \"AAAAC3NzaC1lZDI1NTE5AAAAIHk+/=\" ~/.ssh/authorized_keys || echo \"" + Key + "\" >> ~/.ssh/authorized_keys"),
                    "la clé n'est ajoutée qu'une fois, entre guillemets lisibles");
                Assert.That(command, Does.EndWith("' && usermod -aG docker deploy"));
            });
        }

        void SaveFiles_ShouldValidateBeforeReplacing()
        {
            var script = DockerCommands.SaveFiles(_Web).Script;

            Assert.Multiple(() =>
            {
                Assert.That(script, Does.Contain("; cd '/opt/stacks/web' || exit 3; umask 077; read -r c && read -r e || exit 3;"), ".env neuf en 0600");
                Assert.That(script.IndexOf("config -q || exit 4", StringComparison.Ordinal), Is.LessThan(script.IndexOf("put \"$t\" 'compose.yaml'", StringComparison.Ordinal)));
                Assert.That(script, Does.Contain("docker compose --ansi never -p 'web' -f \"$t\" --env-file \"$u\" config -q"), "validé pour ce projet");
                Assert.That(script, Does.Contain("trap 'rm -f \"$t\" \"$u\"' EXIT"), "refusé ou coupé : rien ne traîne");
            });
        }

        // <summary>Fixed temporary names (two saves got mixed up), .env rewritten as 0644 and with another owner.</summary>
        void SaveFiles_ShouldUseUniqueTemporaryFilesAndKeepModeAndOwner()
        {
            var script = DockerCommands.SaveFiles(_Web).Script;

            Assert.Multiple(() =>
            {
                Assert.That(script, Does.Contain("t=$(mktemp ./.wilco-compose.XXXXXX)").And.Contain("u=$(mktemp ./.wilco-env.XXXXXX)"));
                Assert.That(script, Does.Not.Contain(".tmp"));
                Assert.That(script, Does.Contain("may 'compose.yaml' \"$t\"").And.Contain("put \"$t\" 'compose.yaml'"));
                Assert.That(script, Does.Contain("may .env \"$u\"").And.Contain("put \"$u\" .env"));
            });
        }

        // <summary>The editor read the first standard name (compose.yaml) but wrote to the file from compose ls.</summary>
        void ReadFiles_ShouldReadTheFileThatWillBeWritten()
        {
            var prod = new DockerStackDto { Name = "app", Directory = "/srv/app", ComposeFile = "docker-compose.prod.yml", ConfigFiles = ["/srv/app/docker-compose.prod.yml"] };
            var read = DockerCommands.ReadFiles(prod).Script;

            Assert.Multiple(() =>
            {
                Assert.That(read, Does.Contain("if [ -f 'docker-compose.prod.yml' ]; then echo \"file=docker-compose.prod.yml $(base64 -w0 'docker-compose.prod.yml')\""));
                Assert.That(read, Does.Not.Contain("compose.yaml"));
                Assert.That(DockerCommands.SaveFiles(prod).Script, Does.Contain("mv -f \"$t\" 'docker-compose.prod.yml'"));
            });
        }

        // <summary>
        // Security: the terminal is never typed into an interactive shell of the host (a Ctrl+C right at opening left you in it, docker
        // group ≈ root, without arming): a single command, replaced by docker exec (exec), run through the SSH channel in command mode.
        // </summary>
        void Terminal_ShouldBeASingleExecOfDockerExec()
        {
            var script = DockerCommands.Terminal("web-nginx-1", "m1").Script;
            var outsideQuotes = string.Concat(script.Split('\'').Where((_, i) => i % 2 == 0));

            Assert.Multiple(() =>
            {
                Assert.That(script, Does.StartWith("exec docker exec -it -e TERM=xterm-256color -e WILCO_TERMINAL=m1 'web-nginx-1' sh -c '"));
                Assert.That(outsideQuotes, Does.Not.Contain(";").And.Not.Contain("&").And.Not.Contain("|").And.Not.Contain("clear"),
                    "rien avant ni après exec : pas de shell de l'hôte à interrompre");
            });
        }

        void Check_ShouldGiveTheVersionThenTheNumberOfStacks()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DockerCommands.Check().Script, Is.EqualTo(
                    "docker version --format '{{.Server.Version}}' || exit $?; echo \"piles=$(docker compose --ansi never ls -aq 2>/dev/null | wc -l)\""));
                Assert.That(DockerOutput.Check("26.1.5\npiles=2\n"), Is.EqualTo(("26.1.5", 2)));
                Assert.That(DockerOutput.Check("26.1.5"), Is.EqualTo(("26.1.5", 0)));
            });
        }

        void LogsAndTerminal_ShouldFollowAndQuote()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DockerCommands.Logs(DockerTargetKind.Stack, "web", 200, _Web).Script,
                    Is.EqualTo($"cd '/opt/stacks/web' && {WebCompose} logs -f --tail 200"));
                Assert.That(DockerCommands.Logs(DockerTargetKind.Container, "web-nginx-1", 0).Script, Is.EqualTo("docker logs -f --tail 1 'web-nginx-1'"));
                Assert.That(DockerCommands.Terminal("web-nginx-1", "m1").Script, Does.Contain("exec docker exec -it -e TERM=xterm-256color -e WILCO_TERMINAL=m1 'web-nginx-1' sh -c"));
            });
        }

        // <summary>Closing the docker exec client does not kill the command; it is bounded inside the container by timeout -k 5.</summary>
        void Exec_WhenBuilt_ShouldBoundTheCommandInsideTheContainer()
        {
            var script = DockerCommands.Exec("web", "yes > /dev/null", 30).Script;

            Assert.Multiple(() =>
            {
                Assert.That(script, Does.StartWith("docker exec 'web' sh -c '"));
                Assert.That(script, Does.Contain("exec timeout -k 5 30 sh -c \"$1\""));
                Assert.That(script, Does.EndWith(" sh 'yes > /dev/null' 2>&1"));
            });
        }

        // <summary>
        // Without -p or the -f options from docker compose ls, a stack started with "-f docker-compose.prod.yml" (or another
        // project name) was targeted through the folder's compose.yaml, that is the wrong project.
        // </summary>
        void StackAction_WithSeveralComposeFiles_ShouldPassEachOne()
        {
            var prod = new DockerStackDto
            {
                Name = "app", Directory = "/srv/app", ConfigFiles = ["/srv/app/docker-compose.yml", "/srv/app/docker-compose.prod.yml"]
            };

            Assert.That(DockerCommands.StackAction(prod, DockerAction.Start).Script, Is.EqualTo(
                "cd '/srv/app' && docker compose --ansi never -p 'app' -f '/srv/app/docker-compose.yml' -f '/srv/app/docker-compose.prod.yml' up -d"));
        }

        void StackAction_ShouldTargetTheProjectAndItsFiles(DockerAction action, string expected)
        {
            var command = DockerCommands.StackAction(_Web, action);

            Assert.That((command.Script, command.Verb, command.Kind, command.Name, command.Action),
                Is.EqualTo((expected, DockerVerb.Action, (DockerTargetKind?)DockerTargetKind.Stack, "web", (DockerAction?)action)));
        }

        void EveryValidName_ShouldNeedNoEscapingInsideQuotes()
        {
            // Belt and braces: a validated name never contains an apostrophe, quoting stays trivial.
            foreach (var name in new[] { "web", "outils-redis-1", "a.b_c-d" })
                Assert.That(DockerValidator.Container(name) is null && !DockerCommands.Quote(name)[1..^1].Contains('\'', StringComparison.Ordinal), Is.True, name);
        }

        void StackAction_WhenFolderUnknown_ShouldUseTheProjectName() =>
            Assert.That(DockerCommands.StackAction(new DockerStackDto { Name = "web" }, DockerAction.Stop).Script, Is.EqualTo("docker compose --ansi never -p 'web' stop"));

        void Quote_ShouldProtectEveryCharacter(string value, string expected) => Assert.That(DockerCommands.Quote(value), Is.EqualTo(expected));
    }

    private const string WebCompose = "docker compose --ansi never -p 'web' -f '/opt/stacks/web/compose.yaml'";

    private static readonly DockerStackDto _Web = new()
    {
        Name = "web", Directory = "/opt/stacks/web", ComposeFile = "compose.yaml", ConfigFiles = ["/opt/stacks/web/compose.yaml"]
    };

    private static readonly (DockerAction action, string expected)[] ContainerAction_ShouldTargetTheContainerOrItsServiceCases =
    [
        (DockerAction.Start, "docker start 'web-nginx-1'"),
        (DockerAction.Stop, "docker stop 'web-nginx-1'"),
        (DockerAction.Restart, "docker restart 'web-nginx-1'"),
        (DockerAction.Remove, "docker rm -f 'web-nginx-1'"),
        (DockerAction.Kill, "docker kill 'web-nginx-1'"),
        (DockerAction.ForceRestart, "docker restart -t 0 'web-nginx-1'"),
        (DockerAction.Update, $"cd '/opt/stacks/web' && {WebCompose} pull 'nginx' && {WebCompose} up -d 'nginx'"),
    ];

    private const string Key = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIHk+/= wilco-docker";
}
