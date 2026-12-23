using System.Net;
using System.Net.Http.Headers;
using Entities.Settings;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Tests.Connecteur;

/// <summary>A Graph throttling (429/503) waits for Retry-After instead of abandoning the whole pass.</summary>
[TestFixture]
public sealed class GraphRetryTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 3, 10, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan _Ceiling = TimeSpan.FromSeconds(30);

    [Test]
    public void Wait_WhenGraphThrottlesWithRetryAfterSeconds_ShouldWaitThatLong() =>
        Assert.That(GraphRetry.Wait(HttpStatusCode.TooManyRequests, new RetryConditionHeaderValue(TimeSpan.FromSeconds(7)), 1, 3, _Now, _Ceiling),
            Is.EqualTo(TimeSpan.FromSeconds(7)));

    [Test]
    public void Wait_WhenGraphIsBusyWithARetryDate_ShouldWaitUntilThatDate() =>
        Assert.That(GraphRetry.Wait(HttpStatusCode.ServiceUnavailable, new RetryConditionHeaderValue(_Now.AddSeconds(5)), 1, 3, _Now, _Ceiling),
            Is.EqualTo(TimeSpan.FromSeconds(5)));

    [Test]
    public void Wait_WhenTheLastAttemptIsReached_ShouldGiveUp() =>
        Assert.That(GraphRetry.Wait(HttpStatusCode.TooManyRequests, null, 3, 3, _Now, _Ceiling), Is.Null);

    [Test]
    public void Wait_WhenGraphAsksForMoreThanTheRequestTimeout_ShouldGiveUp() =>
        Assert.That(GraphRetry.Wait(HttpStatusCode.TooManyRequests, new RetryConditionHeaderValue(TimeSpan.FromMinutes(5)), 1, 3, _Now, _Ceiling), Is.Null);

    [Test]
    public void Wait_WhenTheErrorIsNotAThrottling_ShouldNotRetry() =>
        Assert.That(GraphRetry.Wait(HttpStatusCode.InternalServerError, null, 1, 3, _Now, _Ceiling), Is.Null);

    [Test]
    public void Wait_WhenAttemptsSettingIsRaised_ShouldRetryBeyondThree() =>
        Assert.That(GraphRetry.Wait(HttpStatusCode.TooManyRequests, null, 3, 5, _Now, _Ceiling), Is.EqualTo(TimeSpan.FromSeconds(6)));

    [Test]
    public void Wait_WhenAttemptsSettingIsOne_ShouldNeverRetry() =>
        Assert.That(GraphRetry.Wait(HttpStatusCode.TooManyRequests, null, 1, 1, _Now, _Ceiling), Is.Null);

    [Test]
    public void GraphAttempts_WhenDefault_ShouldStayThree() =>
        Assert.That(ConnexionSettings.GraphAttempts.Default, Is.EqualTo("3"));
}
