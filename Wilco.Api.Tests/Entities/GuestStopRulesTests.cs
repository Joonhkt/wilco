using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class GuestStopRulesTests
{
    private static readonly (int attempt, int attempts, GuestStopMove expected)[] Next_WhenAttemptsAreCounted_ShouldStopCleanThenForcedThenAskAPersonCases =
    [
        (1, 3, GuestStopMove.Clean),
        (2, 3, GuestStopMove.Clean),
        (3, 3, GuestStopMove.Forced),
        (4, 3, GuestStopMove.AskPerson),
        (1, 2, GuestStopMove.Clean),
        (2, 2, GuestStopMove.Forced),
        (3, 2, GuestStopMove.AskPerson),
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Next_WhenAttemptsAreCounted_ShouldStopCleanThenForcedThenAskAPerson", Next_WhenAttemptsAreCounted_ShouldStopCleanThenForcedThenAskAPerson),
            ("SkippedText_WhenNoUpdateInTheMaintenance_ShouldNotSpeakOfTheUpdate", SkippedText_WhenNoUpdateInTheMaintenance_ShouldNotSpeakOfTheUpdate),
            ("Next_WhenTheSettingIsBelowTwo_ShouldStillTryCleanOnceThenForced", Next_WhenTheSettingIsBelowTwo_ShouldStillTryCleanOnceThenForced),
            ("StopChoices_WhenTheForcedStopWasOrWasNotTried_ShouldOfferForceOnlyIfNotTried (true, new[] { GuestStopRules.Retry, GuestStopRules.LeaveRunning })", () => StopChoices_WhenTheForcedStopWasOrWasNotTried_ShouldOfferForceOnlyIfNotTried(true, new[] { GuestStopRules.Retry, GuestStopRules.LeaveRunning })),
            ("StopChoices_WhenTheForcedStopWasOrWasNotTried_ShouldOfferForceOnlyIfNotTried (false, new[] { GuestStopRules.Retry, GuestStopRules.ForceStop, GuestStopRules.LeaveRunning })", () => StopChoices_WhenTheForcedStopWasOrWasNotTried_ShouldOfferForceOnlyIfNotTried(false, new[] { GuestStopRules.Retry, GuestStopRules.ForceStop, GuestStopRules.LeaveRunning })),
            ("BusyNodeChoices_WhenTheNodeIsPlacedInTheMaintenance_ShouldOfferTheRightChoices (true, true, new[] { Migrate, Force, Skip, Stop })", () => BusyNodeChoices_WhenTheNodeIsPlacedInTheMaintenance_ShouldOfferTheRightChoices(true, true, new[] { Migrate, Force, Skip, Stop })),
            ("BusyNodeChoices_WhenTheNodeIsPlacedInTheMaintenance_ShouldOfferTheRightChoices (false, true, new[] { Migrate, Force, Stop })", () => BusyNodeChoices_WhenTheNodeIsPlacedInTheMaintenance_ShouldOfferTheRightChoices(false, true, new[] { Migrate, Force, Stop })),
            ("BusyNodeChoices_WhenTheNodeIsPlacedInTheMaintenance_ShouldOfferTheRightChoices (true, false, new[] { Force, Skip, Stop })", () => BusyNodeChoices_WhenTheNodeIsPlacedInTheMaintenance_ShouldOfferTheRightChoices(true, false, new[] { Force, Skip, Stop })),
            ("BusyNodeChoices_WhenTheNodeIsPlacedInTheMaintenance_ShouldOfferTheRightChoices (false, false, new[] { Force, Stop })", () => BusyNodeChoices_WhenTheNodeIsPlacedInTheMaintenance_ShouldOfferTheRightChoices(false, false, new[] { Force, Stop })));

        void Next_WhenAttemptsAreCounted_ShouldStopCleanThenForcedThenAskAPerson()
        {
            var fautes = new List<string>();
            foreach (var (attempt, attempts, expected) in Next_WhenAttemptsAreCounted_ShouldStopCleanThenForcedThenAskAPersonCases)
            {
                try { Check(attempt, attempts, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({attempt}, {attempts}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(int attempt, int attempts, GuestStopMove expected)
            {
                Assert.That(GuestStopRules.Next(attempt, attempts), Is.EqualTo(expected));
            }
        }

        void SkippedText_WhenNoUpdateInTheMaintenance_ShouldNotSpeakOfTheUpdate() =>
            Assert.Multiple(() =>
            {
                Assert.That(GuestStopRules.SkippedText("pve2", withUpdate: false), Does.Contain("pve2").And.Not.Contain("mis à jour"));
                Assert.That(GuestStopRules.SkippedText("pve2", withUpdate: true), Does.Contain("non mis à jour"));
            });

        void Next_WhenTheSettingIsBelowTwo_ShouldStillTryCleanOnceThenForced() =>
            Assert.That(new[] { GuestStopRules.Next(1, 1), GuestStopRules.Next(2, 1), GuestStopRules.Next(3, 1) },
                Is.EqualTo(new[] { GuestStopMove.Clean, GuestStopMove.Forced, GuestStopMove.AskPerson }));

        void StopChoices_WhenTheForcedStopWasOrWasNotTried_ShouldOfferForceOnlyIfNotTried(bool forcedTried, string[] expected) =>
            Assert.That(GuestStopRules.StopChoices(forcedTried).Select(c => c.Id), Is.EqualTo(expected));

        void BusyNodeChoices_WhenTheNodeIsPlacedInTheMaintenance_ShouldOfferTheRightChoices(bool hasNextNode, bool canMigrate, string[] expected) =>
            Assert.That(GuestStopRules.BusyNodeChoices(hasNextNode, canMigrate).Select(c => c.Id), Is.EqualTo(expected));
    }

    private const string Force = GuestStopRules.ForceStop;
    private const string Skip = GuestStopRules.SkipNode;
    private const string Stop = GuestStopRules.StopMaintenance;
    private const string Migrate = GuestStopRules.RetryMigration;
}
