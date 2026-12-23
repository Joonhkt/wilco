using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>HA change: the page waits for Proxmox to confirm the state before showing it (skewed "HA active" screenshot).</summary>
[TestFixture]
public sealed class HaConfirmationTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 24, 9, 0, 0, TimeSpan.Zero);

    private static HaExpectation Set(HaRequestedState state, string? group = null) =>
        HaConfirmation.ForSet(new HaRequest { State = state, Group = group }, _Now);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("VmSheet_WhenAHaChangeIsWritten_ShouldWaitForProxmoxBeforeShowingTheState", VmSheet_WhenAHaChangeIsWritten_ShouldWaitForProxmoxBeforeShowingTheState),
            ("Confirmed_WhenRemovedFromHa_ShouldWaitUntilTheResourceIsGone", Confirmed_WhenRemovedFromHa_ShouldWaitUntilTheResourceIsGone),
            ("Expired_WhenTheTimeoutIsOver_ShouldBeTrue", Expired_WhenTheTimeoutIsOver_ShouldBeTrue),
            ("Confirmed_WhenTheOldStateIsStillRead_ShouldWait", Confirmed_WhenTheOldStateIsStillRead_ShouldWait),
            ("Confirmed_WhenTheRequestedStateIsRead_ShouldConfirm", Confirmed_WhenTheRequestedStateIsRead_ShouldConfirm),
            ("""Confirmed_WhenTheStateIsOnItsWay_ShouldWait ("request_stop")""", () => Confirmed_WhenTheStateIsOnItsWay_ShouldWait("request_stop")),
            ("""Confirmed_WhenTheStateIsOnItsWay_ShouldWait ("migrate")""", () => Confirmed_WhenTheStateIsOnItsWay_ShouldWait("migrate")),
            ("""Confirmed_WhenTheStateIsOnItsWay_ShouldWait ("freeze")""", () => Confirmed_WhenTheStateIsOnItsWay_ShouldWait("freeze")),
            ("Confirmed_WhenTheStateIsOnItsWay_ShouldWait (null)", () => Confirmed_WhenTheStateIsOnItsWay_ShouldWait(null)),
            ("Confirmed_WhenProxmoxAnswersWithAnError_ShouldStopWaitingAndShowIt", Confirmed_WhenProxmoxAnswersWithAnError_ShouldStopWaitingAndShowIt),
            ("Confirmed_WhenAddedToHaButNotManagedYet_ShouldWait", Confirmed_WhenAddedToHaButNotManagedYet_ShouldWait),
            ("""Confirmed_WhenTheGroupWasAsked_ShouldWaitForIt (null, "", true)""", () => Confirmed_WhenTheGroupWasAsked_ShouldWaitForIt(null, "", true)),
            ("""Confirmed_WhenTheGroupWasAsked_ShouldWaitForIt ("g1", "g1", true)""", () => Confirmed_WhenTheGroupWasAsked_ShouldWaitForIt("g1", "g1", true)),
            ("""Confirmed_WhenTheGroupWasAsked_ShouldWaitForIt ("g1", "g2", false)""", () => Confirmed_WhenTheGroupWasAsked_ShouldWaitForIt("g1", "g2", false)),
            ("""Confirmed_WhenTheGroupWasAsked_ShouldWaitForIt ("g1", null, false)""", () => Confirmed_WhenTheGroupWasAsked_ShouldWaitForIt("g1", null, false)),
            ("""Confirmed_WhenTheGroupWasAsked_ShouldWaitForIt ("", null, true)""", () => Confirmed_WhenTheGroupWasAsked_ShouldWaitForIt("", null, true)),
            ("""Confirmed_WhenTheGroupWasAsked_ShouldWaitForIt ("", "g2", false)""", () => Confirmed_WhenTheGroupWasAsked_ShouldWaitForIt("", "g2", false)),
            ("Timeout_WhenThePeriodIsKnown_ShouldBe15ReadingsAtLeast30Seconds (2, 30)", () => Timeout_WhenThePeriodIsKnown_ShouldBe15ReadingsAtLeast30Seconds(2, 30)),
            ("Timeout_WhenThePeriodIsKnown_ShouldBe15ReadingsAtLeast30Seconds (1, 30)", () => Timeout_WhenThePeriodIsKnown_ShouldBe15ReadingsAtLeast30Seconds(1, 30)),
            ("Timeout_WhenThePeriodIsKnown_ShouldBe15ReadingsAtLeast30Seconds (10, 150)", () => Timeout_WhenThePeriodIsKnown_ShouldBe15ReadingsAtLeast30Seconds(10, 150)),
            ("Timeout_WhenThePeriodIsKnown_ShouldBe15ReadingsAtLeast30Seconds (0, 30)", () => Timeout_WhenThePeriodIsKnown_ShouldBe15ReadingsAtLeast30Seconds(0, 30)));

        void VmSheet_WhenAHaChangeIsWritten_ShouldWaitForProxmoxBeforeShowingTheState()
        {
            var detail = Source("Wilco.Web", "Pages", "Vms", "VmDetail.razor");
            var summary = Source("Wilco.Web", "Pages", "Vms", "GuestSummaryTab.razor");
            var dialog = Source("Wilco.Web", "Pages", "Vms", "GuestHaDialog.razor");

            Assert.Multiple(() =>
            {
                // The dialog gives what it requested; the page reads the state again until confirmed, the tile says "running".
                Assert.That(dialog, Does.Contain("HaConfirmation.ForSet").And.Contain("HaConfirmation.ForRemove").And.Contain("OnApplied.InvokeAsync"));
                Assert.That(detail, Does.Contain("HaConfirmation.Confirmed").And.Contain("HaConfirmation.Expired").And.Contain("HaPending=\"_HaPending is not null\""));
                Assert.That(summary, Does.Contain("HA en cours").And.Contain("<LoadingSpinner"));
            });
        }

        void Confirmed_WhenRemovedFromHa_ShouldWaitUntilTheResourceIsGone()
        {
            var removal = HaConfirmation.ForRemove(_Now);
            Assert.Multiple(() =>
            {
                Assert.That(HaConfirmation.Confirmed(removal, true, "started", null), Is.False);
                Assert.That(HaConfirmation.Confirmed(removal, true, null, null), Is.False);
                Assert.That(HaConfirmation.Confirmed(removal, false, "started", null), Is.False);
                Assert.That(HaConfirmation.Confirmed(removal, false, null, null), Is.True);
            });
        }

        void Expired_WhenTheTimeoutIsOver_ShouldBeTrue()
        {
            var expected = Set(HaRequestedState.Started);
            Assert.Multiple(() =>
            {
                Assert.That(HaConfirmation.Expired(expected, _Now.AddSeconds(29), 2), Is.False);
                Assert.That(HaConfirmation.Expired(expected, _Now.AddSeconds(30), 2), Is.True);
            });
        }

        void Confirmed_WhenTheOldStateIsStillRead_ShouldWait() =>
            Assert.That(HaConfirmation.Confirmed(Set(HaRequestedState.Stopped), true, "started", null), Is.False);

        void Confirmed_WhenTheRequestedStateIsRead_ShouldConfirm() =>
            Assert.That(HaConfirmation.Confirmed(Set(HaRequestedState.Stopped), true, "stopped", null), Is.True);

        void Confirmed_WhenTheStateIsOnItsWay_ShouldWait(string? state) =>
            Assert.That(HaConfirmation.Confirmed(Set(HaRequestedState.Stopped), true, state, null), Is.False);

        void Confirmed_WhenProxmoxAnswersWithAnError_ShouldStopWaitingAndShowIt() =>
            Assert.That(HaConfirmation.Confirmed(Set(HaRequestedState.Started), true, "error", null), Is.True);

        void Confirmed_WhenAddedToHaButNotManagedYet_ShouldWait() =>
            Assert.That(HaConfirmation.Confirmed(Set(HaRequestedState.Started), false, null, null), Is.False);

        void Confirmed_WhenTheGroupWasAsked_ShouldWaitForIt(string? asked, string? read, bool expected) =>
            Assert.That(HaConfirmation.Confirmed(Set(HaRequestedState.Started, asked), true, "started", read), Is.EqualTo(expected));

        void Timeout_WhenThePeriodIsKnown_ShouldBe15ReadingsAtLeast30Seconds(int poll, int seconds) =>
            Assert.That(HaConfirmation.Timeout(poll), Is.EqualTo(TimeSpan.FromSeconds(seconds)));
    }

    private static string Source(params string[] parts) => ReadSource(Path.Combine([RepositoryRoot(), .. parts]));
}
