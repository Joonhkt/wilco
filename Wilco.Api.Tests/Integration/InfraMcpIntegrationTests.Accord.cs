using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>An approval given to an MCP tool covers the call that was shown, with all its values, once.</summary>
public sealed partial class InfraMcpIntegrationTests
{
    [Test]
    public async Task AddDisk_WhenOneCallIsGranted_ShouldRunThatCallOnceAndNothingElse()
    {
        await using var mcp = await ConnectAsync(_Token);
        var vm = await TakeAsync("stopped");
        Dictionary<string, object?> Disk(int sizeGb) => Vm(_Production, vm.VmId, ("storage", "ceph-vm"), ("sizeGb", sizeGb));

        var asked = await TextAsync(mcp, "add_guest_disk", Disk(2));
        var request = await PendingAsync(_Production.Id);
        var seen = (await _Client.GetFromJsonAsync<ApiResponse<TokenArmingRequestDto>>($"/api/datacenters/{_Production.Id}/arming-requests/{request.Id}", ApiFactory.Json))!.Data!;
        await DecideAsync(_Production.Id, request.Id);
        var other = await TextAsync(mcp, "add_guest_disk", Disk(3));
        var ran = await TextAsync(mcp, "add_guest_disk", Disk(2));
        var again = await TextAsync(mcp, "add_guest_disk", Disk(2));

        Assert.Multiple(() =>
        {
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(seen.Summary, Does.Contain("sizeGb: 2").And.Contain("ceph-vm"), "les valeurs de l'appel, dans la page de la demande");
            Assert.That(other, Does.StartWith("Rien n'est fait"), "autre taille : nouvelle demande");
            Assert.That(ran, Does.Not.StartWith("Rien n'est fait"), "l'appel accordé passe");
            Assert.That(again, Does.StartWith("Rien n'est fait"), "accord valable une fois");
        });
    }
}
