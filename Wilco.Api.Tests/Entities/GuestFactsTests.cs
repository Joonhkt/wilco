using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class GuestFactsTests
{
    private static readonly (string? status, string expected)[] StatusLabel_WhenStatusGiven_ShouldBeFrenchCases =
    [
        ("running", "en marche"),
        ("stopped", "arrêtée"),
        ("paused", "en pause"),
        ("suspended", "suspendue"),
        ("prelaunch", "prelaunch"),
        (null, "inconnu"),
        ("unknown", "inconnu"),
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("StatusLabel_WhenStatusGiven_ShouldBeFrench", StatusLabel_WhenStatusGiven_ShouldBeFrench),
            ("HaLabel_WhenStateGiven_ShouldBeFrench", HaLabel_WhenStateGiven_ShouldBeFrench),
            ("HaRestartsOnFailure_WhenRequestedStateIsStopped_ShouldBeFalse", HaRestartsOnFailure_WhenRequestedStateIsStopped_ShouldBeFalse),
            ("LockLabel_WhenLockGiven_ShouldDescribeIt", LockLabel_WhenLockGiven_ShouldDescribeIt),
            ("Tone_WhenStatusAndLockGiven_ShouldPreferTheLock", Tone_WhenStatusAndLockGiven_ShouldPreferTheLock),
            ("EffectiveStatus_WhenQmpStatusIsPaused_ShouldBePaused", EffectiveStatus_WhenQmpStatusIsPaused_ShouldBePaused),
            ("Uptime_WhenSecondsGiven_ShouldWriteBothUnitsSideBySide", Uptime_WhenSecondsGiven_ShouldWriteBothUnitsSideBySide),
            ("DataDisks_WhenConfigMixesDisksAndTechnicalVolumes_ShouldCountOnlyDataDisks", DataDisks_WhenConfigMixesDisksAndTechnicalVolumes_ShouldCountOnlyDataDisks),
            ("DataDisks_WhenSizeIsUnreadable_ShouldCountTheDiskWithoutSize", DataDisks_WhenSizeIsUnreadable_ShouldCountTheDiskWithoutSize),
            ("DataDisks_WhenNoDisk_ShouldBeZero", DataDisks_WhenNoDisk_ShouldBeZero));

        void StatusLabel_WhenStatusGiven_ShouldBeFrench()
        {
            var fautes = new List<string>();
            foreach (var (status, expected) in StatusLabel_WhenStatusGiven_ShouldBeFrenchCases)
            {
                try { Check(status, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({status}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
            // CSV export of nodes: the on-screen words, not "online".
            Assert.That((GuestFacts.NodeStatusLabel("online"), GuestFacts.NodeStatusLabel("offline"), GuestFacts.NodeStatusLabel("running")), Is.EqualTo(("en ligne", "hors ligne", "en marche")));
            Assert.That(ClipboardText.TaskStateText(TaskState.Error), Is.Not.EqualTo("Error"));

            void Check(string? status, string expected)
            {
                Assert.That(GuestFacts.StatusLabel(status), Is.EqualTo(expected));
            }
        }

        void HaLabel_WhenStateGiven_ShouldBeFrench()
        {
            var fautes = new List<string>();
            foreach (var (state, expected) in HaLabel_WhenStateGiven_ShouldBeFrenchCases)
            {
                try { Check(state, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({state}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? state, string expected)
            {
                Assert.That(GuestFacts.HaLabel(state), Is.EqualTo(expected));
            }
        }

        void HaRestartsOnFailure_WhenRequestedStateIsStopped_ShouldBeFalse()
        {
            Assert.That(GuestFacts.HaRestartsOnFailure("started"), Is.True);
            Assert.That(GuestFacts.HaRestartsOnFailure(null), Is.True);
            Assert.That(new[] { "stopped", "request_stop", "ignored", "disabled" }.Any(GuestFacts.HaRestartsOnFailure), Is.False);
        }

        void LockLabel_WhenLockGiven_ShouldDescribeIt()
        {
            var fautes = new List<string>();
            foreach (var (lockName, expected) in LockLabel_WhenLockGiven_ShouldDescribeItCases)
            {
                try { Check(lockName, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({lockName}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? lockName, string? expected)
            {
                Assert.That(GuestFacts.LockLabel(lockName), Is.EqualTo(expected));
            }
        }

        void Tone_WhenStatusAndLockGiven_ShouldPreferTheLock()
        {
            var fautes = new List<string>();
            foreach (var (status, lockName, expected) in Tone_WhenStatusAndLockGiven_ShouldPreferTheLockCases)
            {
                try { Check(status, lockName, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({status}, {lockName}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string status, string? lockName, GuestTone expected)
            {
                Assert.That(GuestFacts.Tone(status, lockName), Is.EqualTo(expected));
            }
        }

        void EffectiveStatus_WhenQmpStatusIsPaused_ShouldBePaused()
        {
            var fautes = new List<string>();
            foreach (var (status, qmpStatus, expected) in EffectiveStatus_WhenQmpStatusIsPaused_ShouldBePausedCases)
            {
                try { Check(status, qmpStatus, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({status}, {qmpStatus}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? status, string? qmpStatus, string? expected)
            {
                Assert.That(GuestFacts.EffectiveStatus(status, qmpStatus), Is.EqualTo(expected));
            }
        }

        void Uptime_WhenSecondsGiven_ShouldWriteBothUnitsSideBySide()
        {
            var fautes = new List<string>();
            foreach (var (seconds, expected) in Uptime_WhenSecondsGiven_ShouldWriteBothUnitsSideBySideCases)
            {
                try { Check(seconds, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({seconds}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(long seconds, string expected)
            {
                Assert.That(DisplayFormat.Uptime(seconds), Is.EqualTo(expected));
            }
        }

        void DataDisks_WhenConfigMixesDisksAndTechnicalVolumes_ShouldCountOnlyDataDisks()
        {
            GuestDisk[] disks =
            [
                new() { Key = "scsi0", SizeBytes = 120L << 30 },
                new() { Key = "scsi1", SizeBytes = 80L << 30 },
                new() { Key = "efidisk0", SizeBytes = 4L << 20, IsEfiOrTpm = true },
                new() { Key = "ide2", IsCdrom = true },
                new() { Key = "ide0", SizeBytes = 4L << 20, IsCloudInit = true },
                new() { Key = "unused0", SizeBytes = 10L << 30, IsUnused = true }
            ];

            Assert.That(GuestFacts.DataDisks(disks), Is.EqualTo((2, 200L << 30)));
        }

        void DataDisks_WhenSizeIsUnreadable_ShouldCountTheDiskWithoutSize() =>
            Assert.That(GuestFacts.DataDisks([new GuestDisk { Key = "virtio0" }]), Is.EqualTo((1, 0L)));

        void DataDisks_WhenNoDisk_ShouldBeZero() => Assert.That(GuestFacts.DataDisks([]), Is.EqualTo((0, 0L)));
    }

    private static readonly (string? state, string expected)[] HaLabel_WhenStateGiven_ShouldBeFrenchCases =
    [
        ("started", "HA active"),
        ("stopped", "HA arrêtée"),
        ("ignored", "HA ignorée"),
        ("migrate", "HA en migration"),
        ("freeze", "HA freeze"),
        (null, "HA"),
    ];

    private static readonly (string? lockName, string? expected)[] LockLabel_WhenLockGiven_ShouldDescribeItCases =
    [
        (null, null),
        ("", null),
        ("migrate", "migration en cours"),
        ("backup", "sauvegarde en cours"),
        ("rollback", "snapshot en cours"),
        ("clone", "copie en cours"),
        ("suspending", "verrou suspending"),
    ];

    private static readonly (string status, string? lockName, GuestTone expected)[] Tone_WhenStatusAndLockGiven_ShouldPreferTheLockCases =
    [
        ("running", null, GuestTone.Running),
        ("stopped", null, GuestTone.Stopped),
        ("paused", null, GuestTone.Paused),
        ("suspended", "", GuestTone.Paused),
        ("unknown", null, GuestTone.Stopped),
        ("running", "backup", GuestTone.Busy),
    ];

    private static readonly (string? status, string? qmpStatus, string? expected)[] EffectiveStatus_WhenQmpStatusIsPaused_ShouldBePausedCases =
    [
        ("running", "paused", "paused"),
        ("running", "suspended", "paused"),
        // A live copy that waits for its end: listed as running, it does not run.
        ("running", "inmigrate", "inmigrate"),
        ("running", "running", "running"),
        ("running", null, "running"),
        ("stopped", "stopped", "stopped"),
        (null, null, null),
    ];

    private static readonly (long seconds, string expected)[] Uptime_WhenSecondsGiven_ShouldWriteBothUnitsSideBySideCases =
    [
        (0L, "—"),
        (-5L, "—"),
        (20L, "20 s"),
        (59L, "59 s"),
        (3900L, "1h05"),
        (3628800L, "42j"),
        (59L * 60, "59 min"),
        (3 * 3600L + 7 * 60, "3h07"),
        (21 * 86400L + 4 * 3600 + 59 * 60, "21j 4h59"),
    ];
}
