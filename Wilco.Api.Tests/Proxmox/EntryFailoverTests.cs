using Wilco.Connecteur.Proxmox;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Choice of the entry node: active URL remembered, failed URL set aside for a while, periodic return to the main one.</summary>
[TestFixture]
public sealed class EntryFailoverTests
{
    private static readonly string[] _Urls = ["https://pve1:8006", "https://pve2:8006", "https://pve3:8006"];

    private ManualTimeProvider _Time = null!;
    private EntryFailover _Failover = null!;

    [SetUp]
    public void SetUp()
    {
        _Time = new ManualTimeProvider(new DateTimeOffset(2026, 10, 3, 8, 0, 0, TimeSpan.Zero));
        _Failover = new EntryFailover(_Urls, _Time);
    }

    [Test]
    public void AllRules()
    {
        Scenarios.RunEach(
            SetUp,
            null,
            ("Failed_ShouldReportOnlyTheFirstFailureAndKeepItsDate", Failed_ShouldReportOnlyTheFirstFailureAndKeepItsDate),
            ("Plan_WhenDelaysAreSet_ShouldFollowTheSettingsReadAtEachChoice", Plan_WhenDelaysAreSet_ShouldFollowTheSettingsReadAtEachChoice),
            ("Snapshot_ShouldDescribeActiveDownAndAnsweringUrls", Snapshot_ShouldDescribeActiveDownAndAnsweringUrls),
            ("Plan_WhenPrimaryRetryDue_ShouldTryPrimaryFirstAndReturnToItWhenItAnswers", Plan_WhenPrimaryRetryDue_ShouldTryPrimaryFirstAndReturnToItWhenItAnswers),
            ("Succeeded_WhenActiveFallbackAlsoDown_ShouldMoveToTheOneThatAnswers", Succeeded_WhenActiveFallbackAlsoDown_ShouldMoveToTheOneThatAnswers),
            ("Succeeded_WhenPrimaryDownAndFallbackAnswers_ShouldKeepFallbackForNextRequests", Succeeded_WhenPrimaryDownAndFallbackAnswers_ShouldKeepFallbackForNextRequests),
            ("Succeeded_WhenFallbackAnswersWhilePrimaryHealthy_ShouldStayOnPrimary", Succeeded_WhenFallbackAnswersWhilePrimaryHealthy_ShouldStayOnPrimary),
            ("Plan_WhenPrimaryRetryFails_ShouldWaitAnotherIntervalBeforeRetrying", Plan_WhenPrimaryRetryFails_ShouldWaitAnotherIntervalBeforeRetrying),
            ("Plan_WhenCooldownElapsed_ShouldTryFailedUrlAgainAfterActiveOne", Plan_WhenCooldownElapsed_ShouldTryFailedUrlAgainAfterActiveOne),
            ("Plan_WhenSingleUrl_ShouldAlwaysTryIt", Plan_WhenSingleUrl_ShouldAlwaysTryIt),
            ("Plan_WhenEverythingDown_ShouldTryOnlyTheActiveUrl", Plan_WhenEverythingDown_ShouldTryOnlyTheActiveUrl),
            ("Plan_WhenNothingKnown_ShouldTryPrimaryThenFallbacksInOrder", Plan_WhenNothingKnown_ShouldTryPrimaryThenFallbacksInOrder),
            ("Plan_WhenEntryNodeRestarts_ShouldUseLearnedClusterMemberThenReturnToEntry",
                Plan_WhenEntryNodeRestarts_ShouldUseLearnedClusterMemberThenReturnToEntry));

        void Plan_WhenEntryNodeRestarts_ShouldUseLearnedClusterMemberThenReturnToEntry()
        {
            // A single URL entered (the pve1 entry node); the members learned from cluster/status become gateways (pinned CA).
            var members = new EntryMembers();
            using var status = System.Text.Json.JsonDocument.Parse("""
                {"data":[{"type":"cluster","name":"lab"},{"type":"node","name":"pve1","ip":"10.0.0.1"},
                         {"type":"node","name":"pve2","ip":"10.0.0.2"},{"type":"node","name":"pve3","ip":"10.0.0.3"}]}
                """);
            string[] entered = ["https://10.0.0.1:8006"];
            var learned = members.Observe("dc", entered, "/cluster/status", status.RootElement);
            var doors = global::Entities.Services.EntryDoorRules.MemberUrls("https://10.0.0.1:8006", ["https://10.0.0.1:8006"], members.Get("dc", entered).Members,
                caPinned: true, fingerprintPinned: false, members.Get("dc", entered).Fingerprints);
            string[] urls = ["https://10.0.0.1:8006", .. doors];
            var maintenance = true;
            var failover = new EntryFailover(urls, _Time, avoided: () => maintenance ? ["pve1", "10.0.0.1"] : []);

            var duringMaintenance = failover.Plan();
            maintenance = false;
            failover.Failed(0, "connexion impossible");
            failover.Succeeded(1);
            var entryDown = failover.Plan();
            failover.Failed(1, "connexion impossible");
            failover.Failed(2, "connexion impossible");
            var allDown = failover.Plan();
            _Time.Advance(EntryFailoverDelays.Default.PrimaryRetry);
            var retry = failover.Plan();
            failover.Succeeded(0);

            Assert.Multiple(() =>
            {
                Assert.That(learned, Is.True);
                Assert.That(doors, Is.EqualTo(new[] { "https://10.0.0.2:8006", "https://10.0.0.3:8006" }), "les autres membres, au port de l'entrée");
                Assert.That(duringMaintenance, Is.EqualTo(new[] { 1, 2, 0 }), "nœud d'entrée en maintenance : jamais en premier");
                Assert.That(entryDown, Is.EqualTo(new[] { 1, 2 }), "entrée injoignable : un membre sert");
                Assert.That(allDown, Is.EqualTo(new[] { 1 }), "tout injoignable : un seul essai, l'erreur claire du transport");
                Assert.That(retry[0], Is.EqualTo(0), "retour à l'entrée retentée en premier");
                Assert.That(failover.ActiveUrl, Is.EqualTo("https://10.0.0.1:8006"), "l'entrée répond : elle sert de nouveau");
            });
        }

        void Failed_ShouldReportOnlyTheFirstFailureAndKeepItsDate()
        {
            var start = _Time.GetUtcNow();
            var first = _Failover.Failed(1, "connexion impossible");
            _Time.Advance(TimeSpan.FromMinutes(1));
            var second = _Failover.Failed(1, "nom introuvable (DNS)");

            var state = _Failover.Snapshot()[1];
            Assert.Multiple(() =>
            {
                Assert.That(first, Is.True);
                Assert.That(second, Is.False, "déjà en panne : rien de nouveau à journaliser");
                Assert.That(state.DownSince, Is.EqualTo(start));
                Assert.That(state.LastFailure, Is.EqualTo(start.AddMinutes(1)));
                Assert.That(state.LastError, Is.EqualTo("nom introuvable (DNS)"));
            });
        }

        void Plan_WhenDelaysAreSet_ShouldFollowTheSettingsReadAtEachChoice()
        {
            var delays = new EntryFailoverDelays(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10));
            var failover = new EntryFailover(_Urls, _Time, () => delays);
            failover.Failed(0, "connexion impossible");
            failover.Succeeded(1);

            _Time.Advance(TimeSpan.FromSeconds(5));
            var afterCooldown = failover.Plan();
            delays = delays with { PrimaryRetry = TimeSpan.FromSeconds(5) };
            var afterChange = failover.Plan();

            Assert.Multiple(() =>
            {
                Assert.That(afterCooldown, Is.EqualTo(new[] { 1, 0, 2 }), "écartée 5 s seulement");
                Assert.That(afterChange, Is.EqualTo(new[] { 0, 1, 2 }), "nouveau délai de retour pris aussitôt");
            });
        }

        void Snapshot_ShouldDescribeActiveDownAndAnsweringUrls()
        {
            _Failover.Failed(0, "connexion impossible");
            _Failover.Succeeded(1);

            var snapshot = _Failover.Snapshot();

            Assert.Multiple(() =>
            {
                Assert.That(snapshot.Select(s => s.Url), Is.EqualTo(_Urls));
                Assert.That(snapshot.Select(s => s.Active), Is.EqualTo(new[] { false, true, false }));
                Assert.That(snapshot[0].DownSince, Is.Not.Null);
                Assert.That(snapshot[1].LastSuccess, Is.EqualTo(_Time.GetUtcNow()));
                Assert.That(snapshot[2].DownSince, Is.Null);
                Assert.That(snapshot[2].LastSuccess, Is.Null, "jamais essayée");
            });
        }

        void Plan_WhenPrimaryRetryDue_ShouldTryPrimaryFirstAndReturnToItWhenItAnswers()
        {
            _Failover.Failed(0, "connexion impossible");
            _Failover.Succeeded(1);

            _Time.Advance(EntryFailoverDelays.Default.PrimaryRetry);
            var plan = _Failover.Plan();
            var switched = _Failover.Succeeded(0);

            Assert.Multiple(() =>
            {
                Assert.That(plan, Is.EqualTo(new[] { 0, 1, 2 }));
                Assert.That(switched, Is.True);
                Assert.That(_Failover.Active, Is.Zero);
            });
        }

        void Succeeded_WhenActiveFallbackAlsoDown_ShouldMoveToTheOneThatAnswers()
        {
            _Failover.Failed(0, "connexion impossible");
            _Failover.Succeeded(1);
            _Failover.Failed(1, "connexion impossible");

            Assert.Multiple(() =>
            {
                Assert.That(_Failover.Plan(), Is.EqualTo(new[] { 2 }));
                Assert.That(_Failover.Succeeded(2), Is.True);
                Assert.That(_Failover.ActiveUrl, Is.EqualTo("https://pve3:8006"));
            });
        }

        void Succeeded_WhenPrimaryDownAndFallbackAnswers_ShouldKeepFallbackForNextRequests()
        {
            _Failover.Failed(0, "connexion impossible");
            var switched = _Failover.Succeeded(1);

            Assert.Multiple(() =>
            {
                Assert.That(switched, Is.True);
                Assert.That(_Failover.ActiveUrl, Is.EqualTo("https://pve2:8006"));
                Assert.That(_Failover.Plan(), Is.EqualTo(new[] { 1, 2 }), "la principale en échec est écartée");
            });
        }

        void Succeeded_WhenFallbackAnswersWhilePrimaryHealthy_ShouldStayOnPrimary()
        {
            // Health check (or request sent before a return to the main one): we do not leave a main URL that answers.
            var switched = _Failover.Succeeded(2);

            Assert.Multiple(() =>
            {
                Assert.That(switched, Is.False);
                Assert.That(_Failover.Active, Is.Zero);
            });
        }

        void Plan_WhenPrimaryRetryFails_ShouldWaitAnotherIntervalBeforeRetrying()
        {
            _Failover.Failed(0, "connexion impossible");
            _Failover.Succeeded(1);
            _Time.Advance(EntryFailoverDelays.Default.PrimaryRetry);
            _Failover.Failed(0, "connexion impossible");
            _Failover.Succeeded(1);

            _Time.Advance(EntryFailoverDelays.Default.Cooldown);

            Assert.That(_Failover.Plan()[0], Is.EqualTo(1), "toujours sur le secours : prochain retour dans 2 minutes");
        }

        void Plan_WhenCooldownElapsed_ShouldTryFailedUrlAgainAfterActiveOne()
        {
            _Failover.Failed(0, "connexion impossible");
            _Failover.Succeeded(1);

            _Time.Advance(EntryFailoverDelays.Default.Cooldown);

            Assert.That(_Failover.Plan(), Is.EqualTo(new[] { 1, 0, 2 }));
        }

        void Plan_WhenSingleUrl_ShouldAlwaysTryIt()
        {
            var single = new EntryFailover(["https://pve1:8006"], _Time);
            single.Failed(0, "connexion impossible");

            Assert.That(single.Plan(), Is.EqualTo(new[] { 0 }));
        }

        void Plan_WhenEverythingDown_ShouldTryOnlyTheActiveUrl()
        {
            foreach (var index in new[] { 0, 1, 2 })
                _Failover.Failed(index, "connexion impossible");

            Assert.That(_Failover.Plan(), Is.EqualTo(new[] { 0 }), "un seul essai : pas plus long qu'avec une URL unique");
        }

        void Plan_WhenNothingKnown_ShouldTryPrimaryThenFallbacksInOrder() =>
            Assert.That(_Failover.Plan(), Is.EqualTo(new[] { 0, 1, 2 }));
    }
}
