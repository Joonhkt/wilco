using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>"HA: placement ignoring RAM" item and its "Set to static" action: light read, refusal if changed, right wording.</summary>
[TestFixture]
public sealed class HealthFixesCrsStaticTests
{
    private static readonly DatacenterRecord _Dc = TestData.Datacenter();

    private static (IClusterConfigService Config, IInventoryService Inventory) Setup(string? crsHa, int haResources = 2, int onlineNodes = 3)
    {
        var config = Substitute.For<IClusterConfigService>();
        var values = new ClusterOptionsValues { CrsHa = crsHa };
        config.GetOptionValuesAsync(_Dc.Id, Arg.Any<CancellationToken>()).Returns(values);
        config.GetOptionsAsync(_Dc.Id, Arg.Any<CancellationToken>()).Returns(new ClusterOptionsDto { Values = values });
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetOverviewAsync(_Dc.Id, Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(new DatacenterOverviewDto
        {
            Datacenter = new DatacenterDto { Id = _Dc.Id, Name = _Dc.Name, ApiUrl = _Dc.ApiUrl, TokenId = _Dc.TokenId },
            Health = new DatacenterHealth { Datacenter = _Dc.ToRef(), Reachable = true, ClusterName = "pve-paris", Quorate = true },
            Nodes = [.. Enumerable.Range(1, onlineNodes).Select(i => new NodeSummary { DatacenterId = _Dc.Id, DatacenterName = _Dc.Name, Name = $"pve{i}", Status = "online" })],
            HaResources = [.. Enumerable.Range(100, haResources).Select(i => new HaResourceDto { Sid = $"vm:{i}", VmId = i, State = "started" })]
        });
        return (config, inventory);
    }

    private static HealthFixContext Context() =>
        new(AppUser.System, _Dc.Id, new HealthFindingDto { Category = "c", Title = "t", Detail = "d", Check = HealthCheckIds.HaCrsBasic });

    [Test]
    public async Task CheckDatacenterAsync_WhenTheClusterPlacesBasic_ShouldAdviseWithoutReadingTheNetworksOfTheNodes()
    {
        var (config, inventory) = Setup("basic");
        var settings = Substitute.For<ISettingsService>();
        settings.GetBoolean(HaCrsSettings.Advice).Returns(true);
        var found = new List<HealthService.AlertId>();

        await new HaCrsBasicHealthContribution(inventory, config, settings).CheckDatacenterAsync(_Dc, (alert, _, _, _, _, _, _, _) => found.Add(alert),
            CancellationToken.None);

        Assert.That(found.Select(f => f.Check), Is.EqualTo(new[] { HealthCheckIds.HaCrsBasic }));
        await config.DidNotReceiveWithAnyArgs().GetOptionsAsync(default!, default);
    }

    [Test]
    public async Task ApplyAsync_WhenAnotherTabSetDynamicMeanwhile_ShouldRefuseAndWriteNothing()
    {
        var (config, inventory) = Setup("dynamic");

        await Assert.ThatAsync(() => new HaCrsStaticFix(config, inventory).ApplyAsync(Context(), CancellationToken.None), Throws.InstanceOf<ApiException>());

        await config.DidNotReceiveWithAnyArgs().SaveOptionsAsync(default!, default!, default!, default);
    }

    [Test]
    public async Task DiagnoseAsync_WhenNoHaResourceIsLeft_ShouldNotClaimTheModeIsAlreadySet()
    {
        var (config, inventory) = Setup("basic", haResources: 0);

        var diagnosis = await new HaCrsStaticFix(config, inventory).DiagnoseAsync(Context(), CancellationToken.None);

        Assert.That(diagnosis.Blocker, Is.EqualTo(Messages.Sante_Fix_Crs_Moot));
    }
}
