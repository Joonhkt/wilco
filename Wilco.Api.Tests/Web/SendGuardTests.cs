extern alias WilcoWeb;

using SendGuard = WilcoWeb::Wilco.Services.SendGuard;

namespace Wilco.Api.Tests.Web;

[TestFixture]
public sealed class SendGuardTests
{
    [Test]
    public void TryEnter_WhenAClickArrivesDuringOrJustAfterTheSend_ShouldIgnoreItThenAcceptALaterOne()
    {
        // Settings: the 2nd click of a double click, handled just after a short send, does not start the action again.
        var clock = new Clock();
        var guard = new SendGuard(clock);

        var first = guard.TryEnter();
        var during = guard.TryEnter();
        var running = guard.IsRunning;
        guard.Exit();
        clock.Ticks += TimeSpan.FromMilliseconds(100).Ticks;
        var queued = guard.TryEnter();
        clock.Ticks += SendGuard.Rebound.Ticks;
        var later = guard.TryEnter();

        Assert.Multiple(() =>
        {
            Assert.That((first, during, running), Is.EqualTo((true, false, true)), "bouton grisé, clic ignoré pendant l'envoi");
            Assert.That(queued, Is.False, "clic en file juste après la fin");
            Assert.That(later, Is.True, "un vrai nouveau clic passe");
        });
    }

    private sealed class Clock : TimeProvider
    {
        public long Ticks { get; set; } = 1;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Ticks;
    }
}
