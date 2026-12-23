using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Silent guest agent: a single timeout wait for the reads of a same page opening.</summary>
[TestFixture]
internal sealed class AgentSilenceTests
{
    [Test]
    public void IsSilent_WhenMarkedSilent_ShouldBeTrueForTheDelayThenFalse()
    {
        var clock = new Support.ManualTimeProvider(new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.Zero));
        var silence = new AgentSilence(clock);
        silence.MarkSilent("dc", 101, TimeSpan.FromSeconds(10));

        Assert.Multiple(() =>
        {
            Assert.That(silence.IsSilent("dc", 101), Is.True);
            Assert.That(silence.IsSilent("dc", 102), Is.False, "une autre VM");
            Assert.That(silence.IsSilent("other", 101), Is.False, "un autre datacenter");
        });
        clock.Advance(TimeSpan.FromSeconds(11));
        Assert.That(silence.IsSilent("dc", 101), Is.False, "le délai passé, l'agent est de nouveau interrogé");
    }

    [Test]
    public void MarkAnswered_WhenTheAgentAnswers_ShouldLiftTheSilence()
    {
        var silence = new AgentSilence(new Support.ManualTimeProvider(DateTimeOffset.UnixEpoch));
        silence.MarkSilent("dc", 101, TimeSpan.FromSeconds(10));
        silence.MarkAnswered("dc", 101);

        Assert.That(silence.IsSilent("dc", 101), Is.False);
    }

    [Test]
    public void IsTimeout_ShouldBeTrueOnlyForA504()
    {
        Assert.Multiple(() =>
        {
            Assert.That(AgentSilence.IsTimeout(new ApiException("x", "délai", 504, null, "p")), Is.True);
            Assert.That(AgentSilence.IsTimeout(new ApiException("x", "agent absent", 500, null, "p")), Is.False);
        });
    }
}
