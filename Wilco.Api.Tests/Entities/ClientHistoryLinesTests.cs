using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ClientHistoryLinesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 9, 10, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("WithVpnResult_WhenTheLastVpnCheckFoundTheTunnelDown_ShouldShowItInsteadOfSucceeded", WithVpnResult_WhenTheLastVpnCheckFoundTheTunnelDown_ShouldShowItInsteadOfSucceeded),
            ("WithVpnResult_WhenThePingIsPartlyLost_ShouldMarkTheLineToWatchNotFailed", WithVpnResult_WhenThePingIsPartlyLost_ShouldMarkTheLineToWatchNotFailed),
            ("Collapse_WhenTheSameLineRepeatsWithinMinutes_ShouldKeepOneLineWithACount", Collapse_WhenTheSameLineRepeatsWithinMinutes_ShouldKeepOneLineWithACount),
            ("Collapse_WhenLinesAreSemaphoreTasksOrDiffer_ShouldKeepEveryLine", Collapse_WhenLinesAreSemaphoreTasksOrDiffer_ShouldKeepEveryLine),
            ("Outcome_WhenTheTaskRunsOrHasNoStart_ShouldCountFromItsStartOrStayEmpty", Outcome_WhenTheTaskRunsOrHasNoStart_ShouldCountFromItsStartOrStayEmpty),
            ("Short_WhenTheDetailIsLong_ShouldCutItWithAnEllipsis", Short_WhenTheDetailIsLong_ShouldCutItWithAnEllipsis),
            ("Short_WhenTheDetailIsARefusal_ShouldDropTheHttpCodeAndNeverCutInsideQuotes", Short_WhenTheDetailIsARefusal_ShouldDropTheHttpCodeAndNeverCutInsideQuotes),
            ("""Outcome_WhenTheTaskIsFinished_ShouldGiveItsIssueAndDuration (SemaphoreTaskStatus.Success, 20, "Réussie en 20 s")""", () => Outcome_WhenTheTaskIsFinished_ShouldGiveItsIssueAndDuration(SemaphoreTaskStatus.Success, 20, "Réussie en 20 s")),
            ("""Outcome_WhenTheTaskIsFinished_ShouldGiveItsIssueAndDuration (SemaphoreTaskStatus.Error, 125, "En échec après 2 min")""", () => Outcome_WhenTheTaskIsFinished_ShouldGiveItsIssueAndDuration(SemaphoreTaskStatus.Error, 125, "En échec après 2 min")),
            ("""Outcome_WhenTheTaskIsFinished_ShouldGiveItsIssueAndDuration (SemaphoreTaskStatus.Stopped, 4000, "Arrêtée après 1h06")""", () => Outcome_WhenTheTaskIsFinished_ShouldGiveItsIssueAndDuration(SemaphoreTaskStatus.Stopped, 4000, "Arrêtée après 1h06")),
            ("""Outcome_WhenTheTaskIsFinished_ShouldGiveItsIssueAndDuration (SemaphoreTaskStatus.Unknown, 20, "")""", () => Outcome_WhenTheTaskIsFinished_ShouldGiveItsIssueAndDuration(SemaphoreTaskStatus.Unknown, 20, "")),
            ("""Short_WhenTheDetailIsTechnical_ShouldKeepItsFirstPartOnly ("Import du pool acme (3 VM) ; environnement Semaphore acme (4)", "Import du pool acme")""", () => Short_WhenTheDetailIsTechnical_ShouldKeepItsFirstPartOnly("Import du pool acme (3 VM) ; environnement Semaphore acme (4)", "Import du pool acme")),
            ("""Short_WhenTheDetailIsTechnical_ShouldKeepItsFirstPartOnly ("storage=pbs; mode=Snapshot UPID:metz-pve-01:00001001:0000:vzdump:5000:root@pam:", "storage=pbs")""", () => Short_WhenTheDetailIsTechnical_ShouldKeepItsFirstPartOnly("storage=pbs; mode=Snapshot UPID:metz-pve-01:00001001:0000:vzdump:5000:root@pam:", "storage=pbs")),
            ("""Short_WhenTheDetailIsTechnical_ShouldKeepItsFirstPartOnly ("Relance des services (template Relancer les services, tâche Semaphore 45)", "Relance des services")""", () => Short_WhenTheDetailIsTechnical_ShouldKeepItsFirstPartOnly("Relance des services (template Relancer les services, tâche Semaphore 45)", "Relance des services")),
            ("""Short_WhenTheDetailIsTechnical_ShouldKeepItsFirstPartOnly ("   ", null)""", () => Short_WhenTheDetailIsTechnical_ShouldKeepItsFirstPartOnly("   ", null)),
            ("Short_WhenTheDetailIsTechnical_ShouldKeepItsFirstPartOnly (null, null)", () => Short_WhenTheDetailIsTechnical_ShouldKeepItsFirstPartOnly(null, null)));

        void WithVpnResult_WhenTheLastVpnCheckFoundTheTunnelDown_ShouldShowItInsteadOfSucceeded()
        {
            ClientHistoryEntryDto[] entries =
            [
                new() { At = _Now, Source = ClientHistorySource.Semaphore, Title = "Contrôler le tunnel VPN", Detail = "Réussie en 16 s", SemaphoreTaskId = 42, Success = true },
                new() { At = _Now.AddMinutes(-5), Source = ClientHistorySource.Semaphore, Title = "Redémarrer le service de l'application", Detail = "Réussie en 20 s", SemaphoreTaskId = 41, Success = true }
            ];
            var checks = new ClientCheckSummaryDto { Vpn = ClientCheckLevel.Critical, VpnState = ClientVpnState.TunnelDown, VpnTaskId = 42 };

            var lines = ClientHistoryLines.WithVpnResult(entries, checks);

            Assert.Multiple(() =>
            {
                Assert.That(lines[0].Detail, Is.EqualTo("VPN coupé"));
                Assert.That(lines[0].Success, Is.False);
                Assert.That(lines[0].Hint, Does.Contain("Réussie en 16 s"), "la durée reste au survol");
                Assert.That(lines[1], Is.EqualTo(entries[1]), "les autres tâches ne changent pas");
                Assert.That(ClientHistoryLines.WithVpnResult(entries, checks with { Vpn = ClientCheckLevel.Ok, VpnState = ClientVpnState.Up })[0].Detail,
                    Is.EqualTo("VPN établi"));
            });
        }

        void WithVpnResult_WhenThePingIsPartlyLost_ShouldMarkTheLineToWatchNotFailed()
        {
            ClientHistoryEntryDto[] entries =
                [new() { At = _Now, Source = ClientHistorySource.Semaphore, Title = "Contrôler le tunnel VPN", Detail = "Réussie en 16 s", SemaphoreTaskId = 42, Success = true }];
            var checks = new ClientCheckSummaryDto { Vpn = ClientCheckLevel.Warning, VpnState = ClientVpnState.PingFailed, VpnTaskId = 42 };

            var line = ClientHistoryLines.WithVpnResult(entries, checks)[0];
            var lost = ClientHistoryLines.WithVpnResult(entries, checks with { Vpn = ClientCheckLevel.Critical })[0];

            Assert.Multiple(() =>
            {
                Assert.That(line.Detail, Is.EqualTo("Ping perdu en partie"));
                Assert.That((line.Success, line.Warning), Is.EqualTo(((bool?)true, true)), "orange « À surveiller », ni « OK » ni en échec");
                Assert.That((lost.Success, lost.Warning), Is.EqualTo(((bool?)false, false)), "ping perdu en totalité : en échec");
            });
        }

        void Collapse_WhenTheSameLineRepeatsWithinMinutes_ShouldKeepOneLineWithACount()
        {
            ClientHistoryEntryDto Console(int minutesAgo) => new()
            {
                At = _Now.AddMinutes(-minutesAgo), Source = ClientHistorySource.Audit, Title = "Console", Detail = "acme-app-01", User = "Karim Benali", Success = true
            };

            var lines = ClientHistoryLines.Collapse([Console(1), Console(3), Console(4), Console(6), Console(60)]);

            Assert.Multiple(() =>
            {
                Assert.That(lines.Select(l => l.Title), Is.EqualTo(new[] { "Console × 4", "Console" }), "une heure plus tôt : une autre ligne");
                Assert.That(lines[0].At, Is.EqualTo(_Now.AddMinutes(-1)), "la plus récente reste");
            });
        }

        void Collapse_WhenLinesAreSemaphoreTasksOrDiffer_ShouldKeepEveryLine()
        {
            ClientHistoryEntryDto[] entries =
            [
                new() { At = _Now, Source = ClientHistorySource.Semaphore, Title = "Redémarrer le service de l'application", SemaphoreTaskId = 12, Success = true },
                new() { At = _Now.AddMinutes(-1), Source = ClientHistorySource.Semaphore, Title = "Redémarrer le service de l'application", SemaphoreTaskId = 11, Success = true },
                new() { At = _Now.AddMinutes(-2), Source = ClientHistorySource.Audit, Title = "Console", User = "Karim Benali", Success = true },
                new() { At = _Now.AddMinutes(-3), Source = ClientHistorySource.Audit, Title = "Console", User = "Sophie Laurent", Success = true }
            ];

            Assert.That(ClientHistoryLines.Collapse(entries), Has.Count.EqualTo(4), "une ligne par tâche ; personnes différentes");
        }

        void Outcome_WhenTheTaskRunsOrHasNoStart_ShouldCountFromItsStartOrStayEmpty()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientHistoryLines.Outcome(SemaphoreTaskStatus.Running, _Now.AddSeconds(-190), null, _Now), Is.EqualTo("En cours depuis 3 min"));
                Assert.That(ClientHistoryLines.Outcome(SemaphoreTaskStatus.Success, null, _Now, _Now), Is.Empty, "pas de durée sans début");
            });
        }

        void Short_WhenTheDetailIsARefusal_ShouldDropTheHttpCodeAndNeverCutInsideQuotes()
        {
            var whole = ClientHistoryLines.Short("HTTP 403 — Vous n'avez pas la fonction « Déployer un client » sur Labo.");
            var cut = ClientHistoryLines.Short("HTTP 403 — Vous n'avez pas la fonction « Déployer un client · Datacenter principal de Metz » sur Labo.") ?? "";

            Assert.Multiple(() =>
            {
                Assert.That(whole, Is.EqualTo("Vous n'avez pas la fonction « Déployer un client » sur Labo."));
                Assert.That(cut, Does.Not.Contain("HTTP").And.EndWith("…"));
                Assert.That(cut.Count(c => c == '«'), Is.EqualTo(cut.Count(c => c == '»')), cut);
            });
        }

        void Short_WhenTheDetailIsLong_ShouldCutItWithAnEllipsis()
        {
            var shortened = ClientHistoryLines.Short(new string('a', 80));

            Assert.Multiple(() =>
            {
                Assert.That(shortened, Has.Length.EqualTo(60).And.EndWith("…"));
                Assert.That(ClientHistoryLines.Short("3 machine(s) rangée(s) : v4-00b-vm2 = Production/-, v4-00a-vm1 = Production/-, vm3 = Test/-"),
                    Is.EqualTo("3 machines rangées"));
                Assert.That(ClientHistoryLines.Short("1 machine(s) rangée(s) : nav-valid3-r00a-1 = Production/"), Is.EqualTo("1 machine rangée : nav-valid3-r00a-1 = Production/"));
            });
        }

        void Outcome_WhenTheTaskIsFinished_ShouldGiveItsIssueAndDuration(SemaphoreTaskStatus status, int seconds, string expected) =>
            Assert.That(ClientHistoryLines.Outcome(status, _Now.AddSeconds(-seconds), _Now, _Now.AddHours(2)), Is.EqualTo(expected));

        void Short_WhenTheDetailIsTechnical_ShouldKeepItsFirstPartOnly(string? details, string? expected) =>
            Assert.That(ClientHistoryLines.Short(details), Is.EqualTo(expected));
    }
}
