using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Alone: one test turns on <see cref="RouteNames.Enabled" /> (process-wide setting); in parallel, a test API of another
///     class would fill its name table there (links with a name instead of the identifier, depending on timing).
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class ToolsPageRulesTests
{
    private static ActionScheduleDto Schedule(bool active, DateTimeOffset? next) => new() { Active = active, NextRunAt = next };

    [Test]
    public void ParseVmIds_WhenTheLinkHoldsBadValues_ShouldKeepOnlyPositiveNumbers()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ToolsPageRules.ParseVmIds(null), Is.Empty);
            Assert.That(ToolsPageRules.ParseVmIds("101, 102,,x,-3,0,+4,103"), Is.EquivalentTo(new[] { 101, 102, 103 }));
        });
    }

    [Test]
    public void ReadInt_WhenTheSettingIsMissingOrNotANumber_ShouldGiveTheFallback()
    {
        var values = new Dictionary<string, string> { ["a"] = "7", ["b"] = "abc" };

        Assert.Multiple(() =>
        {
            Assert.That(ToolsPageRules.ReadInt(values, "a", 2), Is.EqualTo(7));
            Assert.That(ToolsPageRules.ReadInt(values, "b", 2), Is.EqualTo(2));
            Assert.That(ToolsPageRules.ReadInt(values, "c", 2), Is.EqualTo(2));
        });
    }

    [Test]
    public void InitialParallelism_WhenTheToolMovesVms_ShouldTakeTheSettingWithinBounds()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ToolsPageRules.InitialParallelism(ToolIds.Evacuate, 1, 2, 10), Is.EqualTo(2));
            Assert.That(ToolsPageRules.InitialParallelism(ToolIds.Rebalance, 1, 50, 10), Is.EqualTo(10));
            Assert.That(ToolsPageRules.InitialParallelism(ToolIds.Onboot, 4, 2, 10), Is.EqualTo(4));
            Assert.That(ToolsPageRules.InitialParallelism(null, 0, 2, 10), Is.EqualTo(1));
        });
    }

    [Test]
    public void ItemKey_WhenTheItemHasAnArgument_ShouldJoinVmAndArgument()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ToolsPageRules.ItemKey(new ToolItemDto { VmId = 101, Argument = "scsi0" }), Is.EqualTo("101:scsi0"));
            Assert.That(ToolsPageRules.ItemKey(new ToolItemDto { VmId = 7 }), Is.EqualTo("7:"));
        });
    }

    [Test]
    public void ChoicesWithLink_WhenTheLinkedChoiceIsNotListed_ShouldKeepItFirst()
    {
        string[] listed = ["pve1", "pve2"];

        Assert.Multiple(() =>
        {
            Assert.That(ToolsPageRules.ChoicesWithLink("pve3", listed), Is.EqualTo(new[] { "pve3", "pve1", "pve2" }));
            Assert.That(ToolsPageRules.ChoicesWithLink("pve2", listed), Is.EqualTo(listed));
            Assert.That(ToolsPageRules.ChoicesWithLink(null, listed), Is.EqualTo(listed));
            Assert.That(ToolsPageRules.ChoicesWithLink("", listed), Is.EqualTo(listed));
            Assert.That(ToolsPageRules.SourcesWithLink(listed, "nfs"), Is.EqualTo(new[] { "nfs", "pve1", "pve2" }));
            Assert.That(ToolsPageRules.SourcesWithLink(listed, "pve1"), Is.EqualTo(listed));
        });
    }

    [Test]
    public void Accent_WhenToolIsKnown_ShouldGiveItsTint()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ToolsPageRules.Accent(ToolIds.Evacuate), Is.EqualTo("tools-accent-red"));
            Assert.That(ToolsPageRules.Accent(ToolIds.Rebalance), Is.EqualTo("tools-accent-teal"));
            Assert.That(ToolsPageRules.Accent(ToolIds.CloudInit), Is.EqualTo("tools-accent-yellow"));
            Assert.That(ToolsPageRules.Accent(ToolIds.OsType), Is.EqualTo("tools-accent-orange"));
            Assert.That(ToolsPageRules.Accent("other"), Is.EqualTo("tools-accent-blue"));
        });
    }

    [Test]
    public void LaunchButton_WhenRebalanceOrDanger_ShouldBeGreenRedOrBlue()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ToolsPageRules.LaunchButton(ToolIds.Rebalance, true), Is.EqualTo("btn-success"));
            Assert.That(ToolsPageRules.LaunchButton(ToolIds.Evacuate, true), Is.EqualTo("btn-danger"));
            Assert.That(ToolsPageRules.LaunchButton(ToolIds.Onboot, false), Is.EqualTo("btn-primary"));
        });
    }

    [Test]
    public void ActionPlannerSummary_WhenNoScheduleIsActive_ShouldBeNull()
    {
        var now = DateTimeOffset.UtcNow;

        Assert.Multiple(() =>
        {
            Assert.That(ToolsPageRules.ActionPlannerSummary([]), Is.Null);
            Assert.That(ToolsPageRules.ActionPlannerSummary([Schedule(false, now), Schedule(true, null)]), Is.Null);
        });
    }

    [Test]
    public void NextScheduledRun_WhenSeveralAreActive_ShouldCountThemAndGiveTheNearest()
    {
        var soon = new DateTimeOffset(2026, 11, 4, 2, 30, 0, TimeSpan.Zero);

        var run = ToolsPageRules.NextScheduledRun([Schedule(true, soon.AddDays(2)), Schedule(true, soon), Schedule(false, soon.AddDays(-1)), Schedule(true, null)]);

        Assert.That(run, Is.EqualTo((2, soon)));
    }

    [Test]
    public void QueryParameters_WhenDatacenterHasAUrlName_ShouldWriteTheNameNotTheId()
    {
        RouteNames.Enabled = true;
        try
        {
            RouteNames.Remember(EndpointKind.Pve, [("c5bac906493343e5a76c20553a3fa82d", "Labo")], complete: true);

            var query = ToolsPageRules.QueryParameters("c5bac906493343e5a76c20553a3fa82d", "maintenance", "*", null, null);

            Assert.That(query["dc"], Is.EqualTo("labo"));
        }
        finally
        {
            RouteNames.Remember(EndpointKind.Pve, [], complete: true);
            RouteNames.Enabled = false;
        }
    }

    [Test]
    public void QueryParameters_WhenValuesAreEmpty_ShouldDropThemAndKeepOpsOnlyWithAChoice()
    {
        var withChoice = ToolsPageRules.QueryParameters("dc1", "evacuate", "pve1", "update", "101");
        var bare = ToolsPageRules.QueryParameters("", null, null, "update", "");

        Assert.Multiple(() =>
        {
            Assert.That(withChoice, Is.EqualTo(new Dictionary<string, object?> { ["dc"] = "dc1", ["tool"] = "evacuate", ["choice"] = "pve1", ["ops"] = "update", ["vms"] = "101" }));
            Assert.That(bare.Values, Is.All.Null);
        });
    }

    [Test]
    public void ApplyDetail_WhenDiskMoveHasATarget_ShouldNameTheStorage()
    {
        var kept = ToolsPageRules.ApplyDetail(ToolIds.DiskMove, true, "nfs-new", null, false, false, null, 0);
        var deleted = ToolsPageRules.ApplyDetail(ToolIds.DiskMove, true, "nfs-new", null, true, false, null, 0);

        Assert.Multiple(() =>
        {
            Assert.That(kept, Does.Contain("nfs-new").And.Contain("conservée"));
            Assert.That(deleted, Does.Contain("nfs-new").And.Contain("supprimée"));
        });
    }

    [Test]
    public void ApplyDetail_WhenSelectedVmsHaveSnapshots_ShouldSayTheSourceIsKept()
    {
        var all = ToolsPageRules.ApplyDetail(ToolIds.DiskMove, true, "nfs-new", null, true, false, null, 0, sourceKept: 1, selected: 1);
        var some = ToolsPageRules.ApplyDetail(ToolIds.DiskMove, true, "nfs-new", null, true, false, null, 0, sourceKept: 1, selected: 3);
        var none = ToolsPageRules.ApplyDetail(ToolIds.DiskMove, true, "nfs-new", null, true, false, null, 0, sourceKept: 0, selected: 3);

        Assert.Multiple(() =>
        {
            Assert.That(all, Does.Contain("gardée").And.Not.Contain("supprimée"));
            Assert.That(some, Does.Contain("supprimée").And.Contain("gardée pour 1 disque"));
            Assert.That(none, Does.Contain("supprimée après copie").And.Not.Contain("gardée"));
        });
    }

    [Test]
    public void ApplyDetail_WhenOsTypeRestartsVms_ShouldCountTheRunningOnes()
    {
        var restart = ToolsPageRules.ApplyDetail(ToolIds.OsType, false, null, null, true, false, null, 3);
        var noRestart = ToolsPageRules.ApplyDetail(ToolIds.OsType, false, null, null, false, false, null, 3);

        Assert.Multiple(() =>
        {
            Assert.That(restart, Does.StartWith("Les 3 VM en marche"));
            Assert.That(noRestart, Does.StartWith("Pas de redémarrage"));
        });
    }

    [Test]
    public void ApplyDetail_WhenHaMaintenanceIsOn_ShouldPutItBeforeTheRest()
    {
        var evacuate = ToolsPageRules.ApplyDetail(ToolIds.Evacuate, false, null, "pve1", false, true, null, 0);
        var returned = ToolsPageRules.ApplyDetail(ToolIds.ReturnGuests, false, null, "pve1", false, true, null, 0);
        var applyLabel = ToolsPageRules.ApplyDetail(ToolIds.Onboot, false, null, null, true, false, "Démarrage auto", 0);

        Assert.Multiple(() =>
        {
            Assert.That(evacuate, Does.StartWith("pve1 passe en maintenance HA"));
            Assert.That(returned, Does.StartWith("pve1 sort d'abord de la maintenance HA"));
            Assert.That(applyLabel, Is.EqualTo("Démarrage auto. "));
        });
    }

    [Test]
    public void WindowRequest_WhenALinkOpensAToolWindow_ShouldWaitForTheDatacentersAndKeepDatacenterAndNode()
    {
        var request = ToolsPageRules.WindowRequest(ToolIds.RamReclaim, window: true, "labo", "pve-demo2");
        Assert.That(request, Is.EqualTo(new ToolWindowRequest(ToolIds.RamReclaim, "labo", "pve-demo2")));
        Assert.That(ToolsPageRules.WindowRequest(ToolIds.CpuBulk, window: true, "labo", "pve-demo2"), Is.EqualTo(new ToolWindowRequest(ToolIds.CpuBulk, "labo", null)));
        Assert.That(ToolsPageRules.WindowRequest(ToolIds.Maintenance, window: false, "labo", "pve-demo2"), Is.Null);
        Assert.That(ToolsPageRules.WindowRequest(ToolIds.RamReclaim, window: true, "", ""), Is.EqualTo(new ToolWindowRequest(ToolIds.RamReclaim, null, null)));

        IReadOnlyList<DatacenterDto> loaded = [new() { Id = "labo", Name = "Labo", ApiUrl = "https://pve:8006", TokenId = "wilco@pve!app" }];
        IReadOnlyList<DatacenterDto> waiting = [];
        Assert.That(ToolsPageRules.ReadyToOpen(request, null, waiting), Is.False, "liste pas encore lue");
        Assert.That(ToolsPageRules.ReadyToOpen(request, loaded, waiting), Is.False, "lue, mais la fenêtre a encore la liste vide d'attente");
        Assert.That(ToolsPageRules.ReadyToOpen(request, loaded, loaded), Is.True);
        Assert.That(ToolsPageRules.ReadyToOpen(null, loaded, loaded), Is.False);
    }

    [Test]
    public void WindowRequest_WhenTheNodeSheetOpensCephRestart_ShouldKeepTheNode() =>
        Assert.That(ToolsPageRules.WindowRequest(ToolIds.CephRestart, window: true, "labo", "pve-demo2"),
            Is.EqualTo(new ToolWindowRequest(ToolIds.CephRestart, "labo", "pve-demo2")));

    [Test]
    public void CephTiles_WhenListed_ShouldOpenAGestureOfTheCephPageUnderTheMaintenanceRight()
    {
        var root = Wilco.Api.Tests.FakePve.DemoCompose.Root;
        var catalog = File.ReadAllText(Path.Combine(root, "Wilco.Web", "Services", "ToolCatalog.cs"));
        var page = File.ReadAllText(Path.Combine(root, "Wilco.Web", "Pages", "Tools", "ToolsPage.razor.cs"));
        string[] tiles = ["CephRepairTool", "CephPauseTool", "CephOsdsTool", "CephPoolsTool"];
        string[] actions = ["CephPgAction", "CephPauseAction", "CephOsdsAction", "CephPoolsAction"];
        Assert.Multiple(() =>
        {
            for (var k = 0; k < tiles.Length; k++)
            {
                var start = catalog.IndexOf($"new(ToolIds.{tiles[k]},", StringComparison.Ordinal);
                Assert.That(start, Is.GreaterThan(0), $"tuile {tiles[k]} au catalogue");
                var entry = start < 0 ? "" : catalog[start..catalog.IndexOf("new(ToolIds.", start + 1, StringComparison.Ordinal)];
                Assert.That(entry, Does.Contain($"InCeph: true, CephAction: AppLinks.{actions[k]}"), $"{tiles[k]} : action de la tuile Ceph, geste de la page Ceph");
                Assert.That(entry, Does.Not.Contain("Window: true"), "un lien vers la page Ceph, pas une fenêtre de plus");
            }
            Assert.That(page, Does.Contain("tool.Optimization || tool.CephAction is not null"), "offertes sous la maintenance des nœuds, comme les fenêtres de la page Ceph");
            Assert.That(new[] { ToolIds.CephRepairTool, ToolIds.CephPauseTool, ToolIds.CephOsdsTool, ToolIds.CephPoolsTool },
                Has.None.AnyOf(ToolIds.CephOsd, ToolIds.CephScrub, ToolIds.CephPoolEdit, ToolIds.CephRestart), "identifiants distincts des jobs Ceph");
        });
    }

    private static (string Catalog, string Page, string Markup) Sources()
    {
        var root = Wilco.Api.Tests.FakePve.DemoCompose.Root;
        return (File.ReadAllText(Path.Combine(root, "Wilco.Web", "Services", "ToolCatalog.cs")),
            File.ReadAllText(Path.Combine(root, "Wilco.Web", "Pages", "Tools", "ToolsPage.razor.cs")),
            File.ReadAllText(Path.Combine(root, "Wilco.Web", "Pages", "Tools", "ToolsPage.razor")));
    }

    [Test]
    public void CephTile_WhenListed_ShouldBeTheOnlyCephTileOfTheNodesGroup()
    {
        var (catalog, _, markup) = Sources();
        var actions = System.Text.RegularExpressions.Regex.Matches(catalog, @"new\(ToolIds\.(\w+),(?:(?!new\(ToolIds\.).)*?InCeph: true", System.Text.RegularExpressions.RegexOptions.Singleline)
            .Select(m => m.Groups[1].Value).ToList();
        var hub = catalog[catalog.IndexOf("new(ToolIds.CephHub,", StringComparison.Ordinal)..];
        hub = hub[..hub.IndexOf("new(ToolIds.CephSetup,", StringComparison.Ordinal)];
        Assert.Multiple(() =>
        {
            Assert.That(System.Text.RegularExpressions.Regex.Count(catalog, @"Hub: true"), Is.EqualTo(1), "une seule tuile Ceph");
            Assert.That(hub, Does.Contain("\"bi-diagram-3\"").And.Contain("Group: ToolGroup.Nodes, Hub: true"), "icône Ceph, rangée dans le groupe Nœuds");
            Assert.That(actions, Is.EqualTo(new[] { "CephSetup", "CephRestart", "CephRepairTool", "CephPauseTool", "CephOsdsTool", "CephPoolsTool", "CephCleanupTool" }), "les sept anciennes tuiles, devenues des actions");
            Assert.That(catalog, Does.Not.Contain("ToolGroup.Ceph"), "plus de groupe Ceph");
            Assert.That(markup, Does.Not.Contain("tools-ceph-title"), "plus de sous-titre Ceph sur la page Outils");
            Assert.That(markup, Does.Contain("t is { Optimization: false, Group: ToolGroup.Nodes, InCeph: false }"), "les actions n'ont pas de tuile propre dans la grille");
        });
    }

    [Test]
    public void CephActions_WhenChosen_ShouldContinueIntoTheirExistingWindowOrPage()
    {
        var (catalog, page, markup) = Sources();
        foreach (var id in new[] { "CephSetup", "CephRestart", "CephRepairTool", "CephPauseTool", "CephOsdsTool", "CephPoolsTool", "CephCleanupTool" })
        {
            var start = catalog.IndexOf($"new(ToolIds.{id},", StringComparison.Ordinal);
            var entry = catalog[start..catalog.IndexOf("new(ToolIds.", start + 1, StringComparison.Ordinal)];
            Assert.That(entry, Does.Contain("CephAction: AppLinks.").Or.Contain("Window: true").Or.Contain("Setup: true"), $"{id} : une page Ceph, une fenêtre ou le panneau de configuration");
        }

        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Contain("await OpenToolAsync(action)"), "Continuer passe par le chemin de l'ancienne tuile");
            Assert.That(page, Does.Contain("AppLinks.CephAction(cephDc, cephAction)").And.Contain("await OpenWindowAsync(tool.Id)"), "page Ceph, fenêtre de redémarrage");
            Assert.That(page, Does.Contain("NavigateTo(ZoneTilePath)"), "maintenance par zone");
            Assert.That(markup, Does.Contain("<CephSetupPanel").And.Contain("tool.Setup").Or.Contain("{ Setup: true } setup"), "panneau de configuration inchangé");
            Assert.That(page, Does.Contain("_Tool is { CephAction: { } cephAction } && !string.IsNullOrEmpty(Dc)"), "lien direct ?tool=ceph-pools conservé");
        });
    }

    [Test]
    public void CephHubPath_WhenAnActionIsGiven_ShouldPreselectItAndTheSearchShouldUseIt()
    {
        var palette = File.ReadAllText(Path.Combine(Wilco.Api.Tests.FakePve.DemoCompose.Root, "Wilco.Web", "Shared", "Components", "Layout", "CommandPalette.razor"));
        Assert.Multiple(() =>
        {
            Assert.That(ToolsPageRules.CephHubPath(null, ToolIds.CephPoolsTool), Is.EqualTo("/tools?tool=ceph&action=ceph-pools"));
            Assert.That(ToolsPageRules.CephHubPath("labo", ToolsPageRules.CephZoneAction), Is.EqualTo("/tools?tool=ceph&dc=labo&action=ceph-zone"));
            Assert.That(ToolsPageRules.CephHubPath("labo", null), Is.EqualTo("/tools?tool=ceph&dc=labo"));
            Assert.That(palette, Does.Contain("t.IsCephAction ? ToolsPageRules.CephHubPath(null, t.Id)"), "un ancien nom (pools, OSD, redémarrer Ceph) ouvre la tuile Ceph, l'action choisie");
            Assert.That(palette, Does.Contain("ToolsPageRules.CephHubPath(null, ToolsPageRules.CephZoneAction)"), "maintenance par zone trouvée aussi");
        });
    }

    [Test]
    public void CephTile_WhenAnActionIsNotPermitted_ShouldBeGreyedWithItsReason()
    {
        var (_, page, markup) = Sources();
        Assert.Multiple(() =>
        {
            Assert.That(markup, Does.Contain("Disabled=\"@(reason is not null)\" DisabledReason=\"@reason\" ShowReason=\"true\""), "carte grisée, raison écrite dessous");
            Assert.That(page, Does.Contain("CephActionReason(ToolInfo action) => MissingRightText(action)"), "même règle que l'ancienne tuile");
            Assert.That(page, Does.Contain("action.Setup && !WholeDatacenter("), "Configurer Ceph : datacenter entier seulement");
            Assert.That(page, Does.Contain("CephReason(id) is not null"), "Continuer refuse une action grisée");
            Assert.That(page, Does.Contain("tool.Hub ? ToolCatalog.CephActions.Any(Offered) || ZoneTileOffered"), "tuile Ceph offerte si une action l'est");
        });
    }

    [Test]
    public void NodeJoinTile_WhenListed_ShouldSitNextToMaintenanceAndOpenTheJoinDialogUnderTheButtonRight()
    {
        var (catalog, page, markup) = Sources();
        var join = catalog[catalog.IndexOf("new(ToolIds.NodeJoin,", StringComparison.Ordinal)..];
        join = join[..join.IndexOf("new(ToolIds.", 10, StringComparison.Ordinal)];
        Assert.Multiple(() =>
        {
            Assert.That(catalog.IndexOf("new(ToolIds.Maintenance,", StringComparison.Ordinal), Is.LessThan(catalog.IndexOf("new(ToolIds.NodeJoin,", StringComparison.Ordinal)));
            Assert.That(catalog.IndexOf("new(ToolIds.NodeJoin,", StringComparison.Ordinal), Is.LessThan(catalog.IndexOf("new(ToolIds.ReturnGuests,", StringComparison.Ordinal)), "juste après la maintenance");
            Assert.That(join, Does.Contain("\"bi-hdd-rack\"").And.Contain("Group: ToolGroup.Nodes").And.Contain("Accès, vérifications, réseau, cluster, matériel"));
            Assert.That(markup, Does.Contain("<NodeJoinDialog @ref=\"_Join\"").And.Contain("_Join!.ShowAsync()"), "la fenêtre de la fiche datacenter, telle quelle");
            Assert.That(page, Does.Contain("await _Join.ShowAsync()"), "ouverte d'elle-même après le choix du datacenter");
            Assert.That(page, Does.Contain("_Access.IsViewingAs").And.Contain("MissingRightOn(Capabilities.NodesMaintenance, Dc)"), "droit du bouton de l'onglet Nœuds, jamais en « voir comme »");
            Assert.That(markup, Does.Contain("var reason = tool.IsNodeJoin ? MissingRightText(tool) : null;").And.Contain("disabled=\"@(reason is not null)\""), "tuile grisée avec sa raison");
        });
    }
}
