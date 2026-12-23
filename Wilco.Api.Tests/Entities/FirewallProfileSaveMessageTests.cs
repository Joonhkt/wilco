using Entities.Models;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>Saving a firewall profile: the message of a refused rule does not show the internal probe name.</summary>
[TestFixture]
public sealed class FirewallProfileSaveMessageTests
{
    [Test]
    public void Profile_WhenARulePortIsWrong_ShouldNameTheRuleWithoutTheProbeName()
    {
        var request = new FirewallProfileRequest
        {
            Name = "web",
            Rules = [new FirewallProfileRuleDto { Type = "in", Action = "ACCEPT", Proto = "tcp", Dport = "99999" }]
        };

        var message = FirewallProfileValidator.Profile(request);

        Assert.That(message, Does.StartWith("Règle 1 : ").And.Not.Contain("x : "), message);
    }
}
