using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>Production armed by passkey: an action launched alone, outside a job, passes under the signature its window asks for, and only that one.</summary>
[TestFixture]
public sealed class DirectActionPasskeyIntegrationTests
{
    private const int VmId = 107;
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    private static async Task<(HttpClient Client, string Datacenter)> ProductionAsync(ApiFactory factory)
    {
        await factory.InitializeFakePveAsync();
        var client = factory.CreateClient();
        await ProductionPasskeyTestSetup.SetForTesterAsync(factory.Services);
        return (client, (await ApiFactory.CreateDatacenterAsync(client)).Id);
    }

    private static async Task<string> DoAsync(HttpClient client, string datacenter, string action)
    {
        var guest = $"/api/datacenters/{datacenter}/guests/{VmId}/";
        using var response = action switch
        {
            AuditActions.Start => await client.PostAsJsonAsync(guest + "power", new PowerRequest { Action = PowerAction.Start }),
            AuditActions.Firewall => await client.PostAsJsonAsync(guest + "firewall/rules",
                new FirewallRuleRequest { Type = "in", Action = "ACCEPT", Proto = "tcp", Dport = "443" }),
            _ => await client.PostAsJsonAsync(guest + "backups", new BackupRequest { Storage = "nfs-backup" })
        };
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        return body!.Success ? "ok" : $"{body.Error!.Code}: {body.Error.Message}";
    }

    [TestCase(AuditActions.Start)]
    [TestCase(AuditActions.Firewall)]
    [TestCase(AuditActions.Backup)]
    public async Task Action_WhenSigned_ShouldPass(string action)
    {
        var factory = await _Hosts.GetAsync();
        var (client, datacenter) = await ProductionAsync(factory);
        using var _ = client;
        await ProductionPasskeyTestSetup.SignAsync(client, datacenter, PasskeyPlan.ForGuest(GuestType.Qemu, VmId, action));

        Assert.That(await DoAsync(client, datacenter, action), Is.EqualTo("ok"));
        var audit = (await client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?datacenterId={datacenter}&action={action}", ApiFactory.Json))!.Data!;
        Assert.That(audit.Items.Select(e => e.OperationNumber?[..4]), Is.EqualTo(PasskeyPlan.ForGuest(GuestType.Qemu, VmId, action).Gestures), "une ligne, le numéro signé");
    }

    [TestCase(AuditActions.Start, VmId, AuditActions.Firewall, TestName = "Action_WhenAnotherActionIsSigned_ShouldBeRefused")]
    [TestCase(AuditActions.Firewall, 104, AuditActions.Firewall, TestName = "Action_WhenAnotherVmIsSigned_ShouldBeRefused")]
    public async Task Action_WhenTheSignatureIsForSomethingElse_ShouldBeRefused(string signed, int vmId, string action)
    {
        var factory = await _Hosts.GetAsync();
        var (client, datacenter) = await ProductionAsync(factory);
        using var _ = client;
        await ProductionPasskeyTestSetup.SignAsync(client, datacenter, PasskeyPlan.ForGuest(GuestType.Qemu, vmId, signed));

        Assert.That(await DoAsync(client, datacenter, action), Does.StartWith(ApiErrorCodes.DatacenterLocked));
    }

    [Test]
    public async Task Action_WhenDoneAgainAfterASignatureForOne_ShouldBeRefused()
    {
        var factory = await _Hosts.GetAsync();
        var (client, datacenter) = await ProductionAsync(factory);
        using var _ = client;
        await ProductionPasskeyTestSetup.SignAsync(client, datacenter, PasskeyPlan.ForGuest(GuestType.Qemu, VmId, AuditActions.Firewall));

        var first = await DoAsync(client, datacenter, AuditActions.Firewall);
        var second = await DoAsync(client, datacenter, AuditActions.Firewall);

        Assert.That((first, second == "ok"), Is.EqualTo(("ok", false)), second);
    }
}
