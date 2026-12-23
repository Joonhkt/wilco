using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"My actions": my operations only, one line each, VM names and wilco accounts, searchable by VM or number.</summary>
[TestFixture]
public sealed class MyActionsRulesTests
{
    private const string Me = "alice.martin@example.com";
    private static readonly DateTimeOffset _Now = new(2026, 10, 18, 10, 0, 0, TimeSpan.Zero);

    private static TaskDto Task(string upid, string? by, TaskState state, int minutes, string? description = null, string? jobId = null,
        string? number = null) => new()
    {
        Upid = upid, DatacenterId = "dc1", DatacenterName = "Paris", Node = "pve2", Type = "qmreboot", TargetId = "104", TargetName = "compta2",
        ProxmoxUser = "wilco@pve", RequestedBy = by, Description = description, State = state, StartedAt = _Now.AddMinutes(minutes), JobId = jobId,
        OperationNumber = number
    };

    private static JobDto Job(string id, string by, JobState state, int minutes, string number) => new()
    {
        Id = id, Tool = ToolIds.Evacuate, Title = "Migrer compta2 → pve3", DatacenterId = "dc1", DatacenterName = "Paris", RequestedBy = by,
        StartedAt = _Now.AddMinutes(minutes), State = state, OperationNumber = number,
        EndedAt = state is JobState.Running or JobState.Waiting ? null : _Now.AddMinutes(minutes + 1)
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Build_WhenSeveralOperations_ShouldKeepMineOnlyOneLineEachRunningFirst", Build_WhenSeveralOperations_ShouldKeepMineOnlyOneLineEachRunningFirst),
            ("Label_WhenATaskNounOrAToolTitle_ShouldGiveTheVerbAndKeepTheTitle", Label_WhenATaskNounOrAToolTitle_ShouldGiveTheVerbAndKeepTheTitle),
            ("Build_WhenAClientRelaunchWasLaunched_ShouldListItWithTheClientAndLeadToItsOperations", Build_WhenAClientRelaunchWasLaunched_ShouldListItWithTheClientAndLeadToItsOperations),
            ("Build_WhenABulkActionGaveTheSameNumberToSeveralVms_ShouldShowOneLineForIt", Build_WhenABulkActionGaveTheSameNumberToSeveralVms_ShouldShowOneLineForIt),
            ("Build_WhenAClientTaskIsFollowedByAJob_ShouldKeepTheClientTaskLineOnly", Build_WhenAClientTaskIsFollowedByAJob_ShouldKeepTheClientTaskLineOnly),
            ("Build_WhenATaskLabelHasNoVmName_ShouldAddTheVmName", Build_WhenATaskLabelHasNoVmName_ShouldAddTheVmName),
            ("""Build_WhenSearching_ShouldMatchVmNameOrNumber ("compta2", 1)""", () => Build_WhenSearching_ShouldMatchVmNameOrNumber("compta2", 1)),
            ("""Build_WhenSearching_ShouldMatchVmNameOrNumber ("26A-42", 1)""", () => Build_WhenSearching_ShouldMatchVmNameOrNumber("26A-42", 1)),
            ("""Build_WhenSearching_ShouldMatchVmNameOrNumber ("26a42", 1)""", () => Build_WhenSearching_ShouldMatchVmNameOrNumber("26a42", 1)),
            ("""Build_WhenSearching_ShouldMatchVmNameOrNumber ("web", 0)""", () => Build_WhenSearching_ShouldMatchVmNameOrNumber("web", 0)));

        void Build_WhenSeveralOperations_ShouldKeepMineOnlyOneLineEachRunningFirst()
        {
            TaskDto[] tasks =
            [
                Task("u1", Me, TaskState.Ok, 5, "Redémarrer — compta2", number: "26A-42"),
                Task("u2", Me, TaskState.Running, 1, jobId: "j1"),
                Task("u3", "celine@example.com", TaskState.Ok, 6, "Redémarrer — web"),
                Task("u4", null, TaskState.Ok, 7)
            ];
            JobDto[] jobs = [Job("j1", Me, JobState.Running, 0, "26A-41"), Job("j2", "celine@example.com", JobState.Running, 0, "26A-40")];

            var rows = MyActionsRules.Build(tasks, jobs, Me, null);

            Assert.Multiple(() =>
            {
                Assert.That(rows.Select(r => r.Number), Is.EqualTo(new[] { "26A-41", "26A-42" }), "le job en cours d'abord, ses tâches sur sa ligne");
                Assert.That(rows[0].State, Is.EqualTo(MyActionState.Running));
                Assert.That(rows[0].Who, Is.EqualTo("Alice Martin"), "compte de l'application, pas wilco@pve");
                Assert.That(rows[1].Title, Does.Contain("compta2"));
                Assert.That(rows[1].State, Is.EqualTo(MyActionState.Ok));
            });
        }

        // A verb in the infinitive; the title of the Operations tab kept (separator included).
        void Label_WhenATaskNounOrAToolTitle_ShouldGiveTheVerbAndKeepTheTitle()
        {
            (string title, string expected)[] table =
            [
                ("Supprimer passe8", "Supprimer passe8"),
                ("Éteindre · passe8", "Éteindre · passe8"),
                ("Éteindre : 2 VM", "Éteindre : 2 VM"),
                ("Clone · passe9", "Cloner · passe9"),
                ("Migration : passe8", "Migrer : passe8"),
                ("Déplacer les disques vers ceph-test3", "Déplacer les disques vers ceph-test3"),
                ("pve-node-02 : Redémarrer osd.5", "pve-node-02 : Redémarrer osd.5"),
                ("Garbage collection", "Garbage collection"),
            ];
            var fautes = new List<string>();
            foreach (var (title, expected) in table)
                try { Label_WhenATaskNounOrAToolTitle_ShouldGiveTheVerbAndKeepTheTitleCas(title, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({title}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Build_WhenAClientRelaunchWasLaunched_ShouldListItWithTheClientAndLeadToItsOperations()
        {
            ClientRunDto[] runs =
            [
                new() { Id = 7, ClientCode = "citadel", ClientName = "Citadelle Assurances", Label = "Relance des services de l'application", User = "Alice Martin",
                    Status = SemaphoreTaskStatus.Running, StartedAt = _Now.AddMinutes(-2), OperationNumber = "26A-143" }
            ];

            var rows = MyActionsRules.Build([], [], Me, null, runs);
            var found = MyActionsRules.Build([], [], Me, "26A-143", runs);

            Assert.Multiple(() =>
            {
                Assert.That(rows, Has.Count.EqualTo(1));
                Assert.That(rows[0].Title, Is.EqualTo("Relance des services de l'application · Citadelle Assurances"));
                Assert.That(rows[0].State, Is.EqualTo(MyActionState.Running));
                Assert.That(rows[0].Href, Is.EqualTo(AppLinks.Client("citadel", "operations")));
                Assert.That(found, Has.Count.EqualTo(1), "cherchable par son n°");
            });
        }

        void Build_WhenABulkActionGaveTheSameNumberToSeveralVms_ShouldShowOneLineForIt()
        {
            TaskDto[] tasks =
            [
                Task("u1", Me, TaskState.Ok, 0, "Redémarrer — compta2", number: "26A-50"),
                Task("u2", Me, TaskState.Ok, 9, "Redémarrer — compta3", number: "26A-50") with { TargetId = "105", TargetName = "compta3" },
                Task("u3", Me, TaskState.Error, 20, "Redémarrer — compta4", number: "26A-50") with { TargetId = "106", TargetName = "compta4" },
                Task("u4", Me, TaskState.Ok, 30, "Redémarrer — compta2", number: "26A-51")
            ];

            var rows = MyActionsRules.Build(tasks, [], Me, null);

            Assert.Multiple(() =>
            {
                Assert.That(rows.Select(r => r.Number), Is.EqualTo(new[] { "26A-51", "26A-50" }), "une ligne par n°, même des départs espacés");
                Assert.That(rows[1].Title, Does.Contain("3 VM"));
                Assert.That(rows[1].State, Is.EqualTo(MyActionState.Failed), "une VM en échec : la ligne l'est");
            });
        }

        void Build_WhenAClientTaskIsFollowedByAJob_ShouldKeepTheClientTaskLineOnly()
        {
            ClientRunDto[] runs =
            [
                new() { Id = 8, ClientCode = "citadel", ClientName = "Citadelle Assurances", Label = "Relance des services", User = "Alice Martin",
                    Status = SemaphoreTaskStatus.Running, StartedAt = _Now, OperationNumber = "26A-150" }
            ];
            JobDto[] jobs = [Job("j9", Me, JobState.Running, 0, "26A-151") with { Tool = ToolIds.ClientRun, Title = "Relance des services · Citadelle Assurances" }];

            var rows = MyActionsRules.Build([], jobs, Me, null, runs);
            var withoutRuns = MyActionsRules.Build([], jobs, Me, null);

            Assert.Multiple(() =>
            {
                Assert.That(rows.Select(r => r.Key), Is.EqualTo(new[] { "client-run:8" }), "une ligne, pas deux");
                Assert.That(withoutRuns.Select(r => r.Key), Is.EqualTo(new[] { "j9" }), "tâches du client non lues : le job reste");
            });
        }

        void Build_WhenATaskLabelHasNoVmName_ShouldAddTheVmName()
        {
            var rows = MyActionsRules.Build([Task("u1", Me, TaskState.Error, 0)], [], Me, null);

            Assert.Multiple(() =>
            {
                Assert.That(rows.Single().Title, Does.EndWith("· compta2"), "plus « 104 » ni « qemu-104 »");
                Assert.That(rows.Single().State, Is.EqualTo(MyActionState.Failed));
            });

            var named = MyActionsRules.Build([Task("u2", Me, TaskState.Ok, 0, "Forcer l'arrêt t7-infra-vm2") with { TargetName = null, TargetId = "112" }], [], Me, null);
            Assert.That(named.Single().Title, Does.Not.Contain("112"), "le libellé nomme déjà la VM : pas de « · 112 » en plus");
        }

        void Build_WhenSearching_ShouldMatchVmNameOrNumber(string search, int expected) =>
            Assert.That(MyActionsRules.Build([Task("u1", Me, TaskState.Ok, 0, "Redémarrer — compta2", number: "26A-42")], [], Me, search), Has.Count.EqualTo(expected));
    }

    private static void Label_WhenATaskNounOrAToolTitle_ShouldGiveTheVerbAndKeepTheTitleCas(string title, string expected) =>
        Assert.That(MyActionsRules.Label(title), Is.EqualTo(expected));
}
