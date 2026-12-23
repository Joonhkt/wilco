using Entities.Models;

namespace Wilco.Api.Tests.Entities;

/// <summary>Requests carrying a secret never write it in their ToString (logs, error messages, debugger).</summary>
[TestFixture]
public sealed class SecretToStringTests
{
    private const string Secret = "11111111-2222-3333-4444-555555555555";

    private static readonly DatacenterUpsertRequest _Datacenter = new()
    {
        Name = "Paris", ApiUrl = "https://pve1.example.test:8006", TokenId = "manager@pve!wilco", TokenSecret = Secret
    };

    [Test]
    public void DatacenterUpsertRequest_ToString_ShouldHideTheSecretButSayItIsThere()
    {
        var text = _Datacenter.ToString();

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Not.Contain(Secret));
            Assert.That(text, Does.Contain("https://pve1.example.test:8006").And.Contain("manager@pve!wilco").And.Contain("***"));
            Assert.That((_Datacenter with { TokenSecret = null }).ToString(), Does.Contain("(vide)"));
        });
    }

    [Test]
    public void ConnectionTestRequest_ToString_ShouldHideTheSecretOfItsSettings()
    {
        var text = new ConnectionTestRequest { DatacenterId = "dc1", Settings = _Datacenter }.ToString();

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Not.Contain(Secret));
            Assert.That(text, Does.Contain("dc1").And.Contain("***"));
        });
    }

    [Test]
    public void IntegrationRequests_ToString_ShouldHideTheSecret()
    {
        var webhook = "https://example.webhook.office.com/webhookb2/" + Secret;
        var request = new IntegrationUpsertRequest { Enabled = true, Url = "smtp.example.test", Username = "wilco", Secret = webhook };

        Assert.Multiple(() =>
        {
            Assert.That(request.ToString(), Does.Not.Contain(Secret));
            Assert.That(request.ToString(), Does.Contain("smtp.example.test").And.Contain("***"));
            Assert.That(new IntegrationTestRequest { Settings = request, To = "it@example.test" }.ToString(), Does.Not.Contain(Secret));
        });
    }

    [Test]
    public void CloudInitUpdateRequest_ToString_ShouldHideThePassword()
    {
        var request = new CloudInitUpdateRequest { User = "debian", Password = Secret };

        Assert.Multiple(() =>
        {
            Assert.That(request.ToString(), Does.Not.Contain(Secret));
            Assert.That(request.ToString(), Does.Contain("debian").And.Contain("***"));
            Assert.That((request with { Password = null }).ToString(), Does.Contain("(inchangé)"));
        });
    }

    [Test]
    public void ConfigurationRequests_ToString_ShouldHideTheExportPassword()
    {
        var export = new ConfigurationExportRequest { Parts = ["a"], Password = Secret };
        var import = new ConfigurationImportRequest { ContentBase64 = "QUJD", Password = Secret };

        Assert.Multiple(() =>
        {
            Assert.That(export.ToString(), Does.Not.Contain(Secret).And.Contain("***"));
            Assert.That(import.ToString(), Does.Not.Contain(Secret).And.Not.Contain("QUJD").And.Contain("***"));
            Assert.That((export with { Password = null }).ToString(), Does.Contain("(vide)"));
            Assert.That((import with { Password = "" }).ToString(), Does.Contain("(vide)"));
        });
    }

    [Test]
    public void ConsoleTickets_ToString_ShouldHideTheVncTicketAndTheSession()
    {
        var dto = new ConsoleTicketDto { SessionId = "session-" + Secret, Password = "PVEVNC:" + Secret, VmId = 100, Node = "pve1" };
        var proxy = new Wilco.Api.Proxmox.PveVncProxy { Port = 5900, Ticket = "PVEVNC:" + Secret };
        var session = new Wilco.Api.Services.ConsoleSession("session-" + Secret, "dc1", "nodes/pve1/qemu/100", 5900, "PVEVNC:" + Secret, "user:1",
            DateTimeOffset.UnixEpoch);

        Assert.Multiple(() =>
        {
            Assert.That(dto.ToString(), Does.Not.Contain(Secret).And.Contain("100"));
            Assert.That(proxy.ToString(), Does.Not.Contain(Secret).And.Contain("5900"));
            Assert.That(session.ToString(), Does.Not.Contain(Secret).And.Contain("nodes/pve1/qemu/100"));
        });
    }

    [Test]
    public void GuacamoleRdpConnection_ToString_ShouldHideThePasswordOfTheVm()
    {
        var connection = new GuacamoleRdpConnection { Name = "vm (env, 3f2a9c)", ParentIdentifier = "9", Hostname = "172.21.30.12", Password = Secret };

        Assert.Multiple(() =>
        {
            Assert.That(connection.ToString(), Does.Not.Contain(Secret));
            Assert.That(connection.ToString(), Does.Contain("172.21.30.12").And.Contain("***"));
            Assert.That((connection with { Password = "" }).ToString(), Does.Contain("(vide)"));
        });
    }

    [Test]
    public void NodeShellTarget_ToString_ShouldHideTheJoinPassword()
    {
        var datacenter = new Wilco.Api.Data.DatacenterRecord { Id = "dc", Name = "dc", ApiUrl = "https://pve:8006", TokenId = "t@pve!t", TokenSecret = "s" };
        var target = new Wilco.Api.Services.NodeShellTarget(datacenter, Wilco.Api.Auth.AppUser.System, "pve1", "10.0.0.1",
            null, Input: "root-" + Secret);

        Assert.Multiple(() =>
        {
            Assert.That(target.ToString(), Does.Not.Contain(Secret));
            Assert.That(target.ToString(), Does.Contain("pve1").And.Contain("10.0.0.1").And.Contain("***"));
            Assert.That((target with { Input = null }).ToString(), Does.Contain("(aucune)"));
        });
    }
}
