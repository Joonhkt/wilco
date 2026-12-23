using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Display of a task: type label, row label, short start, duration, message of a failure, count by state.</summary>
[TestFixture]
public sealed class TaskDisplayTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 5, 9, 15, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("TypeLabel_WhenTheTypeIsKnown_ShouldGiveItsFrenchLabel", TypeLabel_WhenTheTypeIsKnown_ShouldGiveItsFrenchLabel),
            ("Merge_WhenTheClusterListStillShowsRunningButTheTrackerSawTheEnd_ShouldTakeTheEnd", Merge_WhenTheClusterListStillShowsRunningButTheTrackerSawTheEnd_ShouldTakeTheEnd),
            ("Merge_WhenProxmoxAlreadyGivesTheEnd_ShouldKeepProxmoxEnd", Merge_WhenProxmoxAlreadyGivesTheEnd_ShouldKeepProxmoxEnd),
            ("Cause_WhenVzdumpFailsWithJobErrors_ShouldGiveTheReasonFromTheLog", Cause_WhenVzdumpFailsWithJobErrors_ShouldGiveTheReasonFromTheLog),
            ("ShortCause_WhenTheStatusIsKnownOrGeneric_ShouldSayItInFrenchOrNothing", ShortCause_WhenTheStatusIsKnownOrGeneric_ShouldSayItInFrenchOrNothing),
            ("Duration_ShouldRunUntilNowForARunningTask", Duration_ShouldRunUntilNowForARunningTask),
            ("NodeServiceText_WhenKnownOrNot_ShouldTranslateOnlyWhatItKnows", NodeServiceText_WhenKnownOrNot_ShouldTranslateOnlyWhatItKnows),
            ("Problem_ShouldGiveTheExitStatusOfAFailedOrWarnedTaskOnly", Problem_ShouldGiveTheExitStatusOfAFailedOrWarnedTaskOnly),
            ("ShortDuration_WhenTheTaskIsFinishedWithoutEndTime_ShouldNotKeepGrowing", ShortDuration_WhenTheTaskIsFinishedWithoutEndTime_ShouldNotKeepGrowing),
            ("JobPill_WhenJobTitleRepeatsTheLine_ShouldOnlySeeTheOperation", JobPill_WhenJobTitleRepeatsTheLine_ShouldOnlySeeTheOperation),
            ("Merge_WhenTheTaskWasLaunchedHere_ShouldKeepWhoLaunchedIt", Merge_WhenTheTaskWasLaunchedHere_ShouldKeepWhoLaunchedIt),
            ("TitleOn_WhenDescriptionStartsWithThePageNode_ShouldDropIt", TitleOn_WhenDescriptionStartsWithThePageNode_ShouldDropIt),
            ("Title_ShouldPreferTheApplicationLabelThenTheTypeLabelThenTheRawType", Title_ShouldPreferTheApplicationLabelThenTheTypeLabelThenTheRawType),
            ("Count_ShouldCountTheTasksByState", Count_ShouldCountTheTasksByState),
            ("Keep_WhenMoreTasksThanTheLimit_ShouldKeepEveryRunningTaskAndTheMostRecentFinishedOnes", Keep_WhenMoreTasksThanTheLimit_ShouldKeepEveryRunningTaskAndTheMostRecentFinishedOnes),
            ("Start_ShouldUseTheDayOfTheGivenZone", Start_ShouldUseTheDayOfTheGivenZone),
            ("IsServiceNoise_WhenAServiceTaskSucceededWithoutTheApplication_ShouldBeHiddenButNeverAFailure", IsServiceNoise_WhenAServiceTaskSucceededWithoutTheApplication_ShouldBeHiddenButNeverAFailure),
            ("MatchesOrigin_WhenAppOrProxmoxIsChosen_ShouldKeepOnlyThatOrigin", MatchesOrigin_WhenAppOrProxmoxIsChosen_ShouldKeepOnlyThatOrigin),
            ("""TypeLabel_WhenTheTypeIsUnknown_ShouldGiveNothing ("unknowntask")""", () => TypeLabel_WhenTheTypeIsUnknown_ShouldGiveNothing("unknowntask")),
            ("""TypeLabel_WhenTheTypeIsUnknown_ShouldGiveNothing ("")""", () => TypeLabel_WhenTheTypeIsUnknown_ShouldGiveNothing("")),
            ("TypeLabel_WhenTheTypeIsUnknown_ShouldGiveNothing (null)", () => TypeLabel_WhenTheTypeIsUnknown_ShouldGiveNothing(null)),
            ("Start_WhenTheTaskStartedToday_ShouldGiveTheTimeOnly", Start_WhenTheTaskStartedToday_ShouldGiveTheTimeOnly),
            ("Start_WhenTheTaskStartedAnotherDay_ShouldGiveTheDayAndTime", Start_WhenTheTaskStartedAnotherDay_ShouldGiveTheDayAndTime),
            ("""Cause_WhenTheLogEnds_ShouldReadTheLastError ("TASK ERROR: migration aborted", "migration aborted")""", () => Cause_WhenTheLogEnds_ShouldReadTheLastError("TASK ERROR: migration aborted", "migration aborted")),
            ("""Cause_WhenTheLogEnds_ShouldReadTheLastError ("INFO: all good", null)""", () => Cause_WhenTheLogEnds_ShouldReadTheLastError("INFO: all good", null)),
            ("""Cause_WhenTheLogEnds_ShouldReadTheLastError ("TASK ERROR: job errors", null)""", () => Cause_WhenTheLogEnds_ShouldReadTheLastError("TASK ERROR: job errors", null)));

        void IsServiceNoise_WhenAServiceTaskSucceededWithoutTheApplication_ShouldBeHiddenButNeverAFailure()
        {
            Assert.That(TaskDisplay.IsServiceNoise("srvreload", null, TaskState.Ok), Is.True);
            Assert.That(TaskDisplay.IsServiceNoise("srvreload", "jules@x", TaskState.Ok), Is.False);
            Assert.That(TaskDisplay.IsServiceNoise("qmstart", null, TaskState.Ok), Is.False);
            Assert.That(TaskDisplay.IsServiceNoise("srvreload", null, TaskState.Error), Is.False, "un échec de service se voit toujours");
            Assert.That(TaskDisplay.IsServiceNoise("srvrestart", null, TaskState.Warning), Is.False);
        }

        void TypeLabel_WhenTheTypeIsKnown_ShouldGiveItsFrenchLabel()
        {
            (string type, string label)[] table =
            [
                ("qmconfig", "Configuration de la VM"),
                ("vzconfig", "Modifier la configuration"),
                ("vzdump", "Sauvegarde"),
                ("backup", "Sauvegarde"),
                ("qmigrate", "Migration"),
                ("vzmigrate", "Migration"),
                ("aptupdate", "Liste des paquets"),
                ("qmsnapshot", "Snapshot"),
                ("cephsetflags", "Flags Ceph"),
                ("cephsetpool", "Modification d'un pool Ceph"),
                ("push_file", "Envoi d'un fichier"),
                ("garbage_collection", "Garbage collection"),
                ("reloadnetworkall", "Rechargement du réseau"),
                ("qmconfig", "Configuration de la VM"),
            ];
            var fautes = new List<string>();
            foreach (var (type, label) in table)
                try { TypeLabel_WhenTheTypeIsKnown_ShouldGiveItsFrenchLabelCas(type, label); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({type}, {label}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Merge_WhenTheClusterListStillShowsRunningButTheTrackerSawTheEnd_ShouldTakeTheEnd()
        {
            // /cluster/tasks rebroadcast late by the node: the row stays "running" while the follow-up read the end on the node.
            var fromProxmox = Task("vzdump") with { StartedAt = _Now.AddMinutes(-50) };
            var tracked = fromProxmox with
            {
                RequestedBy = "amartin@example.com", Description = "Sauvegarder web-01", State = TaskState.Ok, ExitStatus = "OK", EndedAt = _Now.AddMinutes(-47)
            };

            var merged = TaskDisplay.Merge(fromProxmox, tracked);

            Assert.Multiple(() =>
            {
                Assert.That(merged.State, Is.EqualTo(TaskState.Ok));
                Assert.That(merged.EndedAt, Is.EqualTo(_Now.AddMinutes(-47)));
                Assert.That(merged.ExitStatus, Is.EqualTo("OK"));
                Assert.That(merged.Description, Is.EqualTo("Sauvegarder web-01"));
                Assert.That(merged.RequestedBy, Is.EqualTo("amartin@example.com"));
                Assert.That(TaskDisplay.Duration(merged, _Now.AddHours(1)), Is.EqualTo("3 min"), "la durée ne monte plus");
            });
        }

        void Merge_WhenProxmoxAlreadyGivesTheEnd_ShouldKeepProxmoxEnd() =>
            Assert.Multiple(() =>
            {
                var fromProxmox = Task("vzdump") with { State = TaskState.Warning, ExitStatus = "WARNINGS: 1", EndedAt = _Now.AddMinutes(-2) };
                var merged = TaskDisplay.Merge(fromProxmox, fromProxmox with { State = TaskState.Ok, ExitStatus = "OK", EndedAt = _Now, Description = "Sauvegarder" });
                Assert.That((merged.State, merged.ExitStatus, merged.EndedAt, merged.Description),
                    Is.EqualTo((TaskState.Warning, "WARNINGS: 1", (DateTimeOffset?)_Now.AddMinutes(-2), "Sauvegarder")));

                // HA migration: the request is finished at Proxmox, the follow-up still waits for the real migration; the Proxmox state stays.
                var request = Task("hamigrate") with { State = TaskState.Ok, ExitStatus = "OK", EndedAt = _Now };
                Assert.That(TaskDisplay.Merge(request, request with { State = TaskState.Running, ExitStatus = null, EndedAt = null }).State, Is.EqualTo(TaskState.Ok));
                Assert.That(TaskDisplay.Merge(Task("qmigrate"), Task("qmigrate")).State, Is.EqualTo(TaskState.Running), "en cours des deux côtés");
            });

        void Cause_WhenVzdumpFailsWithJobErrors_ShouldGiveTheReasonFromTheLog()
        {
            string[] log =
            [
                "INFO: Starting Backup of VM 106 (qemu)",
                "ERROR: VM 106 qmp command 'backup' failed - backup connect failed: command error: backup owner check failed (bkp@pbs != root@pam)",
                "INFO: aborting backup job",
                "ERROR: Backup of VM 106 failed - VM 106 qmp command 'backup' failed - backup connect failed: command error: backup owner check failed (bkp@pbs != root@pam)",
                "INFO: Backup job finished with errors",
                "TASK ERROR: job errors"
            ];

            Assert.That(TaskDisplay.Cause(log), Is.EqualTo("backup connect failed: command error: backup owner check failed (bkp@pbs != root@pam)"));
        }

        void Duration_ShouldRunUntilNowForARunningTask() =>
            Assert.Multiple(() =>
            {
                Assert.That(TaskDisplay.Duration(Task("qmigrate") with { StartedAt = _Now.AddSeconds(-38) }, _Now), Is.EqualTo("38 s"));
                Assert.That(TaskDisplay.Duration(Task("vzdump") with
                {
                    StartedAt = _Now.AddMinutes(-10), EndedAt = _Now.AddMinutes(-10).AddSeconds(213), State = TaskState.Ok
                }, _Now), Is.EqualTo("3 min"));
                Assert.That(TaskDisplay.Seconds(Task("qmigrate") with { StartedAt = _Now.AddSeconds(-38) }, _Now), Is.EqualTo(38));
                Assert.That(TaskDisplay.Seconds(Task("qmigrate") with { StartedAt = _Now, State = TaskState.Ok }, _Now), Is.Zero, "terminée sans date de fin");
            });

        void NodeServiceText_WhenKnownOrNot_ShouldTranslateOnlyWhatItKnows()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeServiceText.Description("pve-cluster"), Is.EqualTo("Le système de fichiers du cluster Proxmox VE"));
                Assert.That(NodeServiceText.Description("inconnu"), Is.Null);
                Assert.That(NodeServiceText.State("active"), Is.EqualTo("actif"));
                Assert.That(NodeServiceText.State("enabled"), Is.EqualTo("activé"));
                Assert.That(NodeServiceText.State("generated"), Is.EqualTo("generated"));
            });
        }

        void Problem_ShouldGiveTheExitStatusOfAFailedOrWarnedTaskOnly() =>
            Assert.Multiple(() =>
            {
                Assert.That(TaskDisplay.Problem(Task("aptupdate") with { State = TaskState.Error, ExitStatus = "command 'apt-get update' failed: exit code 100" }),
                    Is.EqualTo("command 'apt-get update' failed: exit code 100"));
                Assert.That(TaskDisplay.Problem(Task("vzdump") with { State = TaskState.Warning, ExitStatus = "WARNINGS: 2" }), Is.EqualTo("WARNINGS: 2"));
                Assert.That(TaskDisplay.Problem(Task("vzdump") with { State = TaskState.Ok, ExitStatus = "OK" }), Is.Null);
                Assert.That(TaskDisplay.Problem(Task("vzdump") with { State = TaskState.Error, ExitStatus = " " }), Is.Null);
                Assert.That(TaskDisplay.Problem(Task("vzdump")), Is.Null, "en cours");
            });

        void ShortDuration_WhenTheTaskIsFinishedWithoutEndTime_ShouldNotKeepGrowing() =>
            Assert.Multiple(() =>
            {
                // Finished task without end date (banner, tasks of a VM): it was counted up to now, "48 min" and more.
                var finished = Task("vzdump") with { StartedAt = _Now.AddMinutes(-48), State = TaskState.Ok };
                Assert.That(TaskDisplay.ShortDuration(finished, _Now), Is.EqualTo("0 s"));
                Assert.That(TaskDisplay.ShortDuration(finished with { EndedAt = _Now.AddMinutes(-45) }, _Now.AddHours(2)), Is.EqualTo("3 min"));
                Assert.That(TaskDisplay.ShortDuration(Task("qmigrate") with { StartedAt = _Now.AddSeconds(-38) }, _Now), Is.EqualTo("38 s"), "en cours");
                Assert.That(TaskDisplay.ShortDuration(Task("qmigrate") with { StartedAt = _Now.AddMinutes(-48) }, _Now), Is.EqualTo("48 min"), "en cours");
            });

        void JobPill_WhenJobTitleRepeatsTheLine_ShouldOnlySeeTheOperation()
        {
            var creation = Task("qmcreate") with { TargetName = "vm-x", Description = "Création — vm-x", JobId = "j1", JobTitle = "Nouvelle VM : vm-x" };
            var bulk = Task("qmstart") with { TargetName = "compta2", Description = "Démarrer — compta2", JobId = "j2", JobTitle = "Démarrer : 3 VM" };

            Assert.Multiple(() =>
            {
                Assert.That(TaskDisplay.JobPill(creation), Is.Null, "titre en double : « Voir l'opération »");
                Assert.That(TaskDisplay.JobPill(bulk), Is.EqualTo("Démarrer : 3 VM"), "le job dit ce que la ligne ne dit pas");
                Assert.That(TaskDisplay.JobPill(Task("qmstart")), Is.Null, "hors d'un job");
            });
        }

        void Merge_WhenTheTaskWasLaunchedHere_ShouldKeepWhoLaunchedIt()
        {
            // Bug: the launcher's identifier was lost, the person could not find in Tasks their task on a VM outside their scope.
            var tracked = Task("qmstart") with { RequestedBy = "alice@example.com", RequestedById = "user:alice", Description = "Démarrer web-01", TargetName = "web-01" };

            var merged = TaskDisplay.Merge(Task("qmstart"), tracked);

            Assert.Multiple(() =>
            {
                Assert.That(merged.RequestedById, Is.EqualTo("user:alice"));
                Assert.That(merged.RequestedBy, Is.EqualTo("alice@example.com"));
                Assert.That(merged.TargetName, Is.EqualTo("web-01"), "la fiche du datacenter montre le nom de la VM, pas son n°");
            });
        }

        void TitleOn_WhenDescriptionStartsWithThePageNode_ShouldDropIt()
        {
            var task = Task("srvrestart") with { Description = "pve-node-02 : Redémarrer osd.5" };
            Assert.Multiple(() =>
            {
                Assert.That(TaskDisplay.TitleOn(task, "pve-node-02"), Is.EqualTo("Redémarrer osd.5"));
                Assert.That(TaskDisplay.TitleOn(task, "pve-node-01"), Is.EqualTo("pve-node-02 : Redémarrer osd.5"));
                Assert.That(TaskDisplay.TitleOn(Task("vzdump"), "pve-node-02"), Is.EqualTo("Sauvegarde"));
            });
        }

        void Title_ShouldPreferTheApplicationLabelThenTheTypeLabelThenTheRawType() =>
            Assert.Multiple(() =>
            {
                Assert.That(TaskDisplay.Title(Task("qmigrate") with { Description = "Migration de web-01 vers pve-02" }), Is.EqualTo("Migration de web-01 vers pve-02"));
                Assert.That(TaskDisplay.Title(Task("vzdump")), Is.EqualTo("Sauvegarde"));
                Assert.That(TaskDisplay.Title(Task("customtype")), Is.EqualTo("customtype"));
            });

        void Count_ShouldCountTheTasksByState() =>
            Assert.That(TaskDisplay.Count(
                [
                    Task("a"), Task("b"), Task("c") with { State = TaskState.Ok }, Task("d") with { State = TaskState.Warning },
                    Task("e") with { State = TaskState.Error }, Task("f") with { State = TaskState.Error }
                ]),
                Is.EqualTo(new TaskCounts(2, 1, 1, 2)));

        void Keep_WhenMoreTasksThanTheLimit_ShouldKeepEveryRunningTaskAndTheMostRecentFinishedOnes()
        {
            var oldRunning = Task("vzdump") with { Upid = "UPID:old", State = TaskState.Running, StartedAt = _Now.AddHours(-2) };
            var finished = Enumerable.Range(1, 5).Select(i => Task("qmstart") with { Upid = $"UPID:{i}", State = TaskState.Ok, StartedAt = _Now.AddMinutes(-i) });

            var kept = TaskDisplay.Keep(finished.Append(oldRunning), 3);

            Assert.That(kept.Select(t => t.Upid), Is.EqualTo(new[] { "UPID:1", "UPID:2", "UPID:3", "UPID:old" }), "en cours gardée hors limite, ordre du plus récent");
        }

        void Start_ShouldUseTheDayOfTheGivenZone()
        {
            // 23:30 UTC on the 4th: already the 5th in Paris (UTC+2), like now.
            var paris = TimeZoneInfo.CreateCustomTimeZone("Test+2", TimeSpan.FromHours(2), "Test+2", "Test+2");

            Assert.That(TaskDisplay.Start(new DateTimeOffset(2026, 10, 4, 23, 30, 0, TimeSpan.Zero), _Now, paris), Is.EqualTo("01:30:00"));
        }

        void TypeLabel_WhenTheTypeIsUnknown_ShouldGiveNothing(string? type) =>
            Assert.That(TaskDisplay.TypeLabel(type), Is.Null);

        void Start_WhenTheTaskStartedToday_ShouldGiveTheTimeOnly() =>
            Assert.That(TaskDisplay.Start(_Now.AddMinutes(-1).AddSeconds(-39), _Now, TimeZoneInfo.Utc), Is.EqualTo("09:13:21"));

        void Start_WhenTheTaskStartedAnotherDay_ShouldGiveTheDayAndTime() =>
            Assert.That(TaskDisplay.Start(new DateTimeOffset(2026, 10, 4, 23, 40, 12, TimeSpan.Zero), _Now, TimeZoneInfo.Utc), Is.EqualTo("04/10 23:40"));

        void ShortCause_WhenTheStatusIsKnownOrGeneric_ShouldSayItInFrenchOrNothing() =>
            Assert.Multiple(() =>
            {
                Assert.That(TaskDisplay.ShortCause("can't lock file '/run/lock/qemu-server/lock-114.conf' - got timeout"), Is.EqualTo("disque ou VM verrouillé"));
                Assert.That(TaskDisplay.ShortCause("clock skew detected on block device"), Is.EqualTo("clock skew detected on block device"), "« clock » et « block » ne sont pas un verrou");
                Assert.That(TaskDisplay.ShortCause("job errors"), Is.Null);
                Assert.That(TaskDisplay.ShortCause("VM quit/powerdown failed"), Is.EqualTo("arrêt propre refusé par la VM"), "Santé « Éteindre » : cause en français");
                Assert.That(TaskDisplay.ShortCause("OK"), Is.Null);
                Assert.That(TaskDisplay.ShortCause("exotic failure"), Is.EqualTo("exotic failure"));
                Assert.That(TaskDisplay.ShortCause(new string('x', 200)), Has.Length.EqualTo(81));
                Assert.That(TaskDisplay.ShortCause("KVM virtualisation configured, but not available. Either disable in VM configuration or enable it"),
                    Is.EqualTo("KVM virtualisation configured, but not available. Either disable in VM…"), "coupé au dernier mot entier");
            });

        void Cause_WhenTheLogEnds_ShouldReadTheLastError(string line, string? expected) =>
            Assert.That(TaskDisplay.Cause(["INFO: start", line]), Is.EqualTo(expected));
    }

    private static void TypeLabel_WhenTheTypeIsKnown_ShouldGiveItsFrenchLabelCas(string type, string label) =>
        Assert.That(TaskDisplay.TypeLabel(type), Is.EqualTo(label));

    private static TaskDto Task(string type) => new()
    {
        Upid = $"UPID:pve-01:1:2:3:{type}::root@pam:", DatacenterId = "dc-1", DatacenterName = "Paris DC1", Node = "pve-01", Type = type,
        StartedAt = _Now.AddMinutes(-5)
    };

    // Rule: "Origin" replaces the "From the application" checkbox; the application has a requester, Proxmox does not.
    private static void MatchesOrigin_WhenAppOrProxmoxIsChosen_ShouldKeepOnlyThatOrigin() => Assert.Multiple(() =>
    {
        Assert.That(TaskDisplay.MatchesOrigin(TaskDisplay.OriginApp, "jules@example.org"), Is.True);
        Assert.That(TaskDisplay.MatchesOrigin(TaskDisplay.OriginApp, null), Is.False);
        Assert.That(TaskDisplay.MatchesOrigin(TaskDisplay.OriginProxmox, null), Is.True);
        Assert.That(TaskDisplay.MatchesOrigin(TaskDisplay.OriginProxmox, "jules@example.org"), Is.False);
        Assert.That(TaskDisplay.MatchesOrigin("", null), Is.True);
        Assert.That(TaskDisplay.MatchesOrigin("inconnue", "jules@example.org"), Is.True);
    });
}
