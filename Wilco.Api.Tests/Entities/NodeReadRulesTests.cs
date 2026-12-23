using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class NodeReadRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 21, 10, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Decide_WhenReadIsThatOld_ShouldServeRefreshOrRead (0, NodeReadUse.Serve)", () => Decide_WhenReadIsThatOld_ShouldServeRefreshOrRead(0, NodeReadUse.Serve)),
            ("Decide_WhenReadIsThatOld_ShouldServeRefreshOrRead (299, NodeReadUse.Serve)", () => Decide_WhenReadIsThatOld_ShouldServeRefreshOrRead(299, NodeReadUse.Serve)),
            ("Decide_WhenReadIsThatOld_ShouldServeRefreshOrRead (300, NodeReadUse.ServeAndRefresh)", () => Decide_WhenReadIsThatOld_ShouldServeRefreshOrRead(300, NodeReadUse.ServeAndRefresh)),
            ("Decide_WhenReadIsThatOld_ShouldServeRefreshOrRead (599, NodeReadUse.ServeAndRefresh)", () => Decide_WhenReadIsThatOld_ShouldServeRefreshOrRead(599, NodeReadUse.ServeAndRefresh)),
            ("Decide_WhenReadIsThatOld_ShouldServeRefreshOrRead (600, NodeReadUse.Read)", () => Decide_WhenReadIsThatOld_ShouldServeRefreshOrRead(600, NodeReadUse.Read)),
            ("Decide_WhenNeverRead_ShouldRead", Decide_WhenNeverRead_ShouldRead),
            ("Decide_WhenRefreshAsked_ShouldReadEvenAFreshRead", Decide_WhenRefreshAsked_ShouldReadEvenAFreshRead),
            ("Decide_WhenLastReadFailed_ShouldReadAgain", Decide_WhenLastReadFailed_ShouldReadAgain),
            ("Decide_WhenKeepIsZero_ShouldAlwaysRead", Decide_WhenKeepIsZero_ShouldAlwaysRead),
            ("Prefetches_WhenReadIsThatOld_ShouldPreloadOnlyWhenNotFresh (null, true)", () => Prefetches_WhenReadIsThatOld_ShouldPreloadOnlyWhenNotFresh(null, true)),
            ("Prefetches_WhenReadIsThatOld_ShouldPreloadOnlyWhenNotFresh (10, false)", () => Prefetches_WhenReadIsThatOld_ShouldPreloadOnlyWhenNotFresh(10, false)),
            ("Prefetches_WhenReadIsThatOld_ShouldPreloadOnlyWhenNotFresh (300, true)", () => Prefetches_WhenReadIsThatOld_ShouldPreloadOnlyWhenNotFresh(300, true)),
            ("Prefetches_WhenReadIsThatOld_ShouldPreloadOnlyWhenNotFresh (900, true)", () => Prefetches_WhenReadIsThatOld_ShouldPreloadOnlyWhenNotFresh(900, true)),
            ("Prefetches_WhenKeepIsZero_ShouldNeverPreload", Prefetches_WhenKeepIsZero_ShouldNeverPreload));

        void Decide_WhenReadIsThatOld_ShouldServeRefreshOrRead(int ageSeconds, NodeReadUse expected) =>
            Assert.That(NodeReadRules.Decide(_Now.AddSeconds(-ageSeconds), false, _Now, 300, false), Is.EqualTo(expected));

        void Decide_WhenNeverRead_ShouldRead() =>
            Assert.That(NodeReadRules.Decide(null, false, _Now, 300, false), Is.EqualTo(NodeReadUse.Read));

        void Decide_WhenRefreshAsked_ShouldReadEvenAFreshRead() =>
            Assert.That(NodeReadRules.Decide(_Now, false, _Now, 300, true), Is.EqualTo(NodeReadUse.Read));

        void Decide_WhenLastReadFailed_ShouldReadAgain() =>
            Assert.That(NodeReadRules.Decide(_Now, true, _Now, 300, false), Is.EqualTo(NodeReadUse.Read));

        void Decide_WhenKeepIsZero_ShouldAlwaysRead() =>
            Assert.That(NodeReadRules.Decide(_Now, false, _Now, 0, false), Is.EqualTo(NodeReadUse.Read));

        void Prefetches_WhenReadIsThatOld_ShouldPreloadOnlyWhenNotFresh(int? ageSeconds, bool expected) =>
            Assert.That(NodeReadRules.Prefetches(ageSeconds is { } age ? _Now.AddSeconds(-age) : null, _Now, 300), Is.EqualTo(expected));

        void Prefetches_WhenKeepIsZero_ShouldNeverPreload() =>
            Assert.That(NodeReadRules.Prefetches(null, _Now, 0), Is.False);
    }
}
