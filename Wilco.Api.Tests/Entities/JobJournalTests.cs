using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>wilco log of a step: timestamped assembly, decisions, UPID, summarized output, secrets masked.</summary>
[TestFixture]
public sealed class JobJournalTests
{
    /// <summary>A PBS UPID has a task identifier before the start.</summary>
    [Test]
    public void UpidStart_WhenPbsUpid_ShouldReadTheStartField()
    {
        // PBS: UPID:node:pid:pstart:task number:start:type:id:account:
        var start = JobJournal.UpidStart("UPID:pbs1:000004D2:0000162E:00000001:6560F000:garbage_collection:store1:root@pam:");

        Assert.That(start, Is.EqualTo(DateTimeOffset.FromUnixTimeSeconds(0x6560F000)));
    }

    private static readonly DateTimeOffset _T0 = new(2026, 10, 24, 9, 0, 0, TimeSpan.Zero);

    // UPID whose start (hexadecimal) is 2026-10-24 09:00:05 UTC.
    private static readonly string _Upid = $"UPID:pve-demo1:0001A2B3:0123ABCD:{_T0.AddSeconds(5).ToUnixTimeSeconds():X8}:qmigrate:101:root@pam!wilco:";

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Summarize_WhenOutputGrows_ShouldKeepAStableOrderAndNeverOmitASingleLine", Summarize_WhenOutputGrows_ShouldKeepAStableOrderAndNeverOmitASingleLine),
            ("OfStep_WhenChoiceAnswered_ShouldWriteOneLineWithWhoAndOption", OfStep_WhenChoiceAnswered_ShouldWriteOneLineWithWhoAndOption),
            ("OfStep_WhenEventsAndManualAnswerMixed_ShouldSortThemByTime", OfStep_WhenEventsAndManualAnswerMixed_ShouldSortThemByTime),
            ("Assemble_WhenPhaseHasSeveralSteps_ShouldLabelEachLineWithItsStepAndNotMixPhases", Assemble_WhenPhaseHasSeveralSteps_ShouldLabelEachLineWithItsStepAndNotMixPhases),
            ("OfStep_WhenOutputIsLong_ShouldKeepHeadAndTailAndSayHowManyAreOmitted", OfStep_WhenOutputIsLong_ShouldKeepHeadAndTailAndSayHowManyAreOmitted),
            ("SummarizeLive_WhenMoreLinesThanTail_ShouldPutOmittedFirst", SummarizeLive_WhenMoreLinesThanTail_ShouldPutOmittedFirst),
            ("OfStep_WhenStepRanATaskAndFinished_ShouldListStartTaskAndEndInOrder", OfStep_WhenStepRanATaskAndFinished_ShouldListStartTaskAndEndInOrder),
            ("OfStep_WhenStepIsRunningAndOutputIsLong_ShouldOmitFirstAndFinishedStepKeepsTheHead", OfStep_WhenStepIsRunningAndOutputIsLong_ShouldOmitFirstAndFinishedStepKeepsTheHead),
            ("OfStep_WhenTextsCarrySecrets_ShouldMaskThemEverywhere", OfStep_WhenTextsCarrySecrets_ShouldMaskThemEverywhere),
            ("UpidStart_WhenNotAnUpid_ShouldBeNull", UpidStart_WhenNotAnUpid_ShouldBeNull),
            ("SummarizeLive_WhenFewLines_ShouldShowAll", SummarizeLive_WhenFewLines_ShouldShowAll),
            ("Summarize_WhenThereIsOneLine_ShouldSaySoInTheSingular", Summarize_WhenThereIsOneLine_ShouldSaySoInTheSingular),
            ("OfStep_WhenALineIsHuge_ShouldCutItAndStayOnOneLine", OfStep_WhenALineIsHuge_ShouldCutItAndStayOnOneLine),
            ("OfStep_WhenAMessageHasSeveralLines_ShouldKeepThemOnScreenIndentThemInTheCopyAndJoinThemForTheMcp",
                OfStep_WhenAMessageHasSeveralLines_ShouldKeepThemOnScreenIndentThemInTheCopyAndJoinThemForTheMcp));

        void Summarize_WhenOutputGrows_ShouldKeepAStableOrderAndNeverOmitASingleLine()
        {
            for (var count = 1; count <= 60; count++)
            {
                var output = Enumerable.Range(1, count).Select(i => $"ligne {i}").ToList();

                var lines = JobJournal.Summarize(output, 0, "");
                var texts = lines.Skip(1).Select(l => l.Text).ToList();
                var shown = texts.Where(t => t.StartsWith("ligne ", StringComparison.Ordinal)).ToList();
                var omitted = texts.Count - shown.Count;

                Assert.Multiple(() =>
                {
                    Assert.That(omitted, Is.LessThanOrEqualTo(1), $"{count} lignes : au plus une mention");
                    Assert.That(shown, Is.EqualTo(output.Where(l => shown.Contains(l))), $"{count} lignes : l'ordre de la sortie est gardé");
                    Assert.That(shown.First(), Is.EqualTo("ligne 1"));
                    Assert.That(shown.Last(), Is.EqualTo($"ligne {count}"));
                    if (omitted == 1)
                    {
                        Assert.That(texts[JobJournal.OutputHead], Does.Not.StartWith("ligne "), $"{count} lignes : la mention suit les premières lignes");
                        Assert.That(count - shown.Count, Is.GreaterThanOrEqualTo(2), $"{count} lignes : jamais une seule ligne cachée");
                    }
                    else
                        Assert.That(shown, Has.Count.EqualTo(count), $"{count} lignes : sans mention, tout est montré");
                });
            }
        }

        void OfStep_WhenEventsAndManualAnswerMixed_ShouldSortThemByTime()
        {
            var manual = new JobManualActionDto
            {
                Instruction = "Éteindre la VM 104", Command = "qm stop 104", RequestedAt = _T0.AddSeconds(30), Resolution = JobManualResolution.Done,
                ResolvedBy = "admin@example.com", ResolvedAt = _T0.AddSeconds(90)
            };
            var step = Step(s => s with { State = JobState.Ok, StartedAt = _T0, EndedAt = _T0.AddMinutes(2), Manual = manual, Message = "fait" });
            JobJournalEvent[] events =
            [
                new(0, _T0.AddSeconds(60), JobJournalKind.Message, "en attente"), new(0, _T0.AddSeconds(10), JobJournalKind.Message, "démarrage")
            ];

            var lines = JobJournal.OfStep(step, events, [], labelled: false);

            Assert.Multiple(() =>
            {
                Assert.That(lines.Select(l => l.At), Is.Ordered, "horodatage croissant");
                Assert.That(lines.Select(l => l.Text), Has.Some.Contain("Éteindre la VM 104"));
                Assert.That(lines.Select(l => l.Text), Has.Some.Contain("qm stop 104"));
                Assert.That(lines.Single(l => l.Text.Contains("admin@example.com", StringComparison.Ordinal)).Kind, Is.EqualTo(JobJournalKind.Decision));
                Assert.That(lines[^1].Text, Does.Contain("fait"), "la fin garde le message de l'étape");
            });
        }

        void OfStep_WhenChoiceAnswered_ShouldWriteOneLineWithWhoAndOption()
        {
            var manual = new JobManualActionDto
            {
                Instruction = "VM encore en marche", RequestedAt = _T0, Resolution = JobManualResolution.Done, ResolvedBy = "admin", ResolvedAt = _T0.AddSeconds(5),
                Choice = "force", Choices = [new JobManualChoiceDto("force", "Ramener quand même", "bi-check")]
            };
            var step = Step(s => s with { State = JobState.Running, StartedAt = _T0, Manual = manual });

            var texts = JobJournal.OfStep(step, [], [], labelled: false).Select(l => l.Text).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(texts.Count(t => t.Contains("admin", StringComparison.Ordinal)), Is.EqualTo(1), "une seule ligne de réponse");
                Assert.That(texts, Has.Some.Contain("Ramener quand même"));
                Assert.That(texts, Has.None.Contain("c'est fait"), "« c'est fait » est le texte d'une étape manuelle");
            });
        }

        void Assemble_WhenPhaseHasSeveralSteps_ShouldLabelEachLineWithItsStepAndNotMixPhases()
        {
            var job = Job(
                Step(s => s with { Index = 0, Label = "pve-demo1 : Évacuer", Phase = 0, StartedAt = _T0, State = JobState.Ok, EndedAt = _T0.AddSeconds(5) }),
                Step(s => s with { Index = 1, Label = "pve-demo1 : Redémarrer", Phase = 1, StartedAt = _T0.AddSeconds(6), State = JobState.Running }));

            var all = JobJournal.Assemble(job, JobJournal.Select(job, null, null), new Dictionary<int, IReadOnlyList<JobJournalEvent>>(), new Dictionary<int, IReadOnlyList<string>>(), labelled: true);
            var phase = JobJournal.Assemble(job, JobJournal.Select(job, null, 1), new Dictionary<int, IReadOnlyList<JobJournalEvent>>(), new Dictionary<int, IReadOnlyList<string>>(),
                labelled: true, phase: 1);

            Assert.Multiple(() =>
            {
                Assert.That(all.Lines.Select(l => l.StepLabel).Distinct(), Is.EqualTo(new[] { "pve-demo1 : Évacuer", "pve-demo1 : Redémarrer" }));
                Assert.That(all.Running, Is.True, "job en cours : la fenêtre relit");
                Assert.That(phase.Lines.Select(l => l.Step).Distinct(), Is.EqualTo(new[] { 1 }));
            });
        }

        void OfStep_WhenOutputIsLong_ShouldKeepHeadAndTailAndSayHowManyAreOmitted()
        {
            var output = Enumerable.Range(1, 100).Select(i => $"ligne {i}").ToList();

            var lines = JobJournal.OfStep(Step(s => s with { StartedAt = _T0, EndedAt = _T0.AddSeconds(9) }), [], output, labelled: false).Where(l => l.Kind == JobJournalKind.Output).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(lines, Has.Count.EqualTo(1 + JobJournal.OutputHead + 1 + JobJournal.OutputTail), "en-tête, tête, mention, queue");
                Assert.That(lines[0].Text, Does.Contain("100"));
                Assert.That(lines[1].Text, Is.EqualTo("ligne 1"));
                Assert.That(lines[^1].Text, Is.EqualTo("ligne 100"));
                Assert.That(lines[JobJournal.OutputHead + 1].Text, Does.Contain((100 - JobJournal.OutputHead - JobJournal.OutputTail).ToString(System.Globalization.CultureInfo.InvariantCulture)));
                Assert.That(lines.All(l => l.At is null), Is.True, "une sortie n'est pas datée");
            });
        }

        void SummarizeLive_WhenMoreLinesThanTail_ShouldPutOmittedFirst()
        {
            for (var count = JobJournal.OutputTail + 2; count <= 60; count++)
            {
                var output = Enumerable.Range(1, count).Select(i => $"ligne {i}").ToList();

                var texts = JobJournal.SummarizeLive(output, 0, "").Skip(1).Select(l => l.Text).ToList();

                Assert.Multiple(() =>
                {
                    Assert.That(texts[0], Does.Contain($"{count - JobJournal.OutputTail} lignes omises"), $"{count} lignes : la mention est la première");
                    Assert.That(texts.Skip(1), Is.EqualTo(Enumerable.Range(count - JobJournal.OutputTail + 1, JobJournal.OutputTail).Select(i => $"ligne {i}")),
                        $"{count} lignes : seules les dernières suivent, dans l'ordre");
                });
            }
        }

        void OfStep_WhenStepRanATaskAndFinished_ShouldListStartTaskAndEndInOrder()
        {
            var step = Step(s => s with { Upid = _Upid, State = JobState.Ok, StartedAt = _T0, EndedAt = _T0.AddMinutes(1) });

            var lines = JobJournal.OfStep(step, [], [], labelled: false);

            Assert.Multiple(() =>
            {
                Assert.That(lines.Select(l => l.Kind), Is.EqualTo(new[] { JobJournalKind.Start, JobJournalKind.Task, JobJournalKind.End }));
                Assert.That(lines[1].Upid, Is.EqualTo(_Upid), "UPID cliquable");
                Assert.That(lines[1].At, Is.EqualTo(_T0.AddSeconds(5)), "daté d'après l'UPID");
                Assert.That(lines.All(l => l.StepLabel == ""), Is.True, "libellé seulement pour un journal de plusieurs étapes");
            });
        }

        void OfStep_WhenStepIsRunningAndOutputIsLong_ShouldOmitFirstAndFinishedStepKeepsTheHead()
        {
            var output = Enumerable.Range(1, 40).Select(i => $"ligne {i}").ToList();

            var running = JobJournal.OfStep(Step(s => s with { StartedAt = _T0 }), [], output, labelled: false).Where(l => l.Kind == JobJournalKind.Output).Skip(1).ToList();
            var finished = JobJournal.OfStep(Step(s => s with { StartedAt = _T0, EndedAt = _T0.AddSeconds(9) }), [], output, labelled: false)
                .Where(l => l.Kind == JobJournalKind.Output).Skip(1).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(running[0].Text, Does.Contain("omises"));
                Assert.That(finished[0].Text, Is.EqualTo("ligne 1"));
            });
        }

        void OfStep_WhenTextsCarrySecrets_ShouldMaskThemEverywhere()
        {
            var step = Step(s => s with { State = JobState.Error, StartedAt = _T0, EndedAt = _T0.AddSeconds(3), Message = "échec : password=hunter2 refusé" });
            JobJournalEvent[] events = [new(0, _T0.AddSeconds(1), JobJournalKind.Message, "Authorization: Bearer abc.def.ghi")];

            var lines = JobJournal.OfStep(step, events, ["export PVEAPIToken=root@pam!x=11111111-2222-3333-4444-555555555555"], labelled: false);

            Assert.Multiple(() =>
            {
                Assert.That(string.Join('\n', lines.Select(l => l.Text)), Does.Not.Contain("hunter2").And.Not.Contain("abc.def.ghi").And.Not.Contain("11111111-2222"));
                Assert.That(lines.Any(l => l.Text.Contains("<secret>", StringComparison.Ordinal)), Is.True);
            });
        }

        void UpidStart_WhenNotAnUpid_ShouldBeNull()
        {
            Assert.Multiple(() =>
            {
                Assert.That(JobJournal.UpidStart("texte"), Is.Null);
                Assert.That(JobJournal.UpidStart("UPID:pve:1:2:zzzz:qmstart:101:root@pam:"), Is.Null);
                Assert.That(JobJournal.UpidStart(_Upid), Is.EqualTo(_T0.AddSeconds(5)));
            });
        }

        void SummarizeLive_WhenFewLines_ShouldShowAll()
        {
            var output = Enumerable.Range(1, JobJournal.OutputTail + 1).Select(i => $"ligne {i}").ToList();

            var texts = JobJournal.SummarizeLive(output, 0, "").Skip(1).Select(l => l.Text).ToList();

            Assert.That(texts, Is.EqualTo(output));
        }

        void Summarize_WhenThereIsOneLine_ShouldSaySoInTheSingular()
        {
            var lines = JobJournal.Summarize(["seule"], 0, "");

            Assert.That(lines[0].Text, Does.Contain("1 ligne").And.Not.Contain("lignes"));
        }

        void OfStep_WhenAMessageHasSeveralLines_ShouldKeepThemOnScreenIndentThemInTheCopyAndJoinThemForTheMcp()
        {
            var lines = JobJournal.OfStep(Step(s => s with { StartedAt = _T0 }), [new(0, _T0.AddSeconds(1), JobJournalKind.Message, "2 VM :\r\nweb-01\nweb-02")], [], labelled: false);
            var journal = new JobJournalDto { Lines = [lines.Single(l => l.Kind == JobJournalKind.Message)] };

            Assert.Multiple(() =>
            {
                Assert.That(journal.Lines[0].Text, Is.EqualTo("2 VM :\nweb-01\nweb-02"));
                Assert.That(JobJournal.CopyText("Nuit", journal).Split('\n')[3..], Is.EqualTo(new[] { "          web-01", "          web-02" }), "under the text, not in the column of the time");
                Assert.That(InfraMcpRules.JobJournal(journal, 10), Does.Contain("2 VM : web-01 web-02"), "one entry, one line");
            });
        }

        void OfStep_WhenALineIsHuge_ShouldCutItAndStayOnOneLine()
        {
            var lines = JobJournal.OfStep(Step(s => s with { StartedAt = _T0 }), [], [new string('x', 5000) + "\nsuite"], labelled: false);

            Assert.That(lines.Where(l => l.Kind == JobJournalKind.Output).All(l => l.Text.Length <= JobJournal.MaxLineLength && !l.Text.Contains('\n', StringComparison.Ordinal)), Is.True);
        }
    }

    private static JobStepDto Step(Func<JobStepDto, JobStepDto> change) => change(new JobStepDto { Index = 0, Label = "Étape" });

    private static JobDto Job(params JobStepDto[] steps) => new()
    {
        Id = "j1", Tool = "maintenance", Title = "Maintenance", DatacenterId = "dc", DatacenterName = "DC", RequestedBy = "a@example.com", StartedAt = _T0,
        Steps = steps, Phases = [new JobPhaseDto { Index = 0, Label = "Évacuer" }, new JobPhaseDto { Index = 1, Label = "Redémarrer" }]
    };
}
