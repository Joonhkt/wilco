using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class JobArmingRulesTests
{
    private static readonly DateTimeOffset _Start = new(2026, 11, 2, 8, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan _Max = TimeSpan.FromHours(24);

    private static JobDto Job(JobState state, DateTimeOffset? armedUntil = null) => new()
    {
        Id = "job-1", Tool = "maintenance", Title = "Maintenance", DatacenterId = "dc1", DatacenterName = "DC", RequestedBy = "alice@example.com",
        RequestedById = "alice", StartedAt = _Start, State = state, ArmedUntil = armedUntil
    };

    [TestCase(JobState.Interrupted, "alice", false, 2, true)]
    [TestCase(JobState.Cancelled, "alice", false, 2, false)]
    [TestCase(JobState.Error, "alice", false, 2, false)]
    [TestCase(JobState.Interrupted, "bob", false, 2, false)]
    [TestCase(JobState.Interrupted, "alice", true, 2, false)]
    [TestCase(JobState.Interrupted, "alice", false, 25, false)]
    public void ResumeKeepsArming_WhenStateUserTokenAndAgeVary_ShouldKeepItOnlyAfterARestartForItsPersonInTime(JobState state, string user, bool token,
        int hoursLater, bool expected) =>
        Assert.That(JobArmingRules.ResumeKeepsArming(Job(state, _Start + _Max), user, token, _Start.AddHours(hoursLater), _Max), Is.EqualTo(expected));

    [Test]
    public void AnswersWithoutArming_WhenRunningFinishedExpiredOrAnotherPerson_ShouldOnlyAllowItsPersonWhileHeld()
    {
        var now = _Start.AddHours(1);
        Assert.Multiple(() =>
        {
            Assert.That(JobArmingRules.AnswersWithoutArming(Job(JobState.Waiting, now.AddHours(1)), "alice", now), Is.True);
            Assert.That(JobArmingRules.AnswersWithoutArming(Job(JobState.Waiting, now.AddHours(1)), "bob", now), Is.False);
            Assert.That(JobArmingRules.AnswersWithoutArming(Job(JobState.Waiting, now.AddMinutes(-1)), "alice", now), Is.False);
            Assert.That(JobArmingRules.AnswersWithoutArming(Job(JobState.Cancelled, now.AddHours(1)), "alice", now), Is.False);
            Assert.That(JobArmingRules.AnswersWithoutArming(Job(JobState.Waiting), "alice", now), Is.False);
        });
    }
}
