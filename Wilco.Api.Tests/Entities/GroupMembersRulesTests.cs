using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Members of a group saved from a page: only what the person changed on it is applied to today's members.</summary>
[TestFixture]
public sealed class GroupMembersRulesTests
{
    [Test]
    public void Wanted_WhenThePageIsOld_ShouldNeitherBringBackARemovedMemberNorDropANewOne()
    {
        // Shown: a, b, c. Since then b was removed and d added. The person adds e and removes c.
        var wanted = GroupMembersRules.Wanted(["a", "c", "d"], new GroupMembersRequest { UserIds = ["a", "b", "e"], SeenUserIds = ["a", "b", "c"] });

        Assert.That(wanted, Is.EquivalentTo(new[] { "a", "d", "e" }));
    }

    [Test]
    public void Wanted_WhenNoListWasShown_ShouldReplaceTheMembers() =>
        Assert.That(GroupMembersRules.Wanted(["a", "b"], new GroupMembersRequest { UserIds = ["c", "c"] }), Is.EquivalentTo(new[] { "c" }));
}
