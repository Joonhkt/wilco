using Entities.Models;
using Entities.Services;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Return of a node: a step titled "Bring X back anyway?" that came back without a question and waited for a backup,
///     with no button or state of the wait. Right title, never a question without an action, wait stated once.
/// </summary>
[TestFixture]
public sealed class JobQuestionRulesTests
{
    private static readonly DateTimeOffset _T0 = new(2026, 11, 7, 12, 44, 23, TimeSpan.Zero);

    [Test]
    public void StepLabel_WhenNotAsking_ShouldSayWhatTheStepDoes()
    {
        var label = MaintenanceReturnRules.StepLabel("app-demo2", 990117, asking: false);

        Assert.Multiple(() =>
        {
            Assert.That(label, Is.EqualTo("Ramener app-demo2 (990117)"));
            Assert.That(label, Does.Not.Contain("?"), "pas de question quand l'étape décide seule");
        });
    }

    [Test]
    public void StepLabel_WhenAsking_ShouldBeTheQuestion()
    {
        Assert.That(MaintenanceReturnRules.StepLabel("app-demo2", 990117, asking: true), Is.EqualTo("Ramener app-demo2 (990117) quand même ?"));
    }

    [Test]
    public void StepLabel_WhenAnswered_ShouldSayWhatWasDecided()
    {
        Assert.Multiple(() =>
        {
            Assert.That(MaintenanceReturnRules.StepLabel("vm", 1, asking: false, MaintenanceReturnRules.BringBack), Is.EqualTo("Ramener vm (1)"));
            Assert.That(MaintenanceReturnRules.StepLabel("vm", 1, asking: false, MaintenanceReturnRules.Leave), Is.EqualTo("Laisser vm (1) où elle est"));
        });
    }

    [Test]
    public void HasAnswers_WhenNoChoice_ShouldRefuseTheQuestion()
    {
        Assert.Multiple(() =>
        {
            Assert.That(JobQuestionRules.HasAnswers(null), Is.False);
            Assert.That(JobQuestionRules.HasAnswers([]), Is.False);
            Assert.That(JobQuestionRules.HasAnswers(MaintenanceReturnRules.AnywayChoices(97)), Is.True, "Ramener / Laisser où elle est");
        });
    }

    [Test]
    public void AskAsync_WhenTheQuestionHasNoChoice_ShouldThrowInsteadOfWaitingForNobody()
    {
        var context = new JobStepContext("j1", 0, _ => Task.CompletedTask, _ => Task.CompletedTask);

        Assert.Throws<ArgumentException>(() => _ = context.AskAsync(new JobManualAction("Ramener ?")));
    }

    [Test]
    public void Waiting_WhenAStepAsksAQuestion_ShouldExposeItsAnswers()
    {
        var ask = Step(2, JobState.Waiting, new JobManualActionDto { Instruction = "Ramener ?", Choices = MaintenanceReturnRules.AnywayChoices(97) });
        var job = Job(Step(0, JobState.Ok, null), Step(1, JobState.Running, null), ask);

        var found = JobQuestionRules.Waiting(job);

        Assert.Multiple(() =>
        {
            Assert.That(found?.Index, Is.EqualTo(2));
            Assert.That(JobQuestionRules.HasAnswers(found?.Manual?.Choices), Is.True);
        });
    }

    [Test]
    public void Waiting_WhenNoQuestionOrJobFinished_ShouldBeNull()
    {
        var manualOnly = Step(0, JobState.Waiting, new JobManualActionDto { Instruction = "Faites-le" });
        var question = Step(0, JobState.Waiting, new JobManualActionDto { Instruction = "Ramener ?", Choices = MaintenanceReturnRules.AnywayChoices(97) });

        Assert.Multiple(() =>
        {
            Assert.That(JobQuestionRules.Waiting(Job(manualOnly)), Is.Null, "« C'est fait » reste dans l'arbre des étapes");
            Assert.That(JobQuestionRules.Waiting(Job(Step(0, JobState.Running, null))), Is.Null);
            Assert.That(JobQuestionRules.Waiting(Job(question) with { State = JobState.Ok, EndedAt = _T0 }), Is.Null);
            Assert.That(JobQuestionRules.Waiting(null), Is.Null);
        });
    }

    [Test]
    public void IsRepeat_WhenTheSameWaitComesBackBetweenOtherEvents_ShouldNotWriteItAgain()
    {
        var line = JobJournalRules.WatchLine(new JobWatchDto { Reason = "sauvegarde en cours", Measure = "libre vers 12:47" });
        var wait = new JobJournalEvent(3, _T0, JobJournalKind.Watch, line);
        var other = new JobJournalEvent(3, _T0, JobJournalKind.Message, "Étape démarrée.");

        Assert.Multiple(() =>
        {
            Assert.That(line, Is.EqualTo("Attente : sauvegarde en cours (libre vers 12:47)"));
            Assert.That(JobJournalRules.IsRepeat([], wait), Is.False);
            Assert.That(JobJournalRules.IsRepeat([wait], wait with { At = _T0.AddSeconds(15) }), Is.True, "15 s plus tard, même attente");
            Assert.That(JobJournalRules.IsRepeat([wait, other], wait with { At = _T0.AddSeconds(30) }), Is.True, "un autre événement entre les deux ne la répète pas");
        });
    }

    [Test]
    public void IsRepeat_WhenTheMeasureChanges_ShouldWriteOneNewLine()
    {
        var first = new JobJournalEvent(3, _T0, JobJournalKind.Watch, JobJournalRules.WatchLine(new JobWatchDto { Reason = "sauvegarde en cours", Measure = "libre vers 12:47" }));
        var later = first with { At = _T0.AddMinutes(1), Text = JobJournalRules.WatchLine(new JobWatchDto { Reason = "sauvegarde en cours", Measure = "libre vers 12:49" }) };

        Assert.Multiple(() =>
        {
            Assert.That(JobJournalRules.IsRepeat([first], later), Is.False);
            Assert.That(JobJournalRules.IsRepeat([first, later], later with { At = _T0.AddMinutes(2) }), Is.True);
            Assert.That(JobJournalRules.IsRepeat([first, later], first with { At = _T0.AddMinutes(3) }), Is.False, "retour à une mesure précédente : changement, dit");
        });
    }

    [Test]
    public void IsRepeat_WhenAMessageRepeatsAfterAnotherEvent_ShouldKeepIt()
    {
        var message = new JobJournalEvent(1, _T0, JobJournalKind.Message, "x");
        var other = new JobJournalEvent(1, _T0, JobJournalKind.Watch, "y");

        Assert.That(JobJournalRules.IsRepeat([message, other], message), Is.False, "seul le tout dernier événement compte pour les autres genres");
    }

    [Test]
    public void Markup_ShouldShowTheAnswersOnTheJobPageTheTrayAndTheJobsTab()
    {
        // Never a question without an action: the buttons are not only in the step tree.
        var web = Path.Combine(RepositoryRoot(), "Wilco.Web");

        Assert.Multiple(() =>
        {
            Assert.That(ReadSource(Path.Combine(web, "Pages", "Jobs", "JobPage.razor")), Does.Contain("<JobAnswer "), "page globale du job");
            Assert.That(ReadSource(Path.Combine(web, "Shared", "Components", "Proxmox", "TaskTray.razor")), Does.Contain("<JobAnswer "), "ligne de Mes tâches");
            Assert.That(ReadSource(Path.Combine(web, "Shared", "Components", "Proxmox", "JobLiveDetail.razor")), Does.Contain("<JobAnswer "), "onglet Jobs");
        });
    }

    [Test]
    public void ReturnAnywayStep_ShouldPlanTheNeutralTitleAndAskOnlyWhenItWaits()
    {
        var plan = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Api", "Services", "MaintenanceService.Plan.cs"));

        Assert.Multiple(() =>
        {
            Assert.That(plan, Does.Contain("MaintenanceReturnRules.StepLabel(item.Name, item.VmId, asking: false)"), "titre prévu : ce que fait l'étape");
            Assert.That(plan, Does.Not.Contain("F(Messages.Maintenance_Step_ReturnAnyway"), "plus de question en titre d'office");
            Assert.That(plan, Does.Contain("StepLabel(planned.Name, planned.VmId, asking: true)"), "la question, le temps de la réponse");
        });
    }

    private static JobDto Job(params JobStepDto[] steps) => new()
    {
        Id = "j1", Tool = ToolIds.Maintenance, Title = "Maintenance pve-node-11", DatacenterId = "dc", DatacenterName = "Prod", RequestedBy = "jules",
        StartedAt = _T0, State = JobState.Running, Steps = steps
    };

    private static JobStepDto Step(int index, JobState state, JobManualActionDto? manual) => new() { Index = index, Label = $"étape {index}", State = state, Manual = manual };
}
