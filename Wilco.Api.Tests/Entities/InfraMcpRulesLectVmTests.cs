using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Texts of the MCP reads of VMs and CTs: one line per object, "no result" if empty, cut at the limit, never a secret.</summary>
[TestFixture]
public sealed class InfraMcpRulesLectVmTests
{
    [Test]
    public void LectGeneric_WhenEmptyOrOverTheLimit_ShouldSayNoneOrCutAtTheLimit()
    {
        var rows = new[] { "a", "b", "c" }.Select((n, i) => new DeletedGuestDto { DatacenterId = "d", VmId = 100 + i, Name = n, LastStorage = "nas", LastBackup = DateTimeOffset.UnixEpoch }).ToList();

        var empty = InfraMcpRules.LectGeneric(Array.Empty<DeletedGuestDto>(), 10);
        var cut = InfraMcpRules.LectGeneric(rows, 2);

        Assert.Multiple(() =>
        {
            Assert.That(empty, Is.EqualTo(Messages.Mcp_List_Empty));
            Assert.That(cut, Does.Contain("100 a").And.Contain("101 b").And.Not.Contain("102 c"));
            Assert.That(cut, Does.Contain(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Mcp_List_More, 1)));
        });
    }

    [Test]
    public void LectGeneric_WhenAnObjectHasAListAndASecretNamedField_ShouldListItsItemsAndHideTheSecret()
    {
        var overview = new DockerOverviewDto
        {
            PublicKey = "ssh-ed25519 AAAA", KeyFingerprint = "SHA256:xyz", StacksDir = "/opt/stacks",
            Hosts = [new DockerHostDto { DatacenterId = "d", DatacenterName = "lab", VmId = 120, VmName = "docker1", Address = "10.0.0.5", User = "wilco", StacksDir = "/opt/stacks" }]
        };

        var text = InfraMcpRules.LectGeneric(overview, 10);

        var secret = InfraMcpRules.LectGeneric(new { Name = "x", Password = "hunter2", ApiToken = "abc", HasPassword = true }, 10);

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("/opt/stacks").And.Contain("120 docker1").And.Contain("10.0.0.5"));
            Assert.That(secret, Does.Contain("password : ***").And.Contain("api token : ***").And.Not.Contain("hunter2").And.Not.Contain("abc"));
        });
    }

    [Test]
    public void LectGeneric_WhenNothingIsRead_ShouldSayNone()
    {
        Assert.That(InfraMcpRules.LectGeneric(null, 10), Is.EqualTo(Messages.Mcp_List_Empty));
    }

    [Test]
    public void DockerStackFiles_WhenTheEnvFileHoldsValues_ShouldShowOnlyTheVariableNames()
    {
        var files = new DockerStackFilesDto { Stack = "web", ComposeFile = "compose.yaml", Compose = "services:\n  app:\n    image: nginx\n", Env = "# note\nDB_PASSWORD=hunter2\nPORT=80\n" };

        var text = InfraMcpRules.DockerStackFiles(files, 100);

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("image: nginx").And.Contain("DB_PASSWORD").And.Contain("PORT"));
            Assert.That(text, Does.Not.Contain("hunter2").And.Not.Contain("=80"));
        });
    }

    [Test]
    public void DockerStackFiles_WhenTheComposeIsLongerThanTheLimit_ShouldCutIt()
    {
        var files = new DockerStackFilesDto { Stack = "web", ComposeFile = "compose.yaml", Compose = string.Join('\n', Enumerable.Range(1, 5).Select(i => "line" + i)) };

        var text = InfraMcpRules.DockerStackFiles(files, 2);

        Assert.That(text, Does.Contain("line2").And.Not.Contain("line3").And.Contain(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Mcp_List_More, 3)));
    }

    [Test]
    public void LectRecent_WhenLongerThanTheLimit_ShouldKeepTheLastItems()
    {
        var points = Enumerable.Range(1, 5).Select(i => new RrdPoint { Time = DateTimeOffset.UnixEpoch.AddMinutes(i), Cpu = i }).ToList();

        var text = InfraMcpRules.LectRecent(points, 2);

        Assert.That(text.Split('\n'), Has.Length.EqualTo(2));
    }

    [Test]
    public void ShownUpids_WhenTheTaskIsScrubbed_ShouldRenderOnlyTheShownUpid()
    {
        var task = new TaskDto
        {
            Upid = "UPID:pve-node-09:0001:0002:0003:qmstart:105:svc-api@pve:", UpidText = "UPID:un autre nœud:0001:0002:0003:qmstart:105:-:",
            DatacenterId = "dc", DatacenterName = "dc", Node = "un autre nœud"
        };
        var plain = new TaskDto { Upid = "UPID:pve-node-01:0001:0002:0003:qmstart:101:root@pam:", DatacenterId = "dc", DatacenterName = "dc", Node = "pve-node-01" };

        var text = InfraMcpRules.LectGeneric(InfraMcpRules.ShownUpids([task, plain]), 50);

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Not.Contain("pve-node-09").And.Not.Contain("svc-api"), "ni le nœud ni le compte masqués");
            Assert.That(text, Does.Contain("UPID:un autre nœud:"));
            Assert.That(text, Does.Contain("UPID:pve-node-01:"), "tâche non masquée : son UPID");
        });
    }
}
