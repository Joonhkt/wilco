using Entities.Models;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Identity gate of the bulk actions (<see cref="IGuestOperationsService.ConfirmShownAsync" />) on the fake Proxmox: a VM recreated under
///     the same number AND the same name (new markers) is refused; the same VM passes.
/// </summary>
[TestFixture]
[Category("Integration")]
public sealed class GuestIdentityGateIntegrationTests
{
    [Test]
    public async Task Gate_WhenTheVmWasRecreatedUnderTheSameNumberAndName_ShouldRefuseAndLetTheUntouchedOnePass()
    {
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var vms = (await client.GetDataAsync<DashboardDto>($"/api/dashboard?datacenterId={dc.Id}&refresh=true")).Guests
            .Where(g => g is { Type: GuestType.Qemu, IsTemplate: false, HaState: null }).OrderBy(g => g.VmId).ToList();
        var (old, same) = (vms[0], vms[1]);
        var guests = factory.Services.GetRequiredService<IGuestOperationsService>();
        var gate = await guests.ConfirmShownAsync(
            [new GuestTarget { DatacenterId = dc.Id, VmId = old.VmId, Name = old.Name }, new GuestTarget { DatacenterId = dc.Id, VmId = same.VmId, Name = same.Name }],
            CancellationToken.None);

        // Same number, same name: deleted then recreated (new MACs, uuid, creation date), between the confirmation and the action.
        var fake = factory.FakePveState.Guest(old.Node, "qemu", old.VmId);
        fake.Config.Remove("protection");
        fake.Status = "stopped";
        factory.FakePveState.Destroy(fake);
        var gone = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < gone && (await client.GetDataAsync<DashboardDto>($"/api/dashboard?datacenterId={dc.Id}&refresh=true")).Guests.Any(g => g.VmId == old.VmId))
            await Task.Delay(200);
        factory.FakePveState.CreateVm(old.Node, old.VmId, new Dictionary<string, string>
        {
            ["name"] = old.Name, ["ostype"] = "l26", ["memory"] = "1024", ["net0"] = "virtio=BC:24:11:0F:0F:0F,bridge=vmbr0"
        });
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline && (await client.GetDataAsync<DashboardDto>($"/api/dashboard?datacenterId={dc.Id}&refresh=true")).Guests
                   .All(g => g.VmId != old.VmId))
            await Task.Delay(200);

        var refused = await RefusalAsync(() => gate.PassAsync(new GuestTarget { DatacenterId = dc.Id, VmId = old.VmId, Name = old.Name }, CancellationToken.None));
        var untouched = await RefusalAsync(() => gate.PassAsync(new GuestTarget { DatacenterId = dc.Id, VmId = same.VmId, Name = same.Name }, CancellationToken.None));
        var unnamed = await RefusalAsync(() => gate.PassAsync(new GuestTarget { DatacenterId = dc.Id, VmId = same.VmId }, CancellationToken.None));
        Assert.Multiple(() =>
        {
            Assert.That(refused?.Message, Does.Contain("n'est plus celle confirmée"), "nom identique, repères neufs : une autre machine");
            Assert.That(untouched, Is.Null, "même VM : le geste part");
            Assert.That(unnamed, Is.Null, "sans nom montré : rien à vérifier");
        });
    }

    private static async Task<ApiException?> RefusalAsync(Func<Task> gesture)
    {
        try
        {
            await gesture();
            return null;
        }
        catch (ApiException ex)
        {
            return ex;
        }
    }
}
