using Entities.Models;
using Entities.Modules;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Wall blocks of the modules, pure core: block scope, TV of a display link, removed module, failed computation.</summary>
[TestFixture]
public sealed class WallModuleBlocksTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 11, 12, 0, 0, TimeSpan.Zero);

    // The module's computation counts the VMs and probes it receives: what it sees can be read in the view.
    private static readonly Func<WallBlockView, WallBlockDto, WallInputs, WallBlockView> _Count = (view, _, inputs) => view with
    {
        StatusCount = inputs.Guests.Count, Level = WallLevel.Warning,
        Lines = [.. inputs.Guests.Select(g => new WallLine(g.Name, g.DatacenterName, WallLevel.Warning)), .. (inputs.Probes ?? []).Select(p => new WallLine(p.Name, null, WallLevel.Critical)),
            .. inputs.IncidentClients.Select(c => new WallLine(c, null, WallLevel.Critical))]
    };

    private static ModuleWallBlock Declared(bool isPublic, Func<WallBlockView, WallBlockDto, WallInputs, WallBlockView>? content = null) =>
        new("exemple", "Exemple", "bi-puzzle", "Tout va bien", Public: isPublic) { Content = content ?? _Count };

    private static WallInputs Inputs(IReadOnlySet<WallBlockKind>? kinds = null) => new()
    {
        Datacenters =
        [
            new DatacenterHealth { Datacenter = new DatacenterRef("dc-a", "Metz", DatacenterProtection.Test), Reachable = true },
            new DatacenterHealth { Datacenter = new DatacenterRef("dc-b", "Datacenter B", DatacenterProtection.Test), Reachable = true }
        ],
        Numbers = new Dictionary<string, int> { ["dc-a"] = 1, ["dc-b"] = 2 },
        Guests =
        [
            new GuestSummary { DatacenterId = "dc-a", DatacenterName = "Metz", VmId = 100, Name = "web", Status = "running" },
            new GuestSummary { DatacenterId = "dc-b", DatacenterName = "Datacenter B", VmId = 101, Name = "db", Status = "running" }
        ],
        Probes = [new GatusEndpointDto { Key = "site", Name = "site", Healthy = false }], IncidentClients = ["Compta SA"], Now = _Now, Kinds = kinds
    };

    private static WallBlockDto Block(IReadOnlyList<int>? dcs = null, string? module = "exemple") =>
        new(WallBlockKind.Module, 0, 0, 4, 2, dcs, null, null, null, Module: module);

    private static IReadOnlyList<WallBlockView> Build(WallBlockDto block, WallInputs inputs, ModuleWallBlock? declared) =>
        WallViews.Build(new WallDto(1, "w", "W", false, null, false, [block], _Now), inputs, id => id == declared?.Id ? declared : null).Blocks;

    [Test]
    public void Build_WhenConnectedWallAndDatacenterChosen_ShouldServeTheContentOfThatDatacenterOnly()
    {
        var view = Build(Block([2]), Inputs(), Declared(isPublic: false)).Single();

        Assert.Multiple(() =>
        {
            Assert.That(view.Module, Is.EqualTo("exemple"));
            Assert.That(view.StatusCount, Is.EqualTo(1));
            Assert.That(view.Lines.Select(l => l.Label), Is.EqualTo(new[] { "db", "site", "Compta SA" }));
        });
    }

    [Test]
    public void Build_WhenDisplayLinkAndBlockNotPublic_ShouldDropIt() =>
        Assert.That(Build(Block(), Inputs(WallLinkRules.PublicKinds), Declared(isPublic: false)), Is.Empty);

    [Test]
    public void Build_WhenDisplayLinkAndBlockPublic_ShouldServeItWithoutProbesNorClients()
    {
        var view = Build(Block(), Inputs(WallLinkRules.PublicKinds), Declared(isPublic: true)).Single();

        Assert.That(view.Lines.Select(l => l.Label), Is.EqualTo(new[] { "web", "db" }));
    }

    [Test]
    public void Build_WhenTheModuleIsNoLongerDeclared_ShouldDropTheBlock() =>
        Assert.That(Build(Block(module: "retire"), Inputs(), Declared(isPublic: true)), Is.Empty);

    [Test]
    public void Build_WhenTheContentFails_ShouldShowTheBlockUnreadable()
    {
        var view = Build(Block(), Inputs(), Declared(false, (_, _, _) => throw new InvalidOperationException("panne"))).Single();

        Assert.That(view.Readable, Is.False);
    }

    [Test]
    public void Build_WhenTheContentMovesTheBlock_ShouldKeepItsPlace()
    {
        var view = Build(Block() with { X = 3, Y = 1 }, Inputs(), Declared(false, (v, _, _) => v with { X = 0, Y = 0, Kind = WallBlockKind.Probes })).Single();

        Assert.That((view.Kind, view.X, view.Y), Is.EqualTo((WallBlockKind.Module, 3, 1)));
    }

    [TestCase(WallBlockKind.Module, "inconnu")]
    [TestCase(WallBlockKind.Module, null)]
    [TestCase(WallBlockKind.RunningVms, "exemple")]
    public void Validate_WhenTheModuleBlockIsUndeclaredOrOnAnotherKind_ShouldRefuse(WallBlockKind kind, string? module) =>
        Assert.That(WallRules.Validate(new WallSaveRequest("essai", "Essai", null, false, [Block(module: module) with { Kind = kind }]), false),
            Is.EqualTo(Messages.Wall_Error_Placement));
}
