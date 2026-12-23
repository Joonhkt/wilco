using Entities.Constants;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Tasks banner: loaded only for those who can follow tasks (same set of roles as the API).</summary>
[TestFixture]
public sealed class TaskTrayRulesTests
{
    [Test]
    public void FollowsTasks_WhenTheSessionHasNoRole_ShouldBeFalse() =>
        Assert.That(TaskTrayRules.FollowsTasks([]), Is.False);

    [Test]
    public void FollowsTasks_WhenTheSessionHasOnlyOtherRoles_ShouldBeFalse() =>
        Assert.That(TaskTrayRules.FollowsTasks(["Autre", UserRoles.WilcoPilotage]), Is.False);

    [Test]
    public void FollowsTasks_WhenTheSessionHasEveryRoleOfTheSet_ShouldBeTrue() =>
        Assert.Multiple(() =>
        {
            foreach (var role in UserRoles.FollowTasks.Split(','))
                Assert.That(TaskTrayRules.FollowsTasks([role]), Is.True, role);
        });
}
