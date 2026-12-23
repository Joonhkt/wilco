using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class PbsPruneRulesTests
{
    private static TaskDto Task(string type, string? target, TaskState state, int minutes) => new()
    {
        Upid = $"UPID:pbs:1:1:1:{type}:{target}:root@pam:", DatacenterId = "pbs", DatacenterName = "Cobalt", Node = "localhost", Type = type,
        TargetId = target, State = state, StartedAt = DateTimeOffset.UnixEpoch.AddMinutes(minutes)
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("RunningPrune_WhenAPruneJobRunsOnTheStore_ShouldBeFoundButNotOnAnotherStore", RunningPrune_WhenAPruneJobRunsOnTheStore_ShouldBeFoundButNotOnAnotherStore),
            ("Explain_WhenAPruneFailsOnEnoent_ShouldSayAFileVanished", Explain_WhenAPruneFailsOnEnoent_ShouldSayAFileVanished),
            ("OpenReader_WhenAReadOfTheSnapshotRuns_ShouldBeFoundWithTheMinutesToWait", OpenReader_WhenAReadOfTheSnapshotRuns_ShouldBeFoundWithTheMinutesToWait),
            ("OpenReader_WhenNamespacePrefixOfOther_ShouldNotMatch", OpenReader_WhenNamespacePrefixOfOther_ShouldNotMatch));

        void OpenReader_WhenNamespacePrefixOfOther_ShouldNotMatch()
        {
            const long time = 0x6AEC6E23;
            TaskDto[] tasks = [Task("reader", "backups:ab:vm/108/6AEC6E23", TaskState.Running, 3), Task("reader", "backups:x/a:vm/109/6AEC6E23", TaskState.Running, 1)];
            Assert.Multiple(() =>
            {
                Assert.That(PbsPruneRules.OpenReader(tasks, "backups", "a", "vm", "108", time), Is.Null, "a n'est pas ab");
                Assert.That(PbsPruneRules.OpenReader(tasks, "backups", "ab", "vm", "108", time), Is.Not.Null);
                Assert.That(PbsPruneRules.OpenReader(tasks, "backups", "a", "vm", "109", time), Is.Null, "a n'est pas x/a");
                Assert.That(PbsPruneRules.OpenReader(tasks, "backups", "x/a", "vm", "109", time), Is.Not.Null);
            });
        }

        void OpenReader_WhenAReadOfTheSnapshotRuns_ShouldBeFoundWithTheMinutesToWait()
        {
            const long time = 0x6AEC6E23;
            TaskDto[] tasks = [Task("reader", "backups:pve-test:vm/108/6AEC6E23", TaskState.Running, 3), Task("reader", "backups:vm/109/6AEC6E23", TaskState.Running, 1),
                Task("reader", "backups:vm/108/6AEC6E24", TaskState.Running, 2), Task("reader", "backups:vm/110/6AEC6E23", TaskState.Ok, 0)];
            Assert.Multiple(() =>
            {
                Assert.That(PbsPruneRules.OpenReader(tasks, "backups", "pve-test", "vm", "108", time)?.TargetId, Is.EqualTo("backups:pve-test:vm/108/6AEC6E23"), "namespace");
                Assert.That(PbsPruneRules.OpenReader(tasks, "backups", "", "vm", "109", time), Is.Not.Null, "racine");
                Assert.That(PbsPruneRules.OpenReader(tasks, "backups", "", "vm", "108", time), Is.Null, "même n° dans un namespace : pas à la racine");
                Assert.That(PbsPruneRules.OpenReader(tasks, "backups", "", "vm", "110", time), Is.Null, "finie");
                Assert.That(PbsPruneRules.ReaderWaitMinutes(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddMinutes(3.5), 10), Is.EqualTo(7));
                Assert.That(PbsPruneRules.ReaderWaitMinutes(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddMinutes(30), 10), Is.EqualTo(1), "au moins 1 min");
            });
        }

        void RunningPrune_WhenAPruneJobRunsOnTheStore_ShouldBeFoundButNotOnAnotherStore()
        {
            TaskDto[] tasks = [Task("prunejob", "backups:s-1a2b", TaskState.Running, 5), Task("prune", "backups", TaskState.Running, 2),
                Task("prunejob", "archive", TaskState.Running, 1), Task("garbage_collection", "backups", TaskState.Running, 0)];
            Assert.Multiple(() =>
            {
                Assert.That(PbsPruneRules.RunningPrune(tasks, "backups")?.StartedAt, Is.EqualTo(DateTimeOffset.UnixEpoch.AddMinutes(2)), "la plus ancienne");
                Assert.That(PbsPruneRules.RunningPrune(tasks, "back"), Is.Null, "préfixe d'un autre nom");
                Assert.That(PbsPruneRules.RunningPrune([Task("prunejob", "backups", TaskState.Ok, 0)], "backups"), Is.Null, "finie");
            });
        }

        void Explain_WhenAPruneFailsOnEnoent_ShouldSayAFileVanished()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PbsPruneRules.Explain("prunejob", "ENOENT: No such file or directory"), Does.Contain("relancez"));
                Assert.That(PbsPruneRules.Explain("verificationjob", "ENOENT: No such file or directory"), Is.Null, "autre tâche : tel quel");
                Assert.That(PbsPruneRules.Explain("prune", "job errors"), Is.Null);
            });
        }
    }
}
