using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Resume of a job: merge of the log from before the resume (database) and the one from after (memory).</summary>
[TestFixture]
public sealed class JobJournalMergeTests
{
    private static readonly DateTimeOffset _T0 = new(2026, 10, 31, 8, 0, 0, TimeSpan.Zero);

    private static JobJournalEvent Event(int minute, string text, int step = 0) => new(step, _T0.AddMinutes(minute), JobJournalKind.Message, text);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Output_WhenResumedWithoutNewOutput_ShouldKeepTheStoredLines", Output_WhenResumedWithoutNewOutput_ShouldKeepTheStoredLines),
            ("Output_WhenFirstWriteAfterResume_ShouldKeepTheOldLinesBeforeTheNewOnes", Output_WhenFirstWriteAfterResume_ShouldKeepTheOldLinesBeforeTheNewOnes),
            ("Output_WhenMemoryAlreadyHoldsTheStoredLines_ShouldNotCountThemTwice", Output_WhenMemoryAlreadyHoldsTheStoredLines_ShouldNotCountThemTwice),
            ("Output_WhenMemoryRepeatsOnlyTheEndOfTheStoredLines_ShouldDropThatOverlap", Output_WhenMemoryRepeatsOnlyTheEndOfTheStoredLines_ShouldDropThatOverlap),
            ("Output_WhenMoreThanTheMaximum_ShouldKeepTheLastLines", Output_WhenMoreThanTheMaximum_ShouldKeepTheLastLines),
            ("Output_WhenNothingStored_ShouldReturnTheMemory", Output_WhenNothingStored_ShouldReturnTheMemory),
            ("Events_WhenResumed_ShouldPutTheOldEventsBeforeTheNewOnes", Events_WhenResumed_ShouldPutTheOldEventsBeforeTheNewOnes),
            ("Events_WhenTheSameEventIsInBothSides_ShouldKeepItOnce", Events_WhenTheSameEventIsInBothSides_ShouldKeepItOnce),
            ("Events_WhenMemoryIsOlderThanTheStore_ShouldOrderByTime", Events_WhenMemoryIsOlderThanTheStore_ShouldOrderByTime),
            ("Events_WhenSameTextAtAnotherTime_ShouldKeepBoth", Events_WhenSameTextAtAnotherTime_ShouldKeepBoth),
            ("Events_WhenMoreThanTheMaximum_ShouldKeepTheLastOnes", Events_WhenMoreThanTheMaximum_ShouldKeepTheLastOnes));

        void Output_WhenResumedWithoutNewOutput_ShouldKeepTheStoredLines() =>
            Assert.That(JobJournalMerge.Output(["a", "b"], [], 100), Is.EqualTo(new[] { "a", "b" }));

        void Output_WhenFirstWriteAfterResume_ShouldKeepTheOldLinesBeforeTheNewOnes() =>
            Assert.That(JobJournalMerge.Output(["avant 1", "avant 2"], ["après 1"], 100), Is.EqualTo(new[] { "avant 1", "avant 2", "après 1" }));

        void Output_WhenMemoryAlreadyHoldsTheStoredLines_ShouldNotCountThemTwice() =>
            Assert.That(JobJournalMerge.Output(["a", "b"], ["a", "b", "c"], 100), Is.EqualTo(new[] { "a", "b", "c" }));

        void Output_WhenMemoryRepeatsOnlyTheEndOfTheStoredLines_ShouldDropThatOverlap() =>
            Assert.That(JobJournalMerge.Output(["a", "b", "c"], ["c", "d"], 100), Is.EqualTo(new[] { "a", "b", "c", "d" }));

        void Output_WhenMoreThanTheMaximum_ShouldKeepTheLastLines() =>
            Assert.That(JobJournalMerge.Output(["a", "b"], ["c", "d"], 3), Is.EqualTo(new[] { "b", "c", "d" }));

        void Output_WhenNothingStored_ShouldReturnTheMemory() =>
            Assert.That(JobJournalMerge.Output([], ["x"], 10), Is.EqualTo(new[] { "x" }));

        void Events_WhenResumed_ShouldPutTheOldEventsBeforeTheNewOnes() =>
            Assert.That(JobJournalMerge.Events([Event(0, "avant")], [Event(5, "après")], 300).Select(e => e.Text), Is.EqualTo(new[] { "avant", "après" }));

        void Events_WhenTheSameEventIsInBothSides_ShouldKeepItOnce() =>
            Assert.That(JobJournalMerge.Events([Event(0, "a"), Event(1, "b")], [Event(1, "b"), Event(2, "c")], 300).Select(e => e.Text), Is.EqualTo(new[] { "a", "b", "c" }));

        void Events_WhenMemoryIsOlderThanTheStore_ShouldOrderByTime() =>
            Assert.That(JobJournalMerge.Events([Event(3, "base")], [Event(1, "mémoire")], 300).Select(e => e.Text), Is.EqualTo(new[] { "mémoire", "base" }));

        void Events_WhenSameTextAtAnotherTime_ShouldKeepBoth() =>
            Assert.That(JobJournalMerge.Events([Event(0, "relance")], [Event(9, "relance")], 300), Has.Count.EqualTo(2));

        void Events_WhenMoreThanTheMaximum_ShouldKeepTheLastOnes() =>
            Assert.That(JobJournalMerge.Events([Event(0, "a"), Event(1, "b")], [Event(2, "c")], 2).Select(e => e.Text), Is.EqualTo(new[] { "b", "c" }));
    }
}
