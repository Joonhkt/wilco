using System.Text.Json;
using Entities.Resources;

namespace Wilco.Api.Tests.Services;

/// <summary>Last touch-ups of the Ceph, Tools and Lab screens, and of the help: what is checked in the sources.</summary>
[TestFixture]
public sealed class FinishingFixesMarkupTests
{
    private static string Read(params string[] parts) => RepositoryFiles.ReadSource(Path.Combine([RepositoryFiles.RepositoryRoot(), .. parts]));

    [Test]
    public void FullPoolBar_ShouldUseARealCssClass()
    {
        var dialog = Read("Wilco.Web", "Pages", "Ceph", "CephCleanupDialog.razor");
        var css = Read("Wilco.Web", "wwwroot", "css", "proxmox.css");

        Assert.That(dialog, Does.Not.Contain("usage-danger"));
        Assert.That(css, Does.Contain(".usage-critical"));
        Assert.That(dialog, Does.Contain("usage-critical"));
    }

    [Test]
    public void OsdPutBack_InEnglish_ShouldNotSayEnable()
    {
        var dialog = Read("Wilco.Web", "Pages", "Ceph", "CephOsdActionDialog.razor");
        var english = JsonDocument.Parse(Read("Entities", "Resources", "Ui", "en", "ceph.json")).RootElement;

        Assert.That(dialog, Does.Not.Contain("CephOsdAction.In => T(\"Remettre\")"));
        Assert.That(dialog, Does.Contain("CephOsdAction.In => T(\"Remettre@@osd\")"));
        Assert.That(english.GetProperty("Remettre@@osd").GetString(), Is.EqualTo("Put back in"));
    }

    [Test]
    public void ToolsNodesCounter_ShouldCountTheGreyedAddNodeTileLikeTheGrid()
    {
        var code = Read("Wilco.Web", "Pages", "Tools", "ToolsPage.razor.cs");
        var start = code.IndexOf("private string GroupCount(", StringComparison.Ordinal);

        Assert.That(code[start..(start + 400)], Does.Contain("Offered(t) || t.IsNodeJoin"));
    }

    [Test]
    public void JoinNodes_WhenTheReadFails_ShouldNotKeepTheNodesOfAnotherDatacenter()
    {
        var code = Read("Wilco.Web", "Pages", "Tools", "ToolsPage.razor.cs");

        Assert.That(code, Does.Contain("_JoinNodes = overview.Data?.Nodes ?? [];").And.Not.Contain("?? _JoinNodes;"));
    }

    [Test]
    public void LaboStorages_WhenTheDatacenterChangedDuringTheRead_ShouldIgnoreTheStaleAnswer()
    {
        var page = Read("Wilco.Web", "Pages", "Labo", "LaboSettingsPage.razor");
        var start = page.IndexOf("private async Task LoadDatacenterAsync(", StringComparison.Ordinal);
        var body = page[start..page.IndexOf("private async Task OnDatacenterChangedAsync", StringComparison.Ordinal)];

        Assert.That(body, Does.Contain("datacenterId != _Settings?.DatacenterId"));
        Assert.That(body.IndexOf("datacenterId != _Settings?.DatacenterId", StringComparison.Ordinal), Is.LessThan(body.IndexOf("_Storages = storages.Data", StringComparison.Ordinal)));
    }

    [Test]
    public void Docs_ShouldNameTheButtonsOfTheScreens()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Read("docs", "docker.md"), Does.Not.Contain("À la main seulement : **Tester**"));
            Assert.That(Read("docs", "en", "docker.md"), Does.Not.Contain("Manually only: **Test**"));
            Assert.That(Read("docs", "en", "ceph.md"), Does.Not.Contain("**Clean**"));
        });
    }

    [Test]
    public void KernelPurgePartial_WithOneKernelEach_ShouldNotCarryAPluralNoun()
    {
        var text = string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Sante_Fix_Kernels_Partial, 1, 2, "pve1", 1, " 6.8.12-4-pve", "300 Mo");

        Assert.That(text, Does.Not.Contain("1 noyaux").And.Not.Contain("1 gardés").And.Not.Contain("1 noyau purgés").And.Not.Contain("sur 2 sur"));
    }

    [Test]
    public void RbdUsage_WhenTwoStoragesPointToTheSamePool_ShouldReadItsImagesOnce()
    {
        var code = Read("Wilco.Api", "Services", "CephSetupService.Cleanup.cs");
        var start = code.LastIndexOf("RbdUsageAsync(", StringComparison.Ordinal);
        var body = code[start..(start + 2500)];

        // Two storages on the same pool (same namespace) list the same volumes: the pool is read only once.
        Assert.That(body, Does.Contain("readPools.Add("));
        Assert.That(body.IndexOf("readPools.Add(", StringComparison.Ordinal), Is.LessThan(body.IndexOf("/content", StringComparison.Ordinal)));
    }
}
