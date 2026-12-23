using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Task archive: collection from a node (full history, resume after an outage, catch-up, long task), add without duplicates,
///     slices merged (live and archive) without duplicate or gap.
/// </summary>
[TestFixture]
public sealed class TaskArchiveRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 22, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("Page_WhenTasksStartInTheSameSecondAcrossTheLimit_ShouldContinueWithoutGapNorDuplicate", () => { Page_WhenTasksStartInTheSameSecondAcrossTheLimit_ShouldContinueWithoutGapNorDuplicate(); return Task.CompletedTask; }),
            ("CollectAsync_WhenCutDuringTheBackfill_ShouldResumeWhereItStoppedWithoutGap", CollectAsync_WhenCutDuringTheBackfill_ShouldResumeWhereItStoppedWithoutGap),
            ("CollectAsync_WhenNewTasksArriveBetweenPasses_ShouldReadThemFromTheCursorOnly", CollectAsync_WhenNewTasksArriveBetweenPasses_ShouldReadThemFromTheCursorOnly),
            ("CollectAsync_WhenFirstPass_ShouldGoBackToTheOldestTaskAndKeepEachOnce", CollectAsync_WhenFirstPass_ShouldGoBackToTheOldestTaskAndKeepEachOnce),
            ("CollectAsync_WhenALongTaskRunsWhileNewerOnesFinish_ShouldStillKeepItOnceFinished", CollectAsync_WhenALongTaskRunsWhileNewerOnesFinish_ShouldStillKeepItOnceFinished),
            ("Page_WhenLiveAndArchiveOverlap_ShouldMergeWithoutDuplicateRunningFirstAndKeepTheNameOfTheTime", () => { Page_WhenLiveAndArchiveOverlap_ShouldMergeWithoutDuplicateRunningFirstAndKeepTheNameOfTheTime(); return Task.CompletedTask; }),
            ("CollectAsync_WhenATaskFinishedButIsNotYetInTheIndex_ShouldKeepItFromTheActiveList", CollectAsync_WhenATaskFinishedButIsNotYetInTheIndex_ShouldKeepItFromTheActiveList),
            ("Fresh_WhenDuplicatesKnownAndRunningTasks_ShouldKeepEachNewFinishedTaskOnce", () => { Fresh_WhenDuplicatesKnownAndRunningTasks_ShouldKeepEachNewFinishedTaskOnce(); return Task.CompletedTask; }),
            ("Page_WhenACursorIsGiven_ShouldLeaveOutRunningTasksAndNewerOnes", () => { Page_WhenACursorIsGiven_ShouldLeaveOutRunningTasksAndNewerOnes(); return Task.CompletedTask; }),
            ("Combine_WhenTheFirstPageIsReadAgain_ShouldKeepTheOlderPagesOnce", () => { Combine_WhenTheFirstPageIsReadAgain_ShouldKeepTheOlderPagesOnce(); return Task.CompletedTask; }),
            ("PurgeBefore_WhenDaysAreSet_ShouldPurgeOnlyWithALimit (0, false)", () => { PurgeBefore_WhenDaysAreSet_ShouldPurgeOnlyWithALimit(0, false); return Task.CompletedTask; }),
            ("PurgeBefore_WhenDaysAreSet_ShouldPurgeOnlyWithALimit (30, true)", () => { PurgeBefore_WhenDaysAreSet_ShouldPurgeOnlyWithALimit(30, true); return Task.CompletedTask; }));

        void Page_WhenTasksStartInTheSameSecondAcrossTheLimit_ShouldContinueWithoutGapNorDuplicate()
        {
            // Fifteen tasks started in the same second (grouped action), then others: slices of 4.
            var all = Enumerable.Range(0, 15).Select(i => Finished($"bulk{i:D2}", -10))
                .Concat(Enumerable.Range(0, 6).Select(i => Finished($"t{i}", -20 - i))).ToList();
            var seen = new List<string>();
            TaskCursor? cursor = null;
            var pages = 0;

            do
            {
                var archived = all.Where(t => TaskArchiveRules.IsOlder(t, cursor)).OrderByDescending(t => t.StartedAt)
                    .ThenByDescending(t => t.Upid, StringComparer.Ordinal).Take(5);
                var page = TaskArchiveRules.Page([], archived, cursor, 4);
                seen.AddRange(page.Tasks.Select(t => t.Upid));
                cursor = page.Older;
                pages++;
            } while (cursor is not null && pages < 20);

            Assert.Multiple(() =>
            {
                Assert.That(seen, Is.Unique);
                Assert.That(seen, Is.EquivalentTo(all.Select(t => t.Upid)));
                Assert.That(pages, Is.EqualTo(6));
            });
        }

        async Task CollectAsync_WhenCutDuringTheBackfill_ShouldResumeWhereItStoppedWithoutGap()
        {
            var node = new FakeNode(Enumerable.Range(0, 1000).Select(i => Finished($"t{i:D4}", -i * 60))) { FailOnRead = 4 };
            var archive = new Archive();
            var saved = TaskArchiveCursor.Empty;

            await Assert.ThrowsAsync<HttpRequestException>(async () => await CollectAsync(node, archive, saved, c => saved = c));
            var keptBeforeCut = archive.Upids.Count;
            node.FailOnRead = null;
            node.Requests.Clear();
            var cursor = await CollectAsync(node, archive, saved);

            Assert.Multiple(() =>
            {
                Assert.That(keptBeforeCut, Is.EqualTo(300), "trois tranches gardées avant la coupure");
                Assert.That(saved.BackfillDone, Is.False);
                Assert.That(node.Requests.First(r => r.Since is null).Until, Is.EqualTo(_Now.AddMinutes(-299 * 60).ToUnixTimeSeconds()),
                    "la remontée reprend à la plus ancienne déjà gardée, pas au début");
                Assert.That(archive.Upids, Has.Count.EqualTo(1000));
                Assert.That(cursor.BackfillDone, Is.True);
            });
        }

        async Task CollectAsync_WhenNewTasksArriveBetweenPasses_ShouldReadThemFromTheCursorOnly()
        {
            var node = new FakeNode(Enumerable.Range(0, 50).Select(i => Finished($"old{i}", -i - 10)));
            var archive = new Archive();
            var cursor = await CollectAsync(node, archive, TaskArchiveCursor.Empty);
            node.Add(Finished("new1", -5), Finished("new2", -2));
            node.Requests.Clear();

            cursor = await CollectAsync(node, archive, cursor);

            Assert.Multiple(() =>
            {
                Assert.That(archive.Upids, Has.Count.EqualTo(52));
                Assert.That(archive.Duplicates, Is.LessThanOrEqualTo(1), "la seule relue : celle du repère (borne comprise)");
                Assert.That(node.Requests.Single().Since, Is.EqualTo(_Now.AddMinutes(-10).ToUnixTimeSeconds()));
                Assert.That(cursor.Since, Is.EqualTo(_Now.AddMinutes(-2).ToUnixTimeSeconds()));
            });
        }

        async Task CollectAsync_WhenFirstPass_ShouldGoBackToTheOldestTaskAndKeepEachOnce()
        {
            var node = new FakeNode(Enumerable.Range(0, 1234).Select(i => Finished($"t{i:D4}", -i * 60)));
            var archive = new Archive();

            var cursor = await CollectAsync(node, archive, TaskArchiveCursor.Empty);

            Assert.Multiple(() =>
            {
                Assert.That(archive.Upids, Has.Count.EqualTo(1234));
                Assert.That(archive.Duplicates, Is.Zero, "chaque tâche gardée une fois");
                Assert.That(cursor.BackfillDone, Is.True);
                Assert.That(cursor.Oldest, Is.EqualTo(_Now.AddMinutes(-1233 * 60).ToUnixTimeSeconds()));
                Assert.That(cursor.Since, Is.EqualTo(_Now.ToUnixTimeSeconds()), "les prochaines depuis la plus récente");
            });
        }

        async Task CollectAsync_WhenALongTaskRunsWhileNewerOnesFinish_ShouldStillKeepItOnceFinished()
        {
            var backup = Running("backup", -30);
            var node = new FakeNode([backup, Finished("quick", -10)]);
            var archive = new Archive();
            var cursor = await CollectAsync(node, archive, TaskArchiveCursor.Empty);
            node.Finish("backup");

            await CollectAsync(node, archive, cursor);

            Assert.Multiple(() =>
            {
                Assert.That(cursor.Since, Is.EqualTo(_Now.AddMinutes(-30).ToUnixTimeSeconds()), "le repère reste au départ de la tâche en cours");
                Assert.That(archive.Upids, Is.EquivalentTo(new[] { "backup", "quick" }));
            });
        }

        void Page_WhenLiveAndArchiveOverlap_ShouldMergeWithoutDuplicateRunningFirstAndKeepTheNameOfTheTime()
        {
            TaskDto[] live = [Running("run", -1), Finished("both", -5), Finished("live-only", -3)];
            TaskDto[] archived = [Finished("both", -5) with { TargetName = "ancien-nom" }, Finished("archived-only", -50)];

            var page = TaskArchiveRules.Page(live, archived, null, 10);

            Assert.Multiple(() =>
            {
                Assert.That(page.Tasks.Select(t => t.Upid), Is.EqualTo(new[] { "run", "live-only", "both", "archived-only" }));
                Assert.That(page.Tasks.Single(t => t.Upid == "both").TargetName, Is.EqualTo("ancien-nom"));
                Assert.That(page.Older, Is.Null, "rien de plus ancien");
            });
        }

        async Task CollectAsync_WhenATaskFinishedButIsNotYetInTheIndex_ShouldKeepItFromTheActiveList()
        {
            var node = new FakeNode([]) { Active = [Finished("unsaved", -1)] };
            var archive = new Archive();

            await CollectAsync(node, archive, TaskArchiveCursor.Empty);

            Assert.That(archive.Upids, Is.EquivalentTo(new[] { "unsaved" }));
        }

        void Fresh_WhenDuplicatesKnownAndRunningTasks_ShouldKeepEachNewFinishedTaskOnce()
        {
            TaskDto[] read = [Finished("a", -1), Finished("a", -1), Finished("b", -2), Running("c", -3)];

            var fresh = TaskArchiveRules.Fresh(read, new HashSet<string>(StringComparer.Ordinal) { "b" });

            Assert.That(fresh.Select(t => t.Upid), Is.EqualTo(new[] { "a" }));
        }

        void Page_WhenACursorIsGiven_ShouldLeaveOutRunningTasksAndNewerOnes()
        {
            TaskDto[] live = [Running("run", -1), Finished("new", -2), Finished("old", -20)];

            var page = TaskArchiveRules.Page(live, [], TaskArchiveRules.CursorAfter(Finished("new", -2)), 10);

            Assert.That(page.Tasks.Select(t => t.Upid), Is.EqualTo(new[] { "old" }));
        }

        void Combine_WhenTheFirstPageIsReadAgain_ShouldKeepTheOlderPagesOnce()
        {
            var combined = TaskArchiveRules.Combine([Finished("new", -1), Finished("a", -5)], [Finished("a", -5), Finished("old", -50)]);

            Assert.That(combined.Select(t => t.Upid), Is.EqualTo(new[] { "new", "a", "old" }));
        }

        void PurgeBefore_WhenDaysAreSet_ShouldPurgeOnlyWithALimit(long days, bool purged)
        {
            var before = TaskArchiveRules.PurgeBefore(days, _Now);

            Assert.That(before, purged ? Is.EqualTo(_Now.AddDays(-days)) : Is.Null);
        }
    }

    private static Task<TaskArchiveCursor> CollectAsync(FakeNode node, Archive archive, TaskArchiveCursor cursor, Action<TaskArchiveCursor>? saved = null) =>
        TaskArchiveRules.CollectAsync(cursor, 100, _Now.ToUnixTimeSeconds(), _ => Task.FromResult(node.ReadActive()),
            (request, _) => Task.FromResult(node.Read(request)), (tasks, _) =>
            {
                archive.Add(tasks);
                return Task.CompletedTask;
            }, (c, _) =>
            {
                saved?.Invoke(c);
                return Task.CompletedTask;
            }, CancellationToken.None);

    [Test]
    public void WithTracked_WhenProxmoxDoesNotListAFollowedTask_ShouldKeepItOnceForTheDatacentersRead()
    {
        var live = new[] { Finished("UPID:a", -5), Running("UPID:b", -1) };
        var tracked = new[]
        {
            Running("UPID:b", -1) with { RequestedBy = "alice" }, Running("UPID:sauvegarde", 0),
            Running("UPID:ailleurs", 0) with { DatacenterId = "dc2" }
        };

        var tasks = TaskArchiveRules.WithTracked(live, tracked, ["dc1"]);

        Assert.Multiple(() =>
        {
            Assert.That(tasks.Select(t => t.Upid), Is.EqualTo(new[] { "UPID:a", "UPID:b", "UPID:sauvegarde" }), "la tâche suivie absente de Proxmox est gardée");
            Assert.That(tasks.Single(t => t.Upid == "UPID:b").RequestedBy, Is.Null, "déjà lue : la ligne de Proxmox reste (fusionnée plus loin)");
            Assert.That(TaskArchiveRules.Page(tasks, [], null, 10).Tasks.Select(t => t.Upid).Take(2), Is.EquivalentTo(new[] { "UPID:sauvegarde", "UPID:b" }));
        });
    }

    private static TaskDto Finished(string upid, int minutes) => new()
    {
        Upid = upid, DatacenterId = "dc1", DatacenterName = "Labo", Node = "pve1", Type = "qmstart", StartedAt = _Now.AddMinutes(minutes),
        EndedAt = _Now.AddMinutes(minutes).AddSeconds(5), State = TaskState.Ok, ExitStatus = "OK"
    };

    private static TaskDto Running(string upid, int minutes) => Finished(upid, minutes) with { State = TaskState.Running, EndedAt = null, ExitStatus = null };

    /// <summary>Simulated node: GET /nodes/{node}/tasks like pve-manager (finished, since/until inclusive, start/limit), source=active separate.</summary>
    private sealed class FakeNode(IEnumerable<TaskDto> tasks)
    {
        private readonly List<TaskDto> _Tasks = [.. tasks];
        private int _Reads;

        public List<TaskArchiveRequest> Requests { get; } = [];
        public int? FailOnRead { get; set; }
        public IReadOnlyList<TaskDto> Active { get; init; } = [];

        public void Add(params TaskDto[] more) => _Tasks.AddRange(more);

        public void Finish(string upid)
        {
            var index = _Tasks.FindIndex(t => t.Upid == upid);
            _Tasks[index] = _Tasks[index] with { State = TaskState.Ok, EndedAt = _Now, ExitStatus = "OK" };
        }

        public IReadOnlyList<TaskDto> ReadActive() => [.. Active, .. _Tasks.Where(t => !t.IsFinished)];

        public IReadOnlyList<TaskDto> Read(TaskArchiveRequest request)
        {
            if (++_Reads == FailOnRead)
                throw new HttpRequestException("coupure");
            Requests.Add(request);
            return
            [
                .. _Tasks.Where(t => t.IsFinished)
                    .Where(t => request.Since is not { } since || t.StartedAt.ToUnixTimeSeconds() >= since)
                    .Where(t => request.Until is not { } until || t.StartedAt.ToUnixTimeSeconds() <= until)
                    .OrderByDescending(t => t.StartedAt).Skip(request.Start).Take(request.Limit)
            ];
        }
    }

    /// <summary>Simulated archive: add without duplicates (like the database), offered duplicates counted.</summary>
    private sealed class Archive
    {
        public HashSet<string> Upids { get; } = new(StringComparer.Ordinal);
        public int Duplicates { get; private set; }

        public void Add(IReadOnlyList<TaskDto> tasks)
        {
            Duplicates += tasks.Count(t => t.IsFinished && Upids.Contains(t.Upid));
            foreach (var task in TaskArchiveRules.Fresh(tasks, Upids))
                Upids.Add(task.Upid);
        }
    }
}
