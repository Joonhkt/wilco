using Wilco.Api.Integrations;

namespace Wilco.Api.Tests.Services;

/// <summary>The trial of a webhook, of Teams or of Odoo never returns the body of a service's response.</summary>
[TestFixture]
public sealed class IntegrationExceptionTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ResponseSummary_WhenAServiceRefuses_ShouldGiveTheStatusAndLengthWithoutTheBody", ResponseSummary_WhenAServiceRefuses_ShouldGiveTheStatusAndLengthWithoutTheBody),
            ("BodyForLog_WhenTheBodyIsLong_ShouldKeepTwoThousandCharacters", BodyForLog_WhenTheBodyIsLong_ShouldKeepTwoThousandCharacters));

        void ResponseSummary_WhenAServiceRefuses_ShouldGiveTheStatusAndLengthWithoutTheBody()
        {
            var summary = IntegrationException.ResponseSummary(403, "Forbidden", 1234);

            Assert.That(summary, Does.StartWith("HTTP 403 Forbidden, 1234 octet(s)"));
        }

        void BodyForLog_WhenTheBodyIsLong_ShouldKeepTwoThousandCharacters()
        {
            Assert.That(IntegrationException.BodyForLog(new string('x', 5000)), Has.Length.EqualTo(2000));
        }
    }
}
