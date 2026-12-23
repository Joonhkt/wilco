using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Roll back to the previous version" of a Docker stack: noted images, pinned override, commands.</summary>
[TestFixture]
public sealed class DockerRevertTests
{
    private static readonly string _Id = "sha256:" + new string('a', 64);
    private static readonly string _Digest = "nginx@sha256:" + new string('b', 64);

    private static readonly DockerStackDto _Stack = new()
    {
        Name = "web", Directory = "/opt/stacks/web", ComposeFile = "compose.yaml", ConfigFiles = ["/opt/stacks/web/compose.yaml"]
    };

    private static DockerPreviousImage Image(string service, char id) => new(service, "nginx:1.27", "sha256:" + new string(id, 64), "");

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Revert_ShouldUseTheProjectPinOnlyPresentServicesAndLeaveComposeUntouched", Revert_ShouldUseTheProjectPinOnlyPresentServicesAndLeaveComposeUntouched),
            ("Changed_WhenAServiceAppearedOrVanished_ShouldBeTrue", Changed_WhenAServiceAppearedOrVanished_ShouldBeTrue),
            ("Parse_WhenValidLines_ShouldKeepEachServiceOnce", Parse_WhenValidLines_ShouldKeepEachServiceOnce),
            ("Snapshot_ShouldOnlyReadTheProjectContainers", Snapshot_ShouldOnlyReadTheProjectContainers),
            ("OperationCodes_ForRevert_ShouldBeTheSameForTheAuditAndTheJob", OperationCodes_ForRevert_ShouldBeTheSameForTheAuditAndTheJob),
            ("Revert_WhenNoConfigFile_ShouldAddTheComposeFile", Revert_WhenNoConfigFile_ShouldAddTheComposeFile),
            ("Revert_ShouldWriteTheOverrideAsARecognisableTemporaryFile", Revert_ShouldWriteTheOverrideAsARecognisableTemporaryFile),
            ("PinReference_WhenTheImageHasATag_ShouldKeepItBeforeTheDigest", PinReference_WhenTheImageHasATag_ShouldKeepItBeforeTheDigest),
            ("Short_ShouldGiveTwelveCharactersOfTheHash", Short_ShouldGiveTwelveCharactersOfTheHash),
            ("Override_ShouldPinEachServiceToItsPreviousImage", Override_ShouldPinEachServiceToItsPreviousImage),
            ("Changed_WhenEveryImageIsTheSame_ShouldBeFalse", Changed_WhenEveryImageIsTheSame_ShouldBeFalse),
            ("Changed_WhenOneImageIdDiffers_ShouldBeTrue", Changed_WhenOneImageIdDiffers_ShouldBeTrue),
            ("""Parse_WhenInvalidLine_ShouldIgnoreIt ("app|nginx|not-an-id|")""", () => Parse_WhenInvalidLine_ShouldIgnoreIt("app|nginx|not-an-id|")),
            ("""Parse_WhenInvalidLine_ShouldIgnoreIt ("a p|nginx|sha256:aaaa|")""", () => Parse_WhenInvalidLine_ShouldIgnoreIt("a p|nginx|sha256:aaaa|")),
            ("""Parse_WhenInvalidLine_ShouldIgnoreIt ("app|nginx;rm -rf /|sha256:aaaa|")""", () => Parse_WhenInvalidLine_ShouldIgnoreIt("app|nginx;rm -rf /|sha256:aaaa|")),
            ("""Parse_WhenInvalidLine_ShouldIgnoreIt ("only|three|fields")""", () => Parse_WhenInvalidLine_ShouldIgnoreIt("only|three|fields")),
            ("""Parse_WhenInvalidLine_ShouldIgnoreIt ("")""", () => Parse_WhenInvalidLine_ShouldIgnoreIt("")),
            ("Parse_WhenDigestIsNotADigest_ShouldIgnoreTheLine", Parse_WhenDigestIsNotADigest_ShouldIgnoreTheLine));

        void Revert_ShouldUseTheProjectPinOnlyPresentServicesAndLeaveComposeUntouched()
        {
            var command = DockerCommands.Revert(_Stack, DockerRevertRules.Parse($"app|nginx:1|{_Id}|{_Digest}"));
            Assert.That(command.Verb, Is.EqualTo(DockerVerb.Revert));
            Assert.That(command.Script, Does.StartWith("cd '/opt/stacks/web' && "));
            Assert.That(command.Script, Does.Contain("-p 'web' -f '/opt/stacks/web/compose.yaml' config --services"));
            Assert.That(command.Script, Does.Contain("grep -qxF -- 'app'").And.Contain($"'    image: nginx:1@sha256:{new string('b', 64)}'"));
            Assert.That(command.Script, Does.Contain("-f \"$o\" up -d").And.Contain("rm -f \"$o\""));
            Assert.That(command.Script, Does.Not.Contain("pull").And.Not.Contain("> compose").And.Not.Contain("down"));
        }

        void Changed_WhenAServiceAppearedOrVanished_ShouldBeTrue()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DockerRevertRules.Changed([Image("app", 'a')], [Image("app", 'a'), Image("db", 'b')]), Is.True);
                Assert.That(DockerRevertRules.Changed([Image("app", 'a'), Image("db", 'b')], [Image("app", 'a'), Image("web", 'b')]), Is.True);
            });
        }

        void Parse_WhenValidLines_ShouldKeepEachServiceOnce()
        {
            var found = DockerRevertRules.Parse($"app|nginx:1.27|{_Id}|{_Digest}\napp|nginx:1.27|{_Id}|{_Digest}\ndb|postgres:16|{_Id}|\n");
            Assert.That(found.Select(f => f.Service), Is.EqualTo(new[] { "app", "db" }));
            Assert.That(found[0].Pin, Is.EqualTo(_Digest));
            Assert.That(found[1].Pin, Is.EqualTo(_Id));
        }

        void Snapshot_ShouldOnlyReadTheProjectContainers()
        {
            var command = DockerCommands.Snapshot(_Stack);
            Assert.That(command.Verb, Is.EqualTo(DockerVerb.Snapshot));
            Assert.That(command.Script, Does.Contain("p='web'").And.Contain("docker inspect").And.Contain("docker image inspect"));
            Assert.That(command.Script, Does.Not.Contain("docker rm").And.Not.Contain(" up ").And.Not.Contain("pull"));
        }

        void OperationCodes_ForRevert_ShouldBeTheSameForTheAuditAndTheJob()
        {
            var code = OperationCodes.ForAudit(AuditActions.DockerRevert, null);
            Assert.That(code, Is.Not.Null);
            Assert.That(OperationCodes.ForTool(ToolIds.DockerRevert), Is.EqualTo(code));
            Assert.That(code!.ToString(), Does.EndWith("42"));
        }

        void Revert_WhenNoConfigFile_ShouldAddTheComposeFile()
        {
            var stack = _Stack with { ConfigFiles = [] };
            var command = DockerCommands.Revert(stack, DockerRevertRules.Parse($"app|nginx:1|{_Id}|"));
            Assert.That(command.Script, Does.Contain("-p 'web' -f 'compose.yaml'"));
        }

        void Revert_ShouldWriteTheOverrideAsARecognisableTemporaryFile()
        {
            var script = DockerCommands.Revert(_Stack, DockerRevertRules.Parse($"app|nginx:1|{_Id}|{_Digest}")).Script;

            Assert.That(script, Does.Contain("o=$(mktemp /tmp/wilco-revert.XXXXXX)"), "retrouvé et écarté des étiquettes par DockerOutput.ConfigPaths");
        }

        void PinReference_WhenTheImageHasATag_ShouldKeepItBeforeTheDigest() => Assert.Multiple(() =>
        {
            Assert.That(DockerRevertRules.PinReference(new DockerPreviousImage("app", "nginx:1.20", _Id, _Digest)), Is.EqualTo("nginx:1.20@sha256:" + new string('b', 64)));
            Assert.That(DockerRevertRules.PinReference(new DockerPreviousImage("app", "nginx", _Id, _Digest)), Is.EqualTo(_Digest), "sans étiquette");
            Assert.That(DockerRevertRules.PinReference(new DockerPreviousImage("app", "nginx:1.20", _Id, "")), Is.EqualTo(_Id), "sans condensat");
        });

        void Short_ShouldGiveTwelveCharactersOfTheHash()
        {
            Assert.That(DockerRevertRules.Short(_Id), Is.EqualTo("aaaaaaaaaaaa"));
            Assert.That(DockerRevertRules.Short(_Digest), Is.EqualTo("bbbbbbbbbbbb"));
        }

        void Override_ShouldPinEachServiceToItsPreviousImage()
        {
            var text = DockerRevertRules.Override(DockerRevertRules.Parse($"app|nginx:1|{_Id}|{_Digest}\ndb|pg|{_Id}|"));
            Assert.That(text, Is.EqualTo($"services:\n  app:\n    image: nginx:1@sha256:{new string('b', 64)}\n  db:\n    image: {_Id}\n"));
        }

        void Changed_WhenEveryImageIsTheSame_ShouldBeFalse() =>
            Assert.That(DockerRevertRules.Changed([Image("app", 'a'), Image("db", 'b')], [Image("db", 'b'), Image("app", 'a')]), Is.False,
                "mise à jour sans nouvelle image : la note d'avant ne doit pas être écrasée");

        void Changed_WhenOneImageIdDiffers_ShouldBeTrue() =>
            Assert.That(DockerRevertRules.Changed([Image("app", 'a'), Image("db", 'b')], [Image("app", 'c'), Image("db", 'b')]), Is.True);

        void Parse_WhenInvalidLine_ShouldIgnoreIt(string line) =>
            Assert.That(DockerRevertRules.Parse(line), Is.Empty);

        void Parse_WhenDigestIsNotADigest_ShouldIgnoreTheLine() =>
            Assert.That(DockerRevertRules.Parse($"app|nginx|{_Id}|$(reboot)"), Is.Empty);
    }
}
