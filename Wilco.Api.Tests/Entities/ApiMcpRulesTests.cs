using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Connecteur.Zone;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Pure cores of the API and MCP: preparation of the portal role depending on the PVE version, masking of secrets written in French,
///     bounded lists that say what is missing, unread privileges, rates, veto reads, preview identifiers.
/// </summary>
[TestFixture]
public sealed class ApiMcpRulesTests
{
    [Test]
    public void Build_WhenThePortalRestartsAService_ShouldChooseTheAgentPrivilegeByPveVersion()
    {
        var lines = IdentityPrep.Build([], IdentityPrep.PortalPrivileges("redemarrerservice,demarrer"));

        var portal = lines.Single(l => l.Command.Contains("--roleid " + IdentityPrep.PortalRole, StringComparison.Ordinal)).Command;

        Assert.Multiple(() =>
        {
            Assert.That(portal, Does.Contain("pveversion | grep -q 'pve-manager/8' && GA=" + TokenCommands.Pve8GuestAgentPrivilege));
            Assert.That(portal, Does.Contain("GA=VM.GuestAgent.Unrestricted"));
            Assert.That(portal, Does.Contain("--privs \"$GA,VM.PowerMgmt\""));
        });
    }

    [Test]
    public void Build_WhenThePortalHasNoAgentGesture_ShouldWriteThePrivilegesAsTheyAre()
    {
        var portal = IdentityPrep.Build([], IdentityPrep.PortalPrivileges("demarrer")).Single(l => l.Command.Contains("--roleid " + IdentityPrep.PortalRole, StringComparison.Ordinal));

        Assert.That(portal.Command, Is.EqualTo($"pvesh create /access/roles --roleid {IdentityPrep.PortalRole} --privs VM.PowerMgmt"));
    }

    [TestCase("mot de passe : S3cret!")]
    [TestCase("motdepasse=S3cret!")]
    [TestCase("Mot de passe: S3cret!")]
    [TestCase("mdp=S3cret!")]
    [TestCase("passe : S3cret!")]
    public void MaskClientOutput_WhenThePasswordIsWrittenInFrench_ShouldMaskIt(string line)
    {
        var masked = InfraMcpRules.MaskClientOutput(line);

        Assert.That(masked, Does.Not.Contain("S3cret").And.Contain(InfraMcpRules.ClientMasked));
    }

    [Test]
    public void MaskClientOutput_WhenTheLineHasNoSecret_ShouldKeepIt() =>
        Assert.That(InfraMcpRules.MaskClientOutput("passer à l'étape 2 : fait"), Is.EqualTo("passer à l'étape 2 : fait"));

    [Test]
    public void ReadyTemplateOptions_WhenAListIsCut_ShouldSayHowManyMore()
    {
        var options = new ReadyTemplateOptionsDto
        {
            Vms = [.. Enumerable.Range(100, 5).Select(i => new ReadyVmDto { VmId = i, Name = "vm" + i, Node = "pve1" })]
        };

        var text = InfraMcpRules.ReadyTemplateOptions(options, 2);

        Assert.That(text, Does.Contain(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Mcp_List_More, 3)));
    }

    [Test]
    public void MassPreview_WhenTheAsideListIsCut_ShouldSayHowManyMore()
    {
        var text = InfraMcpRules.MassPreview("stop", "DC", [], ["a", "b", "c", "d"], 0, "id", null, 1);

        Assert.That(text, Does.Contain(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Mcp_List_More, 3)));
    }

    [Test]
    public void Evaluate_WhenEveryPathOfAPrivilegeIsUnread_ShouldNotGrantIt()
    {
        var input = new PveTokenRights.Input("wilco@pve!app", new Dictionary<string, IReadOnlySet<string>>(), null, null, ["pve1"], [])
        {
            Unread = new HashSet<string>(PveTokenRights.ReadPlan(["pve1"], [], null, 0).Append("/storage"), StringComparer.Ordinal)
        };

        var rights = PveTokenRights.Evaluate(input, DateTimeOffset.UnixEpoch);

        Assert.Multiple(() =>
        {
            Assert.That(rights.Privileges.Count(p => p.Granted), Is.Zero, "rien de lu, rien d'accordé");
            Assert.That(rights.Privileges.All(p => p.Unverified), Is.True, "non vérifié, sans coche");
        });
    }

    [TestCase(100L, 100)]
    [TestCase(119L, 119)]
    [TestCase(60L, 60)]
    [TestCase(600L, 600)]
    [TestCase(30L, 30)]
    public void Bucket_WhenTheLimitIsNotAMultipleOf60_ShouldStillGiveThatManyPerMinute(long perMinute, int expected)
    {
        var (limit, tokens, period) = RateLimitRules.Bucket(perMinute);

        Assert.Multiple(() =>
        {
            Assert.That(limit, Is.EqualTo(expected));
            Assert.That(tokens * (60.0 / period.TotalSeconds), Is.EqualTo(expected).Within(0.001));
        });
    }

    [TestCase(61L)]
    [TestCase(119L)]
    [TestCase(7919L)]
    public void Bucket_WhenTheLimitHasNoCommonDivisorWith60_ShouldStillRefillAboutEverySecond(long perMinute) =>
        Assert.That(RateLimitRules.Bucket(perMinute).Period, Is.LessThanOrEqualTo(TimeSpan.FromSeconds(2)), "la file courte n'attend jamais la minute");

    [TestCase("nodes/agent/status", true)]
    [TestCase("nodes/agent/qemu/100/status/current", true)]
    [TestCase("nodes/pve1/qemu/100/agent/network-get-interfaces", true)]
    [TestCase("nodes/agent/qemu/100/agent/exec", false)]
    [TestCase("nodes/pve1/qemu/100/agent", false)]
    [TestCase("nodes/pve1/qemu/100/agent/file-read", false)]
    public void Autorise_WhenANodeIsNamedAgent_ShouldJudgeOnlyTheAgentPosition(string path, bool expected) =>
        Assert.That(LecturesAutorisees.Autorise(HttpMethod.Get, path), Is.EqualTo(expected));

    [Test]
    public void RawLines_WhenTheFileEndsWithANewLine_ShouldNotCountAnEmptyLine() =>
        Assert.That(InfraMcpRules.RawLines("a;b\nc;d\n"), Is.EqualTo(new[] { "a;b", "c;d" }));

    [Test]
    public void ScrubRequest_WhenAFieldIsEmpty_ShouldTreatItAsMissing()
    {
        var scrub = InfraMcpRules.ScrubRequest("", " ceph-vm ");

        Assert.Multiple(() =>
        {
            Assert.That(scrub.Pg, Is.Null);
            Assert.That(scrub.Pool, Is.EqualTo("ceph-vm"));
        });
    }

    [Test]
    public void DatacenterTest_WhenTheSavedDatacenterHasFallbacksAndAPinnedCa_ShouldKeepItsDestination()
    {
        var saved = new DatacenterDto
        {
            Id = "dc1", Name = "DC1", ApiUrl = "https://pve1.example.test:8006", TokenId = "wilco@pve!app", FallbackUrls = ["https://pve2.example.test:8006"],
            TlsCaCertificate = "-----BEGIN CERTIFICATE-----\nMIIB\n-----END CERTIFICATE-----"
        };

        var request = InfraMcpRules.DatacenterTest(saved, saved.ApiUrl, saved.TokenId, null, true, null);

        Assert.Multiple(() =>
        {
            Assert.That(request.FallbackUrls, Is.EqualTo(saved.FallbackUrls));
            Assert.That(request.TlsCaCertificate, Is.EqualTo(saved.TlsCaCertificate));
            Assert.That(global::Entities.Validation.ProxmoxValidator.StoredSecretDestination(saved, request), Is.Null, "secret enregistré repris");
        });
    }

    [Test]
    public void DatacenterTest_WhenTheAddressIsAnother_ShouldNotTakeTheSavedFallbacksNorCa()
    {
        var saved = new DatacenterDto
        {
            Id = "dc1", Name = "DC1", ApiUrl = "https://pve1.example.test:8006", TokenId = "wilco@pve!app", FallbackUrls = ["https://pve2.example.test:8006"],
            TlsCaCertificate = "-----BEGIN CERTIFICATE-----\nMIIB\n-----END CERTIFICATE-----"
        };

        var request = InfraMcpRules.DatacenterTest(saved, "https://autre.example.test:8006", saved.TokenId, "secret", true, null);

        Assert.Multiple(() =>
        {
            Assert.That(request.FallbackUrls, Is.Empty);
            Assert.That(request.TlsCaCertificate, Is.Null);
        });
    }

    [Test]
    public void AmbiguousHost_WhenANameIsAPbsAndADatacenter_ShouldRefuseUnlessThePbsIdIsGiven()
    {
        var dc = new DatacenterDto { Id = "dc1", Name = "backup", ApiUrl = "https://pve1.example.test:8006", TokenId = "wilco@pve!app", Number = 3 };

        Assert.Multiple(() =>
        {
            Assert.That(InfraMcpRules.AmbiguousHost("backup", "pbs-1", dc), Does.Contain("pbs-1").And.Contain("3"));
            Assert.That(InfraMcpRules.AmbiguousHost("pbs-1", "pbs-1", dc), Is.Null);
            Assert.That(InfraMcpRules.AmbiguousHost("backup", "pbs-1", null), Is.Null);
        });
    }

    [Test]
    public void MajorPreviewId_WhenTheArrivalStoragesChange_ShouldChangeTheId()
    {
        var state = new NodeMajorUpgradeDto { Node = "pve1", From = "8.4", To = "9.0" };

        var first = InfraMcpRules.MajorPreviewId("dc1", "pve1", state, [], new Dictionary<string, string> { ["pve2"] = "local-lvm" });
        var other = InfraMcpRules.MajorPreviewId("dc1", "pve1", state, [], new Dictionary<string, string> { ["pve2"] = "ceph-vm" });

        Assert.Multiple(() =>
        {
            Assert.That(other, Is.Not.EqualTo(first));
            Assert.That(InfraMcpRules.ArrivalStoragesLine(new Dictionary<string, string> { ["pve2"] = "local-lvm" }), Does.Contain("pve2=local-lvm"));
        });
    }

    [Test]
    public void MaintenancePreviewId_WhenTheRunTimeChanges_ShouldChangeTheId()
    {
        var preview = new MaintenancePreviewDto { Datacenter = new DatacenterRef("dc1", "DC1", DatacenterProtection.Test), Node = "pve1" };
        var night = DateTimeOffset.UnixEpoch.AddHours(22);

        Assert.Multiple(() =>
        {
            Assert.That(InfraMcpRules.MaintenancePreviewId("schedule_maintenance", "dc1", preview, night.AddHours(-8)),
                Is.Not.EqualTo(InfraMcpRules.MaintenancePreviewId("schedule_maintenance", "dc1", preview, night)));
            Assert.That(InfraMcpRules.MaintenancePreviewId("schedule_maintenance", "dc1", preview, night),
                Is.EqualTo(InfraMcpRules.MaintenancePreviewId("schedule_maintenance", "dc1", preview, night.ToOffset(TimeSpan.FromHours(1)))), "même instant, même aperçu");
        });
    }

    [Test]
    public void IsLive_WhenTheKeyIsPastItsEffectiveExpiry_ShouldBeFalse()
    {
        var created = DateTimeOffset.UnixEpoch;

        Assert.Multiple(() =>
        {
            Assert.That(ApiTokenRules.IsLive("entra-oid", created, created.AddDays(90), null, 7, created.AddDays(8)), Is.False, "droits figés : 7 jours");
            Assert.That(ApiTokenRules.IsLive("entra-oid", created, created.AddDays(90), null, 7, created.AddDays(6)), Is.True);
            Assert.That(ApiTokenRules.IsLive("entra-oid", created, created.AddDays(90), created, 7, created.AddDays(1)), Is.False, "révoquée");
        });
    }

    [Test]
    public void ApiDeadline_WhenTheCommandHasAMaximum_ShouldLeaveTheRemoteTimeoutDecide()
    {
        Assert.Multiple(() =>
        {
            Assert.That(GuestCommandRules.ApiDeadline(60), Is.EqualTo(TimeSpan.FromSeconds(60 + GuestCommandRules.MarginSeconds)));
            Assert.That(GuestCommandRules.TimedOut(false, GuestCommandRules.TimeoutExitCode), Is.True, "code 124 du timeout distant");
            Assert.That(GuestCommandRules.TimedOut(false, 0), Is.False);
            Assert.That(GuestCommandRules.WebDeadline, Is.GreaterThan(GuestCommandRules.ApiDeadline(GuestCommandRules.MaxSeconds)));
        });
    }

    [Test]
    public void PveTokenAclCommand_WhenTheTokenIdHasAQuote_ShouldEscapeIt() =>
        Assert.That(TokenCommands.PveTokenAclCommand("x'; rm -rf / #@pve!app"), Is.EqualTo("pveum aclmod / -token 'x'\\''; rm -rf / #@pve!app' -role " + TokenCommands.PveRole));

    [Test]
    public void FindDatacenter_WhenGivenByNumberOrRouteName_ShouldFindTheSameOne()
    {
        (string Id, string Name, int Number)[] all = [("dc-a", "Lyon Lab", 1), ("dc-b", "Paris", 2)];

        Assert.Multiple(() =>
        {
            Assert.That(InfraMcpRules.FindDatacenter(all.Select(d => new Box(d)).ToList(), b => b.D, "2")?.D.Id, Is.EqualTo("dc-b"));
            Assert.That(InfraMcpRules.FindDatacenter(all.Select(d => new Box(d)).ToList(), b => b.D, "lyon-lab")?.D.Id, Is.EqualTo("dc-a"));
            Assert.That(InfraMcpRules.FindDatacenter(all.Select(d => new Box(d)).ToList(), b => b.D, " LYON LAB ")?.D.Id, Is.EqualTo("dc-a"));
        });
    }

    private sealed record Box((string Id, string Name, int Number) D);
}
