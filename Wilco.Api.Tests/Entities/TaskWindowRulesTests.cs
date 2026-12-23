using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Record of the "Task" window: object, function, datacenter and result, with or without operation number.</summary>
[TestFixture]
public sealed class TaskWindowRulesTests
{
    private static readonly DateTimeOffset _Start = new(2026, 10, 23, 13, 0, 0, TimeSpan.Zero);

    private static TaskDto Task(string? number, string type = "qmreboot", TaskState state = TaskState.Ok) => new()
    {
        Upid = $"UPID:pve-node-02:00000A21:0000F1E6:6ADB6A02:{type}:101:wilco@pve!wilco:", DatacenterId = "dc", DatacenterName = "Paris DC1",
        Node = "pve-node-02", Type = type, TargetId = "101", TargetName = "dev-web-01", OperationNumber = number, StartedAt = _Start,
        EndedAt = _Start.AddSeconds(41), State = state
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Fiche_WhenTheTaskWasStartedInProxmox_ShouldUseTheTaskItself", Fiche_WhenTheTaskWasStartedInProxmox_ShouldUseTheTaskItself),
            ("Result_WhenTheStateChanges_ShouldSayItWithItsDuration", Result_WhenTheStateChanges_ShouldSayItWithItsDuration),
            ("Fiche_WhenTheTaskHasANumber_ShouldReadObjectFunctionAndDatacenterInIt", Fiche_WhenTheTaskHasANumber_ShouldReadObjectFunctionAndDatacenterInIt));

        void Fiche_WhenTheTaskWasStartedInProxmox_ShouldUseTheTaskItself()
        {
            var task = Task(null, "vzdump") with { TargetId = null, TargetName = null };
            Assert.Multiple(() =>
            {
                Assert.That(TaskWindowRules.Object(task), Is.EqualTo("pve-node-02"));
                Assert.That(TaskWindowRules.Function(task), Is.EqualTo("Sauvegarde (vzdump)"));
                Assert.That(TaskWindowRules.Datacenter(task), Is.EqualTo("Paris DC1"));
                Assert.That(TaskWindowRules.Function(task with { Type = "inconnu" }), Is.EqualTo("inconnu"));
                Assert.That(TaskWindowRules.HasLog(task with { Upid = "" }), Is.False, "agent invité : pas de journal Proxmox");
            });
        }

        void Result_WhenTheStateChanges_ShouldSayItWithItsDuration()
        {
            var now = _Start.AddSeconds(90);
            Assert.Multiple(() =>
            {
                Assert.That(TaskWindowRules.Result(Task("11131.26A-12"), TaskState.Ok, null, now), Is.EqualTo("Réussie en 41 s"));
                Assert.That(TaskWindowRules.Result(Task("11131.26A-12", state: TaskState.Error), TaskState.Error, null, now), Is.EqualTo("Échec après 41 s"));
                Assert.That(TaskWindowRules.Result(Task("11131.26A-12", state: TaskState.Warning), TaskState.Warning, null, now), Is.EqualTo("Avertissements en 41 s"));
                Assert.That(TaskWindowRules.Result(Task("11131.26A-12", state: TaskState.Running), TaskState.Running, 0.494, now), Is.EqualTo("en cours · 49 %"));
                Assert.That(TaskWindowRules.Result(Task("11131.26A-12", state: TaskState.Running), TaskState.Running, null, now), Is.EqualTo("en cours"));
            });
        }

        void Fiche_WhenTheTaskHasANumber_ShouldReadObjectFunctionAndDatacenterInIt()
        {
            var task = Task("11131.26A-12");
            Assert.Multiple(() =>
            {
                Assert.That(TaskWindowRules.Object(task), Is.EqualTo("11 · VM dev-web-01 (101)"));
                Assert.That(TaskWindowRules.Function(task), Is.EqualTo("13 · redémarrer"));
                Assert.That(TaskWindowRules.Datacenter(task), Is.EqualTo("1 · Paris DC1"));
                Assert.That(TaskWindowRules.HasLog(task), Is.True);
            });
        }
    }
}
