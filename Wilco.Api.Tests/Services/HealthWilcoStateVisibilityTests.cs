using Entities.Constants;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class HealthWilcoStateVisibilityTests
{
    [Test]
    public void ReadsWilcoState_WhenThePersonOnlyReadsTheInfrastructure_ShouldBeFalse() =>
        Assert.That(HealthService.ReadsWilcoState([UserRoles.Support]), Is.False);

    [Test]
    public void ReadsWilcoState_WhenThePersonIsAnInfrastructureAdmin_ShouldBeTrue() =>
        Assert.That(HealthService.ReadsWilcoState([UserRoles.DevOps]), Is.True);

    [Test]
    public void WilcoStateChecks_WhenListed_ShouldHoldTheStoppedTasksOfDepartedPeople() =>
        Assert.That(HealthService.WilcoStateChecks, Does.Contain(HealthCheckIds.TasksStoppedByDeparture));
}
