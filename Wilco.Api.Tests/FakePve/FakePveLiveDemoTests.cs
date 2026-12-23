using Wilco.FakePve;

namespace Wilco.Api.Tests.FakePve;

/// <summary>Live demo of the fake Proxmox (FAKEPVE_DEMO): 24 h of successful tasks, one backup running, at most one failure (Metz).</summary>
[TestFixture]
public sealed class FakePveLiveDemoTests
{
    private static List<Dictionary<string, object?>> Tasks(int seed, bool live) =>
        new FakePveState(new FakePveOptions { ClusterName = "pve-test", Seed = seed, NodeCount = 3, LiveDemo = live }).Tasks(null, null, 500);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Tasks_WhenLiveDemoOnParis_ShouldHaveHistoryOneRunningAndNoFailure", Tasks_WhenLiveDemoOnParis_ShouldHaveHistoryOneRunningAndNoFailure),
            ("Tasks_WhenLiveDemoOnMetz_ShouldHaveAtMostOneFailure", Tasks_WhenLiveDemoOnMetz_ShouldHaveAtMostOneFailure),
            ("Tasks_WhenNotLiveDemo_ShouldKeepMinimalSet", Tasks_WhenNotLiveDemo_ShouldKeepMinimalSet));

        void Tasks_WhenLiveDemoOnParis_ShouldHaveHistoryOneRunningAndNoFailure()
        {
            var tasks = Tasks(1, live: true);

            Assert.Multiple(() =>
            {
                Assert.That(tasks, Has.Count.GreaterThan(10), "historique de 24 h");
                Assert.That(tasks.Count(t => !t.ContainsKey("status")), Is.EqualTo(1), "une sauvegarde en cours");
                Assert.That(tasks.Where(t => t.ContainsKey("status")).All(t => Equals(t["status"], "OK")), Is.True, "aucun échec à Paris");
                Assert.That(tasks.Any(t => Equals(t["type"], "qmigrate") && t["user"] is string user && user.EndsWith("@pve", StringComparison.Ordinal)), Is.True);
            });
        }

        void Tasks_WhenLiveDemoOnMetz_ShouldHaveAtMostOneFailure()
        {
            var tasks = Tasks(FakePveState.MetzSeed, live: true);

            Assert.That(tasks.Count(t => t.TryGetValue("status", out var s) && !Equals(s, "OK")), Is.LessThanOrEqualTo(1));
        }

        void Tasks_WhenNotLiveDemo_ShouldKeepMinimalSet()
        {
            Assert.That(Tasks(1, live: false), Has.Count.EqualTo(1), "jeu minimal des tests : la seule sauvegarde en échec");
        }
    }
}
