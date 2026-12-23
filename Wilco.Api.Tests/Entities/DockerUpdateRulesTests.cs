using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Check for updates": comparison of local and registry digests, affected stacks, script only read.</summary>
[TestFixture]
public sealed class DockerUpdateRulesTests
{
    private static readonly string _Old = "sha256:" + new string('a', 64);
    private static readonly string _New = "sha256:" + new string('b', 64);

    private static DockerContainerDto Container(string name, string image, string? stack) => new() { Id = name, Name = name, Image = image, Stack = stack };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("IsCheckable_ShouldAcceptOnlyRegistryNames", IsCheckable_ShouldAcceptOnlyRegistryNames),
            ("Parse_ShouldReadImageLocalAndRemoteDigests", Parse_ShouldReadImageLocalAndRemoteDigests),
            ("CheckUpdates_ShouldOnlyReadAndQuoteEveryImage", CheckUpdates_ShouldOnlyReadAndQuoteEveryImage),
            ("Without_WhenStackWasUpdated_ShouldDropItsImagesSoTheBadgeGoes", Without_WhenStackWasUpdated_ShouldDropItsImagesSoTheBadgeGoes),
            ("Stacks_ShouldListStacksHoldingAnUpdatableImage", Stacks_ShouldListStacksHoldingAnUpdatableImage),
            ("Images_ShouldBeDistinctAndCheckable", Images_ShouldBeDistinctAndCheckable),
            ("HasUpdate_WhenRegistryDigestIsNotKeptLocally_ShouldBeTrue", HasUpdate_WhenRegistryDigestIsNotKeptLocally_ShouldBeTrue),
            ("HasUpdate_WhenRegistryDigestIsKeptLocally_ShouldBeFalse", HasUpdate_WhenRegistryDigestIsKeptLocally_ShouldBeFalse),
            ("""HasUpdate_WhenRegistryDoesNotAnswer_ShouldBeFalse ("")""", () => HasUpdate_WhenRegistryDoesNotAnswer_ShouldBeFalse("")),
            ("HasUpdate_WhenImageBuiltLocallyHasNoDigest_ShouldBeFalse", HasUpdate_WhenImageBuiltLocallyHasNoDigest_ShouldBeFalse),
            ("Parse_WhenRemoteIsAnErrorMessage_ShouldGiveNoDigest", Parse_WhenRemoteIsAnErrorMessage_ShouldGiveNoDigest),
            ("CheckUpdates_WhenNoImage_ShouldDoNothing", CheckUpdates_WhenNoImage_ShouldDoNothing));

        void IsCheckable_ShouldAcceptOnlyRegistryNames()
        {
            var fautes = new List<string>();
            foreach (var (image, expected) in IsCheckable_ShouldAcceptOnlyRegistryNamesCases)
            {
                try { Check(image, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({image}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? image, bool expected)
            {
                Assert.That(DockerUpdateRules.IsCheckable(image), Is.EqualTo(expected));
            }
        }

        void Parse_ShouldReadImageLocalAndRemoteDigests()
        {
            var output = $"nginx\tnginx@{_Old} docker.io/library/nginx@{_New}\t{_New}\nlocal-app\t\t\n\nbad line\nredis:7\tredis@{_Old}\t{_Old}\n";
            var checks = DockerUpdateRules.Parse(output);
            Assert.That(checks.Select(c => c.Image), Is.EqualTo(new[] { "nginx", "redis:7" }));
            Assert.That(checks[0].Local, Is.EqualTo(new[] { _Old, _New }));
            Assert.That(checks[0].Remote, Is.EqualTo(_New));
            Assert.That(checks[1].Image, Is.EqualTo("redis:7"));
        }

        void CheckUpdates_ShouldOnlyReadAndQuoteEveryImage()
        {
            var command = DockerCommands.CheckUpdates(["nginx", "x;reboot", "ghcr.io/acme/app:1"], 15);
            Assert.That(command.Verb, Is.EqualTo(DockerVerb.CheckUpdates));
            Assert.That(command.Script, Does.Contain("'nginx' 'ghcr.io/acme/app:1'").And.Contain("timeout 15 docker buildx imagetools inspect")
                .And.Not.Contain("reboot").And.Not.Contain("pull").And.Not.Contain("up -d").And.Not.Contain("restart"));
        }

        void Without_WhenStackWasUpdated_ShouldDropItsImagesSoTheBadgeGoes()
        {
            var containers = new[] { Container("a", "nginx", "web"), Container("b", "redis", "db") };
            var checks = new[] { new DockerImageCheck("nginx", [_Old], _New), new DockerImageCheck("redis", [_Old], _New) };

            var kept = DockerUpdateRules.Without(checks, ["nginx"]);

            Assert.That(DockerUpdateRules.Stacks(containers, kept), Is.EqualTo(new[] { "db" }));
        }

        void Stacks_ShouldListStacksHoldingAnUpdatableImage()
        {
            var containers = new[] { Container("a", "nginx", "web"), Container("b", "redis:7", "web"), Container("c", "db", "data"), Container("d", "nginx", null), Container("e", "app", "zz") };
            var checks = new[] { new DockerImageCheck("nginx", [_Old], _New), new DockerImageCheck("redis:7", [_Old], _Old), new DockerImageCheck("db", [_Old], _Old), new DockerImageCheck("app", [_Old], _New) };
            Assert.That(DockerUpdateRules.Stacks(containers, checks), Is.EqualTo(new[] { "web", "zz" }));
        }

        void Images_ShouldBeDistinctAndCheckable() =>
            Assert.That(DockerUpdateRules.Images([Container("a", "nginx", "web"), Container("b", "nginx", "web"), Container("c", "app@sha256:1", null), Container("d", "redis:7", null)]),
                Is.EqualTo(new[] { "nginx", "redis:7" }));

        void HasUpdate_WhenRegistryDigestIsNotKeptLocally_ShouldBeTrue() =>
            Assert.That(DockerUpdateRules.HasUpdate(new DockerImageCheck("nginx", [_Old], _New)), Is.True);

        void HasUpdate_WhenRegistryDigestIsKeptLocally_ShouldBeFalse() =>
            Assert.That(DockerUpdateRules.HasUpdate(new DockerImageCheck("nginx", [_Old, _New], _New)), Is.False);

        void HasUpdate_WhenRegistryDoesNotAnswer_ShouldBeFalse(string remote) =>
            Assert.That(DockerUpdateRules.HasUpdate(new DockerImageCheck("nginx", [_Old], remote)), Is.False);

        void HasUpdate_WhenImageBuiltLocallyHasNoDigest_ShouldBeFalse() =>
            Assert.That(DockerUpdateRules.HasUpdate(new DockerImageCheck("app", [], _New)), Is.False);

        void Parse_WhenRemoteIsAnErrorMessage_ShouldGiveNoDigest() =>
            Assert.That(DockerUpdateRules.Parse($"nginx\tnginx@{_Old}\tERROR: not found")[0].Remote, Is.Empty);

        void CheckUpdates_WhenNoImage_ShouldDoNothing() => Assert.That(DockerCommands.CheckUpdates([], 15).Script, Is.EqualTo("true"));
    }

    private static readonly (string? image, bool expected)[] IsCheckable_ShouldAcceptOnlyRegistryNamesCases =
    [
        ("nginx", true),
        ("nginx:1.27", true),
        ("ghcr.io/acme/app:latest", true),
        ("registry:5000/team/app", true),
        ("nginx@sha256:abc", false),
        ("sha256:0123456789ab", false),
        ("a b", false),
        ("x;rm -rf /", false),
        ("$(id)", false),
        ("", false),
        (null, false),
    ];
}
