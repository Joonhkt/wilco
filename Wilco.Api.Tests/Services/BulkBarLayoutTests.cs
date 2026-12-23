using System.Text.RegularExpressions;
using Entities.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Inventory and Docker page: the bulk action bar (BulkBar) floats at the bottom of the screen, below the list, only
///     when rows are checked (checking never moves the list, search and filters stay free); the inventory columns always leave room for
///     the name ("By host" view on a narrow screen: names gone, "Name" header overlapped).
/// </summary>
[TestFixture]
public sealed partial class BulkBarLayoutTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("BulkBarTop_ShouldHaveOnePlaceOverAHarmlessZoneOfEachPageWithABar", BulkBarTop_ShouldHaveOnePlaceOverAHarmlessZoneOfEachPageWithABar),
            ("BulkBarTop_OnTheInventory_ShouldFitTheFixedHeightOfTheTilesSoTheListNeverJumps", BulkBarTop_OnTheInventory_ShouldFitTheFixedHeightOfTheTilesSoTheListNeverJumps),
            ("BulkBarTop_OnTheInventory_ShouldShareItsCellWithTheTilesSoItNeverCoversTheSearch", BulkBarTop_OnTheInventory_ShouldShareItsCellWithTheTilesSoItNeverCoversTheSearch),
            ("""MediumWidth_ShouldFoldColumnsAtTheComputedThresholds ("Vms/VmInventory.razor.css", "inv", true)""", () => MediumWidth_ShouldFoldColumnsAtTheComputedThresholds("Vms/VmInventory.razor.css", "inv", true)),
            ("""MediumWidth_ShouldFoldColumnsAtTheComputedThresholds ("Docker/DockerPage.razor.css", "dk", false)""", () => MediumWidth_ShouldFoldColumnsAtTheComputedThresholds("Docker/DockerPage.razor.css", "dk", false)),
            ("""BulkBar_ShouldSitUnderTheList ("Vms/VmInventory.razor")""", () => BulkBar_ShouldSitUnderTheList("Vms/VmInventory.razor")),
            ("""BulkBar_ShouldSitUnderTheList ("Docker/DockerPage.razor")""", () => BulkBar_ShouldSitUnderTheList("Docker/DockerPage.razor")),
            ("BulkBarTop_ShouldRestOverTheZoneWithoutPushingAnything", BulkBarTop_ShouldRestOverTheZoneWithoutPushingAnything),
            ("BulkBarMenu_WhenTheBarWraps_ShouldStayOnTheButtonsRowAtTheRight", BulkBarMenu_WhenTheBarWraps_ShouldStayOnTheButtonsRowAtTheRight),
            ("InventoryColumns_ShouldComeFromInventoryColumns_AndLeaveRoomForTheName", InventoryColumns_ShouldComeFromInventoryColumns_AndLeaveRoomForTheName),
            ("BulkBar_ShouldFloatAtTheBottomOnlyWithASelection", BulkBar_ShouldFloatAtTheBottomOnlyWithASelection),
            ("BulkBarTop_ShouldStickUnderTheHeaderAndOpenItsPanelBelow", BulkBarTop_ShouldStickUnderTheHeaderAndOpenItsPanelBelow),
            ("DockerColumns_ShouldComeFromDockerColumns", DockerColumns_ShouldComeFromDockerColumns),
            ("BulkBar_WhenOnAPhone_ShouldNeverShrinkAButtonBelowItsLabel", BulkBar_WhenOnAPhone_ShouldNeverShrinkAButtonBelowItsLabel),
            ("BulkBar_WhenWrappedOnTheDockerPage_ShouldStillFloatAlongTheList", BulkBar_WhenWrappedOnTheDockerPage_ShouldStillFloatAlongTheList));

        // <summary>
        // Bar at the top (My account; laid on top): each page that has a bulk bar gives it a single slot
        // (BulkBarTopSlot, two slots of the same name would crash it), just before an area where it is not in the way (key figure tiles,
        // title of a PBS's Content, header of the scheduler card): no page title, tabs, selector, filters,
        // search or checkboxes between the slot and that area (on the PBS tabs, the click on Jobs did not get through).
        // </summary>
        void BulkBarTop_ShouldHaveOnePlaceOverAHarmlessZoneOfEachPageWithABar()
        {
            const string slot = "<BulkBarTopSlot/>";
            var zones = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["VmInventory.razor"] = "class=\"inv-tiles\"", ["DockerPage.razor"] = "class=\"dk-tiles\"", ["VulnerabilitiesReport.razor"] = "class=\"vr-tiles\"",
                ["PbsContentPanel.razor"] = "class=\"px-section-title\"", ["BackupPlannerPage.razor"] = "class=\"bp-card-head\"",
                ["ReverseProxyList.razor"] = "class=\"px-section rpl-box\""
            };
            string[] guarded = ["<h1", "type=\"search\"", "type=\"checkbox\"", "filters-bar", "vr-bar", "<SearchBox", "<DetailTabs", "dc-tabs", "<MultiSelect", "search-input"];
            var files = Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), "Wilco.Web"), "*.razor", SearchOption.AllDirectories)
                .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                .Select(f => (Name: Path.GetFileName(f), Markup: File.ReadAllText(f)))
                .ToList();
            var withBar = files.Where(f => f.Markup.Contains("<BulkBar ", StringComparison.Ordinal)).Select(f => f.Name).ToList();
            var withSlot = files.Where(f => f.Markup.Contains(slot, StringComparison.Ordinal)).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(withBar, Has.Count.GreaterThanOrEqualTo(5), "Inventaire, Docker, Failles, PBS, planificateur");
                Assert.That(withSlot.Select(f => f.Name), Is.EquivalentTo(withBar), "une place seulement sur les pages qui ont une barre");
                foreach (var (name, markup) in withSlot)
                {
                    var place = markup.IndexOf(slot, StringComparison.Ordinal);
                    Assert.That(markup.IndexOf(slot, place + 1, StringComparison.Ordinal), Is.EqualTo(-1), $"{name} : une seule place");
                    var zone = markup.IndexOf(zones[name], place, StringComparison.Ordinal);
                    Assert.That(zone, Is.GreaterThan(place), $"{name} : la zone recouverte suit la place");
                    foreach (var mark in guarded)
                    {
                        var hit = markup.IndexOf(mark, place, StringComparison.Ordinal);
                        Assert.That(hit < 0 || hit > zone, Is.True, $"{name} : {mark} entre la place et la zone, la barre le cacherait");
                    }

                    if (markup.Contains("<BulkBar ", StringComparison.Ordinal))
                        Assert.That(place, Is.LessThan(markup.IndexOf("<BulkBar ", StringComparison.Ordinal)), $"{name} : la place est avant la liste");
                }

                Assert.That(files.Where(f => f.Markup.Contains("<SectionOutlet SectionName=\"@PageSections.BulkBarTop\"/>", StringComparison.Ordinal))
                    .Select(f => f.Name), Is.EqualTo(new[] { "BulkBarTopSlot.razor" }), "la place passe toujours par BulkBarTopSlot");
            });
        }

        void BulkBarTop_OnTheInventory_ShouldFitTheFixedHeightOfTheTilesSoTheListNeverJumps()
        {
            // The bar (up to 200 px over three rows) made the box bigger, the list jumped down.
            var root = RepositoryRoot();
            var site = ReadSource(Path.Combine(root, "Wilco.Web", "wwwroot", "css", "proxmox.css"));
            var bar = ReadSource(Path.Combine(root, "Wilco.Web", "Shared", "Components", "Proxmox", "BulkBar.razor.css"));

            Assert.Multiple(() =>
            {
                Assert.That(site, Does.Contain(".gbar-stack { --gbar-h: 6.25rem; }").And.Contain(".gbar-stack > .inv-tiles { min-height: var(--gbar-h); }"),
                    "la case a une hauteur d'au moins celle de la barre, quelle que soit la largeur");
                Assert.That(site, Does.Contain(".gbar-stack > .gbar-top-slot { display: grid; }"), "la barre remplit la case et recouvre les tuiles");
                Assert.That(bar, Does.Contain(".gbar-stack .gbar.gbar-top { align-self: stretch; }"));
                Assert.That(bar, Does.Contain(".gbar-stack .gbar-top .gbar-actions ::deep .pw { display: flex; flex-wrap: nowrap;"), "une seule rangée de boutons compacts");
                Assert.That(bar, Does.Contain("min-height: 40px; padding: 0 0.7rem;"), "boutons compacts, icône à gauche");
                Assert.That(bar, Does.Contain("font-size: 1.25rem;"), "nombre plus petit, toujours en évidence");
                Assert.That(bar, Does.Contain("align-items: baseline;"), "« VM » et les nœuds à droite du nombre, sur une ligne");
            });
        }

        void BulkBarTop_OnTheInventory_ShouldShareItsCellWithTheTilesSoItNeverCoversTheSearch()
        {
            // The bar, taller than the tiles, covered half of the search field.
            var root = RepositoryRoot();
            var markup = ReadSource(Path.Combine(root, "Wilco.Web", "Pages", "Vms", "VmInventory.razor"));
            var site = ReadSource(Path.Combine(root, "Wilco.Web", "wwwroot", "css", "proxmox.css"));
            var bar = ReadSource(Path.Combine(root, "Wilco.Web", "Shared", "Components", "Proxmox", "BulkBar.razor.css"));
            var stack = markup.IndexOf("<div class=\"gbar-stack\">", StringComparison.Ordinal);

            Assert.Multiple(() =>
            {
                Assert.That(stack, Is.GreaterThan(0));
                Assert.That(stack, Is.LessThan(markup.IndexOf("<BulkBarTopSlot/>", StringComparison.Ordinal)));
                Assert.That(site, Does.Contain(".gbar-stack { display: grid; }").And.Contain(".gbar-stack > * { grid-area: 1 / 1; min-width: 0; }")
                    .And.Contain(".gbar-stack > .gbar-top-slot { position: static; height: auto; }"), "repère et tuiles dans la même case : la zone prend la plus haute");
                Assert.That(bar, Does.Contain(".gbar-stack .gbar.gbar-top {").And.Contain("position: relative"), "la barre est dans le flux de la case");
            });
        }

        // <summary>
        // Medium width (1200 px window, sidebar open, list of about 900 px): columns fold so that the name keeps
        // its room, without sideways scrolling; each threshold of the style sheet is the one computed by the pure core.
        // </summary>
        void MediumWidth_ShouldFoldColumnsAtTheComputedThresholds(string stylesheet, string container, bool inventory)
        {
            var css = Page(stylesheet);
            var thresholds = inventory ? InventoryColumns.Thresholds : DockerColumns.Thresholds;

            Assert.Multiple(() =>
            {
                Assert.That(css, Does.Contain($"container: {container} / inline-size"));
                foreach (var (column, below) in thresholds)
                {
                    var query = ColumnFit.Query(container, below);
                    var start = css.IndexOf(query, StringComparison.Ordinal);
                    Assert.That(start, Is.GreaterThan(0), $"{query} absente");
                    if (start > 0)
                        Assert.That(css[start..css.IndexOf('}', css.IndexOf('{', start) + 1)], Does.Contain($"th:nth-child({column.Position})"));
                }
            });
        }

        void BulkBar_ShouldSitUnderTheList(string page)
        {
            var markup = Page(page);
            var filters = markup.IndexOf("filters-bar", StringComparison.Ordinal);
            var list = markup.IndexOf("</SortableTable>", StringComparison.Ordinal);
            var bar = markup.IndexOf("<BulkBar ", StringComparison.Ordinal);

            Assert.Multiple(() =>
            {
                Assert.That(filters, Is.GreaterThan(0));
                Assert.That(bar, Is.GreaterThan(list), "barre sous la liste : la recherche et les filtres restent libres");
                Assert.That(markup.IndexOf("<BulkBar ", bar + 1, StringComparison.Ordinal), Is.EqualTo(-1), "une seule barre");
            });
        }

        void BulkBarTop_ShouldRestOverTheZoneWithoutPushingAnything()
        {
            var css = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Shared", "Components", "Proxmox", "BulkBar.razor.css"));
            var site = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "wwwroot", "css", "proxmox.css"));

            Assert.Multiple(() =>
            {
                Assert.That(TopRule().Match(css).Value, Does.Contain("position: absolute").And.Contain("margin: 0"), "posée par-dessus, hors du flux");
                Assert.That(site, Does.Contain(".gbar-top-slot { position: sticky; top: 0.5rem; z-index: 21; height: 0; }"),
                    "repère de hauteur nulle, collé en haut au défilement");
                Assert.That(site, Does.Contain(".pbs-content > .gbar-top-slot { top: 3.75rem; z-index: 19; }"),
                    "PBS : sous les onglets collants au défilement, jamais dessus");
            });
        }

        // <summary>
        // "⋯" menu of the bar: when the buttons wrap, "⋯" follows them onto their row, far right, in
        // both thresholds where the bar wraps; its menu stays anchored on the right, absolutely positioned under its button (never "fixed").
        // </summary>
        void BulkBarMenu_WhenTheBarWraps_ShouldStayOnTheButtonsRowAtTheRight()
        {
            var css = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Shared", "Components", "Proxmox", "BulkBar.razor.css"));

            Assert.Multiple(() =>
            {
                Assert.That(MenuRule().Match(css).Value, Does.Contain("position: absolute").And.Contain("right: 0"), "menu sous son bouton, ancré à droite d'office");
                Assert.That(WrapDots().Count(css), Is.EqualTo(2), "« ⋯ » après les boutons dans les deux seuils de retour à la ligne (860 et 1180 px)");
                Assert.That(WrapAnchors().Count(css), Is.Zero, "plus d'ancrage à gauche : « ⋯ » est à droite");
                Assert.That(css, Does.Not.Contain("position: fixed"), "aucun repère fixe dans la barre");
                Assert.That(css, Does.Contain(".bottom-bar .gbar-actions ::deep .pw-menu { top: auto; bottom: calc(100% + 0.375rem); }"), "barre en bas : les menus ▾ s'ouvrent vers le haut");
            });
        }

        void BulkBar_WhenOnAPhone_ShouldNeverShrinkAButtonBelowItsLabel()
        {
            var css = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Shared", "Components", "Proxmox", "BulkBar.razor.css"));
            var phone = css[css.IndexOf("@media (max-width: 639px)", StringComparison.Ordinal)..];

            // The Inventory's "Copy" (basis 0 next to the power one, basis auto) fell to 26 px: its text ran over the number.
            Assert.Multiple(() =>
            {
                Assert.That(phone[..phone.IndexOf("::deep .bb-btn > i", StringComparison.Ordinal)], Does.Contain("::deep .bb-btn { flex: 1 1 0; flex-direction: row; gap: 0.35rem; min-width: max-content;"));

                // "Start" and "Shut down" (power): at 393 px their text touched the button edge; below 420 px the color carries the meaning, not the icon.
                var small = css[css.IndexOf("@media (max-width: 420px)", StringComparison.Ordinal)..];
                Assert.That(small, Does.Contain("::deep .pw-btn > i { display: none; }"), "texte de l'alimentation à l'aise sous 420 px");
            });
        }

        void InventoryColumns_ShouldComeFromInventoryColumns_AndLeaveRoomForTheName()
        {
            var markup = Page("Vms/VmInventory.razor");
            var css = Page("Vms/VmInventory.razor.css");

            Assert.Multiple(() =>
            {
                Assert.That(FixedWidth().Matches(markup).Select(m => m.Value), Is.Empty, "largeurs des colonnes : InventoryColumns, comptées dans TableMinWidth");
                Assert.That(markup, Does.Contain("--inv-table-min: @(InventoryColumns.TableMinWidth"));
                Assert.That(css, Does.Contain("min-width: var(--inv-table-min)"));
                Assert.That(css, Does.Contain(ColumnFit.Query("inv", InventoryColumns.TableMinWidth + 2)).And.Contain("max-height: none"),
                    "la page seule défile (cadre sans hauteur max) ; défilement de côté seulement sous la largeur du tableau, bordures comprises");
                Assert.That(InventoryColumns.Fixed, Has.Count.EqualTo(ColumnWidth().Count(markup)), "chaque colonne fixe est comptée");
            });
        }

        void BulkBar_ShouldFloatAtTheBottomOnlyWithASelection()
        {
            var markup = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Shared", "Components", "Proxmox", "BulkBar.razor"));
            var css = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Shared", "Components", "Proxmox", "BulkBar.razor.css"));

            Assert.Multiple(() =>
            {
                Assert.That(markup, Does.Contain("@if (Count > 0)"), "rien sans sélection : aucune place réservée");
                Assert.That(BarRule().Match(css).Value, Does.Contain("position: sticky").And.Contain("bottom:"), "flottante en bas de l'écran");
                Assert.That(PanelRule().Match(css).Value, Does.Contain("bottom:"), "panneau au-dessus de la barre");
            });
        }

        void BulkBarTop_ShouldStickUnderTheHeaderAndOpenItsPanelBelow()
        {
            var markup = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Shared", "Components", "Proxmox", "BulkBar.razor"));
            var css = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Shared", "Components", "Proxmox", "BulkBar.razor.css"));

            Assert.Multiple(() =>
            {
                Assert.That(markup, Does.Contain("<SectionContent SectionName=\"@PageSections.BulkBarTop\">"));
                Assert.That(TopRule().Match(css).Value, Does.Contain("top: 0").And.Contain("bottom: auto"), "en haut de son repère, collé en haut au défilement");
                Assert.That(css, Does.Contain(".gbar-top .gbar-panel { top:").And.Contain(".gbar-top .gbar-menu { top:"), "panneau et menu sous la barre");
            });
        }

        void DockerColumns_ShouldComeFromDockerColumns()
        {
            var markup = Page("Docker/DockerPage.razor");

            Assert.Multiple(() =>
            {
                Assert.That(FixedWidth().Matches(markup).Select(m => m.Value), Is.Empty);
                Assert.That(markup, Does.Contain("--dk-table-min: @(DockerColumns.TableMinWidth"));
            });
        }

        // <summary>
        // Bar sticky within its frame only: a wrapper of its own (div) kept it under the last row, off screen (Docker page);
        // the wrapper makes no box.
        // </summary>
        void BulkBar_WhenWrappedOnTheDockerPage_ShouldStillFloatAlongTheList() =>
            Assert.Multiple(() =>
            {
                Assert.That(Page("Docker/DockerPage.razor"), Does.Contain("<div class=\"dkp-bulk\">\r\n                <BulkBar ").Or.Contain("<div class=\"dkp-bulk\">\n                <BulkBar "));
                Assert.That(Page("Docker/DockerPage.razor.css"), Does.Contain(".dkp-bulk { display: contents; }"));
            });
    }

    private static string Page(string relative) => ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", relative));

    [GeneratedRegex(@"width:\s*\d+px")]
    private static partial Regex FixedWidth();

    [GeneratedRegex(@"InventoryColumns\.Width\(")]
    private static partial Regex ColumnWidth();

    [GeneratedRegex(@"> \.gbar-dots \{ order: 4;")]
    private static partial Regex WrapDots();

    [GeneratedRegex(@"(?m)^\.gbar\s*\{[^}]*\}")]
    private static partial Regex BarRule();

    [GeneratedRegex(@"(?m)^\.gbar-panel\s*\{[^}]*\}")]
    private static partial Regex PanelRule();

    [GeneratedRegex(@"(?m)^\.gbar-menu\s*\{[^}]*\}")]
    private static partial Regex MenuRule();

    [GeneratedRegex(@"@container gbar \(max-width: (?:860|1180)px\) and \(min-width: 610px\) \{\s*(?:\.gbar-bar:has\(\.pw\) )?\.gbar-menu \{ right: auto; left: 0; \}")]
    private static partial Regex WrapAnchors();

    [GeneratedRegex(@"(?m)^\.gbar\.gbar-top\s*\{[^}]*\}")]
    private static partial Regex TopRule();
}
