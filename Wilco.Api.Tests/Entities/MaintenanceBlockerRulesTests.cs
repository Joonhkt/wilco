using Entities.Models;
using Entities.Services;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Entities;

/// <summary>Non-migratable VMs of a node maintenance: one reason per scenario, what follows, the possible choices.</summary>
[TestFixture]
public class MaintenanceBlockerRulesTests
{
    private static MaintenanceBlocker Classify(bool migratable = false, string[]? devices = null, string[]? cds = null, bool eject = false, string[]? snapshots = null,
        bool deleteSnapshots = false, bool locked = false, bool noRoom = false) =>
        MaintenanceBlockerRules.Classify(migratable, devices ?? [], cds ?? [], eject, snapshots ?? [], deleteSnapshots, locked, noRoom);

    [Test]
    public void Rules_WhenEachReason_ShouldClassifyAndOfferOnlyPossibleChoices() => Scenarios.Run(
        ("part : aucune raison, aucun choix", () =>
        {
            Assert.That(Classify(migratable: true, devices: ["hostpci0"]), Is.EqualTo(MaintenanceBlocker.None));
            Assert.That(MaintenanceBlockerRules.Choices(MaintenanceBlocker.None, true), Is.Empty);
        }),
        ("périphérique PCI/USB : avant tout, ni CD ni déplacement", () =>
        {
            Assert.That(Classify(devices: ["hostpci0"], cds: ["local:iso/a.iso"], noRoom: true), Is.EqualTo(MaintenanceBlocker.LocalDevice));
            Assert.That(MaintenanceBlockerRules.Choices(MaintenanceBlocker.LocalDevice, true),
                Is.EqualTo(new[] { MaintenanceStuckRules.Shutdown, MaintenanceStuckRules.Ignore }), "nœud qui reste allumé : un seul « Laisser », rien ne bloque");
            Assert.That(MaintenanceBlockerRules.Choices(MaintenanceBlocker.LocalDevice, true, nodeGoesDown: true),
                Is.EqualTo(new[] { MaintenanceStuckRules.Shutdown }));
        }),
        ("CD local : retirer le CD proposé en premier ; choisi, la raison suivante", () =>
        {
            Assert.That(Classify(cds: ["local:iso/a.iso"]), Is.EqualTo(MaintenanceBlocker.LocalCd));
            Assert.That(MaintenanceBlockerRules.Choices(MaintenanceBlocker.LocalCd, false)[0], Is.EqualTo(MaintenanceBlockerRules.Eject));
            Assert.That(Classify(cds: ["local:iso/a.iso"], eject: true, noRoom: true), Is.EqualTo(MaintenanceBlocker.NoRoom));
        }),
        ("snapshot sur disque local : levé par « supprimer les snapshots »", () =>
        {
            Assert.That(Classify(snapshots: ["avant-maj"]), Is.EqualTo(MaintenanceBlocker.Snapshots));
            Assert.That(Classify(snapshots: ["avant-maj"], deleteSnapshots: true, locked: true), Is.EqualTo(MaintenanceBlocker.Locked));
        }),
        ("RAM : déplacer quand même seulement avec un hôte qui la tient", () =>
        {
            Assert.That(Classify(noRoom: true), Is.EqualTo(MaintenanceBlocker.NoRoom));
            Assert.That(MaintenanceBlockerRules.Choices(MaintenanceBlocker.NoRoom, true)[0], Is.EqualTo(MaintenanceStuckRules.Move));
            Assert.That(MaintenanceBlockerRules.Choices(MaintenanceBlocker.NoRoom, false), Does.Not.Contain(MaintenanceStuckRules.Move));
        }),
        ("placement (groupe HA, affinité, nœuds refusés)", () => Assert.That(Classify(), Is.EqualTo(MaintenanceBlocker.Placement))),
        ("suite : rien choisi bloque ; « éteindre toutes » vaut pour celles sans choix", () =>
        {
            var guest = new MaintenanceGuestDto { VmId = 101, Status = "running" };
            Assert.That(MaintenanceBlockerRules.Outcome(guest, false), Is.EqualTo(MaintenanceBlockerOutcome.Blocks));
            Assert.That(MaintenanceBlockerRules.Outcome(guest, true), Is.EqualTo(MaintenanceBlockerOutcome.ShutDown));
            Assert.That(MaintenanceBlockerRules.Outcome(guest with { StayChosen = true }, true), Is.EqualTo(MaintenanceBlockerOutcome.StaysRunning));
            Assert.That(MaintenanceBlockerRules.Outcome(guest with { EjectCd = true }, false), Is.EqualTo(MaintenanceBlockerOutcome.EjectThenMigrate));
        }),
        ("tentée sans choix : « tentée », jamais « bloque »", () =>
        {
            var guest = new MaintenanceGuestDto { VmId = 101, Status = "running", Blocker = MaintenanceBlocker.NoRoom, ForceTarget = "pve-demo2", Tried = true };
            Assert.That(MaintenanceBlockerRules.Outcome(guest, false), Is.EqualTo(MaintenanceBlockerOutcome.Tried));
            Assert.That(MaintenanceBlockerRules.OutcomeText(MaintenanceBlockerOutcome.Tried), Is.Not.EqualTo(MaintenanceBlockerRules.OutcomeText(MaintenanceBlockerOutcome.Blocks)));
            Assert.That(MaintenanceBlockerRules.Outcome(guest with { StayChosen = true }, false), Is.EqualTo(MaintenanceBlockerOutcome.StaysRunning));
            Assert.That(MaintenanceBlockerRules.Outcome(guest, true), Is.EqualTo(MaintenanceBlockerOutcome.ShutDown));
        }),
        ("cycle complet (PO : « Proposer le choix ») : une question, déplacer ou éteindre, jamais « laisser »", () =>
        {
            Assert.That(MaintenanceStuckRules.Asked(true, true, MaintenanceBlocker.NoRoom, "pve-demo2"), Is.True, "nœud qui redémarre : la question");
            Assert.That(MaintenanceStuckRules.Asked(false, true, MaintenanceBlocker.NoRoom, "pve-demo2"), Is.False, "nœud allumé : tentée");
            Assert.That(MaintenanceStuckRules.Asked(true, true, MaintenanceBlocker.NoRoom, null), Is.False, "aucun hôte : éteindre ou bloquer");
            Assert.That(MaintenanceStuckRules.Asked(true, true, MaintenanceBlocker.LocalDevice, "pve-demo2"), Is.False, "la raison n'est pas la RAM");
            var guest = new MaintenanceGuestDto { VmId = 101, Status = "running", Blocker = MaintenanceBlocker.NoRoom, ForceTarget = "pve-demo2", ChoiceAsked = true };
            Assert.That(MaintenanceBlockerRules.Outcome(guest, false), Is.EqualTo(MaintenanceBlockerOutcome.Asked), "rien de choisi : la question, pas « bloque »");
            Assert.That(MaintenanceBlockerRules.OutcomeText(MaintenanceBlockerOutcome.Asked), Does.EndWith("?"));
            Assert.That(MaintenanceBlockerRules.Outcome(guest with { MoveAnyway = true }, false), Is.EqualTo(MaintenanceBlockerOutcome.MovedAnyway));
            Assert.That(MaintenanceBlockerRules.Outcome(guest with { ShutdownChosen = true }, false), Is.EqualTo(MaintenanceBlockerOutcome.ShutDown));
            Assert.That(MaintenanceBlockerRules.Outcome(guest, true), Is.EqualTo(MaintenanceBlockerOutcome.ShutDown), "« éteindre toutes »");
            Assert.That(MaintenanceBlockerRules.Choices(MaintenanceBlocker.NoRoom, true, nodeGoesDown: true),
                Is.EqualTo(new[] { MaintenanceStuckRules.Move, MaintenanceStuckRules.Shutdown }));
        }),
        ("Choices_WhenTheNodeGoesDownAndTheVmHasNoHost_ShouldNotOfferToLeaveIt", () =>
        {
            Assert.That(MaintenanceBlockerRules.Choices(MaintenanceBlocker.Placement, false, nodeGoesDown: true),
                Is.EqualTo(new[] { MaintenanceStuckRules.Shutdown }));
            Assert.That(MaintenanceBlockerRules.Choices(MaintenanceBlocker.LocalCd, false, nodeGoesDown: true), Does.Not.Contain(MaintenanceStuckRules.Ignore));
            Assert.That(MaintenanceBlockerRules.Choices(MaintenanceBlocker.Placement, false), Does.Contain(MaintenanceStuckRules.Ignore), "nœud qui reste allumé");
        }),
        ("Outcome_WhenTheNodeStaysUpAndNothingIsChosen_ShouldSayItStaysNotThatItBlocks", () =>
        {
            // "Evacuate" on pve-demo1, VM without any host: "Blocks the maintenance" and "the maintenance will not
            // start" while "Run" is enabled and the test passes.
            var guest = new MaintenanceGuestDto { VmId = 141051, Status = "running", Blocker = MaintenanceBlocker.NoRoom };
            var outcome = MaintenanceBlockerRules.Outcome(guest, false, nodeGoesDown: false);
            Assert.That(outcome, Is.EqualTo(MaintenanceBlockerOutcome.StaysPartial));
            Assert.That(MaintenanceBlockerRules.OutcomeText(outcome), Is.Not.EqualTo(MaintenanceBlockerRules.OutcomeText(MaintenanceBlockerOutcome.Blocks)));
            Assert.That(MaintenanceFateRules.Pending(outcome), Is.False, "« Tester puis lancer » suit « Lancer » : rien n'attend");
            Assert.That(MaintenanceBlockerRules.Outcome(guest, false), Is.EqualTo(MaintenanceBlockerOutcome.Blocks), "nœud qui descend : elle bloque");
            Assert.That(MaintenanceBlockerRules.Outcome(guest with { StayChosen = true }, false, nodeGoesDown: false), Is.EqualTo(MaintenanceBlockerOutcome.StaysRunning));
            foreach (var blocker in new[] { MaintenanceBlocker.NoRoom, MaintenanceBlocker.Placement, MaintenanceBlocker.LocalDevice, MaintenanceBlocker.LocalCd, MaintenanceBlocker.Locked })
            {
                foreach (var goesDown in new[] { false, true })
                {
                    var choices = MaintenanceBlockerRules.Choices(blocker, hasForceTarget: false, nodeGoesDown: goesDown);
                    Assert.That(choices.Contains(MaintenanceStuckRules.Ignore), Is.EqualTo(!goesDown), $"« Laisser » seulement sur un nœud qui reste allumé ({blocker})");
                }
            }
        }),
        ("choix appliqué : un seul à la fois", () =>
        {
            List<int> eject = [], move = [101], shutdown = [], stay = [], snapshots = [];
            MaintenanceBlockerRules.Apply(MaintenanceBlockerRules.Eject, 101, eject, move, shutdown, stay, snapshots);
            Assert.That((eject, move), Is.EqualTo((new List<int> { 101 }, new List<int>())));
            MaintenanceBlockerRules.Apply(MaintenanceStuckRules.Shutdown, 101, eject, move, shutdown, stay, snapshots);
            Assert.That((eject.Count, shutdown.Count), Is.EqualTo((0, 1)));
            MaintenanceBlockerRules.Apply(MaintenanceBlockerRules.DeleteSnapshots, 101, eject, move, shutdown, stay, snapshots);
            Assert.That((shutdown.Count, snapshots), Is.EqualTo((0, new List<int> { 101 })), "ses snapshots supprimés : elle part, plus éteinte");
            MaintenanceBlockerRules.Apply(MaintenanceStuckRules.Shutdown, 101, eject, move, shutdown, stay, snapshots);
            Assert.That((shutdown.Count, snapshots.Count), Is.EqualTo((1, 0)), "éteinte : ses snapshots sont gardés");
        }),
        ("durée des disques locaux au débit réglé, au moins 1 min", () =>
        {
            Assert.That(MaintenanceBlockerRules.MigrationMinutes(42_000_000_000, 100), Is.EqualTo(7));
            Assert.That(MaintenanceBlockerRules.MigrationMinutes(1, 100), Is.EqualTo(1));
            Assert.That(MaintenanceBlockerRules.MigrationMinutes(0, 100), Is.Zero);
        }),
        ("CD local lu dans local_disks de Proxmox, hors cloud-init", () => Assert.That(MigrationStorageRules.LocalCds(
        [
            new PveLocalDisk { VolId = "local:iso/debian.iso", Cdrom = 1 },
            new PveLocalDisk { VolId = "local-lvm:vm-101-cloudinit", Cdrom = 1 },
            new PveLocalDisk { VolId = "local-lvm:vm-101-disk-0", Size = 10 }
        ]), Is.EqualTo(new[] { "local:iso/debian.iso" }))));
}
