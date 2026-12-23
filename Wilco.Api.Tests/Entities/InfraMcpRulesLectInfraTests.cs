using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Texts of the MCP reads of the infrastructure: one line per object, "no result" if empty, cut at the limit.</summary>
[TestFixture]
public sealed class InfraMcpRulesLectInfraTests
{
    [Test]
    public void AvailabilityLines_WhenEmptyOrOverTheLimit_ShouldSayNoneOrCutAtTheLimit()
    {
        var row = (string name) => new AvailabilityRowDto { Kind = AvailabilityKind.Node, Name = name, Days30 = new AvailabilityFiguresDto { Percent = 99.5, Outages = 2 } };
        var empty = InfraMcpRules.AvailabilityReport(new AvailabilityReportDto(), 10);
        var cut = InfraMcpRules.AvailabilityReport(new AvailabilityReportDto { Rows = [row("pve1"), row("pve2"), row("pve3")] }, 2);

        Assert.Multiple(() =>
        {
            Assert.That(empty, Does.EndWith(Messages.Mcp_List_Empty));
            Assert.That(cut, Does.Contain("pve1").And.Contain("pve2").And.Not.Contain("pve3").And.Contain("99.5").Or.Contain("99,5"));
            Assert.That(cut, Does.Contain(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Mcp_List_More, 1)));
        });
    }

    [Test]
    public void ClusterOptions_WhenNothingIsSet_ShouldSayNoOptionAndOtherwiseListOnlyTheSetOnes()
    {
        var none = InfraMcpRules.ClusterOptions(new ClusterOptionsDto());
        var some = InfraMcpRules.ClusterOptions(new ClusterOptionsDto { Values = new ClusterOptionsValues { MigrationType = "secure", CrsAutoRebalance = true } });

        Assert.Multiple(() =>
        {
            Assert.That(none, Is.EqualTo(Messages.Mcp_Lect_NoOptions));
            Assert.That(some, Does.Contain("migration.type").And.Contain("secure").And.Contain("crs.ha-auto-rebalance"));
            Assert.That(some, Does.Not.Contain("fencing"));
        });
    }

    [Test]
    public void ReverseProxyLine_WhenAPasswordIsSet_ShouldNeverShowIt()
    {
        var proxy = new ReverseProxyDto { Id = "p1", Name = "traefik", Address = "10.0.0.1", Port = 8080, HasSecret = true, Username = "wilco" };

        var line = InfraMcpRules.ReverseProxy(proxy);

        Assert.That(line, Does.Contain("traefik").And.Contain("10.0.0.1:8080").And.Contain(Messages.Mcp_Lect_Secret).And.Contain(Messages.Mcp_Lect_Yes));
    }

    [Test]
    public void ReplicationLog_WhenLongerThanTheLimit_ShouldKeepTheLastLines()
    {
        var log = new ReplicationLogDto { Lines = ["a", "b", "c", "d"] };

        var text = InfraMcpRules.ReplicationLog("101-0", null, log, 2);

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("c").And.Contain("d").And.Not.Contain("\na\n"));
            Assert.That(InfraMcpRules.ReplicationLog("101-0", null, new ReplicationLogDto(), 2), Does.Contain("101-0"));
        });
    }

    [Test]
    public void DatacenterSheet_WhenTheDatacenterHasAToken_ShouldNotShowItsIdentifierNorTheSecret()
    {
        var dc = new DatacenterDto { Id = "d1", Name = "lab", ApiUrl = "https://10.0.0.2:8006", TokenId = "root@pam!secret-token-id", HasTokenSecret = true, Number = 3 };

        var text = InfraMcpRules.DatacenterSheet(dc);

        Assert.That(text, Does.Contain("lab").And.Not.Contain("secret-token-id"));
    }

    [Test]
    public void ServicesDetectStarted_WhenTheJobStarts_ShouldNameTheJobAndTheToolToFollowIt()
    {
        Assert.That(InfraMcpRules.ServicesDetectStarted(new ServicesDetectStartDto { JobId = "j-1" }), Does.Contain("j-1").And.Contain("get_services_progress"));
    }
}
