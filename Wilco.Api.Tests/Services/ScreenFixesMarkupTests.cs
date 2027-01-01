using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Check on screen: height of the filter bars, "⋯" of the tabs, header of the Inventory on a phone.</summary>
[TestFixture]
public sealed class ScreenFixesMarkupTests
{
    [TestCase("Pages/Vms/VmInventory.razor.css")]
    [TestCase("Pages/Tasks/TaskList.razor.css")]
    [TestCase("Pages/Audit/AuditList.razor.css")]
    public void FilterBars_WhenStyled_ShouldFixTheirHeightToTheFilterToken(string sheet)
    {
        var css = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", sheet));
        Assert.That(css, Does.Contain("height: var(--filter-h)"), sheet);
        Assert.That(css, Does.Not.Match(@"height:\s*(32|40)px"), "filtre ou pastille en px : la barre n'a qu'une hauteur");
    }

    [TestCase("wwwroot/css/proxmox.css", ".facet-toggle {")]
    [TestCase("Shared/Components/SortableTable/SortableTable.razor.css", ".fit-cols-btn {")]
    public void FilterBarButtons_WhenStyled_ShouldHaveTheFilterHeight(string sheet, string selector)
    {
        // Tasks: toggles, "Columns" and export of a filter bar at the height of the filters.
        var css = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", sheet));
        var start = css.IndexOf(selector, StringComparison.Ordinal);
        Assert.That(css[start..css.IndexOf('}', start)], Does.Contain("height: var(--filter-h)"), selector);
    }

    [TestCase("Pages/Tools/GuestAgentPage.razor")]
    [TestCase("Pages/EtatWilco/EtatWilcoPage.razor")]
    public void PageTables_WhenRendered_ShouldUseTheCommonDataTable(string page)
    {
        // A page table looks like the Inventory (.data-table, proxmox.css), never a bare "table".
        var markup = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", page));
        Assert.That(markup, Does.Contain("<table class=\"data-table").And.Not.Contain("<table class=\"table"), page);
    }

    /// <summary>The theme paints the action buttons with "html:root": without ":root", a button still waiting for its code looked ready.</summary>
    [TestCase(":root .dialog-footer .btn-primary:disabled {")]
    [TestCase(":root .dialog-footer .btn-danger:disabled {")]
    [TestCase(":root[data-theme=\"dark\"] .btn:is(:disabled, .disabled) {")]
    public void DisabledButtons_WhenStyled_ShouldWinOverTheColorOfTheTheme(string selector)
    {
        var css = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "wwwroot/css/proxmox.css"));
        Assert.That(css, Does.Match("(?m)^" + System.Text.RegularExpressions.Regex.Escape(selector)));
    }

    [Test]
    public void TabFitMoreButton_WhenStyled_ShouldBeTheSquareOfThePageIcons()
    {
        var css = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "wwwroot", "css", "proxmox.css"));
        var start = css.IndexOf(".tab-fit-morebtn {", StringComparison.Ordinal);
        var rule = css[start..css.IndexOf('}', start)];
        Assert.That(rule, Does.Contain("width: var(--btn-icon-h-page)").And.Contain("height: var(--btn-icon-h-page)"));
    }

    [Test]
    public void InventoryHeader_WhenPhone_ShouldWrapInsteadOfOverflowing()
    {
        var css = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Vms", "VmInventory.razor.css"));
        Assert.That(css, Does.Contain(".inv-head[data-row-fit] { flex-wrap: wrap !important;"));
    }
    [Test]
    public void ConnectorExplorer_WhenTheIntegrationsAreRead_ShouldShowEachCardBeforeTheServicesAnswer()
    {
        // An unreachable service (10 s timeout) left the whole tab on the spinner: the cards show, each with its own spinner.
        var page = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Integrations", "ConnectorExplorer.razor"));
        var load = page[page.IndexOf("private async Task LoadAsync()", StringComparison.Ordinal)..];
        load = load[..load.IndexOf("\n    }", StringComparison.Ordinal)];
        Assert.That(load.IndexOf("StateHasChanged();", StringComparison.Ordinal), Is.GreaterThan(0).And.LessThan(load.IndexOf("await reads", StringComparison.Ordinal)));
    }

    [Test]
    public void InventoryKindCounts_WhenDeletedRowsAreShown_ShouldCountThem()
    {
        // "Deleted" status: the VM and LXC pills said 0 above the lines of the deleted VMs.
        var code = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Vms", "VmInventory.razor.cs"));
        var counts = code[code.IndexOf("private InventoryKindCounts KindCounts", StringComparison.Ordinal)..];
        Assert.That(counts[..counts.IndexOf(';', StringComparison.Ordinal)], Does.Contain("DeletedShown(TypeKey)"));
    }

    [Test]
    public void InventoryKindCounts_WhenNoDeletedStatusIsChosen_ShouldNotCountTheDeletedRows()
    {
        // The "VM" pill said 32 under a "30 VM" tile: the lines of deleted VMs only count under the "Deleted" status.
        var code = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Vms", "VmInventory.razor.cs"));
        var counts = code[code.IndexOf("private InventoryKindCounts KindCounts", StringComparison.Ordinal)..];
        Assert.That(counts[..counts.IndexOf(';', StringComparison.Ordinal)], Does.Contain("_Statuses.Contains(DeletedStatus) ? DeletedShown(TypeKey)"));
    }

    [Test]
    public void HaToolTile_WhenShown_ShouldSayThePageTitle()
    {
        // "Enable HA" opened "Put the VMs under HA": the title fits in the tile, tile and page say the same thing.
        var catalog = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Services", "ToolCatalog.cs"));
        var ha = catalog[catalog.IndexOf("new(ToolIds.Ha,", StringComparison.Ordinal)..];
        Assert.That(ha[..ha.IndexOf("\n        new(", StringComparison.Ordinal)], Does.Not.Contain("Short:"));
    }

    [Test]
    public void ProxmoxAlertsCard_WhenTheTokenLacksARight_ShouldNameItInsteadOfProxmoxRawText()
    {
        // Refused read: raw "Permission check failed (/, Sys.Audit)" under the datacenter name; the missing right is stated plainly.
        var markup = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Settings", "ProxmoxAlertsCard.razor"));
        Assert.That(markup, Does.Contain("BackupCoverageRules.MissingPrivilege(").And.Not.Contain("row.State?.Error is { } unread ? unread :"));
    }

    [Test]
    public void ReplicateDialog_WhenNoVmCanBeReplicated_ShouldNotBlameTheTargets()
    {
        // VM on shared storage: its line already says "nothing to replicate"; the alert "no other node has the same ZFS storage" would be wrong.
        var markup = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Health", "HealthReplicateDialog.razor"));
        var alert = markup.IndexOf("Aucun autre nœud n'a le même stockage ZFS actif", StringComparison.Ordinal);
        Assert.That(markup[Math.Max(0, alert - 250)..alert], Does.Contain("plan.Vms.Any(v => v.Eligible)"));
    }

    [Test]
    public void NotificationGrouping_WhenSeveralChannelsShareALine_ShouldListThemInTheSameOrderEveryTime()
    {
        // Mail then Teams on one line, Teams then Mail on the next: the order followed the write time to the second.
        var at = new DateTimeOffset(2026, 10, 14, 10, 0, 0, TimeSpan.Zero);
        NotificationDto N(long id, NotificationChannel channel, int seconds) => new() { Id = id, Channel = channel, Subject = "Santé", CreatedAt = at.AddSeconds(seconds) };

        var groups = NotificationGrouping.Group([N(1, NotificationChannel.Teams, 0), N(2, NotificationChannel.Email, -1), N(3, NotificationChannel.Email, -300), N(4, NotificationChannel.Teams, -301)]);

        Assert.That(groups.Select(g => g.Select(n => n.Channel)), Is.EqualTo(new[]
        {
            new[] { NotificationChannel.Email, NotificationChannel.Teams }, [NotificationChannel.Email, NotificationChannel.Teams]
        }));
    }
}
