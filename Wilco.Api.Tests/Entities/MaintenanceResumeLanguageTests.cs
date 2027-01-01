using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Resume and cleanup of a maintenance read in another language than the one that wrote its steps.</summary>
[TestFixture]
public sealed class MaintenanceResumeLanguageTests
{
    private static JobDto Job(params string[] labels) => new()
    {
        Id = "j1", Tool = ToolIds.Maintenance, Title = "Maintenance de pve1", DatacenterId = "dc", DatacenterName = "DC", RequestedBy = "a@x.example",
        State = JobState.Interrupted, Origin = "/tools?dc=dc&tool=maintenance&choice=pve1",
        Steps = [.. labels.Select((label, i) => new JobStepDto
        {
            Index = i, Label = label, State = JobState.Ok, StartedAt = DateTimeOffset.UnixEpoch, EndedAt = DateTimeOffset.UnixEpoch.AddSeconds(2)
        })]
    };

    private static JobDto Written(string writer, Func<JobDto> job) => LanguageScope.Render(writer, () => JobTexts.InEachLanguage(job()));

    private static string F(string format, string node) => string.Format(CultureInfo.CurrentCulture, format, node);

    [TestCase("fr", "en", false)]
    [TestCase("fr", "en", true)]
    [TestCase("en", "fr", false)]
    [TestCase("en", "fr", true)]
    [TestCase("fr", "fr", false)]
    [TestCase("en", "en", true)]
    public void PowerSentAt_WhenResumedInAnotherLanguage_ShouldStillFindTheSentPowerStep(string writer, string reader, bool shutdown)
    {
        var stored = Written(writer, () => Job(F(shutdown ? Messages.Maintenance_Step_NodeShutdown : Messages.Maintenance_Step_Reboot, "pve1")));

        var sent = LanguageScope.Render(reader, () => MaintenanceResume.PowerSentAt(stored, "pve1", shutdown));

        Assert.That(sent, Is.EqualTo(DateTimeOffset.UnixEpoch.AddSeconds(2)));
    }

    [TestCase("fr", "en", true)]
    [TestCase("en", "fr", false)]
    public void PowerSentAt_WhenOnlyTheOtherPowerStepWasSent_ShouldBeNull(string writer, string reader, bool shutdown)
    {
        var stored = Written(writer, () => Job(F(shutdown ? Messages.Maintenance_Step_Reboot : Messages.Maintenance_Step_NodeShutdown, "pve1")));

        Assert.That(LanguageScope.Render(reader, () => MaintenanceResume.PowerSentAt(stored, "pve1", shutdown)), Is.Null);
    }

    [TestCase("fr", "en")]
    [TestCase("en", "fr")]
    public void Pending_WhenShutDownInAnotherLanguage_ShouldStillListThePowerOn(string writer, string reader)
    {
        var stored = Written(writer, () => Job(F(Messages.Maintenance_Step_NodeShutdown, "pve1"))) with { State = JobState.Warning };

        var pending = LanguageScope.Render(reader, () => MaintenanceCleanup.Pending(stored));

        Assert.That(pending.Select(p => p.Command), Is.EqualTo(new string?[] { null }));
    }

    [TestCase("fr", "en")]
    [TestCase("en", "fr")]
    public void Pending_WhenShutDownThenPoweredOnInAnotherLanguage_ShouldListNothing(string writer, string reader)
    {
        var stored = Written(writer, () => Job(F(Messages.Maintenance_Step_NodeShutdown, "pve1"), F(Messages.Maintenance_Step_PowerOn, "pve1")))
            with { State = JobState.Warning };

        Assert.That(LanguageScope.Render(reader, () => MaintenanceCleanup.Pending(stored)), Is.Empty);
    }

    private static string[] ClusterLabels(string node) =>
    [
        string.Format(CultureInfo.CurrentCulture, Messages.ClusterUpdate_Phase, node, Messages.Maintenance_Op_Checks),
        string.Format(CultureInfo.CurrentCulture, Messages.ClusterUpdate_Phase, node, MaintenancePlanner.Label(MaintenanceOperations.Evacuate))
    ];

    private static JobDto Phased(string writer, string node) =>
        Written(writer, () => Job() with { Phases = [.. ClusterLabels(node).Select((label, i) => new JobPhaseDto { Index = i, Label = label })] });

    [TestCase("fr", "en")]
    [TestCase("en", "fr")]
    [TestCase("fr", "fr")]
    public void SamePhases_WhenLaunchedInOneLanguageAndResumedInAnother_ShouldMatch(string writer, string reader)
    {
        var stored = Phased(writer, "pve-node-01");

        Assert.That(LanguageScope.Render(reader, () => JobResume.SamePhases(stored, () => ClusterLabels("pve-node-01"))), Is.True);
    }

    [TestCase("fr", "en")]
    [TestCase("en", "en")]
    public void SamePhases_WhenThePhasesReallyDiffer_ShouldNotMatch(string writer, string reader)
    {
        var stored = Phased(writer, "pve-node-01");

        Assert.Multiple(() =>
        {
            Assert.That(LanguageScope.Render(reader, () => JobResume.SamePhases(stored, () => ClusterLabels("pve-node-02"))), Is.False);
            Assert.That(LanguageScope.Render(reader, () => JobResume.SamePhases(stored, () => ClusterLabels("pve-node-01").Take(1))), Is.False);
        });
    }

    [Test]
    public void PowerTriedAt_WhenTheAnswerOfTheRestartWasLost_ShouldGiveTheAttemptAndLetTheNodeSayIfItWentThrough()
    {
        var label = string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Step_Reboot, "pve1");
        var job = Job(label);
        var lost = job with { Steps = [job.Steps[0] with { State = JobState.Error }] };
        var tried = DateTimeOffset.UnixEpoch;

        Assert.Multiple(() =>
        {
            Assert.That(MaintenanceResume.PowerTriedAt(lost, "pve1", shutdown: false), Is.EqualTo(tried));
            Assert.That(MaintenanceResume.PowerTriedAt(lost, "pve1", shutdown: true), Is.Null, "autre étape");
            Assert.That(MaintenanceResume.PowerTriedAt(lost, "pve2", shutdown: false), Is.Null, "autre nœud");
            Assert.That(MaintenanceResume.PowerTriedAt(job, "pve1", shutdown: false), Is.Null, "réussie : PowerSentAt");
            Assert.That(MaintenanceResume.PowerWentThrough(tried, online: false, 0, tried.AddMinutes(1)), Is.True, "éteint");
            Assert.That(MaintenanceResume.PowerWentThrough(tried, online: true, 60, tried.AddMinutes(5)), Is.True, "redémarré depuis");
            Assert.That(MaintenanceResume.PowerWentThrough(tried, online: true, 86400, tried.AddMinutes(5)), Is.False, "jamais arrêté : à refaire");
            Assert.That(MaintenanceResume.PowerWentThrough(tried, online: true, 0, tried.AddMinutes(5)), Is.False, "durée inconnue");
        });
    }
}
