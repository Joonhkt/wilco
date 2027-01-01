using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Its life" of a VM: Proxmox tasks and Wilco operations combined, cut to the life of this VM, timeline milestones.</summary>
[TestFixture]
public sealed class GuestLifeStoryRulesTests
{
    private static readonly DateTimeOffset _T0 = new(2026, 10, 1, 8, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Merge_WhenWilcoOperationAndItsProxmoxTask_ShouldBeOneEventWithWilcoNameAndUpid", Merge_WhenWilcoOperationAndItsProxmoxTask_ShouldBeOneEventWithWilcoNameAndUpid),
            ("Merge_WhenVmIdWasReused_ShouldKeepOnlyThisLife", Merge_WhenVmIdWasReused_ShouldKeepOnlyThisLife),
            ("Merge_WhenAPlannedSnapshotDeletionHasAFollowUp_ShouldKeepOnlyTheLatestStateOfThatSnapshot", Merge_WhenAPlannedSnapshotDeletionHasAFollowUp_ShouldKeepOnlyTheLatestStateOfThatSnapshot),
            ("Merge_WhenHaMigrationOrInternalConsole_ShouldGiveOneMigrationAndNoConsole", Merge_WhenHaMigrationOrInternalConsole_ShouldGiveOneMigrationAndNoConsole),
            ("Merge_WhenNoBirthIsKnown_ShouldUseMetaCtimeOrKeepAllAfterThePreviousDeletion", Merge_WhenNoBirthIsKnown_ShouldUseMetaCtimeOrKeepAllAfterThePreviousDeletion),
            ("Merge_WhenCloneCitesTheNumber_ShouldBeItsCreation", Merge_WhenCloneCitesTheNumber_ShouldBeItsCreation),
            ("Merge_WhenBornOfACloneTaskOfTheSource_ShouldStartWithIt", Merge_WhenBornOfACloneTaskOfTheSource_ShouldStartWithIt),
            ("NameSources_WhenCloneSourceIsKnown_ShouldNameItFromTheJournalThenTheInventory", NameSources_WhenCloneSourceIsKnown_ShouldNameItFromTheJournalThenTheInventory),
            ("HideForeignSources_WhenTheCloneSourceIsNotCovered_ShouldDropItsNumberAndName", HideForeignSources_WhenTheCloneSourceIsNotCovered_ShouldDropItsNumberAndName),
            ("Merge_WhenTheDeletionWasInterrupted_ShouldNotCutTheLife", Merge_WhenTheDeletionWasInterrupted_ShouldNotCutTheLife),
            ("Milestones_WhenManyMigrations_ShouldKeepCreationDeletionAndTheLatest", Milestones_WhenManyMigrations_ShouldKeepCreationDeletionAndTheLatest));

        void Merge_WhenTheDeletionWasInterrupted_ShouldNotCutTheLife()
        {
            var interrupted = Task("qmdestroy", 60) with { State = TaskState.Warning, ExitStatus = TaskExitRules.InterruptedBySignal };

            var story = GuestLifeStoryRules.Merge(104, [Task("qmcreate", 0), interrupted, Task("qmstart", 120)], [], null, false);

            Assert.Multiple(() =>
            {
                Assert.That(story.Entries.Select(e => e.TaskType), Is.EqualTo(new[] { "qmcreate", "qmdestroy", "qmstart" }), "la VM est toujours là, sa vie n'est pas coupée");
                Assert.That(GuestLifeStoryRules.Milestones(story.Entries).Select(e => e.TaskType), Is.EqualTo(new[] { "qmcreate" }));
            });
        }

        void NameSources_WhenCloneSourceIsKnown_ShouldNameItFromTheJournalThenTheInventory()
        {
            var story = new GuestLifeStoryDto([new() { At = _T0, Kind = GuestLifeEntryKind.Creation, Source = "108" }, new() { At = _T0, Kind = GuestLifeEntryKind.Power }], null, null);
            var journal = new[] { Audit(1, AuditActions.Clone, 10, entityId: "108") with { EntityName = "ve1-cli" } };
            var inventory = new Dictionary<string, string> { ["108"] = "autre-vm" };

            Assert.Multiple(() =>
            {
                Assert.That(GuestLifeStoryRules.NameSources(story, journal, inventory).Entries.Select(e => e.SourceName), Is.EqualTo(new[] { "ve1-cli", null }),
                    "le nom noté au clonage l'emporte (le n° a pu resservir)");
                Assert.That(GuestLifeStoryRules.NameSources(story, [], inventory).Entries[0].SourceName, Is.EqualTo("autre-vm"), "sans journal : l'inventaire");
                Assert.That(GuestLifeStoryRules.NameSources(story, [], new Dictionary<string, string>()).Entries[0].SourceName, Is.Null, "inconnue : le n° seul");
            });
        }

        void HideForeignSources_WhenTheCloneSourceIsNotCovered_ShouldDropItsNumberAndName()
        {
            var story = new GuestLifeStoryDto([
                new() { At = _T0, Kind = GuestLifeEntryKind.Creation, Source = "9000", SourceName = "tpl-alma9" },
                new() { At = _T0, Kind = GuestLifeEntryKind.Creation, Source = "108" },
                new() { At = _T0, Kind = GuestLifeEntryKind.Power }], null, null);

            var hidden = GuestLifeStoryRules.HideForeignSources(story, id => id == 108).Entries;

            Assert.That(hidden.Select(e => (e.Source, e.SourceName)), Is.EqualTo(new (string?, string?)[] { (null, null), ("108", null), (null, null) }),
                "compte limité : la source hors de son périmètre n'est ni nommée ni numérotée");
        }

        void Merge_WhenWilcoOperationAndItsProxmoxTask_ShouldBeOneEventWithWilcoNameAndUpid()
        {
            var story = GuestLifeStoryRules.Merge(104,
                [Task("qmcreate", 0), Task("qmstart", 60, "UPID:start"), Task("qmigrate", 120, "UPID:mig", operation: "11111.26A-42")],
                [Audit(1, AuditActions.Start, 60, upid: "UPID:start"), Audit(2, AuditActions.Migrate, 121, details: "pve1 → pve2; online=1", operation: "11111.26A-42"),
                    Audit(3, AuditActions.GuestNotes, 200)],
                null, false);

            Assert.Multiple(() =>
            {
                Assert.That(story.Entries.Select(e => e.Kind), Is.EqualTo(new[]
                {
                    GuestLifeEntryKind.Creation, GuestLifeEntryKind.Power, GuestLifeEntryKind.Migration, GuestLifeEntryKind.Configuration
                }), "4 événements : la tâche et son opération n'en font qu'un");
                var start = story.Entries[1];
                Assert.That((start.Action, start.TaskType, start.Upid, start.By, start.Wilco, start.Proxmox),
                    Is.EqualTo((AuditActions.Start, "qmstart", "UPID:start", "alice@example.com", true, true)), "nom de Wilco et UPID de Proxmox");
                Assert.That((story.Entries[2].Target, story.Entries[2].Operation), Is.EqualTo(("pve2", "26A-42")), "même n° d'opération : réunies");
                Assert.That(story.Entries[3].Wilco && !story.Entries[3].Proxmox, Is.True, "opération sans tâche gardée");
                Assert.That(story.CreatedAt, Is.EqualTo(_T0));
            });
        }

        void Merge_WhenAPlannedSnapshotDeletionHasAFollowUp_ShouldKeepOnlyTheLatestStateOfThatSnapshot()
        {
            string Parts(string key, string snapshot) => global::Entities.Localization.AuditDetail.Of(key, "ct-1", 104, snapshot, "x").ToJson()!;
            AuditEntryDto Plan(long id, string snapshot, int seconds) => Audit(id, AuditActions.Update, seconds) with { DetailParts = Parts("Packages_Auto_Audit_Planned", snapshot) };
            var byHand = Audit(2, AuditActions.SnapshotDelete, 300, details: "snapshot « s1 »");
            var kept = Audit(4, AuditActions.Update, 300) with { DetailParts = Parts("Packages_Auto_Audit_Kept", "s2") };
            var cancelled = Audit(6, AuditActions.Update, 300) with { DetailParts = Parts("Packages_Auto_Audit_Cancelled", "s3") };
            var deleted = Audit(8, AuditActions.SnapshotDelete, 300) with { DetailParts = Parts("Packages_Auto_Audit_Deleted", "s4") };
            var oldHand = Audit(9, AuditActions.SnapshotDelete, 10, details: "snapshot « s5 »");

            var ids = GuestLifeStoryRules.Merge(104, [],
                [Plan(1, "s1", 100), byHand, Plan(3, "s2", 100), kept, Plan(5, "s3", 100), cancelled, Plan(7, "s4", 100), deleted, Plan(10, "s5", 100), oldHand, Plan(11, "s6", 100)],
                null, false).Entries.Select(e => e.AuditId).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(ids, Does.Not.Contain(1L).And.Not.Contain(3L).And.Not.Contain(5L).And.Not.Contain(7L),
                    "supprimé à la main, gardé, annulé ou supprimé automatiquement : la ligne « prévue » s'efface");
                Assert.That(ids, Does.Contain(2L).And.Contain(4L).And.Contain(6L).And.Contain(8L), "le dernier état reste");
                Assert.That(ids, Does.Contain(10L).And.Contain(11L), "une suppression d'avant le plan, ou rien d'autre : le plan reste");
            });
        }

        void Merge_WhenHaMigrationOrInternalConsole_ShouldGiveOneMigrationAndNoConsole()
        {
            var request = Task("hamigrate", 0) with { EndedAt = _T0.AddSeconds(3) };
            var real = Task("qmigrate", 2) with { EndedAt = _T0.AddSeconds(20) };
            var console = Task("termproxy", 30) with { ByApplication = true, State = TaskState.Error };
            var userConsole = Task("termproxy", 40) with { RequestedBy = "alice@example.com", State = TaskState.Error };
            var failedRow = Audit(9, AuditActions.Console, 50) with { Success = false };
            var story = GuestLifeStoryRules.Merge(104, [request, real, console, userConsole], [failedRow], null, gone: false);
            var tasks = HaMigrationTaskRules.Fold([request, real]);

            Assert.Multiple(() =>
            {
                Assert.That(story.Entries.Count(e => e.Kind == GuestLifeEntryKind.Migration), Is.EqualTo(1), "une migration HA, un point");
                Assert.That(story.Entries.Any(e => e.Kind == GuestLifeEntryKind.Console), Is.False, "lecture interne de Wilco et console en échec cachées (V8)");
                Assert.That(tasks.Single(t => t.Type == "hamigrate").EndedAt, Is.EqualTo(_T0.AddSeconds(20)), "durée réelle : 20 s, pas 3 s");
                Assert.That(tasks, Has.Count.EqualTo(2), "la liste des tâches garde la qmigrate");
            });
        }

        void Merge_WhenVmIdWasReused_ShouldKeepOnlyThisLife()
        {
            // Earlier VM 104: started, deleted outside Wilco; the new one: created, started; then deleted in turn.
            TaskDto[] tasks = [Task("qmstart", 0), Task("qmdestroy", 100), Task("qmcreate", 200), Task("qmstart", 300), Task("qmdestroy", 400)];
            AuditEntryDto[] journal = [Audit(1, AuditActions.Reboot, 50), Audit(2, AuditActions.Reboot, 350)];

            var gone = GuestLifeStoryRules.Merge(104, tasks, journal, null, true);
            var live = GuestLifeStoryRules.Merge(104, tasks[..4], journal, null, false);

            Assert.Multiple(() =>
            {
                Assert.That(gone.Entries.Select(e => e.At), Is.EqualTo(new[] { _T0.AddSeconds(200), _T0.AddSeconds(300), _T0.AddSeconds(350), _T0.AddSeconds(400) }),
                    "après la suppression d'avant, jusqu'à la sienne comprise");
                Assert.That(gone.DeletedAt, Is.EqualTo(_T0.AddSeconds(400)));
                Assert.That(live.Entries.Select(e => e.At), Is.EqualTo(new[] { _T0.AddSeconds(200), _T0.AddSeconds(300), _T0.AddSeconds(350) }),
                    "en marche : rien de l'ancienne VM");
                Assert.That(live.DeletedAt, Is.Null);
            });
        }

        void Merge_WhenNoBirthIsKnown_ShouldUseMetaCtimeOrKeepAllAfterThePreviousDeletion()
        {
            // Rotated history: neither qmcreate nor creation in the log; "meta: ctime" gives its birth, an earlier task (vmid reused without trace) is dropped.
            TaskDto[] tasks = [Task("qmstart", 0), Task("vzdump", 4000), Task("qmstart", 5000)];

            var withMeta = GuestLifeStoryRules.Merge(104, tasks, [], _T0.AddSeconds(3600), false);
            var withoutMeta = GuestLifeStoryRules.Merge(104, tasks, [], null, false);

            Assert.Multiple(() =>
            {
                Assert.That(withMeta.Entries.Select(e => (e.Kind, e.At)), Is.EqualTo(new[]
                {
                    (GuestLifeEntryKind.Creation, _T0.AddSeconds(3600)), (GuestLifeEntryKind.Backup, _T0.AddSeconds(4000)), (GuestLifeEntryKind.Power, _T0.AddSeconds(5000))
                }), "création lue dans « meta: ctime », en tête");
                Assert.That(withMeta.Entries[0].Proxmox && withMeta.Entries[0].Upid is null, Is.True);
                Assert.That(withoutMeta.Entries, Has.Count.EqualTo(3), "sans trace : tout reste");
                Assert.That(withoutMeta.CreatedAt, Is.Null);
            });
        }

        void Merge_WhenCloneCitesTheNumber_ShouldBeItsCreation()
        {
            var story = GuestLifeStoryRules.Merge(109, [Task("qmstart", 600, vmId: "109")],
                [Audit(1, AuditActions.Clone, 300, entityId: "100", details: "100 → 109"), Audit(2, AuditActions.Clone, 10, entityId: "100", details: "100 → 110")],
                null, false);

            Assert.Multiple(() =>
            {
                Assert.That(story.Entries.Select(e => (e.Kind, e.At)), Is.EqualTo(new[] { (GuestLifeEntryKind.Creation, _T0.AddSeconds(300)), (GuestLifeEntryKind.Power, _T0.AddSeconds(600)) }),
                    "le clone vers 109 est sa naissance ; celui vers 110 n'est pas à elle");
                Assert.That(story.CreatedAt, Is.EqualTo(_T0.AddSeconds(300)));
            });
        }

        void Merge_WhenBornOfACloneTaskOfTheSource_ShouldStartWithIt()
        {
            var clone = Task("qmclone", 300, "UPID:clone", vmId: "108");
            var journal = new[] { Audit(1, AuditActions.Clone, 301, upid: "UPID:clone", entityId: "108", details: "108 → 141053 « vm1 »"),
                Audit(2, AuditActions.Clone, 100, upid: "UPID:old", entityId: "108", details: "108 → 141053 « avant »") };
            var births = GuestLifeStoryRules.CloneBirths(141053, journal, _T0.AddSeconds(200));
            var story = GuestLifeStoryRules.Merge(141053, [Task("qmstart", 600, vmId: "141053")], journal[..1], _T0.AddSeconds(302), false, [clone]);
            var withoutJournal = GuestLifeStoryRules.Merge(141053, [], [], _T0.AddSeconds(302), false, [clone]);

            Assert.Multiple(() =>
            {
                Assert.That(births.Select(b => b.Upid), Is.EqualTo(new[] { "UPID:clone" }), "le clone d'avant la suppression de l'ancienne VM n'est pas à elle");
                Assert.That(story.Entries.Select(e => (e.Kind, e.Source, e.Upid)), Is.EqualTo(new (GuestLifeEntryKind, string?, string?)[]
                    { (GuestLifeEntryKind.Creation, "108", "UPID:clone"), (GuestLifeEntryKind.Power, null, "UPID:pve1:qmstart:600") }), "une seule naissance, la tâche de la source");
                Assert.That(withoutJournal.Entries.Select(e => (e.Kind, e.Source)), Is.EqualTo(new (GuestLifeEntryKind, string?)[] { (GuestLifeEntryKind.Creation, "108") }),
                    "sans le journal : la tâche du clone suffit");
            });
        }

        void Milestones_WhenManyMigrations_ShouldKeepCreationDeletionAndTheLatest()
        {
            var entries = new List<GuestLifeEntryDto> { new() { At = _T0, Kind = GuestLifeEntryKind.Creation } };
            entries.AddRange(Enumerable.Range(1, 12).Select(i => new GuestLifeEntryDto { At = _T0.AddDays(i), Kind = GuestLifeEntryKind.Migration }));
            entries.Add(new GuestLifeEntryDto { At = _T0.AddDays(13), Kind = GuestLifeEntryKind.Migration, State = TaskState.Error });
            entries.Add(new GuestLifeEntryDto { At = _T0.AddDays(14), Kind = GuestLifeEntryKind.Power });
            entries.Add(new GuestLifeEntryDto { At = _T0.AddDays(20), Kind = GuestLifeEntryKind.Deletion });

            var milestones = GuestLifeStoryRules.Milestones(entries);

            Assert.Multiple(() =>
            {
                Assert.That(milestones, Has.Count.EqualTo(GuestLifeStoryRules.MilestonesShown));
                Assert.That(milestones[0].Kind, Is.EqualTo(GuestLifeEntryKind.Creation));
                Assert.That(milestones[^1].Kind, Is.EqualTo(GuestLifeEntryKind.Deletion));
                Assert.That(milestones.Skip(1).SkipLast(1).Select(e => e.At), Is.EqualTo(Enumerable.Range(7, 6).Select(i => _T0.AddDays(i))),
                    "les migrations réussies les plus récentes ; ni échec ni démarrage");
            });
        }
    }

    [Test]
    public void Pairs_WhenAFailedHaRequestPrecedesItsRetry_ShouldGiveTheMigrationToTheRetry()
    {
        var refused = Task("hamigrate", 0, "UPID:refused") with { State = TaskState.Error, EndedAt = _T0.AddSeconds(1) };
        var retry = Task("hamigrate", 30, "UPID:retry") with { EndedAt = _T0.AddSeconds(32) };
        var real = Task("qmigrate", 33) with { EndedAt = _T0.AddSeconds(60) };

        var pairs = HaMigrationTaskRules.Pairs([refused, retry, real]);

        Assert.Multiple(() =>
        {
            Assert.That(pairs.ContainsKey("UPID:refused"), Is.False, "une demande refusée ne prend pas la migration");
            Assert.That(pairs["UPID:retry"].Upid, Is.EqualTo(real.Upid));
        });
    }

    [Test]
    public void Merge_WhenPackageUpdateLaunchedThenFailed_ShouldNeverShowSucceeded()
    {
        // Launch logged "OK", update failed (repositories unreachable): the carried-over outcome is authoritative for the life.
        var failed = Audit(1, AuditActions.GuestPackages, 60, upid: "LOCAL:bar", operation: "141063.26A-101") with { Success = false, TaskStatus = "dépôts injoignables" };
        var running = Audit(2, AuditActions.GuestPackages, 600, upid: "LOCAL:bar2") with { TaskStatus = nameof(TaskState.Running) };
        var snapshotSameOperation = Task("pctsnapshot", 30, "UPID:snap", operation: "141063.26A-101");

        var alone = GuestLifeStoryRules.Merge(104, [], [failed, running], null, false);
        var merged = GuestLifeStoryRules.Merge(104, [snapshotSameOperation], [failed], null, false);

        Assert.Multiple(() =>
        {
            Assert.That(alone.Entries.Single(e => e.Upid == "LOCAL:bar").State, Is.EqualTo(TaskState.Error), "seule : en échec");
            Assert.That(alone.Entries.Single(e => e.Upid == "LOCAL:bar2").State, Is.EqualTo(TaskState.Running), "issue pas encore reportée : en cours");
            Assert.That(merged.Entries.Single(e => e.Action == AuditActions.GuestPackages).State, Is.EqualTo(TaskState.Error),
                "jointe au snapshot du même n° : jamais « réussie »");
        });
    }

    [Test]
    public void Merge_WhenSnapshotThenFailedPackageUpdateShareOperation_ShouldShowBothWithUpdateFailed()
    {
        // CT ct-test-1: snapshot succeeded then update failed (repositories unreachable), same number: red in the Audit,
        // only a green snapshot in "Its life".
        const string operation = "141063.26A-102";
        var snapshot = Task("vzsnapshot", 30, "UPID:snap", operation: operation);
        var snapshotRow = Audit(1, AuditActions.SnapshotCreate, 30, upid: "UPID:snap", operation: operation);
        var update = Audit(2, AuditActions.GuestPackages, 60, upid: "LOCAL:bar", operation: operation)
            with { EntityType = AuditEntityTypes.Container, Success = false, TaskStatus = "Dépôts injoignables" };

        var story = GuestLifeStoryRules.Merge(104, [snapshot], [snapshotRow, update], null, false);

        Assert.Multiple(() =>
        {
            Assert.That(story.Entries, Has.Count.EqualTo(2), "un geste par ligne");
            Assert.That(story.Entries.Single(e => e.Kind == GuestLifeEntryKind.Snapshot).State, Is.EqualTo(TaskState.Ok));
            var failed = story.Entries.Single(e => e.Action == AuditActions.GuestPackages);
            Assert.That(failed.State, Is.EqualTo(TaskState.Error), "jamais « réussie »");
            Assert.That(failed.Operation, Is.EqualTo(OperationNumber.ShortOf(operation)));
        });
    }

    [Test]
    public void Merge_WhenAuditSucceededButProxmoxTaskFailedSameUpid_ShouldKeepProxmoxError()
    {
        var failed = Task("vzsnapshot", 30, "UPID:snap") with { State = TaskState.Error };
        var row = Audit(1, AuditActions.SnapshotCreate, 30, upid: "UPID:snap");

        var entry = GuestLifeStoryRules.Merge(104, [failed], [row], null, false).Entries.Single();

        Assert.Multiple(() =>
        {
            Assert.That(entry.State, Is.EqualTo(TaskState.Error), "l'état est celui de Proxmox");
            Assert.That(entry.Action, Is.EqualTo(AuditActions.SnapshotCreate), "le journal enrichit");
        });
    }

    [Test]
    public void ActionTitle_WhenPackageUpdate_ShouldBeTheNameOfTheTrayTasksAndAudit()
    {
        // "Package update of x" (banner), "Update" (Tasks), "Packages updated" (Audit, in red for a failure).
        var title = GuestLifeStoryRules.ActionTitle(AuditActions.GuestPackages, AuditEntityTypes.VirtualMachine);
        Assert.Multiple(() =>
        {
            Assert.That(title, Is.EqualTo("Mettre à jour les paquets"));
            Assert.That(GuestLifeStoryRules.ActionTitle(AuditActions.GuestPackages, AuditEntityTypes.Container), Is.EqualTo(title), "conteneur");
            Assert.That(AuditDisplay.ActionLabel(AuditActions.GuestPackages), Is.EqualTo(title), "Audit : jamais un succès écrit pour un échec");
            Assert.That(string.Format(CultureInfo.CurrentCulture, Messages.Packages_Job_Title, "web"), Is.EqualTo(title + " de web"), "bandeau et barre");
        });
    }

    [Test]
    public void WilcoOnlyTasks_WhenPackageUpdateFailedOrRunning_ShouldBeLocalTasksWithTheirOutcome()
    {
        // PO: a failed package update stays in the Tasks tab of the page, with its message.
        var failed = Audit(1, AuditActions.GuestPackages, 60, upid: "LOCAL:bar", operation: "141063.26A-101")
            with { Success = false, TaskStatus = "Dépôts injoignables", DurationMs = 949, CompletedAt = _T0.AddSeconds(240) };
        var running = Audit(2, AuditActions.GuestPackages, 600, upid: "LOCAL:bar2") with { TaskStatus = nameof(TaskState.Running) };
        var noted = Audit(3, AuditActions.GuestNotes, 700);

        var tasks = GuestLifeStoryRules.WilcoOnlyTasks(104, "dc", "DC", [], [failed, running, noted], null);

        Assert.Multiple(() =>
        {
            Assert.That(tasks.Select(t => t.Upid), Is.EqualTo(new[] { "LOCAL:bar", "LOCAL:bar2", GuestLifeStoryRules.WilcoOnlyPrefix + "3" }));
            Assert.That(tasks.All(t => t.IsLocal && t.TargetId == "104" && t.DatacenterId == "dc" && t.ByApplication), Is.True, "ni journal Proxmox, ni arrêt");
            var error = tasks[0];
            Assert.That((error.State, error.ExitStatus, error.OperationNumber, error.RequestedBy), Is.EqualTo((TaskState.Error, "Dépôts injoignables", "141063.26A-101", "alice@example.com")));
            Assert.That(TaskDisplay.Problem(error), Is.EqualTo("Dépôts injoignables"), "message affiché");
            Assert.That(error.EndedAt, Is.EqualTo(_T0.AddSeconds(240)), "fin : l'issue reportée, pas le lancement (949 ms)");
            Assert.That(TaskDisplay.Title(error), Is.EqualTo(GuestLifeStoryRules.ActionTitle(AuditActions.GuestPackages, AuditEntityTypes.VirtualMachine)), "même nom que « Sa vie »");
            Assert.That((tasks[1].State, tasks[1].EndedAt, tasks[1].ExitStatus), Is.EqualTo((TaskState.Running, (DateTimeOffset?)null, (string?)null)), "issue pas encore reportée");
            Assert.That((tasks[2].State, tasks[2].ExitStatus), Is.EqualTo((TaskState.Ok, "OK")));
        });
    }

    [Test]
    public void WilcoOnlyTasks_WhenFollowedGestureEndIsUnknownOrImmediate_ShouldGiveNoEndOrTheCallEnd()
    {
        // "0 s" was shown for a 3 min update; without a carried-over outcome, no end (no duration) rather than a wrong one.
        var unreported = Audit(1, AuditActions.GuestPackages, 60, upid: "LOCAL:bar") with { Success = false, DurationMs = 949 };
        var immediate = Audit(2, AuditActions.GuestNotes, 300) with { DurationMs = 2000 };
        var skewed = Audit(3, AuditActions.GuestPackages, 400, upid: "LOCAL:bar3") with { CompletedAt = _T0.AddSeconds(399), TaskStatus = "OK" };

        var tasks = GuestLifeStoryRules.WilcoOnlyTasks(104, "dc", "DC", [], [unreported, immediate, skewed], null);

        Assert.Multiple(() =>
        {
            Assert.That(tasks[0].EndedAt, Is.Null, "geste suivi sans report : fin inconnue");
            Assert.That(TaskDisplay.HasDuration(tasks[0]), Is.False, "aucune durée affichée, jamais « 0 s »");
            Assert.That(tasks[1].EndedAt, Is.EqualTo(_T0.AddSeconds(302)), "geste immédiat : début et durée de l'appel");
            Assert.That(tasks[2].EndedAt, Is.EqualTo(_T0.AddSeconds(400)), "report noté avant le début : jamais une durée négative");
            Assert.That(TaskDisplay.HasDuration(Task("qmstart", 0) with { State = TaskState.Running }), Is.True, "en cours : durée en direct");
        });
    }

    [Test]
    public void Merge_WhenConsoleOpeningMatchesItsTermproxyTask_ShouldBeOneLineEnrichedWithTheOperation()
    {
        // Two lines per opening (the termproxy task and the "Console" log entry) appeared in "Its life" and the Tasks tab.
        var term = Task("termproxy", 100, "UPID:term") with { ProxmoxUser = "wilco-alice@pve!app" };
        var opening = Audit(1, AuditActions.Console, 102, operation: "11191.26B-42");

        var story = GuestLifeStoryRules.Merge(104, [term], [opening], null, false);
        var tasks = GuestLifeStoryRules.WilcoOnlyTasks(104, "dc", "DC", [term], [opening], null);

        Assert.Multiple(() =>
        {
            Assert.That(story.Entries.Where(e => e.Kind == GuestLifeEntryKind.Console).Select(e => (e.Upid, e.By, e.Operation, e.AuditId)),
                Is.EqualTo(new[] { ((string?)"UPID:term", (string?)"alice@example.com", (string?)"26B-42", (long?)null) }), "une ligne : la tâche, enrichie");
            Assert.That(tasks, Is.Empty, "onglet Tâches : la tâche Proxmox seule");
        });
    }

    [Test]
    public void Merge_WhenConsoleOpeningHasNoTaskOrOnlyAFarOne_ShouldBeDropped()
    {
        var far = Task("vncproxy", 0, "UPID:far");
        var opening = Audit(1, AuditActions.Console, 600, operation: "11191.26B-43");
        var alone = Audit(2, AuditActions.Console, 900);

        var story = GuestLifeStoryRules.Merge(104, [far], [opening, alone], null, false);

        Assert.Multiple(() =>
        {
            Assert.That(story.Entries.Where(e => e.Kind == GuestLifeEntryKind.Console).Select(e => (e.Upid, e.Operation)),
                Is.EqualTo(new[] { ((string?)"UPID:far", (string?)null) }), "trop loin : la tâche reste seule, l'ouverture s'efface");
            Assert.That(story.Entries.Any(e => e.AuditId is not null), Is.False, "jamais de ligne propre de console");
            Assert.That(GuestLifeStoryRules.WilcoOnlyTasks(104, "dc", "DC", [far], [opening, alone], null), Is.Empty);
        });
    }

    [Test]
    public void Merge_WhenConsoleOpenedThroughTheApplicationToken_ShouldShowItsTaskOnlyWhenAPersonOpenedIt()
    {
        // Application token with no person recorded: internal console hidden; an opening in the log gives it back to the person.
        var internalConsole = Task("termproxy", 0, "UPID:internal") with { ByApplication = true };
        var opened = Task("vncproxy", 300, "UPID:opened") with { ByApplication = true };
        var opening = Audit(1, AuditActions.Console, 301);

        var story = GuestLifeStoryRules.Merge(104, [internalConsole, opened], [opening], null, false);

        Assert.That(story.Entries.Where(e => e.Kind == GuestLifeEntryKind.Console).Select(e => (e.Upid, e.By, e.Wilco)),
            Is.EqualTo(new[] { ((string?)"UPID:opened", (string?)"alice@example.com", true) }));
    }

    [Test]
    public void WilcoOnlyTasks_WhenFailedWithoutReportedOutcome_ShouldTakeTheDetailNotTheStateName()
    {
        var failed = Audit(1, AuditActions.GuestPackages, 60, details: "Agent muet") with { Success = false, TaskStatus = nameof(TaskState.Error) };

        Assert.That(GuestLifeStoryRules.WilcoOnlyTasks(104, "dc", "DC", [], [failed], null).Single().ExitStatus, Is.EqualTo("Agent muet"));
    }

    [Test]
    public void WilcoOnlyTasks_WhenRowHasAProxmoxUpidOrIsBeforeTheLastDeletionOrOfAnotherVm_ShouldBeLeftOut()
    {
        var proxmox = Audit(1, AuditActions.SnapshotCreate, 60, upid: "UPID:pve1:snap");
        var before = Audit(2, AuditActions.GuestPackages, 100, upid: "LOCAL:old") with { Success = false };
        var other = Audit(3, AuditActions.GuestPackages, 400, upid: "LOCAL:other", entityId: "105") with { Success = false };
        var after = Audit(4, AuditActions.GuestPackages, 500, upid: "LOCAL:new") with { Success = false };

        var tasks = GuestLifeStoryRules.WilcoOnlyTasks(104, "dc", "DC", [], [proxmox, before, other, after], _T0.AddSeconds(200));

        Assert.That(tasks.Select(t => t.Upid), Is.EqualTo(new[] { "LOCAL:new" }), "UPID Proxmox : sa tâche ; avant la suppression : l'ancienne VM du n°");
    }

    [Test]
    public void WilcoOnlyTasks_WhenTheGestureJoinsAProxmoxTaskOfTheSameOperation_ShouldNotDuplicateIt()
    {
        // Migration without a recorded UPID: joined to its task (same number, same action), as in "Its life"; the update with the same number as the
        // snapshot keeps its line.
        const string operation = "141063.26A-102";
        var migration = Task("qmigrate", 120, "UPID:mig", operation: "11111.26A-42");
        var migrationRow = Audit(1, AuditActions.Migrate, 121, details: "pve1 → pve2; online=1", operation: "11111.26A-42");
        var snapshot = Task("qmsnapshot", 30, "UPID:snap", operation: operation);
        var update = Audit(2, AuditActions.GuestPackages, 60, upid: "LOCAL:bar", operation: operation) with { Success = false, TaskStatus = "Dépôts injoignables" };
        var liveBar = Task("", 60, "LOCAL:bar2");
        var runningUpdate = Audit(3, AuditActions.GuestPackages, 60, upid: "LOCAL:bar2") with { TaskStatus = nameof(TaskState.Running) };

        var tasks = GuestLifeStoryRules.WilcoOnlyTasks(104, "dc", "DC", [migration, snapshot, liveBar], [migrationRow, update, runningUpdate], null);

        Assert.That(tasks.Select(t => t.Upid), Is.EqualTo(new[] { "LOCAL:bar" }), "ni la migration, ni la barre déjà lue en direct");
    }

    [Test]
    public void StateOf_WhenRowSucceededWithoutTask_ShouldBeOk() =>
        Assert.That(GuestLifeStoryRules.StateOf(Audit(1, AuditActions.Reboot, 0)), Is.EqualTo(TaskState.Ok));

    private static TaskDto Task(string type, int seconds, string? upid = null, string? operation = null, string vmId = "104") => new()
    {
        Upid = upid ?? $"UPID:pve1:{type}:{seconds}", DatacenterId = "dc", DatacenterName = "DC", Node = "pve1", Type = type, TargetId = vmId,
        ProxmoxUser = "root@pam", StartedAt = _T0.AddSeconds(seconds), State = TaskState.Ok, OperationNumber = operation
    };

    private static AuditEntryDto Audit(long id, string action, int seconds, string? upid = null, string? details = null, string? operation = null, string entityId = "104") => new()
    {
        Id = id, Timestamp = _T0.AddSeconds(seconds), UserId = "u1", UserEmail = "alice@example.com", Action = action, EntityType = AuditEntityTypes.VirtualMachine,
        EntityId = entityId, DatacenterId = "dc", Details = details, Success = true, Upid = upid, OperationNumber = operation
    };
}
