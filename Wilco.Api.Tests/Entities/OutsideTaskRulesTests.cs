using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Tasks started outside wilco pushed live: appearance and end once each, never those of the follow-up.</summary>
[TestFixture]
public sealed class OutsideTaskRulesTests
{
    private static TaskDto Task(string upid, TaskState state = TaskState.Running) =>
        new() { Upid = upid, DatacenterId = "labo", DatacenterName = "Labo", Node = "pve-demo1", Type = "vzdump", State = state };

    private static Dictionary<string, TaskDto> Shown(params TaskDto[] tasks) => tasks.ToDictionary(t => t.Upid, StringComparer.Ordinal);

    [Test]
    public void Next_WhenOutsideTasksAreListed_ShouldPushStartAndEndOnce()
    {
        static bool None(string _) => false;
        Scenarios.Run(
            ("nouvelle tâche en cours : poussée et retenue", () =>
            {
                var step = OutsideTaskRules.Next(Shown(), [Task("A")], None);
                Assert.That(step.Push.Select(t => t.Upid), Is.EqualTo(new[] { "A" }));
                Assert.That(step.Running.Keys, Is.EqualTo(new[] { "A" }));
            }),
            ("déjà poussée, toujours en cours : rien à pousser", () =>
            {
                var step = OutsideTaskRules.Next(Shown(Task("A")), [Task("A")], None);
                Assert.That(step.Push, Is.Empty);
                Assert.That(step.Running.Keys, Is.EqualTo(new[] { "A" }));
            }),
            ("déjà poussée, finie : sa fin poussée, oubliée", () =>
            {
                var step = OutsideTaskRules.Next(Shown(Task("A")), [Task("A", TaskState.Ok)], None);
                Assert.That(step.Push.Single().State, Is.EqualTo(TaskState.Ok));
                Assert.That(step.Running, Is.Empty);
            }),
            ("finie dès la première lecture : pas poussée (la page Tâches la relit)", () =>
                Assert.That(OutsideTaskRules.Next(Shown(), [Task("A", TaskState.Error)], None).Push, Is.Empty)),
            ("apparue et finie entre deux lectures (démarrage dans Proxmox) : poussée une fois, finie", () =>
            {
                var first = OutsideTaskRules.Next(Shown(), [Task("old", TaskState.Ok)], None);
                var second = OutsideTaskRules.Next(first.Running, [Task("short", TaskState.Ok), Task("old", TaskState.Ok)], None, first.Listed);
                Assert.That(first.Push, Is.Empty, "première lecture : l'historique ne part pas");
                Assert.That(second.Push.Select(t => (t.Upid, t.State)), Is.EqualTo(new[] { ("short", TaskState.Ok) }));
                Assert.That(OutsideTaskRules.Next(second.Running, [Task("short", TaskState.Ok)], None, second.Listed).Push, Is.Empty, "une seule fois");
                Assert.That(OperationsPanel.IsOutside(Task("console", TaskState.Ok) with { ByApplication = true }), Is.False, "jeton de l'application");
            }),
            ("suivie par l'application : laissée à son suivi, même déjà poussée", () =>
            {
                var step = OutsideTaskRules.Next(Shown(Task("A")), [Task("A", TaskState.Ok), Task("B")], u => u is "A" or "B");
                Assert.That(step.Push, Is.Empty);
                Assert.That(step.Running, Is.Empty);
                Assert.That(step.Missing, Is.Empty);
            }),
            ("poussée puis sortie de la liste : à relire à part", () =>
            {
                var step = OutsideTaskRules.Next(Shown(Task("A")), [Task("B", TaskState.Ok)], None);
                Assert.That(step.Missing.Select(t => t.Upid), Is.EqualTo(new[] { "A" }));
                Assert.That(step.Push, Is.Empty);
            }),
            ("UPID en double dans la liste : une seule apparition", () =>
                Assert.That(OutsideTaskRules.Next(Shown(), [Task("A"), Task("A")], None).Push, Has.Count.EqualTo(1))),
            ("rien de changé 10 tours : relu au calme, un changement repasse au normal", () =>
            {
                TimeSpan normal = TimeSpan.FromSeconds(3), calm = TimeSpan.FromSeconds(30);
                var idle = 0;
                for (var round = 0; round < 10; round++)
                    idle = OutsideTaskRules.Idle(idle, changed: false);
                Assert.That(OutsideTaskRules.Delay(9, 10, normal, calm), Is.EqualTo(normal));
                Assert.That(OutsideTaskRules.Delay(idle, 10, normal, calm), Is.EqualTo(calm));
                Assert.That(OutsideTaskRules.Delay(OutsideTaskRules.Idle(idle, changed: true), 10, normal, calm), Is.EqualTo(normal));
                Assert.That(OutsideTaskRules.Delay(idle, 10, normal, TimeSpan.FromSeconds(1)), Is.EqualTo(normal), "jamais plus court que le normal");
            }),
            ("statut illisible : gardée en cours 4 tours, terminée « issue inconnue » au 5e", () =>
            {
                var now = DateTimeOffset.UnixEpoch;
                Assert.That(OutsideTaskRules.EndUnknown(Task("A"), 4, 5, now, "inconnue"), Is.Null);
                var lost = OutsideTaskRules.EndUnknown(Task("A"), 5, 5, now, "inconnue");
                Assert.That(lost is { IsFinished: true, ExitStatus: "inconnue" } && lost.EndedAt == now, Is.True);
            }));
    }
}
