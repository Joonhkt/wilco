using Entities.Localization;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Availability (SLA): readings, intervals, % over a period with gaps and maintenances, colors and display.</summary>
[TestFixture]
public sealed class AvailabilityRulesTests
{
    private static readonly DateTimeOffset _T0 = new(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan _Gap = TimeSpan.FromMinutes(5);
    private static readonly HashSet<string> _None = new(StringComparer.Ordinal);

    private static AvailabilitySpan Span(double startHours, double endHours, AvailabilityState state) =>
        new(_T0.AddHours(startHours), _T0.AddHours(endHours), state);

    private static AvailabilityProbe Pve(bool reachable = true, bool clusterRead = true, bool? quorate = true, int failures = 0,
        ProbeFailure failure = ProbeFailure.None, IReadOnlySet<string>? maintenance = null, bool clusterMaintenance = false) =>
        new(EndpointKind.Pve, reachable, failure, failures, 2, clusterRead, quorate, [("pve1", true), ("pve2", false)], false,
            maintenance ?? _None, clusterMaintenance);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Compute_WhenAlwaysUp_ShouldGiveAHundredPercent", Compute_WhenAlwaysUp_ShouldGiveAHundredPercent),
            ("Compute_WhenOneOutage_ShouldCountItAndItsDuration", Compute_WhenOneOutage_ShouldCountItAndItsDuration),
            ("Compute_WhenAMaintenance_ShouldExcludeItAndSayItApart", Compute_WhenAMaintenance_ShouldExcludeItAndSayItApart),
            ("Compute_WhenTheMeasureStartedInsideThePeriod_ShouldStartFromItAndSayWhen", Compute_WhenTheMeasureStartedInsideThePeriod_ShouldStartFromItAndSayWhen),
            ("Compute_WhenSpansCrossThePeriodBounds_ShouldClipThem", Compute_WhenSpansCrossThePeriodBounds_ShouldClipThem),
            ("Observe_WhenTheClusterAnswers_ShouldGiveTheClusterAndEachNode", Observe_WhenTheClusterAnswers_ShouldGiveTheClusterAndEachNode),
            ("Compute_WhenTheApplicationWasStopped_ShouldNotCountTheHoleAndSayIt", Compute_WhenTheApplicationWasStopped_ShouldNotCountTheHoleAndSayIt),
            ("Observe_WhenANodeIsInMaintenance_ShouldExcludeItAndKeepTheOthers", Observe_WhenANodeIsInMaintenance_ShouldExcludeItAndKeepTheOthers),
            ("Observe_WhenPbs_ShouldNeedAnAnswerAndItsDatastores (true, false, false, AvailabilityState.Up)", () => Observe_WhenPbs_ShouldNeedAnAnswerAndItsDatastores(true, false, false, AvailabilityState.Up)),
            ("Observe_WhenPbs_ShouldNeedAnAnswerAndItsDatastores (true, true, false, AvailabilityState.Down)", () => Observe_WhenPbs_ShouldNeedAnAnswerAndItsDatastores(true, true, false, AvailabilityState.Down)),
            ("Observe_WhenPbs_ShouldNeedAnAnswerAndItsDatastores (false, false, true, AvailabilityState.Down)", () => Observe_WhenPbs_ShouldNeedAnAnswerAndItsDatastores(false, false, true, AvailabilityState.Down)),
            ("Observe_WhenTheQuorumIsLostDuringAMaintenance_ShouldCountTheClusterInMaintenance", Observe_WhenTheQuorumIsLostDuringAMaintenance_ShouldCountTheClusterInMaintenance),
            ("Compute_WhenNothingMeasured_ShouldGiveNoPercent", Compute_WhenNothingMeasured_ShouldGiveNoPercent),
            ("Observe_WhenTheDatacenterIsUnreachable_ShouldCountTheClusterDownAndNotMeasureTheNodes", Observe_WhenTheDatacenterIsUnreachable_ShouldCountTheClusterDownAndNotMeasureTheNodes),
            ("""Format_WhenFrench_ShouldTruncateToTwoDecimals (100.0, "100 %")""", () => Format_WhenFrench_ShouldTruncateToTwoDecimals(100.0, "100 %")),
            ("""Format_WhenFrench_ShouldTruncateToTwoDecimals (99.95, "99,95 %")""", () => Format_WhenFrench_ShouldTruncateToTwoDecimals(99.95, "99,95 %")),
            ("""Format_WhenFrench_ShouldTruncateToTwoDecimals (99.999, "99,99 %")""", () => Format_WhenFrench_ShouldTruncateToTwoDecimals(99.999, "99,99 %")),
            ("""Format_WhenFrench_ShouldTruncateToTwoDecimals (95.0, "95 %")""", () => Format_WhenFrench_ShouldTruncateToTwoDecimals(95.0, "95 %")),
            ("Next_WhenSameStateWithinTheGap_ShouldExtend", Next_WhenSameStateWithinTheGap_ShouldExtend),
            ("Next_WhenTheStateChanges_ShouldSwitch", Next_WhenTheStateChanges_ShouldSwitch),
            ("Next_WhenTheLastMeasureIsOlderThanTheGap_ShouldRestartAndLeaveTheHoleUnmeasured", Next_WhenTheLastMeasureIsOlderThanTheGap_ShouldRestartAndLeaveTheHoleUnmeasured),
            ("Compute_WhenDownSpansTouch_ShouldCountOneOutage", Compute_WhenDownSpansTouch_ShouldCountOneOutage),
            ("Observe_WhenStandaloneNode_ShouldCountTheClusterUpWithoutQuorum", Observe_WhenStandaloneNode_ShouldCountTheClusterUpWithoutQuorum),
            ("Observe_WhenTheFailureIsNotAnOutage_ShouldMeasureNothing (1, ProbeFailure.Connection) : échec isolé : le trou est comblé par la tolérance", () => Observe_WhenTheFailureIsNotAnOutage_ShouldMeasureNothing(1, ProbeFailure.Connection)),
            ("Observe_WhenTheFailureIsNotAnOutage_ShouldMeasureNothing (5, ProbeFailure.Token) : jeton refusé : problème de l'application, pas une coupure", () => Observe_WhenTheFailureIsNotAnOutage_ShouldMeasureNothing(5, ProbeFailure.Token)),
            ("Observe_WhenTheFailureIsNotAnOutage_ShouldMeasureNothing (5, ProbeFailure.Certificate)", () => Observe_WhenTheFailureIsNotAnOutage_ShouldMeasureNothing(5, ProbeFailure.Certificate)),
            ("Observe_WhenTheClusterStatusIsUnreadable_ShouldMeasureNothing", Observe_WhenTheClusterStatusIsUnreadable_ShouldMeasureNothing),
            ("Next_WhenNothingIsOpen_ShouldRestart", Next_WhenNothingIsOpen_ShouldRestart),
            ("""Level_WhenComparedToTheObjective_ShouldBeGreenOrangeOrRed (99.95, "ok")""", () => Level_WhenComparedToTheObjective_ShouldBeGreenOrangeOrRed(99.95, "ok")),
            ("""Level_WhenComparedToTheObjective_ShouldBeGreenOrangeOrRed (99.9, "ok")""", () => Level_WhenComparedToTheObjective_ShouldBeGreenOrangeOrRed(99.9, "ok")),
            ("""Level_WhenComparedToTheObjective_ShouldBeGreenOrangeOrRed (99.5, "warn")""", () => Level_WhenComparedToTheObjective_ShouldBeGreenOrangeOrRed(99.5, "warn")),
            ("""Level_WhenComparedToTheObjective_ShouldBeGreenOrangeOrRed (99, "warn")""", () => Level_WhenComparedToTheObjective_ShouldBeGreenOrangeOrRed(99, "warn")),
            ("""Level_WhenComparedToTheObjective_ShouldBeGreenOrangeOrRed (98.9, "bad")""", () => Level_WhenComparedToTheObjective_ShouldBeGreenOrangeOrRed(98.9, "bad")),
            ("Level_WhenTheRedThresholdIsAboveTheObjective_ShouldUseTheObjective", Level_WhenTheRedThresholdIsAboveTheObjective_ShouldUseTheObjective),
            ("Level_WhenNotMeasured_ShouldBeMuted", Level_WhenNotMeasured_ShouldBeMuted),
            ("Format_WhenNotMeasured_ShouldShowADash", Format_WhenNotMeasured_ShouldShowADash));

        // =========================================================================================== Calcul
        void Compute_WhenAlwaysUp_ShouldGiveAHundredPercent()
        {
            var figures = AvailabilityRules.Compute([Span(0, 24, AvailabilityState.Up)], _T0, _T0.AddHours(24));

            Assert.Multiple(() =>
            {
                Assert.That(figures.Percent, Is.EqualTo(100));
                Assert.That(figures.Outages, Is.Zero);
                Assert.That(figures.UnmeasuredSeconds, Is.Zero);
                Assert.That(figures.Since, Is.Null);
            });
        }

        void Compute_WhenOneOutage_ShouldCountItAndItsDuration()
        {
            var figures = AvailabilityRules.Compute(
                [Span(0, 10, AvailabilityState.Up), Span(10, 11, AvailabilityState.Down), Span(11, 20, AvailabilityState.Up)], _T0, _T0.AddHours(20));

            Assert.Multiple(() =>
            {
                Assert.That(figures.Percent, Is.EqualTo(95).Within(1e-9));
                Assert.That(figures.Outages, Is.EqualTo(1));
                Assert.That(figures.DownSeconds, Is.EqualTo(3600));
            });
        }

        void Compute_WhenAMaintenance_ShouldExcludeItAndSayItApart()
        {
            var figures = AvailabilityRules.Compute(
                [Span(0, 9, AvailabilityState.Up), Span(9, 11, AvailabilityState.Maintenance), Span(11, 20, AvailabilityState.Up)], _T0, _T0.AddHours(20));

            Assert.Multiple(() =>
            {
                Assert.That(figures.Percent, Is.EqualTo(100), "ni pour ni contre");
                Assert.That(figures.MaintenanceSeconds, Is.EqualTo(7200));
                Assert.That(figures.Outages, Is.Zero);
            });
        }

        void Compute_WhenTheMeasureStartedInsideThePeriod_ShouldStartFromItAndSayWhen()
        {
            var figures = AvailabilityRules.Compute([Span(0, 2, AvailabilityState.Up), Span(2, 3, AvailabilityState.Down)], _T0.AddDays(-30), _T0.AddHours(3));

            Assert.Multiple(() =>
            {
                Assert.That(figures.Since, Is.EqualTo(_T0), "mise en service de la mesure");
                Assert.That(figures.UnmeasuredSeconds, Is.Zero, "rien avant la mise en service ne compte comme trou");
                Assert.That(figures.Percent, Is.EqualTo(200.0 / 3).Within(1e-9));
            });
        }

        void Compute_WhenSpansCrossThePeriodBounds_ShouldClipThem()
        {
            var figures = AvailabilityRules.Compute([Span(0, 10, AvailabilityState.Down), Span(10, 30, AvailabilityState.Up)], _T0.AddHours(5), _T0.AddHours(25));

            Assert.Multiple(() =>
            {
                Assert.That(figures.DownSeconds, Is.EqualTo(5 * 3600));
                Assert.That(figures.Percent, Is.EqualTo(75).Within(1e-9));
                Assert.That(figures.Outages, Is.EqualTo(1));
            });
        }

        // =========================================================================================== Readings
        void Observe_WhenTheClusterAnswers_ShouldGiveTheClusterAndEachNode()
        {
            var observations = AvailabilityRules.Observe(Pve());

            Assert.That(observations, Is.EqualTo(new[]
            {
                new AvailabilityObservation(AvailabilityKind.Cluster, "", AvailabilityState.Up),
                new AvailabilityObservation(AvailabilityKind.Node, "pve1", AvailabilityState.Up),
                new AvailabilityObservation(AvailabilityKind.Node, "pve2", AvailabilityState.Down)
            }));
        }

        void Compute_WhenTheApplicationWasStopped_ShouldNotCountTheHoleAndSayIt()
        {
            var figures = AvailabilityRules.Compute([Span(0, 8, AvailabilityState.Up), Span(12, 20, AvailabilityState.Up)], _T0, _T0.AddHours(20));

            Assert.Multiple(() =>
            {
                Assert.That(figures.Percent, Is.EqualTo(100), "le trou ne compte pas contre");
                Assert.That(figures.UnmeasuredSeconds, Is.EqualTo(4 * 3600));
            });
        }

        void Observe_WhenANodeIsInMaintenance_ShouldExcludeItAndKeepTheOthers()
        {
            var observations = AvailabilityRules.Observe(Pve(maintenance: new HashSet<string>(["pve2"], StringComparer.Ordinal)));

            Assert.That(observations.Single(o => o.Subject == "pve2").State, Is.EqualTo(AvailabilityState.Maintenance));
            Assert.That(observations.Single(o => o.Subject == "pve1").State, Is.EqualTo(AvailabilityState.Up));
        }

        void Observe_WhenPbs_ShouldNeedAnAnswerAndItsDatastores(bool reachable, bool datastoresFailed, bool failedTwice, AvailabilityState expected)
        {
            var probe = new AvailabilityProbe(EndpointKind.Pbs, reachable, reachable ? ProbeFailure.None : ProbeFailure.Timeout, failedTwice ? 2 : 0, 2,
                false, null, [], datastoresFailed, _None, false);

            Assert.That(AvailabilityRules.Observe(probe), Is.EqualTo(new[] { new AvailabilityObservation(AvailabilityKind.Pbs, "", expected) }));
        }

        void Observe_WhenTheQuorumIsLostDuringAMaintenance_ShouldCountTheClusterInMaintenance()
        {
            Assert.That(AvailabilityRules.Observe(Pve(quorate: false))[0].State, Is.EqualTo(AvailabilityState.Down));
            Assert.That(AvailabilityRules.Observe(Pve(quorate: false, clusterMaintenance: true))[0].State, Is.EqualTo(AvailabilityState.Maintenance));
        }

        void Compute_WhenNothingMeasured_ShouldGiveNoPercent()
        {
            Assert.That(AvailabilityRules.Compute([], _T0, _T0.AddDays(30)).Percent, Is.Null);
            Assert.That(AvailabilityRules.Compute([Span(0, 5, AvailabilityState.Maintenance)], _T0, _T0.AddHours(5)).Percent, Is.Null, "que de la maintenance");
        }

        void Observe_WhenTheDatacenterIsUnreachable_ShouldCountTheClusterDownAndNotMeasureTheNodes()
        {
            var observations = AvailabilityRules.Observe(Pve(reachable: false, failures: 2, failure: ProbeFailure.Connection));

            Assert.That(observations, Is.EqualTo(new[] { new AvailabilityObservation(AvailabilityKind.Cluster, "", AvailabilityState.Down) }));
        }

        void Format_WhenFrench_ShouldTruncateToTwoDecimals(double percent, string expected)
        {
            using var _ = new CultureScope(Languages.FrenchCulture);
            Assert.That(AvailabilityRules.Format(percent), Is.EqualTo(expected));
        }

        void Next_WhenSameStateWithinTheGap_ShouldExtend() =>
            Assert.That(AvailabilityRules.Next(Span(0, 1, AvailabilityState.Up), AvailabilityState.Up, _T0.AddHours(1).AddMinutes(4), _Gap),
                Is.EqualTo(AvailabilityStep.Extend));

        void Next_WhenTheStateChanges_ShouldSwitch() =>
            Assert.That(AvailabilityRules.Next(Span(0, 1, AvailabilityState.Up), AvailabilityState.Down, _T0.AddHours(1).AddSeconds(30), _Gap),
                Is.EqualTo(AvailabilityStep.Switch));

        void Next_WhenTheLastMeasureIsOlderThanTheGap_ShouldRestartAndLeaveTheHoleUnmeasured() =>
            Assert.That(AvailabilityRules.Next(Span(0, 1, AvailabilityState.Up), AvailabilityState.Up, _T0.AddHours(1).AddMinutes(6), _Gap),
                Is.EqualTo(AvailabilityStep.Restart));

        void Compute_WhenDownSpansTouch_ShouldCountOneOutage() =>
            Assert.That(AvailabilityRules.Compute([Span(0, 1, AvailabilityState.Down), Span(1, 2, AvailabilityState.Down), Span(3, 4, AvailabilityState.Down)],
                _T0, _T0.AddHours(4)).Outages, Is.EqualTo(2), "deux coupures : la troisième vient après un trou");

        void Observe_WhenStandaloneNode_ShouldCountTheClusterUpWithoutQuorum() =>
            Assert.That(AvailabilityRules.Observe(Pve(quorate: null))[0].State, Is.EqualTo(AvailabilityState.Up));

        void Observe_WhenTheFailureIsNotAnOutage_ShouldMeasureNothing(int failures, ProbeFailure failure) =>
            Assert.That(AvailabilityRules.Observe(Pve(reachable: false, failures: failures, failure: failure)), Is.Empty);

        void Observe_WhenTheClusterStatusIsUnreadable_ShouldMeasureNothing() =>
            Assert.That(AvailabilityRules.Observe(Pve(clusterRead: false)), Is.Empty);

        // =========================================================================================== Intervalles
        void Next_WhenNothingIsOpen_ShouldRestart() =>
            Assert.That(AvailabilityRules.Next(null, AvailabilityState.Up, _T0, _Gap), Is.EqualTo(AvailabilityStep.Restart));

        // =========================================================================================== Color and display
        void Level_WhenComparedToTheObjective_ShouldBeGreenOrangeOrRed(double percent, string expected) =>
            Assert.That(AvailabilityRules.Level(percent, 99.9, 99), Is.EqualTo(expected));

        void Level_WhenTheRedThresholdIsAboveTheObjective_ShouldUseTheObjective() =>
            Assert.That(AvailabilityRules.Level(99.5, 99, 99.8), Is.EqualTo("ok"));

        void Level_WhenNotMeasured_ShouldBeMuted() => Assert.That(AvailabilityRules.Level(null, 99.9, 99), Is.EqualTo("muted"));

        void Format_WhenNotMeasured_ShouldShowADash() => Assert.That(AvailabilityRules.Format(null), Is.EqualTo("—"));
    }
}
