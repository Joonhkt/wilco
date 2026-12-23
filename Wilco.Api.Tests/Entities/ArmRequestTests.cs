using Entities.Models;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ArmRequestTests
{
    [Test]
    public void ToString_WhenCodeSet_ShouldHideIt()
    {
        var request = new ArmRequest { ChallengeId = "abc", Code = "4719" };

        Assert.That(request.ToString(), Does.Not.Contain("4719"));
    }
}
