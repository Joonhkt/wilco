using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ConnectivityRulesTests
{
    private static readonly ConnectivityThresholds _Thresholds = new(SlowMs: 1000, FailuresBeforeDown: 2, LossFailures: 2, ClockSkewSeconds: 30);

    private static ConnectivityCheck Check() => new()
    {
        Reachable = true, LatencyMs = 12, RecentChecks = 10, Quorate = true, NodesOnline = 3, NodesTotal = 3, ClockSkewSeconds = 0,
        Versions = ["9.0.10"]
    };

    private static ConnectivityCheck Unreachable(int failures, ProbeFailure failure = ProbeFailure.Connection) => Check() with
    {
        Reachable = false, Failure = failure, Failures = failures, LatencyMs = null, Error = "Connection refused (pve1:8006)", Quorate = null,
        NodesOnline = 0, NodesTotal = 0
    };

    private static InfraStatusDto Status(string name, InfraState state, EndpointKind kind = EndpointKind.Pve, params ConnectivityIssueKind[] issues) => new()
    {
        Id = name, Name = name, Kind = kind, State = state,
        Issues = [.. issues.Select(k => new ConnectivityIssueDto { Kind = k, Severity = state, Text = k.ToString().ToLowerInvariant() })]
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Evaluate_ShouldDegradeForEachReasonAndListThemWorstFirst", Evaluate_ShouldDegradeForEachReasonAndListThemWorstFirst),
            ("Families_WhenProblems_ShouldPutTheWorstFirstAndCountTheOthers", Families_WhenProblems_ShouldPutTheWorstFirstAndCountTheOthers),
            ("Evaluate_WhenOneFailure_ShouldOnlyBeDegradedThenDownAfterTheThreshold", Evaluate_WhenOneFailure_ShouldOnlyBeDegradedThenDownAfterTheThreshold),
            ("RememberPeak_ShouldKeepTheHighestPingOfEachMinuteWithinThePeriod", RememberPeak_ShouldKeepTheHighestPingOfEachMinuteWithinThePeriod),
            ("StatusGlyph_ShouldGiveTheWorstProblemGlyphAndNoneWithoutProblem", StatusGlyph_ShouldGiveTheWorstProblemGlyphAndNoneWithoutProblem),
            ("IssueGlyph_WhenAProblem_ShouldGiveTheGlyphOfItsCause", IssueGlyph_WhenAProblem_ShouldGiveTheGlyphOfItsCause),
            ("Describe_ShouldGiveTheCountTheWorstProblemAndTheOthers", Describe_ShouldGiveTheCountTheWorstProblemAndTheOthers),
            ("SignalChanged_ShouldIgnoreANewPingButNotANewProblem", SignalChanged_ShouldIgnoreANewPingButNotANewProblem),
            ("Worst_ShouldOrderDownDegradedUnknownUp", Worst_ShouldOrderDownDegradedUnknownUp),
            ("""Evaluate_WhenTokenOrCertificateIsRefused_ShouldBeDownAtTheFirstCheck (ProbeFailure.Token, ConnectivityIssueKind.TokenRefused, "jeton refusé")""", () => Evaluate_WhenTokenOrCertificateIsRefused_ShouldBeDownAtTheFirstCheck(ProbeFailure.Token, ConnectivityIssueKind.TokenRefused, "jeton refusé")),
            ("""Evaluate_WhenTokenOrCertificateIsRefused_ShouldBeDownAtTheFirstCheck (ProbeFailure.Certificate, ConnectivityIssueKind.CertificateRefused, "certificat refusé")""", () => Evaluate_WhenTokenOrCertificateIsRefused_ShouldBeDownAtTheFirstCheck(ProbeFailure.Certificate, ConnectivityIssueKind.CertificateRefused, "certificat refusé")),
            ("Families_WhenEverythingIsUp_ShouldCountWithoutHeadline", Families_WhenEverythingIsUp_ShouldCountWithoutHeadline),
            ("Losses_ShouldCountIsolatedFailuresButNeitherARealOutageNorTheOngoingOne", Losses_ShouldCountIsolatedFailuresButNeitherARealOutageNorTheOngoingOne),
            ("Evaluate_WhenEverythingAnswersQuickly_ShouldBeUpWithoutIssue", Evaluate_WhenEverythingAnswersQuickly_ShouldBeUpWithoutIssue),
            ("""Evaluate_WhenTheTokenDoesNotSeeEverything_ShouldSayRightsIncomplete (true, false, "état du cluster refusé")""", () => Evaluate_WhenTheTokenDoesNotSeeEverything_ShouldSayRightsIncomplete(true, false, "état du cluster refusé")),
            ("""Evaluate_WhenTheTokenDoesNotSeeEverything_ShouldSayRightsIncomplete (false, true, "aucun datastore visible")""", () => Evaluate_WhenTheTokenDoesNotSeeEverything_ShouldSayRightsIncomplete(false, true, "aucun datastore visible")),
            ("ClockSkew_ShouldBeServerMinusApplicationInWholeSeconds", ClockSkew_ShouldBeServerMinusApplicationInWholeSeconds),
            ("Average_ShouldOnlyKeepSamplesOfThePeriod", Average_ShouldOnlyKeepSamplesOfThePeriod),
            ("Families_WhenOnlyAnIsolatedFailure_ShouldNotCountItAsReachable", Families_WhenOnlyAnIsolatedFailure_ShouldNotCountItAsReachable),
            ("Remember_ShouldKeepOnlyTheLastChecksOfTheWindow", Remember_ShouldKeepOnlyTheLastChecksOfTheWindow),
            ("Evaluate_WhenTheAnswerIsNotAProxmoxApi_ShouldSayInvalidAnswerOnceDown", Evaluate_WhenTheAnswerIsNotAProxmoxApi_ShouldSayInvalidAnswerOnceDown),
            ("Announcement_ShouldJoinTheFamiliesWithStablePhrases", Announcement_ShouldJoinTheFamiliesWithStablePhrases),
            ("Evaluate_WhenAFallbackEntryIsDownButThePrimaryServes_ShouldBeDegraded", Evaluate_WhenAFallbackEntryIsDownButThePrimaryServes_ShouldBeDegraded),
            ("Evaluate_WhenThresholdsAreZero_ShouldIgnoreLatencyLossAndClock", Evaluate_WhenThresholdsAreZero_ShouldIgnoreLatencyLossAndClock),
            ("Evaluate_WhenFailuresBeforeDownIsOne_ShouldBeDownAtOnce", Evaluate_WhenFailuresBeforeDownIsOne_ShouldBeDownAtOnce),
            ("Evaluate_WhenFewerFailuresThanTheLossThreshold_ShouldStayUp", Evaluate_WhenFewerFailuresThanTheLossThreshold_ShouldStayUp),
            ("Evaluate_WhenTheClockIsWithinTolerance_ShouldStayUp", Evaluate_WhenTheClockIsWithinTolerance_ShouldStayUp),
            ("Evaluate_WhenTheClockIsAhead_ShouldSayAhead", Evaluate_WhenTheClockIsAhead_ShouldSayAhead),
            ("Evaluate_WhenPbsWithoutClusterInformation_ShouldBeUp", Evaluate_WhenPbsWithoutClusterInformation_ShouldBeUp),
            ("NodesState_WhenNodesAreOnline_ShouldColorThePill (8, 8, InfraState.Up)", () => NodesState_WhenNodesAreOnline_ShouldColorThePill(8, 8, InfraState.Up)),
            ("NodesState_WhenNodesAreOnline_ShouldColorThePill (6, 8, InfraState.Degraded)", () => NodesState_WhenNodesAreOnline_ShouldColorThePill(6, 8, InfraState.Degraded)),
            ("NodesState_WhenNodesAreOnline_ShouldColorThePill (0, 8, InfraState.Down)", () => NodesState_WhenNodesAreOnline_ShouldColorThePill(0, 8, InfraState.Down)),
            ("NodesState_WhenNodesAreOnline_ShouldColorThePill (0, 0, InfraState.Unknown)", () => NodesState_WhenNodesAreOnline_ShouldColorThePill(0, 0, InfraState.Unknown)),
            ("Families_WhenAFamilyHasNoInfrastructure_ShouldGiveNoPill", Families_WhenAFamilyHasNoInfrastructure_ShouldGiveNoPill),
            ("IssueGlyph_WhenAnyProblem_ShouldGiveABootstrapIcon", IssueGlyph_WhenAnyProblem_ShouldGiveABootstrapIcon),
            ("EntryShortName_WhenTheHostIsAnIpOrADnsName_ShouldGiveTheNodeNameOrTheFirstLabel", EntryShortName_WhenTheHostIsAnIpOrADnsName_ShouldGiveTheNodeNameOrTheFirstLabel),
            ("EntryLatencyState_WhenSlowOrSilent_ShouldColorThePing", EntryLatencyState_WhenSlowOrSilent_ShouldColorThePing),
            ("EntryVersionsDiffer_WhenVersionsAreTheSame_ShouldBeFalse", EntryVersionsDiffer_WhenVersionsAreTheSame_ShouldBeFalse));

        void EntryShortName_WhenTheHostIsAnIpOrADnsName_ShouldGiveTheNodeNameOrTheFirstLabel()
        {
            var nodes = new Dictionary<string, string> { ["10.0.42.13"] = "pve-demo3" };
            Assert.Multiple(() =>
            {
                Assert.That(ConnectivityRules.EntryShortName("https://10.0.42.13:8006", nodes), Is.EqualTo("pve-demo3"));
                Assert.That(ConnectivityRules.EntryShortName("https://10.0.42.11:8006", nodes), Is.EqualTo("10.0.42.11"));
                Assert.That(ConnectivityRules.EntryShortName("https://pve1.lab.example.org:8006/"), Is.EqualTo("pve1"));
                Assert.That(ConnectivityRules.EntryShortName("https://pve1:8006"), Is.EqualTo("pve1"));
                Assert.That(ConnectivityRules.EntryShortName("https://[fd00::1]:8006"), Is.EqualTo("fd00::1"));
            });
        }

        void EntryLatencyState_WhenSlowOrSilent_ShouldColorThePing()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ConnectivityRules.EntryLatencyState(new EntryPingDto { Url = "u", LatencyMs = 4 }, 1000), Is.EqualTo(InfraState.Up));
                Assert.That(ConnectivityRules.EntryLatencyState(new EntryPingDto { Url = "u", LatencyMs = 1450 }, 1000), Is.EqualTo(InfraState.Degraded));
                Assert.That(ConnectivityRules.EntryLatencyState(new EntryPingDto { Url = "u", LatencyMs = 1450 }, 0), Is.EqualTo(InfraState.Up));
                Assert.That(ConnectivityRules.EntryLatencyState(new EntryPingDto { Url = "u", Error = "délai dépassé" }, 1000), Is.EqualTo(InfraState.Down));
            });
        }

        void EntryVersionsDiffer_WhenVersionsAreTheSame_ShouldBeFalse()
        {
            EntryPingDto Entry(string? version) => new() { Url = "u", Version = version };
            Assert.Multiple(() =>
            {
                Assert.That(ConnectivityRules.EntryVersionsDiffer([Entry("9.2.25"), Entry("9.2.25"), Entry(null)]), Is.False);
                Assert.That(ConnectivityRules.EntryVersionsDiffer([Entry("9.2.25"), Entry("9.2.26")]), Is.True);
            });
        }

        void Evaluate_ShouldDegradeForEachReasonAndListThemWorstFirst()
        {
            var evaluation = ConnectivityRules.Evaluate(Check() with
            {
                LatencyMs = 1500, Quorate = false, NodesOnline = 2, FallbackInUse = true, RecentFailures = 3, ClockSkewSeconds = -45,
                ClusterStatusRefused = false, Versions = ["9.0.10", "8.4.1", "9.0.10"]
            }, _Thresholds);

            Assert.Multiple(() =>
            {
                Assert.That(evaluation.State, Is.EqualTo(InfraState.Degraded));
                Assert.That(evaluation.Issues.Select(i => i.Kind), Is.EqualTo(new[]
                {
                    ConnectivityIssueKind.QuorumLost, ConnectivityIssueKind.NodesOffline, ConnectivityIssueKind.Fallback, ConnectivityIssueKind.Intermittent,
                    ConnectivityIssueKind.Slow, ConnectivityIssueKind.ClockSkew, ConnectivityIssueKind.VersionMismatch
                }));
                Assert.That(evaluation.Issues.Select(i => i.Text), Is.EqualTo(new[]
                {
                    "quorum perdu", "Nœuds hors ligne : 1", "URL de secours", "pertes : 3/10", "lent : 1500 ms", "horloge décalée de 45 s", "versions différentes"
                }));
                Assert.That(evaluation.Reason, Does.Contain("Nœuds hors ligne : 1 sur 3"));
                Assert.That(evaluation.Reason, Does.Contain("URL de secours en service"));
                Assert.That(evaluation.Reason, Does.Contain("ping lent : 1500 ms (seuil 1000 ms)"));
                Assert.That(evaluation.Reason, Does.Contain("échecs isolés 3 sur les 10 dernières vérifications"));
                Assert.That(evaluation.Reason, Does.Contain("en retard de 45 s"));
                Assert.That(evaluation.Reason, Does.Contain("8.4.1, 9.0.10"));
            });
        }

        void Families_WhenProblems_ShouldPutTheWorstFirstAndCountTheOthers()
        {
            var families = ConnectivityRules.Families(
            [
                Status("Alpha", InfraState.Up),
                Status("Lyon", InfraState.Degraded, EndpointKind.Pve, ConnectivityIssueKind.Slow),
                Status("Cobalt", InfraState.Down, EndpointKind.Pve, ConnectivityIssueKind.Unreachable),
                Status("Brest", InfraState.Degraded, EndpointKind.Pve, ConnectivityIssueKind.QuorumLost),
                Status("Nouveau", InfraState.Unknown)
            ]);
            var pve = families.Single();

            Assert.Multiple(() =>
            {
                Assert.That(pve.Items.Select(s => s.Name), Is.EqualTo(new[] { "Cobalt", "Brest", "Lyon", "Nouveau", "Alpha" }));
                Assert.That(pve.State, Is.EqualTo(InfraState.Down));
                Assert.That((pve.Reachable, pve.Total), Is.EqualTo((3, 5)));
                Assert.That(pve.OtherProblems, Is.EqualTo(2));
            });
        }

        void Evaluate_WhenOneFailure_ShouldOnlyBeDegradedThenDownAfterTheThreshold()
        {
            var once = ConnectivityRules.Evaluate(Unreachable(1), _Thresholds);
            var twice = ConnectivityRules.Evaluate(Unreachable(2), _Thresholds);

            Assert.Multiple(() =>
            {
                Assert.That(once.State, Is.EqualTo(InfraState.Degraded));
                Assert.That(once.Issues.Single().Kind, Is.EqualTo(ConnectivityIssueKind.FailedOnce));
                Assert.That(once.Issues[0].Text, Is.EqualTo("sans réponse"));
                Assert.That(once.Reason, Does.Contain("dernière vérification en échec").And.Contain("Connection refused"));
                Assert.That(twice.State, Is.EqualTo(InfraState.Down));
                Assert.That(twice.Issues.Single().Text, Is.EqualTo("injoignable"));
                Assert.That(twice.Reason, Does.Contain("injoignable depuis plusieurs vérifications (2)"));
            });
        }

        void RememberPeak_ShouldKeepTheHighestPingOfEachMinuteWithinThePeriod()
        {
            var now = new DateTimeOffset(2026, 10, 7, 12, 0, 30, TimeSpan.Zero);
            var old = new[] { (now.AddHours(-25), 900L), (now.AddHours(-2), 40L) };

            var peaks = ConnectivityRules.RememberPeak(old, now, 12, TimeSpan.FromHours(24));
            peaks = ConnectivityRules.RememberPeak(peaks, now.AddSeconds(20), 30, TimeSpan.FromHours(24));
            peaks = ConnectivityRules.RememberPeak(peaks, now.AddSeconds(25), 8, TimeSpan.FromHours(24));

            Assert.Multiple(() =>
            {
                Assert.That(peaks, Has.Count.EqualTo(2), "la mesure de plus de 24 h est oubliée, une seule par minute");
                Assert.That(peaks[^1].Ms, Is.EqualTo(30), "le plus haut de la minute");
                Assert.That(ConnectivityRules.Peak(peaks), Is.EqualTo(40));
                Assert.That(ConnectivityRules.Peak([]), Is.Null);
            });
        }

        void StatusGlyph_ShouldGiveTheWorstProblemGlyphAndNoneWithoutProblem()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ConnectivityRules.StatusGlyph(Status("Paris", InfraState.Up)), Is.Null);
                Assert.That(ConnectivityRules.StatusGlyph(Status("Nouveau", InfraState.Unknown)), Is.Null);
                Assert.That(ConnectivityRules.StatusGlyph(Status("Lyon", InfraState.Degraded, EndpointKind.Pve, ConnectivityIssueKind.Slow,
                    ConnectivityIssueKind.ClockSkew)), Is.EqualTo("bi-speedometer"));
                Assert.That(ConnectivityRules.StatusGlyph(Status("PBS", InfraState.Down, EndpointKind.Pbs, ConnectivityIssueKind.TokenRefused)),
                    Is.EqualTo("bi-key-fill"));
                Assert.That(ConnectivityRules.StatusGlyph(Status("Cobalt", InfraState.Down)), Is.EqualTo("bi-x-lg"));
                Assert.That(ConnectivityRules.StatusGlyph(Status("Brest", InfraState.Degraded)), Is.EqualTo("bi-exclamation-lg"));
            });
        }

        void IssueGlyph_WhenAProblem_ShouldGiveTheGlyphOfItsCause()
        {
            var fautes = new List<string>();
            foreach (var (kind, glyph) in IssueGlyph_WhenAProblem_ShouldGiveTheGlyphOfItsCauseCases)
            {
                try { Check(kind, glyph); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({kind}, {glyph}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(ConnectivityIssueKind kind, string glyph)
            {
                Assert.That(ConnectivityRules.IssueGlyph(kind), Is.EqualTo(glyph));
            }
        }

        void Describe_ShouldGiveTheCountTheWorstProblemAndTheOthers()
        {
            var pve = ConnectivityRules.Families(
            [
                Status("Paris", InfraState.Up), Status("Cobalt", InfraState.Down, EndpointKind.Pve, ConnectivityIssueKind.Unreachable),
                Status("Lyon", InfraState.Degraded, EndpointKind.Pve, ConnectivityIssueKind.Slow)
            ]).Single();

            Assert.Multiple(() =>
            {
                Assert.That(ConnectivityRules.Describe(pve), Is.EqualTo("Proxmox VE : joignables 2 sur 3, Cobalt unreachable, autres problèmes : 1"));
                Assert.That(ConnectivityRules.Describe(pve, stable: true), Is.EqualTo("Proxmox VE : joignables 2 sur 3, Cobalt injoignable, autres problèmes : 1"));
            });
        }

        void SignalChanged_ShouldIgnoreANewPingButNotANewProblem()
        {
            var slow = Status("Lyon", InfraState.Degraded, EndpointKind.Pve, ConnectivityIssueKind.Slow);

            Assert.Multiple(() =>
            {
                Assert.That(ConnectivityRules.SignalChanged(null, slow), Is.True);
                Assert.That(ConnectivityRules.SignalChanged(slow, slow with { LatencyMs = 1300 }), Is.False);
                Assert.That(ConnectivityRules.SignalChanged(slow, Status("Lyon", InfraState.Degraded, EndpointKind.Pve, ConnectivityIssueKind.Slow,
                    ConnectivityIssueKind.ClockSkew)), Is.True);
                Assert.That(ConnectivityRules.SignalChanged(slow, Status("Lyon", InfraState.Up)), Is.True);
            });
        }

        void Worst_ShouldOrderDownDegradedUnknownUp()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ConnectivityRules.Worst([InfraState.Up, InfraState.Down, InfraState.Degraded]), Is.EqualTo(InfraState.Down));
                Assert.That(ConnectivityRules.Worst([InfraState.Up, InfraState.Degraded, InfraState.Unknown]), Is.EqualTo(InfraState.Degraded));
                Assert.That(ConnectivityRules.Worst([InfraState.Up, InfraState.Unknown]), Is.EqualTo(InfraState.Unknown));
                Assert.That(ConnectivityRules.Worst([InfraState.Up, InfraState.Up]), Is.EqualTo(InfraState.Up));
                Assert.That(ConnectivityRules.Worst([]), Is.EqualTo(InfraState.Unknown));
            });
        }

        void Evaluate_WhenTokenOrCertificateIsRefused_ShouldBeDownAtTheFirstCheck(ProbeFailure failure, ConnectivityIssueKind kind, string text)
        {
            var evaluation = ConnectivityRules.Evaluate(Unreachable(1, failure), _Thresholds);

            Assert.Multiple(() =>
            {
                Assert.That(evaluation.State, Is.EqualTo(InfraState.Down));
                Assert.That(evaluation.Issues.Single().Kind, Is.EqualTo(kind));
                Assert.That(evaluation.Issues[0].Text, Is.EqualTo(text));
                Assert.That(evaluation.Issues[0].Detail, Does.Contain("Connection refused"), "la raison technique reste dans le détail");
            });
        }

        // ------------------------------------------------------------------ Pills per family
        void Families_WhenEverythingIsUp_ShouldCountWithoutHeadline()
        {
            var families = ConnectivityRules.Families([Status("Paris", InfraState.Up), Status("Lyon", InfraState.Up), Status("PBS", InfraState.Up, EndpointKind.Pbs)]);

            Assert.Multiple(() =>
            {
                Assert.That(families.Select(f => f.Kind), Is.EqualTo(new[] { EndpointKind.Pve, EndpointKind.Pbs }));
                Assert.That((families[0].Reachable, families[0].Total, families[0].State), Is.EqualTo((2, 2, InfraState.Up)));
                Assert.That(families[0].Headline, Is.Null);
                Assert.That((families[1].Reachable, families[1].Total), Is.EqualTo((1, 1)));
            });
        }

        void Losses_ShouldCountIsolatedFailuresButNeitherARealOutageNorTheOngoingOne()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ConnectivityRules.Losses([true, false, true, false, true], failuresBeforeDown: 2), Is.EqualTo(2));
                Assert.That(ConnectivityRules.Losses([true, false, false, false, true], failuresBeforeDown: 2), Is.Zero, "panne franche : rouge, pas des pertes");
                Assert.That(ConnectivityRules.Losses([true, false, false, true], failuresBeforeDown: 3), Is.EqualTo(2), "deux échecs sous le seuil de 3");
                Assert.That(ConnectivityRules.Losses([true, true, false], failuresBeforeDown: 2), Is.Zero, "échec en cours");
            });
        }

        // ------------------------------------------------------------------ State and problems of an infrastructure
        void Evaluate_WhenEverythingAnswersQuickly_ShouldBeUpWithoutIssue()
        {
            var evaluation = ConnectivityRules.Evaluate(Check(), _Thresholds);

            Assert.Multiple(() =>
            {
                Assert.That(evaluation.State, Is.EqualTo(InfraState.Up));
                Assert.That(evaluation.Issues, Is.Empty);
                Assert.That(evaluation.Reason, Is.Null);
            });
        }

        void Evaluate_WhenTheTokenDoesNotSeeEverything_ShouldSayRightsIncomplete(bool clusterRefused, bool noDatastore, string detail)
        {
            var issue = ConnectivityRules.Evaluate(Check() with { ClusterStatusRefused = clusterRefused, NoDatastoreVisible = noDatastore }, _Thresholds).Issues.Single();

            Assert.Multiple(() =>
            {
                Assert.That(issue.Kind, Is.EqualTo(ConnectivityIssueKind.RightsIncomplete));
                Assert.That(issue.Text, Is.EqualTo("droits du jeton incomplets"));
                Assert.That(issue.Detail, Does.StartWith(detail));
            });
        }

        void ClockSkew_ShouldBeServerMinusApplicationInWholeSeconds()
        {
            var now = new DateTimeOffset(2026, 10, 5, 14, 0, 0, 400, TimeSpan.Zero);

            Assert.Multiple(() =>
            {
                Assert.That(ConnectivityRules.ClockSkew(now.AddSeconds(45).AddMilliseconds(-400), now), Is.EqualTo(45));
                Assert.That(ConnectivityRules.ClockSkew(new DateTimeOffset(2026, 10, 5, 13, 59, 0, TimeSpan.Zero), now), Is.EqualTo(-60));
                Assert.That(ConnectivityRules.ClockSkew(null, now), Is.Null);
            });
        }

        void Average_ShouldOnlyKeepSamplesOfThePeriod()
        {
            var now = new DateTimeOffset(2026, 10, 3, 14, 0, 0, TimeSpan.Zero);
            var samples = new[] { (now.AddMinutes(-10), 500L), (now.AddMinutes(-4), 10L), (now.AddMinutes(-1), 21L) };

            Assert.Multiple(() =>
            {
                Assert.That(ConnectivityRules.Average(samples, now.AddMinutes(-5)), Is.EqualTo(16));
                Assert.That(ConnectivityRules.Average(samples, now), Is.Null);
            });
        }

        void Families_WhenOnlyAnIsolatedFailure_ShouldNotCountItAsReachable()
        {
            var pve = ConnectivityRules.Families([Status("Paris", InfraState.Degraded, EndpointKind.Pve, ConnectivityIssueKind.FailedOnce), Status("Lyon", InfraState.Up)])
                .Single();

            Assert.Multiple(() =>
            {
                Assert.That((pve.Reachable, pve.Total), Is.EqualTo((1, 2)));
                Assert.That(pve.State, Is.EqualTo(InfraState.Degraded));
            });
        }

        // ------------------------------------------------------------------ Mesures
        void Remember_ShouldKeepOnlyTheLastChecksOfTheWindow()
        {
            IReadOnlyList<bool> outcomes = [];
            foreach (var answered in new[] { false, true, true, false, true })
                outcomes = ConnectivityRules.Remember(outcomes, answered, window: 3);

            Assert.That(outcomes, Is.EqualTo(new[] { true, false, true }));
        }

        void Evaluate_WhenTheAnswerIsNotAProxmoxApi_ShouldSayInvalidAnswerOnceDown() =>
            Assert.That(ConnectivityRules.Evaluate(Unreachable(2, ProbeFailure.BadAnswer), _Thresholds).Issues.Single(),
                Has.Property(nameof(ConnectivityIssueDto.Kind)).EqualTo(ConnectivityIssueKind.BadAnswer).And
                    .Property(nameof(ConnectivityIssueDto.Text)).EqualTo("réponse invalide"));

        void Announcement_ShouldJoinTheFamiliesWithStablePhrases()
        {
            var families = ConnectivityRules.Families([Status("Lyon", InfraState.Degraded, EndpointKind.Pve, ConnectivityIssueKind.Slow), Status("PBS", InfraState.Up, EndpointKind.Pbs)]);

            Assert.That(ConnectivityRules.Announcement(families), Is.EqualTo("Proxmox VE : joignables 1 sur 1, Lyon dégradée. PBS : joignables 1 sur 1"));
        }

        void Evaluate_WhenAFallbackEntryIsDownButThePrimaryServes_ShouldBeDegraded() =>
            Assert.That(ConnectivityRules.Evaluate(Check() with { EntriesDown = 1 }, _Thresholds).Issues.Single().Detail,
                Does.Contain("Nœuds d'entrée sans réponse : 1"));

        void Evaluate_WhenThresholdsAreZero_ShouldIgnoreLatencyLossAndClock() =>
            Assert.That(ConnectivityRules.Evaluate(Check() with { LatencyMs = 99999, RecentFailures = 9, ClockSkewSeconds = 600 },
                _Thresholds with { SlowMs = 0, LossFailures = 0, ClockSkewSeconds = 0 }).State, Is.EqualTo(InfraState.Up));

        void Evaluate_WhenFailuresBeforeDownIsOne_ShouldBeDownAtOnce() =>
            Assert.That(ConnectivityRules.Evaluate(Unreachable(1), _Thresholds with { FailuresBeforeDown = 1 }).State, Is.EqualTo(InfraState.Down));

        void Evaluate_WhenFewerFailuresThanTheLossThreshold_ShouldStayUp() =>
            Assert.That(ConnectivityRules.Evaluate(Check() with { RecentFailures = 1 }, _Thresholds).State, Is.EqualTo(InfraState.Up));

        void Evaluate_WhenTheClockIsWithinTolerance_ShouldStayUp() =>
            Assert.That(ConnectivityRules.Evaluate(Check() with { ClockSkewSeconds = 30 }, _Thresholds).State, Is.EqualTo(InfraState.Up));

        void Evaluate_WhenTheClockIsAhead_ShouldSayAhead() =>
            Assert.That(ConnectivityRules.Evaluate(Check() with { ClockSkewSeconds = 120 }, _Thresholds).Reason, Does.Contain("en avance de 120 s"));

        void Evaluate_WhenPbsWithoutClusterInformation_ShouldBeUp() =>
            Assert.That(ConnectivityRules.Evaluate(Check() with { Quorate = null, NodesOnline = 0, NodesTotal = 0 }, _Thresholds).State, Is.EqualTo(InfraState.Up));

        void NodesState_WhenNodesAreOnline_ShouldColorThePill(int online, int total, InfraState expected) =>
            Assert.That(ConnectivityRules.NodesState(online, total), Is.EqualTo(expected));

        void Families_WhenAFamilyHasNoInfrastructure_ShouldGiveNoPill() =>
            Assert.That(ConnectivityRules.Families([Status("Paris", InfraState.Up)]).Select(f => f.Kind), Is.EqualTo(new[] { EndpointKind.Pve }));

        void IssueGlyph_WhenAnyProblem_ShouldGiveABootstrapIcon() =>
            Assert.That(Enum.GetValues<ConnectivityIssueKind>().Select(ConnectivityRules.IssueGlyph), Has.All.Match("^bi-[a-z0-9-]+$"));
    }

    // ------------------------------------------------------------------ Icon badge (cause of the problem)

    private static readonly (ConnectivityIssueKind kind, string glyph)[] IssueGlyph_WhenAProblem_ShouldGiveTheGlyphOfItsCauseCases =
    [
        (ConnectivityIssueKind.Unreachable, "bi-x-lg"),
        (ConnectivityIssueKind.ModuleUnreachable, "bi-x-lg"),
        (ConnectivityIssueKind.FailedOnce, "bi-x-lg"),
        (ConnectivityIssueKind.TokenRefused, "bi-key-fill"),
        (ConnectivityIssueKind.CertificateRefused, "bi-shield-fill-x"),
        (ConnectivityIssueKind.BadAnswer, "bi-exclamation-lg"),
        (ConnectivityIssueKind.QuorumLost, "bi-exclamation-lg"),
        (ConnectivityIssueKind.Slow, "bi-speedometer"),
        (ConnectivityIssueKind.Intermittent, "bi-reception-2"),
        (ConnectivityIssueKind.Fallback, "bi-signpost-split-fill"),
        (ConnectivityIssueKind.EntriesDown, "bi-dash-lg"),
        (ConnectivityIssueKind.NodesOffline, "bi-dash-lg"),
        (ConnectivityIssueKind.ClockSkew, "bi-clock-fill"),
        (ConnectivityIssueKind.RightsIncomplete, "bi-key-fill"),
        (ConnectivityIssueKind.VersionMismatch, "bi-layers-fill"),
    ];
}
