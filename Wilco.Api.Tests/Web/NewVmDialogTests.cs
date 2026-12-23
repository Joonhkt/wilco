extern alias WilcoWeb;

using Entities.Interfaces;
using Entities.Models;
using WilcoWeb::Wilco.Pages.Vms;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     "New VM" rendered for real (HtmlRenderer): IP check of the rows of a series (node sent, transient failure redone),
///     datacenter change (pool and CPU type of the previous one forgotten).
/// </summary>
[TestFixture]
public sealed class NewVmDialogTests
{
    private static async Task<ComponentHarness<NewVmDialog>> RenderAsync(IProxmoxApiClient api, bool autoNode)
    {
        var dialog = await MigrationDialogsRenderTests.RenderAsync<NewVmDialog>(api, new Dictionary<string, object> { ["Datacenter"] = MigrationDialogsRenderTests._Datacenter });
        dialog.SetField("_Options", new NewVmOptionsDto { NodesRestricted = autoNode, NodesPickable = false, Defaults = new NewVmDefaultsDto { IpFrom = 20, IpTo = 250 } });
        dialog.SetField("_Node", "pve1");
        dialog.SetField("_Vnet", new NewVmVnetDto { Name = "v200" });
        dialog.SetField("_Series", new List<NewVmSeriesItem> { new("web-01", 50), new("web-02", 51) });
        return dialog;
    }

    [Test]
    public async Task RowCheck_WhenAutoNode_ShouldNotSendNode()
    {
        var api = MigrationDialogsRenderTests.Api();
        api.CheckNewVmIpAsync("dc1", "v200", Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call => ApiResponse<NewVmCheckDto>.Ok(new NewVmCheckDto("v200", call.ArgAt<int>(2), 120000 + call.ArgAt<int>(2), null)));
        await using var dialog = await RenderAsync(api, autoNode: true);

        await dialog.InvokeAsync("CheckRowsAsync");

        _ = api.Received(2).CheckNewVmIpAsync("dc1", "v200", Arg.Any<int>(), null, Arg.Any<CancellationToken>());
        _ = api.DidNotReceive().CheckNewVmIpAsync("dc1", "v200", Arg.Any<int>(), "pve1", Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task RowCheck_WhenFirstCheckFailedTransiently_ShouldRecheck()
    {
        var api = MigrationDialogsRenderTests.Api();
        var calls = 0;
        api.CheckNewVmIpAsync("dc1", "v200", 50, Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(_ => ++calls == 1
            ? ApiResponse<NewVmCheckDto>.Fail("TIMEOUT", "délai dépassé")
            : ApiResponse<NewVmCheckDto>.Ok(new NewVmCheckDto("v200", 50, 120050, null)));
        api.CheckNewVmIpAsync("dc1", "v200", 51, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResponse<NewVmCheckDto>.Ok(new NewVmCheckDto("v200", 51, 120051, null)));
        await using var dialog = await RenderAsync(api, autoNode: false);

        await dialog.InvokeAsync("CheckRowsAsync");
        await dialog.InvokeAsync("CheckRowsAsync");

        Assert.That(calls, Is.EqualTo(2), "l'échec passager n'est pas gardé comme une réponse : la ligne est revérifiée");
    }

    [Test]
    public async Task SwitchDatacenter_ShouldResetPoolAndCpuType()
    {
        var api = MigrationDialogsRenderTests.Api();
        api.GetNewVmOptionsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<NewVmOptionsDto>.Fail("TIMEOUT", "lecture impossible"));
        await using var dialog = await RenderAsync(api, autoNode: false);
        dialog.SetField("_Pool", "pool-du-premier");
        dialog.SetField("_CpuType", "x86-64-v3");
        dialog.SetField("_CpuOpen", true);

        await dialog.InvokeAsync("SwitchDatacenterAsync");

        Assert.Multiple(() =>
        {
            Assert.That(dialog.Field<string>("_Pool"), Is.EqualTo(""), "le pool du datacenter précédent n'est pas envoyé");
            Assert.That(dialog.Field<string?>("_CpuType"), Is.Null);
            Assert.That(dialog.Field<bool>("_CpuOpen"), Is.False);
        });
    }
}
