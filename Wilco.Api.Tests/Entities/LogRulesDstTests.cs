using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Log lines without a time zone: each line takes the offset of its own date, never today's.</summary>
[TestFixture]
public sealed class LogRulesDstTests
{
    private static readonly TimeZoneInfo _Paris = TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris");

    // "Now" is in winter time (+01:00); a line of 20 October is in summer time (+02:00).
    private static readonly DateTimeOffset _Now = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void ParseText_WhenLineBeforeDstChange_ShouldUseSummerOffset()
    {
        var lines = LogRules.ParseText("Oct 20 14:00:00 pve1 kernel: disk failed", _Now, _Paris);

        Assert.That(lines.Single().At, Is.EqualTo(new DateTimeOffset(2026, 10, 20, 12, 0, 0, TimeSpan.Zero)));
    }

    [Test]
    public void ParseText_WhenPeriodCrossesDst_ShouldUsePerLineOffset()
    {
        var lines = LogRules.ParseText("Oct 24 23:30:00 pve1 a: one\nOct 26 00:30:00 pve1 b: two\n2026-10-20 08:00:00 win message", _Now, _Paris);

        Assert.Multiple(() =>
        {
            Assert.That(lines[0].At, Is.EqualTo(new DateTimeOffset(2026, 10, 24, 21, 30, 0, TimeSpan.Zero)));
            Assert.That(lines[1].At, Is.EqualTo(new DateTimeOffset(2026, 10, 25, 23, 30, 0, TimeSpan.Zero)));
            Assert.That(lines[2].At, Is.EqualTo(new DateTimeOffset(2026, 10, 20, 6, 0, 0, TimeSpan.Zero)), "ligne Windows sans fuseau");
        });
    }

    [Test]
    public void Context_WhenMessageIsVeryLong_ShouldSucceed()
    {
        var at = new DateTimeOffset(2026, 11, 2, 11, 0, 0, TimeSpan.Zero);
        var message = new string('x', 5000);
        LogEntry[] entries = [new(at.AddSeconds(-1), "h", LogLineLevel.Error, "before"), new(at, "h", LogLineLevel.Error, message), new(at.AddSeconds(1), "h", LogLineLevel.Error, "after")];

        var clipped = LogRules.ClipContext(message);

        Assert.Multiple(() =>
        {
            Assert.That(clipped.Length, Is.LessThanOrEqualTo(LogRules.ContextMessageLimit), "le message envoyé dans l'adresse est borné");
            Assert.That(LogRules.Context(entries, at, clipped), Has.Count.EqualTo(3), "la ligne est retrouvée par son début");
            Assert.That(LogRules.Context(entries, at, "another"), Is.Empty);
        });
    }
}
