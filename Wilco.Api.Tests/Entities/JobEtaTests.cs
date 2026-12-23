using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Text of a job's remaining time: minutes up to one hour, end time beyond, in the screen's language.</summary>
[TestFixture]
public sealed class JobEtaTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 17, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void Text_WhenMoreThanOneHourInEnglish_ShouldGiveTheClockTimeWithoutFrenchHours()
    {
        using var _ = new CultureScope("en-US");
        var text = JobEta.Text(TimeSpan.FromMinutes(100), _Now);
        Assert.That(text, Is.EqualTo("ends around " + DisplayFormat.Time(_Now + TimeSpan.FromMinutes(100))));
        Assert.That(text, Does.Not.Contain(" h "));
    }

    [Test]
    public void Text_WhenMoreThanOneHourInFrench_ShouldKeepTheFrenchForm()
    {
        using var _ = new CultureScope("fr-FR");
        var end = (_Now + TimeSpan.FromMinutes(100)).ToLocalTime();
        Assert.That(JobEta.Text(TimeSpan.FromMinutes(100), _Now), Is.EqualTo($"fin vers {end.Hour} h {end.Minute:00}"));
    }
}
