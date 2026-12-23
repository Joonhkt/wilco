using System.Globalization;
using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Design of the pages (Tools, Reports, Backups and PBS, Ceph, Firewall, bulk bars): table headers aligned with
///     their cells, pills and chips never stuck together (at least 6 px between two), bulk bars that fit on a phone.
/// </summary>
[TestFixture]
public sealed partial class OpsDesignSpacingTests
{
    [Test]
    public void Pills_ShouldNeverTouchEachOther()
    {
        var faults = new List<string>();
        (string File, string Selector)[] table =
        [
            ("Pages/Tools/NodeTuningPanel.razor.css", ".tune-pills"),
            ("wwwroot/css/proxmox.css", ".report-pills"),
            ("Pages/Reports/ServicesReport.razor.css", ".svr-pills-plain"),
            ("Pages/Datacenters/DatacenterFirewall.razor.css", ".dfw-chips"),
            ("Pages/Ceph/CephPage.razor.css", ".ceph-badges"),
            ("Pages/Ceph/CephPage.razor.css", ".ceph-detail .ceph-osd-counts"),
            ("Pages/Vms/VmInventory.razor.css", ".inv-kinds"),
        ];

        foreach (var (file, selector) in table)
        {
            var rule = Regex.Match(Css(file), $@"(?m)^{Regex.Escape(selector)}\s*\{{[^}}]*\}}");
            var gap = GapRule().Match(rule.Value);
            if (!rule.Success)
                faults.Add($"{selector} introuvable dans {file}");
            else if (!gap.Success)
                faults.Add($"{selector} sans gap");
            else if (Rem(gap.Groups[1].Value) < 0.375)
                faults.Add($"{selector} : moins de 6 px entre deux pastilles");
        }

        Assert.That(faults, Is.Empty, string.Join("\n", faults));
    }

    /// <summary>An opacity on the line trapped its ⋯ menu: translucent, and under the next disabled line (click on "Edit" lost).</summary>
    [Test]
    public void DisabledBackupJob_ShouldDimItsContentNotItsMenu()
    {
        var css = Css("wwwroot/css/proxmox.css");
        Assert.Multiple(() =>
        {
            Assert.That(Regex.IsMatch(css, @"(?m)^\.dcb-job-off\s*\{[^}]*opacity"), Is.False, "opacité sur la ligne entière");
            Assert.That(css, Does.Contain(".dcb-job-off > :not(.vm-more) { opacity: 0.65; }"));
        });
    }

    private static double Rem(string value) => value.EndsWith("px", StringComparison.Ordinal)
        ? double.Parse(value[..^2], CultureInfo.InvariantCulture) / 16
        : double.Parse(value[..^3], CultureInfo.InvariantCulture);

    [GeneratedRegex(@"gap:\s*([0-9.]+(?:rem|px))")]
    private static partial Regex GapRule();

    private static string Css(string file) => ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", file));
}
