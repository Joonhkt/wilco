using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Ceph paused": flags set on pause, removed on resume, refusal when there is nothing to do.</summary>
[TestFixture]
public sealed class CephPauseRulesTests
{
    private static string[] Names(IEnumerable<KeyValuePair<string, bool>> changes) => [.. changes.Select(c => $"{c.Key}={c.Value}")];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("State_ShouldListEveryPauseFlagInOrderWithDescription", State_ShouldListEveryPauseFlagInOrderWithDescription),
            ("Changes_WhenAlreadyPaused_ShouldBeEmptyAndSaySo", Changes_WhenAlreadyPaused_ShouldBeEmptyAndSaySo),
            ("FormAndDescribe_ShouldWriteBooleansAsZeroOrOne", FormAndDescribe_ShouldWriteBooleansAsZeroOrOne),
            ("Changes_WhenPausingWithTheAdvancedOption_ShouldAlsoSetNobackfillAndNorecover", Changes_WhenPausingWithTheAdvancedOption_ShouldAlsoSetNobackfillAndNorecover),
            ("Changes_WhenResuming_ShouldUnsetEveryPauseFlagSetAndKeepTheOthers", Changes_WhenResuming_ShouldUnsetEveryPauseFlagSetAndKeepTheOthers),
            ("Changes_WhenPausing_ShouldSetNooutAndNorebalanceOnly", Changes_WhenPausing_ShouldSetNooutAndNorebalanceOnly),
            ("Changes_WhenNooutIsAlreadySet_ShouldOnlyAddWhatIsMissing", Changes_WhenNooutIsAlreadySet_ShouldOnlyAddWhatIsMissing),
            ("KeepsNoout_WhenTheQuestionIsAskedWithoutAnAnswer_ShouldKeepItAsTheDefault", KeepsNoout_WhenTheQuestionIsAskedWithoutAnAnswer_ShouldKeepItAsTheDefault),
            ("NooutByDefault_WhenNoClickOrTheWaitRanOut_ShouldBeTrueOnlyThen", NooutByDefault_WhenNoClickOrTheWaitRanOut_ShouldBeTrueOnlyThen),
            ("Changes_WhenResumingWithoutPause_ShouldBeEmpty", Changes_WhenResumingWithoutPause_ShouldBeEmpty),
            ("IsPaused_WhenOnlyOtherFlagsAreSet_ShouldBeFalse", IsPaused_WhenOnlyOtherFlagsAreSet_ShouldBeFalse),
            ("Others_ShouldKeepNonPauseFlagsSorted", Others_ShouldKeepNonPauseFlagsSorted),
            ("Changes_WhenOneFlagIsAsked_ShouldTouchOnlyThatFlagAndRefuseUnknownOnes", Changes_WhenOneFlagIsAsked_ShouldTouchOnlyThatFlagAndRefuseUnknownOnes));

        void State_ShouldListEveryPauseFlagInOrderWithDescription()
        {
            var state = CephPauseRules.State(new HashSet<string> { "norecover" }, new Dictionary<string, string?> { ["noout"] = "OSDs will not be marked out." });

            Assert.Multiple(() =>
            {
                Assert.That(state.Select(f => f.Name), Is.EqualTo(new[] { "noout", "norebalance", "nobackfill", "norecover" }));
                Assert.That(state.Select(f => f.Set), Is.EqualTo(new[] { false, false, false, true }));
                Assert.That(state.Select(f => f.Advanced), Is.EqualTo(new[] { false, false, true, true }));
                Assert.That(state[0].Description, Is.EqualTo("OSDs will not be marked out."));
            });
        }

        void Changes_WhenAlreadyPaused_ShouldBeEmptyAndSaySo()
        {
            var set = new HashSet<string> { "noout", "norebalance" };
            var request = new CephPauseRequest();

            Assert.Multiple(() =>
            {
                Assert.That(CephPauseRules.Changes(set, request), Is.Empty);
                Assert.That(CephPauseRules.NothingToDo(set, request), Does.Contain("noout, norebalance"));
            });
        }

        void FormAndDescribe_ShouldWriteBooleansAsZeroOrOne()
        {
            KeyValuePair<string, bool>[] changes = [new("noout", true), new("norebalance", false)];

            Assert.Multiple(() =>
            {
                Assert.That(CephPauseRules.Form(changes).Select(f => $"{f.Key}={f.Value}"), Is.EqualTo(new[] { "noout=1", "norebalance=0" }));
                Assert.That(CephPauseRules.Describe(changes), Is.EqualTo("noout = 1, norebalance = 0"));
            });
        }

        void Changes_WhenPausingWithTheAdvancedOption_ShouldAlsoSetNobackfillAndNorecover() =>
            Assert.That(Names(CephPauseRules.Changes(new HashSet<string>(), new CephPauseRequest { Advanced = true })),
                Is.EqualTo(new[] { "noout=True", "norebalance=True", "nobackfill=True", "norecover=True" }));

        void Changes_WhenResuming_ShouldUnsetEveryPauseFlagSetAndKeepTheOthers() =>
            Assert.That(Names(CephPauseRules.Changes(new HashSet<string> { "noout", "norecover", "noscrub" }, new CephPauseRequest { Pause = false })),
                Is.EqualTo(new[] { "noout=False", "norecover=False" }));

        void Changes_WhenPausing_ShouldSetNooutAndNorebalanceOnly() =>
            Assert.That(Names(CephPauseRules.Changes(new HashSet<string>(), new CephPauseRequest())), Is.EqualTo(new[] { "noout=True", "norebalance=True" }));

        void Changes_WhenNooutIsAlreadySet_ShouldOnlyAddWhatIsMissing() =>
            Assert.That(Names(CephPauseRules.Changes(new HashSet<string> { "noout" }, new CephPauseRequest())), Is.EqualTo(new[] { "norebalance=True" }));

        void KeepsNoout_WhenTheQuestionIsAskedWithoutAnAnswer_ShouldKeepItAsTheDefault() =>
            Assert.Multiple(() =>
            {
                Assert.That(CephPauseRules.KeepsNoout(true, null), Is.True, "sans réponse : garder");
                Assert.That(CephPauseRules.KeepsNoout(true, false), Is.True);
                Assert.That(CephPauseRules.KeepsNoout(true, true), Is.False, "retirer demandé");
                Assert.That(CephPauseRules.KeepsNoout(false, null), Is.False, "pas de question : noout part avec les autres");
                Assert.That(Names(CephPauseRules.Changes(new HashSet<string> { "noout", "norebalance" }, new CephPauseRequest { Pause = false }, keepNoout: true)),
                    Is.EqualTo(new[] { "norebalance=False" }));
            });

        void NooutByDefault_WhenNoClickOrTheWaitRanOut_ShouldBeTrueOnlyThen() =>
            Assert.Multiple(() =>
            {
                Assert.That(CephPauseRules.NooutByDefault(true, new CephPauseRequest { Pause = false }), Is.True, "aucune réponse");
                Assert.That(CephPauseRules.NooutByDefault(true, new CephPauseRequest { Pause = false, RemoveNoout = false, NooutAnsweredByDefault = true }), Is.True, "attente écoulée");
                Assert.That(CephPauseRules.NooutByDefault(true, new CephPauseRequest { Pause = false, RemoveNoout = false }), Is.False, "clic sur Garder");
                Assert.That(CephPauseRules.NooutByDefault(false, new CephPauseRequest { Pause = false }), Is.False, "pas de question");
            });

        void Changes_WhenResumingWithoutPause_ShouldBeEmpty() =>
            Assert.That(CephPauseRules.Changes(new HashSet<string> { "noscrub" }, new CephPauseRequest { Pause = false }), Is.Empty);

        void IsPaused_WhenOnlyOtherFlagsAreSet_ShouldBeFalse() =>
            Assert.That(CephPauseRules.IsPaused(new HashSet<string> { "noscrub", "nodeep-scrub" }), Is.False);

        void Others_ShouldKeepNonPauseFlagsSorted() =>
            Assert.That(CephPauseRules.Others(["noscrub", "noout", "nodeep-scrub"]), Is.EqualTo(new[] { "nodeep-scrub", "noscrub" }));

        void Changes_WhenOneFlagIsAsked_ShouldTouchOnlyThatFlagAndRefuseUnknownOnes()
        {
            var set = new HashSet<string> { "noout", "pause" };

            Assert.Multiple(() =>
            {
                Assert.That(Names(CephPauseRules.Changes(set, new CephPauseRequest { Flag = "noscrub" })), Is.EqualTo(new[] { "noscrub=True" }));
                Assert.That(Names(CephPauseRules.Changes(set, new CephPauseRequest { Flag = "noout", Pause = false })), Is.EqualTo(new[] { "noout=False" }));
                Assert.That(CephPauseRules.Changes(set, new CephPauseRequest { Flag = "noout" }), Is.Empty);
                Assert.That(CephPauseRules.NothingToDo(set, new CephPauseRequest { Flag = "noout" }), Does.Contain("noout"));
                Assert.That(CephPauseRules.FlagError(new CephPauseRequest { Flag = "pause" }), Is.Not.Null);
                Assert.That(CephPauseRules.FlagError(new CephPauseRequest { Flag = "pause", Pause = false }), Is.Null);
                Assert.That(CephPauseRules.FlagError(new CephPauseRequest { Flag = "osd.1 --force" }), Is.Not.Null);
            });
        }
    }
}
