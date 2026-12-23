using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>PBS dates in Unix seconds: "never" (long.MaxValue) must no longer make the health check fail.</summary>
[TestFixture]
public sealed class PbsUnixTimeTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("FromSecondsOrNull_WhenAbsentOrOutOfRange_ShouldReturnNull (null)", () => FromSecondsOrNull_WhenAbsentOrOutOfRange_ShouldReturnNull(null)),
            ("FromSecondsOrNull_WhenAbsentOrOutOfRange_ShouldReturnNull (0L)", () => FromSecondsOrNull_WhenAbsentOrOutOfRange_ShouldReturnNull(0L)),
            ("FromSecondsOrNull_WhenAbsentOrOutOfRange_ShouldReturnNull (-5L)", () => FromSecondsOrNull_WhenAbsentOrOutOfRange_ShouldReturnNull(-5L)),
            ("FromSecondsOrNull_WhenAbsentOrOutOfRange_ShouldReturnNull (long.MaxValue)", () => FromSecondsOrNull_WhenAbsentOrOutOfRange_ShouldReturnNull(long.MaxValue)),
            ("FromSecondsOrNull_WhenValid_ShouldConvert", FromSecondsOrNull_WhenValid_ShouldConvert));

        void FromSecondsOrNull_WhenAbsentOrOutOfRange_ShouldReturnNull(long? seconds) =>
            Assert.That(PbsUnixTime.FromSecondsOrNull(seconds), Is.Null);

        void FromSecondsOrNull_WhenValid_ShouldConvert() =>
            Assert.That(PbsUnixTime.FromSecondsOrNull(1_800_000_000), Is.EqualTo(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000)));
    }
}
