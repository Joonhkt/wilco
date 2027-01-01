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

    [TestCase(0, false)]
    [TestCase(95, true)]
    public async Task Container_WhenItsStorageIsTooSmall_ShouldBlockTheCreation(int usedGb, bool blocked)
    {
        await using var dialog = await RenderAsync(MigrationDialogsRenderTests.Api(), autoNode: false);
        var storage = new NewVmStorageDto { Storage = "local-lvm", Node = "pve1", Type = "lvmthin", Total = 100L << 30, Used = (long)usedGb << 30 };
        dialog.SetField("_Options", new NewVmOptionsDto
        {
            Defaults = new NewVmDefaultsDto { IpFrom = 20, IpTo = 250 }, ContainerStorages = [storage], Nodes = [new NewVmNodeDto { Name = "pve1", Online = true, MemTotal = 64L << 30 }]
        });
        dialog.SetField("_Kind", Enum.Parse(dialog.Instance.GetType().GetNestedType("CreateKind", System.Reflection.BindingFlags.NonPublic)!, "Lxc"));
        dialog.SetField("_Series", new List<NewVmSeriesItem>());
        dialog.SetField("_Name", "ct-01");
        dialog.SetField("_LxcTemplate", "nas:vztmpl/debian-13.tar.zst");
        dialog.SetField("_Octet", 50);
        dialog.SetField("_Check", new NewVmCheckDto("v200", 50, 120050, null));
        dialog.SetField("_Storage", "local-lvm");
        dialog.SetField("_DiskGb", 8);

        var refusal = global::Entities.Services.NewVmRules.StorageRefusal(storage, 8);

        Assert.That(refusal is not null, Is.EqualTo(blocked));
        Assert.That((string?)dialog.Call("get_Blocker") == refusal, Is.EqualTo(blocked), "the reason of the storage, next to the button");
    }

    [Test]
    public async Task Create_WhenThereIsNoSdn_ShouldSendTheFirstBridgeOfTheNodeAndFollowTheNode()
    {
        var api = MigrationDialogsRenderTests.Api();
        api.GetNewVmOptionsAsync("dc1", Arg.Any<CancellationToken>()).Returns(ApiResponse<NewVmOptionsDto>.Ok(new NewVmOptionsDto
        {
            Bridges = [new("pve1", "vmbr0"), new("pve1", "vmbr1"), new("pve2", "vmbr2")],
            Nodes = [.. new[] { "pve1", "pve2" }.Select(n => new NewVmNodeDto { Name = n, Online = true, MemTotal = 64L << 30 })],
            Storages = [.. new[] { "pve1", "pve2" }.Select(n => new NewVmStorageDto { Storage = "nas", Node = n, Type = "nfs", Shared = true, Total = 1L << 40 })],
            Isos = [.. new[] { "pve1", "pve2" }.Select(n => new NewVmIsoDto { VolId = "nas:iso/debian-13.iso", Node = n })]
        }));
        api.CreateVmAsync("dc1", Arg.Any<NewVmRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResponse<JobDto>.Fail("X", "refus"));
        await using var dialog = await MigrationDialogsRenderTests.RenderAsync<NewVmDialog>(api,
            new Dictionary<string, object> { ["Datacenter"] = MigrationDialogsRenderTests._Datacenter });
        await dialog.InvokeAsync("ShowAsync", "pve1", false, null);
        Assert.That(dialog.Html, Does.Contain("vmbr0"), "the list shows the bridge already chosen");
        dialog.SetField("_Name", "web-01");
        dialog.SetField("_Vlan", "1.5");
        Assert.That(dialog.Call("get_BridgeRefusal"), Is.EqualTo(global::Entities.Resources.Messages.Validation_Vlan), "never turned into another VLAN");
        dialog.SetField("_Vlan", "20");

        await dialog.InvokeAsync("CreateAsync");
        await dialog.InvokeAsync("SelectNode", "pve2", true);

        _ = api.Received(1).CreateVmAsync("dc1", Arg.Is<NewVmRequest>(r => r.Bridge == "vmbr0" && r.VlanTag == 20 && r.Ip == null && r.Vnet == "" && r.Node == "pve1"),
            Arg.Any<CancellationToken>());
        Assert.That(dialog.Field<NewVmBridgeDto>("_Bridge")?.Name, Is.EqualTo("vmbr2"), "le pont absent du nouveau nœud laisse la place à son premier");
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
