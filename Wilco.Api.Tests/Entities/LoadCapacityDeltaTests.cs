using Entities.Models;
using Entities.Services;
using Wilco.Api.Mcp;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class LoadCapacityDeltaTests
{
    private static RrdRow Row(long time, double cpu, double memUsed) =>
        new(time, new Dictionary<string, double> { ["cpu"] = cpu, ["maxcpu"] = 10, ["memtotal"] = 100, ["memused"] = memUsed, ["iowait"] = 0.01 });

    private static PeakNode Node(double cpu, double memUsed, int points = 10) =>
        new("n1", [.. Enumerable.Range(0, points).Select(i => Row(1000 + i, cpu, memUsed))]);

    private static LoadCapacityDto Capacity() => new()
    {
        Axes =
        [
            new LoadFillDto { Axis = LoadAxis.Cpu, P95 = 60 },
            new LoadFillDto { Axis = LoadAxis.Ram, P95 = 40 },
            new LoadFillDto { Axis = LoadAxis.Storage, P95 = 70 },
            new LoadFillDto { Axis = LoadAxis.Iowait, P95 = 5 }
        ]
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("WithDeltas_WhenPreviousPeriodIsRead_ShouldGiveTheDifferenceInPoints", WithDeltas_WhenPreviousPeriodIsRead_ShouldGiveTheDifferenceInPoints),
            ("WithDeltas_WhenNoPreviousPeriod_ShouldReturnTheSameCapacity", WithDeltas_WhenNoPreviousPeriod_ShouldReturnTheSameCapacity),
            ("""Delta_WhenDeltaIsGiven_ShouldWriteSignedPointsAndDirection (4.0, "+4 pts vs période précédente", "up")""", () => Delta_WhenDeltaIsGiven_ShouldWriteSignedPointsAndDirection(4.0, "+4 pts vs période précédente", "up")),
            ("""Delta_WhenDeltaIsGiven_ShouldWriteSignedPointsAndDirection (-2.4, "-2 pts vs période précédente", "down")""", () => Delta_WhenDeltaIsGiven_ShouldWriteSignedPointsAndDirection(-2.4, "-2 pts vs période précédente", "down")),
            ("""Delta_WhenDeltaIsGiven_ShouldWriteSignedPointsAndDirection (0.3, "stable vs période précédente", "flat")""", () => Delta_WhenDeltaIsGiven_ShouldWriteSignedPointsAndDirection(0.3, "stable vs période précédente", "flat")),
            ("DeltaDirection_WhenIowaitMovesByThreeTenths_ShouldFollowTheTextShown", DeltaDirection_WhenIowaitMovesByThreeTenths_ShouldFollowTheTextShown),
            ("WithDeltas_WhenPreviousPeriodHasTooFewPoints_ShouldLeaveNoDelta", WithDeltas_WhenPreviousPeriodHasTooFewPoints_ShouldLeaveNoDelta),
            ("Delta_WhenNoDelta_ShouldReturnNull", Delta_WhenNoDelta_ShouldReturnNull));

        void WithDeltas_WhenPreviousPeriodIsRead_ShouldGiveTheDifferenceInPoints()
        {
            // Avant : CPU 50 %, RAM 45 %, IOwait 1 % (0,01 x 100).
            var result = LoadCapacityRules.WithDeltas(Capacity(), [Node(0.5, 45)]);

            Assert.Multiple(() =>
            {
                Assert.That(result.Axes[0].DeltaPoints, Is.EqualTo(10).Within(0.001));
                Assert.That(result.Axes[1].DeltaPoints, Is.EqualTo(-5).Within(0.001));
                Assert.That(result.Axes[2].DeltaPoints, Is.Null, "le stockage est la lecture du moment");
            });
        }

        void WithDeltas_WhenNoPreviousPeriod_ShouldReturnTheSameCapacity()
        {
            var capacity = Capacity();

            Assert.Multiple(() =>
            {
                Assert.That(LoadCapacityRules.WithDeltas(capacity, null), Is.SameAs(capacity));
                Assert.That(LoadCapacityRules.WithDeltas(capacity, []), Is.SameAs(capacity));
            });
        }

        void Delta_WhenDeltaIsGiven_ShouldWriteSignedPointsAndDirection(double delta, string text, string direction)
        {
            var fill = new LoadFillDto { Axis = LoadAxis.Cpu, DeltaPoints = delta };

            Assert.Multiple(() =>
            {
                Assert.That(LoadCapacityTopDisplay.Delta(fill), Is.EqualTo(text));
                Assert.That(LoadCapacityTopDisplay.DeltaDirection(fill), Is.EqualTo(direction));
            });
        }

        void DeltaDirection_WhenIowaitMovesByThreeTenths_ShouldFollowTheTextShown()
        {
            var fill = new LoadFillDto { Axis = LoadAxis.Iowait, DeltaPoints = 0.3 };
            Assert.Multiple(() =>
            {
                Assert.That(LoadCapacityTopDisplay.Delta(fill), Does.StartWith("+0"));
                Assert.That(LoadCapacityTopDisplay.DeltaDirection(fill), Is.EqualTo("up"));
            });
        }

        void WithDeltas_WhenPreviousPeriodHasTooFewPoints_ShouldLeaveNoDelta()
        {
            var result = LoadCapacityRules.WithDeltas(Capacity(), [Node(0.5, 45, points: LoadCapacityRules.MinPreviousPoints - 1)]);

            Assert.That(result.Axes.Select(a => a.DeltaPoints), Is.All.Null);
        }

        void Delta_WhenNoDelta_ShouldReturnNull()
        {
            Assert.That(LoadCapacityTopDisplay.Delta(new LoadFillDto { Axis = LoadAxis.Cpu }), Is.Null);
        }
    }
}
