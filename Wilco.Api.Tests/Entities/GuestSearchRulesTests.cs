using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class GuestSearchRulesTests
{
    private static readonly GuestSummary _Guest = new()
    {
        DatacenterId = "dc1", DatacenterName = "Paris", VmId = 5005, Name = "docker-01", Node = "pve1", Status = "running", Tags = ["prod", "Web"]
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Matches_WhenWordIsAPartOfTheNumber_ShouldMatchLikeTheScreens", Matches_WhenWordIsAPartOfTheNumber_ShouldMatchLikeTheScreens),
            ("""MatchesPool_WhenWordIsInThePoolName_ShouldMatch ("metz", true)""", () => MatchesPool_WhenWordIsInThePoolName_ShouldMatch("metz", true)),
            ("""MatchesPool_WhenWordIsInThePoolName_ShouldMatch ("LABO", true)""", () => MatchesPool_WhenWordIsInThePoolName_ShouldMatch("LABO", true)),
            ("""MatchesPool_WhenWordIsInThePoolName_ShouldMatch ("autre", false)""", () => MatchesPool_WhenWordIsInThePoolName_ShouldMatch("autre", false)),
            ("Words_WhenSearchHasSeveralWords_ShouldSplitOnSpaces", Words_WhenSearchHasSeveralWords_ShouldSplitOnSpaces),
            ("""Matches_WhenWordIsInNameNumberOrTag_ShouldMatch ("DOCKER", true)""", () => Matches_WhenWordIsInNameNumberOrTag_ShouldMatch("DOCKER", true)),
            ("""Matches_WhenWordIsInNameNumberOrTag_ShouldMatch ("web", true)""", () => Matches_WhenWordIsInNameNumberOrTag_ShouldMatch("web", true)),
            ("""Matches_WhenWordIsInNameNumberOrTag_ShouldMatch ("500", true)""", () => Matches_WhenWordIsInNameNumberOrTag_ShouldMatch("500", true)),
            ("""Matches_WhenWordIsInNameNumberOrTag_ShouldMatch ("pve1", false)""", () => Matches_WhenWordIsInNameNumberOrTag_ShouldMatch("pve1", false)),
            ("MatchesPool_WhenTheVmHasNoPool_ShouldNotMatch", MatchesPool_WhenTheVmHasNoPool_ShouldNotMatch),
            ("Words_WhenSearchIsEmpty_ShouldGiveNoWord", Words_WhenSearchIsEmpty_ShouldGiveNoWord));

        void Matches_WhenWordIsAPartOfTheNumber_ShouldMatchLikeTheScreens()
        {
            var mcp = InfraMcpRules.FilterGuests([_Guest], null, null, null, "500");
            Assert.Multiple(() =>
            {
                Assert.That(GuestSearchRules.Matches(_Guest, "500"), Is.True);
                Assert.That(mcp, Has.Count.EqualTo(1));
            });
        }

        void MatchesPool_WhenWordIsInThePoolName_ShouldMatch(string word, bool expected) =>
            Assert.That(GuestSearchRules.MatchesPool(_Guest with { Pool = "client-Metz-labo" }, word), Is.EqualTo(expected));

        void Words_WhenSearchHasSeveralWords_ShouldSplitOnSpaces() =>
            Assert.That(GuestSearchRules.Words("  docker   01 "), Is.EqualTo(new[] { "docker", "01" }));

        void Matches_WhenWordIsInNameNumberOrTag_ShouldMatch(string word, bool expected) =>
            Assert.That(GuestSearchRules.Matches(_Guest, word), Is.EqualTo(expected));

        void MatchesPool_WhenTheVmHasNoPool_ShouldNotMatch() => Assert.That(GuestSearchRules.MatchesPool(_Guest, "metz"), Is.False);

        void Words_WhenSearchIsEmpty_ShouldGiveNoWord() => Assert.That(GuestSearchRules.Words(null), Is.Empty);
    }
}
