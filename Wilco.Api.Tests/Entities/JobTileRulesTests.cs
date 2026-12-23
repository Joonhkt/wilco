using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Errors" tile of Tasks › Operations: what it counts.</summary>
[TestFixture]
public sealed class JobTileRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ErrorStates_ShouldCountErrorsAndInterruptedOnly", ErrorStates_ShouldCountErrorsAndInterruptedOnly),
            ("WarningStates_ShouldCountWarningsOnly", WarningStates_ShouldCountWarningsOnly),
            ("ErrorStates_WhenJobFinishedWithWarnings_ShouldNotCountIt", ErrorStates_WhenJobFinishedWithWarnings_ShouldNotCountIt));

        void ErrorStates_ShouldCountErrorsAndInterruptedOnly()
        {
            Assert.That(JobTileRules.ErrorStates, Is.EquivalentTo(new[] { JobState.Error, JobState.Interrupted }));
        }

        void WarningStates_ShouldCountWarningsOnly()
        {
            Assert.That(JobTileRules.WarningStates, Is.EquivalentTo(new[] { JobState.Warning }));
        }

        void ErrorStates_WhenJobFinishedWithWarnings_ShouldNotCountIt()
        {
            Assert.That(JobTileRules.ErrorStates, Does.Not.Contain(JobState.Warning));
        }
    }
}
