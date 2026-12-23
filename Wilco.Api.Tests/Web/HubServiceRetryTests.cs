extern alias WilcoWeb;

using System.Net;
using HubService = WilcoWeb::Wilco.Services.HubService;

namespace Wilco.Api.Tests.Web;

/// <summary>Hub connection: a refusal is not retried in a loop (each attempt left a refusal in the audit).</summary>
[TestFixture]
public sealed class HubServiceRetryTests
{
    [Test]
    public void RetriesAfter_WhenTheNegotiationIsForbidden_ShouldBeFalse() =>
        Assert.That(HubService.RetriesAfter(new HttpRequestException("refus", null, HttpStatusCode.Forbidden)), Is.False);

    [Test]
    public void RetriesAfter_WhenTheApiIsUnreachableOrUnavailable_ShouldBeTrue() =>
        Assert.Multiple(() =>
        {
            Assert.That(HubService.RetriesAfter(new HttpRequestException("coupure")), Is.True);
            Assert.That(HubService.RetriesAfter(new HttpRequestException("indisponible", null, HttpStatusCode.ServiceUnavailable)), Is.True);
            Assert.That(HubService.RetriesAfter(new HttpRequestException("jeton expiré", null, HttpStatusCode.Unauthorized)), Is.True);
            Assert.That(HubService.RetriesAfter(new TimeoutException()), Is.True);
        });
}
