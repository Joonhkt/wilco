using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Live average of the CPU and RAM tiles: sliding window, stopped VM, fewer readings than the window, label.</summary>
[TestFixture]
public sealed class LiveAverageTests
{
    private static readonly DateTimeOffset _End = new(2026, 10, 31, 14, 0, 0, TimeSpan.Zero);

    private static LivePoint At(double secondsBeforeEnd, double? value) => new(_End.AddSeconds(-secondsBeforeEnd), value);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Over_WhenGuestStoppedOrNoPoint_ShouldBeNull", Over_WhenGuestStoppedOrNoPoint_ShouldBeNull),
            ("Over_WhenPointsFillTheWindow_ShouldAverageThem", Over_WhenPointsFillTheWindow_ShouldAverageThem),
            ("Over_WhenOlderPointsFallOutOfTheWindow_ShouldIgnoreThem", Over_WhenOlderPointsFallOutOfTheWindow_ShouldIgnoreThem),
            ("Over_WhenLessThanTheWindowIsKnown_ShouldAverageWhatIsThere", Over_WhenLessThanTheWindowIsKnown_ShouldAverageWhatIsThere),
            ("Over_WhenGapsAndNaN_ShouldSkipThem", Over_WhenGapsAndNaN_ShouldSkipThem),
            ("Over_WhenWindowSlides_ShouldFollowTheEnd", Over_WhenWindowSlides_ShouldFollowTheEnd),
            ("Caption_WhenPeakIsShown_ShouldGiveAverageAndPeak", Caption_WhenPeakIsShown_ShouldGiveAverageAndPeak),
            ("Caption_WhenNoPeak_ShouldGiveTheAverageOnly", Caption_WhenNoPeak_ShouldGiveTheAverageOnly),
            ("Hint_ShouldNameTheRhythmAndTheDuration", Hint_ShouldNameTheRhythmAndTheDuration),
            ("Minutes_WhenOutOfRange_ShouldClamp (0, 1)", () => Minutes_WhenOutOfRange_ShouldClamp(0, 1)),
            ("Minutes_WhenOutOfRange_ShouldClamp (3, 3)", () => Minutes_WhenOutOfRange_ShouldClamp(3, 3)),
            ("Minutes_WhenOutOfRange_ShouldClamp (60, 5)", () => Minutes_WhenOutOfRange_ShouldClamp(60, 5)));

        void Over_WhenGuestStoppedOrNoPoint_ShouldBeNull()
        {
            Assert.That(LiveAverage.Over([At(10, null), At(0, null)], _End, TimeSpan.FromMinutes(5)), Is.Null);
            Assert.That(LiveAverage.Over([], _End, TimeSpan.FromMinutes(5)), Is.Null);
        }

        void Over_WhenPointsFillTheWindow_ShouldAverageThem() =>
            Assert.That(LiveAverage.Over([At(240, 0.2), At(120, 0.4), At(0, 0.6)], _End, TimeSpan.FromMinutes(5)), Is.EqualTo(0.4).Within(1e-9));

        void Over_WhenOlderPointsFallOutOfTheWindow_ShouldIgnoreThem() =>
            Assert.That(LiveAverage.Over([At(900, 1.0), At(301, 1.0), At(100, 0.2), At(0, 0.4)], _End, TimeSpan.FromMinutes(5)), Is.EqualTo(0.3).Within(1e-9));

        void Over_WhenLessThanTheWindowIsKnown_ShouldAverageWhatIsThere() =>
            Assert.That(LiveAverage.Over([At(3, 0.5)], _End, TimeSpan.FromMinutes(5)), Is.EqualTo(0.5).Within(1e-9));

        void Over_WhenGapsAndNaN_ShouldSkipThem() =>
            Assert.That(LiveAverage.Over([At(10, null), At(5, double.NaN), At(0, 0.8)], _End, TimeSpan.FromMinutes(5)), Is.EqualTo(0.8).Within(1e-9));

        void Over_WhenWindowSlides_ShouldFollowTheEnd() =>
            Assert.That(LiveAverage.Over([At(400, 0.1), At(200, 0.9)], _End.AddMinutes(-4), TimeSpan.FromMinutes(5)), Is.EqualTo(0.1).Within(1e-9));

        void Caption_WhenPeakIsShown_ShouldGiveAverageAndPeak() =>
            Assert.That(LiveAverage.Caption(5, 0.87), Does.Contain("5").And.Contain("87"));

        void Caption_WhenNoPeak_ShouldGiveTheAverageOnly() =>
            Assert.That(LiveAverage.Caption(5, null), Does.Not.Contain("max"));

        void Hint_ShouldNameTheRhythmAndTheDuration() =>
            Assert.That(LiveAverage.Hint(3, 2), Does.Contain("3").And.Contain("2"));

        void Minutes_WhenOutOfRange_ShouldClamp(long setting, int expected) => Assert.That(LiveAverage.Minutes(setting), Is.EqualTo(expected));
    }
}
