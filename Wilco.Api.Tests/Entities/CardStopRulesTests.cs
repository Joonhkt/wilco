using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Node asked to stop through its management card: until when it counts as already down.</summary>
[TestFixture]
public sealed class CardStopRulesTests
{
    [TestCase(true, 400_000, 1, true, TestName = "GoingDown_WhenStillOnline_ShouldCountAsDown")]
    [TestCase(true, 0, 5, true, TestName = "GoingDown_WhenItsUptimeIsNotRead_ShouldCountAsDown")]
    [TestCase(false, 0, 5, false, TestName = "GoingDown_WhenSeenOffline_ShouldBeOver")]
    [TestCase(true, 60, 5, false, TestName = "GoingDown_WhenBackSinceTheOrder_ShouldBeOver")]
    [TestCase(true, 400_000, 21, false, TestName = "GoingDown_WhenTheHostIgnoredTheOrder_ShouldBeOver")]
    public void GoingDown(bool online, long uptimeSeconds, int minutes, bool expected) =>
        Assert.That(CardStopRules.GoingDown(online, uptimeSeconds, TimeSpan.FromMinutes(minutes), TimeSpan.FromMinutes(20)), Is.EqualTo(expected));
}
