extern alias WilcoWeb;

using RunningGestures = WilcoWeb::Wilco.Services.RunningGestures;

namespace Wilco.Api.Tests.Web;

[TestFixture]
public sealed class RunningGesturesTests
{
    [Test]
    public void TryEnter_WhenTheSameGestureIsStillSending_ShouldRefuseTheSecondClick()
    {
        var gestures = new RunningGestures();
        using var first = gestures.TryEnter("Migrer compta2");
        Assert.That(first, Is.Not.Null);
        Assert.That(gestures.TryEnter("Migrer compta2"), Is.Null);
    }

    [Test]
    public void TryEnter_WhenAnotherGestureIsSending_ShouldLetItThrough()
    {
        var gestures = new RunningGestures();
        using var first = gestures.TryEnter("Migrer compta2");
        using var other = gestures.TryEnter("Migrer compta3");
        Assert.That(other, Is.Not.Null.And.Not.SameAs(first), "un autre geste a sa propre place");
        Assert.That(gestures.TryEnter("Migrer compta3"), Is.Null, "et chacun reste suivi : le même geste est refusé tant qu'il envoie");
    }

    [Test]
    public void TryEnter_WhenTheFirstSendIsOver_ShouldAcceptTheGestureAgain()
    {
        var gestures = new RunningGestures();
        gestures.TryEnter("Migrer compta2")!.Dispose();
        using var again = gestures.TryEnter("Migrer compta2");
        Assert.That(again, Is.Not.Null);
        Assert.That(gestures.TryEnter("Migrer compta2"), Is.Null, "le geste repris est suivi à nouveau");
    }
}
