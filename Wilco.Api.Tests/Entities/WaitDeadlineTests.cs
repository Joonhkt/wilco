using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Delay of a step wait: the answer time to a question does not count in it.</summary>
[TestFixture]
public sealed class WaitDeadlineTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 2, 10, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(30);

    [Test]
    public void IsExpired_WhenNobodyAnswersAQuestion_ShouldExpireAfterTheLimit()
    {
        var deadline = new WaitDeadline(Start, Limit);

        Assert.Multiple(() =>
        {
            Assert.That(deadline.IsExpired(Start.AddMinutes(29)), Is.False);
            Assert.That(deadline.IsExpired(Start.AddMinutes(30)), Is.True);
        });
    }

    [Test]
    public void Restart_WhenTheAnswerComesTwoHoursLate_ShouldGiveAFullLimitFromTheAnswer()
    {
        var deadline = new WaitDeadline(Start, Limit);
        var answered = Start.AddMinutes(5).AddHours(2);

        deadline.Restart(answered);

        Assert.Multiple(() =>
        {
            Assert.That(deadline.IsExpired(answered), Is.False, "la réponse tardive ne fait pas échouer l'étape");
            Assert.That(deadline.IsExpired(answered.AddMinutes(29)), Is.False);
            Assert.That(deadline.IsExpired(answered.AddMinutes(30)), Is.True);
            Assert.That(deadline.At, Is.EqualTo(answered + Limit));
        });
    }
}
