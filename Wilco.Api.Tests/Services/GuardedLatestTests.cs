using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Last inventory read: a read started before a modification does not put the previous state back.</summary>
[TestFixture]
public sealed class GuardedLatestTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("TrySet_WhenForgottenDuringTheRead_ShouldNotKeepTheOldState", TrySet_WhenForgottenDuringTheRead_ShouldNotKeepTheOldState),
            ("TrySet_WhenNothingForgotten_ShouldKeepTheRead", TrySet_WhenNothingForgotten_ShouldKeepTheRead),
            ("Forget_WhenAnotherKey_ShouldKeepIt", Forget_WhenAnotherKey_ShouldKeepIt),
            ("TrySet_WhenReadStartsAfterForget_ShouldKeepTheRead", TrySet_WhenReadStartsAfterForget_ShouldKeepTheRead));

        void TrySet_WhenForgottenDuringTheRead_ShouldNotKeepTheOldState()
        {
            var latest = new GuardedLatest<string>();
            var generation = latest.Begin("dc");

            latest.Forget("dc");
            var kept = latest.TrySet("dc", generation, "pve1");

            Assert.Multiple(() =>
            {
                Assert.That(kept, Is.False);
                Assert.That(latest.TryGet("dc", out _), Is.False);
            });
        }

        void TrySet_WhenNothingForgotten_ShouldKeepTheRead()
        {
            var latest = new GuardedLatest<string>();

            var kept = latest.TrySet("dc", latest.Begin("dc"), "pve1");

            Assert.Multiple(() =>
            {
                Assert.That(kept, Is.True);
                Assert.That(latest.TryGet("dc", out var value) ? value : null, Is.EqualTo("pve1"));
            });
        }

        void Forget_WhenAnotherKey_ShouldKeepIt()
        {
            var latest = new GuardedLatest<string>();
            latest.TrySet("a", latest.Begin("a"), "pve1");

            latest.Forget("b");

            Assert.That(latest.TryGet("a", out _), Is.True);
        }

        void TrySet_WhenReadStartsAfterForget_ShouldKeepTheRead()
        {
            var latest = new GuardedLatest<string>();
            latest.Forget("dc");

            Assert.That(latest.TrySet("dc", latest.Begin("dc"), "pve2"), Is.True);
        }
    }
}
