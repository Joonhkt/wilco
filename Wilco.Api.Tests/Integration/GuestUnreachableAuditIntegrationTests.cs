using Microsoft.Extensions.DependencyInjection;
using Entities.Constants;
using Entities.Models;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Qualification of the VM page: a power action started when Proxmox no longer answers (the lock reading fails before the
///     write) is audited as a failure, like any other refusal (FakePve + PostgreSQL).
/// </summary>
[TestFixture]
[Category("Integration")]
public sealed class GuestUnreachableAuditIntegrationTests
{
    private static readonly AppUser _Admin = new("alice", "alice@x", [UserRoles.DevOps], null, null);

    /// <summary>The inventory is kept a few seconds: the action finds its VM there and fails afterwards, or already fails to find it.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public async Task Power_WhenProxmoxIsUnreachable_ShouldAuditTheFailure(bool isInventoryKept)
    {
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var vm = (await client.GetDataAsync<DashboardDto>($"/api/dashboard?datacenterId={dc.Id}&refresh=true")).Guests
            .First(g => g is { Type: GuestType.Qemu, IsTemplate: false, Status: "running" });
        var guests = factory.Services.GetRequiredService<IGuestOperationsService>();
        factory.Network.Kill("fake-pve.test");
        if (!isInventoryKept)
            factory.Services.GetRequiredService<IInventoryService>().Invalidate(dc.Id);

        var error = await Assert.CatchAsync<ApiException>(() => guests.PowerAsync(dc.Id, vm.VmId, PowerAction.Reboot, _Admin, CancellationToken.None));
        factory.Network.Revive("fake-pve.test");
        var audit = await client.GetStringAsync($"/api/audit?action={AuditActions.FromPower(PowerAction.Reboot)}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(error!.Message, Does.Contain("injoignable"), "refus lisible");
            Assert.That(audit, Does.Contain($"\"success\":false").And.Contain(vm.Name), "échec audité");
        });
    }
}
