using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Mcp;

namespace Wilco.Api.Tests.Entities;

/// <summary>Texts returned by the MCP server: displayed UPID, "yours" part, hidden node message, instructions, balloon, translated labels.</summary>
[TestFixture]
public sealed class McpEcranRulesTests
{
    private static readonly NodeSummary Pve1 = new() { DatacenterId = "dc1", Name = "pve1", DatacenterName = "Paris", GuestCount = 13, RunningGuestCount = 5 };

    [Test]
    public void GuestLife_WhenTaskUpidIsMasked_ShouldPrintTheShownUpid()
    {
        var entry = new GuestLifeEntryDto { At = DateTimeOffset.UnixEpoch, Upid = "UPID:secret:0001:0002:0003:qmstart:100:root@pam!jeton:", UpidText = "UPID:un autre nœud:0001:0002:0003:qmstart:100:-:" };

        var text = InfraMcpRules.GuestLife(new GuestLifeStoryDto([entry], null, null), 10);

        Assert.That(text, Does.Contain("un autre nœud").And.Not.Contain("secret").And.Not.Contain("root@pam"));
    }

    [Test]
    public void Node_WhenPersonSeesPartOfTheNode_ShouldSayHowManyAreTheirs()
    {
        Assert.Multiple(() =>
        {
            Assert.That(InfraMcpRules.NodeLine(Pve1, 0), Does.Contain("dont 0 à vous"));
            Assert.That(InfraMcpRules.NodeLine(Pve1, null), Is.EqualTo(InfraMcpRules.Node(Pve1)).And.Not.Contain("à vous"));
            Assert.That(InfraMcpRules.MineOf(Pve1, []), Is.EqualTo(0));
            Assert.That(InfraMcpRules.MineOf(Pve1, Enumerable.Range(1, 13).Select(i => new GuestSummary { DatacenterId = "dc1", DatacenterName = "Paris", VmId = i, Node = "pve1" })), Is.Null, "tout vu : rien à dire");
        });
    }

    [Test]
    public void NodeNotFoundOrHidden_ShouldNotNameTheTypedNodeNorBeMaskedAgain()
    {
        var message = string.Format(CultureInfo.CurrentCulture, Messages.Noeuds_Error_NotFoundOrHidden, "Paris");

        Assert.Multiple(() =>
        {
            Assert.That(message, Does.Contain("hors de vos droits").And.Not.Contain("mal écrit"));
            Assert.That(GuestMask.AskedIn(message, ["droits"]), Is.Null, "la saisie « droits » ne masque pas un mot du gabarit");
            Assert.That(GuestMask.AskedIn("autre", ["pve9"]), Is.Not.Null);
        });
    }

    [Test]
    public void Instructions_WhenToolsAreHidden_ShouldNotNameThem()
    {
        var narrow = LaboMcpExtensions.Instructions("Wilco", t => t is "get_guest" or "get_history", lab: false);
        var full = LaboMcpExtensions.Instructions("Wilco", _ => true);

        Assert.Multiple(() =>
        {
            Assert.That(narrow, Does.Contain("get_guest").And.Not.Contain("create_environment").And.Not.Contain("list_guests").And.Not.Contain("list_datacenters").And.Not.Contain("vmId:"));
            Assert.That(full, Does.Contain("create_environment").And.Contain("list_guests").And.Contain("vmId: the VMID").And.Contain("Never type confirmName"));
        });
    }

    [Test]
    public void BalloonText_ShouldReadAsSentenceNotJson()
    {
        var text = InfraMcpRules.BalloonText(new GuestBalloonDto(BalloonState.NoMargin, 2048, null, 1024, 0, null, 5));

        Assert.That(text, Does.Contain("État : aucune marge").And.Contain("RAM : 2").And.Not.Contain("{").And.Not.Contain("null").And.Not.Contain("NoMargin"));
    }

    [TestCase("Mcp_Prop_AverageReadBps")]
    [TestCase("Mcp_Prop_AverageWriteBps")]
    [TestCase("Mcp_Prop_ProposedPercent")]
    [TestCase("Mcp_Prop_RunningGuests")]
    [TestCase("Mcp_Prop_RevertSeconds")]
    [TestCase("Mcp_Prop_PbsName")]
    [TestCase("Mcp_Prop_Keep")]
    [TestCase("Mcp_Prop_Nightly")]
    [TestCase("Mcp_Prop_Matching")]
    [TestCase("Mcp_Prop_UpidText")]
    [TestCase("Mcp_Val_HostPowerState_Unknown")]
    [TestCase("Mcp_Val_HostPowerState_On")]
    [TestCase("Mcp_Val_HostPowerState_Off")]
    [TestCase("Mcp_Val_HostPowerState_PoweringOn")]
    [TestCase("Mcp_Val_HostPowerState_PoweringOff")]
    public void Label_ShouldExistInFrenchAndEnglish(string key)
    {
        Assert.Multiple(() =>
        {
            Assert.That(Messages.ResourceManager.GetString(key, new CultureInfo("fr")), Is.Not.Empty);
            Assert.That(Messages.ResourceManager.GetString(key, new CultureInfo("en")), Is.Not.Empty.And.Not.EqualTo(Messages.ResourceManager.GetString(key, new CultureInfo("fr"))));
        });
    }

    [Test]
    public void Connection_WhenDegraded_ShouldUseTheTranslatedState()
    {
        var status = new InfraStatusDto { Id = "dc1", Kind = EndpointKind.Pve, Name = "Labo", State = InfraState.Degraded };

        Assert.That(InfraMcpRules.Connection(status), Does.Contain("dégradée").And.Not.Contain("Degraded"));
    }
}
