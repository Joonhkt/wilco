using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Texts of the MCP reads of health, audit, load and steering: short lines, cut lists, nothing from the heat map.</summary>
[TestFixture]
public sealed class InfraMcpRulesLectSante1Tests
{
    private static AuditEntryDto Entry(long id, string user) =>
        new() { Id = id, Timestamp = new DateTimeOffset(2026, 11, 13, 9, 0, 0, TimeSpan.Zero), UserEmail = user, Action = "VmStart", Success = true, EntityType = "VM", EntityName = "web1", IpAddress = "10.9.9.9" };

    [Test]
    public void AuditPageText_WhenEmptyOrOverTheLimit_ShouldSayNoneOrCutAtTheLimitAndGiveTheMarker()
    {
        var empty = InfraMcpRules.AuditPageText(new AuditPage(), 10);
        var cut = InfraMcpRules.AuditPageText(new AuditPage { Items = [Entry(3, "a@x.example"), Entry(2, "b@x.example")], Total = 12, NextCursor = 2 }, 1);
        // get_audit_summary returned "Detail parts : [{"k":"Rights_Audit_PasswordReset"…}]"; the detail as on the Audit screen.
        var parts = global::Entities.Localization.AuditDetail.Of(nameof(Messages.Audit_Action_ParameterRefused)).ToJson();
        var summary = InfraMcpRules.AuditSummary(new AuditSummaryDto { Entries = 4, Changes = [Entry(5, "c@x.example") with { DetailParts = parts }] }, 10);

        Assert.Multiple(() =>
        {
            Assert.That(empty, Is.EqualTo(Messages.Mcp_List_Empty));
            Assert.That(cut, Does.Contain("a@x.example").And.Not.Contain("b@x.example").And.Contain("12"));
            Assert.That(cut, Does.Contain(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Mcp_L12_AuditOlder, 2)));
            Assert.That(cut, Does.Not.Contain("10.9.9.9"), "l'adresse IP de l'appelant n'est pas dans la ligne");
            Assert.That(summary, Does.Contain("c@x.example").And.Contain(Messages.Audit_Action_ParameterRefused).And.Not.Contain("\"k\"").And.Not.Contain("Audit_Action_"));
        });
    }

    [Test]
    public void LoadReportText_WhenADatacenterHasAHeatmap_ShouldGiveTheBusiestHourNotEveryCell()
    {
        var cells = Enumerable.Range(0, 24).Select(h => new LoadHeatCellDto { Day = 1, Hour = h, Average = h, Max = h == 14 ? 99 : h, MaxAt = DateTimeOffset.UnixEpoch }).ToList();
        var report = new LoadReportDto
        {
            Datacenters = [new LoadDatacenterDto { DatacenterId = "dc1", DatacenterName = "Lyon", Heatmap = cells, GuestsRead = 3, GuestsTotal = 3 }]
        };

        var text = InfraMcpRules.LoadReportText(report, 5);

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("Lyon").And.Contain("Busiest hour").And.Contain("99"));
            Assert.That(text, Does.Not.Contain("Heatmap"));
            Assert.That(text.Split('\n').Length, Is.LessThan(30));
        });
    }

    [Test]
    public void LoadReportText_WhenTheBlockIsPartial_ShouldSayMyVmsOnlyAndNoClusterNorCounters()
    {
        // An account limited to VMs read "Total VMs: 0" and an empty "Cluster" line, without its RAM per VM.
        var report = new LoadReportDto
        {
            Datacenters =
            [
                new LoadDatacenterDto
                {
                    DatacenterId = "dc1", DatacenterName = "Lyon", Partial = true,
                    MemoryGuests = [new LoadMemoryGuestDto { VmId = 101, Name = "web-limite", Node = "pve1", Allocated = 1L << 30, Peak = 0.5 }]
                },
                new LoadDatacenterDto { DatacenterId = "dc2", DatacenterName = "Paris", GuestsRead = 3, GuestsTotal = 3 }
            ]
        };

        var text = InfraMcpRules.LoadReportText(report, 5);
        var partial = text[..text.IndexOf("Paris", StringComparison.Ordinal)];

        Assert.Multiple(() =>
        {
            Assert.That(partial, Does.Contain(Messages.Mcp_Load_Partial).And.Contain("web-limite"));
            Assert.That(partial, Does.Not.Contain(InfraMcpRules.PropertyLabel("GuestsTotal")!).And.Not.Contain(InfraMcpRules.PropertyLabel("Cluster")!));
            Assert.That(text[text.IndexOf("Paris", StringComparison.Ordinal)..], Does.Contain(InfraMcpRules.PropertyLabel("GuestsTotal")!).And.Not.Contain(Messages.Mcp_Load_Partial),
                "bloc entier : compteurs gardés, pas de note");
        });
    }

    [Test]
    public void VulnerabilityHistory_WhenAFindingIsOnANode_ShouldNameTheNodeNeverItsNumber()
    {
        // A node vulnerability read as "VM number: -1010830416".
        var at = new DateTimeOffset(2026, 11, 13, 1, 37, 0, TimeSpan.Zero);
        var key = HostSoftwareRules.NodeKey("pve1");
        var gone = HostSoftwareRules.NodeKey("pve-retire");
        var history = new VulnerabilityHistoryDto
        {
            Open = [new OpenFindingDto("dc1", key, "CVE-1", at), new OpenFindingDto("dc1", 104, "CVE-2", at), new OpenFindingDto("dc1", gone, "CVE-3", at)],
            Fixed = [new FixedFindingDto { DatacenterId = "dc1", VmId = key, GuestName = "pve1", VulnerabilityId = "CVE-4", Package = "vim", Version = "9", FirstSeen = at, FixedAt = at }]
        };

        var text = InfraMcpRules.VulnerabilityHistory(history, (dc, id) => dc == "dc1" && id == key ? "pve1" : null, 50);

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("pve1").And.Contain("104").And.Contain("CVE-3"));
            Assert.That(text, Does.Not.Contain(key.ToString(System.Globalization.CultureInfo.InvariantCulture)).And.Not.Contain(gone.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                "jamais le n° interne d'un nœud");
        });
    }

    [Test]
    public void LoadReportText_WhenThereIsNoDatacenter_ShouldSayNone()
    {
        Assert.That(InfraMcpRules.LoadReportText(new LoadReportDto(), 5), Does.Contain(Messages.Mcp_List_Empty));
    }

    [Test]
    public void LoadRawFile_WhenTheFileIsLongerThanTheLimit_ShouldShowTheHeaderAndTheFirstLines()
    {
        var text = InfraMcpRules.LoadRawFile("vm-metrics.csv", ["id;cpu", "1;2", "2;3", "3;4"], 2);
        var list = InfraMcpRules.LoadRawFiles([("vm-metrics.csv", 4, 2048)], 10);

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("id;cpu").And.Contain("1;2").And.Not.Contain("2;3"));
            Assert.That(text, Does.Contain(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Mcp_List_More, 2)));
            Assert.That(list, Does.Contain("vm-metrics.csv").And.Contain("4"));
        });
    }
}
