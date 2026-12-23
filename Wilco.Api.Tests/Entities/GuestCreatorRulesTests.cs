using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Reports › Vulnerabilities, "My VMs": a VM's creator is read from the audit log (New VM, Clone, Lab, Restore), never guessed.</summary>
[TestFixture]
public sealed class GuestCreatorRulesTests
{
    private static GuestCreationRow Row(long id, string action, string user, string entity, string? details = null, string dc = "paris") =>
        new(id, action, user, dc, entity, details);

    private static readonly (string action, string entity, string? details, int? expected)[] CreatedVmId_ShouldReadTheNewVmOfACreationOnlyCases =
    [
        (AuditActions.VmCreate, "130", null, 130),
        (AuditActions.Clone, "100", "100 → 130 « copie »; complet vers local-lvm; nœud=pve1", 130),
        (AuditActions.Restore, "130", "archive=pbs:backup/vm/100; nouvelle machine=130; nœud=pve1; nom=copie", 130),
        (AuditActions.Restore, "100", "archive=pbs:backup/vm/100; start=False", null),
        (AuditActions.Clone, "100", null, null),
        (AuditActions.Destroy, "130", "VM 130; disques purgés", null),
        (AuditActions.Start, "130", null, null),
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("CreatedBy_WhenAVmWasDeletedThenReusedByAnotherPerson_ShouldNoLongerBeTheFirstOnes", CreatedBy_WhenAVmWasDeletedThenReusedByAnotherPerson_ShouldNoLongerBeTheFirstOnes),
            ("CreatedVmId_ShouldReadTheNewVmOfACreationOnly", CreatedVmId_ShouldReadTheNewVmOfACreationOnly),
            ("CreatedBy_WhenSeveralPeopleCreatedVms_ShouldKeepOnlyTheCallersAndTheirLabClones", CreatedBy_WhenSeveralPeopleCreatedVms_ShouldKeepOnlyTheCallersAndTheirLabClones),
            ("CreatedBy_WhenTheSameNumberIsInAnotherDatacenter_ShouldNotMixThem", CreatedBy_WhenTheSameNumberIsInAnotherDatacenter_ShouldNotMixThem),
            ("SinceCreation_WhenTheNumberHeldAnOlderVm_ShouldKeepOnlyThePointsOfThisVm", SinceCreation_WhenTheNumberHeldAnOlderVm_ShouldKeepOnlyThePointsOfThisVm),
            ("PeakCache_WhenTheNumberIsBornAgainOrATemplate_ShouldNotShowTheOldVmPeaks", PeakCache_WhenTheNumberIsBornAgainOrATemplate_ShouldNotShowTheOldVmPeaks),
            ("CreationCache_WhenTheSameVmIsReadAgain_ShouldNotReadItsCreationButAReusedNumberAfterQmdestroyShould",
                () => CreationCache_WhenTheSameVmIsReadAgain_ShouldNotReadItsCreationButAReusedNumberAfterQmdestroyShould().GetAwaiter().GetResult()));

        // "Max 24 h" of the new VM 141053 and of template 108 = those of the earlier VM with the same number.
        static void PeakCache_WhenTheNumberIsBornAgainOrATemplate_ShouldNotShowTheOldVmPeaks()
        {
            var readAt = DateTimeOffset.UtcNow.AddMinutes(-5);
            var clock = new Support.ManualTimeProvider(readAt.AddMinutes(5));
            var settings = NSubstitute.Substitute.For<Wilco.Api.Services.ISettingsService>();
            NSubstitute.SubstituteExtensions.Returns(settings.GetInteger(global::Entities.Settings.InterfaceSettings.PeakHours), 24L);
            var creations = new Wilco.Api.Proxmox.GuestCreationCache(clock);
            var cache = new Wilco.Api.Services.UsagePeakCache(settings, clock, creations);
            UsageSample[] old = [new(readAt.AddHours(-2).ToUnixTimeSeconds(), 0.9, 1)];
            var history = new Wilco.Api.Services.GuestHistory(old, old);
            cache.Set("dc", new Wilco.Api.Services.DatacenterHistory(readAt, new Dictionary<string, Wilco.Api.Services.NodeHistory>(),
                new Dictionary<string, IReadOnlyList<UsageSample>>(), new Dictionary<int, Wilco.Api.Services.GuestHistory>
                {
                    [108] = history, [141053] = history, [200] = history, [201] = history, [300] = history
                }));
            cache.ForgetGuest("dc", 141053);
            cache.Seen("dc", [(200, "qmdestroy", "OK", readAt.AddMinutes(1), readAt.AddMinutes(2)), (300, "qmdestroy", "OK", readAt.AddHours(-3), readAt.AddHours(-3))]);
            creations.Fill("dc", 201, readAt.AddMinutes(3), readAt.AddMinutes(4));
            GuestSummary Guest(int id, bool template = false) => new()
            {
                DatacenterId = "dc", DatacenterName = "DC", VmId = id, Name = $"vm{id}", Node = "pve1", IsTemplate = template, Status = template ? "stopped" : global::Entities.Constants.GuestStatuses.Running
            };
            var peaks = cache.Guests("dc", [Guest(108, template: true), Guest(141053), Guest(200), Guest(201), Guest(300)]).ToDictionary(g => g.VmId, g => g.CpuPeak);

            Assert.That(peaks, Is.EqualTo(new Dictionary<int, double?> { [108] = null, [141053] = null, [200] = null, [201] = null, [300] = 0.9 }),
                "modèle, clone lancé par Wilco, n° supprimé après la lecture, VM née après la lecture : aucun ; 300 (supprimée avant) : le sien");
            Assert.That(GuestCreationRules.PeaksOutdated(readAt, "qmcreate", null, readAt.AddMinutes(1), null), Is.False, "création encore en cours");
        }

        // Performance: the creation of a VM does not change, read once; a birth of the number seen in the tasks makes it be read again.
        static async Task CreationCache_WhenTheSameVmIsReadAgain_ShouldNotReadItsCreationButAReusedNumberAfterQmdestroyShould()
        {
            var born = new DateTimeOffset(2026, 11, 1, 8, 0, 0, TimeSpan.Zero);
            var clock = new Support.ManualTimeProvider(born.AddDays(1));
            var cache = new Wilco.Api.Proxmox.GuestCreationCache(clock);
            var reads = 0;
            var current = new GuestCreation(born, born);
            Task<GuestCreation> Read(CancellationToken _)
            {
                reads++;
                return Task.FromResult(current);
            }

            await cache.GetAsync("paris", 141, Read, CancellationToken.None);
            await cache.GetAsync("paris", 141, Read, CancellationToken.None);
            var afterSecond = reads;
            // Tasks already counted (original creation), of another VM, or failed: nothing is read again.
            cache.Seen("paris", [(141, "qmcreate", "OK", born, born.AddMinutes(1)), (142, "qmdestroy", "OK", born.AddDays(2), born.AddDays(2)),
                (141, "qmdestroy", "VM is locked", born.AddDays(2), born.AddDays(2))]);
            await cache.GetAsync("paris", 141, Read, CancellationToken.None);
            var afterOldTasks = reads;
            var reborn = born.AddDays(1).AddHours(2);
            clock.Advance(TimeSpan.FromHours(3));
            cache.Seen("paris", [(141, "qmdestroy", "OK", reborn, reborn.AddSeconds(5)), (141, "qmcreate", "OK", reborn.AddMinutes(1), reborn.AddMinutes(2))]);
            current = new GuestCreation(reborn.AddMinutes(1), reborn.AddMinutes(1));
            var renewed = await cache.GetAsync("paris", 141, Read, CancellationToken.None);
            cache.Seen("paris", [(141, "qmdestroy", "OK", reborn, reborn.AddSeconds(5)), (141, "qmcreate", "OK", reborn.AddMinutes(1), reborn.AddMinutes(2))]);
            await cache.GetAsync("paris", 141, Read, CancellationToken.None);
            var afterReborn = reads;
            cache.CheckMeta("paris", 141, reborn.AddDays(1));
            await cache.GetAsync("paris", 141, Read, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(afterSecond, Is.EqualTo(1), "2e historique de la même VM : aucune lecture de sa création");
                Assert.That(afterOldTasks, Is.EqualTo(1), "tâches anciennes, d'un autre n° ou échouées : gardée");
                Assert.That(renewed.Latest, Is.EqualTo(reborn.AddMinutes(1)), "n° réutilisé après qmdestroy : relue");
                Assert.That(afterReborn, Is.EqualTo(2), "les mêmes tâches revues au tour suivant ne relancent rien");
                Assert.That(reads, Is.EqualTo(3), "autre « meta: ctime » dans la configuration : relue");
            });
        }

        // A new VM showed the curves of an earlier VM with the same number (Proxmox history kept by number).
        static void SinceCreation_WhenTheNumberHeldAnOlderVm_ShouldKeepOnlyThePointsOfThisVm()
        {
            var start = new DateTimeOffset(2026, 11, 4, 20, 0, 0, TimeSpan.Zero);
            var points = Enumerable.Range(0, 6).Select(i => start.AddMinutes(30 * i)).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(GuestCreationRules.SinceCreation(points, p => p, start.AddMinutes(75)), Is.EqualTo(points.Skip(3)),
                    "20:00 et 20:30 sont à l'ancienne VM ; 21:00 (intervalle où elle naît) mêle encore l'ancienne : retiré");
                Assert.That(GuestCreationRules.SinceCreation(points, p => p, start.AddMinutes(60)), Is.EqualTo(points.Skip(2)), "née pile à 21:00");
                Assert.That(GuestCreationRules.SinceCreation(points, p => p, null), Is.EqualTo(points), "création inconnue : tout");
                Assert.That(GuestCreationRules.SinceCreation(points, p => p, start.AddDays(-1)), Is.EqualTo(points), "née avant l'historique : tout");
                Assert.That(GuestCreationRules.SinceCreation(points, p => p, start.AddDays(1)), Is.Empty, "née après le dernier point : rien de l'ancienne VM");
            });
        }

        void CreatedBy_WhenAVmWasDeletedThenReusedByAnotherPerson_ShouldNoLongerBeTheFirstOnes()
        {
            // Stored in any order: the entry identifier is authoritative.
            var rows = new[]
            {
                Row(30, AuditActions.VmCreate, "bob", "101"), Row(20, AuditActions.Destroy, "bob", "101"), Row(10, AuditActions.VmCreate, "ana", "101"),
                Row(40, AuditActions.VmCreate, "ana", "102"), Row(50, AuditActions.Destroy, "ana", "102")
            };

            Assert.Multiple(() =>
            {
                Assert.That(GuestCreatorRules.CreatedBy(rows, "ana"), Is.Empty, "101 refaite par bob, 102 supprimée");
                Assert.That(GuestCreatorRules.CreatedBy(rows, "bob"), Is.EquivalentTo(new[] { ("paris", 101) }));
            });
        }

        void CreatedVmId_ShouldReadTheNewVmOfACreationOnly()
        {
            var fautes = new List<string>();
            foreach (var (action, entity, details, expected) in CreatedVmId_ShouldReadTheNewVmOfACreationOnlyCases)
            {
                try { Check(action, entity, details, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({action}, {entity}, {details}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string action, string entity, string? details, int? expected)
            {
                Assert.That(GuestCreatorRules.CreatedVmId(Row(1, action, "u", entity, details)), Is.EqualTo(expected));
            }
        }

        void CreatedBy_WhenSeveralPeopleCreatedVms_ShouldKeepOnlyTheCallersAndTheirLabClones()
        {
            var rows = new[]
            {
                Row(1, AuditActions.VmCreate, "ana", "101"), Row(2, AuditActions.Clone, "ana", "900", "900 → 102 « labo »; lié"), Row(3, AuditActions.VmCreate, "bob", "103"),
                Row(4, AuditActions.Restore, "ana", "104", "nouvelle machine=104; nœud=pve1"), Row(5, AuditActions.VmCreate, "ana", "105", dc: "lyon")
            };

            Assert.That(GuestCreatorRules.CreatedBy(rows, "ana"), Is.EquivalentTo(new[] { ("paris", 101), ("paris", 102), ("paris", 104), ("lyon", 105) }));
            Assert.That(GuestCreatorRules.CreatedBy(rows, "bob"), Is.EquivalentTo(new[] { ("paris", 103) }));
            Assert.That(GuestCreatorRules.CreatedBy(rows, "personne"), Is.Empty);
        }

        void CreatedBy_WhenTheSameNumberIsInAnotherDatacenter_ShouldNotMixThem() =>
            Assert.That(GuestCreatorRules.CreatedBy([Row(1, AuditActions.VmCreate, "ana", "101"), Row(2, AuditActions.Destroy, "ana", "101", dc: "lyon")], "ana"),
                Is.EquivalentTo(new[] { ("paris", 101) }));
    }
}
