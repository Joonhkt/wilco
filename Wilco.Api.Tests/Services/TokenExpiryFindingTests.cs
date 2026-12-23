using Entities.Models;
using Entities.Services;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>"Expiring API token" item: never "in 0 days", expired is critical, link to the datacenter page.</summary>
[TestFixture]
public sealed class TokenExpiryFindingTests
{
    private static readonly DatacenterRecord _Dc = new() { Id = "dc", Name = "Paris", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" };
    private static readonly DateTimeOffset _Now = new(2026, 11, 1, 10, 0, 0, TimeSpan.Zero);

    [Test]
    public void TokenExpiryFinding_WhenExpiringInLessThanADay_ShouldSayTodayInsteadOfZeroDays()
    {
        var finding = HealthService.TokenExpiryFinding(_Dc, _Now.AddHours(5), _Now);

        Assert.Multiple(() =>
        {
            Assert.That(finding.Title, Does.Contain("aujourd'hui").And.Not.Contain("0 jours"));
            Assert.That(finding.Severity, Is.EqualTo(HealthSeverity.Warning));
            Assert.That(finding.Link, Is.EqualTo(AppLinks.Datacenter("dc")));
        });
    }

    [Test]
    public void TokenExpiryFinding_WhenAlreadyExpired_ShouldBeCritical()
    {
        var finding = HealthService.TokenExpiryFinding(_Dc, _Now.AddHours(-1), _Now);

        Assert.Multiple(() =>
        {
            Assert.That(finding.Severity, Is.EqualTo(HealthSeverity.Critical));
            Assert.That(finding.Title, Does.Contain("a expiré"));
        });
    }

    [Test]
    public void TokenExpiryFinding_WhenSeveralDaysLeft_ShouldGiveTheDays() =>
        Assert.That(HealthService.TokenExpiryFinding(_Dc, _Now.AddDays(5).AddHours(1), _Now).Title, Does.Contain("dans 5 jours"));

    /// <summary>10 h before the deadline but on the other side of midnight = tomorrow; 1.5 days = 2 calendar days.</summary>
    [TestCase(22, 0, 8, "expire demain")]
    [TestCase(10, 1, 1, "dans 2 jours")]
    public void TokenExpiryFinding_WhenTheDeadlineFallsOnAnotherCalendarDay_ShouldCountCalendarDays(int nowHour, int dayOffset, int expiryHour, string expected)
    {
        var now = new DateTimeOffset(2026, 11, 1, nowHour, 0, 0, TimeSpan.Zero);
        var expiry = new DateTimeOffset(2026, 11, 2 + dayOffset, expiryHour, 0, 0, TimeSpan.Zero);
        Assert.That(HealthService.TokenExpiryFinding(_Dc, expiry, now, TimeZoneInfo.Utc).Title, Does.Contain(expected).And.Not.Contain("1 jours"));
    }
}
