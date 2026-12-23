using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Displayed delay of live curves: the person slows down what they see, never faster than the server reading.</summary>
[TestFixture]
public sealed class LiveRhythmTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 24, 9, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Choices_WhenTheServerReadsAtARhythm_ShouldOfferOnlyTheSlowerOnes (2, new[] { 2, 3, 5, 10 })", () => Choices_WhenTheServerReadsAtARhythm_ShouldOfferOnlyTheSlowerOnes(2, new[] { 2, 3, 5, 10 })),
            ("Choices_WhenTheServerReadsAtARhythm_ShouldOfferOnlyTheSlowerOnes (3, new[] { 3, 5, 10 })", () => Choices_WhenTheServerReadsAtARhythm_ShouldOfferOnlyTheSlowerOnes(3, new[] { 3, 5, 10 })),
            ("Choices_WhenTheServerReadsAtARhythm_ShouldOfferOnlyTheSlowerOnes (4, new[] { 5, 10 })", () => Choices_WhenTheServerReadsAtARhythm_ShouldOfferOnlyTheSlowerOnes(4, new[] { 5, 10 })),
            ("Choices_WhenTheServerReadsAtARhythm_ShouldOfferOnlyTheSlowerOnes (10, new[] { 10 })", () => Choices_WhenTheServerReadsAtARhythm_ShouldOfferOnlyTheSlowerOnes(10, new[] { 10 })),
            ("Effective_WhenThePersonChose_ShouldNeverGoUnderTheServer (null, 3, 3)", () => Effective_WhenThePersonChose_ShouldNeverGoUnderTheServer(null, 3, 3)),
            ("Effective_WhenThePersonChose_ShouldNeverGoUnderTheServer (5, 3, 5)", () => Effective_WhenThePersonChose_ShouldNeverGoUnderTheServer(5, 3, 5)),
            ("Effective_WhenThePersonChose_ShouldNeverGoUnderTheServer (2, 3, 3)", () => Effective_WhenThePersonChose_ShouldNeverGoUnderTheServer(2, 3, 3)),
            ("Effective_WhenThePersonChose_ShouldNeverGoUnderTheServer (7, 3, 3)", () => Effective_WhenThePersonChose_ShouldNeverGoUnderTheServer(7, 3, 3)),
            ("Effective_WhenThePersonChose_ShouldNeverGoUnderTheServer (10, 10, 10)", () => Effective_WhenThePersonChose_ShouldNeverGoUnderTheServer(10, 10, 10)),
            ("""Parse_WhenReadFromTheBrowser_ShouldKeepOnlyAKnownChoice ("5", 5)""", () => Parse_WhenReadFromTheBrowser_ShouldKeepOnlyAKnownChoice("5", 5)),
            ("""Parse_WhenReadFromTheBrowser_ShouldKeepOnlyAKnownChoice (" 10 ", 10)""", () => Parse_WhenReadFromTheBrowser_ShouldKeepOnlyAKnownChoice(" 10 ", 10)),
            ("""Parse_WhenReadFromTheBrowser_ShouldKeepOnlyAKnownChoice ("4", null)""", () => Parse_WhenReadFromTheBrowser_ShouldKeepOnlyAKnownChoice("4", null)),
            ("""Parse_WhenReadFromTheBrowser_ShouldKeepOnlyAKnownChoice ("", null)""", () => Parse_WhenReadFromTheBrowser_ShouldKeepOnlyAKnownChoice("", null)),
            ("Parse_WhenReadFromTheBrowser_ShouldKeepOnlyAKnownChoice (null, null)", () => Parse_WhenReadFromTheBrowser_ShouldKeepOnlyAKnownChoice(null, null)),
            ("""Parse_WhenReadFromTheBrowser_ShouldKeepOnlyAKnownChoice ("-3", null)""", () => Parse_WhenReadFromTheBrowser_ShouldKeepOnlyAKnownChoice("-3", null)),
            ("Due_WhenNothingWasDrawnYet_ShouldDraw", Due_WhenNothingWasDrawnYet_ShouldDraw),
            ("Due_WhenTheChosenDelayHasNotPassed_ShouldWait", Due_WhenTheChosenDelayHasNotPassed_ShouldWait),
            ("Due_WhenTheDelayPassedMinusNetworkJitter_ShouldDraw", Due_WhenTheDelayPassedMinusNetworkJitter_ShouldDraw));

        void Choices_WhenTheServerReadsAtARhythm_ShouldOfferOnlyTheSlowerOnes(int server, int[] expected) =>
            Assert.That(LiveRhythm.Choices(server), Is.EqualTo(expected));

        void Effective_WhenThePersonChose_ShouldNeverGoUnderTheServer(int? chosen, int server, int expected) =>
            Assert.That(LiveRhythm.Effective(chosen, server), Is.EqualTo(expected));

        void Parse_WhenReadFromTheBrowser_ShouldKeepOnlyAKnownChoice(string? text, int? expected) =>
            Assert.That(LiveRhythm.Parse(text), Is.EqualTo(expected));

        void Due_WhenNothingWasDrawnYet_ShouldDraw() =>
            Assert.That(LiveRhythm.Due(null, _Now, 5), Is.True);

        void Due_WhenTheChosenDelayHasNotPassed_ShouldWait() =>
            Assert.That(LiveRhythm.Due(_Now.AddSeconds(-3), _Now, 5), Is.False);

        void Due_WhenTheDelayPassedMinusNetworkJitter_ShouldDraw() =>
            Assert.That(LiveRhythm.Due(_Now.AddSeconds(-2.6), _Now, 3), Is.True);
    }
}
