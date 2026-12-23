using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Evacuated: only the VMs that really left their node (pure core).</summary>
[TestFixture]
public sealed class EvacuatedRulesTests
{
    private static readonly DateTimeOffset _Noon = new(2026, 10, 30, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Away_WhenGuestIsElsewhere_ShouldBeListedWithItsSourceAndCurrentNode", Away_WhenGuestIsElsewhere_ShouldBeListedWithItsSourceAndCurrentNode),
            ("Away_WhenTwoNotesForOneGuest_ShouldKeepTheMostRecent", Away_WhenTwoNotesForOneGuest_ShouldKeepTheMostRecent),
            ("Away_WhenGuestIsBackOnItsSourceNode_ShouldNotBeListed", Away_WhenGuestIsBackOnItsSourceNode_ShouldNotBeListed),
            ("Away_WhenGuestIsGone_ShouldNotBeListed", Away_WhenGuestIsGone_ShouldNotBeListed));

        void Away_WhenGuestIsElsewhere_ShouldBeListedWithItsSourceAndCurrentNode()
        {
            var away = EvacuatedRules.Away([new(101, "pve2", _Noon, "alice@example.com")], new Dictionary<int, string> { [101] = "pve1" });

            Assert.That(away, Has.Count.EqualTo(1));
            Assert.Multiple(() =>
            {
                Assert.That(away[0].SourceNode, Is.EqualTo("pve2"));
                Assert.That(away[0].CurrentNode, Is.EqualTo("pve1"));
                Assert.That(away[0].By, Is.EqualTo("alice@example.com"));
            });
        }

        void Away_WhenTwoNotesForOneGuest_ShouldKeepTheMostRecent()
        {
            var away = EvacuatedRules.Away([new(101, "pve2", _Noon, "a"), new(101, "pve3", _Noon.AddHours(1), "b")], new Dictionary<int, string> { [101] = "pve1" });

            Assert.That(away.Single().SourceNode, Is.EqualTo("pve3"));
        }

        void Away_WhenGuestIsBackOnItsSourceNode_ShouldNotBeListed() =>
            Assert.That(EvacuatedRules.Away([new(101, "pve2", _Noon, "a")], new Dictionary<int, string> { [101] = "pve2" }), Is.Empty);

        void Away_WhenGuestIsGone_ShouldNotBeListed() =>
            Assert.That(EvacuatedRules.Away([new(101, "pve2", _Noon, "a")], new Dictionary<int, string>()), Is.Empty);
    }
}
