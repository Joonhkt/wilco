using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Entities;

/// <summary>Encryption of the Ceph network (msgr2): reading of the modes, state, Health item, commands, simulated database of the fake Proxmox.</summary>
[TestFixture]
public sealed class CephNetworkRulesTests
{
    private static readonly DatacenterRecord _Dc = new() { Id = "dc", Name = "Paris", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" };

    [Test]
    public void Read_WhenKeysAreMissing_ShouldUseTheCephDefaultCrcSecure()
    {
        var network = CephNetworkRules.Read(Json("{}"));
        Assert.That(network, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(network!.ClusterMode, Is.EqualTo(CephNetworkRules.DefaultMode));
            Assert.That(network.State, Is.EqualTo(CephNetworkState.Crc));
        });
    }

    [Test]
    public void Read_WhenTheAnswerIsNotAnObject_ShouldBeNull()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CephNetworkRules.Read(null), Is.Null);
            Assert.That(CephNetworkRules.Read(Json("[]")), Is.Null);
        });
    }

    [Test]
    public void Read_WhenModesAreSet_ShouldNormalizeAndGiveTheState()
    {
        var all = CephNetworkRules.Read(Json("""{"global":{"ms_cluster_mode":"Secure,  crc","ms_service_mode":"secure crc","ms_client_mode":"secure"}}"""));
        var one = CephNetworkRules.Read(Json("""{"global":{"ms_cluster_mode":"secure crc"}}"""));
        Assert.Multiple(() =>
        {
            Assert.That(all!.ClusterMode, Is.EqualTo("secure crc"));
            Assert.That(all.State, Is.EqualTo(CephNetworkState.Preferred), "CRC encore permis : préféré, pas chiffré");
            Assert.That(one!.State, Is.EqualTo(CephNetworkState.Partial));
        });
    }

    // "Encrypted" only when "secure" is enforced everywhere; "secure crc" stays "preferred" and keeps the Health item.
    [Test]
    public void Of_WhenSecureCrcEverywhere_ShouldSayPreferredNotEncryptedAndKeepTheHealthPoint()
    {
        var preferred = CephNetworkRules.Of("secure crc", "secure crc", "secure crc");
        var enforced = CephNetworkRules.Of("secure", "Secure", "secure");
        var finding = HealthService.CephNetworkFinding(_Dc, Overview(preferred, "paris", "lyon"));
        Assert.Multiple(() =>
        {
            Assert.That(preferred.State, Is.EqualTo(CephNetworkState.Preferred));
            Assert.That(enforced.State, Is.EqualTo(CephNetworkState.Secure));
            Assert.That(CephNetworkRules.Of("secure", "secure crc", "secure").State, Is.EqualTo(CephNetworkState.Preferred));
            Assert.That(finding, Is.Not.Null, "préféré : le point reste");
            Assert.That(finding!.Title, Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Sante_CephNetworkPreferred, 2)));
            Assert.That(HealthService.CephNetworkFinding(_Dc, Overview(enforced, "paris", "lyon")), Is.Null, "imposé : plus de point");
            Assert.That(CephNetworkRules.EnforceCommands(), Has.Count.EqualTo(3).And.All.EndsWith(" secure").And.None.Contains("restart"));
            Assert.That(CephNetworkRules.Enforces("secure crc"), Is.False);
        });
    }

    [TestCase("secure crc", true)]
    [TestCase("secure", true)]
    [TestCase("crc secure", false)]
    [TestCase("crc", false)]
    [TestCase("", false)]
    [TestCase(null, false)]
    public void PrefersSecure_ShouldLookAtTheFirstMode(string? mode, bool expected) =>
        Assert.That(CephNetworkRules.PrefersSecure(mode), Is.EqualTo(expected));

    [Test]
    public void Commands_ShouldSetTheThreeModesToSecureCrcWithoutRestart()
    {
        var commands = CephNetworkRules.Commands();
        Assert.Multiple(() =>
        {
            Assert.That(commands, Has.Count.EqualTo(3));
            Assert.That(commands, Has.All.StartsWith("ceph config set global ms_").And.All.EndsWith("\"secure crc\""));
            Assert.That(commands, Has.None.Contains("restart"));
        });
    }

    [Test]
    public void CephNetworkFinding_WhenTwoSitesAndClusterNotSecure_ShouldGiveAnInformationLinkedToTheWindow()
    {
        var finding = HealthService.CephNetworkFinding(_Dc, Overview(CephNetworkRules.Of("crc secure", "secure crc", "secure crc"), "paris", "lyon"));
        Assert.That(finding, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(finding!.Check, Is.EqualTo(HealthCheckIds.CephNetworkEncryption));
            Assert.That(finding.Severity, Is.EqualTo(HealthSeverity.Info));
            Assert.That(finding.Link, Does.EndWith("&action=" + HealthText.NetworkAction));
            Assert.That(HealthSolutionRules.IsInformationOnly(finding.Check), Is.True);
        });
    }

    [Test]
    public void CephNetworkFinding_WhenOneSiteSecureOrNotRead_ShouldBeNull()
    {
        var crc = CephNetworkRules.Of("crc secure", "crc secure", "crc secure");
        Assert.Multiple(() =>
        {
            Assert.That(HealthService.CephNetworkFinding(_Dc, Overview(crc, "paris", "paris")), Is.Null);
            Assert.That(HealthService.CephNetworkFinding(_Dc, Overview(CephNetworkRules.Of("secure", "crc", "crc"), "paris", "lyon")), Is.Null);
            Assert.That(HealthService.CephNetworkFinding(_Dc, Overview(null, "paris", "lyon")), Is.Null);
        });
    }

    [Test]
    public void FakePve_CephConfigValues_ShouldGiveOnlyTheKeysSetInTheConfigDb()
    {
        var options = new FakePveOptions { ClusterName = "pve-test", Seed = 1, NodeCount = 3, TaskDuration = TimeSpan.Zero };
        var state = new FakePveState(options);
        var node = $"{options.NodePrefix}-01";
        Assert.That(CephNetworkRules.Read(Element(state.CephConfigValues(node, CephNetworkRules.ConfigKeys)))!.State, Is.EqualTo(CephNetworkState.Crc));
        foreach (var key in new[] { CephNetworkRules.ClusterKey, CephNetworkRules.ServiceKey, CephNetworkRules.ClientKey })
            state.SetCephConfig("global", key, CephNetworkRules.TargetMode);
        Assert.That(CephNetworkRules.Read(Element(state.CephConfigValues(node, CephNetworkRules.ConfigKeys)))!.State, Is.EqualTo(CephNetworkState.Preferred));
    }

    private static CephOverviewDto Overview(CephNetworkEncryptionDto? network, params string[] sites) => new()
    {
        Datacenter = new DatacenterRef("dc", "Paris", DatacenterProtection.Test),
        Network = network,
        Hosts = [.. sites.Select((site, i) => new CephOsdHostDto { Name = $"pve{i + 1}", Site = site })]
    };

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static JsonElement Element(object value) => JsonSerializer.SerializeToElement(value);
}
