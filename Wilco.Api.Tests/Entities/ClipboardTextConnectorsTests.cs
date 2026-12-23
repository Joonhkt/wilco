using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ClipboardTextConnectorsTests
{
    private static readonly DateTimeOffset _Start = new(2026, 10, 3, 8, 15, 2, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ClientHistory_WhenEntriesMixSources_ShouldWriteOneLinePerEntry", ClientHistory_WhenEntriesMixSources_ShouldWriteOneLinePerEntry),
            ("SemaphoreTask_ShouldStartWithAHeaderThenTheVariablesThenTheTimedOutput", SemaphoreTask_ShouldStartWithAHeaderThenTheVariablesThenTheTimedOutput),
            ("ClientRun_ShouldStartWithTheOperationClientAndLauncherThenParametersThenTheOutput", ClientRun_ShouldStartWithTheOperationClientAndLauncherThenParametersThenTheOutput),
            ("Duration_ShouldRunToTheEndOrToNowAndBeEmptyBeforeTheStart", Duration_ShouldRunToTheEndOrToNowAndBeEmptyBeforeTheStart),
            ("SemaphoreTask_WhenWaitingWithoutOutput_ShouldGiveTheHeaderOnly", SemaphoreTask_WhenWaitingWithoutOutput_ShouldGiveTheHeaderOnly),
            ("PrettyJson_WhenJson_ShouldIndentAndKeepAccents", PrettyJson_WhenJson_ShouldIndentAndKeepAccents),
            ("""TaskStatus_ShouldGiveAFrenchLabel (SemaphoreTaskStatus.Running, "En cours")""", () => TaskStatus_ShouldGiveAFrenchLabel(SemaphoreTaskStatus.Running, "En cours")),
            ("""TaskStatus_ShouldGiveAFrenchLabel (SemaphoreTaskStatus.Success, "Réussie")""", () => TaskStatus_ShouldGiveAFrenchLabel(SemaphoreTaskStatus.Success, "Réussie")),
            ("""TaskStatus_ShouldGiveAFrenchLabel (SemaphoreTaskStatus.Stopped, "Arrêtée")""", () => TaskStatus_ShouldGiveAFrenchLabel(SemaphoreTaskStatus.Stopped, "Arrêtée")),
            ("""UptimeStatus_ShouldGiveAFrenchLabel (UptimeStatus.Down, "En panne")""", () => UptimeStatus_ShouldGiveAFrenchLabel(UptimeStatus.Down, "En panne")),
            ("""UptimeStatus_ShouldGiveAFrenchLabel (UptimeStatus.Maintenance, "Maintenance")""", () => UptimeStatus_ShouldGiveAFrenchLabel(UptimeStatus.Maintenance, "Maintenance")),
            ("""UptimeStatus_ShouldGiveAFrenchLabel (UptimeStatus.Unknown, "Sans mesure")""", () => UptimeStatus_ShouldGiveAFrenchLabel(UptimeStatus.Unknown, "Sans mesure")),
            ("""PrettyJson_WhenEmptyOrNotJson_ShouldGiveTheTextAsIs (null, "")""", () => PrettyJson_WhenEmptyOrNotJson_ShouldGiveTheTextAsIs(null, "")),
            ("""PrettyJson_WhenEmptyOrNotJson_ShouldGiveTheTextAsIs ("  ", "")""", () => PrettyJson_WhenEmptyOrNotJson_ShouldGiveTheTextAsIs("  ", "")),
            ("""PrettyJson_WhenEmptyOrNotJson_ShouldGiveTheTextAsIs ("pas du JSON", "pas du JSON")""", () => PrettyJson_WhenEmptyOrNotJson_ShouldGiveTheTextAsIs("pas du JSON", "pas du JSON")),
            ("HasVars_ShouldIgnoreEmptyVariables (null, false)", () => HasVars_ShouldIgnoreEmptyVariables(null, false)),
            ("""HasVars_ShouldIgnoreEmptyVariables ("", false)""", () => HasVars_ShouldIgnoreEmptyVariables("", false)),
            ("""HasVars_ShouldIgnoreEmptyVariables (" {} ", false)""", () => HasVars_ShouldIgnoreEmptyVariables(" {} ", false)),
            ("""HasVars_ShouldIgnoreEmptyVariables ("null", false)""", () => HasVars_ShouldIgnoreEmptyVariables("null", false)),
            ("""HasVars_ShouldIgnoreEmptyVariables ("{\"query_id\":4212}", true)""", () => HasVars_ShouldIgnoreEmptyVariables("{\"query_id\":4212}", true)),
            ("""HistoryStatus_WhenSuccessIsKnown_ShouldGiveOkOrError (false, null, "Erreur")""", () => HistoryStatus_WhenSuccessIsKnown_ShouldGiveOkOrError(false, null, "Erreur")),
            ("""HistoryStatus_WhenSuccessIsKnown_ShouldGiveOkOrError (true, "OK", "OK")""", () => HistoryStatus_WhenSuccessIsKnown_ShouldGiveOkOrError(true, "OK", "OK")),
            ("HistoryStatus_WhenThePingIsPartlyLost_ShouldCopyTheWatchLikeThePage", HistoryStatus_WhenThePingIsPartlyLost_ShouldCopyTheWatchLikeThePage));

        void ClientHistory_WhenEntriesMixSources_ShouldWriteOneLinePerEntry()
        {
            ClientHistoryEntryDto[] entries =
            [
                new()
                {
                    At = _Start, Source = ClientHistorySource.Audit, Title = "Opération depuis la fiche", Detail = "Redémarrer la VM acme-app-01 (5000)",
                    User = "sam@example.com", Success = true, Upid = "UPID:metz-pve-01:1"
                },
                new()
                {
                    At = _Start, Source = ClientHistorySource.Proxmox, Title = "qmshutdown", Detail = "acme-db-01 (5001)", User = "root@pam", Success = false,
                    Status = "VM quit/powerdown failed\r\ngot timeout"
                },
                new() { At = _Start, Source = ClientHistorySource.Semaphore, Title = "Mettre à jour l'application", Detail = "tâche Semaphore n° 7", Success = null }
            ];

            var lines = ClipboardText.ClientHistory(entries).Split('\n');
            var at = DisplayFormat.DateTime(_Start);

            Assert.Multiple(() =>
            {
                Assert.That(lines, Has.Length.EqualTo(3));
                Assert.That(lines[0],
                    Is.EqualTo($"{at} · Audit · Opération depuis la fiche · Redémarrer la VM acme-app-01 (5000) · sam@example.com · OK · UPID:metz-pve-01:1"));
                Assert.That(lines[1], Is.EqualTo($"{at} · Proxmox · qmshutdown · acme-db-01 (5001) · root@pam · Erreur (VM quit/powerdown failed got timeout)"),
                    "message d'erreur sur une ligne");
                Assert.That(lines[2], Is.EqualTo($"{at} · Semaphore · Mettre à jour l'application · tâche Semaphore n° 7 · En cours"), "sans auteur ni UPID");
            });
        }

        void SemaphoreTask_ShouldStartWithAHeaderThenTheVariablesThenTheTimedOutput()
        {
            var task = new SemaphoreTaskDto
            {
                Id = 42, ProjectId = 1, TemplateId = 7, TemplateName = "Relancer le service", Status = SemaphoreTaskStatus.Error, Start = _Start,
                End = _Start.AddSeconds(75), User = "wilco", ExtraVarsJson = "{\"query_id\":99999}"
            };
            SemaphoreOutputLine[] output =
            [
                new() { Time = _Start, Output = "PLAY [Relancer le service] ***" },
                new() { Time = _Start.AddSeconds(1), Output = "fatal: [boreal-db-01]: FAILED!\r\n" }
            ];

            var text = ClipboardText.SemaphoreTask(task, output, "Metz", _Start.AddHours(1));
            var lines = text.Split('\n');

            Assert.Multiple(() =>
            {
                Assert.That(lines[0], Does.StartWith("Tâche Semaphore n° 42 · Template : Relancer le service · Projet : Metz · Statut : En échec · Début : "));
                Assert.That(lines[0], Does.Contain("Durée : 1 min").And.EndWith("Lancée par : wilco"));
                Assert.That(lines[1], Is.EqualTo("Variables : {\"query_id\":99999}"));
                Assert.That(lines[2], Is.Empty);
                Assert.That(lines[3], Does.EndWith("  PLAY [Relancer le service] ***"));
                Assert.That(lines[4], Does.EndWith("  fatal: [boreal-db-01]: FAILED!"), "sans fin de ligne en trop");
                Assert.That(lines, Has.Length.EqualTo(5));
            });
        }

        void ClientRun_ShouldStartWithTheOperationClientAndLauncherThenParametersThenTheOutput()
        {
            var run = new ClientRunDto
            {
                Id = 3, ClientCode = "acme", ClientName = "ACME Industrie", Label = "Redémarrer le service", TaskId = 42, Status = SemaphoreTaskStatus.Error,
                StartedAt = _Start, EndedAt = _Start.AddSeconds(75), User = "sam@example.com", Values = [new ClientRunValue("query_id", "Identifiant", "99999")],
                Message = "Tâche en échec"
            };
            SemaphoreOutputLine[] output = [new() { Time = _Start, Output = "fatal: [acme-db-01]: FAILED!" }];

            var lines = ClipboardText.ClientRun(run, output, _Start.AddHours(1)).Split('\n');

            Assert.Multiple(() =>
            {
                Assert.That(lines[0], Does.StartWith("« Redémarrer le service » pour ACME Industrie (acme) · Tâche Semaphore n° 42 · Statut : En échec · Début : "));
                Assert.That(lines[0], Does.Contain("Durée : 1 min").And.EndWith("Lancée par : sam@example.com"));
                Assert.That(lines[1], Is.EqualTo("Paramètres : Identifiant = 99999"));
                Assert.That(lines[2], Is.EqualTo("Tâche en échec"));
                Assert.That(lines[3], Is.Empty);
                Assert.That(lines[4], Does.EndWith("  fatal: [acme-db-01]: FAILED!"));
            });
        }

        void Duration_ShouldRunToTheEndOrToNowAndBeEmptyBeforeTheStart()
        {
            var finished = new SemaphoreTaskDto { Start = _Start, End = _Start.AddSeconds(125) };
            var running = new SemaphoreTaskDto { Start = _Start };
            var waiting = new SemaphoreTaskDto { Status = SemaphoreTaskStatus.Waiting };

            Assert.Multiple(() =>
            {
                Assert.That(ConnectorText.Duration(finished, _Start.AddHours(5)), Is.EqualTo("2 min"));
                Assert.That(ConnectorText.Duration(running, _Start.AddSeconds(42)), Is.EqualTo("42 s"));
                Assert.That(ConnectorText.Duration(waiting, _Start), Is.EqualTo("—"));
            });
        }

        void SemaphoreTask_WhenWaitingWithoutOutput_ShouldGiveTheHeaderOnly()
        {
            var task = new SemaphoreTaskDto { Id = 43, TemplateId = 5, Status = SemaphoreTaskStatus.Waiting, ExtraVarsJson = "{}" };

            var text = ClipboardText.SemaphoreTask(task, [], null, _Start);

            Assert.That(text, Is.EqualTo("Tâche Semaphore n° 43 · Template : 5 · Statut : En attente"));
        }

        void PrettyJson_WhenJson_ShouldIndentAndKeepAccents()
        {
            var pretty = ConnectorText.PrettyJson("{\"client_name\":\"\\u00c9ole \\u00c9nergie\",\"vms\":[5001]}").ReplaceLineEndings("\n");

            Assert.That(pretty, Is.EqualTo("{\n  \"client_name\": \"Éole Énergie\",\n  \"vms\": [\n    5001\n  ]\n}"));
        }

        void TaskStatus_ShouldGiveAFrenchLabel(SemaphoreTaskStatus status, string label) =>
            Assert.That(ConnectorText.TaskStatus(status), Is.EqualTo(label));

        void UptimeStatus_ShouldGiveAFrenchLabel(UptimeStatus status, string label) =>
            Assert.That(ConnectorText.UptimeStatus(status), Is.EqualTo(label));

        void PrettyJson_WhenEmptyOrNotJson_ShouldGiveTheTextAsIs(string? json, string expected) =>
            Assert.That(ConnectorText.PrettyJson(json), Is.EqualTo(expected));

        void HasVars_ShouldIgnoreEmptyVariables(string? json, bool expected) =>
            Assert.That(ConnectorText.HasVars(json), Is.EqualTo(expected));

        void HistoryStatus_WhenSuccessIsKnown_ShouldGiveOkOrError(bool success, string? status, string expected) =>
            Assert.That(ClipboardText.HistoryStatus(new ClientHistoryEntryDto { Success = success, Status = status }), Is.EqualTo(expected));

        void HistoryStatus_WhenThePingIsPartlyLost_ShouldCopyTheWatchLikeThePage() =>
            Assert.That(ClipboardText.HistoryStatus(new ClientHistoryEntryDto { Success = true, Warning = true }), Is.EqualTo("À surveiller"));
    }
}
