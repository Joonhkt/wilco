using Entities.Models;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Data;

[TestFixture]
public sealed class JobRowsTests
{
    private static readonly DateTimeOffset _Start = new(2026, 10, 3, 12, 0, 0, TimeSpan.FromHours(2));

    private static JobDto Job() => new()
    {
        Id = "0123456789abcdef0123456789abcdef",
        Tool = ToolIds.Evacuate,
        Title = "Vider pve-node-03",
        DatacenterId = "dc1",
        DatacenterName = "Paris DC1",
        RequestedBy = "alice@example.com",
        RequestedById = "user:alice",
        CorrelationId = "semaphore-42",
        StartedAt = _Start,
        EndedAt = _Start.AddMinutes(4),
        State = JobState.Warning,
        Parallelism = 3,
        Steps =
        [
            new JobStepDto { Index = 0, Label = "web-01 (101) → pve-node-01", State = JobState.Ok, Upid = "UPID:pve-node-03:1:2:3:qmigrate:101:x:", StartedAt = _Start, EndedAt = _Start.AddMinutes(1) },
            new JobStepDto { Index = 1, Label = "db-01 (102) → pve-node-02", State = JobState.Error, Message = "migration aborted", StartedAt = _Start.AddMinutes(1), EndedAt = _Start.AddMinutes(4) },
            new JobStepDto { Index = 2, Label = "app-01 (103) → pve-node-01", State = JobState.Skipped }
        ]
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ToRow_WhenTextsAreTooLongForTheirColumns_ShouldTruncateThem", ToRow_WhenTextsAreTooLongForTheirColumns_ShouldTruncateThem),
            ("CopyTo_ShouldUpdateExistingStepsAndAddMissingOnes", CopyTo_ShouldUpdateExistingStepsAndAddMissingOnes),
            ("ToRow_ThenToDto_ShouldGiveBackTheSameJob", ToRow_ThenToDto_ShouldGiveBackTheSameJob),
            ("ToRow_ShouldStoreDatesInUtc", ToRow_ShouldStoreDatesInUtc),
            ("TextsJson_WhenAStepWasPassed_ShouldKeepItPassedAfterAReload", TextsJson_WhenAStepWasPassed_ShouldKeepItPassedAfterAReload),
            ("ToDto_ShouldOrderStepsByIndex", ToDto_ShouldOrderStepsByIndex),
            ("SqlLikeStartsWith_ShouldEscapeWildcardsAndKeepTheStart", SqlLikeStartsWith_ShouldEscapeWildcardsAndKeepTheStart),
            ("Truncate_ShouldKeepShortTextsAndCutLongOnes (null, null)", () => Truncate_ShouldKeepShortTextsAndCutLongOnes(null, null)),
            ("""Truncate_ShouldKeepShortTextsAndCutLongOnes ("court", "court")""", () => Truncate_ShouldKeepShortTextsAndCutLongOnes("court", "court")),
            ("""Truncate_ShouldKeepShortTextsAndCutLongOnes ("abcdef", "abcd…")""", () => Truncate_ShouldKeepShortTextsAndCutLongOnes("abcdef", "abcd…")),
            ("""SqlLikeContains_ShouldEscapeWildcards ("pve-node-03", "%pve-node-03%")""", () => SqlLikeContains_ShouldEscapeWildcards("pve-node-03", "%pve-node-03%")),
            ("""SqlLikeContains_ShouldEscapeWildcards ("  alice  ", "%alice%")""", () => SqlLikeContains_ShouldEscapeWildcards("  alice  ", "%alice%")),
            ("""SqlLikeContains_ShouldEscapeWildcards ("50%_ok", "%50\\%\\_ok%")""", () => SqlLikeContains_ShouldEscapeWildcards("50%_ok", "%50\\%\\_ok%")),
            ("""SqlLikeContains_ShouldEscapeWildcards ("a\\b", "%a\\\\b%")""", () => SqlLikeContains_ShouldEscapeWildcards("a\\b", "%a\\\\b%")));

        void ToRow_WhenTextsAreTooLongForTheirColumns_ShouldTruncateThem()
        {
            var job = Job() with
            {
                Title = new string('t', 1000),
                CorrelationId = new string('c', 500),
                Steps = [new JobStepDto { Index = 0, Label = new string('l', 1000), State = JobState.Error, Message = new string('m', 10_000) }]
            };

            var row = JobRows.ToRow(job);

            Assert.Multiple(() =>
            {
                Assert.That(row.Title, Has.Length.EqualTo(JobRows.TitleMaxLength));
                Assert.That(row.Title, Does.EndWith("…"));
                Assert.That(row.CorrelationId, Has.Length.EqualTo(JobRows.CorrelationMaxLength));
                Assert.That(row.Steps[0].Label, Has.Length.EqualTo(JobRows.LabelMaxLength));
                Assert.That(row.Steps[0].Message, Has.Length.EqualTo(JobRows.MessageMaxLength));
            });
        }

        void CopyTo_ShouldUpdateExistingStepsAndAddMissingOnes()
        {
            var job = Job();
            var row = JobRows.ToRow(job with { State = JobState.Running, EndedAt = null, Steps = job.Steps.Take(2).ToList() });
            var existing = row.Steps[0];

            JobRows.CopyTo(job, row);

            Assert.Multiple(() =>
            {
                Assert.That(row.State, Is.EqualTo(JobState.Warning));
                Assert.That(row.EndedAt, Is.EqualTo(_Start.AddMinutes(4)));
                Assert.That(row.Steps, Has.Count.EqualTo(3));
                Assert.That(row.Steps[0], Is.SameAs(existing), "ligne suivie par EF mise à jour, pas remplacée");
                Assert.That(row.Steps.Single(s => s.Index == 2).JobId, Is.EqualTo(job.Id));
            });
        }

        void ToRow_ThenToDto_ShouldGiveBackTheSameJob()
        {
            var job = Job();

            var back = JobRows.ToDto(JobRows.ToRow(job));

            Assert.Multiple(() =>
            {
                Assert.That(back with { Steps = [] }, Is.EqualTo(job with { Steps = [] }), "champs du job, dates comprises (même instant)");
                Assert.That(back.Steps, Is.EqualTo(job.Steps));
                Assert.That(back.Done, Is.EqualTo(2), "la VM jamais lancée ne compte pas");
                Assert.That(back.Failed, Is.EqualTo(1));
            });
        }

        void ToRow_ShouldStoreDatesInUtc()
        {
            var row = JobRows.ToRow(Job());

            Assert.Multiple(() =>
            {
                Assert.That(row.StartedAt.Offset, Is.EqualTo(TimeSpan.Zero), "timestamptz : Npgsql refuse un décalage non nul");
                Assert.That(row.StartedAt, Is.EqualTo(_Start));
                Assert.That(row.EndedAt!.Value.Offset, Is.EqualTo(TimeSpan.Zero));
                Assert.That(row.Steps.Where(s => s.StartedAt is not null).All(s => s.StartedAt!.Value.Offset == TimeSpan.Zero), Is.True);
            });
        }

        void TextsJson_WhenAStepWasPassed_ShouldKeepItPassedAfterAReload()
        {
            var step = new JobStepDto { Index = 1, Label = "Migrer", Passed = true };

            var json = JobRows.TextsJson(step);

            Assert.Multiple(() =>
            {
                Assert.That(JobRows.Texts(json, "passed"), Is.Not.Null);
                Assert.That(JobRows.TextsJson(step with { Passed = false }), Is.Null, "une étape ordinaire garde une colonne vide");
            });
        }

        void ToDto_ShouldOrderStepsByIndex()
        {
            var row = JobRows.ToRow(Job());
            row.Steps.Reverse();

            Assert.That(JobRows.ToDto(row).Steps.Select(s => s.Index), Is.EqualTo(new[] { 0, 1, 2 }));
        }

        void SqlLikeStartsWith_ShouldEscapeWildcardsAndKeepTheStart() =>
            Assert.That(SqlLike.StartsWith("UPID:pbs:garbage_collection"), Is.EqualTo("UPID:pbs:garbage\\_collection%"));

        void Truncate_ShouldKeepShortTextsAndCutLongOnes(string? value, string? expected) => Assert.That(JobRows.Truncate(value, 5), Is.EqualTo(expected));

        void SqlLikeContains_ShouldEscapeWildcards(string value, string expected) => Assert.That(SqlLike.Contains(value), Is.EqualTo(expected));
    }
}
