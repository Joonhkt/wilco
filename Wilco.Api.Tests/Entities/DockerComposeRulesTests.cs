using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"compose changed": file hash, stack changed on the host, line-by-line difference, sha256sum lines of the reading.</summary>
[TestFixture]
public sealed class DockerComposeRulesTests
{
    [TestCase("failed to read /srv/web/.env: line 3: unterminated quoted value \"canary", "failed to read /srv/web/.env: line 3: unterminated quoted value ••••")]
    [TestCase("failed to read .env: line 2: unexpected character \"+\" in variable name \"canary+x\"", "failed to read .env: line 2: unexpected character \"+\" in variable name ••••")]
    [TestCase("level=warning msg=\"The \\\"canary\\\" variable is not set. Defaulting to a blank string.\"", "level=warning msg=\"The \\\"••••\\\" variable is not set. Defaulting to a blank string.\"")]
    [TestCase("invalid interpolation format for services.app.environment.X: \"canary${\". You may need to escape any $", "invalid interpolation format for services.app.environment.X: ••••")]
    [TestCase("yaml: unmarshal errors: line 7: cannot unmarshal !!str `canary` into bool", "yaml: unmarshal errors: line 7: cannot unmarshal !!str ••••")]
    [TestCase(" Container web-app-1  Started", " Container web-app-1  Started")]
    public void HideFileText_WhenComposeQuotesAFile_ShouldHideTheValueAndKeepTheReason(string line, string shown) =>
        Assert.That(DockerComposeRules.HideFileText(line), Is.EqualTo(shown));

    private const string Applied = "services:\n  redis:\n    image: redis:7-alpine\n  adminer:\n    image: adminer\n    ports:\n      - \"8082:8080\"\n";
    private const string OnHost = "services:\n  redis:\n    image: redis:7.4-alpine\n  adminer:\n    image: adminer\n    ports:\n      - \"8090:8080\"\n";

    private static readonly DockerStackDto _Outils = new() { Name = "outils", Directory = "/opt/stacks/outils", ComposeFile = "compose.yaml" };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Diff_WhenTwoLinesChange_ShouldShowEachRemovedThenAddedInPlace", Diff_WhenTwoLinesChange_ShouldShowEachRemovedThenAddedInPlace),
            ("Changed_WhenTheFileOnTheHostDiffersFromTheAppliedOne_ShouldBeTrueOnlyWhenBothAreKnown", Changed_WhenTheFileOnTheHostDiffersFromTheAppliedOne_ShouldBeTrueOnlyWhenBothAreKnown),
            ("Split_WhenTheReadHasSums_ShouldKeepThemByPath", Split_WhenTheReadHasSums_ShouldKeepThemByPath),
            ("Resources_WhenComposeHasVolumesAndNetworks_ShouldListNamedVolumesHostMountsAndNetworks", Resources_WhenComposeHasVolumesAndNetworks_ShouldListNamedVolumesHostMountsAndNetworks),
            ("Apply_ShouldPullThenStartTheStackByItsProject", Apply_ShouldPullThenStartTheStackByItsProject),
            ("Resources_WhenComposeHasNoVolumeNorNetwork_ShouldBeEmptyButReadable", Resources_WhenComposeHasNoVolumeNorNetwork_ShouldBeEmptyButReadable),
            ("Hash_ShouldBeTheSha256SumOfTheFile", Hash_ShouldBeTheSha256SumOfTheFile),
            ("Resources_WhenComposeIsUnreadable_ShouldBeNull (null)", () => Resources_WhenComposeIsUnreadable_ShouldBeNull(null)),
            ("""Resources_WhenComposeIsUnreadable_ShouldBeNull ("")""", () => Resources_WhenComposeIsUnreadable_ShouldBeNull("")),
            ("""Resources_WhenComposeIsUnreadable_ShouldBeNull ("   \n")""", () => Resources_WhenComposeIsUnreadable_ShouldBeNull("   \n")),
            ("""Resources_WhenComposeIsUnreadable_ShouldBeNull ("pas un compose : {{{")""", () => Resources_WhenComposeIsUnreadable_ShouldBeNull("pas un compose : {{{")),
            ("""Resources_WhenComposeIsUnreadable_ShouldBeNull ("volumes:\n  a:\n")""", () => Resources_WhenComposeIsUnreadable_ShouldBeNull("volumes:\n  a:\n")));

        void Diff_WhenTwoLinesChange_ShouldShowEachRemovedThenAddedInPlace()
        {
            var diff = DockerComposeRules.Diff(Applied, OnHost);

            Assert.Multiple(() =>
            {
                Assert.That(diff.Select(d => d.Kind), Is.EqualTo(new[]
                {
                    DiffKind.Same, DiffKind.Same, DiffKind.Removed, DiffKind.Added, DiffKind.Same, DiffKind.Same, DiffKind.Same, DiffKind.Removed, DiffKind.Added
                }));
                Assert.That(diff[2].Text, Is.EqualTo("    image: redis:7-alpine"));
                Assert.That(diff[3].Text, Is.EqualTo("    image: redis:7.4-alpine"));
                Assert.That(DockerComposeRules.ChangedLines(Applied, OnHost), Is.EqualTo(2));
                Assert.That(DockerComposeRules.ChangedLines(Applied, Applied.Replace("\n", "\r\n", StringComparison.Ordinal)), Is.Zero, "fins de ligne Windows");
                Assert.That(DockerComposeRules.Diff("", "a\n").Single(), Is.EqualTo(new DiffLine(DiffKind.Added, "a")));
            });
        }

        void Changed_WhenTheFileOnTheHostDiffersFromTheAppliedOne_ShouldBeTrueOnlyWhenBothAreKnown()
        {
            var sums = new Dictionary<string, string> { ["/opt/stacks/outils/compose.yaml"] = DockerComposeRules.Hash(OnHost) };

            Assert.Multiple(() =>
            {
                Assert.That(DockerComposeRules.Changed(_Outils, sums, DockerComposeRules.Hash(Applied)), Is.True);
                Assert.That(DockerComposeRules.Changed(_Outils, sums, DockerComposeRules.Hash(OnHost)), Is.False, "le même");
                Assert.That(DockerComposeRules.Changed(_Outils, sums, null), Is.False, "jamais appliqué : pas de pastille");
                Assert.That(DockerComposeRules.Changed(_Outils, new Dictionary<string, string>(), DockerComposeRules.Hash(Applied)), Is.False, "hors du dossier des piles");
                Assert.That(DockerComposeRules.Changed(_Outils with { ComposeFile = "" }, sums, DockerComposeRules.Hash(Applied)), Is.False, "plusieurs fichiers");
            });
        }

        void Split_WhenTheReadHasSums_ShouldKeepThemByPath()
        {
            var hash = DockerComposeRules.Hash(Applied);
            var raw = DockerOutput.Split($"##ps\n##ls\n[]\n##dirs\n/opt/stacks/outils/compose.yaml\n##sums\n{hash}  /opt/stacks/outils/compose.yaml\nnot a sum\n##stats\n");

            Assert.Multiple(() =>
            {
                Assert.That(raw.Sums, Has.Count.EqualTo(1));
                Assert.That(raw.Sums["/opt/stacks/outils/compose.yaml"], Is.EqualTo(hash));
                Assert.That(raw.ComposeFiles, Is.EqualTo(new[] { "/opt/stacks/outils/compose.yaml" }), "la section des dossiers inchangée");
                Assert.That(DockerOutput.Split("##ps\n##dirs\n").Sums, Is.Empty, "ancien format");
            });
        }

        void Resources_WhenComposeHasVolumesAndNetworks_ShouldListNamedVolumesHostMountsAndNetworks()
        {
            var found = DockerComposeRules.Resources(Full)!;

            Assert.Multiple(() =>
            {
                Assert.That(found.Volumes, Is.EqualTo(new[] { "data", "cache", "pg" }));
                Assert.That(found.Mounts, Is.EqualTo(new[] { "./html", "/srv/certs", "/opt/conf" }));
                Assert.That(found.Networks, Is.EqualTo(new[] { "front", "back", "autre" }));
            });
        }

        void Apply_ShouldPullThenStartTheStackByItsProject()
        {
            var (pull, up) = DockerCommands.Apply(_Outils with { ConfigFiles = ["/opt/stacks/outils/compose.yaml"] });

            Assert.Multiple(() =>
            {
                Assert.That(pull.Script, Is.EqualTo("cd '/opt/stacks/outils' && docker compose --ansi never -p 'outils' -f '/opt/stacks/outils/compose.yaml' pull"));
                Assert.That(up.Script, Does.EndWith("-f '/opt/stacks/outils/compose.yaml' up -d"));
            });
        }

        void Resources_WhenComposeHasNoVolumeNorNetwork_ShouldBeEmptyButReadable()
        {
            var found = DockerComposeRules.Resources("services:\n  redis:\n    image: redis\n");

            Assert.That(found?.IsEmpty, Is.True);
        }

        void Hash_ShouldBeTheSha256SumOfTheFile() =>
            Assert.That(DockerComposeRules.Hash("abc"), Is.EqualTo("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"));

        void Resources_WhenComposeIsUnreadable_ShouldBeNull(string? text) =>
            Assert.That(DockerComposeRules.Resources(text), Is.Null);
    }

    private const string Full = """
        # pile de test
        services:
          web:
            image: nginx
            volumes:
              - data:/var/lib/data
              - ./html:/usr/share/nginx/html:ro
              - /srv/certs:/certs
              - /tmp
              - type: bind
                source: /opt/conf
                target: /conf
              - type: volume
                source: cache
                target: /cache
            networks:
              - front
              - back # commentaire
          db:
            image: postgres
            volumes: ["pg:/var/lib/postgresql"]
            networks:
              back:
                aliases: [db]
        volumes:
          data:
          pg: {}
        networks:
          front:
          back:
            driver: bridge
          autre:
        """;
}
