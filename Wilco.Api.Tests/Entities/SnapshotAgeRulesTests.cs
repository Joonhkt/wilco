using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Forgotten snapshots: the oldest snapshot that reaches the threshold.</summary>
[TestFixture]
public sealed class SnapshotAgeRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private static long Ago(int days) => _Now.AddDays(-days).ToUnixTimeSeconds();

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Oldest_WhenSeveralSnapshotsPassTheThreshold_ShouldGiveTheOldest", Oldest_WhenSeveralSnapshotsPassTheThreshold_ShouldGiveTheOldest),
            ("Oldest_WhenAllAreYoungerThanTheThreshold_ShouldBeNull", Oldest_WhenAllAreYoungerThanTheThreshold_ShouldBeNull),
            ("Oldest_WhenAgeEqualsTheThreshold_ShouldCount", Oldest_WhenAgeEqualsTheThreshold_ShouldCount),
            ("Oldest_WhenNoDateOrCurrent_ShouldIgnoreThem", Oldest_WhenNoDateOrCurrent_ShouldIgnoreThem));

        void Oldest_WhenSeveralSnapshotsPassTheThreshold_ShouldGiveTheOldest() =>
            Assert.That(SnapshotAgeRules.Oldest([("a", Ago(20)), ("b", Ago(40)), ("current", null)], _Now, 14), Is.EqualTo(("b", 40)));

        void Oldest_WhenAllAreYoungerThanTheThreshold_ShouldBeNull() =>
            Assert.That(SnapshotAgeRules.Oldest([("a", Ago(13)), ("current", null)], _Now, 14), Is.Null);

        void Oldest_WhenAgeEqualsTheThreshold_ShouldCount() =>
            Assert.That(SnapshotAgeRules.Oldest([("a", Ago(14))], _Now, 14), Is.EqualTo(("a", 14)));

        void Oldest_WhenNoDateOrCurrent_ShouldIgnoreThem() =>
            Assert.That(SnapshotAgeRules.Oldest([("x", null), ("current", Ago(99))], _Now, 1), Is.Null);
    }
}
