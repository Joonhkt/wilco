using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>VM selection common to the Inventory and the action planner: search, state and node filters, checkboxes.</summary>
[TestFixture]
[SetCulture("fr-FR")]
public sealed class GuestPickRulesTests
{
    private static readonly GuestSummary _Web = Guest(101, "Web-Prod", "pve1", GuestStatuses.Running, "Prod", "nginx");
    private static readonly GuestSummary _Db = Guest(202, "base", "pve2", GuestStatuses.Stopped, "sql");
    private static readonly GuestSummary _Paused = Guest(303, "été", "pve1", GuestStatuses.Paused);

    private static GuestSummary Guest(int id, string name, string node, string status, params string[] tags) =>
        new() { DatacenterId = "dc1", DatacenterName = "DC 1", VmId = id, Name = name, Node = node, Status = status, Tags = tags };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Visible_WhenSearching_ShouldMatchNameIdOrTagWordByWord", Visible_WhenSearching_ShouldMatchNameIdOrTagWordByWord),
            ("MatchesState_WhenFiltered_ShouldSplitRunningFromEverythingElse", MatchesState_WhenFiltered_ShouldSplitRunningFromEverythingElse),
            ("Visible_WhenFilteredLikeTheInventory_ShouldKeepTheGuestsEveryFilterRetains", Visible_WhenFilteredLikeTheInventory_ShouldKeepTheGuestsEveryFilterRetains),
            ("Visible_WhenAllFiltersSet_ShouldKeepOrderAndCombineThem", Visible_WhenAllFiltersSet_ShouldKeepOrderAndCombineThem),
            ("""Visible_WhenSearching_ShouldGiveWhatTheBackupPickerAndTheInventoryGive ("web nginx")""", () => Visible_WhenSearching_ShouldGiveWhatTheBackupPickerAndTheInventoryGive("web nginx")),
            ("""Visible_WhenSearching_ShouldGiveWhatTheBackupPickerAndTheInventoryGive ("PROD web")""", () => Visible_WhenSearching_ShouldGiveWhatTheBackupPickerAndTheInventoryGive("PROD web")),
            ("""Visible_WhenSearching_ShouldGiveWhatTheBackupPickerAndTheInventoryGive ("nginx base")""", () => Visible_WhenSearching_ShouldGiveWhatTheBackupPickerAndTheInventoryGive("nginx base")),
            ("""Visible_WhenSearching_ShouldGiveWhatTheBackupPickerAndTheInventoryGive ("0")""", () => Visible_WhenSearching_ShouldGiveWhatTheBackupPickerAndTheInventoryGive("0")),
            ("MatchesNode_WhenFiltered_ShouldNeedTheExactNode", MatchesNode_WhenFiltered_ShouldNeedTheExactNode),
            ("Visible_WhenFilteringOnHaAndVnet_ShouldUseTheHaStateAndTheNetworkReport", Visible_WhenFilteringOnHaAndVnet_ShouldUseTheHaStateAndTheNetworkReport),
            ("AllChecked_WhenEveryVisibleIsChosen_ShouldBeTrue", AllChecked_WhenEveryVisibleIsChosen_ShouldBeTrue),
            ("CheckAll_WhenUnchecking_ShouldKeepChoicesOutsideTheFilters", CheckAll_WhenUnchecking_ShouldKeepChoicesOutsideTheFilters),
            ("Toggle_WhenCalledTwice_ShouldAddThenRemove", Toggle_WhenCalledTwice_ShouldAddThenRemove),
            ("AllChecked_WhenNothingVisible_ShouldBeFalse", AllChecked_WhenNothingVisible_ShouldBeFalse));

        void Visible_WhenSearching_ShouldMatchNameIdOrTagWordByWord()
        {
            var fautes = new List<string>();
            foreach (var (search, expected) in Visible_WhenSearching_ShouldMatchNameIdOrTagWordByWordCases)
            {
                try { Check(search, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({search}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string search, int[] expected)
            {
                Assert.That(GuestPickRules.Visible([_Web, _Db, _Paused], search, "", "").Select(g => g.VmId), Is.EqualTo(expected));
            }
        }

        void MatchesState_WhenFiltered_ShouldSplitRunningFromEverythingElse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(GuestPickRules.MatchesState(_Db, ""), Is.True);
                Assert.That(GuestPickRules.MatchesState(_Web, GuestStatuses.Running), Is.True);
                Assert.That(GuestPickRules.MatchesState(_Db, GuestStatuses.Running), Is.False);
                Assert.That(GuestPickRules.MatchesState(_Paused, GuestStatuses.Stopped), Is.True);
                Assert.That(GuestPickRules.MatchesState(_Web, GuestStatuses.Stopped), Is.False);
            });
        }

        void Visible_WhenFilteredLikeTheInventory_ShouldKeepTheGuestsEveryFilterRetains()
        {
            GuestPickRules.Filters filters = new();
            Assert.That(GuestPickRules.Visible([_Web, _Db, _Paused], filters).Select(g => g.VmId), Is.EqualTo(new[] { 101, 202, 303 }));

            filters.Statuses = new HashSet<string> { GuestStatuses.Stopped, GuestStatuses.Paused };
            Assert.That(GuestPickRules.Visible([_Web, _Db, _Paused], filters).Select(g => g.VmId), Is.EqualTo(new[] { 202, 303 }));

            filters.Nodes = new HashSet<string> { "pve1" };
            Assert.That(GuestPickRules.Visible([_Web, _Db, _Paused], filters).Select(g => g.VmId), Is.EqualTo(new[] { 303 }));

            filters = new() { Tags = new HashSet<string> { InventoryFilterRules.NoTag } };
            Assert.That(GuestPickRules.Visible([_Web, _Db, _Paused], filters).Select(g => g.VmId), Is.EqualTo(new[] { 303 }));
        }

        void Visible_WhenAllFiltersSet_ShouldKeepOrderAndCombineThem()
        {
            var guests = new[] { _Web, _Db, _Paused };
            Assert.Multiple(() =>
            {
                Assert.That(GuestPickRules.Visible(guests, "", "", "").Select(g => g.VmId), Is.EqualTo(new[] { 101, 202, 303 }));
                Assert.That(GuestPickRules.Visible(guests, "", GuestStatuses.Stopped, "pve1").Select(g => g.VmId), Is.EqualTo(new[] { 303 }));
                Assert.That(GuestPickRules.Visible(guests, "sql", "", "pve1"), Is.Empty);
            });
        }

        void Visible_WhenSearching_ShouldGiveWhatTheBackupPickerAndTheInventoryGive(string search)
        {
            GuestSummary[] all = [_Web, _Db, _Paused];
            var inventory = all.Where(g => GuestSearchRules.Words(search).All(w => GuestSearchRules.Matches(g, w))).Select(g => g.VmId);
            Assert.Multiple(() =>
            {
                Assert.That(GuestPickRules.Visible(all, search, "", "").Select(g => g.VmId), Is.EqualTo(inventory));
                Assert.That(BackupJobPickRules.Matching(all, search).Select(g => g.VmId), Is.EqualTo(inventory.Order()));
            });
        }

        void MatchesNode_WhenFiltered_ShouldNeedTheExactNode()
        {
            Assert.Multiple(() =>
            {
                Assert.That(GuestPickRules.MatchesNode(_Db, ""), Is.True);
                Assert.That(GuestPickRules.MatchesNode(_Db, "pve2"), Is.True);
                Assert.That(GuestPickRules.MatchesNode(_Db, "PVE2"), Is.False);
            });
        }

        void Visible_WhenFilteringOnHaAndVnet_ShouldUseTheHaStateAndTheNetworkReport()
        {
            var ha = Guest(404, "ha", "pve1", GuestStatuses.Running) with { HaState = "started" };
            IReadOnlyDictionary<int, IReadOnlyList<string>> vnets = new Dictionary<int, IReadOnlyList<string>> { [101] = ["vnet1"] };

            GuestPickRules.Filters onHa = new() { Ha = new HashSet<string> { InventoryFilterRules.HaManaged } };
            Assert.That(GuestPickRules.Visible([_Web, ha], onHa).Select(g => g.VmId), Is.EqualTo(new[] { 404 }));

            GuestPickRules.Filters onVnet = new() { Vnets = new HashSet<string> { "vnet1" } };
            Assert.That(GuestPickRules.Visible([_Web, ha], onVnet, vnets: vnets).Select(g => g.VmId), Is.EqualTo(new[] { 101 }));
        }

        void AllChecked_WhenEveryVisibleIsChosen_ShouldBeTrue()
        {
            Assert.Multiple(() =>
            {
                Assert.That(GuestPickRules.AllChecked([_Web, _Db], new HashSet<int> { 101, 202, 999 }), Is.True);
                Assert.That(GuestPickRules.AllChecked([_Web, _Db], new HashSet<int> { 101 }), Is.False);
            });
        }

        void CheckAll_WhenUnchecking_ShouldKeepChoicesOutsideTheFilters()
        {
            var selected = new HashSet<int> { 101, 999 };
            GuestPickRules.CheckAll(selected, [_Web, _Db], true);
            Assert.That(selected, Is.EquivalentTo(new[] { 101, 202, 999 }));
            GuestPickRules.CheckAll(selected, [_Web, _Db], false);
            Assert.That(selected, Is.EquivalentTo(new[] { 999 }));
        }

        void Toggle_WhenCalledTwice_ShouldAddThenRemove()
        {
            var selected = new HashSet<(string, int)>();
            GuestPickRules.Toggle(selected, ("dc1", 101));
            Assert.That(selected, Does.Contain(("dc1", 101)));
            GuestPickRules.Toggle(selected, ("dc1", 101));
            Assert.That(selected, Is.Empty);
        }

        void AllChecked_WhenNothingVisible_ShouldBeFalse() =>
            Assert.That(GuestPickRules.AllChecked([], new HashSet<int> { 101 }), Is.False);
    }

    private static readonly (string search, int[] expected)[] Visible_WhenSearching_ShouldMatchNameIdOrTagWordByWordCases =
    [
        ("", new[] { 101, 202, 303 }),
        (" PROD ", new[] { 101 }),
        ("NGINX", new[] { 101 }),
        ("0", new[] { 101, 202, 303 }),
        ("ÉTÉ", new[] { 303 }),
        ("ete", []),
        ("pve1", []),
        ("web nginx", new[] { 101 }),
        ("nginx base", []),
        ("  web   prod ", new[] { 101 }),
    ];
}
