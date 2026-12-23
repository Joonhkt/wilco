using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Presence of Ceph: "Ceph unreadable" is never "no Ceph", and the Ceph guards hold as long as it is unreadable (pure core).</summary>
[TestFixture]
public sealed class CephPresenceRulesTests
{
    private static QuorumDto Quorum() => new() { Nodes = 3, OnlineNodes = 3, QDevice = QDeviceState.Absent, NodeLossBreaksQuorum = false };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Of_WhenTheReadFailed_ShouldBeUnreadableNotAbsent", Of_WhenTheReadFailed_ShouldBeUnreadableNotAbsent),
            ("DownGuard_WhenCephUnreadableAndNotWaived_ShouldBlockSayingUnreadable", DownGuard_WhenCephUnreadableAndNotWaived_ShouldBlockSayingUnreadable),
            ("Line_WhenAReasonIsGiven_ShouldSayUnreadableNeverNoCeph", Line_WhenAReasonIsGiven_ShouldSayUnreadableNeverNoCeph),
            ("DownGuard_WhenCephUnreadableAndWaived_ShouldOnlyWeighTheQuorum", DownGuard_WhenCephUnreadableAndWaived_ShouldOnlyWeighTheQuorum),
            ("Of_WhenSeenPresentThenReadFails_ShouldBeUnreadable", Of_WhenSeenPresentThenReadFails_ShouldBeUnreadable),
            ("Of_WhenSeenPresentThenNoNodeAnswersCeph_ShouldStayUnreadable", Of_WhenSeenPresentThenNoNodeAnswersCeph_ShouldStayUnreadable),
            ("Of_WhenAbsenceIsProven_ShouldBeAbsent", Of_WhenAbsenceIsProven_ShouldBeAbsent),
            ("Of_WhenCephAnswers_ShouldBePresent", Of_WhenCephAnswers_ShouldBePresent),
            ("Guarded_WhenPresenceAndChoiceGiven_ShouldKeepGuardsUnlessAbsentOrWaived (CephPresence.Present, false, true)", () => Guarded_WhenPresenceAndChoiceGiven_ShouldKeepGuardsUnlessAbsentOrWaived(CephPresence.Present, false, true)),
            ("Guarded_WhenPresenceAndChoiceGiven_ShouldKeepGuardsUnlessAbsentOrWaived (CephPresence.Present, true, true)", () => Guarded_WhenPresenceAndChoiceGiven_ShouldKeepGuardsUnlessAbsentOrWaived(CephPresence.Present, true, true)),
            ("Guarded_WhenPresenceAndChoiceGiven_ShouldKeepGuardsUnlessAbsentOrWaived (CephPresence.Unreadable, false, true)", () => Guarded_WhenPresenceAndChoiceGiven_ShouldKeepGuardsUnlessAbsentOrWaived(CephPresence.Unreadable, false, true)),
            ("Guarded_WhenPresenceAndChoiceGiven_ShouldKeepGuardsUnlessAbsentOrWaived (CephPresence.Unreadable, true, false)", () => Guarded_WhenPresenceAndChoiceGiven_ShouldKeepGuardsUnlessAbsentOrWaived(CephPresence.Unreadable, true, false)),
            ("Guarded_WhenPresenceAndChoiceGiven_ShouldKeepGuardsUnlessAbsentOrWaived (CephPresence.Absent, false, false)", () => Guarded_WhenPresenceAndChoiceGiven_ShouldKeepGuardsUnlessAbsentOrWaived(CephPresence.Absent, false, false)),
            ("After_WhenCephWasUnreadableAndTheNextReadSaysAbsent_ShouldStayUnreadable", After_WhenCephWasUnreadableAndTheNextReadSaysAbsent_ShouldStayUnreadable),
            ("After_WhenCephWasUnreadableAndTheNextReadAnswers_ShouldBePresent", After_WhenCephWasUnreadableAndTheNextReadAnswers_ShouldBePresent),
            ("After_WhenNothingWasReadBeforeAndCephIsAbsent_ShouldBeAbsent", After_WhenNothingWasReadBeforeAndCephIsAbsent_ShouldBeAbsent),
            ("Choices_WhenAsked_ShouldOfferRetryContinueAndStop", Choices_WhenAsked_ShouldOfferRetryContinueAndStop));

        void Of_WhenTheReadFailed_ShouldBeUnreadableNotAbsent()
        {
            var presence = CephPresenceRules.Of(installed: false, error: "got timeout", seenPresent: false);

            Assert.That(presence, Is.EqualTo(CephPresence.Unreadable));
            Assert.That(presence, Is.Not.EqualTo(CephPresence.Absent));
        }

        void DownGuard_WhenCephUnreadableAndNotWaived_ShouldBlockSayingUnreadable()
        {
            var (status, message) = MaintenancePlanner.DownGuard("n1", Quorum(), CephPresenceRules.Guarded(CephPresence.Unreadable, waived: false), null, "got timeout");

            Assert.That(status, Is.EqualTo(MaintenanceCheckStatus.Blocking));
            Assert.That(message, Does.Contain("got timeout"));
        }

        void Line_WhenAReasonIsGiven_ShouldSayUnreadableNeverNoCeph()
        {
            var line = CephPresenceRules.Line("got timeout");

            Assert.That(line, Does.Contain("got timeout"));
            Assert.That(line, Does.Not.Contain("Pas de Ceph").And.Not.Contain("No Ceph"));
        }

        void DownGuard_WhenCephUnreadableAndWaived_ShouldOnlyWeighTheQuorum()
        {
            var (status, _) = MaintenancePlanner.DownGuard("n1", Quorum(), CephPresenceRules.Guarded(CephPresence.Unreadable, waived: true), null, "got timeout");

            Assert.That(status, Is.Not.EqualTo(MaintenanceCheckStatus.Blocking));
        }

        void Of_WhenSeenPresentThenReadFails_ShouldBeUnreadable() =>
            Assert.That(CephPresenceRules.Of(installed: false, error: "got timeout", seenPresent: true), Is.EqualTo(CephPresence.Unreadable));

        void Of_WhenSeenPresentThenNoNodeAnswersCeph_ShouldStayUnreadable() =>
            Assert.That(CephPresenceRules.Of(installed: false, error: null, seenPresent: true), Is.EqualTo(CephPresence.Unreadable));

        void Of_WhenAbsenceIsProven_ShouldBeAbsent() =>
            Assert.That(CephPresenceRules.Of(installed: false, error: null, seenPresent: false), Is.EqualTo(CephPresence.Absent));

        void Of_WhenCephAnswers_ShouldBePresent() =>
            Assert.That(CephPresenceRules.Of(installed: true, error: null, seenPresent: false), Is.EqualTo(CephPresence.Present));

        void Guarded_WhenPresenceAndChoiceGiven_ShouldKeepGuardsUnlessAbsentOrWaived(CephPresence presence, bool waived, bool expected) =>
            Assert.That(CephPresenceRules.Guarded(presence, waived), Is.EqualTo(expected));

        void After_WhenCephWasUnreadableAndTheNextReadSaysAbsent_ShouldStayUnreadable() =>
            Assert.That(CephPresenceRules.After(CephPresence.Unreadable, installed: false, error: null, seenPresent: false), Is.EqualTo(CephPresence.Unreadable));

        void After_WhenCephWasUnreadableAndTheNextReadAnswers_ShouldBePresent() =>
            Assert.That(CephPresenceRules.After(CephPresence.Unreadable, installed: true, error: null, seenPresent: false), Is.EqualTo(CephPresence.Present));

        void After_WhenNothingWasReadBeforeAndCephIsAbsent_ShouldBeAbsent() =>
            Assert.That(CephPresenceRules.After(CephPresence.Absent, installed: false, error: null, seenPresent: false), Is.EqualTo(CephPresence.Absent));

        void Choices_WhenAsked_ShouldOfferRetryContinueAndStop() =>
            Assert.That(CephPresenceRules.Choices().Select(c => c.Id), Is.EqualTo(new[] { CephPresenceRules.Retry, CephPresenceRules.Continue, CephPresenceRules.Stop }));
    }
}
