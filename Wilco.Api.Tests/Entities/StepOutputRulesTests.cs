using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class StepOutputRulesTests
{
    private static readonly string[] Real =
    [
        "Fetched 387 MB in 7s (58.2 MB/s)", "(Reading database ... 5%", "(Reading database ... 100%",
        "(Reading database ... 161259 files and directories currently installed.)", "Preparing to unpack .../00-tzdata_all.deb ...",
        "Unpacking tzdata (2026f) over (2026e) ...", "Unpacking vim-tiny (2:9.1) over (2:9.0) ...", "Unpacking vim-common (2:9.1) over (2:9.0) ..."
    ];

    private static JobStepDto Step(int index, JobState state, bool output = true) => new() { Index = index, Label = "s", State = state, HasOutput = output };

    [Test]
    public void Fold_WhenAptRewritesTheReadingDatabaseLine_ShouldKeepOneLineWithTheLastPercentage()
    {
        var folded = StepOutputRules.Fold(Real);
        Assert.That(folded.Count(l => l.StartsWith("(Reading database ... ", StringComparison.Ordinal) && l.EndsWith('%')), Is.EqualTo(1));
        Assert.That(folded, Does.Contain("(Reading database ... 100%"));
        Assert.That(folded, Does.Not.Contain("(Reading database ... 5%"));
        Assert.That(folded, Has.Count.EqualTo(Real.Length - 1));
    }

    [Test]
    public void Fold_WhenCarriageReturnsRewriteALine_ShouldKeepTheLastRewrite()
    {
        var folded = StepOutputRules.Fold(["(Reading database ... 5%\r(Reading database ... 40%\r(Reading database ... 100%\r", "next"]);
        Assert.That(folded, Is.EqualTo(new[] { "(Reading database ... 100%", "next" }));
    }

    [Test]
    public void Fold_WhenTwoDifferentProgressLinesFollow_ShouldKeepBoth()
    {
        Assert.That(StepOutputRules.Fold(["Reading 50%", "Writing 50%"]), Has.Count.EqualTo(2));
    }

    [Test]
    public void Visible_WhenMoreLinesThanTheTail_ShouldKeepTheLatestInOrder()
    {
        var lines = Enumerable.Range(1, 20).Select(i => $"line {i}").ToList();
        var visible = StepOutputRules.Visible(lines, 8, all: false);
        Assert.That(visible, Has.Count.EqualTo(8));
        Assert.That(visible[0], Is.EqualTo("line 13"));
        Assert.That(visible[^1], Is.EqualTo("line 20"));
        Assert.That(StepOutputRules.Hidden(lines, 8), Is.EqualTo(12));
    }

    [Test]
    public void Visible_WhenAll_ShouldKeepTheWholeFoldedOutput()
    {
        Assert.That(StepOutputRules.Visible(Real, 5, all: true), Has.Count.EqualTo(Real.Length - 1));
    }

    [Test]
    public void Visible_WhenTheReadingDatabaseLinesWereTheMostRecent_ShouldCountThemOnce()
    {
        // 5 lines shown: the rewritten line only takes one spot.
        var visible = StepOutputRules.Visible(Real, 5, all: false);
        Assert.That(visible.Count(l => l.StartsWith("(Reading database ... ", StringComparison.Ordinal)), Is.EqualTo(1));
        Assert.That(visible, Has.Count.EqualTo(5));
    }

    [TestCase(3, 5)]
    [TestCase(8, 8)]
    [TestCase(99, 30)]
    public void TailCount_WhenOutOfRange_ShouldClampBetween5And30(int setting, int expected) =>
        Assert.That(StepOutputRules.TailCount(setting), Is.EqualTo(expected));

    [Test]
    public void AutoOpenIndex_WhenSeveralStepsRun_ShouldOpenOnlyTheFirstRunning()
    {
        var steps = new[] { Step(0, JobState.Ok), Step(1, JobState.Running), Step(2, JobState.Running), Step(3, JobState.Pending) };
        Assert.That(StepOutputRules.AutoOpenIndex(steps), Is.EqualTo(1));
    }

    [Test]
    public void AutoOpenIndex_WhenNothingRunsOrNoOutput_ShouldBeNull()
    {
        Assert.That(StepOutputRules.AutoOpenIndex([Step(0, JobState.Ok), Step(1, JobState.Running, output: false)]), Is.Null);
    }

    [Test]
    public void IsOpen_WhenThePersonClosedTheRunningOutput_ShouldStayClosed()
    {
        var step = Step(1, JobState.Running);
        Assert.That(StepOutputRules.IsOpen(step, 1, StepOutputRules.Choice.None), Is.True);
        Assert.That(StepOutputRules.IsOpen(step, 1, StepOutputRules.Choice.Closed), Is.False);
        Assert.That(StepOutputRules.IsOpen(Step(2, JobState.Ok), null, StepOutputRules.Choice.Opened), Is.True);
        Assert.That(StepOutputRules.IsOpen(Step(2, JobState.Pending), 1, StepOutputRules.Choice.None), Is.False);
    }

    [Test]
    public void NeedsRead_OnceAfterTheStepEnds() => Scenarios.Run(
        ("étape qui tourne : relue à chaque tour", () => Assert.That(StepOutputRules.NeedsRead(Step(1, JobState.Running), open: false, loaded: true, readWhileRunning: true), Is.True)),
        ("fin d'étape entre deux lectures : relue une fois", () => Assert.That(StepOutputRules.NeedsRead(Step(1, JobState.Ok), open: false, loaded: true, readWhileRunning: true), Is.True)),
        ("déjà relue après la fin : plus rien", () => Assert.That(StepOutputRules.NeedsRead(Step(1, JobState.Ok), open: false, loaded: true, readWhileRunning: false), Is.False)),
        ("étape en échec relue aussi", () => Assert.That(StepOutputRules.NeedsRead(Step(1, JobState.Error), open: false, loaded: true, readWhileRunning: true), Is.True)),
        ("sortie ouverte jamais lue : lue", () => Assert.That(StepOutputRules.NeedsRead(Step(1, JobState.Ok), open: true, loaded: false, readWhileRunning: false), Is.True)),
        ("étape sans sortie : jamais lue", () => Assert.That(StepOutputRules.NeedsRead(Step(1, JobState.Running, output: false), open: true, loaded: false, readWhileRunning: true), Is.False)),
        ("étape en attente : pas lue", () => Assert.That(StepOutputRules.NeedsRead(Step(1, JobState.Waiting), open: false, loaded: false, readWhileRunning: false), Is.False)));
}
