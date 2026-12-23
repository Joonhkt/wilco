using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class TransferRateTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Estimate_WhenNothingIsSentOrUnderASecond_ShouldReturnNull", Estimate_WhenNothingIsSentOrUnderASecond_ShouldReturnNull),
            ("Estimate_WhenHalfIsSentInTenSeconds_ShouldGiveTheRateAndTenSecondsLeft", Estimate_WhenHalfIsSentInTenSeconds_ShouldGiveTheRateAndTenSecondsLeft),
            ("""Duration_ShouldBeShort (35, "35 s")""", () => Duration_ShouldBeShort(35, "35 s")),
            ("""Duration_ShouldBeShort (252, "4 min")""", () => Duration_ShouldBeShort(252, "4 min")),
            ("""Duration_ShouldBeShort (3900, "1h05")""", () => Duration_ShouldBeShort(3900, "1h05")));

        void Estimate_WhenNothingIsSentOrUnderASecond_ShouldReturnNull()
        {
            Assert.Multiple(() =>
            {
                Assert.That(TransferRate.Estimate(0, 1000, TimeSpan.FromSeconds(5)), Is.Null);
                Assert.That(TransferRate.Estimate(100, 1000, TimeSpan.FromMilliseconds(500)), Is.Null);
            });
        }

        void Estimate_WhenHalfIsSentInTenSeconds_ShouldGiveTheRateAndTenSecondsLeft()
        {
            var estimate = TransferRate.Estimate(500, 1000, TimeSpan.FromSeconds(10));

            Assert.That(estimate, Is.EqualTo(new TransferEstimate(50, TimeSpan.FromSeconds(10))));
        }

        void Duration_ShouldBeShort(int seconds, string expected) =>
            Assert.That(TransferRate.Duration(TimeSpan.FromSeconds(seconds)), Is.EqualTo(expected));
    }
}
