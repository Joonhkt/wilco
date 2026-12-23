using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class BuildVersionTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Format_WhenBuiltAtAKnownTime_ShouldAppendHourMinuteThenDate", Format_WhenBuiltAtAKnownTime_ShouldAppendHourMinuteThenDate),
            ("""ParseBuildTime_ShouldReadTheUtcStampOrNothing ("2026-10-04T12:45:00.0000000Z", 12, 45)""", () => ParseBuildTime_ShouldReadTheUtcStampOrNothing("2026-10-04T12:45:00.0000000Z", 12, 45)),
            ("""ParseBuildTime_ShouldReadTheUtcStampOrNothing ("pas une date", -1, -1)""", () => ParseBuildTime_ShouldReadTheUtcStampOrNothing("pas une date", -1, -1)),
            ("ParseBuildTime_ShouldReadTheUtcStampOrNothing (null, -1, -1)", () => ParseBuildTime_ShouldReadTheUtcStampOrNothing(null, -1, -1)),
            ("Format_WhenNoBuildTime_ShouldGiveTheVersionAlone", Format_WhenNoBuildTime_ShouldGiveTheVersionAlone));

        void Format_WhenBuiltAtAKnownTime_ShouldAppendHourMinuteThenDate()
        {
            var builtAt = new DateTimeOffset(2026, 10, 4, 14, 45, 0, TimeSpan.FromHours(2));

            Assert.That(BuildVersion.Format("0.2.1", builtAt), Is.EqualTo("0.2.1.1445261004"));
        }

        void ParseBuildTime_ShouldReadTheUtcStampOrNothing(string? value, int hour, int minute)
        {
            var at = BuildVersion.ParseBuildTime(value);

            Assert.That(at is null ? (-1, -1) : (at.Value.UtcDateTime.Hour, at.Value.UtcDateTime.Minute), Is.EqualTo((hour, minute)));
        }

        void Format_WhenNoBuildTime_ShouldGiveTheVersionAlone()
        {
            Assert.That(BuildVersion.Format("0.2.1", null), Is.EqualTo("0.2.1"));
        }
    }
}
