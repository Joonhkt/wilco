extern alias WilcoWeb;

using Entities.Interfaces;
using Entities.Localization;
using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.DependencyInjection;
using WilcoWeb::Wilco.Shared.Components.Proxmox;

namespace Wilco.Api.Tests.Web;

/// <summary>State of a job and of its steps: "Partial failures" is for a job that really has failed steps.</summary>
[TestFixture]
public sealed class JobStateBadgeTests
{
    [Test]
    public void StepText_ShouldDifferFromTheTextOfAJobOnlyForAWarning()
    {
        var different = Enum.GetValues<JobState>().Where(s => JobStateBadge.StepText(s) != JobStateBadge.Text(s));

        Assert.Multiple(() =>
        {
            Assert.That(different, Is.EqualTo(new[] { JobState.Warning }));
            Assert.That(JobStateBadge.StepText(JobState.Warning), Is.EqualTo("Avertissement"));
            Assert.That(LanguageScope.Render(Languages.English, () => JobStateBadge.StepText(JobState.Warning)), Is.EqualTo("Warning"));
        });
    }

    /// <summary>Steps that did not simply succeed: named in the copied text and in the list of a bulk action.</summary>
    [Test]
    public async Task Steps_WhenOneWarnsAndOneWasSkipped_ShouldSayItInTheCopyAndInTheList()
    {
        var job = new JobDto
        {
            Id = "job-1", Title = "Migrer", Tool = ToolIds.Migration, DatacenterId = "dc1", DatacenterName = "Paris", RequestedBy = "alice@x", State = JobState.Warning,
            StartedAt = DateTimeOffset.UnixEpoch, EndedAt = DateTimeOffset.UnixEpoch.AddMinutes(1),
            Steps =
            [
                new JobStepDto { Index = 0, Label = "web-01 (101)", State = JobState.Warning },
                new JobStepDto { Index = 1, Label = "web-02 (102)", State = JobState.Skipped, Passed = true }
            ]
        };
        await using var list = await ComponentHarness<BulkJobProgress>.CreateAsync(ScheduleOutcomeTests.Services(Substitute.For<IProxmoxApiClient>()), new Dictionary<string, object> { ["Job"] = job });
        list.SetField("_ShowRest", true);
        await list.RenderAsync();
        var copy = JobStateBadge.CopyText(job);

        Assert.Multiple(() =>
        {
            Assert.That(copy, Does.Contain("1. [Avertissement] web-01").And.Contain("2. [Passée] web-02").And.Contain("Avec avertissements").And.Not.Contain("Échecs partiels"));
            Assert.That(list.Html, Does.Contain("Avertissement").And.Contain("Passée").And.Not.Contain("bi-check-circle-fill"));
        });
    }

    /// <summary>All that the job had to do was skipped: "Skipped", without a green check, in its copy and in the progress of a bulk action too.</summary>
    [Test]
    public async Task Job_WhenItsOnlyStepWasSkipped_ShouldNeverSaySucceeded()
    {
        var job = new JobDto
        {
            Id = "job-1", Title = "Migrer", Tool = ToolIds.Migration, DatacenterId = "dc1", DatacenterName = "Paris", RequestedBy = "alice@x", State = JobState.Ok,
            StartedAt = DateTimeOffset.UnixEpoch, EndedAt = DateTimeOffset.UnixEpoch.AddMinutes(2),
            Steps = [new JobStepDto { Index = 0, Label = "web-01 (101)", State = JobState.Skipped, Passed = true }]
        };
        await using var badge = await ComponentHarness<JobStateBadge>.CreateAsync(new ServiceCollection().BuildServiceProvider(),
            new Dictionary<string, object> { ["State"] = JobState.Ok, ["Failed"] = 0, ["Outcome"] = true, ["Passed"] = true });
        await using var list = await ComponentHarness<BulkJobProgress>.CreateAsync(ScheduleOutcomeTests.Services(Substitute.For<IProxmoxApiClient>()), new Dictionary<string, object> { ["Job"] = job });

        Assert.Multiple(() =>
        {
            Assert.That(badge.Html, Does.Match(@"badge-secondary[^>]*>\s*<i class=""bi bi-skip-forward""></i>\s*Passée\s*</span>"));
            Assert.That(badge.Html + list.Html, Does.Contain("Passée").And.Not.Contain("badge-success").And.Not.Contain("Réussie"));
            Assert.That(BulkJobRules.Summary(job), Is.EqualTo("0 faite · 1 passée"));
            Assert.That(BulkJobRules.Figures(job).Percent, Is.EqualTo(100));
            Assert.That(JobStateBadge.CopyText(job), Does.Contain("Passée").And.Not.Contain("Terminé").And.Not.Contain("OK"));
            Assert.That((JobStateBadge.Text(job), JobStateBadge.Text(JobRules.Summary(job)), JobStateBadge.OutcomeOf(job)), Is.EqualTo(("Passée", "Passée", "Passée")));
        });
    }

    /// <summary>Null: badge of a step.</summary>
    [TestCase(null, "Avertissement")]
    [TestCase(0, "Avec avertissements")]
    [TestCase(2, "Échecs partiels")]
    public async Task Badge_WhenTheStateIsAWarning_ShouldTellAStepFromAJob(int? failed, string expected)
    {
        var parameters = new Dictionary<string, object> { ["State"] = JobState.Warning };
        if (failed is { } count)
            parameters["Failed"] = count;
        await using var badge = await ComponentHarness<JobStateBadge>.CreateAsync(new ServiceCollection().BuildServiceProvider(), parameters);

        Assert.That(badge.Html, Does.Match($@"</i>\s*{expected}\s*</span>"));
    }
}
