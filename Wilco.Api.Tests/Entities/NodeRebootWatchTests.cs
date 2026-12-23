using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class NodeRebootWatchTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Back_WhenReachableAgainAfterBeingDown_ShouldSayBack", Back_WhenReachableAgainAfterBeingDown_ShouldSayBack),
            ("Back_WhenStillReachableBeforeTheReboot_ShouldKeepWaiting", Back_WhenStillReachableBeforeTheReboot_ShouldKeepWaiting));

        void Back_WhenReachableAgainAfterBeingDown_ShouldSayBack()
        {
            var watch = new NodeRebootWatch();

            Assert.Multiple(() =>
            {
                Assert.That(watch.Back(true), Is.False);
                Assert.That(watch.Back(false), Is.False, "arrêt");
                Assert.That(watch.Back(false), Is.False, "démarrage");
                Assert.That(watch.Back(true), Is.True, "revenu");
            });
        }

        void Back_WhenStillReachableBeforeTheReboot_ShouldKeepWaiting()
        {
            var watch = new NodeRebootWatch();

            Assert.Multiple(() =>
            {
                Assert.That(watch.Back(true), Is.False, "redémarrage pas encore parti");
                Assert.That(watch.Back(true), Is.False);
                Assert.That(watch.SeenDown, Is.False);
            });
        }
    }
}
