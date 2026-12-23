using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Wait of a maintenance's quorum / Ceph guard: measured severity, lexicographic comparison, worsenings counted, deadline,
///     quorum without waiting.
/// </summary>
[TestFixture]
public sealed class GuardWatchTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 4, 10, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Compare_ShouldFollowTheLexicographicOrderOfTheComponents", Compare_ShouldFollowTheLexicographicOrderOfTheComponents),
            ("Observe_WhenItWorsensTwice_ShouldAskWithWhatWorsened", Observe_WhenItWorsensTwice_ShouldAskWithWhatWorsened),
            ("Observe_WhenItImprovesOrStaysStable_ShouldKeepWaitingWithoutCountingAWorsening", Observe_WhenItImprovesOrStaysStable_ShouldKeepWaitingWithoutCountingAWorsening),
            ("Observe_WhenCephIsUnreadable_ShouldNeitherCountNorForgetTheLastMeasure", Observe_WhenCephIsUnreadable_ShouldNeitherCountNorForgetTheLastMeasure),
            ("Worsening_ShouldListWhatIncreasedWithTheFigures", Worsening_ShouldListWhatIncreasedWithTheFigures),
            ("Observe_WhenTheDeadlineIsReached_ShouldAsk", Observe_WhenTheDeadlineIsReached_ShouldAsk),
            ("Describe_ShouldGiveEveryFigure", Describe_ShouldGiveEveryFigure),
            ("Measure_ShouldReadHealthOsdsPgsAndObjects", Measure_ShouldReadHealthOsdsPgsAndObjects),
            ("Observe_WhenTheGuardPasses_ShouldLetTheMaintenanceGoOn", Observe_WhenTheGuardPasses_ShouldLetTheMaintenanceGoOn),
            ("Observe_WhenTheMaximumWaitIsZero_ShouldAskAtTheFirstFailure", Observe_WhenTheMaximumWaitIsZero_ShouldAskAtTheFirstFailure),
            ("Observe_WhenTheQuorumWouldBeLost_ShouldAskWithoutWaiting", Observe_WhenTheQuorumWouldBeLost_ShouldAskWithoutWaiting),
            ("""HealthLevel_ShouldOrderOkWarnErrAndTreatUnknownAsWarn ("HEALTH_OK", 0)""", () => HealthLevel_ShouldOrderOkWarnErrAndTreatUnknownAsWarn("HEALTH_OK", 0)),
            ("""HealthLevel_ShouldOrderOkWarnErrAndTreatUnknownAsWarn ("HEALTH_WARN", 1)""", () => HealthLevel_ShouldOrderOkWarnErrAndTreatUnknownAsWarn("HEALTH_WARN", 1)),
            ("""HealthLevel_ShouldOrderOkWarnErrAndTreatUnknownAsWarn ("HEALTH_ERR", 2)""", () => HealthLevel_ShouldOrderOkWarnErrAndTreatUnknownAsWarn("HEALTH_ERR", 2)),
            ("HealthLevel_ShouldOrderOkWarnErrAndTreatUnknownAsWarn (null, 1)", () => HealthLevel_ShouldOrderOkWarnErrAndTreatUnknownAsWarn(null, 1)),
            ("""HealthLevel_ShouldOrderOkWarnErrAndTreatUnknownAsWarn ("HEALTH_UNKNOWN", 1)""", () => HealthLevel_ShouldOrderOkWarnErrAndTreatUnknownAsWarn("HEALTH_UNKNOWN", 1)));

        void Compare_ShouldFollowTheLexicographicOrderOfTheComponents()
        {
            var oneOsdDown = Severity(osdsDown: 1, unclean: 13, degraded: 96_812);

            Assert.Multiple(() =>
            {
                Assert.That(GuardWatch.Compare(null, oneOsdDown), Is.EqualTo(WatchTrend.First));
                Assert.That(GuardWatch.Compare(oneOsdDown, oneOsdDown with { }), Is.EqualTo(WatchTrend.Stable));
                Assert.That(GuardWatch.Compare(oneOsdDown, oneOsdDown with { DegradedObjects = 90_000 }), Is.EqualTo(WatchTrend.Better), "recovery en cours");
                Assert.That(GuardWatch.Compare(oneOsdDown, oneOsdDown with { OsdsDown = 2 }), Is.EqualTo(WatchTrend.Worse));
                Assert.That(GuardWatch.Compare(oneOsdDown, Severity(unclean: 40, degraded: 500_000, misplaced: 9_000)), Is.EqualTo(WatchTrend.Better),
                    "l'OSD revenu l'emporte sur plus d'objets dégradés");
                Assert.That(GuardWatch.Compare(oneOsdDown, oneOsdDown with { UnfoundObjects = 1, OsdsDown = 0, DegradedObjects = 0 }), Is.EqualTo(WatchTrend.Worse),
                    "un objet introuvable pèse plus que tout ce qui suit");
                Assert.That(GuardWatch.Compare(oneOsdDown, oneOsdDown with { Health = 2, OsdsDown = 0 }), Is.EqualTo(WatchTrend.Worse), "HEALTH_ERR");
                Assert.That(GuardWatch.Compare(oneOsdDown, oneOsdDown with { QuorumLost = true, Health = 0 }), Is.EqualTo(WatchTrend.Worse), "le quorum d'abord");
            });
        }

        void Observe_WhenItWorsensTwice_ShouldAskWithWhatWorsened()
        {
            var state = GuardWatch.Start(_Now, TimeSpan.FromMinutes(30));

            (state, _) = GuardWatch.Observe(state, Failing(Severity(osdsDown: 1, unclean: 13, degraded: 96_812)), _Now, 2);
            (state, var once) = GuardWatch.Observe(state, Failing(Severity(osdsDown: 2, unclean: 27, degraded: 201_406)), _Now.AddSeconds(30), 2);
            (state, var better) = GuardWatch.Observe(state, Failing(Severity(osdsDown: 2, unclean: 27, degraded: 150_000)), _Now.AddSeconds(60), 2);
            (state, var twice) = GuardWatch.Observe(state, Failing(Severity(osdsDown: 4, inactive: 3, unclean: 54, degraded: 387_248)), _Now.AddSeconds(90), 2);

            Assert.Multiple(() =>
            {
                Assert.That(once, Is.EqualTo(GuardVerdict.Wait), "une aggravation : on attend encore");
                Assert.That(better, Is.EqualTo(GuardVerdict.Wait));
                Assert.That(twice, Is.EqualTo(GuardVerdict.AskWorsened), "deux aggravations, même non consécutives");
                Assert.That(state.Worsened, Is.EqualTo(2));
                Assert.That(state.Worsenings, Has.Count.EqualTo(2));
                Assert.That(state.Worsenings[1], Does.Contain($"{Messages.GuardWatch_Part_Inactive} : 0 → 3"));
            });
        }

        void Observe_WhenItImprovesOrStaysStable_ShouldKeepWaitingWithoutCountingAWorsening()
        {
            var state = GuardWatch.Start(_Now, TimeSpan.FromMinutes(30));

            (state, var first) = GuardWatch.Observe(state, Failing(Severity(osdsDown: 1, unclean: 13, degraded: 96_812)), _Now, 2);
            (state, var better) = GuardWatch.Observe(state, Failing(Severity(unclean: 3, degraded: 1_873)), _Now.AddSeconds(30), 2);
            (state, var stable) = GuardWatch.Observe(state, Failing(Severity(unclean: 3, degraded: 1_873)), _Now.AddSeconds(60), 2);

            Assert.Multiple(() =>
            {
                Assert.That(new[] { first, better, stable }, Is.All.EqualTo(GuardVerdict.Wait));
                Assert.That(state.Trend, Is.EqualTo(WatchTrend.Stable));
                Assert.That(state.Worsened, Is.Zero);
                Assert.That(state.Last, Is.EqualTo(Severity(unclean: 3, degraded: 1_873)));
            });
        }

        void Observe_WhenCephIsUnreadable_ShouldNeitherCountNorForgetTheLastMeasure()
        {
            var state = GuardWatch.Start(_Now, TimeSpan.FromMinutes(30));
            var measured = Severity(osdsDown: 1, unclean: 13, degraded: 96_812);

            (state, _) = GuardWatch.Observe(state, Failing(measured), _Now, 1);
            (state, var unreadable) = GuardWatch.Observe(state, new GuardReading(false, false, null), _Now.AddSeconds(30), 1);
            (state, var same) = GuardWatch.Observe(state, Failing(measured), _Now.AddSeconds(60), 1);

            Assert.Multiple(() =>
            {
                Assert.That(unreadable, Is.EqualTo(GuardVerdict.Wait));
                Assert.That(same, Is.EqualTo(GuardVerdict.Wait), "comparée à la dernière mesure lisible : stable");
                Assert.That(state.Worsened, Is.Zero);
            });
        }

        void Worsening_ShouldListWhatIncreasedWithTheFigures()
        {
            var before = Severity(osdsDown: 1, unclean: 13, degraded: 96_812);
            var after = before with { OsdsDown = 2, UncleanPgs = 27, DegradedObjects = 90_000 };

            var text = GuardWatch.Worsening(before, after);

            Assert.Multiple(() =>
            {
                Assert.That(text, Does.Contain($"{Messages.GuardWatch_Part_OsdDown} : 1 → 2"));
                Assert.That(text, Does.Contain($"{Messages.GuardWatch_Part_Unclean} : 13 → 27"));
                Assert.That(text, Does.Not.Contain(Messages.GuardWatch_Part_Degraded), "ce qui a baissé n'est pas cité");
            });
        }

        void Observe_WhenTheDeadlineIsReached_ShouldAsk()
        {
            var state = GuardWatch.Start(_Now, TimeSpan.FromMinutes(30));
            var stuck = Failing(Severity(osdsDown: 1, unclean: 13, degraded: 96_812));

            (state, var before) = GuardWatch.Observe(state, stuck, _Now.AddMinutes(29), 2);
            (_, var after) = GuardWatch.Observe(state, stuck, _Now.AddMinutes(30), 2);
            // Ceph refusal ("ok-to-stop") on a healthy cluster: it has no figure, no component moves; ten refusals in
            // a row wait without counting a worsening (even with 1 allowed), then the deadline asks.
            var refused = Failing(Severity(health: 0));
            var refusal = GuardWatch.Start(_Now, TimeSpan.FromMinutes(30));
            var polls = new List<GuardVerdict>();
            for (var poll = 0; poll < 10; poll++)
            {
                (refusal, var verdict) = GuardWatch.Observe(refusal, refused, _Now.AddMinutes(poll), 1);
                polls.Add(verdict);
            }

            var (late, lateVerdict) = GuardWatch.Observe(refusal, refused, _Now.AddMinutes(30), 1);

            Assert.Multiple(() =>
            {
                Assert.That(before, Is.EqualTo(GuardVerdict.Wait));
                Assert.That(after, Is.EqualTo(GuardVerdict.AskTimeout));
                Assert.That(polls, Is.All.EqualTo(GuardVerdict.Wait), "refus identiques : on attend");
                Assert.That(late.Worsened, Is.Zero, "un refus sans chiffre n'est jamais une aggravation");
                Assert.That(lateVerdict, Is.EqualTo(GuardVerdict.AskTimeout));
            });
        }

        void Describe_ShouldGiveEveryFigure()
        {
            var text = GuardWatch.Describe(Severity(osdsDown: 2, unclean: 27, degraded: 201_406));

            Assert.Multiple(() =>
            {
                Assert.That(text, Does.StartWith("HEALTH_WARN"));
                Assert.That(text, Does.Contain("hors service 2").And.Contain("non clean 27"));
                Assert.That(text, Does.Contain(201_406.ToString("N0", System.Globalization.CultureInfo.CurrentCulture)));
            });
        }

        void Measure_ShouldReadHealthOsdsPgsAndObjects()
        {
            var pgs = new CephPgSummaryDto
            {
                Total = 161, DegradedObjects = 1873, MisplacedObjects = 42, UnfoundObjects = 3,
                States = [State("active+clean", 140), State("active+undersized+degraded", 18), State("undersized+degraded+peered", 3)]
            };

            var severity = GuardWatch.Measure(false, "HEALTH_ERR", new CephOsdCountsDto { Total = 12, Up = 10, In = 11 }, pgs);

            Assert.That(severity, Is.EqualTo(new ClusterSeverity(false, 2, 3, 3, 2, 1, 21, 1873, 42)));
        }

        void Observe_WhenTheGuardPasses_ShouldLetTheMaintenanceGoOn()
        {
            var state = GuardWatch.Start(_Now, TimeSpan.FromMinutes(30));

            var (_, verdict) = GuardWatch.Observe(state, new GuardReading(true, false, Severity()), _Now, 2);

            Assert.That(verdict, Is.EqualTo(GuardVerdict.Passed));
        }

        void Observe_WhenTheMaximumWaitIsZero_ShouldAskAtTheFirstFailure() =>
            Assert.That(GuardWatch.Observe(GuardWatch.Start(_Now, TimeSpan.Zero), Failing(Severity(osdsDown: 1)), _Now, 2).Verdict,
                Is.EqualTo(GuardVerdict.AskTimeout));

        void Observe_WhenTheQuorumWouldBeLost_ShouldAskWithoutWaiting() =>
            Assert.That(GuardWatch.Observe(GuardWatch.Start(_Now, TimeSpan.FromMinutes(30)), new GuardReading(false, true, Severity(quorumLost: true)), _Now, 2)
                .Verdict, Is.EqualTo(GuardVerdict.AskQuorumLost));

        void HealthLevel_ShouldOrderOkWarnErrAndTreatUnknownAsWarn(string? health, int level) =>
            Assert.That(GuardWatch.HealthLevel(health), Is.EqualTo(level));
    }

    // ------------------------------------------------------------------------------------------------

    private static GuardReading Failing(ClusterSeverity severity) => new(false, false, severity);

    private static ClusterSeverity Severity(bool quorumLost = false, int health = 1, long unfound = 0, int inactive = 0, int osdsDown = 0, int osdsOut = 0,
        int unclean = 0, long degraded = 0, long misplaced = 0) => new(quorumLost, health, unfound, inactive, osdsDown, osdsOut, unclean, degraded, misplaced);

    private static CephPgStateDto State(string state, int count) => new() { State = state, Count = count };
}
