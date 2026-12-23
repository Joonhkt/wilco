using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Core of the VM inventory: key figures of the tiles, tiles that filter on their value alone, HA level, tooltips of the status
///     and of a node's counter.
/// </summary>
[TestFixture]
[SetCulture("fr-FR")]
public sealed class InventoryFiguresTests
{
    private static GuestSummary Guest(int vmId, string status) => new() { DatacenterId = "dc1", DatacenterName = "Paris DC1", VmId = vmId, Status = status };

    private static HashSet<string> Set(params string[] values) => new(values, StringComparer.Ordinal);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("PendingConfigFilter_WhenOnlyTheQemuAgentWaits_ShouldShowTheVmAndKeepTheFilterInTheAddress", PendingConfigFilter_WhenOnlyTheQemuAgentWaits_ShouldShowTheVmAndKeepTheFilterInTheAddress),
            ("ForTiles_WhenTheHaFilterIsSet_ShouldMakeTheTotalFollowItLikeTheAllPill", ForTiles_WhenTheHaFilterIsSet_ShouldMakeTheTotalFollowItLikeTheAllPill),
            ("Level_ShouldLetTheCrmErrorWinOverTheRequestedState", Level_ShouldLetTheCrmErrorWinOverTheRequestedState),
            ("Count_WhenSomeGuestsAreUnderHa_ShouldCountThemAndThoseInError", Count_WhenSomeGuestsAreUnderHa_ShouldCountThemAndThoseInError),
            ("Count_WhenGuestsMixVmsAndLxc_ShouldCountEachTypeAndSumThemInTheTotal", Count_WhenGuestsMixVmsAndLxc_ShouldCountEachTypeAndSumThemInTheTotal),
            ("StatusLabel_WhenNotRunning_ShouldNameTheStatusAlone", StatusLabel_WhenNotRunning_ShouldNameTheStatusAlone),
            ("SizeAndCores_WhenProxmoxGivesNothing_ShouldShowADash", SizeAndCores_WhenProxmoxGivesNothing_ShouldShowADash),
            ("ToggleOnly_WhenTheTileIsNotPressed_ShouldKeepOnlyItsValue", ToggleOnly_WhenTheTileIsNotPressed_ShouldKeepOnlyItsValue),
            ("TotalLabel_WhenSomeKindsAreZero_ShouldOmitThem", TotalLabel_WhenSomeKindsAreZero_ShouldOmitThem),
            ("TotalParts_WhenKindsArePresent_ShouldGiveEachCountWithoutTheTotalWord", TotalParts_WhenKindsArePresent_ShouldGiveEachCountWithoutTheTotalWord),
            ("IsOnly_ShouldPressTheTileOnlyWhenItsValueIsTheWholeFilter", IsOnly_ShouldPressTheTileOnlyWhenItsValueIsTheWholeFilter),
            ("TotalLabel_WhenTemplatesAreShown_ShouldCountThemInTheTotal", TotalLabel_WhenTemplatesAreShown_ShouldCountThemInTheTotal),
            ("StatusValues_WhenRestartedUnderTheThreshold_ShouldAddTheRecentlyRestartedValue", StatusValues_WhenRestartedUnderTheThreshold_ShouldAddTheRecentlyRestartedValue),
            ("StatusValues_WhenTemplate_ShouldNotBeStopped", StatusValues_WhenTemplate_ShouldNotBeStopped),
            ("StatusLabel_WhenRunning_ShouldGiveTheUptime", StatusLabel_WhenRunning_ShouldGiveTheUptime),
            ("NodeSummary_ShouldMentionHaOnlyWhenTheNodeHasSome", NodeSummary_ShouldMentionHaOnlyWhenTheNodeHasSome),
            ("Count_WhenGuestsHaveVariousStatuses_ShouldCountEachTileAndTheTotal", Count_WhenGuestsHaveVariousStatuses_ShouldCountEachTileAndTheTotal),
            ("ForTiles_WhenAStatusTileIsPressed_ShouldKeepTheOtherStatusesCountedButFilterTheTotal", ForTiles_WhenAStatusTileIsPressed_ShouldKeepTheOtherStatusesCountedButFilterTheTotal),
            ("Count_WhenGuestsIncludeTemplates_ShouldCountThemApart", Count_WhenGuestsIncludeTemplates_ShouldCountThemApart),
            ("TotalLabel_WhenEveryKindIsPresent_ShouldListEachKindAfterTheTotal", TotalLabel_WhenEveryKindIsPresent_ShouldListEachKindAfterTheTotal),
            ("TotalLabel_WhenTheLineWraps_ShouldNeverLeaveASeparatorAlone", TotalLabel_WhenTheLineWraps_ShouldNeverLeaveASeparatorAlone),
            ("ForTiles_WhenTheRecentlyRestartedFilterIsSet_ShouldMakeEveryTileCountTheFilteredList", ForTiles_WhenTheRecentlyRestartedFilterIsSet_ShouldMakeEveryTileCountTheFilteredList),
            ("Count_WhenThereIsNoGuest_ShouldGiveZeroEverywhere", Count_WhenThereIsNoGuest_ShouldGiveZeroEverywhere),
            ("ToggleOnly_WhenTheTileIsPressed_ShouldRemoveTheFilter", ToggleOnly_WhenTheTileIsPressed_ShouldRemoveTheFilter),
            ("StatusLabel_WhenTheGuestIsLocked_ShouldNameTheLock", StatusLabel_WhenTheGuestIsLocked_ShouldNameTheLock),
            ("StatusLabel_WhenNodeUnreachable_ShouldSayIt", StatusLabel_WhenNodeUnreachable_ShouldSayIt),
            ("IsRecentlyRestarted_WhenRunningVm_ShouldCompareUptimeToTheThresholdInHours (3600L, 24, true)", () => IsRecentlyRestarted_WhenRunningVm_ShouldCompareUptimeToTheThresholdInHours(3600L, 24, true)),
            ("IsRecentlyRestarted_WhenRunningVm_ShouldCompareUptimeToTheThresholdInHours (86399L, 24, true)", () => IsRecentlyRestarted_WhenRunningVm_ShouldCompareUptimeToTheThresholdInHours(86399L, 24, true)),
            ("IsRecentlyRestarted_WhenRunningVm_ShouldCompareUptimeToTheThresholdInHours (86400L, 24, false)", () => IsRecentlyRestarted_WhenRunningVm_ShouldCompareUptimeToTheThresholdInHours(86400L, 24, false)),
            ("IsRecentlyRestarted_WhenRunningVm_ShouldCompareUptimeToTheThresholdInHours (0L, 24, false)", () => IsRecentlyRestarted_WhenRunningVm_ShouldCompareUptimeToTheThresholdInHours(0L, 24, false)),
            ("IsRecentlyRestarted_WhenRunningVm_ShouldCompareUptimeToTheThresholdInHours (3600L, 0, false)", () => IsRecentlyRestarted_WhenRunningVm_ShouldCompareUptimeToTheThresholdInHours(3600L, 0, false)),
            ("IsRecentlyRestarted_WhenTheVmIsStopped_ShouldBeFalse", IsRecentlyRestarted_WhenTheVmIsStopped_ShouldBeFalse));

        // <summary>
        // "Pending config" filter: a running VM where only the QEMU agent awaits the restart is in it, a container too, a stopped
        // VM is not; the value is held in the address (reload).
        // </summary>
        void PendingConfigFilter_WhenOnlyTheQemuAgentWaits_ShouldShowTheVmAndKeepTheFilterInTheAddress()
        {
            var changes = PendingConfigRules.Changes([new PendingConfigItem("agent", "1", "0", false), new PendingConfigItem("name", "web", null, false)], running: true);
            var count = changes.Count;
            var vm = Guest(101, "running") with { PendingChanges = changes };
            var lxc = Guest(102, "running") with { Type = GuestType.Lxc, PendingChanges = changes };
            var stopped = Guest(103, "stopped") with { PendingChanges = changes };
            var filter = new HashSet<string> { InventoryFigures.PendingConfig };
            var query = InventoryLinkRules.Query("paris-dc1", "", InventoryTypes.All, filter, [], [], [], []);

            Assert.Multiple(() =>
            {
                Assert.That(count, Is.EqualTo(1));
                Assert.That(new[] { vm, lxc, stopped }.Where(g => SelectionRules.MatchesAny(filter, InventoryFigures.StatusValues(g))).Select(g => g.VmId),
                    Is.EqualTo(new[] { 101, 102 }));
                Assert.That(query["status"], Is.EqualTo(InventoryFigures.PendingConfig));
                Assert.That(InventoryLinkRules.ListOf((string?)query["status"]), Is.EquivalentTo(filter));
            });
        }

        void ForTiles_WhenTheHaFilterIsSet_ShouldMakeTheTotalFollowItLikeTheAllPill()
        {
            // "under HA" filter set: 23 VMs under HA out of 24; the total follows the filter (23), the HA tile counts without it.
            var all = new InventoryCounts { Vms = 23, Running = 20, Stopped = 3, Ha = 23 };
            var exceptStatus = new InventoryCounts { Vms = 23, Running = 20, Stopped = 3, Ha = 23 };
            var exceptHa = new InventoryCounts { Vms = 24, Running = 20, Stopped = 4, Ha = 23, HaError = 1 };

            var tiles = InventoryFigures.ForTiles(all, exceptStatus, exceptHa);

            Assert.Multiple(() =>
            {
                Assert.That(tiles.Total, Is.EqualTo(23), "le total suit le filtre HA, comme la pastille « Tout »");
                Assert.That((tiles.Running, tiles.Stopped), Is.EqualTo((20, 3)), "les tuiles de statut suivent aussi la HA");
                Assert.That((tiles.Ha, tiles.HaError), Is.EqualTo((23, 1)));
            });
        }

        void Level_ShouldLetTheCrmErrorWinOverTheRequestedState()
        {
            var fautes = new List<string>();
            foreach (var (state, crmState, expected) in Level_ShouldLetTheCrmErrorWinOverTheRequestedStateCases)
            {
                try { Check(state, crmState, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({state}, {crmState}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string state, string? crmState, HaLevel expected)
            {
                Assert.That(InventoryFigures.Level(state, crmState), Is.EqualTo(expected));
            }
        }

        void Count_WhenSomeGuestsAreUnderHa_ShouldCountThemAndThoseInError()
        {
            IReadOnlyList<GuestSummary> guests = [Guest(100, "running"), Guest(101, "running"), Guest(102, "stopped"), Guest(103, "running")];
            var levels = new Dictionary<int, HaLevel> { [100] = HaLevel.Ok, [101] = HaLevel.Error, [102] = HaLevel.Off };

            var counts = InventoryFigures.Count(guests, g => levels.TryGetValue(g.VmId, out var level) ? level : null);

            Assert.Multiple(() =>
            {
                Assert.That(counts.Ha, Is.EqualTo(3), "sous HA : quel que soit l'état HA");
                Assert.That(counts.HaError, Is.EqualTo(1));
            });
        }

        void Count_WhenGuestsMixVmsAndLxc_ShouldCountEachTypeAndSumThemInTheTotal()
        {
            IReadOnlyList<GuestSummary> guests =
                [Guest(100, "running"), Guest(101, "stopped") with { Type = GuestType.Lxc }, Guest(102, "running") with { Type = GuestType.Lxc }];

            var counts = InventoryFigures.Count(guests, _ => null) with { Docker = 4 };

            Assert.Multiple(() =>
            {
                Assert.That((counts.Vms, counts.Lxc, counts.Docker), Is.EqualTo((1, 2, 4)));
                Assert.That(counts.Total, Is.EqualTo(7), "le total est la somme des VM, LXC et conteneurs Docker");
            });
        }

        void StatusLabel_WhenNotRunning_ShouldNameTheStatusAlone()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InventoryFigures.StatusLabel("stopped", 120, null), Is.EqualTo("Arrêtée"), "pas de durée hors marche");
                Assert.That(InventoryFigures.StatusLabel("paused", 0, null), Is.EqualTo("En pause"));
                Assert.That(InventoryFigures.StatusLabel("suspended", 0, null), Is.EqualTo("Suspendue"));
                Assert.That(InventoryFigures.StatusLabel("prelaunch", 0, null), Is.EqualTo("prelaunch"), "autre statut : tel que Proxmox le donne");
            });
        }

        void SizeAndCores_WhenProxmoxGivesNothing_ShouldShowADash()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InventoryFigures.Size(0), Is.EqualTo("—"));
                Assert.That(InventoryFigures.Cores(0), Is.EqualTo("—"));
                Assert.That(InventoryFigures.Cores(4), Is.EqualTo("4"));
                Assert.That(InventoryFigures.Size(4L << 30), Is.Not.EqualTo("—"));
            });
        }

        // ------------------------------------------------------------------ Tuiles-filtres
        void ToggleOnly_WhenTheTileIsNotPressed_ShouldKeepOnlyItsValue()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InventoryFigures.ToggleOnly(Set(), "running"), Is.EquivalentTo(new[] { "running" }), "sans filtre");
                Assert.That(InventoryFigures.ToggleOnly(Set("stopped", "running"), "running"), Is.EquivalentTo(new[] { "running" }),
                    "plusieurs valeurs cochées dans la liste : la tuile ne garde que la sienne");
                Assert.That(InventoryFigures.ToggleOnly(Set("stopped"), "running"), Is.EquivalentTo(new[] { "running" }), "une autre tuile enfoncée");
            });
        }

        void TotalLabel_WhenSomeKindsAreZero_ShouldOmitThem()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InventoryFigures.TotalLabel(new InventoryCounts { Vms = 2, Docker = 1 }), Is.EqualTo("2\u00A0VM\u00A0· 1\u00A0conteneur\u00A0Docker"));
                Assert.That(InventoryFigures.TotalLabel(new InventoryCounts { Lxc = 1 }), Is.EqualTo("1\u00A0LXC"));
                Assert.That(InventoryFigures.TotalLabel(new InventoryCounts()), Is.EqualTo("0"), "sans « en tout »");
            });
        }

        void IsOnly_ShouldPressTheTileOnlyWhenItsValueIsTheWholeFilter()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InventoryFigures.IsOnly(Set("running"), "running"), Is.True);
                Assert.That(InventoryFigures.IsOnly(Set("running", "paused"), "running"), Is.False);
                Assert.That(InventoryFigures.IsOnly(Set(), "running"), Is.False, "pas de filtre : aucune tuile enfoncée");
            });
        }

        void TotalLabel_WhenTemplatesAreShown_ShouldCountThemInTheTotal()
        {
            var counts = new InventoryCounts { Vms = 18, Lxc = 2, Templates = 2 };
            Assert.Multiple(() =>
            {
                Assert.That(counts.Total, Is.EqualTo(22), "même nombre que la liste et le badge de l'onglet");
                Assert.That(InventoryFigures.TotalLabel(counts), Is.EqualTo("18\u00A0VM\u00A0· 2\u00A0modèles\u00A0· 2\u00A0LXC"));
            });
        }

        void StatusValues_WhenTemplate_ShouldNotBeStopped()
        {
            var template = Guest(9001, "stopped") with { IsTemplate = true };
            var stopped = Guest(101, "stopped");
            Assert.Multiple(() =>
            {
                Assert.That(InventoryFigures.StatusValues(template), Is.Empty, "la tuile compte les modèles à part : le filtre aussi");
                Assert.That(InventoryFigures.StatusValues(stopped), Does.Contain("stopped"));
            });
        }

        void StatusValues_WhenRestartedUnderTheThreshold_ShouldAddTheRecentlyRestartedValue()
        {
            var vm = Guest(101, "running") with { UptimeSeconds = 600 };
            Assert.Multiple(() =>
            {
                Assert.That(InventoryFigures.StatusValues(vm, null, 24), Does.Contain(InventoryFigures.RecentlyRestarted));
                Assert.That(InventoryFigures.StatusValues(vm, null), Does.Not.Contain(InventoryFigures.RecentlyRestarted), "sans seuil (sélecteur du planificateur)");
            });
        }

        // ------------------------------------------------------------------ Labels
        void StatusLabel_WhenRunning_ShouldGiveTheUptime()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InventoryFigures.StatusLabel("running", 37 * 86_400 + 4 * 3_600, null), Is.EqualTo("En marche · 37j 4h"));
                Assert.That(InventoryFigures.StatusLabel("running", 0, null), Is.EqualTo("En marche"), "durée inconnue : pas de durée");
            });
        }

        void NodeSummary_ShouldMentionHaOnlyWhenTheNodeHasSome()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InventoryFigures.NodeSummary(8, 7, 4), Is.EqualTo("7 en marche / 8 VM · 4 sous HA"));
                Assert.That(InventoryFigures.NodeSummary(6, 4, 0), Is.EqualTo("4 en marche / 6 VM"));
            });
        }

        // ------------------------------------------------------------------ Key figures
        void Count_WhenGuestsHaveVariousStatuses_ShouldCountEachTileAndTheTotal()
        {
            IReadOnlyList<GuestSummary> guests =
                [Guest(100, "running"), Guest(101, "running"), Guest(102, "stopped"), Guest(103, "paused"), Guest(104, "unknown")];

            var counts = InventoryFigures.Count(guests, _ => null);

            Assert.That(counts, Is.EqualTo(new InventoryCounts { Vms = 5, Running = 2, Stopped = 1, Paused = 1 }),
                "un statut inconnu compte dans le total, dans aucune tuile de statut");
        }

        void ForTiles_WhenAStatusTileIsPressed_ShouldKeepTheOtherStatusesCountedButFilterTheTotal()
        {
            var all = new InventoryCounts { Vms = 5, Running = 5 };
            var exceptStatus = new InventoryCounts { Vms = 8, Running = 5, Stopped = 3 };

            var tiles = InventoryFigures.ForTiles(all, exceptStatus, all);

            Assert.That((tiles.Total, tiles.Running, tiles.Stopped), Is.EqualTo((5, 5, 3)), "« arrêtées » garde son nombre, le total suit le filtre");
        }

        void ForTiles_WhenTheRecentlyRestartedFilterIsSet_ShouldMakeEveryTileCountTheFilteredList()
        {
            var all = new InventoryCounts { Vms = 17, Running = 17 };
            var exceptStatus = new InventoryCounts { Vms = 35, Running = 21, Stopped = 14 };

            var follows = InventoryFigures.ForTiles(all, exceptStatus, all, new HashSet<string> { InventoryFigures.RecentlyRestarted });
            var tile = InventoryFigures.ForTiles(all, exceptStatus, all, new HashSet<string> { InventoryFigures.Running });

            Assert.That((follows.Total, follows.Running, follows.Stopped), Is.EqualTo((17, 17, 0)), "un filtre sans tuile : toutes les tuiles comptent la liste filtrée");
            Assert.That(tile.Stopped, Is.EqualTo(14), "le filtre d'une tuile garde les autres tuiles comptées");
        }

        void Count_WhenGuestsIncludeTemplates_ShouldCountThemApart()
        {
            IReadOnlyList<GuestSummary> guests = [Guest(100, "running"), Guest(101, "stopped"), Guest(9001, "stopped") with { IsTemplate = true }];

            var counts = InventoryFigures.Count(guests, _ => null);

            Assert.That(counts, Is.EqualTo(new InventoryCounts { Vms = 2, Running = 1, Stopped = 1, Templates = 1 }), "un modèle n'est ni une VM, ni arrêtée");
        }

        void TotalLabel_WhenEveryKindIsPresent_ShouldListEachKindAfterTheTotal() =>
            Assert.That(InventoryFigures.TotalLabel(new InventoryCounts { Vms = 12, Lxc = 3, Docker = 5 }),
                Is.EqualTo("12\u00A0VM\u00A0· 3\u00A0LXC\u00A0· 5\u00A0conteneurs\u00A0Docker"));

        void TotalParts_WhenKindsArePresent_ShouldGiveEachCountWithoutTheTotalWord()
        {
            var parts = InventoryFigures.TotalParts(new InventoryCounts { Vms = 24, Templates = 2, Docker = 1 });
            Assert.Multiple(() =>
            {
                Assert.That(parts.Select(p => (p.Kind, p.Count)), Is.EqualTo(new[] { (InventoryType.Vm, 24), (InventoryType.Templates, 2), (InventoryType.Docker, 1) }));
                Assert.That(parts.Select(p => p.Text), Is.EqualTo(new[] { "24 VM", "2 modèles", "1 conteneur Docker" }), "aucun « en tout » : la page écrit le nombre et l'icône");
                Assert.That(InventoryFigures.TotalParts(new InventoryCounts()), Is.Empty);
            });
        }

        void TotalLabel_WhenTheLineWraps_ShouldNeverLeaveASeparatorAlone() =>
            Assert.That(InventoryFigures.TotalLabel(new InventoryCounts { Vms = 12, Lxc = 3, Docker = 5 }), Does.Not.Contain(" ·"),
                "espace insécable avant chaque « · » : la coupure se fait après le point, avec le mot de la case Docker");

        void Count_WhenThereIsNoGuest_ShouldGiveZeroEverywhere() =>
            Assert.That(InventoryFigures.Count([], _ => HaLevel.Ok), Is.EqualTo(new InventoryCounts()));

        void ToggleOnly_WhenTheTileIsPressed_ShouldRemoveTheFilter() =>
            Assert.That(InventoryFigures.ToggleOnly(Set("running"), "running"), Is.Empty);

        void StatusLabel_WhenTheGuestIsLocked_ShouldNameTheLock() =>
            Assert.That(InventoryFigures.StatusLabel("stopped", 0, "backup"), Is.EqualTo("Arrêtée · verrou backup"));

        void StatusLabel_WhenNodeUnreachable_ShouldSayIt() =>
            Assert.That(InventoryFigures.StatusLabel("unknown", 0, null), Is.EqualTo("Nœud injoignable"));

        void IsRecentlyRestarted_WhenRunningVm_ShouldCompareUptimeToTheThresholdInHours(long uptime, int hours, bool expected) =>
            Assert.That(InventoryFigures.IsRecentlyRestarted(Guest(101, "running") with { UptimeSeconds = uptime }, hours), Is.EqualTo(expected));

        void IsRecentlyRestarted_WhenTheVmIsStopped_ShouldBeFalse() =>
            Assert.That(InventoryFigures.IsRecentlyRestarted(Guest(101, "stopped") with { UptimeSeconds = 60 }, 24), Is.False);
    }

    // ------------------------------------------------------------------ HA

    private static readonly (string state, string? crmState, HaLevel expected)[] Level_ShouldLetTheCrmErrorWinOverTheRequestedStateCases =
    [
        ("started", null, HaLevel.Ok),
        ("started", "started", HaLevel.Ok),
        ("stopped", null, HaLevel.Off),
        ("disabled", "disabled", HaLevel.Off),
        ("ignored", null, HaLevel.Off),
        ("started", "error", HaLevel.Error),
        ("started", "fence", HaLevel.Error),
        ("stopped", "recovery", HaLevel.Error),
    ];
}
