using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Prepared inventory links (?preset=, buttons of a datacenter's page): VMs ticked, panel open, banner.</summary>
[TestFixture]
public sealed class InventoryPresetRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 15, 8, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Resolve_WhenBackupFailed_ShouldCheckOnlyVmsWhoseLastNightBackupFailed", Resolve_WhenBackupFailed_ShouldCheckOnlyVmsWhoseLastNightBackupFailed),
            ("Resolve_WhenBackupMissing_ShouldFollowTheHealthRule", Resolve_WhenBackupMissing_ShouldFollowTheHealthRule),
            ("Resolve_WhenHa_ShouldOpenTheHaPanelOnTheActionAndFilterTheView (InventoryPresetRules.HaAdd, BulkHaAction.Add, false)", () => Resolve_WhenHa_ShouldOpenTheHaPanelOnTheActionAndFilterTheView(InventoryPresetRules.HaAdd, BulkHaAction.Add, false)),
            ("Resolve_WhenHa_ShouldOpenTheHaPanelOnTheActionAndFilterTheView (InventoryPresetRules.HaRemove, BulkHaAction.Remove, true)", () => Resolve_WhenHa_ShouldOpenTheHaPanelOnTheActionAndFilterTheView(InventoryPresetRules.HaRemove, BulkHaAction.Remove, true)),
            ("Resolve_WhenNoFailureLastNight_ShouldCheckNothingAndSaySo", Resolve_WhenNoFailureLastNight_ShouldCheckNothingAndSaySo),
            ("Resolve_WhenBackupsUnreadable_ShouldOpenThePanelWithoutCheckingAnything", Resolve_WhenBackupsUnreadable_ShouldOpenThePanelWithoutCheckingAnything),
            ("Resolve_WhenBackup_ShouldOpenTheBackupPanelWithNothingChecked", Resolve_WhenBackup_ShouldOpenTheBackupPanelWithNothingChecked),
            ("Resolve_WhenBackupFailedWithOneVm_ShouldSayItShortly", Resolve_WhenBackupFailedWithOneVm_ShouldSayItShortly),
            ("Resolve_WhenUnknownName_ShouldReturnNull (null)", () => Resolve_WhenUnknownName_ShouldReturnNull(null)),
            ("""Resolve_WhenUnknownName_ShouldReturnNull ("")""", () => Resolve_WhenUnknownName_ShouldReturnNull("")),
            ("""Resolve_WhenUnknownName_ShouldReturnNull ("inconnu")""", () => Resolve_WhenUnknownName_ShouldReturnNull("inconnu")),
            ("NeedsBackups_ShouldBeTrueOnlyForBackupStateLinks (InventoryPresetRules.BackupFailed, true)", () => NeedsBackups_ShouldBeTrueOnlyForBackupStateLinks(InventoryPresetRules.BackupFailed, true)),
            ("NeedsBackups_ShouldBeTrueOnlyForBackupStateLinks (InventoryPresetRules.BackupMissing, true)", () => NeedsBackups_ShouldBeTrueOnlyForBackupStateLinks(InventoryPresetRules.BackupMissing, true)),
            ("NeedsBackups_ShouldBeTrueOnlyForBackupStateLinks (InventoryPresetRules.Backup, false)", () => NeedsBackups_ShouldBeTrueOnlyForBackupStateLinks(InventoryPresetRules.Backup, false)),
            ("NeedsBackups_ShouldBeTrueOnlyForBackupStateLinks (InventoryPresetRules.HaAdd, false)", () => NeedsBackups_ShouldBeTrueOnlyForBackupStateLinks(InventoryPresetRules.HaAdd, false)));

        void Resolve_WhenBackupFailed_ShouldCheckOnlyVmsWhoseLastNightBackupFailed()
        {
            GuestSummary[] guests = [Vm(100), Vm(101), Vm(102), Vm(103), Vm(104, template: true), Vm(105, running: false)];
            var backups = Backups(
                Status(100, done: _Now.AddDays(-1), failed: _Now.AddHours(-6)),
                Status(101, done: _Now.AddHours(-5), failed: _Now.AddHours(-30)),
                Status(102, done: null, failed: _Now.AddHours(-2)),
                Status(103, done: _Now.AddDays(-3), failed: _Now.AddHours(-30)),
                Status(104, done: null, failed: _Now.AddHours(-1)),
                Status(105, done: null, failed: _Now.AddHours(-1)));

            var preset = Resolve(InventoryPresetRules.BackupFailed, guests, backups)!;

            Assert.Multiple(() =>
            {
                Assert.That(preset.Panel, Is.EqualTo(InventoryPresetPanel.Backup));
                Assert.That(preset.VmIds, Is.EqualTo(new[] { 100, 102, 105 }), "échec de moins de 24 h, plus récent que la dernière réussite ; ni template");
                Assert.That(preset.Banner, Is.EqualTo("3 VM dont la sauvegarde de cette nuit a échoué."));
            });
        }

        void Resolve_WhenBackupMissing_ShouldFollowTheHealthRule()
        {
            GuestSummary[] guests =
            [
                Vm(100), Vm(101), Vm(102), Vm(103, running: false), Vm(104, tags: ["nobackup"]), Vm(105, tags: ["labo"]), Vm(106, template: true)
            ];
            var backups = Backups(Status(100, done: _Now.AddDays(-8), failed: null), Status(101, done: _Now.AddDays(-2), failed: null));

            var preset = Resolve(InventoryPresetRules.BackupMissing, guests, backups)!;

            Assert.Multiple(() =>
            {
                Assert.That(preset.VmIds, Is.EqualTo(new[] { 100, 102 }), "en marche, rien depuis 7 jours ; ni arrêtée, ni nobackup, ni labo, ni template");
                Assert.That(preset.Banner, Is.EqualTo("2 VM en marche sans sauvegarde depuis 7 jours."));
                Assert.That(preset.Panel, Is.EqualTo(InventoryPresetPanel.Backup));
            });
        }

        void Resolve_WhenHa_ShouldOpenTheHaPanelOnTheActionAndFilterTheView(string name, BulkHaAction action, bool underHa)
        {
            var preset = Resolve(name, [Vm(100)])!;

            Assert.Multiple(() =>
            {
                Assert.That(preset.Panel, Is.EqualTo(InventoryPresetPanel.Ha));
                Assert.That(preset.HaAction, Is.EqualTo(action));
                Assert.That(preset.UnderHa, Is.EqualTo(underHa));
                Assert.That(preset.VmIds, Is.Null);
            });
        }

        void Resolve_WhenNoFailureLastNight_ShouldCheckNothingAndSaySo()
        {
            var preset = Resolve(InventoryPresetRules.BackupFailed, [Vm(100)], Backups(Status(100, done: _Now.AddHours(-4), failed: null)))!;

            Assert.Multiple(() =>
            {
                Assert.That(preset.VmIds, Is.Empty);
                Assert.That(preset.Banner, Is.EqualTo("Aucune sauvegarde de cette nuit en échec."));
            });
        }

        void Resolve_WhenBackupsUnreadable_ShouldOpenThePanelWithoutCheckingAnything()
        {
            var preset = Resolve(InventoryPresetRules.BackupMissing, [Vm(100)], new DatacenterBackupsDto { Error = "PBS injoignable" })!;

            Assert.Multiple(() =>
            {
                Assert.That(preset.VmIds, Is.Null);
                Assert.That(preset.Banner, Is.EqualTo("Sauvegardes illisibles, rien de coché : PBS injoignable"));
            });
        }

        void Resolve_WhenBackup_ShouldOpenTheBackupPanelWithNothingChecked()
        {
            var preset = Resolve(InventoryPresetRules.Backup, [Vm(100)]);

            Assert.That(preset, Is.EqualTo(new InventoryPreset(InventoryPresetPanel.Backup, null, null, null, "Cochez les VM à sauvegarder.")));
        }

        void Resolve_WhenBackupFailedWithOneVm_ShouldSayItShortly()
        {
            var preset = Resolve(InventoryPresetRules.BackupFailed, [Vm(100)], Backups(Status(100, done: null, failed: _Now.AddHours(-3))))!;

            Assert.That(preset.Banner, Is.EqualTo("1 VM dont la sauvegarde de cette nuit a échoué."));
        }

        void Resolve_WhenUnknownName_ShouldReturnNull(string? name) =>
            Assert.That(Resolve(name, [Vm(100)]), Is.Null);

        void NeedsBackups_ShouldBeTrueOnlyForBackupStateLinks(string name, bool expected) =>
            Assert.That(InventoryPresetRules.NeedsBackups(name), Is.EqualTo(expected));
    }

    private static InventoryPreset? Resolve(string? name, IReadOnlyList<GuestSummary> guests, DatacenterBackupsDto? backups = null) =>
        InventoryPresetRules.Resolve(name, guests, backups, _Now, nightHours: 24, maxAgeDays: 7);

    private static DatacenterBackupsDto Backups(params GuestBackupStatusDto[] statuses) => new() { Guests = statuses };

    private static GuestBackupStatusDto Status(int vmId, DateTimeOffset? done, DateTimeOffset? failed) =>
        new() { VmId = vmId, LastBackup = done, LastFailure = failed };

    private static GuestSummary Vm(int id, bool running = true, bool template = false, string[]? tags = null) => new()
    {
        DatacenterId = "dc", DatacenterName = "DC", VmId = id, Name = $"vm{id}", Node = "pve1", Status = running ? "running" : "stopped",
        IsTemplate = template, Tags = tags ?? []
    };
}
