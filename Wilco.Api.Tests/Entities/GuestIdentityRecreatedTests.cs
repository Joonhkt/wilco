using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Identity: a deletion or creation of the number finished since the confirmation makes another machine, even recreated identically;
///     refusal of a machine without a marker after the window: it states the delay and offers to confirm again.
/// </summary>
[TestFixture]
public sealed class GuestIdentityRecreatedTests
{
    private static readonly DateTimeOffset _At = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);
    private const string Destroy = "UPID:pve2:00000001:00000002:6B000001:vzdestroy:105:root@pam:";
    private const string Restore = "UPID:pve2:00000001:00000002:6B000002:vzrestore:105:root@pam:";

    private static GuestIdentity Confirmed(string? fingerprint) =>
        new("dc", 105, "web", null, fingerprint) { Kind = "lxc", Digest = "aa|d1", CapturedAt = _At, Tasks = [] };

    private static readonly GuestObservation _Identical = new("web", "lxc", null, "net0=BC:24:11:00:00:01", "aa|d1");

    [Test]
    public void Judge_WhenADestroyTaskEndedSinceTheConfirmationAndTheMachineIsIdentical_ShouldBeDifferent()
    {
        var confirmed = Confirmed("net0=BC:24:11:00:00:01");
        var recreating = GuestIdentityRules.RecreatingTasks([("vzdestroy", "105", Destroy, "OK"), ("vzrestore", "105", Restore, "OK")], 105);
        var recreated = GuestIdentityRules.RecreatedSince(confirmed.Tasks, recreating);
        var replaced = GuestIdentityRules.ReplacedSince(confirmed.Tasks, [Destroy, Restore]);

        Assert.Multiple(() =>
        {
            Assert.That(recreating, Is.EqualTo(new[] { Destroy }), "seules création et suppression comptent ici");
            Assert.That(GuestIdentityRules.Judge(confirmed, _Identical, replaced, recreated), Is.EqualTo(GuestIdentityVerdict.Different));
            Assert.That(GuestIdentityRules.RefusalMessage(confirmed, _Identical, GuestIdentityVerdict.Different, replaced, null, recreated),
                Does.Contain(Messages.GuestIdentity_Diff_Recreated));
        });
    }

    [Test]
    public void RecreatedSince_WhenTheDestroyFailedOrWasAlreadyListedOrAListIsUnreadable_ShouldBeFalse() =>
        Assert.Multiple(() =>
        {
            // Failed deletion: the machine remained, rerunning its deletion stays possible.
            Assert.That(GuestIdentityRules.RecreatingTasks([("vzdestroy", "105", Destroy, "unable to destroy: locked")], 105), Is.Empty);
            Assert.That(GuestIdentityRules.RecreatingTasks([("vzdestroy", "105", Destroy, null)], 105), Is.Empty, "tâche encore en cours");
            Assert.That(GuestIdentityRules.RecreatingTasks([("qmcreate", "106", Destroy, "OK")], 105), Is.Empty, "autre n°");
            Assert.That(GuestIdentityRules.RecreatingTasks([("qmcreate", "105", Destroy, "WARNINGS: 1")], 105), Has.Count.EqualTo(1));
            Assert.That(GuestIdentityRules.RecreatedSince([Destroy], [Destroy]), Is.False, "déjà là à la confirmation");
            Assert.That(GuestIdentityRules.RecreatedSince(null, [Destroy]), Is.False);
            Assert.That(GuestIdentityRules.RecreatedSince([], null), Is.False);
            Assert.That(GuestIdentityRules.Judge(Confirmed("net0=BC:24:11:00:00:01"), _Identical, false, false), Is.EqualTo(GuestIdentityVerdict.Same));
        });

    [Test]
    public void Proceeds_WhenNoMarkerAndTheGestureIsHarmless_ShouldGoAfterTheWindowOnlyWithAReadableTaskList()
    {
        var confirmed = Confirmed(null);
        var late = _At.AddMinutes(30);
        var window = TimeSpan.FromSeconds(120);
        Assert.Multiple(() =>
        {
            Assert.That(GuestIdentityRules.Proceeds(GuestIdentityVerdict.Unknown, confirmed, late, window, false, harmless: true), Is.True,
                "arrêt de maintenance : même nom, même type, aucune tâche qui remplace le n°");
            Assert.That(GuestIdentityRules.Proceeds(GuestIdentityVerdict.Unknown, confirmed, late, window, true, harmless: true), Is.False,
                "tâche vue ou liste illisible : refus");
            Assert.That(GuestIdentityRules.Proceeds(GuestIdentityVerdict.Unknown, confirmed, late, window, false), Is.False,
                "geste qui efface : la fenêtre de 120 s reste");
            Assert.That(GuestIdentityRules.Proceeds(GuestIdentityVerdict.Different, confirmed, late, window, false, harmless: true), Is.False);
        });
    }

    [Test]
    public void Proceeds_WhenConfirmedByAClickAndTheTaskListIsUnreadable_ShouldGoOnlyWithinTheWindowFromTheClick()
    {
        var clicked = Confirmed(null) with { Tasks = null };
        var window = TimeSpan.FromSeconds(120);
        Assert.Multiple(() =>
        {
            Assert.That(GuestIdentityRules.Proceeds(GuestIdentityVerdict.Unknown, clicked, _At.AddSeconds(3), window, true, true, clickedUnread: true),
                Is.True, "« Forcer l'arrêt » du nœud non vide : le clic vaut confirmation");
            Assert.That(GuestIdentityRules.Proceeds(GuestIdentityVerdict.Unknown, clicked, _At.AddMinutes(5), window, true, true, clickedUnread: true),
                Is.False, "hors de la fenêtre comptée depuis le clic");
            Assert.That(GuestIdentityRules.Proceeds(GuestIdentityVerdict.Unknown, clicked, _At.AddSeconds(3), window, true, true), Is.False,
                "sans clic : liste illisible, refus gardé");
        });
    }

    [Test]
    public void RefusalMessage_WhenNoMarkerAndTheWindowPassed_ShouldSayTheDelayAndToConfirmAgain()
    {
        var confirmed = Confirmed(null);
        var now = _Identical with { Fingerprint = null };
        var waited = _At.AddMinutes(5);
        var window = TimeSpan.FromSeconds(120);

        Assert.Multiple(() =>
        {
            Assert.That(GuestIdentityRules.Proceeds(GuestIdentityVerdict.Unknown, confirmed, waited, window, false), Is.False, "côté sûr gardé");
            Assert.That(GuestIdentityRules.RefusalMessage(confirmed, now, GuestIdentityVerdict.Unknown, false, window),
                Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.GuestIdentity_NoMarkerLate, 105, "web", 120)));
            Assert.That(Messages.GuestIdentity_NoMarkerLate, Does.Contain("{2} s").And.Contain("Confirmez à nouveau"));
        });
    }
}
