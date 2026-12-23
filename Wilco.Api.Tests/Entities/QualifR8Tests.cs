using Entities.Localization;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     V6A break: identity base retaken after a wilco step of the same operation (rollback that draws a new vmgenid and restores the name,
///     snapshot, write), never after a foreign task; failed restore not counted; start without a window; Backups page
///     never green with VMs to check; "1 VM to check".
/// </summary>
[TestFixture]
public sealed class QualifR8Tests
{
    private static readonly DateTimeOffset _At = new(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);
    private const string OwnRollback = "UPID:pve1:00000001:00000002:6B000000:qmrollback:105:wilco@pve!app:";
    private const string ForeignDestroy = "UPID:pve1:00000003:00000004:6B000010:qmdestroy:105:bob@pve:";
    private const string ForeignCreate = "UPID:pve1:00000005:00000006:6B000020:qmcreate:105:bob@pve:";

    private static GuestIdentity Confirmed(string name, string fingerprint, IReadOnlyList<string>? tasks) =>
        new("dc", 105, name, _At.AddDays(-30), fingerprint) { Kind = "qemu", Digest = "r1|p1", CapturedAt = _At, Tasks = tasks };

    [Test]
    public void Rebaselines_WhenWilcosOwnRollbackFinishedOk_ShouldTakeTheNewBase() =>
        Assert.That(GuestIdentityRules.Rebaselines([], [("qmrollback", "105", OwnRollback, "OK")], [OwnRollback], 105), Is.True);

    [Test]
    public void Rebaselines_WhenAForeignDestroyAndCreateAppearedAfterTheOwnStep_ShouldKeepTheOldBase() =>
        Assert.That(GuestIdentityRules.Rebaselines([], [("qmrollback", "105", OwnRollback, "OK"), ("qmdestroy", "105", ForeignDestroy, "OK"),
            ("qmcreate", "105", ForeignCreate, "OK")], [OwnRollback], 105), Is.False);

    [Test]
    public void Rebaselines_WhenTheOwnTaskFailedIsForAnotherNumberOrTheListIsUnreadable_ShouldKeepTheOldBase() =>
        Assert.Multiple(() =>
        {
            Assert.That(GuestIdentityRules.Rebaselines([], [("qmrollback", "105", OwnRollback, "snapshot 'x' does not exist")], [OwnRollback], 105), Is.False);
            Assert.That(GuestIdentityRules.Rebaselines([], [("qmrollback", "105", OwnRollback, "OK")], [OwnRollback], 106), Is.False, "autre n°");
            Assert.That(GuestIdentityRules.Rebaselines([], null, [OwnRollback], 105), Is.False, "liste illisible");
            Assert.That(GuestIdentityRules.Rebaselines([], [], [], 105), Is.False, "aucune étape de wilco");
        });

    // List unreadable at confirmation: the base is retaken after wilco's write if nothing replaces this number now (CPU then reboot).
    [Test]
    public void Rebaselines_WhenTheListWasUnreadableAtConfirmAndNothingReplacesTheNumber_ShouldTakeTheNewBase() =>
        Assert.Multiple(() =>
        {
            Assert.That(GuestIdentityRules.Rebaselines(null, [("qmconfig", "105", "UPID:pve1:1:1:1:qmconfig:105:wilco@pve:", "OK")], [null], 105), Is.True);
            Assert.That(GuestIdentityRules.Rebaselines(null, [("qmrestore", "105", "UPID:pve1:1:1:1:qmrestore:105:bob@pve:", "OK")], [null], 105), Is.False);
        });

    // Grouped rollback then deletion: before the base is retaken, the new vmgenid and the name of then make "another machine"; after, the same.
    [Test]
    public void Judge_WhenTheBaseIsRetakenAfterWilcosRollback_ShouldBeSameDespiteNewVmgenidAndOldName()
    {
        var confirmed = Confirmed("web-neuf", "net0=BC:24:11:00:00:01;uuid=u1;vmgenid=g1", []);
        var afterRollback = new GuestObservation("web", "qemu", _At.AddDays(-30), "net0=BC:24:11:00:00:01;uuid=u1;vmgenid=g2", "r2|p2");
        var retaken = new GuestIdentity("dc", 105, "web", _At.AddDays(-30), afterRollback.Fingerprint)
            { Kind = "qemu", Digest = afterRollback.Digest, CapturedAt = _At.AddMinutes(1), Tasks = [OwnRollback] };
        Assert.Multiple(() =>
        {
            Assert.That(GuestIdentityRules.Judge(confirmed, afterRollback, false), Is.EqualTo(GuestIdentityVerdict.Different), "base d'avant l'étape");
            Assert.That(GuestIdentityRules.Judge(retaken, afterRollback, false), Is.EqualTo(GuestIdentityVerdict.Same), "base reprise");
        });
    }

    [Test]
    public void ReplacingTasks_WhenARestoreFailed_ShouldNotCountItButARunningOneShould() =>
        Assert.That(GuestIdentityRules.ReplacingTasks(
        [
            ("qmrestore", "105", "F", "unable to restore VM 105 - VM 105 already exists on node 'pve1'"), ("qmrestore", "105", "R", null),
            ("qmrestore", "105", "W", "WARNINGS: 1")
        ], 105), Is.EqualTo(new[] { "R", "W" }));

    [Test]
    public void Proceeds_WhenAMarkerlessGuestIsStartedAfterTheWindow_ShouldPassOnlyForAHarmlessGesture()
    {
        var confirmed = new GuestIdentity("dc", 105, "cron", null) { Kind = "lxc", Digest = "r|d", CapturedAt = _At, Tasks = [] };
        var late = _At.AddSeconds(121);
        var window = TimeSpan.FromSeconds(120);
        Assert.Multiple(() =>
        {
            Assert.That(GuestIdentityRules.Proceeds(GuestIdentityVerdict.Unknown, confirmed, late, window, false, harmless: true), Is.True, "démarrage");
            Assert.That(GuestIdentityRules.Proceeds(GuestIdentityVerdict.Unknown, confirmed, late, window, false), Is.False, "arrêt, migration");
            Assert.That(GuestIdentityRules.Proceeds(GuestIdentityVerdict.Unknown, confirmed, late, window, true, harmless: true), Is.False, "remplacée depuis");
            Assert.That(GuestIdentityRules.Proceeds(GuestIdentityVerdict.Different, confirmed, late, window, false, harmless: true), Is.False);
        });
    }

    private static BackupsReportDto Report(int late, int toCheck) => new()
    {
        Guests = 3, NoBackupHours = 24,
        LateGuests = [.. Enumerable.Range(1, late).Select(i => new BackupLateGuestDto { DatacenterId = "dc", DatacenterName = "dc", Name = $"l{i}" })],
        UncertainOwner = [.. Enumerable.Range(1, toCheck).Select(i => new BackupUncertainGuestDto("dc", "dc", 100 + i, $"u{i}", _At))]
    };

    [Test]
    public void LatePanel_WhenEveryGuestIsToCheck_ShouldBeOrangeWithTheirCountAndNeverSayAllBackedUp()
    {
        var panel = BackupProtectionRules.LatePanel(Report(0, 2));
        Assert.Multiple(() =>
        {
            Assert.That(panel.Tone, Is.EqualTo("warn"));
            Assert.That(panel.Count, Is.EqualTo(2));
            Assert.That(panel.Hint, Does.Contain("à vérifier").And.Not.Contain("Toutes"));
        });
    }

    [Test]
    public void LatePanel_WhenLateOrNothingToCheck_ShouldBeRedWithTheListOrGreenAllBackedUp() =>
        Assert.Multiple(() =>
        {
            Assert.That(BackupProtectionRules.LatePanel(Report(1, 2)), Is.EqualTo(new BackupLatePanel("bad", 1, null)));
            Assert.That(BackupProtectionRules.LatePanel(Report(0, 0)).Tone, Is.EqualTo("ok"));
            Assert.That(BackupProtectionRules.LatePanel(Report(0, 0)).Hint, Does.Contain("Toutes les VM"));
        });

    [Test]
    public void BackupsReportPage_WhenRendered_ShouldTakeItsLatePanelFromTheRule()
    {
        var page = File.ReadAllText(Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Web/Pages/Reports/BackupsReport.razor"));
        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Contain("BackupProtectionRules.LatePanel(r)"));
            Assert.That(page, Does.Not.Contain("Toutes les VM ont une sauvegarde"), "la phrase vient de la règle, jamais en dur à côté des « à vérifier »");
        });
    }

    [Test]
    public void ToCheckText_WhenOneGuestInEnglish_ShouldBeSingular()
    {
        using var scope = new CultureScope(Languages.EnglishCulture);
        Assert.Multiple(() =>
        {
            Assert.That(BackupProtectionRules.ToCheckText(1), Does.StartWith("1 VM to check"));
            Assert.That(BackupProtectionRules.ToCheckText(2), Does.StartWith("2 VMs to check"));
        });
    }
}
